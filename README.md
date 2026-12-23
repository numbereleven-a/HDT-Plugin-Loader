# HDT-Plugin-Loader

[**Русская версия**](README.ru.md)

HDT-Plugin-Loader is a lightweight portable launcher for [Hearthstone Deck Tracker](https://github.com/HearthSim/Hearthstone-Deck-Tracker) that restores plugin support on HDT 1.61+ after official plugin loading was removed on November 30, 2026.

It is intended for the Windows x64 version of HDT.

## Features

- Runs existing HDT plugins without recompiling them
- Restores the `PLUGINS` menu in the HDT top bar with each active plugin's menu items
- Built-in **Manage Plugins** window (live enable/disable, plugin settings button, rescan, log shortcut)
- Restores legacy HDT APIs (`IPlugin`, `API.Core`, `API.GameEvents`, `PredamageInfo`, `ActionList`) via a runtime compatibility shim and cached assembly rewrite
- No administrator privileges required and no background daemon left running
- Survives HDT auto-updates (Velopack) and automatically re-attaches plugins after HDT finishes updating (with an option to cancel or launch without waiting)
- Never injects into or modifies `Hearthstone.exe`
- Reads standard `%APPDATA%\HearthstoneDeckTracker\Plugins` (plus an optional `Plugins` folder next to `HDT-Plugin-Loader.exe`) and preserves existing plugin configs
- Optional desktop shortcut, Windows startup integration, automatic restart when HDT is already open without plugins, and GitHub update check
- English and Russian interface

![Restored PLUGINS menu in Hearthstone Deck Tracker](docs/plugins-menu.png)

## Tested Plugins

Confirmed working on HDT 1.61.3+ with unmodified plugin `.dll` files:

- [HDT-Show-CardStats](https://github.com/numbereleven-a/HDT-Show-CardStats) — enlarged minion stats overlay and strongest minion tracker for Battlegrounds
- [HDT-Highlight-Minion-Type](https://github.com/numbereleven-a/HDT-Highlight-Minion-Type) — highlights selected minion types in the Battlegrounds tavern
- [HDT-HistoryCombatSimulation](https://github.com/numbereleven-a/HDT-HistoryCombatSimulation) — Battlegrounds combat simulation history and anomaly tracker
- [HDT-TurnWarning](https://github.com/numbereleven-a/HDT-TurnWarning) — turn start, recruit phase, and combat notifications when Hearthstone is unfocused
- [HDT-OpponentMemory](https://github.com/numbereleven-a/HDT-OpponentMemory) — opponent tavern tiers, encounter tracking, and last opponent damage indicator
- [HDT-Show-Ping](https://github.com/numbereleven-a/HDT-Show-Ping) — in-game Hearthstone server latency and region overlay

Other legacy HDT plugins implementing `IPlugin` and using standard HDT APIs are also supported.

## How it works

HDT-Plugin-Loader starts `HearthstoneDeckTracker.exe` using the built-in .NET Framework `AppDomainManager` mechanism and exits immediately after launch.

1. Before launching HDT, the loader ensures a tiny bootstrap assembly (`HdtPluginBootstrap.dll`, ~8 KB) is present in HDT's `current\` directory (if a Velopack update replaced `current\`, it is restored automatically).
2. Immediately on HDT startup, the bootstrap clears its startup environment variables so HDT's updater and child processes never inherit them.
3. Once HDT finishes initializing, `HdtPluginHost.dll` installs Harmony hooks to restore `GameEvents`, rewrites legacy plugin references to `HdtPluginApiShim.dll` into a local cache, loads enabled plugins, adds the `PLUGINS` menu to HDT, and runs the 100 ms `OnUpdate()` loop.

Plugin enable/disable states are stored in `%APPDATA%\HearthstoneDeckTracker\hdt-plugin-loader.json` (HDT's own `plugins.xml` is only read once on first launch and never modified).

## Installation

Download the ZIP from the [latest release](https://github.com/numbereleven-a/HDT-Plugin-Loader/releases/latest).

> [!IMPORTANT]
> **Before extracting the ZIP**, right-click it and open **Properties → General**. If you see **Unblock**, check it and click **OK**. Do this for updates too. Otherwise, Windows may block the loader DLLs and HDT may open without the **PLUGINS** menu.

1. Extract all files from the `.zip` archive into any convenient folder (do not separate `HDT-Plugin-Loader.exe` from its `.dll` files).
2. Place your plugin `.dll` files into `%APPDATA%\HearthstoneDeckTracker\Plugins` (or into a `Plugins` folder next to `HDT-Plugin-Loader.exe`).
3. Run `HDT-Plugin-Loader.exe` to start Hearthstone Deck Tracker with plugins enabled.
4. Open the **`PLUGINS`** menu in HDT's top bar to configure or toggle plugins.

### HDT opens without the PLUGINS menu

1. Exit HDT completely, including from the system tray.
2. Unblock the release ZIP as described above and extract it again, replacing the loader files. Unblocking the ZIP alone won't change files you already extracted.
3. Start `HDT-Plugin-Loader.exe` again.

If the menu is still missing, check `%LOCALAPPDATA%\HDT-Plugin-Loader\logs\bootstrap.log`. Error `0x80131515` for `HdtPluginHost.dll` can indicate that Windows blocked the file.

If only one plugin is missing, check **Properties → Unblock** on that plugin's DLL. Only unblock files from sources you trust.

## Configuration & Usage

- **Manage plugins inside HDT:** `PLUGINS -> Manage Plugins...`
- **Open loader settings:** `PLUGINS -> Loader Settings...` inside HDT, hold **Shift** while launching `HDT-Plugin-Loader.exe`, or run `HDT-Plugin-Loader.exe --settings`.

Available loader settings:

- The loader checks GitHub for a new loader version when you open Settings. Click **Check for updates** below the loader name to check again. If an update is available, click its version to open the release page.
- The GitHub link opens the project repository. Hover over the link to see its QR code.
- The Donate button opens the Boosty and Telegram Wallet donation options.
- Create a desktop shortcut (`HDT + Plugins`)
- Start HDT with plugins at Windows startup *(tip: disable HDT's own "Start with Windows" setting so HDT does not start without plugins)*
- Automatically restart HDT if it is already running without the loader
- Check for HDT updates on quick launch and when launching from Settings (enabled by default)
- Automatically re-attach plugins after HDT auto-updates (enabled by default; shows a cancellable progress window if Velopack `Update.exe` runs later during a session)
- Select the HDT executable in the installation root or in `current`. The loader also resolves saved paths from older installations after migration.
- Interface language (`Auto` / `English` / `Русский`)
- Clean up HDT integration (disables loader autostart and removes `HdtPluginBootstrap.dll`)

### Command-line options

| Flag | Action |
| --- | --- |
| *(none)* | Launch HDT with plugins (focuses HDT if already attached; asks to restart if running without plugins) |
| `--settings` / `--ui` | Open the Launcher Settings window |
| `--restart` | Restart HDT with plugins without prompting |
| `--manage` | Open the Manage Plugins window inside running HDT |
| `--wait-update` | Wait for HDT's `Update.exe` to finish and re-attach plugins automatically |
| `--uninstall` | Disable loader autostart and remove `HdtPluginBootstrap.dll` from HDT |

## Notes & Troubleshooting

- Requires Windows x64 and 64-bit Hearthstone Deck Tracker (.NET Framework 4.7.2).
- Compatible with `HDT-HS-Reconnector` (avoid enabling overlapping overlay features at the same time, such as `OpponentMemory` + built-in Last Opponent or `ShowPing` + built-in Ping).
- Diagnostic logs are written to `%LOCALAPPDATA%\HDT-Plugin-Loader\logs\host.log` (also accessible via **Open Log** in `Manage Plugins...`).
- For Velopack installations, the loader verifies the package SHA-256, applies the update through `Update.exe`, and starts HDT with plugins. You can also skip the update.
- For older Squirrel installations, choose **Download Installer**, run the official `HDT-Installer.exe`, then close HDT and reopen the loader. You can also launch without updating.

## Building from source

Requires the .NET SDK (HDT does not need to be installed to build or run unit tests):

```powershell
dotnet build HDT-Plugin-Loader.sln -c Release
dotnet test tests\HdtPluginLoader.Tests\HdtPluginLoader.Tests.csproj -c Release
powershell -ExecutionPolicy Bypass -File scripts\Build-Release.ps1 -Version 1.3
```

The release script uses copies of `0Harmony.dll` and `Mono.Cecil.dll` without local debug paths from project release 1.1.1. It downloads the archive on first use and verifies its SHA-256. To skip the download, pass the archive path with `-DependencyArchive`. The script runs tests with the release binaries and verifies the file list and hashes in the final ZIP.

## Download

[![GitHub Latest](https://img.shields.io/github/v/release/numbereleven-a/HDT-Plugin-Loader)](https://github.com/numbereleven-a/HDT-Plugin-Loader/releases/latest)
[![GitHub Downloads](https://img.shields.io/github/downloads/numbereleven-a/HDT-Plugin-Loader/total)](https://github.com/numbereleven-a/HDT-Plugin-Loader/releases)

## License

[MIT](LICENSE)

## ☕ Support development

If you find this project useful, you can support its continued development.

- **Boosty** — [boosty.to/numbereleven](https://boosty.to/numbereleven)
- **Telegram Wallet** — USDT on the TON network

![TON wallet QR code](.github/assets/TON.png)

~~~
UQCPR4mSZ_FgQ54Ng-0pHg8ZuBA3OtPQFccw9CKCyFGWBPFU
~~~

Thank you for your support!
