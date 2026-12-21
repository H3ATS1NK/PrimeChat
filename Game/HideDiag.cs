// diag.txt: what the native-chat hiding and the Enter redirect are doing, for an in-game check.
using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace PrimeChat.Game;

/// <summary>
/// Developer diagnostics, only when diag.on exists at load (ReleaseGates.DiagnosticsSwitchFile; off for players).
/// Writes %APPDATA%\XIVLauncher\pluginConfigs\PrimeChat\diag.txt about 2 s after load, every 20 s, and once on
/// unload. Only states, counts, ages and addon names: never chat text, player names or exception messages.
/// The text is built on the framework thread; the file is written on a background task (diag.tmp, then a move).
/// </summary>
internal sealed class HideDiag
{
    private const long FirstAfterMs = 2_000;
    private const long EveryMs = 20_000;

    private readonly long loadedAt = Environment.TickCount64;
    private long nextAt;
    private int writing;

    private int slowSeen;
    private long slowWriteAt;
    public HideDiag() => nextAt = loadedAt + FirstAfterMs;

    /// <summary>Framework tick: writes when due. Never throws.</summary>
    public void Tick(ChatHost host)
    {
        if (!host.DiagnosticsOn) return; // developer diagnostics only (ReleaseGates.DiagnosticsSwitchFile)
        var now = Environment.TickCount64;
        // a tick over 30 ms writes the diag soon (at most every 5 s), so the next stall explains itself
        var slow = host.Profile.SlowTicks;
        if (slow != slowSeen && now >= slowWriteAt) { slowSeen = slow; slowWriteAt = now + 5000; nextAt = now + EveryMs; Write(host, final: false); return; }
        if (now < nextAt) return;
        nextAt = now + EveryMs;
        Write(host, final: false);
    }

