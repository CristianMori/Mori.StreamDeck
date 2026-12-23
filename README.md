# StreamDeck

Custom C# (`.NET 10`) controller and real-time WPF desktop GUI for the **Elgato Stream Deck Original V2** (`VID 0x0FD9`, `PID 0x006D`, 15 LCD keys in a 5×3 grid), talking directly over Windows' built-in `HidUsb` / `hid.dll` stack with **zero official Elgato software** and **zero third-party USB drivers**.

## Solution Structure

- `StreamDeck.sln` — Visual Studio / `.NET 10` solution
- `src/Mori.StreamDeck` — Reusable, NuGet-packable C# library (`Mori.StreamDeck` v1.0.0) containing the high-level `StreamDeckClient` facade, pure Win32 HID driver (`setupapi.dll`, `hid.dll`, `kernel32.dll`), V2 protocol framing/parsing, `SkiaSharp` 72×72 tile renderer & image encoder, `DeckController` state machine with hot-plug recovery, and extensible `IKeyAction` hook
- `src/StreamDeck.App` — Native Windows WPF (`net10.0-windows`) dark-theme desktop controller GUI consuming `Mori.StreamDeck`
- `tests/Mori.StreamDeck.Tests` — xUnit unit test suite covering protocol framing/parsing, tile rendering/rotation/image encoding, `StreamDeckClient`, and controller state transitions

## Features

- **Direct Native Win32 HID Transport**: Separate shared write/feature handle and `FILE_FLAG_OVERLAPPED` async read handle (`CancelIoEx` + manual-reset stop event) so blocking input reads never deadlock outgoing LCD image writes or brightness updates, and closing the app shuts down instantaneously.
- **Hot-Plug Support**: Automatically detects connect/disconnect/reconnect and restores brightness plus all 15 LCD key tiles.
- **Real-Time 5×3 Hardware Mirror**: Displays all 15 live 72×72 rendered tiles with immediate visual feedback on physical or virtual presses (glowing border, press depth, `PRESSED` badge, live press counter `xN`, and toggle indicator dot).
- **Bidirectional Interaction**: Holding mouse down/up on any GUI key fires a virtual press/release through the exact same `DeckController` pipeline as physical hardware presses, updating both the GUI and the physical LCD.
- **Live Key Inspector & Editor**: Inspect selected key state (`PRESSED`/`IDLE`, toggle status, press count, last hold duration in ms) and edit Label, Subtitle, Accent Color (hex or quick swatches), and Toggle Mode with instant hardware sync.
- **Live Event Log**: Timestamped (`HH:mm:ss.fff`) stream of `HW` and `GUI` press/release events including hold duration on release.
- **Extensible Actions (`IKeyAction`)**: Attach custom `IKeyAction` implementations (scripts, HTTP requests, macros, custom handlers) to any `KeyConfig`.

## Requirements

- Windows 10 / Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (verified with `10.0.401`)
- Elgato Stream Deck Original V2 connected via USB (uses Windows' built-in `HidUsb` driver automatically)

## Build, Test & Pack

```powershell
# Build Release solution
dotnet build StreamDeck.sln -c Release

# Run unit tests
dotnet test StreamDeck.sln -c Release --no-build

# Pack Mori.StreamDeck NuGet package
dotnet pack src/Mori.StreamDeck/Mori.StreamDeck.csproj -c Release -o artifacts/nuget --no-build
```

This produces `artifacts/nuget/Mori.StreamDeck.1.0.0.nupkg`.

## Using `Mori.StreamDeck` in Your C# Project

### Reference the Library

**Option A — Project reference:**

```xml
<ItemGroup>
  <ProjectReference Include="path\to\src\Mori.StreamDeck\Mori.StreamDeck.csproj" />
</ItemGroup>
```

**Option B — Local NuGet package (`.nupkg`):**

```powershell
# Add the packed folder as a local NuGet source (once)
dotnet nuget add source C:\path\to\StreamDeck\artifacts\nuget --name LocalStreamDeck

# Install into your project
dotnet add package Mori.StreamDeck --version 1.0.0
```

### Quick Start — Direct Device (`StreamDeckClient.OpenFirst()`)

```csharp
using Mori.StreamDeck;

using var deck = StreamDeckClient.OpenFirst();
deck.SetBrightness(80);

byte[] iconBytes = File.ReadAllBytes("icon.png"); // PNG, JPEG, BMP, WebP, etc.
deck.SetKeyImageFromBitmapBytes(keyIndex: 0, iconBytes);

deck.KeyStatesChanged += (_, e) =>
{
    Console.WriteLine($"Key 0 pressed: {e.KeyStates[0]}");
};
```

### Managed Controller (`StreamDeckClient.CreateController(...)`)

```csharp
using Mori.StreamDeck;
using Mori.StreamDeck.Models;

var keys = DefaultDeckProfile.CreateDefaultKeys();
keys[0] = new KeyConfig(0, "Build", "Release", "#3B82F6");

using var controller = StreamDeckClient.CreateController(keys);
controller.KeyEventRecorded += (_, evt) =>
{
    Console.WriteLine($"[{evt.Source}] Key {evt.KeyIndex} {(evt.IsPressed ? "DOWN" : "UP")}");
};

controller.Start();
```

## Run the GUI

After building in Release mode, launch the WPF desktop app directly:

```powershell
.\src\StreamDeck.App\bin\Release\net10.0-windows\StreamDeck.App.exe
```

Or via `dotnet run`:

```powershell
dotnet run --project src\StreamDeck.App\StreamDeck.App.csproj -c Release
```

## License

Licensed under the [Apache License 2.0](LICENSE).
