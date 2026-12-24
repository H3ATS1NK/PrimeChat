# Prime Chat

[![Join the Discord](https://img.shields.io/badge/Discord-Join%20the%20community-5865F2?logo=discord&logoColor=white)](https://discord.gg/aBRtM2QcDZ)

Prime Chat replaces the FFXIV chat window with resizable text, channel colours, searchable history and tabs for
individual conversations. Use a keyboard, mouse or controller. Type `/pchat` to toggle the window or
`/pchat settings` to change it.

**Before you start**, Prime Chat saves chat locally by default, including tells. Characters that use the same
plugin configuration share that history. To exclude tells or disable saving, open **Settings > History**.
See [Privacy](#privacy) for retention, exported scenes and deletion.

See [Install](#install) for the public release. To [report a problem](https://github.com/H3ATS1NK/PrimeChat/issues),
include the plugin version, the steps you took and what happened. Remove player names and private messages
from screenshots and logs. Prime Chat is unofficial and has no affiliation with Square Enix.

## What it does

- **Readable feed**
  - **Visual Styles & Recolour Studio**: Choose **Aether Glass**, **Chronicle**, **Tomestone HUD**, **Storybook** (RP), or **Legacy**, with a two-colour Accent/Surface picker, auto-contrast, optional style-matched icon packs, and a guided setup wizard (`/pchat setup`).
  - **Storybook Roleplay Mode**: One-click **RP** toggle (`/pchat rp`) with **Casual**, **Formal**, and **Romantic** moods, quote highlighting, dimmed `(( OOC ))`, per-speaker tints, Privacy Veil, Scene Focus partner pinning, Scene Export, and an RP quick composer with a 500-byte sentence splitter.
  - **Detached Secondary Windows & Drag Selection**: Detach extra tabs into independent floating windows, click and drag across lines to copy text, and click achievement links.
  - Resizable window with its own font and font size (Dalamud font atlas, 12-40 px, plus per-tab overrides).
  - Each channel has its own colour. By default these are the colours from the game's Log Window settings, and you can
    change any of them.
  - Sender names are bold and coloured. Timestamps are optional (Local, Server ST, or Eorzea ET; 24 h, seconds optional). Player names support **Follow game** and initials formats.
  - Discord's text marks show as styling: `*bold*`, `_italic_`, `__underline__`, `~~strikethrough~~`, and "speech in
    quotation marks" in italics. Links are never touched, and the line you send is what you typed. Switch it off in
    Settings > Text & Window.
  - In say, party, alliance, FC, linkshell, PvP team, novice network and tells, a line wrapped in single stars,
    such as `*She would walk away*`, keeps the sender's name in normal chat. In RP mode with text marks on,
    the action appears in bold on its own. Right-click it for the player's menu or hover over it in the desktop
    window to see who wrote it. Double stars like `**bold**` keep the sender in both modes.
  - Pick a colour for your own say and tell lines (Settings > Channel Colours) and one for each tell partner (right-click their
    tell tab).
  - Lines in a row from the same sender are grouped: the name shows once, and the next lines start right under the
    first line's text, each with its own time. Date lines separate the days.
  - Party and alliance names show in their role colour with the job's short name or icon (Settings > Text & Window >
    Party), and alliance lines show `(A)`/`(B)`/`(C)` letters. Entering a duty shows one local line, "Entering <duty>.", which is never sent.
  - Spam control per category (loot, loot rolls, combat, crafting, gathering, progress, emotes, NPC, login/logout,
    recruitment): show it, fold it into one "12 loot messages" line (click to expand) or hide it.
  - A "new" marker shows where your unread lines start, and lines that mention your name are highlighted.
  - The feed scrolls by itself until you scroll up. A "Newest (N)" button then takes you back to the newest line.
  - The window can dim when idle.
- **Tabs and filters**
  - One-click preset tabs: General, Party, Alliance, Raid, Free Company, Linkshells / CWLS, Tells, System / Loot,
    Combat. The default tabs are General, Party, FC, LS, Tell and Sys, each as wide as its name.
  - Each tab is a set of channels plus optional sender source filters and include or exclude rules on the text or the sender (plain text or
    regex). Right-click a tab to clear its visible lines without deleting saved history.
  - Tabs show unread counts and can be reordered.
  - A tell from someone new can open a tab just for them (up to a cap you set).
  - Everything is set up in one settings window.
- **Search**
  - Full-text search (case-insensitive) across this session and the saved history.
  - Filter results by channel, sender and date. Click a result to see it in context (the lines around it).
  - A quick filter (Ctrl+Shift+F) shows only the lines of the current tab that contain some text.
- **History between sessions**
  - Saved as JSON-lines files in the plugin's config folder, local only.
  - Files rotate by day and size. The total size and the number of days kept are capped, and you can change both.
  - The last N lines are put back into the chat when the game starts.
- **Clickable links**
  - Items: hover for the game's own item tooltip (including what other plugins add) or Prime Chat's card. Right-click to link in chat, **Try on**, **Compare**, **Search for item**, **Search recipes using this**, copy name, or search history. The game's own "Link" also inserts directly into Prime Chat's input.
  - Open a map flag or choose **Link in chat** to attach the selected location. Select the location again if the flag changes.
  - The item picker checks the item and its quality against game data. For ambiguous auto-translate phrases, press **Tab** and choose the intended entry again. Quest, status and Party Finder links stay in the native editor when composing.
  - Quests & statuses: hover status links for icon and description tooltips; click quest links to open in the Journal.
  - Players: right-click to send a tell, open their tell tab, **Examine**, **View Adventurer Plate**, **View search info**, **Target**, copy the name, or show only / hide this player in the tab.
    Choose **Invite to party** to ask the game to invite that player. **Game player menu...** opens the game's own
    menu for a nearby player or a party member the game can identify. Choose **Add to Friend List**, **Add to Blacklist**,
    mute or party management there when the game offers them. Only **Target** changes your target directly.
    Player actions are hidden in PvP and while changing areas. You can still copy names, search and filter chat.
  - Web addresses: open in your browser after a confirm that shows the real address.
  - Party Finder listings: open the listing in the game's Party Finder, as in the game's chat. Listings saved in the
    history before this version stay text.
  - Other plugins' links: a click hands the link to the plugin that made it, as in the game's chat. Lines put back from
    the history show them as plain text.
  - Any message can be copied.
- **Sending**
  - For a tell, select a recent partner or enter `First Last@World`, including on your own world. A suggested world only takes effect when you choose it. If the game needs to resolve a target such as `<t>`, use its own chat box.
  - **Split post** works on ordinary RP text. Review the destination at the start of each part. Each part needs its own confirmation. Slash commands stay intact. If a link would be lost or the post needs more than two parts, edit it before splitting.
  - The input box uses the game's own chat processing for `/commands`, `/tell`, `/p`,
    `/fc`, `/l1`, `/cwl1` and so on. Sending a channel command alone switches the channel; `/clearlog` clears the active tab. Press **Tab** for auto-translate phrases (green/red brackets; search them or pick a category, including jobs, places and actions) or `/command` completion, and `Ctrl+R` to cycle through recent tell partners.
  - It has a channel picker (showing custom Linkshell and CWLS names), a tell target, input history (Up / Down), and remembers the last channel used in each tab.
    The picker shows the channel as its short tag (S, FC, LS1, T); a click opens every channel in a tray. Settings >
    Text & Window > Layout can show the full name instead.
  - `/dice` and `/me waves` follow the focused conversation in both the chat window and desktop window.
    On a mixed tab like General or Raid, use the channel picker to choose a conversation shown in that tab.
    Rolls support Party, Alliance, Free Company, PvP Team, LS and CWLS. Use `/random 20` for a nearby roll.
  - `/l` and `/cwl` use the focused linkshell of that kind or the window's remembered slot.
    Explicit destinations like `/dice l1 20`, `/p hello` and `/cwl4 hello` take priority. Ordinary text still uses the picker.
  - `/me waves` in say is sent as the game's `/em waves`. In a tell, party, FC or linkshell it is sent there as
    `*waves*`, so it stays in that conversation.
- **The game's chat window is hidden while Prime Chat is open** (on by default; you can turn it off in the settings).
  - Optional, off by default: **Scoot HUD elements beneath Prime Chat** (Settings > Input & Pad, under Native chat) moves the game's
    HUD parts, corner prompts and tooltips that sit under Prime Chat to the other side of the screen, and puts them
    back when Prime Chat moves or closes, when HUD Layout opens, on logout and on unload.
  - In field operations, use the game chat box for tells and replies. The native editor also keeps control of special tell targets in duties. Prime Chat remains available for regular channels with confirmed membership.
  - If you lose your group, change areas or receive another tell while a reply is waiting to go out, check the destination before confirming again. A dropped line is never retried automatically. Use **Up** to recall it in the main window.
  - It comes back when Prime Chat is closed, collapsed, disabled or unloaded, and after logout.
  - In group pose Prime Chat stays on screen, so you can keep typing emote commands. Turn off Settings > Input & Pad >
    "Keep Prime Chat on screen in group pose" to let Dalamud hide it there; the game's chat then comes back until you
    leave group pose. Your hide UI key still hides it for screenshots.
  - In cutscenes Prime Chat stays on screen too. Turn off Settings > Input & Pad > "Keep Prime Chat on screen during
    cutscenes" to hide it there until the cutscene ends.
  - In cutscenes and with the UI hidden, the game hides its chat itself. Prime Chat waits a moment after the UI
    returns before hiding the game's chat again, so it does not flash.
  - If the game's own chat input gets the keyboard while Prime Chat is not drawn, the game's chat is shown: you never
    type into a hidden box.
- **Custom looks or the game look**: pick from **Aether Glass**, **Chronicle**, **Tomestone HUD**, **Storybook** (RP with **Casual**, **Formal**, and **Romantic** moods), or **Legacy** (the dark panels and gold headings of the game's own windows), and recolour accent/surface tints anytime. Chat text keeps the channel colours, item names use rarity colours, and optional style-matched icon packs can replace default game glyphs.
  - **Settings and setup** follow your Dalamud style by default. Turn on **Use chat theme in settings and setup** for matching menus. Type `/pchat accessible` to restore Dalamud styling for those two windows while keeping your chat layout, colours and RP mood.
  - "Game font for the tab row, its menus and the headings" (on by default) uses the game's Axis font there. Chat
    lines, the input and the buttons under the chat use the chat font you choose.
  - Options: compact lines, dimmer standard emotes, hide the title bar (its buttons move to the end of the tab row),
    the tab row at the top or the bottom (right above the input box), no border around the window, lock window position and size, click-through, dim while the
    mouse is elsewhere.
- **Mentions and tells**
  - Lines with your name (optionally your last name too, and extra words you choose) are highlighted, with an
    optional sound.
  - An incoming tell shows "Tell from ..." with Reply and Seen buttons under the chat until you have seen it, with an
    optional sound. It gets its own row, so it never hides an error or a hint.
  - When the tell tab limit is reached, a short notice says so once per person.
  - Close a tell tab with its ×, or with Ctrl+W (R2 in controller mode) while the input box is empty. A closed tell
    tab hides, and unpinned tell tabs hide when you log out. The next tell with that person, sent or
    received, shows the tab again as you left it, with its earlier lines. Pin a tab (right-click it) to keep it open.
- **Pop out**: with two or more monitors and Dalamud's multi-monitor windows on, Prime Chat can get its own window that
  you can drag anywhere, also to another monitor. It remembers where it was in both places. If multi-monitor windows are turned off while it
  is popped out, it moves back into the game window by itself.
- **Desktop window**: chat in an ordinary Windows window that you can move anywhere, even with one monitor
  (`/pchat popout`, or **Settings > Open the desktop window**). Pick a tab at the top, tick **Always on top** if you
  want it over the game, choose the channel at the bottom left, type and press Enter. Closing it never affects the
  game, and it remembers its position, size, and **Always on top** state across reloads (`Ctrl+Tab`, `Alt+1..9`,
  the channel shortcuts, `Ctrl+R`, `Up`/`Down` history, and `Ctrl+Up`/`Ctrl+Down` channel cycling work there too). On a tell tab, the × beside
  the tab picker or `Ctrl+W` closes it, as in the chat window; right-click the picker to pin or close it.

## Install

### Choosing a build

This branch contains the 0.4.0.0 review candidate. The [public release](https://github.com/H3ATS1NK/PrimeChat/releases)
may have different player menus and history settings. Prime Chat has not yet been approved for the official listing.

Use one copy at a time. Development, custom repository and official testing builds use the same internal name,
settings and history. Before switching, close the game and back up the `PrimeChat` folder and the adjacent `PrimeChat.json` file described under [Privacy](#privacy).
Disable the previous copy before loading another. Check the version and source in the plugin installer.
If changing feeds, disable the old feed for this plugin where possible. Disabling a whole repository affects
updates for its other plugins too.

### Public release via the custom repository

1. In game, type `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, paste this address into the empty box, click the **+** button, make sure
   **Enabled** is ticked on the new row, then click **Save and Close**:
   `https://raw.githubusercontent.com/H3ATS1NK/DalamudPlugins/main/repo.json`
   ([full guide with troubleshooting](https://github.com/H3ATS1NK/DalamudPlugins#installation-guide))
3. Type `/xlplugins`, search for **Prime Chat** and click **Install**.
4. Type `/pchat` to open it.

To remove it, open `/xlplugins`, find Prime Chat under **Installed Plugins** and click **Uninstall**. Your saved
history stays on your PC until you delete it (see Privacy below).

### Building from source

With the .NET 10 SDK and Dalamud development files installed, run the following in a separate checkout.
Building into a folder watched by Dalamud can reload a plugin during play.

```powershell
dotnet restore PrimeChat.csproj --locked-mode
dotnet build PrimeChat.csproj -c Release --no-restore
pwsh -NoProfile -File ./tests/Invoke-Playtest.ps1
```

See the [test guide](tests/README.md) for checking a trusted DLL, exercising the UI offscreen and reading local
diagnostics. The [release checker](tests/ReleaseCheck/Program.cs) also accepts the package at
`bin/Release/PrimeChat/latest.zip`. The release build needs no other Prime project.

## Commands

| Command | What it does |
|---|---|
| `/pchat` | Open / close the chat window (any word it does not know does the same) |
| `/pchat settings` (or `/pchat config`) | Settings window |
| `/pchat accessible` | Restore Dalamud styling for settings and setup, then open settings |
| `/pchat native` | Show the game chat box. Enable hiding again in Settings > Input & Pad |
| `/pchat setup` (or `/pchat wizard`) | Style and icon setup wizard |
| `/pchat rp` | Roleplay (Storybook) mode on / off |
| `/pchat focus` | Put the cursor in the input box |
| `/pchat reply` (or `/pchat r`) | A tell to whoever sent you the last tell, in the input box (nothing is sent until you press Enter) |
| `/pchat pad` | Controller mode on / off (good for a cross-hotbar macro) |
| `/pchat popout` (or `/pchat window`) | The desktop window: open / close |

The window remembers whether it was open and opens again at the next start.

## Keys

| Key | What it does |
|---|---|
| Enter (in the input) | Send (see "How it sends" below) |
| Enter or `/` (window focused) | Put the cursor in the input (`/` starts a command) |
| Esc | Leave the input (the text is kept), close search or a menu. Never closes the window. |
| Up / Down (in the input) | Lines you sent before |
| Ctrl+Up / Ctrl+Down (in the input) | Previous / next channel |
| Ctrl+Tab / Ctrl+Shift+Tab, Ctrl+PageDown / Ctrl+PageUp | Next / previous tab |
| Alt+1 ... Alt+9 | Go to tab 1-9 |
| PageUp / PageDown | Scroll a page |
| Ctrl+Home / Ctrl+End | Oldest / newest |
| Ctrl+F | Search (pressed again: back to the search box; pressed in the search box: close it) |
| Ctrl+Shift+F | Filter this tab (pressed again in the filter box, or Esc there: close it) |
| Ctrl+R | Reply to the last tell |
| Alt+S / P / A / Y / H / F / L / C / R | Switch channel, with the game's own keys: Say, Party, Alliance, Yell, Shout, Free Company, Linkshell, Cross-world Linkshell, Reply. Alt+G (Free Company) works too. Alt+L again goes to the next linkshell you are in, Alt+Shift+L to the one before. As in the game, the switch is for one message, then the channel goes back (Settings > Input & Pad > "Channel shortcuts switch for one message" to make it stay). Keys you rebound in the game's Keybind settings work too. Turn the shortcuts off in Settings > Input & Pad. |
| The game's own chat keys, pressed in the game | Open Prime Chat's input on that channel (Say, Party, Free Company, a linkshell, Reply ...), also with keys you rebound in the game's Keybind settings |
| Alt+U | Next tab with unread lines |
| Ctrl+U | Back to the "New" marker |
| Ctrl+W | Close the tell tab on screen |
| Menu key or Shift+F10 | Menu of the focused message or link |
| Mouse | The wheel scrolls, hover shows details, click opens, right-click shows a menu |

After a line is sent, the cursor leaves the box like in the game's chat, so WASD moves your character again. If you
want the cursor to stay in the box, turn on "Stay in the input box after sending" in the settings.

While the game's chat window is hidden, the game's own chat key (Enter or `/`) opens Prime Chat's input instead.
"Send Tell" and "Reply" from the game's menus switch Prime Chat's input to a tell to that player. An optional focus key
can be set in the settings.

**Pop out.** The pop-out button in the title bar, the tab row (when the title bar is hidden) or the settings gives
Prime Chat its own window. Dalamud allows this only when all three are true:
- your PC has **two or more monitors** (with one monitor, Dalamud keeps every plugin window inside the game, whatever
  the setting says);
- the game is in windowed or borderless windowed mode, not full screen;
- Dalamud's multi-monitor windows are on: `/xlsettings` > Look & Feel. No restart is needed.

When one of these is missing, the button says which one. The first pop-out goes to the middle of your other monitor;
after that Prime Chat remembers where you put it. A line under the chat confirms that it became its own window. Play in
borderless windowed mode so the game does not minimise when you click the other window. `dalamudConfig.json` is never
changed by Prime Chat.

**Diagnostics (for troubleshooting only).** Off for everyone by default. If a developer asks you to, create an empty
file named `diag.on` in `%APPDATA%\XIVLauncher\pluginConfigs\PrimeChat\` and restart the game. Prime Chat then
writes `diag.txt` and `diag.prev.txt` there (plugin version, local time, states, counts, timings, memory figures,
screen and window sizes, and the names of game windows and HUD parts; no chat text and no player names) and logs short timing lines at Debug level. Delete `diag.on` to turn it off again.

**Controller (optional).** Turn controller mode on with the gamepad button in the title bar, `/pchat pad`, or the
settings. The gamepad button shows once a controller is used this session (Settings > Input & Pad > Controller
button: Auto, Always or Never). It needs "plugin gamepad input" turned on in Dalamud's settings. While it is on:

| Button | What it does |
|---|---|
| D-pad / left stick | Move between tabs, messages, links, the input and buttons |
| A | Open: a link's menu, a folded group, a tab; on the input, the on-screen keyboard |
| B | Back |
| L1 / R1 | Previous / next tab |
| L2 | Next tab with unread lines |
| R2 | Close the tell tab on screen |
| Right stick | Scroll |
| R3 | Newest line |
| Select | Menu of the focused message or link |
| Start | Leave controller mode (on the on-screen keyboard: send) |

Every action is a single press: no double-taps and no chords. Controller mode turns itself off when the window closes,
on logout, on unload, when a cutscene starts and, if you want, when combat starts.

**Typing on the controller.** Press A on the input box, or the **Keyboard** button after it, to open the on-screen
keyboard next to the chat window. It shows where the line goes and what you typed. While it is open it has the pad:

| Button | What it does |
|---|---|
| D-pad / left stick | Move between keys (hold to keep moving) |
| A | Type the key, or press Shift, Caps, Space, Back, Send or Close |
| B | Delete the last character (hold to keep deleting) |
| Y | Space |
| L1 | Shift for the next letter |
| Start | Send the line |
| Right stick | Scroll |

It has letters, numbers, space and `- / @ ' " * , . ? ! : ; ( ) _`. The **Close** key puts the pad back on the chat
window; the keyboard stays open after a send for the next line. The mouse can press its keys too. Start on an empty
line only says so: Close, then Start, leaves controller mode.

## Privacy

**What is saved.** Chat history and exported scenes are stored under
`%APPDATA%\XIVLauncher\pluginConfigs\PrimeChat\`.

- `history\` holds local chat history shared by characters using this plugin configuration. By default it keeps
  up to 60 days and 256 MB. Change the limits or turn saving off in **Settings > History**.
- `scenes\` holds the RP transcripts you choose to export. Each export starts with private tells excluded. You can include them explicitly. The pinned filter matches character names, so check the transcript before sharing it. Delete these files separately in File Explorer.
- `PrimeChat.json` sits one folder up in `pluginConfigs` and holds settings and tabs. Some of these hold
  other players' names: a tell tab keeps the name and world of the person it is for, each tab remembers the last
  person you sent a tell to from there, and "Show only / Hide this player" saves that name as a tab rule.
- `diag.txt` and `diag.prev.txt`: only if you turned diagnostics on (see above). Versions before 0.2.0 always wrote
  `diag.txt`; an old one can be deleted.

Select **Don't save tells** in **Settings > History** to exclude new tells. Clear **Save chat history** to stop
saving new messages. Neither action erases earlier files. Scene export is a separate action and can include
messages from the current session even when history saving is off. Check the transcript before sharing it.

**How to delete it.** **Settings > History > Delete all history...** removes the saved history. It does not touch
your tabs or the names in them (above). Closing a tell tab only hides it: its name and world stay in `PrimeChat.json`
for that person's next tell (past 100 hidden tabs, the oldest go unless you changed them). A name in a rule goes when
you remove the rule. **Open history folder** shows the files. You can also close the game
and delete the `PrimeChat` folder above and `PrimeChat.json`.

**What leaves your PC.** Prime Chat has no telemetry, analytics or chat upload service. Sending a message or
requesting a player action uses the game's own systems. Opening a Party Finder listing can ask the game server
for that listing. A confirmed web address opens in your browser. Clicking another plugin's link passes its
command ID and link text to that plugin's handler. That plugin controls what happens next.

The release build has no companion input server. The desktop window runs inside the same process. Opening
the history folder launches File Explorer. Diagnostic files and Dalamud logs are local. Review them before sharing.

**How it sends.** Prime Chat sends a chat line when you type it and confirm it with Enter, or with Send or Start
on the on-screen keyboard: one press, one line, through the game's own chat entry point (the same one the game's
chat box uses). The desktop window follows the same rule. **Invite to party** asks the game to invite the named player.
**Game player menu...** leaves friend requests, blocking, muting and party management to the game's menu.
For a split RP post, check each part and confirm it separately. Prime Chat never sends a chat line on its own.

## Disclaimer

Prime Chat is unofficial and is not affiliated with or endorsed by Square Enix. FINAL FANTASY XIV is a registered
trademark of Square Enix. Use it at your own risk: third-party tools may be against the game's terms of service.

## Known limits

- **Game icons inside messages**
  - Role, job, mentor and button icons are drawn from the game's icon sheet. With Settings > Text & Window > "Draw
    game icons inside chat lines" turned off, or when an icon is not available, role, job and Novice Network icons show as a word in brackets,
    such as `[Tank]` or `[WHM]`, and other icons show nothing.
- **The on-screen keyboard**
  - It has no accented or Japanese letters.
  - It types into the line only: the name box of a tell is not typed from the pad (use a tell tab, or type
    `/tell First Last@World` and the line).
  - The channel changes with the keyboard closed.
- **The game's own chat channel** (the native box's current channel) is not changed. Each line carries its own channel
  command.
- **Combat lines**
  - Combat lines that no tab shows are kept only in a smaller separate buffer (half of "Messages kept in memory"). That
    is enough for search and for a Combat tab added later.
  - Combat and battle system messages stay out of new history and RP exports. Existing history follows your usual retention settings.
- **Gil and item loot** are told apart by the game's own loot text, in all four client languages. **Loot detection** in System
  messages uses English wording ("You obtain"). You can edit the keywords for other client
  languages.
