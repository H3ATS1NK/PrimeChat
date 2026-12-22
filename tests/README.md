# Prime Chat playtests

Run from the repository root with the .NET 10 SDK and PowerShell 7. The default run needs neither FFXIV nor Dalamud.

```powershell
pwsh -NoProfile -File ./tests/Invoke-Playtest.ps1
```

For just the new scenarios, run `dotnet test tests/PrimeChat.Playtests -c Release`. GitHub Actions runs this project alongside the existing core tests on pull requests and pushes to main.

## Check a trusted Windows build

Point the runner at the folder containing PrimeChat.dll and PrimeChat.json. This executes managed code from a copy of the DLL in a separate test process. It leaves the plugin installation alone.

```powershell
./tests/Invoke-Playtest.ps1 -PluginDirectory ./bin/Release -LauncherDirectory "$env:APPDATA\XIVLauncher"
```

- Omit `-LauncherDirectory` to skip reading local logs and history.
- Add `-NamesFile <path>` for the private terms check described in [ReleaseCheck](ReleaseCheck/Program.cs). Keep that file outside the repository.
- Each run writes a Markdown summary, TRX results and any binary test output under `tests/TestResults/<timestamp>/`. A failure returns a nonzero exit code. Check **REVIEW** and **SKIP** entries before relying on the result. Keep raw test outputs local because they can include machine paths.

## What each run proves

| Run | Coverage |
| --- | --- |
| Core | Existing rules, settings, rendering logic and source safeguards |
| Simulation | Compiles production player actions, chat sender and history writer with simulated services. Checks names and worlds, temporary target changes, party HUD order, failed sends, payload order, deletion and restart. Disk tests use disposable folders. |
| Installed | Compares the copy's SHA-256 with the selected DLL, checks its manifest and release restrictions including account ID references, and exercises managed session, availability and writer code. |
| Live observations | Reads the current Dalamud log and local history with shared read access. Reports aggregate warnings, errors and channel counts since a completed load after the file timestamp. No player names or message contents are copied into the report. |

The two playtest modes share the session cases. These cover tells, local privacy, battle lines, scene export, links, automatic channel changes, controller input and UTF-8 splitting. Avoid adding their counts as unique tests.

## In-game checks

The fake services record calls and use markers for link payloads. They cannot validate native layouts, delivery or rendering. The log timestamp alone cannot identify the exact assembly running in memory, and an empty battle sample cannot prove a fight occurred.

- Open the native menu for nearby and distant party members. Verify the player, available commands and unchanged target. Check the explicit Target action separately.
- Check real tell delivery, links, keyboard and controller focus, and existing tabs and settings.
- Check duty transitions and PvP restrictions. Verify that battle lines remain visible during play and stay out of newly saved history.
- Confirm that unloading restores native chat and that reloading restores expected conversations.
