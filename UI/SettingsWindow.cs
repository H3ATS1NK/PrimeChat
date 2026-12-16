// One flat settings window (sections list on the left). See docs/dev/DESIGN.md §7.9.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using PrimeChat.Core;
using PrimeShared;

namespace PrimeChat.UI;

/// <summary>
/// Settings: Appearance, Colours, Tabs, Spam, Input &amp; controller, History, About. Every section is one flat page;
/// the section list is made of Selectables, so it works with mouse, keyboard and gamepad navigation. The settings
/// object is edited in place; every change goes through ChatUi.Changed (which bumps the UI's settings version and
/// calls IChatHost.SettingsChanged, which B debounces and saves).
/// </summary>
internal sealed class SettingsWindow : Window
{
    private enum Section { Style, Appearance, Colours, Tabs, Spam, Input, History, About }

    private static readonly (string Label, int Vk)[] FocusKeys = BuildFocusKeys();
    private static readonly SpamCategory[] SpamCategories =
    {
        SpamCategory.Loot, SpamCategory.LootRolls, SpamCategory.Combat, SpamCategory.Crafting, SpamCategory.Gathering,
        SpamCategory.Progress, SpamCategory.Emotes, SpamCategory.Npc, SpamCategory.LoginLogout, SpamCategory.Recruitment,
    };

    private static readonly (ChatIconId Icon, string Label)[] AllIconPreview =
    {
        (ChatIconId.Hq, "HQ"), (ChatIconId.Collectible, "Collect"), (ChatIconId.ItemLink, "Item"),
        (ChatIconId.MapFlag, "Flag"), (ChatIconId.AutoTranslate, "Auto-Tr"), (ChatIconId.CrossWorld, "World"),
        (ChatIconId.Gil, "Gil"), (ChatIconId.Dice, "Roll"), (ChatIconId.Sprout, "Sprout"),
        (ChatIconId.Returner, "Return"), (ChatIconId.MentorFull, "Mentor"), (ChatIconId.MentorBattle, "Battle"),
        (ChatIconId.MentorTrade, "Trade"), (ChatIconId.PartyLead, "Leader"), (ChatIconId.Rp, "RP"),
        (ChatIconId.Gm, "GM"), (ChatIconId.ChSay, "Say"), (ChatIconId.ChShout, "Shout"),
        (ChatIconId.ChYell, "Yell"), (ChatIconId.ChTell, "Tell"), (ChatIconId.ChParty, "Party"),
        (ChatIconId.ChAlliance, "Alliance"), (ChatIconId.ChFreeCompany, "FC"), (ChatIconId.ChLinkshell, "LS"),
        (ChatIconId.UiSearch, "Search"), (ChatIconId.UiFilter, "Filter"), (ChatIconId.UiGamepad, "Pad"),
        (ChatIconId.UiPopOut, "PopOut"), (ChatIconId.UiSettings, "Cog"), (ChatIconId.UiJump, "Jump"),
        (ChatIconId.UiLock, "Lock"), (ChatIconId.Clock, "Clock"), (ChatIconId.Quest, "Quest"),
        (ChatIconId.ChEmote, "Emote"), (ChatIconId.ChNovice, "Novice"), (ChatIconId.ChPvp, "PvP"),
        (ChatIconId.UiScene, "Scene"), (ChatIconId.UiExport, "Export"), (ChatIconId.UiAdd, "Add"),
        (ChatIconId.UiVeil, "Veil"),
    };

    private readonly ChatUi ui;
    private Section section = Section.Style;
    private string? selectedTabId;
    private bool onlyPlayerColours = true;
    private HistoryStats stats;
    private long statsAt;
    private bool statsAfterDelete;
    private bool confirmDelete;
    private string newKeyword = "";
    private string newHighlight = "";
    private bool pushed;

