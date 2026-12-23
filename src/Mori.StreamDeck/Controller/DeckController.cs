using System.Collections.Concurrent;
using Mori.StreamDeck.Actions;
using Mori.StreamDeck.Hid;
using Mori.StreamDeck.Models;
using Mori.StreamDeck.Protocol;
using Mori.StreamDeck.Rendering;

namespace Mori.StreamDeck.Controller;

public sealed class ConnectionChangedEventArgs : EventArgs
{
    public ConnectionChangedEventArgs(bool isConnected, StreamDeckDeviceInfo? deviceInfo)
    {
        IsConnected = isConnected;
        DeviceInfo = deviceInfo;
    }

    public bool IsConnected { get; }
    public StreamDeckDeviceInfo? DeviceInfo { get; }
}

/// <summary>
/// Central state machine &amp; hardware coordinator for the 15-key Stream Deck Original V2.
/// Unifies physical HID inputs and virtual GUI inputs through one pipeline, handles hot-plug
/// connect/disconnect recovery, coalesces hardware LCD writes off the UI thread, and invokes IKeyAction hooks.
/// </summary>
public sealed class DeckController : IDisposable
{
    private sealed class KeyRuntimeState
    {
        public required KeyConfig Config { get; set; }
        public bool HardwarePressed { get; set; }
        public bool GuiPressed { get; set; }
        public bool IsPressed => HardwarePressed || GuiPressed;
        public bool IsToggled { get; set; }
        public int PressCount { get; set; }
        public DateTimeOffset? PressedAt { get; set; }
        public TimeSpan? LastHoldDuration { get; set; }
        public DateTimeOffset? LastEventTimestamp { get; set; }
        public required RenderedKeyTile Tile { get; set; }
    }

    private readonly IStreamDeckDeviceDiscovery _discovery;
    private readonly IKeyTileRenderer _renderer;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _pollInterval;

    private readonly object _stateLock = new();
    private readonly KeyRuntimeState[] _keys = new KeyRuntimeState[StreamDeckV2Protocol.KeyCount];
    private readonly RenderedKeyTile _blankTile;

    private readonly object _hardwareSyncLock = new();
    private readonly byte[]?[] _pendingKeyJpegs = new byte[]?[StreamDeckV2Protocol.KeyCount];
    private readonly ConcurrentQueue<TaskCompletionSource> _flushWaiters = new();
    private readonly SemaphoreSlim _syncSignal = new(0);
    private int _signalQueued;

    private bool _brightnessDirty;
    private int _brightness = 80;
    private bool _resetPending;

    private readonly CancellationTokenSource _cts = new();
    private IStreamDeckDevice? _device;
    private Task? _hotPlugTask;
    private Task? _syncWorkerTask;
    private int _started;
    private int _disposed;

    public DeckController(
        IStreamDeckDeviceDiscovery discovery,
        IKeyTileRenderer renderer,
        IReadOnlyList<KeyConfig>? initialProfile = null,
        TimeSpan? hotPlugPollInterval = null,
        Func<DateTimeOffset>? clock = null)
    {
        _discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _pollInterval = hotPlugPollInterval ?? TimeSpan.FromMilliseconds(900);
        _clock = clock ?? (() => DateTimeOffset.Now);

        _blankTile = _renderer.RenderBlank();

        IReadOnlyList<KeyConfig> profile = initialProfile ?? DefaultDeckProfile.CreateDefaultKeys();
        if (profile.Count != StreamDeckV2Protocol.KeyCount)
        {
            throw new ArgumentException($"Profile must contain exactly {StreamDeckV2Protocol.KeyCount} keys.", nameof(initialProfile));
        }

        for (int i = 0; i < StreamDeckV2Protocol.KeyCount; i++)
        {
            KeyConfig cfg = profile[i] with { Index = i };
            RenderedKeyTile tile = _renderer.Render(cfg, isPressed: false, isToggled: false, pressCount: 0);
            _keys[i] = new KeyRuntimeState
            {
                Config = cfg,
                Tile = tile
            };
        }
    }

    public bool IsConnected
    {
        get
        {
            lock (_stateLock)
            {
                return _device is { IsConnected: true };
            }
        }
    }

    public StreamDeckDeviceInfo? DeviceInfo
    {
        get
        {
            lock (_stateLock)
            {
                return _device?.Info;
            }
        }
    }

