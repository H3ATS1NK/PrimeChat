# Changelog

## 0.4.0.1

- **Roll in the focused conversation.** With the game's chat on LS1 and Prime Chat on Free Company, `/dice 20` now sends `/dice fc 20`. On mixed tabs, pick a channel shown in the tab. Explicit destinations such as `/dice l1 20` still win. Unsupported or ambiguous rolls stay unsent.
- Free Company chat remains usable during World Visit and in raids when the game hides your FC tag. Prime Chat checks for party and alliance changes before handing messages to the game.
- Asterisk emotes only hide the sender in RP mode. Scene exports exclude tells by default. Split posts keep their destination and require confirmation for each part.
- Settings and setup use your Dalamud theme by default. Use `/pchat accessible` to restore it while keeping your chat colours.

- Right-click a player name and choose **Game player menu...** for the social and party actions the game offers. Prime Chat no longer changes targets to run friend or blacklist commands, calls the mute list directly, or constructs a kick command.
- **Invite to party**, **Examine**, **View Adventurer Plate**, **View search info** and **Target** remain available outside PvP and area transitions. Nearby actions check the name and home world when clicked.
- Combat and battle system messages remain in the live feed. New history entries and scene exports skip them even with older settings. Existing history follows your retention settings.
- Chat history still includes tells by default and is shared by characters using the same configuration. Use **Settings > History** to exclude tells, stop recording or delete saved messages. Exported scenes are separate files.
- Turning off history or excluding a channel now blocks new messages immediately, even while the history writer is busy.

## 0.3.0.6

- **Alt+F switches to Free Company chat, as in the game.** It used to open the tab filter, so the game's Free Company shortcut did nothing useful in Prime Chat. The channel shortcuts now use the game's own keys (Alt+S, P, A, Y, H, F, L, C, R: C is the cross-world linkshell); Alt+G still goes to Free Company. The tab filter moved to Ctrl+Shift+F (its button is unchanged).
- **The game's chat keys work from the game.** Pressing Alt+S, Alt+P, Alt+F or any other chat channel key while playing (not clicked into Prime Chat) used to only put the cursor in Prime Chat's input, on whatever channel it was on. It now switches to that key's channel too, including keys you rebound in the game's Keybind settings, the Novice Network, PvP Team and cross-world linkshell keys.
- **Channel shortcuts switch for one message, as in the game.** Alt+S, Alt+P, Alt+F and the others now send your next line on that channel and then go back to the channel you were on, like the game's "Temporarily Switch Chat Mode" keys. The game's "Switch Chat Mode" keybinds stay switched. Prefer the old way? Turn off Settings > Input & Pad > "Channel shortcuts switch for one message, as in the game".
- **Keys you rebound in the game work inside Prime Chat.** While you type in Prime Chat, it reads your own chat keybinds from the game's Keybind settings (the default letters still work as well).
- **The desktop window has the channel shortcuts too.**
- **Alt+L cycles through your linkshells, as in the game.** Press it again for the next linkshell you are in, or Alt+Shift+L for the one before. It used to stay on the linkshell used last.
- **The settings preview of the Tomestone HUD look no longer draws a line to the top of the screen.** The "General" tab marker in the preview now stays inside the preview.

## 0.3.0.5

- **Fixed auto-translate phrases sending the wrong phrase or an empty one.** A phrase picked with Tab went out with the wrong number, so other players (and your own chat) saw a different phrase or empty brackets. Phrases now send as the one you picked.
- **Auto-translate has the game's other categories.** Classes & Jobs, Places, Mounts, Minions, Actions, Weather, Text Commands and the rest are in the picker and the search, next to the phrase categories that were already there.
- **Category headings are no longer offered as phrases**, phrases in a category are in the game's order, and a search result names its category.
- **Phrases survive the input history.** A line with auto-translate phrases brought back with Up / Down (or pasted) sends them as real phrases again, instead of as plain text with brackets.
- **Received phrases look right.** No more space inside the brackets, and a received job, place or action phrase can no longer show as `<icon(54)>...<icon(55)>`.
- **A phrase in the input box is one unit, as in the game.** Backspace on a phrase removes all of it, instead of leaving a half phrase with a stray bracket that the game then refused to send.
- **The phrase picker is easier to use.** Typing inside a category searches that category instead of leaving it, the arrow keys keep the selected line in view, "All categories" returns to the category you were in, and the picker says when the phrases are still loading.
- **Prime Chat stays on screen during cutscenes.** Before, it disappeared whenever a cutscene played, so you could miss chat until it ended. Turn it off in Settings > Input & Pad > "Keep Prime Chat on screen during cutscenes" if you prefer the old way. Your hide UI key still hides it, and controller mode switches off when a cutscene starts so the pad can advance it.