    public SettingsWindow(ChatUi ui) : base("Prime Chat settings###PrimeChatSettings")
    {
        this.ui = ui;
        Size = new Vector2(860, 600);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(620, 420), MaximumSize = new Vector2(4000, 4000) };
    }

    public void OpenAtTab(string tabId)
    {
        section = Section.Tabs;
        selectedTabId = tabId;
        confirmDelete = false;
        IsOpen = true;
        BringToFront();
    }

    public override void PreDraw()
    {
        try
        {
            ui.Theme.PushWindow(S, Math.Max(0.95f, S.WindowOpacity), isChatWindow: false);
            pushed = true;
        }
        catch (Exception ex)
        {
            ui.ReportError(ex, "settings pre-draw");
        }
    }

    public override void PostDraw()
    {
        if (!pushed) return;
        pushed = false;
        try { ui.Theme.PopWindow(); }
        catch (Exception ex) { ui.ReportError(ex, "settings post-draw"); }
    }

    public override void Draw()
    {
        try
        {
            DrawInner();
        }
        catch (Exception ex)
        {
            ui.ReportError(ex, "settings draw");
        }
    }

    private void DrawInner()
    {
        ChatIcons.SyncAtlases(ui.Host);
        var sc = Theme.Scale;
        var pal = ui.Theme.Palette;
        var pack = ui.Theme.ResolvedIcons;
        var listW = Math.Max(155f * sc, ImGui.GetFontSize() * 10.5f);

        if (ImGui.BeginChild("##pc_sections", new Vector2(listW, 0), true))
        {
            using (PrimeTheme.Font(PrimeFont.Bold))
                ImGui.TextColored(ui.Theme.AccentCol, "PRIME CHAT");
            ImGui.TextColored(ui.Theme.TextMuted, ChatThemes.DisplayName(S.Aesthetic));
            ui.Theme.Divider(4f);

            var dl = ImGui.GetWindowDrawList();
            var rowH = Math.Max(26f * sc, ImGui.GetFrameHeight());
            foreach (Section s in Enum.GetValues(typeof(Section)))
            {
                var active = s == section;
                var p0 = ImGui.GetCursorScreenPos();
                var w = ImGui.GetContentRegionAvail().X;
                var p1 = p0 + new Vector2(w, rowH);
                ImGui.PushID((int)s);
                if (ImGui.InvisibleButton("##nav", p1 - p0)) section = s;
                var hov = ImGui.IsItemHovered();
                ImGui.PopID();

                if (active)
                {
                    dl.AddRectFilled(p0, p1, Theme.Pack(pal.Aesthetic == ChatAesthetic.Legacy ? PrimeColors.Selection : pal.AccentSoft), 4f * sc);
                    dl.AddRectFilled(p0, new Vector2(p0.X + 3f * sc, p1.Y), Theme.Pack(ui.Theme.AccentCol), 1.5f * sc);
                }
                else if (hov)
                {
                    dl.AddRectFilled(p0, p1, Theme.Pack(pal.Aesthetic == ChatAesthetic.Legacy ? PrimeColors.HoverGlow : pal.BgHover), 4f * sc);
                }

                var ic = SectionIcon(s);
                var fg = Theme.Pack(active ? ui.Theme.TextPrimary : hov ? ui.Theme.TextPrimary : ui.Theme.TextMuted);
                if (pack != ChatIconPack.TextTagsOnly)
                    ChatIcons.Draw(dl, ic, pack, p0 + new Vector2(9f * sc, (rowH - 13f * sc) * 0.5f), 13f * sc, active ? Theme.Pack(ui.Theme.AccentCol) : fg);
                dl.AddText(p0 + new Vector2((pack != ChatIconPack.TextTagsOnly ? 28f : 10f) * sc, (rowH - ImGui.GetTextLineHeight()) * 0.5f), fg, SectionLabel(s));
            }

            ImGui.Spacing();
            ui.Theme.Divider(4f);
            var isRp = S.Aesthetic == ChatAesthetic.Storybook;
            if (isRp
                ? ui.Theme.PrimaryButton("RP Mode: ON##sb_rp", ImGui.GetContentRegionAvail().X)
                : ui.Theme.SmallButton("RP Mode: OFF##sb_rp", ImGui.GetContentRegionAvail().X))
                ui.ToggleRpMode();
            if (ui.Theme.SmallButton("Style Wizard...##sb_wiz", ImGui.GetContentRegionAvail().X))
                ui.OpenSetupWizard();
        }
        ImGui.EndChild();
        ImGui.SameLine();

        if (ImGui.BeginChild("##pc_page", Vector2.Zero, false, ImGuiWindowFlags.NavFlattened))
        {
            switch (section)
            {
                case Section.Style: StyleAndIcons(); break;
                case Section.Appearance: Appearance(); break;
                case Section.Colours: Colours(); break;
                case Section.Tabs: Tabs(); break;
                case Section.Spam: Spam(); break;
                case Section.Input: InputAndController(); break;
                case Section.History: History(); break;
                case Section.About: About(); break;
            }
        }
        ImGui.EndChild();
    }

    private static string SectionLabel(Section s) => s switch
    {
        Section.Style => "Style & Icons",
        Section.Appearance => "Text & Window",
        Section.Colours => "Channel Colours",
        Section.Tabs => "Tabs & Rules",
        Section.Spam => "Spam & Folding",
        Section.Input => "Input & Pad",
        Section.History => "History",
        _ => "About",
    };

    private static ChatIconId SectionIcon(Section s) => s switch
    {
        Section.Style => ChatIconId.Hq,
        Section.Appearance => ChatIconId.ChSay,
        Section.Colours => ChatIconId.Collectible,
        Section.Tabs => ChatIconId.ChParty,
        Section.Spam => ChatIconId.UiFilter,
        Section.Input => ChatIconId.UiGamepad,
        Section.History => ChatIconId.Clock,
        _ => ChatIconId.UiSettings,
    };

    private ChatSettings S => ui.Host.Settings;

    private void Changed(bool tabs = false) => ui.Changed(tabs);

    // ------------------------------------------------------------------ Style & Icons

    private void StyleAndIcons()
    {
        var s = S;
        var pal = ui.Theme.Palette;
        var sc = Theme.Scale;

        Header("Aesthetic Layout");
        Hint("Choose how the chat window is laid out, or launch the guided setup wizard anytime.");

        var aesthetics = new[] { ChatAesthetic.AetherGlass, ChatAesthetic.Chronicle, ChatAesthetic.TomestoneHud, ChatAesthetic.Storybook, ChatAesthetic.Legacy };
        var gap = 6f * sc;
        var cw = Math.Max(108f, (ImGui.GetContentRegionAvail().X - gap * 4) / 5f);
        var ch = 66f * sc;
        var dl = ImGui.GetWindowDrawList();
        for (var i = 0; i < aesthetics.Length; i++)
        {
            if (i > 0) ImGui.SameLine(0, gap);
            var a = aesthetics[i];
            var selected = s.Aesthetic == a;
            var p0 = ImGui.GetCursorScreenPos();
            var p1 = p0 + new Vector2(cw, ch);
            ImGui.PushID((int)a);
            var clicked = ImGui.InvisibleButton("##stcard", new Vector2(cw, ch));
            var hov = ImGui.IsItemHovered();
            ImGui.PopID();
            if (clicked)
            {
                var def = ChatThemes.DefaultPreset(a, s.RpStyle);
                s.Aesthetic = a;
                s.AccentColor = def.AccentRgba;
                s.SurfaceColor = def.SurfaceRgba;
                s.WindowOpacity = def.Opacity;
                Changed();
            }
            dl.AddRectFilled(p0, p1, Theme.Pack(selected ? pal.AccentSoft : hov ? pal.BgHover : pal.BgInset), 6f * sc);
            dl.AddRect(p0, p1, Theme.Pack(selected ? pal.Accent : hov ? pal.AccentBorder : pal.Border), 6f * sc, ImDrawFlags.None, selected ? 2f : 1f);
            var defP = ChatThemes.DefaultPreset(a, s.RpStyle);
            dl.AddCircleFilled(p0 + new Vector2(13f * sc, 16f * sc), 4.5f * sc, Theme.PackRgba(a == s.Aesthetic ? s.AccentColor : defP.AccentRgba));
            dl.AddText(p0 + new Vector2(22f * sc, 9f * sc), Theme.Pack(selected ? ui.Theme.AccentCol : ui.Theme.TextPrimary), ChatThemes.DisplayName(a));
            var sub = a == ChatAesthetic.AetherGlass ? "Floating Glass"
                : a == ChatAesthetic.Chronicle ? "Fantasy Codex"
                : a == ChatAesthetic.TomestoneHud ? "Tactical Rail"
                : a == ChatAesthetic.Storybook ? "RP Literary"
                : "Original Look";
            dl.AddText(p0 + new Vector2(10f * sc, 36f * sc), Theme.Pack(ui.Theme.TextMuted), sub);
        }
        Hint(ChatThemes.Tagline(s.Aesthetic));

        if (s.Aesthetic == ChatAesthetic.Storybook)
        {
            Header("Roleplay Mood (Storybook)");
            var moods = new[] { RpStyle.Casual, RpStyle.Formal, RpStyle.Romantic };
            var mw = Math.Max(140f, (ImGui.GetContentRegionAvail().X - gap * 2) / 3f);
            var mh = 56f * sc;
            for (var i = 0; i < moods.Length; i++)
            {
                if (i > 0) ImGui.SameLine(0, gap);
                var m = moods[i];
                var mSel = s.RpStyle == m;
                var mp0 = ImGui.GetCursorScreenPos();
                var mp1 = mp0 + new Vector2(mw, mh);
                ImGui.PushID(500 + i);
                var mClick = ImGui.InvisibleButton("##rpmcard", new Vector2(mw, mh));
                var mHov = ImGui.IsItemHovered();
                ImGui.PopID();
                if (mClick)
                {
                    ChatThemes.ApplyRpStyle(s, m);
                    Changed();
                }
                var mDef = ChatThemes.DefaultPreset(ChatAesthetic.Storybook, m);
                dl.AddRectFilled(mp0, mp1, Theme.Pack(mSel ? pal.AccentSoft : mHov ? pal.BgHover : pal.BgInset), m == RpStyle.Formal ? 3f * sc : 7f * sc);
                dl.AddRect(mp0, mp1, Theme.Pack(mSel ? pal.Accent : mHov ? pal.AccentBorder : pal.Border), m == RpStyle.Formal ? 3f * sc : 7f * sc, ImDrawFlags.None, mSel ? 2f : 1f);
                dl.AddCircleFilled(mp0 + new Vector2(13f * sc, 16f * sc), 4.5f * sc, Theme.PackRgba(mSel ? s.AccentColor : mDef.AccentRgba));
                dl.AddText(mp0 + new Vector2(22f * sc, 9f * sc), Theme.Pack(mSel ? ui.Theme.AccentCol : ui.Theme.TextPrimary), ChatThemes.DisplayName(m));
                var mSub = m == RpStyle.Casual ? "Warm Tavern & Relaxed"
                    : m == RpStyle.Formal ? "Gilded Folio & Ballrooms"
                    : "Velvet Boudoir & Intimate";
                dl.AddText(mp0 + new Vector2(10f * sc, 33f * sc), Theme.Pack(ui.Theme.TextMuted), mSub);
            }
            Hint(ChatThemes.Tagline(s.RpStyle));
        }

        Header("Recolour Studio");
        var presets = ChatThemes.PresetsFor(s.Aesthetic, s.RpStyle);
        for (var i = 0; i < presets.Count; i++)
        {
            if (i > 0) ImGui.SameLine();
            var p = presets[i];
            ImGui.PushID(100 + i);
            ImGui.ColorButton("##pa", ChatThemes.ToVec4(p.AccentRgba), ImGuiColorEditFlags.NoTooltip | ImGuiColorEditFlags.NoAlpha, new Vector2(15 * sc, 15 * sc));
            ImGui.SameLine(0, 2 * sc);
            ImGui.ColorButton("##ps", ChatThemes.ToVec4(p.SurfaceRgba), ImGuiColorEditFlags.NoTooltip | ImGuiColorEditFlags.NoAlpha, new Vector2(15 * sc, 15 * sc));
            ImGui.SameLine(0, 4 * sc);
            if (ui.Theme.SmallButton(p.Name))
            {
                s.AccentColor = p.AccentRgba;
                s.SurfaceColor = p.SurfaceRgba;
                s.WindowOpacity = p.Opacity;
                Changed();
            }
            ImGui.PopID();
        }

        ImGui.Spacing();
        var acc = ChatThemes.ToVec4(s.AccentColor);
        var acc3 = new Vector3(acc.X, acc.Y, acc.Z);
        if (ImGui.ColorEdit3("Accent colour", ref acc3, ImGuiColorEditFlags.NoInputs))
        {
            s.AccentColor = ChatThemes.ToRgba(new Vector4(acc3, 1f), 1f);
            Changed();
        }
        ImGui.SameLine(0, 14f * sc);
        var surf = ChatThemes.ToVec4(s.SurfaceColor);
        var surf3 = new Vector3(surf.X, surf.Y, surf.Z);
        if (ImGui.ColorEdit3("Surface tint", ref surf3, ImGuiColorEditFlags.NoInputs))
        {
            s.SurfaceColor = ChatThemes.ToRgba(new Vector4(surf3, 1f), 1f);
            Changed();
        }
        ImGui.SameLine(0, 14f * sc);
        ImGui.TextColored(ui.Theme.TextMuted, pal.IsLight ? "Auto-contrast: Light surface" : "Auto-contrast: Dark surface");
        ImGui.SameLine(0, 14f * sc);
        if (ui.Theme.SmallButton("Reset style defaults"))
        {
            var def = ChatThemes.DefaultPreset(s.Aesthetic, s.RpStyle);
            s.AccentColor = def.AccentRgba;
            s.SurfaceColor = def.SurfaceRgba;
            s.WindowOpacity = def.Opacity;
            Changed();
        }

        var op = s.WindowOpacity;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 14f);
        if (ImGui.SliderFloat("Window opacity", ref op, 0.2f, 1f, "%.2f")) s.WindowOpacity = Math.Clamp(op, 0.2f, 1f);
        if (ImGui.IsItemDeactivatedAfterEdit()) Changed();

        ImGui.Spacing();
        ui.Theme.DrawMiniPreview(s, ImGui.GetContentRegionAvail().X, 155f * sc);

        Header("Optional Chat Icons");
        Check("Use custom style-matched icons (replaces game default icons)", s.UseCustomIcons, v => s.UseCustomIcons = v);
        if (s.UseCustomIcons)
        {
            ImGui.Indent();
            var packIdx = (int)s.IconPack;
            ImGui.SetNextItemWidth(ImGui.GetFontSize() * 16f);
            if (ImGui.Combo("Icon pack", ref packIdx,
                "Follow aesthetic style\0Game default silhouettes\0Aether Glass (Luminous)\0Chronicle (Gilded crest)\0Tomestone HUD (Vector)\0Text tags only ([P], [FC])\0Storybook (Quill & ink)\0"))
            {
                s.IconPack = (ChatIconPack)packIdx;
                Changed();
            }
            Check("Show channel icons on tabs", s.ShowTabIcons, v => s.ShowTabIcons = v);
            Check("Replace inline game glyphs (HQ, Collectable, Link arrows, Map flag, Gil, Auto-Translate)", s.ShowInlineIcons, v => s.ShowInlineIcons = v);
            Check("Show player status badges (Sprout, Returner, Mentor, Party Leader, RP, GM)", s.ShowPlayerBadges, v => s.ShowPlayerBadges = v);
            ImGui.Unindent();
        }
        Check("Show Reply & Copy quick buttons on message hover", s.HoverQuickActions, v => s.HoverQuickActions = v);

        if (ImGui.CollapsingHeader("Preview all icons in active pack"))
        {
            var resolved = ChatThemes.ResolveIconPack(s.IconPack, s.Aesthetic, s.UseCustomIcons);
            var cols = 6;
            if (ImGui.BeginTable("##pc_icongrid", cols, ImGuiTableFlags.BordersInner | ImGuiTableFlags.RowBg))
            {
                for (var i = 0; i < AllIconPreview.Length; i++)
                {
                    if (i % cols == 0) ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    var (ic, lbl) = AllIconPreview[i];
                    var cellP = ImGui.GetCursorScreenPos();
                    var icCol = ChatIcons.DefaultSemanticColor(ic, pal.IsLight, Theme.Pack(ui.Theme.AccentCol));
                    ChatIcons.Draw(ImGui.GetWindowDrawList(), ic, resolved, cellP + new Vector2(2f * sc, 1f * sc), 20f * sc, icCol);
                    ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 26f * sc);
                    ImGui.TextUnformatted(lbl);
                }
                ImGui.EndTable();
            }
        }

        void DrawRpOptionsBody()
        {
            Check("Highlight spoken \"dialogue quotes\" inside RP narration", s.RpHighlightQuotes, v => s.RpHighlightQuotes = v);
            Check("Dim (( OOC )) / [[ OOC ]] / [OOC] remarks", s.RpDimOoc, v => s.RpDimOoc = v);
            Check("Hide timestamps in feed (right-click -> Copy with time keeps them)", s.RpHideTimestamps, v => s.RpHideTimestamps = v);
            Check("Hide non-RP icons & clutter (combat badges, [S]/[Em] tags, @World, lock/pad buttons)", s.RpHideNonRpIcons, v => s.RpHideNonRpIcons = v);
            Check("Soft per-speaker character colours", s.RpColorSpeakerNames, v => s.RpColorSpeakerNames = v);
            Check("Generous storybook line spacing", s.RpParagraphSpacing, v => s.RpParagraphSpacing = v);
            Check("Quick RP composer bar (Say | Emote | Party | Tell | (( OOC )) + sentence Split post)", s.RpQuickChannelBar, v => s.RpQuickChannelBar = v);
            Check("Always show 500-byte meter while typing", s.RpAlwaysShowByteMeter, v => s.RpAlwaysShowByteMeter = v);
            ImGui.Spacing();
            if (ui.Theme.PrimaryButton("+ Add Roleplay Tab##rp_tab")) ui.AddRoleplayTab();
            ImGui.SameLine();
            if (ui.Theme.SecondaryButton("Export Current Scene...##rp_exp")) ui.Main.OpenSceneExport();
            Hint("Tip: Right-click any player (or hover a line -> Pin in Storybook) to highlight RP partners and filter to 'Scene Only'.");
        }

        if (s.Aesthetic == ChatAesthetic.Storybook)
        {
            Header("Roleplay (Storybook) Options");
            DrawRpOptionsBody();
        }
        else if (ImGui.CollapsingHeader("Roleplay (Storybook) Options"))
        {
            DrawRpOptionsBody();
        }
    }

    // ------------------------------------------------------------------ Appearance

    private void Appearance()
    {
        var s = S;
        Header("Text");
        var font = (int)s.Font;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 12f);
        if (ImGui.Combo("Font", ref font, "Dalamud default (Noto Sans)\0Game font (Axis)\0"))
        {
            s.Font = (FontChoice)font;
            Changed();
        }
        var size = s.FontSizePx;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 12f);
        if (ImGui.SliderFloat("Font size", ref size, 12f, 40f, "%.0f px")) s.FontSizePx = MathF.Round(Math.Clamp(size, 12f, 40f));
        if (ImGui.IsItemDeactivatedAfterEdit()) Changed();
        Hint("Applied when you let go of the slider. Ctrl+click to type a value.");

        Check("Show timestamps", s.ShowTimestamps, v => s.ShowTimestamps = v);
        if (s.ShowTimestamps)
        {
            ImGui.Indent();
            Choice("Clock", "##pc_clock", (int)s.TimestampClock, v => s.TimestampClock = (TimestampClock)v, ClockNames);
            Check("24-hour clock", s.Use24HourClock, v => s.Use24HourClock = v);
            Check("Show seconds", s.ShowSeconds, v => s.ShowSeconds = v);
            ImGui.Unindent();
        }
        Choice("Player names", "##pc_names", (int)s.NameDisplay, v => s.NameDisplay = (NameDisplayMode)v, NameDisplayNames);
        Check("Bold sender names", s.BoldSenders, v => s.BoldSenders = v);
        Check("Show Discord text marks as styling", s.TextMarks, v => s.TextMarks = v);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("*bold* or **bold**, _italic_, __underline__, ~~strikethrough~~; \"speech\" in italics; `backticks` stay as typed.\nMarks change only how lines look here: they are sent as you typed them.");
        Check("Group messages from the same sender", s.GroupConsecutive, v => s.GroupConsecutive = v);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("One sender, one channel, no other line between: the name shows once.\nThe next lines start under the first line's text.");
        if (s.GroupConsecutive)
        {
            ImGui.Indent();
            var gw = s.GroupWindowSeconds;
            ImGui.SetNextItemWidth(ImGui.GetFontSize() * 12f);
            if (ImGui.SliderInt("Group window", ref gw, 10, 900, "%d s")) s.GroupWindowSeconds = Math.Clamp(gw, 0, 3600);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("A longer pause shows the name again. Default 60 s.");
            if (ImGui.IsItemDeactivatedAfterEdit()) Changed();
            ImGui.Unindent();
        }
        Check("Date lines between days", s.DayDividers, v => s.DayDividers = v);
        Check("Compact lines (the game's tight line spacing)", s.CompactMode, v => s.CompactMode = v);
        Check("Standard emotes a little dimmer", s.DimEmotes, v => s.DimEmotes = v);
        Check("Draw game icons inside chat lines", s.InlineGameIcons, v => s.InlineGameIcons = v);
        Hint("Draws real icons (role, job, mentor, button marks) from the game's icon sheet; off shows text tags like [Tank].");
        Check("Game font for the tab row, its menus and the headings", s.GameFontForUi, v =>
        {
            s.GameFontForUi = v;
            if (PrimeTheme.Fonts != null) PrimeTheme.Fonts.Enabled = v;
        });
        Hint("Chat lines, the input and the buttons under the chat use the font chosen above.");

        Party();
        MentionsAndTells();

        Header("Window");
        var op = s.WindowOpacity;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 12f);
        if (ImGui.SliderFloat("Background opacity", ref op, 0.2f, 1f, "%.2f")) s.WindowOpacity = Math.Clamp(op, 0.2f, 1f);
        if (ImGui.IsItemDeactivatedAfterEdit()) Changed();
        Check("No border", s.NoBorder, v => s.NoBorder = v);
        PrimeTheme.Tooltip("No line around the chat window, for a minimal look.");
        Check("Lock window position and size", s.LockWindow, v => s.LockWindow = v);
        Check("Click-through (ignore mouse)", s.ClickThrough, v => s.ClickThrough = v);
        Check("Dim when idle", s.DimWhenIdle, v => s.DimWhenIdle = v);
        if (s.DimWhenIdle)
        {
            ImGui.Indent();
            var secs = s.IdleSeconds;
            ImGui.SetNextItemWidth(ImGui.GetFontSize() * 12f);
            if (ImGui.SliderInt("After", ref secs, 3, 300, "%d s without mouse or new messages")) s.IdleSeconds = Math.Clamp(secs, 1, 3600);
            if (ImGui.IsItemDeactivatedAfterEdit()) Changed();
            ImGui.Unindent();
        }
        Check("Dim while the mouse is elsewhere", s.DimWhenNotHovered, v => s.DimWhenNotHovered = v);
        if (s.DimWhenIdle || s.DimWhenNotHovered)
        {
            ImGui.Indent();
            var io = s.IdleOpacity;
            ImGui.SetNextItemWidth(ImGui.GetFontSize() * 12f);
            if (ImGui.SliderFloat("Dimmed opacity", ref io, 0.05f, 1f, "%.2f")) s.IdleOpacity = Math.Clamp(io, 0.05f, 1f);
            if (ImGui.IsItemDeactivatedAfterEdit()) Changed();
            ImGui.Unindent();
        }
        Check("Hide the title bar", s.HideTitleBar, v => s.HideTitleBar = v);
        Hint("Search, controller, pop out and settings then sit at the end of the tab row. Dalamud's pin and click-through menu needs the title bar.");
        Check("Move item & skill tooltips out from under Prime Chat##wintip", s.ScootTooltipsUnderChat, v => s.ScootTooltipsUnderChat = v);
        if (s.HideNativeChat)
            Check("Scoot HUD elements beneath Prime Chat to the other side##win", s.ScootHudUnderChat, v => s.ScootHudUnderChat = v);
        PopOutControls();
        DesktopWindowControls();
