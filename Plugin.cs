// See docs/dev/DESIGN.md §6.1.
using System;
using System.IO;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using PrimeChat.Core;
using PrimeShared;
using PrimeChat.Game;
using PrimeChat.UI;

namespace PrimeChat;

/// <summary>
/// PrimeChat: a local-only replacement for the game's chat window.
/// Sends chat only on a player's confirmation. The native player menu handles social actions.
/// Restore game UI on unload and keep chat history local.
/// </summary>
public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/pchat";

    public Configuration Config { get; }
    public ChatStore Store { get; }
    public IHistoryStore History => Host.History;
    public ChatHost Host { get; }
    public ChatUi Ui { get; }
    private readonly WindowSystem windows = new("PrimeChat"); // internal ImGui ID scope: stays "PrimeChat"
    private readonly IDalamudPluginInterface pi;
    private readonly System.Threading.CancellationTokenSource warm = new();

    public Plugin(IDalamudPluginInterface pi)
    {
        this.pi = pi;
        pi.Create<Svc>();
        // compile the plugin off the game's thread while the rest loads (the first draw waits for the UI part, max 1 s)
        Warmup.Start(typeof(Plugin).Assembly, warm.Token);
        try
        {
            Config = Configuration.Load(pi);
            if (!Config.Initialised || Config.Settings.Tabs.Count == 0)
            {
                Config.Settings.Tabs = TabPresets.Defaults();
                Config.Initialised = true;
                try { Config.Save(); } catch (Exception ex) { Svc.Log.Warning(ex, "PrimeChat: first-run config not saved"); }
            }
            else if (Config.MigratedThisLoad)
            {
                // a one-time change ran (v2: hide the game's chat window by default): save so it never runs again
                try { Config.Save(); } catch (Exception ex) { Svc.Log.Warning(ex, "PrimeChat: migrated config not saved"); }
            }
            var s = Config.Settings;
            // A start at the title screen follows a closed game or a logout: that session's tell tabs are hidden (pinned ones
            // stay). A reload while logged in keeps them. Their lines stay in the history; the next tell shows a tab again.
            var putAway = 0;
            try
            {
                putAway = TellTabs.AtPluginStart(Svc.ClientState.IsLoggedIn, s.Tabs, s.HiddenTellTabs);
                if (putAway > 0) Config.Save();
            }
            catch (Exception ex) { Svc.Log.Warning(ex, "PrimeChat: tell tabs not hidden"); }
            // The shared base-game look: the game's own fonts for headings and buttons (created once, never in a draw).
            try { PrimeTheme.Fonts = new PrimeFonts(pi.UiBuilder.FontAtlas, s.GameFontForUi); }
            catch (Exception ex) { Svc.Log.Warning(ex, "PrimeChat: game fonts for the UI not created"); }
            var historyDir = Path.Combine(pi.ConfigDirectory.FullName, "history");
            var historyStore = new JsonlHistoryStore(s.ToHistoryOptions(historyDir));
            Store = new ChatStore(s.MaxMessagesInMemory, s.Tabs, s.AutoTellTabs, s.MaxTellTabs, s.HiddenTellTabs);
            Host = new ChatHost(Config, Store, historyStore, historyDir);
            Ui = new ChatUi(Host, windows);
            if (putAway > 0) Ui.ReportInfo(TellTabs.PutAwayNote(putAway));
        }
        catch
        {
            // Failed before the draw and command hooks: stop the warm-up and release the UI fonts, so a failed load leaves
            // nothing running until the game restarts.
            try { warm.Cancel(); } catch (Exception) { }
            if (Host != null)
            {
                try { Host.Dispose(); } catch (Exception) { }
                try { Host.DisposeFonts(); } catch (Exception) { }
            }
            try { PrimeTheme.Fonts?.Dispose(); } catch (Exception) { }
            PrimeTheme.Fonts = null;
            throw;
        }
        // UI error sink: only the place, exception type and stack (never chat text, names or exception messages).
        ChatUi.ErrorLog = msg => { try { Svc.Log.Warning(msg); } catch (Exception) { /* never throw from logging */ } };

        // Host.OnDraw first: font swaps happen before any window pushes a font.
        pi.UiBuilder.Draw += Host.OnDraw;
        pi.UiBuilder.Draw += DrawWindows;
        pi.UiBuilder.OpenMainUi += OnOpenMain;
        pi.UiBuilder.OpenConfigUi += OnOpenConfig;
        try
        {
            Host.Start(Ui);
            Svc.Commands.AddHandler(Command, new CommandInfo(OnCommand)
            {
                HelpMessage = "Open or close Prime Chat. /pchat rp: toggle RP mode · /pchat settings (or config): the settings window · /pchat native: show the game chat box · /pchat accessible: restore Dalamud styling for settings · /pchat setup: style & icon setup wizard · /pchat focus: put the cursor in the input box · /pchat reply (or r): start a tell to whoever last sent you one · /pchat pad: controller mode on or off (Start leaves it) · /pchat popout (or window): the desktop window",
            });
        }
        catch
        {
            // Half-started: undo every subscription and game UI change before Dalamud reports the load failure.
            Dispose();
            throw;
        }
    }

    private void DrawWindows()
    {
        if (!Warmup.DrawMayStart) return; // the game's own chat stays visible meanwhile (PrimeChat counts as not drawn)
        var t0 = PrimeChat.Game.UpdateProfile.Stamp();
        var allocA0 = PrimeShared.StallMonitor.AllocStamp();
        try { windows.Draw(); }
        catch (Exception ex) { BridgeLog.Warn(ex, "window draw"); }
        Host.Profile.Drawn(1, t0);
        Host.Stalls?.NoteOwn(t0);
        Host.Stalls?.NoteOwnAlloc(allocA0);
        if (!Host.IsLoggedIn) return; // title screen / loading: the rescue button is for a logged-in player
        try { Ui.DrawNoChatRescue(Host.NoChat); }
        catch (Exception ex) { BridgeLog.Warn(ex, "no-chat button"); }
    }

    private void OnOpenMain()
    {
        try { Ui.Open(); } catch (Exception ex) { BridgeLog.Warn(ex, "open main ui"); }
    }

    private void OnOpenConfig()
    {
        try { Ui.OpenSettings(); } catch (Exception ex) { BridgeLog.Warn(ex, "open settings"); }
    }

    private void OnCommand(string cmd, string args)
    {
        try
        {
            switch ((args ?? "").Trim().ToLowerInvariant())
            {
                case "": Ui.Toggle(); break;
                case "settings": case "config": Ui.OpenSettings(); break;
                case "native":
                    Host.Settings.HideNativeChat = false;
                    Ui.Changed(false, layout: false);
                    Ui.ReportInfo("Game chat is visible. You can hide it again in settings.");
                    break;
                case "accessible":
                    Ui.UseDalamudSettings();
                    break;
                case "setup": case "wizard": Ui.OpenSetupWizard(); break;
                case "rp": Ui.Open(); Ui.ToggleRpMode(); break;
                case "focus": Ui.FocusInput(); break;
                case "reply": case "r": Ui.ReplyToLastTell(); break;
                case "pad": Ui.TogglePadMode(); break;
                case "popout": case "window": Ui.ToggleDesktopWindow(); break;
                default: Ui.Toggle(); break;
            }
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "command"); }
    }

    public void Dispose()
    {
        try { warm.Cancel(); } catch (Exception) { }
        try { Svc.Commands.RemoveHandler(Command); } catch (Exception ex) { Svc.Log.Warning(ex, "PrimeChat: command removal"); }
        pi.UiBuilder.Draw -= DrawWindows;
        pi.UiBuilder.Draw -= Host.OnDraw;
        pi.UiBuilder.OpenMainUi -= OnOpenMain;
        pi.UiBuilder.OpenConfigUi -= OnOpenConfig;
        // Host.Dispose: unsubscribe events -> controller mode off -> native chat restored (framework thread)
        // -> history loop stopped + final flush. Then save, then the UI, then fonts.
        try { Host.Dispose(); } catch (Exception ex) { Svc.Log.Warning(ex, "PrimeChat: host dispose"); }
        try { Config.Save(); } catch (Exception ex) { Svc.Log.Warning(ex, "PrimeChat: config not saved on unload"); }
        try { windows.RemoveAllWindows(); } catch (Exception ex) { Svc.Log.Warning(ex, "PrimeChat: remove windows"); }
        try { Ui.Dispose(); } catch (Exception ex) { Svc.Log.Warning(ex, "PrimeChat: ui dispose"); }
        ChatUi.ErrorLog = null;
        Host.DisposeFonts();
        try { PrimeTheme.Fonts?.Dispose(); } catch (Exception ex) { Svc.Log.Warning(ex, "PrimeChat: ui fonts dispose"); }
        PrimeTheme.Fonts = null;
    }
}