## 0.3.0.4

- **Removed the optional after-duty message.** The opt-in setting that could send a line after a duty was completed is gone, together with its section in Settings > Input & Pad.

## 0.3.0.3

- **`/pchat` hides and shows all of Prime Chat.** Closing the main window (with `/pchat` or its X) now also hides detached tab windows, instead of leaving them next to the game's chat. They come back, where they were, when you open Prime Chat again.
- **Fixed a game crash after closing Prime Chat with a detached tab window open.** Closing or collapsing the main window (for example with `/pchat`) while a detached tab window stayed on screen could crash the game a moment later, and after logging back in the detached window showed blank lines. Detached windows now keep themselves up to date when the main window is not drawn.
- **Placing map flags works on the first click.** Ctrl+right-clicking the map put `<flag>` in Prime Chat's input and moved the cursor there, so the game stopped seeing Ctrl and the next clicks on the map did nothing. The flag now goes into your line without taking the keyboard (press your chat key to send it), and clicking again doesn't stack up repeated `<flag>`s.
- **"Link in chat" on a map link links that place.** It now moves your map flag there first, instead of sending wherever your old flag was (or "No location set for map link" when you had none).
- **Prime Chat stays on screen in group pose.** Before, Dalamud hid it there and the game's chat came back. Turn it off in Settings > Input & Pad if you prefer the old way. Your hide UI key still hides it for screenshots.

## 0.3.0.2

- **Space before `/` sends as plain text.** Leaving a space before `/` (such as ` /dance`, ` /p`, ` /me waves`, or ` /clearlog`) now sends it as plain text on your active channel instead of executing a command, matching the game's chat. Input history keeps the leading space when recalled with Up/Down.

## 0.3.0.1

- **Fixed clicking tabs in custom styles.** Clicking a tab in Aether Glass, Chronicle, Storybook, and Tomestone HUD now switches immediately to the clicked tab (and clicking a tell tab's close icon no longer selects it before closing).

## 0.3.0.0

- **Five visual styles & Recolour Studio.** Choose between **Aether Glass** (frosted translucent dark panels), **Chronicle** (textured medieval journal with corner filigree), **Tomestone HUD** (clean tactical dark mode with left navigation rail), **Storybook** (dedicated roleplay mode), and **Legacy** (classic game look). Recolour any aesthetic freely with a two-colour Accent/Surface picker, curated colour presets, automatic contrast adjustment, and a guided **Style Setup Wizard** (`/pchat setup`).
- **Optional style-matched icon packs.** Five embedded crisp icon atlases can replace game default icons across tabs, channels, inline glyphs (HQ, Collectable, Link arrows, Map flag, Gil, Auto-Translate), and player status badges (Sprout, Returner, Mentor, Party Leader, RP, GM).
- **Storybook Roleplay mode & three RP moods.** Switch in and out of Roleplay mode anytime with the one-click **RP** toggle in the tab bar (or `/pchat rp`) and choose between **Casual** (warm tavern), **Formal** (gilded ballroom folio), and **Romantic** (velvet ember) moods. Includes spoken `"quote"` highlighting, dimmed `(( OOC ))` remarks, soft per-speaker tints, Privacy Veil, Scene Focus partner pinning, Scene Export, and a quick RP composer with 500-byte sentence splitting.
- **Overhauled Settings window.** New icon sidebar navigation with live style mini-preview, Recolour Studio, icon pack preview grid, and quick RP/Wizard buttons.
- **Detached secondary chat windows.** Pop any tab out into its own independent in-game chat window with per-tab styling, lock, and click-through.
- **Drag text selection, achievement links & extra player actions.** Click and drag directly across feed lines to copy selected text, inspect shared achievement links, and access expanded player context-menu actions.
- **Direct Chat, inline game graphics & shortcuts.** Seamless Direct Chat first-letter transfer, inline `BitmapFontIcon` graphics inside chat lines, `/clearlog` & channel-switch commands, `Alt+S/P/A/Y/H/G/L/R` channel shortcuts, failed-tell routing, per-tab font sizes, and 2D HUD obstacle scooting (with item/action tooltip cards clear of chat by default).
- **Optional after-duty message.** Opt-in setting (off by default in **Settings > Input & Pad > After a duty**) that can send one plain-text message (default `"GGWP"`, 3 s delay, Party/Alliance/Say) after completing a duty with other players, waiting while you type and never sending commands or running solo/with NPCs only.

## 0.2.3.0

- **The game's Link goes into Prime Chat's input.** Linking an item, map flag, quest, status or Party Finder listing
  now arrives in Prime Chat's input (Settings > Input & controller > "The game's Link puts links into Prime Chat's
  input", on by default).
- **A channel command alone switches the channel.** Typing `/s`, `/p`, `/a`, `/y`, `/fc`, `/n`, `/pt`, `/cwl1`-`/cwl8`,
  or `/t Name` without a message switches Prime Chat's channel and sends nothing (Settings > Input & controller, on by
  default).
