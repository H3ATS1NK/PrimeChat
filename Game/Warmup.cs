// Load-time smoothness: compile PrimeChat's code off the game's thread.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using PrimeShared;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;

namespace PrimeChat.Game;

/// <summary>
/// The first draw after a load used to take ~90-130 ms on the game's thread (a "[HITCH] Long UiBuilder" in
/// dalamud.log), almost all of it .NET compiling the UI code on first use: the feed is still nearly empty then.
/// This compiles every method of the plugin (UI first) on a background thread at load. Plugin.DrawWindows waits for
/// the UI part (at most <see cref="MaxDrawWaitMs"/>), so the first real draw finds it ready. Nothing is run, only
/// compiled; a method that cannot be prepared is skipped. Never throws.
/// Note: compiling can run a type's static constructor on this thread. Keep static constructors free of game or ImGui
/// state (today they only build arrays, colours and a regex).
/// </summary>
internal static class Warmup
{
    public const long MaxDrawWaitMs = 1000;

    private static volatile bool uiReady;
    private static long startTs;
    public static volatile int Prepared;
    public static volatile int Skipped;
    public static double UiReadyMs { get; private set; } = -1;
    public static double DoneMs { get; private set; } = -1;

    /// <summary>True once the UI code is compiled, or once the draw has waited long enough.</summary>
    public static bool DrawMayStart =>
        drawReady || startTs == 0 || SinceStartMs() >= DrawCapMs;

    public static void Start(Assembly asm, CancellationToken ct)
    {
        uiReady = false;
        updateReady = drawReady = false;
        UpdateMethods = UpdateTotal = DrawMethods = WalkFailed = 0; UpdateReadyMs = DrawReadyMs = -1; WalkNote = "";
        Prepared = Skipped = 0;
        UiReadyMs = DoneMs = -1;
        startTs = Stopwatch.GetTimestamp();
        System.Threading.Tasks.Task.Run(PrimeChat.Configuration.WarmSerializer); // first-use cost of saving the config, off the game thread
        System.Threading.Tasks.Task.Run(PrimeChat.Core.CompanionProtocol.WarmUp);
        try
        {
            var t = new Thread(() => Run(asm, ct)) { IsBackground = true, Name = "PrimeChat warm-up" };
            t.Start();
        }
        catch (Exception) { uiReady = updateReady = drawReady = true; }
    }

    private static double Elapsed() => (Stopwatch.GetTimestamp() - startTs) * 1000.0 / Stopwatch.Frequency;

    // ---- the call-graph walk (Shared/WarmupWalker.cs) ----------------------------------------------------------------
    // The frame update and the draw call a few thousand methods the first time; compiled on the game thread that was a
    // 70-130 ms first frame. The walker compiles exactly what they call, in the order they reach it, on this thread.
    // The first update is held until its graph is done (capped), the first draw until the draw graph is done (capped).
    // Chat is not lost meanwhile: lines are captured by the game's chat event straight into the store, not by the update.
    public const long UpdateCapMs = 5000, DrawCapMs = 8000;
    private static volatile bool updateReady, drawReady;
    public static int UpdateMethods, UpdateTotal, DrawMethods, WalkFailed;
    public static double UpdateReadyMs = -1, DrawReadyMs = -1;
    public static string WalkNote = "";

    private static long SinceStartMs() => (Stopwatch.GetTimestamp() - startTs) * 1000 / Stopwatch.Frequency;

    /// <summary>False while the update code is still being compiled (at most <see cref="UpdateCapMs"/>).</summary>
    public static bool UpdateMayRun => updateReady || startTs == 0 || SinceStartMs() >= UpdateCapMs;