#if PRIMECHAT_DEV
        if (ReleaseGates.CompanionLink) CompanionControls(); // not in a release build: the companion app is not distributed
#endif

        Layout();

        Header("Tabs and memory");
        Check("Open a tab for each person who sends you a tell", s.AutoTellTabs, v => { s.AutoTellTabs = v; ui.Host.Store.AutoTellTabs = v; });
        var mt = s.MaxTellTabs;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 12f);
        if (ImGui.SliderInt("Max tell tabs", ref mt, 1, 30)) { s.MaxTellTabs = mt; ui.Host.Store.MaxTellTabs = mt; }
        if (ImGui.IsItemDeactivatedAfterEdit()) Changed();
        var mem = s.MaxMessagesInMemory;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 12f);
        if (ImGui.SliderInt("Messages kept in memory", ref mem, 500, 50000)) s.MaxMessagesInMemory = Math.Clamp(mem, 500, 50000);
        if (ImGui.IsItemDeactivatedAfterEdit()) Changed();
        Hint("Applies after the plugin reloads. Older lines stay searchable in the history.");
    }

    /// <summary>Where the window's parts go and how they look (2026-12-12 tester requests).</summary>
    private void Layout()
    {
        var s = S;
        Header("Layout");
        Choice("Tab row", "##pc_tabrow", (int)s.TabRow, v => s.TabRow = (TabRowPosition)v, TabRowNames);
        Hint("Bottom: the tabs and their buttons sit right above the input box.");
        Choice("Channel picker", "##pc_picker", (int)s.ChannelPicker, v => s.ChannelPicker = (ChannelPickerStyle)v, PickerNames);
        Hint("Short tag: the channel as its line tag (FC, LS1, T); click it for every channel.");
        Choice("Item link hover", "##pc_itemhover", (int)s.ItemLinkHover, v => s.ItemLinkHover = (ItemHoverStyle)v, ItemHoverNames);
        Hint("Game tooltip: the game's own item details, with what other plugins add (prices, for one). Prime Chat: a short card with the name, level, category and description. Prime Chat's card also shows when the game's tooltip cannot, as in a window outside the game.");
    }

    /// <summary>Party tags and the duty entry line (2026-12-12).</summary>
    private void Party()
    {
        var s = S;
        Header("Party");
        Choice("Party names", "##pc_partytags", (int)s.PartyTags, v => s.PartyTags = (PartyTagMode)v, PartyTagNames);
        Hint("Party and alliance members' names in their role colour: tank blue, healer green, DPS red. The job shows as it was when they wrote.");
        Check("Alliance letter on alliance lines", s.AllianceTags, v => s.AllianceTags = v);
        Hint("In an alliance raid: (A), (B), (C) before the sender's name, from the game's alliance list. No letter when the game's list does not give one.");
        Check("\"Entering\" line when you enter a duty", s.DutyEntryLine, v => s.DutyEntryLine = v);
        Hint("Shown only here. When PartyIcons prints its own, Prime Chat leaves it to PartyIcons.");
    }

    private static readonly string[] PartyTagNames = { "Off", "Colour", "Colour + job", "Colour + icon" };
    private static readonly string[] ClockNames = { "Local", "Server (ST)", "Eorzea (ET)" };
    private static readonly string[] NameDisplayNames = { "Full", "F. Last", "First L.", "F. L.", "Follow game" };
    private static readonly ChannelGroup[] SoundGroups =
    {
        ChannelGroup.Say, ChannelGroup.Shout, ChannelGroup.Yell, ChannelGroup.Party, ChannelGroup.Alliance,
        ChannelGroup.FreeCompany, ChannelGroup.Linkshell, ChannelGroup.CrossLinkshell,
        ChannelGroup.NoviceNetwork, ChannelGroup.PvPTeam, ChannelGroup.Emote,
    };
    private static readonly (string Label, RelationKind Kind)[] SourceKinds =
    {
        ("You", RelationKind.LocalPlayer),
        ("Party", RelationKind.PartyMember),
        ("Alliance", RelationKind.AllianceMember),
        ("Other players", RelationKind.OtherPlayer),
    };
    private static readonly string[] TabRowNames = { "Top", "Bottom" };
    private static readonly string[] PickerNames = { "Short tag", "Full name" };
    private static readonly string[] ItemHoverNames = { "Game tooltip", "Prime Chat" };
    private static readonly string[] PadButtonNames = { "Auto", "Always", "Never" };

    /// <summary>One setting with a few named values, as radio buttons on one line (one press each, mouse, keys or pad).</summary>
    private void Choice(string label, string id, int value, Action<int> set, string[] names)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        ImGui.PushID(id);
        for (var i = 0; i < names.Length; i++)
        {
            ImGui.SameLine();
            if (ImGui.RadioButton(names[i], value == i) && value != i)
            {
                set(i);
                Changed();
            }
        }
        ImGui.PopID();
    }

    private void MentionsAndTells()
    {
        var s = S;
        Header("Mentions");
        Check("Highlight lines that mention my name", s.HighlightMyName, v => s.HighlightMyName = v);
        if (s.HighlightMyName)
        {
            ImGui.Indent();
            Check("My last name counts too", s.HighlightLastName, v => s.HighlightLastName = v);
            ImGui.Unindent();
        }
        Hint("Whole words in other players' chat, any case. Extra words to highlight (a nickname, your FC's name):");
        var remove = -1;
        for (var i = 0; i < s.HighlightKeywords.Count; i++)
        {
            ImGui.PushID((nint)(5000 + i));
            var k = s.HighlightKeywords[i];
            ImGui.SetNextItemWidth(ImGui.GetFontSize() * 12f);
            if (ImGui.InputText("##hl", ref k, 40)) s.HighlightKeywords[i] = k;
            if (ImGui.IsItemDeactivatedAfterEdit())
            {
                var trimmed = (s.HighlightKeywords[i] ?? "").Trim();
                if (trimmed.Length < 2)
                {
                    ui.SetStatus("Highlight words need at least 2 letters.", StatusKind.Info);
                    remove = i;
                }
                else
                {
                    var dup = false;
                    for (var j = 0; j < s.HighlightKeywords.Count; j++)
                        if (j != i && string.Equals(s.HighlightKeywords[j].Trim(), trimmed, StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                    if (dup) remove = i;
                    else { s.HighlightKeywords[i] = trimmed; Changed(); }
                }
            }
            ImGui.SameLine();
            if (PrimeTheme.SmallButton("Delete")) remove = i;
            ImGui.PopID();
        }
        if (remove >= 0) { s.HighlightKeywords.RemoveAt(remove); Changed(); }
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 12f);
        var add = ImGui.InputTextWithHint("##hlnew", "New word", ref newHighlight, 40, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        if ((PrimeTheme.SmallButton("Add##hladd") || add) && newHighlight.Trim().Length > 0)
        {
            if (newHighlight.Trim().Length < 2) ui.SetStatus("Highlight words need at least 2 letters.", StatusKind.Info);
            else if (!s.HighlightKeywords.Exists(x => string.Equals(x.Trim(), newHighlight.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                s.HighlightKeywords.Add(newHighlight.Trim());
                Changed();
            }
            newHighlight = "";
        }
        Check("Play a sound for a mention", s.MentionSound, v => s.MentionSound = v);
        if (s.MentionSound) SoundPicker("##pc_msnd", s.MentionSoundId, v => s.MentionSoundId = v);

        Header("Tells");
        Check("Show \"Tell from ...\" with a Reply button under the chat", s.TellNotice, v => s.TellNotice = v);
        Hint("It stays until you have seen the tell. Ctrl+R (or /pchat reply) answers the last tell from anywhere in Prime Chat.");
        Check("Play a sound for an incoming tell", s.TellSound, v => s.TellSound = v);
        if (s.TellSound) SoundPicker("##pc_tsnd", s.TellSoundId, v => s.TellSoundId = v);

        if (ImGui.CollapsingHeader("Channel notification sounds"))
        {
            Hint("Optional sound effect per channel group (0 = Off, 1-16 = <se.N>).");
            foreach (var g in SoundGroups)
            {
                ImGui.PushID((int)g);
                var cur = s.ChannelSoundIds.TryGetValue(g, out var val) ? Math.Clamp(val, 0, 16) : 0;
                ImGui.SetNextItemWidth(ImGui.GetFontSize() * 8f);
                if (ImGui.SliderInt(Channels.GroupName(g), ref cur, 0, 16, cur == 0 ? "Off" : "<se.%d>"))
                {
                    if (cur <= 0) s.ChannelSoundIds.Remove(g);
                    else s.ChannelSoundIds[g] = Math.Clamp(cur, 1, 16);
                }
                if (ImGui.IsItemDeactivatedAfterEdit()) Changed();
                if (cur > 0)
                {
                    ImGui.SameLine();
                    if (PrimeTheme.SmallButton("Test")) ui.Host.PreviewSound(cur);
                }
                ImGui.PopID();
            }
        }
    }

    /// <summary>The game's chat sound effects 1-16 (like &lt;se.1&gt;), with a Test button. Played only for you.</summary>
    private void SoundPicker(string id, int value, Action<int> set)
    {
        ImGui.Indent();
        var v = Math.Clamp(value, 1, 16);
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 8f);
        if (ImGui.SliderInt("Sound" + id, ref v, 1, 16, "<se.%d>")) set(Math.Clamp(v, 1, 16));
        if (ImGui.IsItemDeactivatedAfterEdit()) Changed();
        ImGui.SameLine();
        if (PrimeTheme.SmallButton("Test" + id)) ui.Host.PreviewSound(v);
        PrimeTheme.Tooltip("Plays the sound for you only (the same sounds as <se.1> to <se.16>). Nothing goes to chat.");
        ImGui.Unindent();
    }

    private void PopOutControls()
    {
        var s = S;
        // the window pops back in by itself when multi-monitor windows are off, so PoppedOut alone tells where it is
        var popped = s.PoppedOut;
        if (PrimeTheme.SecondaryButton(popped ? "Pop in (back into the game)" : "Pop out (its own window)")) ui.Main.TogglePopOut();
        var why = ui.Main.Blocked;
        if (why != PopOutBlock.None && !popped)
        {
            // a whole sentence: its own (wrapped) line under the button; the button opens the details
            Hint(ChatWindow.BlockedHint(why) + " Press Pop out for details.");
        }
        else
        {
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.Muted, popped ? "Popped out: drag it anywhere, also to another monitor." : "In the game window.");
        }
        Hint("A popped-out Prime Chat remembers where it was, monitor included, and so does the in-game one. Play in borderless windowed mode so the game does not minimise when you click the other window.");
    }

    /// <summary>The desktop window: an ordinary Windows window inside the plugin (no extra app), works with one monitor.</summary>
    private void DesktopWindowControls()
    {
        var open = ui.Host.DesktopWindowOpen;
        if (PrimeTheme.SecondaryButton(open ? "Close the desktop window" : "Open the desktop window")) ui.ToggleDesktopWindow();
        Hint("Chat in its own Windows window that you can move anywhere, even with one monitor (/pchat popout). It shows one tab, "
             + "remembers its position, size and Always-on-top state, and sends only lines you type there and confirm with Enter.");
    }

#if PRIMECHAT_DEV
    /// <summary>The companion app: a separate desktop window for chat, next to the game (works with one monitor).</summary>
    private void CompanionControls()
    {
        var s = S;
        var host = ui.Host;
        Check("Companion window (chat outside the game)", s.CompanionEnabled, v => s.CompanionEnabled = v);
        Hint("A separate Prime Chat window on your desktop, beside the game. It works with one monitor, where Pop out cannot. "
             + "It shows the same tabs and sends only lines you type there and confirm with Enter. It talks to the game "
             + "only on this PC, through a private Windows connection for your user; nothing goes online.");
        if (!s.CompanionEnabled) return;
        ImGui.Indent();
        var connected = host.CompanionConnected;
        var found = host.CompanionAppFound;
        if (PrimeTheme.SecondaryButton("Open the companion", disabled: connected || !found))
        {
            if (!host.OpenCompanion())
                ui.SetStatus("Could not start the companion app. Start Prime Chat Companion yourself.", StatusKind.Warning);
        }
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(connected ? Theme.Accent : Theme.Muted,
            connected ? "Connected." : found ? "Not connected yet." : "Waiting for the companion app.");
        if (!found && !connected)
            Hint("Start Prime Chat Companion yourself once (PrimeChat.Companion.exe). After that, this button can open it for you.");
        ImGui.Unindent();
    }
#endif

    // ------------------------------------------------------------------ Colours

    /// <summary>A checkbox "label" with a colour picker: on = your own colour for those lines, off = the channel colour.</summary>
    private void OwnColourRow(string label, uint? value, Action<uint?> set, ChatChannel defaultFrom)
    {
        ImGui.PushID(label);
        var on = value.HasValue;
        if (ImGui.Checkbox(label, ref on))
        {
            set(on ? Theme.ToRgba(ui.Host.ChannelColour(defaultFrom)) | 0xFF : null);
            Changed();
        }
        if (value.HasValue)
        {
            ImGui.SameLine();
            var col = Theme.FromRgba(value.Value);
            if (ImGui.ColorEdit4("##own", ref col, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoAlpha | ImGuiColorEditFlags.NoLabel))
            {
                col.W = 1f;
                set(Theme.ToRgba(col));
            }
            if (ImGui.IsItemDeactivatedAfterEdit()) Changed();
        }
        ImGui.PopID();
    }

    private void Colours()
    {
        var s = S;
        Check("Use the colours from the game's Log Window settings", s.UseGameColours, v => s.UseGameColours = v);
        ImGui.Checkbox("Only show player chat channels", ref onlyPlayerColours);
        OwnColourRow("My colour for my say and tell lines", s.MyColour, v => s.MyColour = v, ChatChannel.Say);
        Hint("On this PC. A tell partner can have a colour of their own: right-click their tell tab.");
        ImGui.Spacing();
        Hint("Click a colour to change it. Reset goes back to the game's colour.");
        ImGui.Spacing();

        if (!ImGui.BeginTable("##pc_colours", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerH, ImGui.GetContentRegionAvail()))
            return;
        try
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Channel", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Colour", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFontSize() * 4f);
            ImGui.TableSetupColumn("Game", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFontSize() * 3f);
            ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFontSize() * 4f);
            PrimeTheme.TableHeadersRow();
            foreach (var c in Channels.All)
            {
                if (c is ChatChannel.None or ChatChannel.Debug) continue;
                if (onlyPlayerColours && !Channels.IsPlayerChat(c)) continue;
                ImGui.PushID((nint)(ushort)c);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var col = ui.Host.ChannelColour(c);
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(col, Channels.DisplayName(c));
                ImGui.TableNextColumn();
                if (ImGui.ColorEdit4("##col", ref col, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.NoAlpha | ImGuiColorEditFlags.NoLabel))
                {
                    col.W = 1f;
                    s.ColourOverrides[c] = Theme.ToRgba(col);
                }
                if (ImGui.IsItemDeactivatedAfterEdit()) Changed();
                ImGui.TableNextColumn();
                var game = ui.Host.GameChannelColour(c);
                ImGui.ColorButton("##game", game, ImGuiColorEditFlags.NoTooltip | ImGuiColorEditFlags.NoAlpha);
                PrimeTheme.Tooltip("The game's colour for this channel");
                ImGui.TableNextColumn();
                var has = s.ColourOverrides.ContainsKey(c);
                ImGui.BeginDisabled(!has);
                if (PrimeTheme.SmallButton("Reset"))
                {
                    s.ColourOverrides.Remove(c);
                    Changed();
                }
                ImGui.EndDisabled();
                ImGui.PopID();
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    // ------------------------------------------------------------------ Tabs

    private void Tabs()
    {
        var s = S;
        var tabs = s.Tabs;

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Add a tab:");
        TabBar.PresetButtons("##add", key =>
        {
            var t = TabPresets.Create(key);
            tabs.Add(t);
            selectedTabId = t.Id;
            confirmDelete = false;
            Changed(true);
        }, sameLineFirst: true, custom: () =>
        {
            var t = new TabDefinition { Name = "New tab" };
            tabs.Add(t);
            selectedTabId = t.Id;
            confirmDelete = false;
            Changed(true);
        });
        PrimeTheme.Divider(2f);

        var listW = ImGui.GetFontSize() * 11f;
        if (ImGui.BeginChild("##pc_tablist", new Vector2(listW, 0), true))
        {
            for (var i = 0; i < tabs.Count; i++)
            {
                var t = tabs[i];
                ImGui.PushID((nint)i);
                if (ImGui.ArrowButton("##up", ImGuiDir.Up) && i > 0)
                {
                    (tabs[i - 1], tabs[i]) = (tabs[i], tabs[i - 1]);
                    Changed(true);
                }
                ImGui.SameLine(0, 2);
                if (ImGui.ArrowButton("##dn", ImGuiDir.Down) && i < tabs.Count - 1)
                {
                    (tabs[i + 1], tabs[i]) = (tabs[i], tabs[i + 1]);
                    Changed(true);
                }
                ImGui.SameLine();
                var label = t.TellPartner != null && !t.Name.Contains(t.TellPartner, StringComparison.OrdinalIgnoreCase)
                    ? $"{t.Name} ({t.TellPartner})"
                    : t.Name;
                if (ImGui.Selectable(label, t.Id == selectedTabId)) { selectedTabId = t.Id; confirmDelete = false; }
                if (t.TellPartner != null && ImGui.IsItemHovered()) PrimeTheme.Tooltip("Tell tab with " + t.TellPartner);
                ImGui.PopID();
            }
            if (tabs.Count == 0) ImGui.TextColored(Theme.Muted, "No tabs.");
        }
        ImGui.EndChild();
        ImGui.SameLine();

        if (ImGui.BeginChild("##pc_tabedit", Vector2.Zero, false, ImGuiWindowFlags.NavFlattened))
        {
            var idx = ChatUi.IndexOfTab(tabs, selectedTabId);
            if (idx < 0 && tabs.Count > 0) { idx = 0; selectedTabId = tabs[0].Id; confirmDelete = false; }
            if (idx >= 0) TabEditor(tabs, idx);
        }
        ImGui.EndChild();
    }

    private void TabEditor(List<TabDefinition> tabs, int idx)
    {
        var tab = tabs[idx];
        var name = tab.Name;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 12f);
        if (ImGui.InputText("Name", ref name, 40)) { if (name.Trim().Length > 0) tab.Name = name; }
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            var trimmed = tab.Name.Trim();
            if (trimmed.Length > 0) tab.Name = trimmed;
            Changed(true);
        }
        ImGui.SameLine();
        if (tab.TellPartner != null)
        {
            if (PrimeTheme.SecondaryButton("Close tell tab")) { ui.CloseTellTab(tab.Id); return; }
        }
        else if (!confirmDelete)
        {
            if (PrimeTheme.SecondaryButton("Remove...")) confirmDelete = true;
        }
        else
        {
            ImGui.TextColored(Theme.Warning, "Remove this tab?");
            ImGui.SameLine();
            if (PrimeTheme.SecondaryButton("Remove")) { confirmDelete = false; ui.RemoveTab(tab.Id); return; }
            ImGui.SameLine();
            if (PrimeTheme.SecondaryButton("Keep")) confirmDelete = false;
        }
        if (tab.TellPartner != null) ImGui.TextColored(Theme.Muted, "Tells with " + tab.TellPartner);

        Check("Fold / hide spam in this tab", tab.FoldSpam, v => tab.FoldSpam = v, true);
        ImGui.SameLine();
        Check("Count unread", tab.CountUnread, v => tab.CountUnread = v, true);
        ImGui.SameLine();
        Check("Channel tags", tab.ShowChannelTag, v => tab.ShowChannelTag = v, true);
        var tabFs = tab.FontSizePx;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 10f);
        if (ImGui.SliderFloat("Tab font size", ref tabFs, 0f, 40f, tabFs < 12f ? "Global" : "%.0f px"))
            tab.FontSizePx = tabFs < 12f ? 0f : MathF.Round(Math.Clamp(tabFs, 12f, 40f));
        if (ImGui.IsItemDeactivatedAfterEdit()) Changed(true);
        if (tab.FontSizePx >= 12f)
        {
            ImGui.SameLine();
            if (PrimeTheme.SmallButton("Use global##tabfs")) { tab.FontSizePx = 0f; Changed(true); }
        }

        if (TabPresets.IsOldCombinedParty(tab))
            Hint("This Party tab also shows alliance chat. For party chat only, reset its channels below; "
                + "an Alliance or Raid tab shows the alliance lines.");
        if (tab.PresetKey != null && tab.TellPartner == null)
        {
            if (PrimeTheme.SmallButton("Reset channels to the preset"))
            {
                tab.Channels = TabPresets.Create(tab.PresetKey).Channels;
                Changed(true);
            }
        }

        // ---- sources
        Header("Sender sources");
        Hint("Leave all unchecked to show every sender. Checked items limit this tab to those sources.");
        var srcs = tab.AllowedSources ??= new HashSet<RelationKind>();
        for (var i = 0; i < SourceKinds.Length; i++)
        {
            var (label, kind) = SourceKinds[i];
            if (i > 0) ImGui.SameLine();
            var on = srcs.Contains(kind);
            if (ImGui.Checkbox(label + "##src", ref on))
            {
                if (on) srcs.Add(kind); else srcs.Remove(kind);
                Changed(true);
            }
        }

        // ---- rules
        Header("Keyword and sender rules");
        Hint("Exclude rules win. If there are Include rules, a line must match at least one of them.");
        var invalid = ui.Host.Store.InvalidRules(tab.Id);
        if (tab.Rules.Count > 0 && ImGui.BeginTable("##pc_rules", 7, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.RowBg))
        {
            try
            {
                ImGui.TableSetupColumn("On");
                ImGui.TableSetupColumn("Mode");
                ImGui.TableSetupColumn("Field");
                ImGui.TableSetupColumn("Pattern", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Regex");
                ImGui.TableSetupColumn("Case");
                ImGui.TableSetupColumn("");
                PrimeTheme.TableHeadersRow();
                var remove = -1;
                for (var r = 0; r < tab.Rules.Count; r++)
                {
                    var rule = tab.Rules[r];
                    ImGui.PushID((nint)r);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    var en = rule.Enabled;
                    if (ImGui.Checkbox("##en", ref en)) { rule.Enabled = en; Changed(true); }
                    ImGui.TableNextColumn();
                    if (PrimeTheme.SmallButton(rule.Mode == RuleMode.Include ? "Include" : "Exclude"))
                    {
                        rule.Mode = rule.Mode == RuleMode.Include ? RuleMode.Exclude : RuleMode.Include;
                        Changed(true);
                    }
                    ImGui.TableNextColumn();
                    if (PrimeTheme.SmallButton(rule.Field == RuleField.Text ? "Text" : "Sender"))
                    {
                        rule.Field = rule.Field == RuleField.Text ? RuleField.Sender : RuleField.Text;
                        Changed(true);
                    }
                    ImGui.TableNextColumn();
                    var pat = rule.Pattern;
                    ImGui.SetNextItemWidth(-1);
                    if (ImGui.InputText("##pat", ref pat, 200)) rule.Pattern = pat;
                    if (ImGui.IsItemDeactivatedAfterEdit()) Changed(true);
                    if (Contains(invalid, r))
                    {
                        ImGui.TextColored(Theme.Error, "Invalid regex: this rule never matches.");
                    }
                    ImGui.TableNextColumn();
                    var rx = rule.IsRegex;
                    if (ImGui.Checkbox("##rx", ref rx)) { rule.IsRegex = rx; Changed(true); }
                    ImGui.TableNextColumn();
                    var cs = rule.CaseSensitive;
                    if (ImGui.Checkbox("##cs", ref cs)) { rule.CaseSensitive = cs; Changed(true); }
                    ImGui.TableNextColumn();
                    if (PrimeTheme.SmallButton("Delete")) remove = r;
                    ImGui.PopID();
                }
                if (remove >= 0) { tab.Rules.RemoveAt(remove); Changed(true); }
            }
            finally
            {
                ImGui.EndTable();
            }
        }
        if (PrimeTheme.SmallButton("Add include rule")) { tab.Rules.Add(new FilterRule { Mode = RuleMode.Include }); Changed(true); }
        ImGui.SameLine();
        if (PrimeTheme.SmallButton("Add exclude rule")) { tab.Rules.Add(new FilterRule { Mode = RuleMode.Exclude }); Changed(true); }

        // ---- channels
        Header("Channels in this tab");
        ChatChannel? groupStart = null;
        ChannelGroup? last = null;
        var col = 0;
        foreach (var c in Channels.All)
        {
            if (c is ChatChannel.None or ChatChannel.Debug) continue;
            var g = Channels.GroupOf(c);
            if (g != last)
            {
                last = g;
                groupStart = c;
                col = 0;
                ImGui.Spacing();
                ImGui.TextColored(PrimeColors.Gold, Channels.GroupName(g));
                ImGui.SameLine();
                ImGui.PushID((nint)(1000 + (int)g));
                if (PrimeTheme.SmallButton("all")) { SetGroup(tab, g, true); }
                ImGui.SameLine();
                if (PrimeTheme.SmallButton("none")) { SetGroup(tab, g, false); }
                ImGui.PopID();
            }
            if (col > 0 && col % 3 != 0) ImGui.SameLine(ImGui.GetFontSize() * 11f * (col % 3));
            col++;
            var on = tab.Channels.Contains(c);
            ImGui.PushID((nint)(ushort)c);
            if (ImGui.Checkbox(Channels.DisplayName(c), ref on))
            {
                if (on) tab.Channels.Add(c); else tab.Channels.Remove(c);
                Changed(true);
            }
            ImGui.PopID();
        }
        _ = groupStart;
    }

    private void SetGroup(TabDefinition tab, ChannelGroup g, bool on)
    {
        foreach (var c in Channels.All)
        {
            if (c is ChatChannel.None or ChatChannel.Debug || Channels.GroupOf(c) != g) continue;
            if (on) tab.Channels.Add(c); else tab.Channels.Remove(c);
        }
        Changed(true);
    }

    private static bool Contains(IReadOnlyList<int> list, int v)
    {
        for (var i = 0; i < list.Count; i++) if (list[i] == v) return true;
        return false;
    }

    // ------------------------------------------------------------------ Spam

    private void Spam()
    {
        var s = S;
        Hint("Show: like any line. Fold: a run of these becomes one line \"12 loot messages\" (click to open). Hide: not shown (still saved in history).");
        Hint("Tabs with \"Fold / hide spam\" off (like Sys) always show everything.");
        if (ImGui.BeginTable("##pc_spam", 4, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.RowBg))
        {
            try
            {
                foreach (var cat in SpamCategories)
                {
                    ImGui.PushID((nint)(int)cat);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(SpamLabel(cat));
                    var mode = s.Spam.TryGetValue(cat, out var m) ? m : SpamMode.Show;
                    foreach (var opt in new[] { SpamMode.Show, SpamMode.Fold, SpamMode.Hide })
                    {
                        ImGui.TableNextColumn();
                        if (ImGui.RadioButton(opt.ToString(), mode == opt) && mode != opt)
                        {
                            s.Spam[cat] = opt;
                            Changed();
                        }
                    }
                    ImGui.PopID();
                }
            }
            finally
            {
                ImGui.EndTable();
            }
        }
        var run = s.FoldMinRun;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 10f);
        if (ImGui.SliderInt("Fold runs of at least", ref run, 2, 20, "%d lines")) s.FoldMinRun = Math.Clamp(run, 2, 100);
        if (ImGui.IsItemDeactivatedAfterEdit()) Changed();

        Header("Loot keywords");
        Hint("System messages containing one of these count as loot (match ignores case).");
        var remove = -1;
        for (var i = 0; i < s.LootKeywords.Count; i++)
        {
            ImGui.PushID((nint)i);
            var k = s.LootKeywords[i];
            ImGui.SetNextItemWidth(ImGui.GetFontSize() * 14f);
            if (ImGui.InputText("##kw", ref k, 80)) s.LootKeywords[i] = k;
            if (ImGui.IsItemDeactivatedAfterEdit())
            {
                if (string.IsNullOrWhiteSpace(s.LootKeywords[i])) remove = i;
                else Changed();
            }
            ImGui.SameLine();
            if (PrimeTheme.SmallButton("Delete")) remove = i;
            ImGui.PopID();
        }
        if (remove >= 0) { s.LootKeywords.RemoveAt(remove); Changed(); }
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 14f);
        var add = ImGui.InputTextWithHint("##kwnew", "New keyword", ref newKeyword, 80, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        if ((PrimeTheme.SmallButton("Add") || add) && newKeyword.Length > 0)
        {
            if (!string.IsNullOrWhiteSpace(newKeyword)
                && !s.LootKeywords.Exists(x => string.Equals(x, newKeyword, StringComparison.OrdinalIgnoreCase)))
            {
                s.LootKeywords.Add(newKeyword);
                Changed();
            }
            newKeyword = "";
        }
    }

    internal static string SpamLabel(SpamCategory c) => c switch
    {
        SpamCategory.Loot => "Loot (\"You obtain...\")",
        SpamCategory.LootRolls => "Loot rolls (Need / Greed)",
        SpamCategory.Combat => "Combat (damage, buffs...)",
        SpamCategory.Crafting => "Crafting",
        SpamCategory.Gathering => "Gathering",
        SpamCategory.Progress => "Progress (EXP, levels)",
        SpamCategory.Emotes => "Standard emotes",
        SpamCategory.Npc => "NPC dialogue",
        SpamCategory.LoginLogout => "FC / PvP login and logout",
        SpamCategory.Recruitment => "Recruitment notices",
        _ => c.ToString(),
    };

    // ------------------------------------------------------------------ Input & controller

    /// <summary>2026-12-10 auto channel (Core/AutoChannel.cs): the switch and one channel per situation.</summary>
    private void AutoChannelControls()
    {
        var s = S;
        Header("Channel by place");
        Check("Pick the input channel by where you are", s.AutoChannel, v => s.AutoChannel = v);
        Hint("Changes only when you enter or leave a duty or an alliance forms, never while you are typing. A channel you pick by hand stays until the next change. A tab that does not show a channel keeps its own (a Linkshell tab stays on its Linkshell).");
        if (!s.AutoChannel) return;
        ImGui.Indent();
        AutoChannelCombo("Outside duties", s.AutoChannelOutside, v => s.AutoChannelOutside = v);
        Hint("With no Free Company, the channel you had before the duty comes back. Leaving a duty together with friends also returns to this channel: pick Party by hand for the next line.");
        AutoChannelCombo("Duty with one party", s.AutoChannelParty, v => s.AutoChannelParty = v);
        Hint("Dungeons, trials, 8-player raids, and field operations while you are in a party. Alone in a duty (Trust, Duty Support, solo) the channel is left alone.");
        AutoChannelCombo("Alliance", s.AutoChannelAlliance, v => s.AutoChannelAlliance = v);
        Hint("Alliance raids and other duties of several parties, once the alliance has formed.");
        ImGui.Unindent();
    }

    /// <summary>Optional message after a duty is completed (Core/GgMessage.cs, Game/GgDriver.cs).</summary>
    private void DutyCompleteControls()
    {
        var g = S.Gg ??= new GgSettings();
        Header("After a duty");
        Check("Send a message when the duty is complete", g.Enabled, v => g.Enabled = v);
        Hint("Once per duty, after the last boss, to the people you ran it with. Not when you are alone or with NPCs only, not after you have left, and never while you are typing: it waits for you, then goes or is dropped 15 s past its time.");
        if (!g.Enabled) return;
        ImGui.Indent();
        var text = g.Messages ?? "";
        if (ImGui.InputTextMultiline("Message##pc_gg", ref text, 2000, new Vector2(ImGui.GetFontSize() * 18f, ImGui.GetTextLineHeight() * 4.5f)))
            g.Messages = text;
        if (ImGui.IsItemDeactivatedAfterEdit()) Changed();
        var usable = GgMessage.Usable(g.Messages).Count;
        Hint(usable == 0 ? "No message to send: write one (a line starting with / is skipped)."
            : usable == 1 ? "One message. Write more lines to have one picked at random each time."
            : usable + " messages: one is picked at random, never the same one twice in a row.");
        var delay = g.DelaySeconds;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 10f);
        if (ImGui.SliderFloat("Delay##pc_gg", ref delay, 0f, GgSettings.MaxDelaySeconds, "%.0f s"))
            g.DelaySeconds = MathF.Round(Math.Clamp(delay, 0f, GgSettings.MaxDelaySeconds));
        if (ImGui.IsItemDeactivatedAfterEdit()) Changed();
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 14f);
        if (ImGui.BeginCombo("Channel##pc_gg", GgMessage.ChannelLabel(g.Channel)))
        {
            try
            {
                foreach (var c in new[] { GgChannel.Party, GgChannel.Alliance, GgChannel.Say })
                {
                    if (ImGui.Selectable(GgMessage.ChannelLabel(c), c == g.Channel))
                    {
                        g.Channel = c;
                        Changed();
                    }
                }
            }
            finally
            {
                ImGui.EndCombo();
            }
        }
        ImGui.Unindent();
    }

    private void AutoChannelCombo(string label, SendChannel value, Action<SendChannel> set)
    {
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 10f);
        if (!ImGui.BeginCombo(label, SendChannels.Label(value))) return;
        try
        {
            foreach (var c in SendChannels.All)
            {
                if (!AutoChannel.Choosable(c)) continue;
                if (ImGui.Selectable(SendChannels.Label(c), c == value))
                {
                    set(c);
                    Changed();
                }
                if (c == value) ImGui.SetItemDefaultFocus();
            }
        }
        finally
        {
            ImGui.EndCombo();
        }
    }

    private void InputAndController()
    {
        var s = S;
        Header("Native chat");
        Check("Hide the game's chat window while Prime Chat is open", s.HideNativeChat, v => s.HideNativeChat = v);
        Hint("On by default. It comes back when Prime Chat is closed, collapsed, disabled or unloaded, and after logout. In cutscenes and with the UI hidden the game hides its chat itself; Prime Chat takes over again shortly after.");
        Check("Keep Prime Chat on screen in group pose", s.ShowInGroupPose, v => s.ShowInGroupPose = v);
        Hint("On by default. Off: Dalamud hides Prime Chat in group pose and the game's chat comes back there. Your hide UI key still hides it for screenshots.");
        if (s.HideNativeChat)
        {
            ImGui.Indent();
            Check("The game's chat key (Enter, /) opens Prime Chat's input instead", s.RedirectGameChatKey, v => s.RedirectGameChatKey = v);
            Check("Move item & skill tooltips out from under Prime Chat", s.ScootTooltipsUnderChat, v => s.ScootTooltipsUnderChat = v);
            Check("Scoot HUD elements beneath Prime Chat to the other side of the screen", s.ScootHudUnderChat, v => s.ScootHudUnderChat = v);
            Hint("Tooltips move out from under Prime Chat by default. Turn this on as well to scoot the game's other HUD widgets and corner prompts to the opposite side (paused during HUD Layout).");
            ImGui.Unindent();
            Check("\"Link in chat (Prime Chat)\" in the inventory right-click menu", s.InventoryLinkMenu, v => s.InventoryLinkMenu = v);
            ImGui.TextColored(Theme.Muted, ui.Host.NativeChatHidden ? "The game's chat window is hidden right now." : "The game's chat window is visible right now.");
        }
        Check("The game's Link puts links into Prime Chat's input", s.GameLinksToPrimeChat, v => s.GameLinksToPrimeChat = v);
        Hint("On by default: items, the map flag, quests, statuses and Party Finder listings. Off: they go into the game's own chat box while it is shown.");

        Header("Keyboard");
        Check("Stay in the input box after sending", s.StayInInputAfterSend, v => s.StayInInputAfterSend = v);
        Hint("Off (default): like the game's chat, Enter sends and leaves the box, so WASD moves your character again.");
        Check("A channel command alone switches the channel", s.ChannelCommandSwitches, v => s.ChannelCommandSwitches = v);
        Hint("On by default, as in the game: /s, /p, /a, /y, /sh, /fc, /n, /pt, /l1 to /l8, /l, /cwl1 to /cwl8, /cwl, or /t First Last@World, with no message, switches the channel and sends nothing.");
        Check("Channel shortcuts (Alt+S/P/A/Y/H/G/L/R)", s.ChannelHotkeys, v => s.ChannelHotkeys = v);
        Hint("Alt+S Say, Alt+P Party, Alt+A Alliance, Alt+Y Yell, Alt+H Shout, Alt+G Free Company, Alt+L Linkshell, Alt+R Reply.");
        var current = Array.FindIndex(FocusKeys, k => k.Vk == s.FocusKey);
        if (current < 0) current = 0;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 8f);
        if (ImGui.BeginCombo("Focus key", FocusKeys[current].Label))
        {
            for (var i = 0; i < FocusKeys.Length; i++)
            {
                if (ImGui.Selectable(FocusKeys[i].Label, i == current))
                {
                    s.FocusKey = FocusKeys[i].Vk;
                    Changed();
                }
                if (i == current) ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        Check("Ctrl", s.FocusKeyCtrl, v => s.FocusKeyCtrl = v);
        ImGui.SameLine();
        Check("Shift", s.FocusKeyShift, v => s.FocusKeyShift = v);
        ImGui.SameLine();
        Check("Alt", s.FocusKeyAlt, v => s.FocusKeyAlt = v);
        Hint("Optional: puts the cursor in Prime Chat's input from anywhere. You can also use /pchat focus.");
        var hs = s.InputHistorySize;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 10f);
        if (ImGui.SliderInt("Lines remembered for Up / Down", ref hs, 10, 500)) s.InputHistorySize = Math.Clamp(hs, 1, 1000);
        if (ImGui.IsItemDeactivatedAfterEdit()) Changed();

        KeyTable();

        AutoChannelControls();
        DutyCompleteControls();

        Header("Controller (optional)");
        var padOn = ui.Host.Pad.PadMode;
        if (PrimeTheme.SecondaryButton(padOn ? "Leave controller mode" : "Controller mode")) ui.Pad.Toggle();
        ImGui.SameLine();
        ImGui.TextColored(Theme.Muted, padOn ? "On: the pad controls Prime Chat." : "Off: the pad controls the game.");
        if (ui.Pad.NotAvailable) ImGui.TextColored(Theme.Warning, PadNav.Unavailable);
        Check("Leave controller mode when combat starts", s.PadModeExitOnCombat, v => s.PadModeExitOnCombat = v);
        Choice("Controller button", "##pc_padbutton", (int)s.PadButton, v => s.PadButton = (PadButtonMode)v, PadButtonNames);
        Hint("The gamepad button on the window. Auto shows it from your first controller press this session. Controller mode is always here and on /pchat pad.");
        Hint("Tip: put /pchat pad in a macro on your cross hotbar. To type, open the on-screen keyboard: the Keyboard button after the input, or A on the input.");
        PadTable();
    }

    private static void KeyTable()
    {
        if (!ImGui.CollapsingHeader("Keyboard and mouse shortcuts")) return;
        Table("##pc_keys", new[]
        {
            ("Enter (in the input)", "Send (on a controller: Send or Start on the on-screen keyboard)"),
            ("Enter (window focused)", "Put the cursor in the input"),
            ("Esc", "Leave the input / close search / close a menu (never closes the window)"),
            ("Up / Down (in the input)", "Lines you sent before"),
            ("Ctrl+Up / Ctrl+Down (in the input)", "Previous / next channel"),
            ("Ctrl+Tab / Ctrl+Shift+Tab", "Next / previous tab"),
            ("Ctrl+PageDown / Ctrl+PageUp", "Next / previous tab"),
            ("Alt+1 ... Alt+9", "Go to tab 1-9"),
            ("PageUp / PageDown", "Scroll a page"),
            ("Ctrl+Home / Ctrl+End", "Oldest / newest"),
            ("Ctrl+F", "Search (again: back to the search box)"),
            ("Alt+F", "Filter this tab (show only lines that contain...)"),
            ("Ctrl+R", "Reply to the last tell (fills in the input; you still press Enter)"),
            ("Alt+S / P / A / Y / H / G / L / R", "Switch channel (Say, Party, Alliance, Yell, Shout, FC, Linkshell, Reply)"),
            ("Alt+U", "Next tab with unread lines"),
            ("Ctrl+U", "Back to the \"New\" marker"),
            ("Ctrl+W", "Close the tell tab on screen when the input box is empty (it comes back as you left it at the next tell)"),
            ("/", "Start typing a command"),
            ("Menu key or Shift+F10", "Menu of the focused message or link"),
            ("Mouse", "Wheel scrolls, hover shows details, click opens, right-click shows a menu"),
        });
    }

    private static void PadTable()
    {
        if (!ImGui.CollapsingHeader("Controller buttons")) return;
        Table("##pc_pad", new[]
        {
            ("D-pad / left stick", "Move between tabs, messages, links, input and buttons"),
            ("A / Cross", "Open (a link's menu, a folded group, a tab; on the input: the on-screen keyboard)"),
            ("B / Circle", "Back (close a menu, leave the input)"),
            ("Y / Triangle", "Edit the focused text field (on the input: the on-screen keyboard)"),
            ("L1 / R1", "Previous / next tab"),
            ("L2", "Next tab with unread lines"),
            ("R2", "Close the tell tab on screen when the input box is empty (it comes back as you left it at the next tell)"),
            ("Right stick", "Scroll"),
            ("R3", "Jump to the newest message"),
            ("Select", "Menu of the focused message or link"),
            ("Start", "Leave controller mode (on the on-screen keyboard: send)"),
            ("On the on-screen keyboard", "D-pad / left stick move, A types the key, B deletes, Y space, L1 shift, Start sends, the Close key closes it"),
        });
    }

    private static void Table(string id, (string Key, string What)[] rows)
    {
        if (!ImGui.BeginTable(id, 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
        foreach (var (k, w) in rows)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(k);
            ImGui.TableNextColumn();
            ImGui.TextWrapped(w);
        }
        ImGui.EndTable();
    }

    // ------------------------------------------------------------------ History

    private void History()
    {
        var s = S;
        Hint("History is saved on this PC, in the plugin's config folder.");
        Check("Save chat history", s.HistoryEnabled, v => s.HistoryEnabled = v);
        if (s.HistoryEnabled)
        {
            ImGui.SameLine();
            var paused = ui.Host.HistoryPaused;
            if (ImGui.Checkbox("Pause (until the game restarts)", ref paused)) ui.Host.HistoryPaused = paused;
            PrimeTheme.Tooltip("Nothing new is saved while paused. Not remembered: saving starts again after a restart.");
            var tellsOff = TellChannels.TrueForAll(c => s.HistoryExcludedChannels.Contains(c));
            if (ImGui.Checkbox("Don't save tells", ref tellsOff))
            {
                foreach (var c in TellChannels)
                    if (tellsOff) s.HistoryExcludedChannels.Add(c); else s.HistoryExcludedChannels.Remove(c);
                Changed();
            }
            PrimeTheme.Tooltip("Tells (in, out and GM) are shown but never written to the history files.");
        }
        var days = s.HistoryRetentionDays;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 8f);
        if (ImGui.InputInt("Keep for (days, 0 = until the size limit)", ref days, 1, 30)) s.HistoryRetentionDays = Math.Clamp(days, 0, 3650);
        if (ImGui.IsItemDeactivatedAfterEdit()) Changed();
        var total = s.HistoryMaxTotalMb;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 8f);
        if (ImGui.InputInt("Max total size (MB)", ref total, 8, 64)) s.HistoryMaxTotalMb = Math.Clamp(total, 8, 4096);
        if (ImGui.IsItemDeactivatedAfterEdit()) Changed();
        var file = s.HistoryMaxFileMb;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 8f);
        if (ImGui.InputInt("Max file size (MB)", ref file, 1, 4)) s.HistoryMaxFileMb = Math.Clamp(file, 1, 64);
        if (ImGui.IsItemDeactivatedAfterEdit()) Changed();
        var restore = s.RestoreOnStart;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 8f);
        if (ImGui.InputInt("Lines put back in the chat at start", ref restore, 100, 500)) s.RestoreOnStart = Math.Clamp(restore, 0, 20000);
        if (ImGui.IsItemDeactivatedAfterEdit()) Changed();

        var excl = s.HistoryExcludedChannels.Count;
        if (PrimeTheme.SecondaryButton("Channels not saved (" + excl.ToString(CultureInfo.InvariantCulture) + ")...")) ImGui.OpenPopup("##pc_hexcl");
        if (ImGui.BeginPopup("##pc_hexcl"))
        {
            try
            {
                if (PrimeTheme.SmallButton("Only combat"))
                {
                    s.HistoryExcludedChannels.Clear();
                    foreach (var c in Channels.All) if (Channels.IsCombat(c)) s.HistoryExcludedChannels.Add(c);
                    Changed();
                }
                ImGui.SameLine();
                if (PrimeTheme.SmallButton("Save everything")) { s.HistoryExcludedChannels.Clear(); Changed(); }
                if (ImGui.BeginChild("##pc_hexlist", new Vector2(ImGui.GetFontSize() * 16f, ImGui.GetFontSize() * 18f)))
                {
                    foreach (var c in Channels.All)
                    {
                        if (c is ChatChannel.None or ChatChannel.Debug) continue;
                        var on = s.HistoryExcludedChannels.Contains(c);
                        ImGui.PushID((nint)(ushort)c);
                        if (ImGui.Checkbox(Channels.DisplayName(c), ref on))
                        {
                            if (on) s.HistoryExcludedChannels.Add(c); else s.HistoryExcludedChannels.Remove(c);
                            Changed();
                        }
                        ImGui.PopID();
                    }
                }
                ImGui.EndChild();
            }
            finally
            {
                ImGui.EndPopup();
            }
        }

        Header("Stored");
        var now = Environment.TickCount64;
        if (now - statsAt > 3000)
        {
            statsAt = now;
            try { stats = ui.Host.History.GetStats(); }
            catch (Exception ex) { ui.ReportError(ex, "history stats"); }
        }
        ImGui.TextUnformatted(string.Format(CultureInfo.InvariantCulture, "{0} files, {1:0.0} MB", stats.Files, stats.TotalBytes / 1048576.0));
        if (stats.Oldest.HasValue && stats.Newest.HasValue)
            ImGui.TextUnformatted("From " + stats.Oldest.Value.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                                 + " to " + stats.Newest.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        if (ui.Host.HistoryDeletePending)
        {
            ImGui.TextColored(Theme.Warning, "Deleting history...");
            statsAfterDelete = true;
        }
        else if (statsAfterDelete)
        {
            statsAfterDelete = false;
            statsAt = 0; // refresh on the next frame
        }
        else if (stats.Pending > 0) ImGui.TextColored(Theme.Muted, stats.Pending.ToString(CultureInfo.InvariantCulture) + " lines waiting to be written");
        var err = ui.Host.History.LastError;
        if (err != null) ImGui.TextColored(Theme.Error, "Last error: " + err);

        if (PrimeTheme.SecondaryButton("Open history folder")) ui.Host.OpenHistoryFolder();
        ImGui.SameLine();
        if (PrimeTheme.SecondaryButton("Delete all history...")) ImGui.OpenPopup("Delete history?##pc_hdel");
        if (ImGui.BeginPopupModal("Delete history?##pc_hdel", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings))
        {
            try
            {
                ImGui.TextUnformatted("Delete every saved chat line on this PC?");
                ImGui.TextColored(Theme.Warning, "This cannot be undone. The chat on screen stays until you close the game.");
                if (PrimeTheme.SecondaryButton("Delete"))
                {
                    try
                    {
                        ui.Host.DeleteAllHistory(); // done by the background history worker, not in the draw
                        statsAt = 0;
                        ui.SetStatus("Deleting history...", StatusKind.Info);
                    }
                    catch (Exception ex) { ui.ReportError(ex, "history delete"); }
                    ImGui.CloseCurrentPopup();
                }
                ImGui.SameLine();
                if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
                if (PrimeTheme.SecondaryButton("Cancel") || ImGui.IsKeyPressed(ImGuiKey.Escape) || ui.PadBackPressed) ImGui.CloseCurrentPopup();
                ImGui.SetItemDefaultFocus();
            }
            finally
            {
                ImGui.EndPopup();
            }
        }
    }

    // ------------------------------------------------------------------ About

    private static readonly List<ChatChannel> TellChannels = new() { ChatChannel.TellIncoming, ChatChannel.TellOutgoing, ChatChannel.GmTell };

    private void About()
    {
        ImGui.TextUnformatted("Prime Chat - a readable, searchable chat window.");
        ImGui.Spacing();
        if (ui.Theme.PrimaryButton("Launch Style Setup Wizard")) ui.OpenSetupWizard();
        ImGui.Spacing();
        ImGui.PushTextWrapPos(0);
        ImGui.BulletText("Your chat history is saved on this PC, in the plugin's config folder, and you can delete it from the settings.");
        ImGui.BulletText("Nothing is uploaded: no telemetry and no web calls, except a link you click and confirm.");
        ImGui.BulletText("Other players' names and messages are never written to the plugin log.");
        ImGui.BulletText("The game's chat window is restored when Prime Chat closes or unloads.");
        ImGui.PopTextWrapPos();
        ImGui.Spacing();
        ImGui.TextColored(ui.Theme.TextMuted, "Commands: /pchat (window), /pchat settings, /pchat setup, /pchat rp, /pchat focus, /pchat reply, /pchat pad (controller mode), /pchat popout (desktop window).");
    }

    // ------------------------------------------------------------------ helpers

    private void Check(string label, bool value, Action<bool> set, bool tabs = false)
    {
        var v = value;
        if (ImGui.Checkbox(label, ref v))
        {
            set(v);
            Changed(tabs);
        }
    }

    private void Header(string text) => ui.Theme.Section(text);

    private void Hint(string text) => ui.Theme.Muted(text);

    private static (string, int)[] BuildFocusKeys()
    {
        var list = new List<(string, int)> { ("None", 0) };
        for (var i = 1; i <= 12; i++) list.Add(("F" + i.ToString(CultureInfo.InvariantCulture), 0x6F + i));
        for (var c = 'A'; c <= 'Z'; c++) list.Add((c.ToString(), c));
        for (var c = '0'; c <= '9'; c++) list.Add((c.ToString(), c));
        list.Add(("Insert", 0x2D));
        list.Add(("Home", 0x24));
        list.Add(("End", 0x23));
        list.Add(("Pause", 0x13));
        list.Add(("Scroll Lock", 0x91));
        return list.ToArray();
    }
}
