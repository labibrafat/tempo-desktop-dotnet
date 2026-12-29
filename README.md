# Tempo Desktop

A **.NET 9 / WPF** Windows desktop companion for the [Tempo](https://github.com/avinaxhroy/Tempo) Android music journal — bringing a floating mini player, synced lyrics, Discord Rich Presence, and local-network phone sync to Windows.

> **Status:** Active work in progress.

## Features

- **Windows Media Detection:** Automatically detects currently playing tracks on Windows via media sessions and WASAPI (`NAudio.Wasapi`).
- **Floating Mini Player & Lyrics:** Compact desktop mini player window with live lyrics lookup (`MiniPlayerWindow`).
- **Global Hotkeys:** System-wide media and window shortcuts (`HotkeyManager`).
- **Discord Rich Presence:** Displays what you're listening to on Discord (`DiscordRpcService`).
- **Phone Pairing & Local Sync:** Pairs with the Tempo mobile app over LAN using QR codes (`QRCoder`) and syncs playback state over WebSockets (`PhoneDiscoveryService`, `PhoneWebSocketService`).
- **Local Play History:** Stores listening sessions and telemetry locally in SQLite (`Microsoft.Data.Sqlite`).

## Architecture

Built with **WPF-UI** and **MVVM**:

```text
tempo-desktop-dotnet/
├── TempoDesktop/
│   ├── Models/       # Playback, pairing, and history data models
│   ├── Services/     # Media listener, lyrics, Discord RPC, hotkeys, SQLite DB, LAN pairing & WebSocket sync
│   ├── ViewModels/   # Main and settings MVVM view models
│   ├── Views/        # MiniPlayerWindow, PairingWindow, SettingsWindow
│   └── Helpers/      # Win32 / UI helpers
├── TempoDesktop.Tests/  # xUnit tests (media sessions, SQLite DB, hotkey parser, config/telemetry)
└── Packaging/           # Windows packaging assets
```

## Tech Stack

- **Runtime & UI:** C#, .NET 9 (`net9.0-windows10.0.19041.0`), WPF, [WPF-UI](https://github.com/lepoco/wpfui)
- **Libraries:** `Microsoft.Data.Sqlite`, `NAudio.Wasapi`, `DiscordRichPresence`, `QRCoder`
- **Testing:** xUnit (`TempoDesktop.Tests`)

## Building & Testing

Requires the **.NET 9 SDK** on Windows:

```bash
dotnet build TempoDesktop.sln
dotnet test TempoDesktop.sln
```

## License

Released under the [MIT License](LICENSE).