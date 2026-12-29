# Tempo Desktop

A **.NET 9 / WPF** Windows companion for the [Tempo](https://github.com/avinaxhroy/Tempo) Android music journal — bringing native Windows media tracking, Night Studio theming, a floating mini player with synced lyrics, Discord Rich Presence, and encrypted local-network phone sync to Windows.

## Features

- **Windows Media Detection:** Tracks active Windows media sessions via GSMTC (Spotify, Mornye, local media players, and browsers) with private-browsing exclusion and non-music video filtering.
- **Encrypted Phone Pairing & Local Sync:** Pairs with Tempo on Android over local Wi-Fi using P-256 ECDH QR pairing (`QRCoder`), HMAC-SHA256 request signing, Windows DPAPI token protection, and a 40s settle window to avoid double scrobbles.
- **Floating Mini Player & Synced Lyrics:** Compact floating mini player with blurred artwork backdrop and a collapsible 2-line synced lyrics drawer (`MiniPlayerWindow`, lazy-loaded via `lrclib.net`).
- **Night Studio Appearance:** Matches Tempo Android's base themes (`Obsidian`, `Ink`, `Midnight`, `Graphite`, `Nebula`, `Frosted`), accent swatches, and bundled `Plus Jakarta Sans` typography.
- **Global Hotkeys:** System-wide media shortcuts with interactive keystroke recording and conflict detection (`HotkeyManager`).
- **Discord Rich Presence:** Optionally displays the current track and timeline progress on Discord (`DiscordRpcService`).
- **Local Play History:** Stores listening sessions locally in SQLite WAL mode with 7-day history and CSV/JSON export (`DatabaseService`).

## Architecture

Built with **WPF-UI** and **MVVM**:

```text
tempo-desktop-dotnet/
├── TempoDesktop/
│   ├── Assets/       # App icons and bundled Plus Jakarta Sans fonts
│   ├── Helpers/      # ECDH v3, HMAC signing, DPAPI token protection, LAN guard, hotkey & title parsers
│   ├── Models/       # Playback, config, stats, and queue models
│   ├── Services/     # GSMTC listener, session manager, Music Guard, pairing, LAN sync, SQLite DB, lyrics, Discord RPC, theming
│   ├── Themes/       # Shared Night Studio XAML resource dictionary
│   ├── ViewModels/   # Main and Settings MVVM view models
│   └── Views/        # MiniPlayerWindow and PairingWindow
├── TempoDesktop.Tests/  # xUnit tests (security, reliability, media sessions, SQLite DB, hotkeys, music guard)
└── Packaging/           # Windows packaging and install scripts
```

## Tech Stack

- **Runtime & UI:** C#, .NET 9 (`net9.0-windows10.0.19041.0`), WPF, [WPF-UI](https://github.com/lepoco/wpfui)
- **Libraries:** `Microsoft.Data.Sqlite`, `DiscordRichPresence`, `QRCoder`
- **Testing:** xUnit (`TempoDesktop.Tests`)

## Building & Testing

Requires the **.NET 9 SDK** on Windows:

```powershell
dotnet test TempoDesktop.Tests/TempoDesktop.Tests.csproj
dotnet build TempoDesktop.sln -c Release
```

To publish a single-file self-contained executable:

```powershell
dotnet publish TempoDesktop/TempoDesktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```

## License

Released under the [MIT License](LICENSE).