- **Text after a link keeps its colour.** Closing `<color(stackcolor)>` chunks are tracked on the colour stack so words
  after an item link return to the channel colour.
- **Game item tooltips.** Hovering (or controller-focusing) an item link shows the game's own item tooltip by default,
  so other plugins' additions show too; switches back to Prime Chat's card in Settings > Appearance > Layout > "Item
  link hover", or automatically when the game's tooltip cannot show.
- **Alliance letters.** Alliance chat lines show `(A)`, `(B)`, `(C)` before the sender's name when read reliably from
  the game's alliance list (Settings > Appearance > Party).
- **Auto-translate and slash-command completion.** Auto-translate phrases show with green/red brackets, and pressing Tab
  in the input box opens phrase completion from the game's Completion sheet or `/command` completion for game and
  installed plugin commands.
- **More vanilla link and player actions.** Item links gain **Try on**, **Compare**, **Search for item** and **Search
  recipes using this**; quest links open in the Journal; status links show icon and description tooltips; map links
  can add `<flag>` to chat; player menus add **Examine**, **View Adventurer Plate** and **Target**.
- **Log Window and input options.** Local / Server (ST) / Eorzea (ET) timestamps, player name formats (including
  **Follow game**), real Linkshell / CWLS names in the picker, `Ctrl+R` cycling through recent tell partners,
  `/clearlog` and tab right-click **Clear tab**, per-channel notification sounds, sender source filters per tab,
  **Lock window position and size**, and **Click-through**.

## 0.2.2.0

- **The / key starts a command, every time.** Pressing / puts the / in Prime Chat's input, in front of whatever you
  type next, and the game's own chat box stays empty. A line that began with the / key but lost its / on the way is
  not sent: it stays in the box with its / back. Ordinary lines are never held.
- **Battle lines are not errors.** Defeats, revives, "calls for help" and "You sense a hostile presence!" are the
  game's battle system messages. They now show under Combat, in the game's colour for them, not as red errors.
- **Compact channel picker.** The channel shows as its short tag (S, FC, LS1, CW1, T). A click, Enter or the pad's A
  opens a tray with every channel in four short columns. Settings > Appearance > Layout > Channel picker: Short tag
  (default) or Full name.
- **Tab row at the top or the bottom.** Bottom puts the tabs right above the input box. Settings > Appearance >
  Layout > Tab row.
- **Controller button when you use a controller.** Auto (default) shows the gamepad button once a controller is used
  this session; Always and Never are there too. Settings > Input & controller > Controller button.
- **No border.** A minimal look without the line around the chat window. Settings > Appearance > Window.
- **Same-sender grouping.** Lines from one sender show the name once, and the next lines start right under the first
  line's text, each with its own time. The group window is now 60 seconds; a window still at the old 180 seconds
  moves to 60 once, and any other value stays.