    public int Brightness
    {
        get
        {
            lock (_stateLock)
            {
                return _brightness;
            }
        }
    }

    public event EventHandler<ConnectionChangedEventArgs>? ConnectionChanged;
    public event EventHandler<KeyStateSnapshot>? KeyStateChanged;
    public event EventHandler<KeyEventRecord>? KeyEventRecorded;
    public event EventHandler<int>? BrightnessChanged;
    public event EventHandler<Exception>? ActionError;

    /// <summary>
    /// Starts the hardware sync worker and hot-plug discovery loop. Attempts immediate connection first.
    /// </summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            return;
        }

        _syncWorkerTask = Task.Run(() => HardwareSyncLoopAsync(_cts.Token));
        TryConnectOnce();
        _hotPlugTask = Task.Run(() => HotPlugLoopAsync(_cts.Token));
    }

    /// <summary>
    /// Synchronously polls once for a device if disconnected. Helpful for immediate startup or deterministic tests.
    /// </summary>
    public bool TryConnectOnce()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return false;
        }

        lock (_stateLock)
        {
            if (_device is { IsConnected: true })
            {
                return true;
            }
        }

        IReadOnlyList<string> paths;
        try
        {
            paths = _discovery.EnumerateDevicePaths();
        }
        catch
        {
            return false;
        }

        if (paths.Count == 0)
        {
            return false;
        }

        IStreamDeckDevice? opened = null;
        foreach (string path in paths)
        {
            try
            {
                opened = _discovery.Open(path);
                break;
            }
            catch
            {
                // Try next enumerated path if any.
            }
        }

        if (opened is null)
        {
            return false;
        }

        StreamDeckDeviceInfo info;
        lock (_stateLock)
        {
            if (Volatile.Read(ref _disposed) != 0 || _device is { IsConnected: true })
            {
                opened.Dispose();
                return _device is { IsConnected: true };
            }

            _device = opened;
            info = opened.Info;
            opened.KeyStatesChanged += OnDeviceKeyStatesChanged;
            opened.Disconnected += OnDeviceDisconnected;
        }

        // Queue full state restoration (brightness + all 15 key tiles) on connect / reconnect.
        QueueFullSync();
        ConnectionChanged?.Invoke(this, new ConnectionChangedEventArgs(true, info));
        return true;
    }

    public IReadOnlyList<KeyStateSnapshot> GetKeySnapshots()
    {
        lock (_stateLock)
        {
            var snapshots = new KeyStateSnapshot[StreamDeckV2Protocol.KeyCount];
            for (int i = 0; i < StreamDeckV2Protocol.KeyCount; i++)
            {
                snapshots[i] = BuildSnapshotLocked(_keys[i]);
            }

            return snapshots;
        }
    }

    public KeyStateSnapshot GetKeySnapshot(int keyIndex)
    {
        ValidateKeyIndex(keyIndex);
        lock (_stateLock)
        {
            return BuildSnapshotLocked(_keys[keyIndex]);
        }
    }

    public void SetBrightness(int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        bool changed;
        lock (_stateLock)
        {
            changed = _brightness != clamped;
            _brightness = clamped;
        }

        lock (_hardwareSyncLock)
        {
            _brightnessDirty = true;
        }
        SignalSyncWorker();

        if (changed)
        {
            BrightnessChanged?.Invoke(this, clamped);
        }
    }

    public void UpdateKeyConfig(int keyIndex, KeyConfig updatedConfig)
    {
        ValidateKeyIndex(keyIndex);
        ArgumentNullException.ThrowIfNull(updatedConfig);

        KeyConfig normalized = updatedConfig with { Index = keyIndex };
        KeyStateSnapshot snapshot;
        byte[] jpeg;

        lock (_stateLock)
        {
            KeyRuntimeState state = _keys[keyIndex];
            state.Config = normalized;
            if (!normalized.IsToggleMode)
            {
                state.IsToggled = false;
            }

            state.Tile = _renderer.Render(state.Config, state.IsPressed, state.IsToggled, state.PressCount);
            jpeg = state.Tile.HardwareJpegBytes;
            snapshot = BuildSnapshotLocked(state);
        }

        QueueKeyImage(keyIndex, jpeg);
        KeyStateChanged?.Invoke(this, snapshot);
    }

    public void SimulateKeyPress(int keyIndex)
    {
        ValidateKeyIndex(keyIndex);
        ProcessKeyTransition(keyIndex, isPressed: true, KeyInputSource.Gui);
    }

    public void SimulateKeyRelease(int keyIndex)
    {
        ValidateKeyIndex(keyIndex);
        ProcessKeyTransition(keyIndex, isPressed: false, KeyInputSource.Gui);
    }

    public void RefreshAllKeys()
    {
        KeyStateSnapshot[] snapshots = new KeyStateSnapshot[StreamDeckV2Protocol.KeyCount];
        lock (_stateLock)
        {
            for (int i = 0; i < StreamDeckV2Protocol.KeyCount; i++)
            {
                KeyRuntimeState state = _keys[i];
                state.Tile = _renderer.Render(state.Config, state.IsPressed, state.IsToggled, state.PressCount);
                snapshots[i] = BuildSnapshotLocked(state);
            }
        }

        QueueFullSync();
        foreach (KeyStateSnapshot snapshot in snapshots)
        {
            KeyStateChanged?.Invoke(this, snapshot);
        }
    }

    /// <summary>
    /// Resets hardware device state, blanks all 15 LCDs, and resets runtime counters/toggle states.
    /// Call RefreshAllKeys() afterwards to push all configured key tiles back to the hardware.
    /// </summary>
    public void ResetDeck()
    {
        KeyStateSnapshot[] snapshots = new KeyStateSnapshot[StreamDeckV2Protocol.KeyCount];
        lock (_stateLock)
        {
            for (int i = 0; i < StreamDeckV2Protocol.KeyCount; i++)
            {
                KeyRuntimeState state = _keys[i];
                state.HardwarePressed = false;
                state.GuiPressed = false;
                state.IsToggled = false;
                state.PressCount = 0;
                state.PressedAt = null;
                state.LastHoldDuration = null;
                state.Tile = _renderer.Render(state.Config, isPressed: false, isToggled: false, pressCount: 0);
                snapshots[i] = BuildSnapshotLocked(state);
            }
        }

        lock (_hardwareSyncLock)
        {
            Array.Clear(_pendingKeyJpegs);
            _resetPending = true;
        }
        SignalSyncWorker();

        foreach (KeyStateSnapshot snapshot in snapshots)
        {
            KeyStateChanged?.Invoke(this, snapshot);
        }
    }

    /// <summary>
    /// Waits until all previously queued hardware writes (brightness, reset, key images) have been executed.
    /// </summary>
    public Task FlushPendingHardwareWritesAsync(CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _started) == 0)
        {
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (cancellationToken.CanBeCanceled)
        {
            cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        }

        _flushWaiters.Enqueue(tcs);
        SignalSyncWorker();
        return tcs.Task;
    }

    private void OnDeviceKeyStatesChanged(object? sender, KeyStatesChangedEventArgs e)
    {
        if (e.KeyStates.Length < StreamDeckV2Protocol.KeyCount)
        {
            return;
        }

        for (int i = 0; i < StreamDeckV2Protocol.KeyCount; i++)
        {
            bool newHwState = e.KeyStates[i];
            bool changed;
            lock (_stateLock)
            {
                changed = _keys[i].HardwarePressed != newHwState;
            }

            if (changed)
            {
                ProcessKeyTransition(i, newHwState, KeyInputSource.Hardware);
            }
        }
    }

    private void OnDeviceDisconnected(object? sender, EventArgs e)
    {
        HandleDeviceDisconnect(sender as IStreamDeckDevice);
    }

    private void HandleDeviceDisconnect(IStreamDeckDevice? disconnectedDevice)
    {
        IStreamDeckDevice? toDispose = null;
        var releasedHardwareKeys = new List<int>();

        lock (_stateLock)
        {
            if (_device is null || (disconnectedDevice is not null && !ReferenceEquals(_device, disconnectedDevice)))
            {
                return;
            }

            toDispose = _device;
            _device = null;

            for (int i = 0; i < StreamDeckV2Protocol.KeyCount; i++)
            {
                if (_keys[i].HardwarePressed)
                {
                    releasedHardwareKeys.Add(i);
                }
            }
        }

        if (toDispose is not null)
        {
            toDispose.KeyStatesChanged -= OnDeviceKeyStatesChanged;
            toDispose.Disconnected -= OnDeviceDisconnected;
            try
            {
                toDispose.Dispose();
            }
            catch
            {
                // Ignore dispose failures on already-disconnected handle.
            }
        }

        // Release any keys that were held physically when the cable was unplugged.
        foreach (int keyIndex in releasedHardwareKeys)
        {
            ProcessKeyTransition(keyIndex, isPressed: false, KeyInputSource.Hardware);
        }

        ConnectionChanged?.Invoke(this, new ConnectionChangedEventArgs(false, null));
    }

    private void ProcessKeyTransition(int keyIndex, bool isPressed, KeyInputSource source)
    {
        DateTimeOffset now = _clock();
        KeyStateSnapshot? snapshot = null;
        KeyEventRecord? record = null;
        KeyActionContext? actionContext = null;
        IKeyAction? actionToRun = null;
        byte[]? jpegToPush = null;

        lock (_stateLock)
        {
            KeyRuntimeState state = _keys[keyIndex];
            bool wasPressed = state.IsPressed;

            if (source == KeyInputSource.Hardware)
            {
                if (state.HardwarePressed == isPressed)
                {
                    return;
                }
                state.HardwarePressed = isPressed;
            }
            else
            {
                if (state.GuiPressed == isPressed)
                {
                    return;
                }
                state.GuiPressed = isPressed;
            }

            bool nowPressed = state.IsPressed;
            if (wasPressed == nowPressed)
            {
                return;
            }

            TimeSpan? holdDuration = null;
            if (nowPressed)
            {
                state.PressCount++;
                state.PressedAt = now;
                if (state.Config.IsToggleMode)
                {
                    state.IsToggled = !state.IsToggled;
                }
            }
            else
            {
                if (state.PressedAt.HasValue)
                {
                    TimeSpan elapsed = now - state.PressedAt.Value;
                    holdDuration = elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
                    state.LastHoldDuration = holdDuration;
                }
                state.PressedAt = null;
            }

            state.LastEventTimestamp = now;
            state.Tile = _renderer.Render(state.Config, state.IsPressed, state.IsToggled, state.PressCount);

            jpegToPush = state.Tile.HardwareJpegBytes;
            snapshot = BuildSnapshotLocked(state);
            record = new KeyEventRecord(
                Timestamp: now,
                KeyIndex: keyIndex,
                KeyLabel: state.Config.Label,
                IsPressed: nowPressed,
                IsToggled: state.IsToggled,
                IsToggleMode: state.Config.IsToggleMode,
                Source: source,
                HoldDuration: holdDuration,
                PressCount: state.PressCount);

            if (state.Config.Action is not null)
            {
                actionToRun = state.Config.Action;
                actionContext = new KeyActionContext(
                    KeyIndex: keyIndex,
                    Config: state.Config,
                    IsPressed: nowPressed,
                    IsToggled: state.IsToggled,
                    PressCount: state.PressCount,
                    HoldDuration: holdDuration,
                    Source: source,
                    Timestamp: now);
            }
        }

        if (jpegToPush is not null)
        {
            QueueKeyImage(keyIndex, jpegToPush);
        }

        if (snapshot is not null)
        {
            KeyStateChanged?.Invoke(this, snapshot);
        }

        if (record is not null)
        {
            KeyEventRecorded?.Invoke(this, record);
        }

        if (actionToRun is not null && actionContext is not null)
        {
            _ = ExecuteActionSafeAsync(actionToRun, actionContext, _cts.Token);
        }
    }

    private async Task ExecuteActionSafeAsync(IKeyAction action, KeyActionContext context, CancellationToken ct)
    {
        try
        {
            await action.ExecuteAsync(context, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ActionError?.Invoke(this, ex);
        }
    }

    private async Task HotPlugLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_pollInterval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (!IsConnected)
            {
                TryConnectOnce();
            }
        }
    }

    private async Task HardwareSyncLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _syncSignal.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            // Drain coalesced hardware operations.
            while (!ct.IsCancellationRequested)
            {
                Interlocked.Exchange(ref _signalQueued, 0);

                bool doReset;
                bool doBrightness;
                int brightnessValue;
                byte[]?[] pendingImages = new byte[]?[StreamDeckV2Protocol.KeyCount];
                bool anyWork = false;

                lock (_hardwareSyncLock)
                {
                    doReset = _resetPending;
                    _resetPending = false;

                    doBrightness = _brightnessDirty;
                    _brightnessDirty = false;
                    brightnessValue = Brightness;

                    if (doReset || doBrightness)
                    {
                        anyWork = true;
                    }

                    for (int i = 0; i < StreamDeckV2Protocol.KeyCount; i++)
                    {
                        if (_pendingKeyJpegs[i] is not null)
                        {
                            pendingImages[i] = _pendingKeyJpegs[i];
                            _pendingKeyJpegs[i] = null;
                            anyWork = true;
                        }
                    }
                }

                if (!anyWork)
                {
                    break;
                }

                IStreamDeckDevice? device;
                lock (_stateLock)
                {
                    device = _device;
                }

                if (device is null || !device.IsConnected)
                {
                    continue;
                }

                try
                {
                    if (doReset)
                    {
                        device.Reset();
                        for (int i = 0; i < StreamDeckV2Protocol.KeyCount; i++)
                        {
                            device.SetKeyImage(i, _blankTile.HardwareJpegBytes);
                        }
                    }

                    if (doBrightness)
                    {
                        device.SetBrightness(brightnessValue);
                    }

                    for (int i = 0; i < StreamDeckV2Protocol.KeyCount; i++)
                    {
                        if (pendingImages[i] is byte[] jpeg)
                        {
                            device.SetKeyImage(i, jpeg);
                        }
                    }
                }
                catch
                {
                    HandleDeviceDisconnect(device);
                }
            }

            while (_flushWaiters.TryDequeue(out TaskCompletionSource? waiter))
            {
                waiter.TrySetResult();
            }
        }

        while (_flushWaiters.TryDequeue(out TaskCompletionSource? waiter))
        {
            waiter.TrySetResult();
        }
    }

    private void QueueFullSync()
    {
        byte[][] jpegs = new byte[StreamDeckV2Protocol.KeyCount][];
        lock (_stateLock)
        {
            for (int i = 0; i < StreamDeckV2Protocol.KeyCount; i++)
            {
                jpegs[i] = _keys[i].Tile.HardwareJpegBytes;
            }
        }

        lock (_hardwareSyncLock)
        {
            _resetPending = false;
            _brightnessDirty = true;
            for (int i = 0; i < StreamDeckV2Protocol.KeyCount; i++)
            {
                _pendingKeyJpegs[i] = jpegs[i];
            }
        }

        SignalSyncWorker();
    }

    private void QueueKeyImage(int keyIndex, byte[] jpegBytes)
    {
        lock (_hardwareSyncLock)
        {
            _pendingKeyJpegs[keyIndex] = jpegBytes;
        }

        SignalSyncWorker();
    }

    private void SignalSyncWorker()
    {
        if (Volatile.Read(ref _disposed) == 0 && Interlocked.Exchange(ref _signalQueued, 1) == 0)
        {
            try
            {
                _syncSignal.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private static KeyStateSnapshot BuildSnapshotLocked(KeyRuntimeState state)
    {
        return new KeyStateSnapshot(
            Index: state.Config.Index,
            Config: state.Config,
            IsPressed: state.IsPressed,
            IsToggled: state.IsToggled,
            PressCount: state.PressCount,
            LastHoldDuration: state.LastHoldDuration,
            LastEventTimestamp: state.LastEventTimestamp,
            Tile: state.Tile);
    }

    private static void ValidateKeyIndex(int keyIndex)
    {
        if (keyIndex < 0 || keyIndex >= StreamDeckV2Protocol.KeyCount)
        {
            throw new ArgumentOutOfRangeException(nameof(keyIndex), keyIndex, $"Key index must be between 0 and {StreamDeckV2Protocol.KeyCount - 1}.");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _cts.Cancel();

        IStreamDeckDevice? activeDevice;
        lock (_stateLock)
        {
            activeDevice = _device;
            _device = null;
        }

        if (activeDevice is not null)
        {
            activeDevice.KeyStatesChanged -= OnDeviceKeyStatesChanged;
            activeDevice.Disconnected -= OnDeviceDisconnected;
            try
            {
                activeDevice.Dispose();
            }
            catch
            {
                // Ignore errors on shutdown.
            }
        }

        try
        {
            var tasks = new List<Task>(2);
            if (_hotPlugTask is not null) tasks.Add(_hotPlugTask);
            if (_syncWorkerTask is not null) tasks.Add(_syncWorkerTask);
            if (tasks.Count > 0)
            {
                Task.WaitAll(tasks.ToArray(), TimeSpan.FromSeconds(2));
            }
        }
        catch
        {
            // Ignore cancellation / timeout during shutdown.
        }

        _syncSignal.Dispose();
        _cts.Dispose();
    }
}
