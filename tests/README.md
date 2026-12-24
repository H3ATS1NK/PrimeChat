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

- Add `-ImGuiDirectory "$env:APPDATA\XIVLauncher\addon\Hooks\dev"` to run the installed UI offscreen with compatible, trusted Dalamud libraries. This works even when the game is closed. No plugin reload or diagnostics switch is needed.
- Omit `-LauncherDirectory` to skip reading local logs and history.
- Add `-NamesFile <path>` for the private terms check described in [ReleaseCheck](ReleaseCheck/Program.cs). Keep that file outside the repository.
- Each run writes a Markdown summary, TRX results and any binary test output under `tests/TestResults/<timestamp>/`. The offscreen libraries can take about 160 MB per run. You can remove the generated `binary` subfolder after verification and keep the reports. A failure returns a nonzero exit code. Check **REVIEW** and **SKIP** entries before relying on the result. Keep raw test outputs local because they can include machine paths.

## What each run proves

| Run | Coverage |
| --- | --- |
| Core | Existing rules, settings, rendering logic and source safeguards |
| Simulation | Compiles production player actions, chat sender, history writer, duty detection and native chat hiding with simulated services. Checks names and worlds, temporary target changes, party HUD order, failed sends, payload order, deletion, restart, zoning, PvP, HUD rebuilds and native chat restoration. Disk tests use disposable folders. |
| Installed | Compares the copy's SHA-256 with the selected DLL, checks its manifest and release restrictions including account ID references, and exercises managed session, availability and writer code. |
| Offscreen | Runs the actual installed ChatUi and ImGui draw code in a separate process with a fake chat host. Checks message wrapping at two widths across five themes, all six player action requests, PvP and zoning restrictions, map and URL clicks, keyboard input and controller navigation. |
| Live observations | Reads the current Dalamud log and local history with shared read access. Reports aggregate warnings, errors and channel counts since a completed load after the file timestamp. No player names or message contents are copied into the report. |

Simulation and Installed share the session cases. These cover tells, local privacy, battle lines, scene export, links, automatic channel changes, controller input and UTF-8 splitting. Avoid adding their counts as unique tests.

## How offscreen testing works

The offscreen process creates its own ImGui context without a platform backend or a visible window. The pointer and key events go only to this context. Controller frames come from the fake host. The tests inspect draw data, layout runs, menu labels and actions sent to the fake host. Menu and settings label checks use temporary files containing synthetic UI text. Other cases run the real settings loader on disposable profiles and create the Windows Forms desktop chat on a separate STA thread. The form stays hidden. Direct control events only reach a test queue. These checks require the Windows Desktop runtime and the trusted Dalamud folder's Newtonsoft.Json assembly. Test messages never enter FFXIV. The program does not instantiate the plugin entry point.

Four styles render the main chat window. Legacy draws the actual feed directly because the Legacy tab strip waits for the game's font service. The sandbox uses ImGui's default font and no game textures. The tests cannot verify the final pixels on your display.

## Reproduce the official builder's Windows Forms restore

Plogon currently runs the .NET 10.0.405 SDK in Linux and supplies the 10.0.0 desktop reference pack for net10.0.
The SDK normally looks for 10.0.16. The project selects the available compile-time reference pack when
`IsPlogonBuild` is true. Both builds include the desktop window and use the runtime provided by Dalamud.

For a matching check, use a fresh Linux checkout, an empty NuGet cache and a local-only feed with the
[builder's packages](https://github.com/goatcorp/Plogon/blob/f50527a022746f75d7df9922b94a9620f2b63a23/Plogon/BuildProcessor.cs#L61-L100).
Include the root lock file's dependencies, Dalamud.NET.Sdk 15.0.0 and the .NET Core, ASP.NET Core and Windows Desktop
10.0.0 reference packs. Exclude newer desktop packs so that an online restore cannot conceal a missing dependency.

```bash
dotnet build -c Release -o "$output" -p:DalamudLibPath="$dalamud/" -p:IsPlogonBuild=True
```

Set `output` to an empty folder outside the checkout and `dalamud` to the API 15 development directory.
Verify the lock file is unchanged and check the package in `$output/PrimeChat/latest.zip` with ReleaseCheck.
Recheck those versions when the upstream builder changes.

## Remaining in-game observations

The fake services record calls and use markers for link payloads. They cannot validate native game layouts, server delivery or physical input routing. The log timestamp alone cannot identify the exact assembly running in memory, and an empty battle sample cannot prove a fight occurred.

- Open the native menu for nearby and distant party members. Verify the player, available commands and unchanged target. Check the explicit Target action separately.
- Check real tell delivery, links, keyboard and controller focus, and existing tabs and settings.
- Check duty transitions and PvP restrictions. Verify that battle lines remain visible during play and stay out of newly saved history.
- Confirm that unloading restores native chat and that reloading restores expected conversations.

## Reviewing chat delivery and window lifetime

Start with the invariant you want to check. The tests use synthetic messages, and the game-facing calls in the simulation have test doubles.

| Question | Implementation | Regression tests |
|---|---|---|
| Can a missing world resolve to a namesake? | [TellTarget](../Core/Outgoing.cs) requires an explicit world. [InputFocus](../Game/InputFocus.cs) preserves the game target. [DeliveryChecks](../Core/Delivery.cs) checks for a public world. | [Native tell handoff](PrimeChat.Offscreen/AuditCases.cs), [typed messages](PrimeChat.Tests/OutgoingTests.cs) |
| Could part two go to another destination? | [AddressedPost](../Core/AddressedPost.cs) adds the same destination to both parts. [InputBar](../UI/InputBar.cs) requires two confirmations. | [ImGui split controls](PrimeChat.Offscreen/AuditSplit.cs) |
| What if a target changes after confirmation? | [ChatEnvironment](../Game/ChatEnvironment.cs) observes session and party changes. [ChatSender](../Game/ChatSender.cs) checks the revision, reply, age, item, phrase and flag again immediately before dispatch. [DesktopWindowHost](../Game/DesktopWindowHost.cs) also checks its cross-thread handoff. | [Simulated dispatch](PrimeChat.Playtests/BridgeTests.cs), [routing and payloads](PrimeChat.Tests/DeliverySafetyTests.cs) |
| Which links are eligible? | [Item lookup](../Game/ChatPayloads.cs), [phrase identities](../Core/CompletionIndex.cs) and [lookup rules](../Core/CompletionLookup.cs) determine eligibility before encoding. A stateful link that cannot be preserved stays in the game input. | [Game box](PrimeChat.Tests/GameBoxTests.cs), [phrases](PrimeChat.Tests/AutoTranslateTests.cs) |
| Does changing the menu style affect the chat? | [ConfigurationWindow](../UI/ConfigurationWindow.cs) owns the opt-in. [ThemeEngine](../UI/ThemeEngine.cs) returns one disposable style per window. [OverlayWindow](../UI/OverlayWindow.cs) pairs the top-level calls for transient overlays. | [Configuration style and recovery](PrimeChat.Offscreen/WindowTests.cs) |
| Do private messages enter a scene export? | [RpSceneExporter](../Core/RpTools.cs) excludes tells by default. The export dialog resets consent each time. | [Plain and Markdown exports](PrimeChat.Tests/RpToolsTests.cs) |

A successful call to the native chat entry point only establishes handoff. Test real delivery with a willing partner using supported input. Compare native and Prime Chat behavior in a dungeon, an alliance, and each accessible field operation. Confirm the recipient, native refusals, final rendered link and absence of duplicate sends. Never send deliberately invalid payloads.