- **Gil and item loot apart.** Under Loot there are "Item loot" and "Gil", each with its own tab filter and colour.
  A tab that showed loot notices shows gil too, and history that skipped loot notices skips gil too.
- **Party tags.** Party and alliance names show in their role colour with the job's short name or icon
  (Settings > Appearance > Party). Entering a duty shows one local line, "Entering <duty>.", which is never sent.

## 0.2.1.0

- **Typing on the controller.** In controller mode, A on the input box (or its **Keyboard** button) opens an
  on-screen keyboard: D-pad or left stick to move, A to type, B to delete, Y for space, L1 for shift, Start to send.
  Its **Close** key gives the pad back to the chat window.
- **Tell tabs tidy themselves.** Close a tell tab with its ×, Ctrl+W, or R2 in controller mode (the keys work while
  the input box is empty). A closed tab hides, and at logout every unpinned tell tab hides. The next tell with that
  person, sent or received, shows the tab again as you left it, in its place and with its earlier lines. Pin a tab
  (right-click it) to keep it open. A line you are typing keeps its channel and person when the tab on screen closes.
- **The desktop window closes and pins tell tabs too.** The × beside the tab picker or Ctrl+W closes the tab on
  screen; right-click the picker to pin or close it. A pinned tell tab says "(pinned)" in the picker.
- **Plain tab names, each as wide as its name.** The default tabs are General, Party, FC, LS, Tell and Sys. Tabs you
  renamed keep your names. The unread count sits above the tab's corner, so a tab keeps its width when lines arrive.
- **Discord's text marks.** `*bold*` and `**bold**`, `_italic_`, `__underline__` and `~~strikethrough~~` show as
  styling, and "speech in quotation marks" shows in italics. Text in `` `backticks` `` shows as typed, and faces such
  as `>_<` and `¯\_(ツ)_/¯` keep every character. Item, map and player links are never touched.
  Only the look changes: marks are sent as you typed them, so players without Prime Chat see them.
  Switch it off in Settings > Appearance.
- **Emotes read as prose.** In say, `/me waves` is sent as the game's `/em waves`. In a tell, party, FC or linkshell it
  is sent there as `*waves*`, so it stays in that conversation. `/me` alone and `/me motion` are still the game's own
  Me emote. In say, party, alliance, FC, linkshell, PvP team, novice network and tells, a line wrapped in single stars,
  such as `*She would walk away*`, shows in bold without the player's name. In the chat window its right-click menu
  holds the player's menu; in the desktop window, point at it to see who wrote it. Custom emotes (`/em`, and `/me` in
  say) still start with the player's name.
- **Party Finder links open.** Click one and the game's Party Finder shows that listing, as in the game's chat.
  Listings saved in the history before this version stay text.
- **Other plugins' links work.** Click one and the plugin that made it acts on it, as in the game's chat. Lines put back
  from the history show them as plain text.
- **Icons as words.** A role, job or Novice Network icon inside a message shows as a grey word in brackets, such as
  `[Tank]`, `[WHM]` or `[Mentor]`. Other icons still show nothing.
- **Your colours.** Pick one colour for your own say and tell lines (Settings > Colours) and, apart from it, a colour
  for a tell partner's tells (right-click their tell tab). Seen on this PC only.
- **Tidier lines.** Times take one column, so channel tags line up from line to line.

## 0.2.0.0

Everything new since 0.1.2, the last public version:

- **Send Tell from the game's menus.** "Send Tell" from the Friend List, party list, target menu or nameplates now
  starts a tell in Prime Chat's input box. Nothing is sent until you type your line and press Enter.
- **Player menu.** Right-click a name in chat for **Invite to party**, **Add to Friend List** and **Add to
  Blacklist**. Each runs the game's own action, and only when you click it. Add to Friend List and Add to Blacklist
  work when the player is nearby: Prime Chat targets them for a moment, runs the game's command, then puts your
  previous target back.
- **Tells reach the right person.** Every line remembers the sender's home world, so replies and tell tabs never go to
  someone with the same name on another world, also after a restart.
