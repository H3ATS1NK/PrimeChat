# PrimeTheme: the shared game look

`PrimeTheme.cs` (namespace `PrimeShared`) makes our ImGui windows look like they belong to FFXIV's
default **Dark** UI theme. PrimeGuide, PrimeChat and our other plugins all compile the same source file.

## Linking it into a plugin

Add to the plugin's `.csproj`:

```xml
<ItemGroup>
  <Compile Include="..\Shared\PrimeTheme.cs" Link="Shared\PrimeTheme.cs" />
</ItemGroup>
```

Then `using PrimeShared;`. The file depends only on Dalamud (`Dalamud.Bindings.ImGui`,
`Dalamud.Interface.*`) and `System.Numerics`. Each plugin gets its own copy of the statics, so one plugin's
fonts or pushes never affect another.

## Using it in a window

```csharp
public override void PreDraw()  => PrimeTheme.PushWindow();          // or PushWindow(compact: true, bgAlpha: 0.8f)
public override void PostDraw() => PrimeTheme.PopWindow();

public override void Draw()
{
    PrimeTheme.GameHeader("Prime Guide", "Lv 42 · Coerthas");
    PrimeTheme.Section("Next step");
    ImGui.TextUnformatted("Talk to Haurchefant.");
    PrimeTheme.Muted("Camp Dragonhead, X 23 Y 18");
    if (PrimeTheme.Button("Open map", ButtonKind.Primary)) { /* the player pressed it */ }
}
```

Inside a draw you can also scope it: `using (PrimeTheme.Window()) { ... }`.

### Game fonts (optional)

```csharp
// plugin constructor (never inside a draw or font-build callback)
PrimeTheme.Fonts = new PrimeFonts(pluginInterface.UiBuilder.FontAtlas, enabled: config.UseGameFont);
// settings toggle
PrimeTheme.Fonts.Enabled = config.UseGameFont;
// plugin Dispose
PrimeTheme.Fonts?.Dispose(); PrimeTheme.Fonts = null;
```

Handles are created with `IFontAtlas.NewGameFontHandle(new GameFontStyle(GameFontFamilyAndSize.X))` on the
plugin's own, globally scaled atlas. Every helper checks `IFontHandle.Available`; while a font is still building,
failed, or the player turned it off, the helper keeps the current (Dalamud) font and uses `SetWindowFontScale`
instead. Nothing ever waits on a font. Use `using (PrimeTheme.Font(PrimeFont.Bold)) { ... }` in your own code.

| Role | Game font | Used by |
|---|---|---|
| `Body` | AXIS 12pt (`Axis12`), the game's UI body font | your own text, if you want the game face everywhere |
| `Bold` | AXIS 12pt bold | `Section`, `StatTile` values |
| `Small` | AXIS 9.6pt (`Axis96`) | `Small`, `Pill`, `StatTile` labels |
| `Header` | AXIS 14pt bold (`Axis14`) | bigger headings when a window needs them |
| `Title` | Trump Gothic 23pt (`TrumpGothic23`), the game's window-title face | `GameHeader` |

Trump Gothic has ASCII only: use it for the brand name ("Prime Guide", "Prime Chat"),
never for player text, item names or chat.

## Palette

All colours live in `PrimeColors`. Text colours come from the game's **UIColor** sheet (Dark column,
RRGGBBAA, read with Lumina). Surfaces come from pixels sampled in the dark-theme textures
`ui/uld/*_hr1.tex` (the game multiplies some of these by node colours and window opacity, so they are a
starting point, warmed slightly where noted).

