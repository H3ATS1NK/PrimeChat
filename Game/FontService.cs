// See docs/dev/DESIGN.md §6.6.
using System;
using Dalamud.Interface.GameFonts;
using Dalamud.Interface.ManagedFontAtlas;
using PrimeChat.Contracts;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// The three font roles (Regular / Bold / Small) on Dalamud's font atlas, at the player's size.
/// Rebuilt only when family or size changed (300 ms after the last change); new handles are created outside any
/// build callback, swapped in when Available, and the old ones disposed. All work happens at the start of the UI
/// draw (OnDraw), so a handle is never disposed while the UI has it pushed.
/// </summary>
internal sealed class FontService : IDisposable
{
    private const long DebounceMs = 300;

    /// <summary>Latin, Latin Extended, Greek, Cyrillic, general punctuation, currency (bold = names and headers).</summary>
    private static readonly ushort[] BoldRanges =
    {
        0x0020, 0x024F, 0x0370, 0x03FF, 0x0400, 0x04FF, 0x2000, 0x206F, 0x20A0, 0x20CF, 0x2100, 0x218F, 0,
    };

    private sealed class Set : IDisposable
    {
        public IFontHandle? Regular, Bold, Small;
        public bool AllAvailable => Regular is { Available: true } && Bold is { Available: true } && Small is { Available: true };
        public Exception? Error => Regular?.LoadException ?? Bold?.LoadException ?? Small?.LoadException;
        public void Dispose()
        {
            try { Regular?.Dispose(); } catch { }
            try { Bold?.Dispose(); } catch { }
            try { Small?.Dispose(); } catch { }
            Regular = Bold = Small = null;
        }
    }

    private Set? live;
    private Set? pending;
    private (FontChoice Font, float Size) liveKey = (FontChoice.DalamudDefault, -1);
    private (FontChoice Font, float Size) pendingKey = (FontChoice.DalamudDefault, -1);
    private (FontChoice Font, float Size) wanted;
    private (FontChoice Font, float Size)? failedKey;
    private long wantedAt;
    private bool disposed;

    public FontService(ChatSettings settings)
    {
        wanted = Key(settings);
        wantedAt = Environment.TickCount64 - DebounceMs; // first build immediately
    }

    public int Generation { get; private set; }
    public bool Ready => live != null && live.AllAvailable;

    /// <summary>Called by SettingsChanged: remembers the wish; the rebuild starts 300 ms after the last change.</summary>
    public void Request(ChatSettings settings)
    {
        var k = Key(settings);
        if (k == wanted) return;
        wanted = k;
        wantedAt = Environment.TickCount64;
    }

    /// <summary>Start of each UI draw (main thread).</summary>
    public void OnDraw()
    {
        if (disposed) return;
        try
        {
            if (pending != null)
            {
                if (pendingKey != wanted)
                {
                    pending.Dispose();
                    pending = null;
                }
                else if (pending.Error is { } err)
                {
                    BridgeLog.Warn(err, "font build");
                    failedKey = pendingKey;
                    pending.Dispose();
                    pending = null;
                }
                else if (pending.AllAvailable)
                {
                    var old = live;
                    live = pending;
                    liveKey = pendingKey;
                    pending = null;
                    Generation++;
                    old?.Dispose();
                }
                return;
            }

            if (wanted == liveKey || wanted == failedKey) return;
            if (Environment.TickCount64 - wantedAt < DebounceMs) return;
            pending = Create(wanted);
            pendingKey = wanted;
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "font service"); }
    }

    public IDisposable Push(FontRole role)
    {
        try
        {
            var set = live;
            if (set == null) return Noop.Instance;
            var h = role switch { FontRole.Bold => set.Bold, FontRole.Small => set.Small, _ => set.Regular };
            if (h is not { Available: true }) return Noop.Instance;
            return h.Push();
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "font push");
            return Noop.Instance;
        }
    }

    public void Dispose()
    {
        disposed = true;
        pending?.Dispose();
        pending = null;
        live?.Dispose();
        live = null;
    }

    private static (FontChoice, float) Key(ChatSettings s)
    {
        var size = float.IsFinite(s.FontSizePx) ? Math.Clamp(s.FontSizePx, 12f, 40f) : 18f;
        size = MathF.Round(size * 2f) / 2f;
        var f = Enum.IsDefined(s.Font) ? s.Font : FontChoice.DalamudDefault;
        return (f, size);
    }

    private static Set Create((FontChoice Font, float Size) key)
    {
        var atlas = Svc.PluginInterface.UiBuilder.FontAtlas;
        var px = key.Size;
        var small = MathF.Max(9f, MathF.Round(px * 0.8f * 2f) / 2f);
        var set = new Set();
        try
        {
            if (key.Font == FontChoice.GameAxis)
            {
                set.Regular = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamily.Axis, px));
                set.Bold = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamily.Axis, px) { Bold = true });
                set.Small = atlas.NewGameFontHandle(new GameFontStyle(GameFontFamily.Axis, small));
            }
            else
            {
                set.Regular = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
                {
                    var font = tk.AddDalamudDefaultFont(px);
                    var sym = new SafeFontConfig { SizePx = px, MergeFont = font };
                    tk.AddGameSymbol(sym);
                    tk.Font = font;
                }));
                set.Bold = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
                {
                    var cfg = new SafeFontConfig { SizePx = px, GlyphRanges = BoldRanges };
                    var font = tk.AddDalamudAssetFont(Dalamud.DalamudAsset.NotoSansCjkMedium, cfg);
                    var sym = new SafeFontConfig { SizePx = px, MergeFont = font };
                    tk.AddGameSymbol(sym);
                    tk.Font = font;
                }));
                set.Small = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk =>
                {
                    var font = tk.AddDalamudDefaultFont(small);
                    var sym = new SafeFontConfig { SizePx = small, MergeFont = font };
                    tk.AddGameSymbol(sym);
                    tk.Font = font;
                }));
            }
        }
        catch
        {
            set.Dispose();
            throw;
        }
        return set;
    }

    private sealed class Noop : IDisposable
    {
        public static readonly Noop Instance = new();
        public void Dispose() { }
    }
}