- **Safer Enter.** Holding Enter no longer sends a line twice, and a line the game never got says "Not sent".
- **Smoother.** No long pause when you resize the window, change settings or switch tabs; settings save in the
  background; start-up work is done before the window first draws.
- **Title screen.** The chat window no longer shows on the title screen or at character select.
- **Desktop window** (`/pchat popout`). Remembers its place, size and Always on top; uses your colours, timestamps,
  spam folding and day dividers; Ctrl+Tab, Alt+1..9, Ctrl+R, Up / Down history and Ctrl+Up / Ctrl+Down work there.
- **New option, off by default: Scoot HUD elements beneath Prime Chat** (Settings > Input & controller, under Native chat). It moves game
  HUD parts and tooltips that sit under the chat window to the other side of the screen, and puts them back.
- **History.** A line counts as saved only once it is on disk; a full disk shows an error instead of losing lines.
- **Smaller fixes.** Web addresses next to Japanese brackets, the same item linked twice in one line, B closes the
  small menus on a controller, Esc in the tell-name box.
- **Privacy.** The README now says that tell tabs keep the names of the people they are for in `PrimeChat.json`.
  Troubleshooting files are only written if you turn them on (see the README).

Changes for this release on top of 0.1.8.13: the HUD scoot is off (turned off once for existing settings; you can
switch it back on); the test window, the companion link and the developer diagnostics are not part of the release
build; the description says plainly what Prime Chat sends.

## 0.1.8.13

- Prime Chat is no longer drawn while no character is logged in (title screen, character select, loading in); it comes back by itself after login. The settings window stays reachable. History and diagnostics are unaffected.
- The game's small text tooltip ("Tooltip") now steps to the opposite side of the screen when it would be drawn under the chat window, like the item and action detail tooltips already did (same setting: scoot HUD elements beneath Prime Chat). It moves only while it overlaps. The diagnostics list the names of any other game parts seen under the window and left alone.
## 0.1.8.12

- Diagnostics only (stall monitor): the runtime's own garbage-collection events (GC keyword, Informational level, this process only) give, for every collection of generation 2: the reason (an induced GC.Collect, a large-object or small-object allocation, low memory ...), blocking or background, the stop-the-world pause, and whether the game thread triggered it; each finished blocking one is logged, the last 50 and a tally by generation, reason and type are in diag.txt. The handler builds no strings; the listener is disposed first on unload.

## 0.1.8.11

- Diagnostics only (stall monitor): a stall caused by a full collection now shows the size of each memory generation before and after it (large object heap included), fragmentation, pinned objects and memory load; a once-a-minute line (process allocation rate, collections, heap) and Prime Chat's own allocation rate on the game thread; full blocking collections per hour. Nothing forces a collection.

## 0.1.8.10

- Stall monitor: a slow frame rate is no longer reported as a stall. A gap counts only when it is over 50 ms and at least twice the usual gap; the others are only counted.

## 0.1.8.9

- Diagnostics only: a stall monitor (Shared/StallMonitor.cs) times the gap between game updates (about 45 ns per update).
  A gap over 50 ms is logged once (at most one line per 2 s) and kept, with the last 20, in diag.txt: how much of it was
  Prime Chat's own update and draw, the garbage-collection pause and collections inside it, assemblies loaded inside it,
  and the last collection's kind and heap size. Only the runtime's own counters are read, never other plugins' code or state.

## 0.1.8.8

- Load-time smoothness: the code the first frame update and the first draw really call is now compiled in the
  background before they run (a call-graph walk; about 1,350 methods for the update and 1,500 for the draw, a fraction of
  a second offline). The first update waits for it, at most 5 s, and the first draw at most 8 s (the game's own chat
  stays visible meanwhile). Chat lines that arrive meanwhile are still captured at once; only the window's work is
  delayed. Diagnostics show when each part was ready and how many updates were held.

## 0.1.8.7

Freeze sweep: less work on the game's thread when you change something.

- Changing a setting that does not alter how lines wrap (colours, spam, most toggles) no longer re-measures the whole
  feed. A resize or a change that does alter wrapping keeps drawing the old layout and re-measures the newest lines
  first, a few milliseconds per frame, so a full tab never costs one long frame.