| Role | RGBA | Source | Use for |
|---|---|---|---|
| `TextBright` | FFFFFF FF | UIColor 1 | titles, key values |
| `Text` | EEE1C5 FF | UIColor 8 (the game's cream window text) | body text (window default) |
| `Muted` | A0A0A0 FF | UIColor 3 | hints, units, timestamps |
| `Faint` | 808080 FF | UIColor 4 | disabled text, "(?)" |
| `Gold` | D8BB7D FF | UIColor 22 | section headers, table headers, brand rule |
| `GoldBright` | F3CC64 FF | UIColor 31 | hover rims, the one number that matters |
| `Amber` | FFB610 FF | TabButtonA_hr1 selected-tab glow | active tab underline |
| `Bronze` | 7F6745 FF | Parameter_Gauge_hr1 frame | gauge rims, tooltip border |
| `Accent` | 79C7EC FF | UIColor 35 | links, info text |
| `Focus` | 4CBEFF FF | UIColor 57 | controller/keyboard focus (NavHighlight) |
| `Selection` | 0192FF 4D (30%) | Parameter_Gauge_hr1 blue fill | selected rows, text selection |
| `Good` | 97DC60 FF | UIColor 42 | profit, done, in range |
| `Warn` | F5EB67 FF | UIColor 62 (the game's soft yellow) | stale, check this |
| `Bad` | E9624C FF | UIColor 15 | loss, error, missing |
| `Orange` | F08E37 FF | UIColor 32 | levels, crafting |
| `Purple` | B38CFF FF | UIColor 555 | items |
| `Panel` | 24211E F0 (94%) | BgParts_hr1 greys 1E1E1E..3C3C3C, warmed toward gauge brown 2B1B13 | window background |
| `PanelRaised` | 34302B CC (80%) | BgParts_hr1 3C3C3C, warmed | stat tiles, cards |
| `PanelPopup` | 181614 F7 (97%) | TooltipS_hr1 (black 50%) made readable | tooltips, popups, combos |
| `PanelBorder` | FFFFFF 2E (18%) | WindowA_Line_hr1 highlight | window/frame rim, divider edge |
| `Groove` | 000000 8C (55%) | WindowA_Line_hr1 dark line | divider groove |
| `Inset` | 1A100A BD (74%) | Parameter_Gauge_hr1 track | inputs, gauge track |
| `Ink` | 14110E FF | derived | dark text on bright pills |
| `Button` / `Hovered` / `Active` | 494949 / 5B5B5B / 383838 F2 | ButtonA_hr1 gradient | button faces |
| `Primary` | 5D411B F2 | TabButtonA_hr1 glow surround | primary button face |
| `Tab` / `TabHovered` | 525152 E6 / 636563 F2 | TabButtonA_hr1 top tab | tabs |
| `TabActive` | 2A2622 FF | TabButtonA_hr1 selected tab (212421), warmed | selected tab |
| `HoverGlow` | F7BA63 42 (26%) | ListItemA_hr1 hover glow | hovered rows, headers |
| `Check` | FFCF31 FF | CheckBoxA_hr1 tick | check marks |
| `Scroll` | C6C7C6 4D (30%) | ScrollBarA_hr1 (50%), softened | scrollbar grab |
| Gauge blue | 0192FF to 27F8FA | Parameter_Gauge_hr1 | `GaugeKind.Blue` (EXP-like) |
| Gauge orange | FF5600 to FFBF02 | Parameter_Gauge_hr1 | `GaugeKind.Orange` |
| Gauge gold | C69A41 to F3CC64 | UIColor 520, 31 | `GaugeKind.Gold` |
| Gauge green | 288246 to 97DC60 | UIColor 46, 42 | `GaugeKind.Green` |

Hover is the game's warm glow; selection and focus are the game's blue. Red/green/yellow mean bad/good/warn
and nothing else.

### Mapping from the old per-plugin themes (1:1 restyle)

| Old | New |
|---|---|
| PrimeGuide `Theme.Gold` | `PrimeColors.GoldBright` (values) or `Gold` (headings) |
| PrimeGuide `Theme.Brand` | `PrimeColors.Gold` |
| PrimeGuide `Theme.Cyan` | `PrimeColors.Accent` |
| PrimeGuide `Theme.Green` | `PrimeColors.Good` |
| PrimeGuide `Theme.Red` | `PrimeColors.Bad` |
| PrimeGuide `Theme.Grey` | `PrimeColors.Muted` |
| PrimeGuide `Theme.Purple` / `Orange` | `PrimeColors.Purple` / `Orange` |
| PrimeGuide `Theme.Text` | `PrimeColors.TextBright` |
| PrimeGuide `Theme.Body` | `PrimeColors.Text` |
| PrimeGuide `Theme.Ink` | `PrimeColors.Ink` |
| PrimeGuide `Theme.Surface` | `PrimeColors.Panel` |
| PrimeGuide `Theme.Primary` / `PrimaryButton` | `PrimeColors.Primary` / `PrimeTheme.PrimaryButton` |
| PrimeGuide `PushCard(compact)` / `PopCard` | `PrimeTheme.PushWindow(compact)` / `PopWindow` |
| PrimeGuide `Pill`, `Section`, `Small`, `BeginAccent`/`EndAccent`, `AlignRight`, `Fit` | same names on `PrimeTheme` |
| PrimeGuide `ButtonWidth(label)` | `PrimeTheme.ButtonSize(label, kind).X` |
| PrimeChat `Theme.Muted` / `Faint` | `PrimeColors.Muted` / `Faint` |
| PrimeChat `Theme.Error` / `Warning` / `Good` / `Accent` | `PrimeColors.Bad` / `Warn` / `Good` / `Accent` |
| PrimeChat `Theme.Unread` | `PrimeColors.Orange` |

PrimeGuide's step-kind colours (`Theme.Kind`) and chat-specific colours (mention, match backgrounds,
item rarity) stay in each plugin; build them from the palette where one fits.

## API

```csharp
// palette
static class PrimeColors {
  Vector4 Rgb(uint rrggbb, float alpha = 1f); Vector4 WithAlpha(Vector4, float); Vector4 Shade(Vector4, float amount);
  TextBright, Text, Muted, Faint, Gold, GoldBright, Amber, Bronze, Accent, Focus, Selection, Good, Warn, Bad,
  Orange, Purple, Panel, PanelRaised, PanelPopup, PanelBorder, Groove, Inset, Ink, Button, ButtonHovered,
  ButtonActive, Primary, Tab, TabHovered, TabActive, HoverGlow, Check, Scroll, Gauge{Blue,Orange,Gold,Green}{From,To}
}
enum PrimeFont { Body, Bold, Small, Header, Title }
enum ButtonKind { Primary, Secondary, Small }
enum GaugeKind { Blue, Orange, Gold, Green }

sealed class PrimeFonts : IDisposable {
  PrimeFonts(IFontAtlas atlas, bool enabled = true); bool Enabled { get; set; }
  bool Ready(PrimeFont role); IDisposable Push(PrimeFont role); void Dispose();
}

static class PrimeTheme {
  const float MinButtonHeight = 26, MinButtonWidth = 72, MinSmallHeight = 22, MinGrab = 14, GaugeHeight = 6;
  PrimeFonts? Fonts { get; set; }  float Scale { get; }  float Px(float);  uint U32(Vector4);
  IDisposable Font(PrimeFont role);
  void PushWindow(bool compact = false, float? bgAlpha = null); void PopWindow();
  IDisposable Window(bool compact = false, float? bgAlpha = null);
  void GameHeader(string title, string? subtitle = null);
  void Section(string label, bool rule = true);
  void Muted(string text, bool wrap = true); void Wrapped(string text, Vector4? color = null);
  void Small(string text, Vector4? color = null); void Divider(float spacing = 4f);
  void Pill(string label, Vector4 bg, Vector4? fg = null, float scale = 0.82f);
  void StatTile(string label, string value, Vector4? valueColor = null, float width = 0f);
  void ProgressBar(float fraction, float width = 0f, GaugeKind kind = GaugeKind.Blue, float height = 0f);
  bool Button(string label, ButtonKind kind = ButtonKind.Secondary, float width = 0f, bool disabled = false);
  bool PrimaryButton(...); bool SecondaryButton(...); bool SmallButton(...);   // (label, width = 0, disabled = false)
  Vector2 ButtonSize(string label, ButtonKind kind = ButtonKind.Secondary, float width = 0f);
  bool TabItem(string label, ImGuiTabItemFlags flags = None);   // then ImGui.EndTabItem() as usual
  bool TabItem(string label, ref bool open, ImGuiTabItemFlags flags = None);   // closable tab, same glow
  void TableHeadersRow(); void Tooltip(string text, float wrapEm = 22f); void Help(string text);
  void BeginTooltip(); void EndTooltip();   // game-styled tooltip for custom content (icons, colours)
  void BeginAccent(); void EndAccent(Vector4 color); void AlignRight(float width);
  string Fit(string text, float maxW); string VisibleLabel(string label);
  void FadeRule(Vector2 start, float width, Vector4 color, float alpha = 0.6f, float thickness = 1f);
}
```

## Typography

- Body text: `Text` (cream). Bright white only for titles and the key value in a row.
- Headings: `Section` (gold, bold, with a fading rule). Title Case or sentence case, not ALL CAPS:
  the game does not shout. One `GameHeader` per window at most, at the top.
- Secondary information: `Muted`, one line where possible. Footnotes: `Small`.
- Numbers that carry meaning are coloured by meaning (`Good`/`Warn`/`Bad`), never by decoration.
- Do not cut warnings or titles with `Fit`; wrap them. `Fit` is for place names and other secondary text.

## Spacing and sizes

- Normal window: padding 12x10, item spacing 8x6, frame padding 8x4. Compact: 8x6, 6x4, 6x3.
- Rounding: windows 6 (compact 5), frames/buttons 4, tabs 4. Borders 1px, `PanelBorder`.
- Controller: buttons are at least 26 px high and 72 px wide (small: 22 px high), grabs 14 px, scrollbars 12 px.
  All sizes are multiplied by Dalamud's global scale.
- Leave one `ItemSpacing` between groups; use `Divider` between unrelated blocks, `Section` to start a new topic.

## Compact cards

- A card is a `StatTile` or a child region with `PanelRaised` + `PanelBorder`, padding 8x5.
- Put 2-4 tiles in a row with `ImGui.SameLine()`; give them the same `width` so they line up.
- Label (small, muted) on top, value (bold, bright or coloured by meaning) below. No more than one value per tile.

## Do

- Push the window style in `PreDraw` and pop it in `PostDraw` (or use the `Window()` scope).
- Let ImGui's nav highlight (blue `Focus`) show controller focus; `Button` adds the gold hover rim, which ImGui
  also shows for the focused item while navigating with a pad.
- Keep exactly one Primary button per view: the action the player is most likely to want next.
- Use `Tooltip` for the long explanation and keep the visible text short.
- Keep overlays translucent (`bgAlpha` 0.75-0.9) so the game shows through.

## Don't

- Don't press anything for the player: buttons only open, copy, show or confirm things the player chose.
- Don't flash, pulse or animate attention grabbers; guidance stays subtle.
- Don't introduce new colours in a plugin when a palette role fits. Never use red/green/yellow decoratively.
- Don't use Trump Gothic for anything but the brand title.
- Don't create font handles inside a draw or build callback, and don't push a disposed `PrimeFonts`.