    private static void Walk(Assembly asm, CancellationToken ct)
    {
        try
        {
            const BindingFlags any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            IEnumerable<MethodBase> Named(Type t, params string[] names) =>
                t.GetMethods(any).Where(m => names.Contains(m.Name)).Cast<MethodBase>();
            // The UI and the host call each other through the Contracts interfaces; the walker compiles only the interface method named in
            // the IL, so the implementing methods are entries of their own.
            IEnumerable<MethodBase> Impls(Type t) => t.GetInterfaces().Where(i => i.Namespace == "PrimeChat.Contracts")
                .SelectMany(i => { try { var map = t.GetInterfaceMap(i); return map.TargetMethods.Where(m => m.DeclaringType == t).Cast<MethodBase>(); } catch (Exception) { return Array.Empty<MethodBase>(); } });
            // Start: its event subscriptions name the handlers the game calls (chat lines, login, hooks), which no update reaches by a call.
            // Window.Draw and friends are called by Dalamud's window system, so they are entries of their own.
            var upd = Named(typeof(PrimeChat.Game.ChatHost), "OnUpdate", "Start").Concat(Impls(typeof(PrimeChat.UI.ChatUi))).ToArray();
            var draw = Named(typeof(PrimeChat.Game.ChatHost), "OnDraw").Concat(Named(typeof(Plugin), "DrawWindows"))
                .Concat(Named(typeof(PrimeChat.UI.ChatWindow), "Draw", "PreDraw", "PostDraw", "Update", "PreOpenCheck", "OnOpen", "OnClose", "DrawConditions", "OnSafeToRemove"))
                .Concat(Impls(typeof(PrimeChat.Game.ChatHost))).ToArray();
            var settingsWin = Named(typeof(PrimeChat.UI.SettingsWindow), "Draw", "PreDraw", "PostDraw", "Update").ToArray();
            var done = new HashSet<MethodBase>();
            var anchors = new[] { typeof(Dalamud.Plugin.IDalamudPluginInterface).Assembly };
            WarmupWalkOptions Opt(params MethodBase?[] entries) => new()
            {
                Entries = entries.Where(e => e != null).Cast<MethodBase>().ToArray(),
                Assemblies = new[] { asm },
                TrustedContextAnchors = anchors,
                Cancel = ct,
                Done = done,
                // no own static constructor reads game state today, but a walker thread is the wrong place to find out
                CompileOwnPreciseStaticConstructors = false,
            };
            var first = WarmupWalker.Walk(Opt(upd));
            UpdateMethods = first.Order.Count;
            UpdateTotal = first.Order.Count;
            UpdateReadyMs = Elapsed();
            updateReady = true;
            var d = WarmupWalker.Walk(Opt(draw));
            DrawMethods = d.Order.Count;
            DrawReadyMs = Elapsed();
            drawReady = true;
            WarmupWalker.Walk(Opt(settingsWin)); // the settings page: not needed for the first frame
            WalkFailed = first.Failed + d.Failed;
            try { PrimeChat.Game.BridgeLog.Debug("warm-up walk: update graph ready at " + UpdateReadyMs.ToString("0") + " ms (" + first.Order.Count + " methods), draw graph at " + DrawReadyMs.ToString("0") + " ms (" + d.Order.Count + " methods)"); } catch (Exception) { }
            WalkNote = "update " + first.Order.Count + " methods in " + first.Elapsed.TotalMilliseconds.ToString("0") + " ms (" + first.DescribeForeign() + "; " + first.Problems()
                       + "); draw " + d.Order.Count + " methods in " + d.Elapsed.TotalMilliseconds.ToString("0") + " ms";
        }
        catch (Exception) { updateReady = true; drawReady = true; }
    }

    private static int Order(Type t) => t.Namespace switch
    {
        "PrimeChat.UI" => 0,
        // what the first draw also calls: the shared theme, the store, tabs, search and message types
        "PrimeShared" or "PrimeChat.Core" or "PrimeChat.Contracts" => 1,
        _ => 2,
    };

    private static void Run(Assembly asm, CancellationToken ct)
    {
        try
        {
            Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types.Where(x => x != null).ToArray()!; }
            Walk(asm, ct); // update graph first, then the draw graphs; then everything else below
            var hasShared = types.Any(x => Order(x) == 1);
            const BindingFlags all = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static
                                     | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (var group in types.GroupBy(Order).OrderBy(g => g.Key))
            {
                foreach (var type in group)
                {
                    if (ct.IsCancellationRequested) return;
                    if (type.IsInterface || type.ContainsGenericParameters || typeof(Delegate).IsAssignableFrom(type)) continue;
                    foreach (var m in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
                        Prepare(m);
                }
                // the UI and the theme it draws with are compiled: the first draw may go (the rest carries on)
                if (group.Key == 1 || (group.Key == 0 && !hasShared)) MarkUiReady();
            }
            MarkUiReady();
            DoneMs = Elapsed();
        }
        catch (Exception) { MarkUiReady(); }
    }

    private static void MarkUiReady()
    {
        if (uiReady) return;
        UiReadyMs = Elapsed();
        uiReady = true;
    }

    private static void Prepare(MethodBase m)
    {
        try
        {
            if (m.IsAbstract || m.ContainsGenericParameters || m.GetMethodBody() == null) { Skipped++; return; }
            RuntimeHelpers.PrepareMethod(m.MethodHandle);
            Prepared++;
        }
        catch (Exception) { Skipped++; }
    }
}