- Renaming or recolouring a tab, or changing its display flags, no longer re-checks both logs against every tab; only
  tabs whose channels, rules or tell partner changed are re-routed.
- The settings file is serialised on the game thread but written by a background writer (latest write wins, the
  unload save stays synchronous); the first save is warmed up at load. Diagnostics show the write time separately.
- The first companion/pop-out connection no longer pays the one-time JSON set-up on the game thread, and its backlog
  sorts only the newest lines. Opening a link, the history folder or the companion no longer waits for the shell.
- Diagnostics: the previous session's diag.txt is kept as diag.prev.txt, so a stall from before a reload can still be read.

## 0.1.8.6

- /pchat popout wpf now opens the real Prime Chat window as an ordinary Windows window beside the game (opt-in; the
  game window and the other desktop window are unchanged): tabs with unread counts, coloured lines, search with "Older
  history", channel and tell box, input history. It lives on its own thread, draws in software and never touches the
  game's thread; it gets its chat through the same local link as the companion app (kept open only while the window
  is), and a line is sent only when you press Enter in its box. It remembers its place, size and always-on-top.
- Diagnostics: pop-out counters next to the slow-tick record (opens, closes, errors, the most the game thread spent on it).

## 0.1.8.5

- Diagnostics: a short stall in the game's update (over 30 ms) now explains itself. The timing of each part of Prime
  Chat's update is kept for the whole session instead of the first minute; the diag file lists the newest slow ticks
  with the part they spent their time in and the garbage-collector pause, and is rewritten soon after one. Config
  saves are timed too (how many, the slowest). Times and part names only: no chat text, no names.

## 0.1.8.4

- New test command /pchat popout wpf: opens a small measuring-only WPF window on its own thread (it shows no chat and
  sends nothing) so we can see whether a WPF pop-out can live safely inside the plugin. Diagnostics only: opens,
  closes, errors, whether the thread ended, update gaps.

## 0.1.8.3

- A tell can no longer go to someone with the same name on another world: every incoming line now remembers the
  sender's home world (also for people on the world you are on), and replies, new tell tabs, the recent-partners list
  and the tell-name box all use Name@World. Tell tabs saved without a world learn it from the next line from that
  person; two people with the same name on different worlds get separate tabs.
- "Reply in Tell" and "Send a tell" in the line menu use the same Name@World; a saved tell tab only learns its world from a line from your own world, and the tell box follows the tab's partner when it learns one.
- Chat history keeps the sender's home world in an optional "H" field; older history files read as before.
- Diagnostics: how many tell tabs learned their world (a count only).

## 0.1.8.2

- Holding Enter can no longer send a line you had left in the box: only a fresh press of Enter sends (in the game
  window and in the desktop window, also after Enter in the tell-name box).
- Chat history: a line now counts as saved only once it is really on disk, so a full disk no longer loses lines
  silently; they stay queued and the settings show the error.
- Putting older lines back at start no longer fails when a tell from a new person arrives at the same moment.
- A settings change that could not be saved is tried again instead of waiting for your next change.
- Esc no longer closes the search while you are in the tell-name box; Backspace leaves a search result's context only
  when Prime Chat has the keyboard.
- Diagnostics: which thread draws and which updates (counts only).

## 0.1.8.1

- Add to Friend List, Add to Blacklist and Invite to party no longer stop working on older lines after the plugin
  reloads: every line now keeps its sender's world from the moment it arrives (also for people from the world you are
  on), and the chat history keeps it too. Lines saved before 0.1.8.0 have no world and stay as they were.
