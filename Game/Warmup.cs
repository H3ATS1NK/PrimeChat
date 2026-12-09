// Load-time smoothness: compile PrimeChat's code off the game's thread.
using System;
using System.Diagnostics;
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
        uiReady || startTs == 0 || (Stopwatch.GetTimestamp() - startTs) * 1000 / Stopwatch.Frequency >= MaxDrawWaitMs;

    public static void Start(Assembly asm, CancellationToken ct)
    {
        uiReady = false;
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
        catch (Exception) { uiReady = true; }
    }

    private static double Elapsed() => (Stopwatch.GetTimestamp() - startTs) * 1000.0 / Stopwatch.Frequency;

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