    /// <summary>Builds the text now (framework thread) and writes it in the background (synchronously when final).</summary>
    public void Write(ChatHost host, bool final)
    {
        if (!host.DiagnosticsOn) return;
        try
        {
            var text = Build(host, final);
            var dir = Svc.PluginInterface.ConfigDirectory.FullName;
            if (final) Save(dir, text);
            else if (System.Threading.Interlocked.Exchange(ref writing, 1) == 0)
                Task.Run(() =>
                {
                    try { Save(dir, text); }
                    finally { System.Threading.Interlocked.Exchange(ref writing, 0); }
                });
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "diag file"); }
    }

    private static bool keptPrev;

    private static void Save(string dir, string text)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var tmp = Path.Combine(dir, "diag.tmp");
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            var cur = Path.Combine(dir, "diag.txt");
            // the first write of a load keeps the previous session's file (its slow ticks would otherwise be lost on every reload)
            if (!keptPrev) { keptPrev = true; if (File.Exists(cur)) File.Copy(cur, Path.Combine(dir, "diag.prev.txt"), overwrite: true); }
            File.Move(tmp, cur, overwrite: true);
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "diag file write"); }
    }

    private static string Age(long at, long now) =>
        at <= 0 ? "never" : ((now - at) / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " s ago";

    private string Build(ChatHost h, bool final)
    {
        var now = Environment.TickCount64;
        var s = h.Settings;
        var hider = h.Hider;
        var focus = h.Focus;
        var sb = new StringBuilder(2048);
        var ver = typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "?";
        sb.Append("PrimeChat diag ").Append(final ? "(unload)" : "").AppendLine();
        sb.Append("time: ").AppendLine(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
        sb.Append("plugin version: ").AppendLine(ver);
        sb.Append("loaded: ").AppendLine(Age(loadedAt, now));
        sb.Append("config version: ").Append(h.ConfigVersion.ToString(CultureInfo.InvariantCulture))
          .Append(", migrated at this load: ").AppendLine(h.MigratedThisLoad ? "yes" : "no");
        sb.Append("threads: game update on ").Append(h.UpdateThreadId.ToString(CultureInfo.InvariantCulture))
          .Append(", draw on ").Append(h.DrawThreadId.ToString(CultureInfo.InvariantCulture))
          .Append(" | draws on the game thread ").Append(h.DrawsOnGameThread.ToString(CultureInfo.InvariantCulture))
          .Append(", off it ").Append(h.DrawsOffGameThread.ToString(CultureInfo.InvariantCulture))
          .Append(" | config save retries ").AppendLine(h.SaveRetries.ToString(CultureInfo.InvariantCulture));
        sb.AppendLine();
        sb.AppendLine("[settings]");
        sb.Append("HideNativeChat: ").AppendLine(s.HideNativeChat.ToString());
        sb.Append("RedirectGameChatKey: ").AppendLine(s.RedirectGameChatKey.ToString());
        sb.Append("ScootHudUnderChat: ").AppendLine(s.ScootHudUnderChat.ToString());
        sb.Append("ScootTooltipsUnderChat: ").AppendLine(s.ScootTooltipsUnderChat.ToString());
        sb.Append("InventoryLinkMenu: ").AppendLine(s.InventoryLinkMenu.ToString());
        sb.Append("GameLinksToPrimeChat: ").AppendLine(s.GameLinksToPrimeChat.ToString());
        sb.Append("ChannelCommandSwitches: ").AppendLine(s.ChannelCommandSwitches.ToString());
        sb.Append("ChannelHotkeys: ").Append(s.ChannelHotkeys.ToString()).Append(", one message: ").AppendLine(s.ChannelKeysOneMessage.ToString());
        sb.Append("AllianceTags: ").AppendLine(s.AllianceTags.ToString());
        var tip = h.ItemTip;
        sb.Append("ItemLinkHover: ").Append(s.ItemLinkHover.ToString())
          .Append(" | game tooltip opens ").Append(tip.Opens.ToString(CultureInfo.InvariantCulture))
          .Append(", not shown ").Append(tip.Misses.ToString(CultureInfo.InvariantCulture))
          .Append(", moved ").Append(tip.Moves.ToString(CultureInfo.InvariantCulture))
          .Append(", given up ").AppendLine(tip.Broken.ToString());
        sb.Append("PoppedOut: ").AppendLine(s.PoppedOut.ToString());
        sb.AppendLine();
        sb.AppendLine("[state]");
        sb.Append("logged in: ").AppendLine(h.IsLoggedIn.ToString());
        var ui = h.Ui as UI.ChatUi;
        sb.Append("window open: ").Append(ui?.DiagMainOpen.ToString() ?? "?")
          .Append(", drawn recently: ").Append(ui?.DiagDrawnRecently.ToString() ?? "?")
          .Append(", ui.IsOpen: ").AppendLine(h.Ui?.IsOpen.ToString() ?? "no ui");
        sb.Append("game hides ui: hidden ").Append(h.LastUiHidden.ToString())
          .Append(", cutscene ").Append(h.LastCutscene.ToString())
          .Append(", group pose ").Append(h.LastGpose.ToString())
          .Append(", grace active ").AppendLine(h.GraceActive.ToString());
        sb.Append("want hidden: ").Append(h.LastWant.ToString()).Append(", hiding: ").AppendLine(hider.Hiding.ToString());
        sb.Append("lifecycle listeners: ").AppendLine(hider.EventsActive ? "registered" : "NOT registered (per-frame only)");
        sb.AppendLine();
        sb.AppendLine("[addons]");
        foreach (var name in NativeChatHider.Names)
        {
            var (found, visible) = h.AddonState(name);
            hider.Stats.TryGetValue(name, out var st);
            sb.Append(name).Append(": found ").Append(found.ToString())
              .Append(", visible now ").Append(visible.ToString())
              .Append(", hidden by PrimeChat ").Append(hider.IsHiddenByUs(name).ToString())
              .Append(", re-hides by event ").Append((st?.ByEvent ?? 0).ToString(CultureInfo.InvariantCulture))
              .Append(" / by frame ").Append((st?.ByUpdate ?? 0).ToString(CultureInfo.InvariantCulture))
              .Append(", last ").Append(Age(st?.LastRehideAt ?? 0, now))
              .Append(st != null && st.LastEvent.Length > 0 ? " (" + st.LastEvent + ")" : "")
              .AppendLine();
        }
        // "visible now" is only the game's flag: these say whether it is really on screen (HUD layout, opacity, position)
        var look = h.DiagChatLook;
        sb.Append("ChatLog on screen: ").AppendLine(Core.ChatVisibility.Describe(look.Log, look.W, look.H));
        sb.Append("ChatLogPanel_0 on screen: ").AppendLine(Core.ChatVisibility.Describe(look.Panel, look.W, look.H));
        var guard = h.NoChat;
        sb.Append("no chat on screen: ").Append(guard.Since != 0 ? "yes, " + Age(guard.Since, now) : "no")
          .Append(", 'Open chat' box showing ").Append(guard.Showing.ToString())
          .Append(", shown ").Append(guard.TimesShown.ToString(CultureInfo.InvariantCulture)).AppendLine(" times this load");
        sb.Append("closes not asked for by the player (e.g. controller B), undone: ")
          .Append(UI.ChatWindow.DiagClosesRefused.ToString(CultureInfo.InvariantCulture))
          .Append(", last ").AppendLine(Age(UI.ChatWindow.DiagCloseRefusedAt, now));
        sb.AppendLine();
        sb.AppendLine("[restores]");
        sb.Append("count: ").Append(hider.Restores.ToString(CultureInfo.InvariantCulture))
          .Append(", last reason: ").Append(hider.LastRestoreReason.Length > 0 ? hider.LastRestoreReason : "-")
          .Append(", last: ").AppendLine(Age(hider.LastRestoreAt, now));
        sb.AppendLine();
        sb.AppendLine("[hud scoot]");
        var scoot = h.Scooter;
        sb.Append("active: ").Append(scoot.IsActive.ToString())
          .Append(", lifecycle listeners: ").Append(scoot.EventsActive ? "registered" : "not registered")
          .Append(", scooted now: ").Append(scoot.ActiveCount.ToString(CultureInfo.InvariantCulture))
          .Append(", obstacles: ").Append(scoot.ObstacleCount.ToString(CultureInfo.InvariantCulture))
          .Append(", total scoots: ").Append(scoot.TotalScoots.ToString(CultureInfo.InvariantCulture))
          .Append(", total restores: ").AppendLine(scoot.TotalRestores.ToString(CultureInfo.InvariantCulture));
        sb.Append("positions written: moved ").Append(scoot.MovesWritten.ToString(CultureInfo.InvariantCulture))
          .Append(", put back ").Append(scoot.RestoresWritten.ToString(CultureInfo.InvariantCulture))
          .Append(", last moved (game HUD part names): ").AppendLine(scoot.MovedNames.Length > 0 ? scoot.MovedNames : "-");
        sb.Append("seen under the chat window and left alone (game part names, not moved): ").AppendLine(scoot.OverlapNames.Length > 0 ? scoot.OverlapNames : "-");
        sb.AppendLine();
        sb.AppendLine("[enter redirect]");
        sb.Append("native input active now: ").AppendLine(h.NativeInputActiveNow.ToString());
        sb.Append("redirects: ").Append(focus.Redirects.ToString(CultureInfo.InvariantCulture))
          .Append(", last: ").AppendLine(Age(focus.LastRedirectAt, now));
        sb.Append("tell targets taken over from the game: ").AppendLine(focus.TellPrefills.ToString(CultureInfo.InvariantCulture));
        sb.Append("game Send Tell: hook ").Append(focus.TellHookOn ? "on" : "OFF").Append(", seen ").Append(focus.GameSendTells.ToString(CultureInfo.InvariantCulture))
          .Append(", taken into the input ").AppendLine(focus.GameSendTellsTaken.ToString(CultureInfo.InvariantCulture));
        sb.Append("game Send Tell paths (counts, no names): context hook calls ").Append(focus.ContextTellCalls.ToString(CultureInfo.InvariantCulture))
          .Append(", channel hook ").Append(focus.ChannelHookOn ? "on" : "OFF").Append(" calls ").Append(focus.ChannelCalls.ToString(CultureInfo.InvariantCulture))
          .Append(" with a person ").Append(focus.ChannelTellCalls.ToString(CultureInfo.InvariantCulture)).Append(" last channel ").Append(focus.LastChannel.ToString(CultureInfo.InvariantCulture))
          .Append(", channel keys seen ").Append(focus.ChannelKeysSeen.ToString(CultureInfo.InvariantCulture)).Append(" taken ").Append(focus.ChannelKeysTaken.ToString(CultureInfo.InvariantCulture))
          .Append(", tell target changed: shell ").Append(focus.PollShellHits.ToString(CultureInfo.InvariantCulture))
          .Append(" agent ").AppendLine(focus.PollAgentHits.ToString(CultureInfo.InvariantCulture));
        sb.Append("friend/blacklist adds (counts): asked ").Append(h.ListAdds.ToString(CultureInfo.InvariantCulture)).Append(", refused ").Append(h.ListRefused.ToString(CultureInfo.InvariantCulture))
          .Append(", previous target put back ").Append(h.TargetsRestored.ToString(CultureInfo.InvariantCulture))
          .Append(" | menu clicks ").Append(h.ListClicks.ToString(CultureInfo.InvariantCulture)).Append(", menu opened on a player: nearby ").Append(h.NearbyFound.ToString(CultureInfo.InvariantCulture))
          .Append(", greyed (old line without a world) ").Append(h.NearbyStaleLine.ToString(CultureInfo.InvariantCulture)).Append(", greyed (not nearby) ").Append(h.NearbyNotFound.ToString(CultureInfo.InvariantCulture))
          .Append(", greyed (several) ").Append(h.NearbySeveral.ToString(CultureInfo.InvariantCulture)).Append(", greyed (you / no world) ").Append(h.NearbySelfOrNoWorld.ToString(CultureInfo.InvariantCulture))
          .Append(" | last lookup: players scanned ").Append(h.LastScanPlayers.ToString(CultureInfo.InvariantCulture)).Append(", name matches ").Append(h.LastScanNameMatches.ToString(CultureInfo.InvariantCulture))
          .Append(", name+world matches ").Append(h.LastScanNameWorldMatches.ToString(CultureInfo.InvariantCulture)).Append(", found by name only (line without a world) ").AppendLine(h.NearbyByNameOnly.ToString(CultureInfo.InvariantCulture));
        sb.Append("sender world at arrival (counts): player link with a world ").Append(h.Capture.SendersWithWorld.ToString(CultureInfo.InvariantCulture))
          .Append(", player link without a world ").Append(h.Capture.SendersLinkNoWorld.ToString(CultureInfo.InvariantCulture))
          .Append(", name without a player link ").Append(h.Capture.SendersNoLink.ToString(CultureInfo.InvariantCulture))
          .Append(" | tell tabs that learned their world ").AppendLine(h.Store.TellTabsCompleted.ToString(CultureInfo.InvariantCulture));
        sb.Append("alliance letters (last alliance read): ").AppendLine(h.Capture.LastAlliance.Length > 0 ? h.Capture.LastAlliance : "none yet");
        sb.Append("game chat box at redirect (counts): had text ").Append(focus.BoxTexts.ToString(CultureInfo.InvariantCulture)).Append(", a /command ").Append(focus.BoxSlashCommands.ToString(CultureInfo.InvariantCulture))
          .Append(", a tell taken ").Append(focus.BoxTells.ToString(CultureInfo.InvariantCulture)).Append(", channel label looked like a tell ").AppendLine(focus.LabelTellish.ToString(CultureInfo.InvariantCulture));
        sb.Append("moved from the game's box to Prime Chat's input (counts): at a redirect ").Append(focus.BoxTextTaken.ToString(CultureInfo.InvariantCulture))
          .Append(", from the hidden box without focus ").Append(focus.IdleBoxTaken.ToString(CultureInfo.InvariantCulture))
          .Append(", links from the shown box ").Append(focus.ShownBoxLinksTaken.ToString(CultureInfo.InvariantCulture))
          .Append(", item links made ").Append(focus.ItemLinksTaken.ToString(CultureInfo.InvariantCulture))
          .Append(", map flags taken without focus ").AppendLine(focus.FlagLinksTakenQuietly.ToString(CultureInfo.InvariantCulture));
        sb.Append("'/' prefills: ").Append(UI.ChatUi.DiagSlashPrefills.ToString(CultureInfo.InvariantCulture))
          .Append(", '/' taken from the game's box: ").Append(focus.BoxSlashTaken.ToString(CultureInfo.InvariantCulture))
          .Append(", late '/' emptied there: ").Append(focus.StraySlashes.ToString(CultureInfo.InvariantCulture))
          .Append(", lines held (lost their '/'): ").AppendLine(UI.ChatUi.DiagSlashHeld.ToString(CultureInfo.InvariantCulture));
        sb.Append("ClearFocus calls: ").AppendLine(focus.ClearFocusCalls.ToString(CultureInfo.InvariantCulture));
        sb.AppendLine("(zero redirects after pressing Enter in game = the game's Enter does not reach the hidden chat)");
        sb.AppendLine();
        sb.AppendLine("[pop out]");
        var vp = UI.ChatWindow.ViewportsEnabled;
        var monitors = UI.ChatWindow.MonitorCount;
        var mode = h.GameScreenMode;
        sb.Append("viewports enabled now: ").AppendLine(vp.ToString());
        sb.Append("monitors: ").Append(monitors.ToString(CultureInfo.InvariantCulture)).AppendLine(" (Dalamud needs 2 or more)");
        sb.Append("game screen mode: ").AppendLine(mode switch
        {
            0 => "windowed",
            1 => "full screen",
            2 => "borderless windowed",
            _ => "unknown (" + mode.ToString(CultureInfo.InvariantCulture) + ")",
        });
        sb.Append("blocked by: ").AppendLine(Core.PopOut.Describe(Core.PopOut.Why(vp, monitors, mode == 1)));
        var main = ui?.Main;
        sb.Append("own OS window (checked after the last pop out): ")
          .AppendLine(main?.DiagOwnWindow is { } own ? own.ToString() : "not checked");
        sb.Append("last attempt: ").Append(main == null || main.DiagPopOut.Length == 0 ? "none" : main.DiagPopOut)
          .Append(", ").AppendLine(Age(main?.DiagPopOutAt ?? 0, now));
        sb.AppendLine();
        sb.AppendLine("[startup]");
        sb.Append("warm-up: ").Append(Warmup.Prepared.ToString(CultureInfo.InvariantCulture)).Append(" methods compiled, ")
          .Append(Warmup.Skipped.ToString(CultureInfo.InvariantCulture)).Append(" skipped; UI ready after ")
          .Append(Warmup.UiReadyMs < 0 ? "-" : Warmup.UiReadyMs.ToString("0", CultureInfo.InvariantCulture) + " ms").Append(", all after ")
          .AppendLine(Warmup.DoneMs < 0 ? "-" : Warmup.DoneMs.ToString("0", CultureInfo.InvariantCulture) + " ms");
        sb.Append("call-graph walk: update code ready at ").Append(Warmup.UpdateReadyMs < 0 ? "-" : Warmup.UpdateReadyMs.ToString("0", CultureInfo.InvariantCulture) + " ms")
          .Append(" (").Append(Warmup.UpdateMethods.ToString(CultureInfo.InvariantCulture)).Append(" methods, cap ").Append(Warmup.UpdateCapMs.ToString(CultureInfo.InvariantCulture)).Append(" ms), draw code ready at ")
          .Append(Warmup.DrawReadyMs < 0 ? "-" : Warmup.DrawReadyMs.ToString("0", CultureInfo.InvariantCulture) + " ms").Append(" (").Append(Warmup.DrawMethods.ToString(CultureInfo.InvariantCulture)).Append(" methods, cap ")
          .Append(Warmup.DrawCapMs.ToString(CultureInfo.InvariantCulture)).Append(" ms); updates held meanwhile: ").Append(h.HeldTicks.ToString(CultureInfo.InvariantCulture))
          .Append("; compile failures: ").AppendLine(Warmup.WalkFailed.ToString(CultureInfo.InvariantCulture));
        if (Warmup.WalkNote.Length > 0) sb.Append("  ").AppendLine(Warmup.WalkNote);
        h.Profile.Describe(sb);
        sb.AppendLine();
        sb.AppendLine("[slow ticks]");
        h.Profile.DescribeSlow(sb);
        h.Stalls?.Describe(sb);
#if PRIMECHAT_DEV
        var pw = h.WpfSpikeIfCreated;
        sb.Append("pop-out (WPF): open now ").Append((pw?.IsOpen ?? false).ToString()).Append(", opens ").Append((pw?.Opens ?? 0).ToString(CultureInfo.InvariantCulture))
          .Append(", closes ").Append((pw?.Closes ?? 0).ToString(CultureInfo.InvariantCulture)).Append(", errors ").Append(((pw?.DispatcherErrors ?? 0) + (pw?.OpenFailures ?? 0)).ToString(CultureInfo.InvariantCulture))
          .Append(", game-thread cost per tick slowest ").Append((pw?.HooksMsSlowest ?? 0).ToString("0.0", CultureInfo.InvariantCulture)).AppendLine(" ms");
#endif
        sb.Append("config saves: ").Append(h.SaveCount.ToString(CultureInfo.InvariantCulture)).Append(", slowest ").Append(h.SaveSlowestMs.ToString("0.0", CultureInfo.InvariantCulture))
          .Append(" ms (game thread: serialise only), over 30 ms: ").Append(h.SavesOver30.ToString(CultureInfo.InvariantCulture)).Append(", slowest file write in background ").Append(h.SaveWriteSlowestMs.ToString("0.0", CultureInfo.InvariantCulture)).AppendLine(" ms");
        sb.AppendLine();
#if PRIMECHAT_DEV
        sb.AppendLine("[companion]");
        var comp = h.Companion;
        sb.Append("enabled: ").Append(s.CompanionEnabled.ToString())
          .Append(", link running: ").Append(comp.Running.ToString())
          .Append(", connected: ").AppendLine(comp.Connected.ToString());
        sb.Append("connections: ").Append(comp.Connections.ToString(CultureInfo.InvariantCulture))
          .Append(", sends ok: ").Append(comp.SendsOk.ToString(CultureInfo.InvariantCulture))
          .Append(", refused: ").Append(comp.SendsRefused.ToString(CultureInfo.InvariantCulture))
          .Append(", dropped requests: ").Append(comp.Dropped.ToString(CultureInfo.InvariantCulture))
          .Append(", skipped lines: ").AppendLine(comp.SkippedLines.ToString(CultureInfo.InvariantCulture));
        sb.Append("last event: ").Append(comp.LastEvent.Length > 0 ? comp.LastEvent : "-")
          .Append(", ").AppendLine(Age(comp.LastEventAt, now));
#endif
        sb.AppendLine("[desktop window]");
        var dw = h.DesktopIfCreated;
        sb.Append("open: ").Append((dw?.IsOpen ?? false).ToString()).Append(", opens: ").Append((dw?.Opens ?? 0).ToString(CultureInfo.InvariantCulture))
          .Append(", on top: ").Append((dw?.OnTop ?? false).ToString())
          .Append(", sends ok: ").Append((dw?.SendsOk ?? 0).ToString(CultureInfo.InvariantCulture))
          .Append(", refused: ").Append((dw?.SendsRefused ?? 0).ToString(CultureInfo.InvariantCulture))
          .Append(", last error: ").AppendLine(dw != null && dw.LastError.Length > 0 ? dw.LastError : "-");
#if PRIMECHAT_DEV
        sb.AppendLine();
        var ws = h.WpfSpikeIfCreated;
        sb.AppendLine("[wpf pop-out]");
        sb.Append("opens: ").Append((ws?.Opens ?? 0).ToString(CultureInfo.InvariantCulture)).Append(", closes: ").Append((ws?.Closes ?? 0).ToString(CultureInfo.InvariantCulture))
          .Append(", open now: ").Append((ws?.IsOpen ?? false).ToString()).Append(", open failures: ").Append((ws?.OpenFailures ?? 0).ToString(CultureInfo.InvariantCulture))
          .Append(", dispatcher errors: ").Append((ws?.DispatcherErrors ?? 0).ToString(CultureInfo.InvariantCulture)).Append(" (").Append(ws != null && ws.LastErrorType.Length > 0 ? ws.LastErrorType : "-").AppendLine(")");
        sb.Append("threads started: ").Append((ws?.ThreadsStarted ?? 0).ToString(CultureInfo.InvariantCulture)).Append(", ended: ").Append((ws?.ThreadsEnded ?? 0).ToString(CultureInfo.InvariantCulture))
          .Append(", alive now: ").Append((ws?.ThreadAlive ?? false).ToString()).Append(", WPF loaded in: ").Append(ws?.LoadedFrom ?? "-").Append(", window built and shown in ").Append((ws?.BuildMs ?? 0).ToString("0", CultureInfo.InvariantCulture)).AppendLine(" ms");
        sb.Append("window thread: ").Append((ws?.ThreadId ?? 0).ToString(CultureInfo.InvariantCulture)).Append(", game thread: ").Append((ws?.GameThreadId ?? 0).ToString(CultureInfo.InvariantCulture))
          .Append(", same thread: ").Append((ws != null && ws.ThreadId != 0 && ws.ThreadId == ws.GameThreadId).ToString())
          .Append("; game-thread cost: open/close command slowest ").Append((ws?.ToggleMsSlowest ?? 0).ToString("0.0", CultureInfo.InvariantCulture))
          .Append(" ms, per-tick hook slowest ").Append((ws?.HooksMsSlowest ?? 0).ToString("0.0", CultureInfo.InvariantCulture)).AppendLine(" ms");
        sb.Append("update gap: ").AppendLine(ws?.FrameMarks ?? "-");
#endif
        sb.AppendLine();
        sb.AppendLine("[last error]");
        var err = BridgeLog.LastError;
        sb.AppendLine(err.Where.Length == 0 ? "none" : err.Where + ": " + err.Type + ", " + Age(err.At, now));
        return sb.ToString();
    }
}