- Fixes from the review of 0.1.8.0: three places where two parts of the plugin could touch the same data at the same
  moment (new tell tabs, opening the desktop window from the settings, the HUD scoot reading the chat window's place).
- Diagnostics: the HUD scoot lists which game HUD parts it moved last and how often it wrote a position; new counts
  show whether each sender came with a world. No names, no chat text.

## 0.1.8.0

- Desktop window: remembers its position, size and Always on top; per-channel colours, spam folding, day dividers and
  your timestamp settings; Ctrl+Tab, Alt+1..9, Ctrl+R (reply), Up / Down history and Ctrl+Up / Ctrl+Down (channel).
- New, on by default: game HUD parts that sit under Prime Chat (while the game's own chat is hidden) are moved to the
  other side of the screen and put back when Prime Chat moves or closes, on logout and on unload. Paused while HUD
  Layout is open. Switch: Settings > "Scoot HUD elements beneath Prime Chat".
- Tell tabs tell people with the same name on different worlds apart; a tell tab always sends to its own person.
- Blacklist is greyed out (with the reason) for a line without a world, instead of failing after the click.
- Smaller fixes: web addresses next to Japanese brackets, settings values kept in range, B on the controller closes
  the small menus, the same item can be linked twice in one line (up to 10 links).

## 0.1.7.2

- Add to Friend List / Blacklist: the "is this player nearby" check now runs on the game's own update (it was greyed
  out for a friend standing right there). A line without a world also finds the one nearby player with that full name
  (Add to Friend List only; Blacklist always needs the name and the world). The status line names who was asked
  (Name@World) once the game took it. Diagnostics: the last lookup's counts (players, name matches, name+world matches).

## 0.1.7.1

- Diagnostics only: the Add to Friend List / Blacklist counts now also show menu clicks and why the items were
  available or greyed out (no names).

## 0.1.7.0

- Right-click a player's name in chat: "Add to Friend List" and "Add to Blacklist". They work when that player is
  nearby: Prime Chat targets them for a moment, runs the game's own command, then puts your previous target back. Only
  when you click it. Greyed out when they are not nearby (use the Friend List or Player Search then).

## 0.1.6.0

- "Send Tell" from the game's Friend List: when the game writes the tell into its own (hidden) chat box, Prime Chat
  now takes the name from there, switches its input to that tell and empties the hidden box. Nothing is sent.

## 0.1.5.0

- "Send Tell" from the game's Friend List (and any other game menu) now reaches Prime Chat's input: Prime Chat follows
  the game's chat channel change and the game's own tell target too, not only the context-menu path. Nothing is sent.

## 0.1.4.0

- Right-click a player's name in chat: new "Invite to party", the game's own party invite (only when you click it).
  The game's full player menu (Add to Friend List, Blacklist ...) can't be opened from a plugin window yet; use the
  game's Friend List or the target menu for those.

## 0.1.3.0

- "Send Tell" from the game's own menus (Friend List, party list, target menu, nameplates and the other player menus)
  now switches Prime Chat's input to a tell to that player and puts the cursor there, also when you message the same
  person again. Nothing is sent: you type the line and press Enter.

## 0.1.2.0

- A line you sent that the game never got (for example because you logged out in that moment) now says "Not sent (you
  logged out)." instead of "Sent.". In game, press Up in the input box to get the line back; the desktop window keeps
  it in its box.
- The length limit now counts the way the game does (bytes of the whole line, channel included), so accented and
  Japanese text is no longer cut short or refused by surprise. The desktop window shows how long a long line is and
  warns before you press Enter when it is too long.
- Desktop window: busy chat no longer redraws the whole feed several times a second; a quiet feed still shows a new
  line at once.

## 0.1.1.0

- Desktop window: the send channel now follows the tab you pick (a Free Company tab sends to Free Company, a tell tab
  to that person), so a line typed while reading a tab no longer goes to Say by mistake. A channel you pick yourself
  stays until you switch tabs.
- Desktop window: Enter in the name box moves to the message box; an Enter released outside the window no longer makes
  the next Enter do nothing; channel tags show only when the visible lines mix channels.
- Build: the project can now be built on Linux build machines (needed for the official plugin list).

## 0.1.0.0 — first public preview

- A readable replacement for the game's chat window: scalable text, clear channel colours, grouped messages, foldable
  loot and battle spam.
- Tabs: one-click presets, unread counts, a tab per tell partner, and a strip that never runs out of room (short names,
  then a "»" menu with the hidden tabs' unread count).
- Search across the session and your saved history; history saved only on your PC, size-capped, deletable from the
  settings.
- Clickable item, map, player and web links (web links ask before opening).
- The desktop window (`/pchat popout`): chat in its own Windows window, movable anywhere, even with one monitor.
- Optional controller mode.
- Sends only the line you typed and confirmed with Enter.

