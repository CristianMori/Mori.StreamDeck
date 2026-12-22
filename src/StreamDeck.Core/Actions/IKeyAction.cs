using StreamDeck.Core.Models;

namespace StreamDeck.Core.Actions;

public sealed record KeyActionContext(
    int KeyIndex,
    KeyConfig Config,
    bool IsPressed,
    bool IsToggled,
    int PressCount,
    TimeSpan? HoldDuration,
    KeyInputSource Source,
    DateTimeOffset Timestamp);

/// <summary>
/// Extensible hook executed when a Stream Deck key is pressed or released.
/// Future actions (scripts, HTTP webhooks, macros, Deckhand triggers) implement this interface.
/// </summary>
public interface IKeyAction
{
    string Name { get; }

    Task ExecuteAsync(KeyActionContext context, CancellationToken cancellationToken = default);
}

public sealed class DelegateKeyAction : IKeyAction
{
    private readonly Func<KeyActionContext, CancellationToken, Task> _handler;

    public DelegateKeyAction(string name, Func<KeyActionContext, CancellationToken, Task> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(handler);
        Name = name;
        _handler = handler;
    }

    public DelegateKeyAction(string name, Action<KeyActionContext> handler)
        : this(name, (ctx, _) => { handler(ctx); return Task.CompletedTask; })
    {
    }

    public string Name { get; }

    public Task ExecuteAsync(KeyActionContext context, CancellationToken cancellationToken = default)
        => _handler(context, cancellationToken);
}
