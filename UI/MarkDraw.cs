// 0.2.1: drawing Discord's text marks in ImGui. Bold uses the Bold font role; the rest is drawn here.
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using PrimeChat.Core;

namespace PrimeChat.UI;

/// <summary>
/// Italic, underline and strikethrough for one drawn run. No italic font face is loaded (Dalamud's default font and the
/// game's Axis have none in the atlas Prime Chat builds), so italic slants the glyphs the run just drew: every vertex
/// added since <paramref name="vtxStart"/> moves right by its height above the baseline times a fixed slant (about 12°).
/// The advance widths stay those of the upright font, so wrapping and hit areas are unchanged.
/// </summary>
internal static class MarkDraw
{
    private const float Slant = 0.21f;

    public static int VertexCount(ImDrawListPtr dl) => dl.VtxBuffer.Size;

    public static void After(ImDrawListPtr dl, int vtxStart, MarkStyle style, Vector2 pos, float size, float width, uint col)
    {
        if (style == MarkStyle.None) return;
        if ((style & MarkStyle.Italic) != 0)
        {
            var baseY = pos.Y + size * 0.8f;
            var vb = dl.VtxBuffer;
            for (var i = vtxStart; i < vb.Size; i++)
            {
                ref var v = ref vb.Ref<ImDrawVert>(i);
                v.Pos.X += (baseY - v.Pos.Y) * Slant;
            }
        }
        var thick = Math.Max(1f, Theme.Scale);
        if ((style & MarkStyle.Underline) != 0)
        {
            var y = pos.Y + size + 1f;
            dl.AddLine(new Vector2(pos.X, y), new Vector2(pos.X + width, y), col, thick);
        }
        if ((style & MarkStyle.Strike) != 0)
        {
            var y = pos.Y + size * 0.55f;
            dl.AddLine(new Vector2(pos.X, y), new Vector2(pos.X + width, y), col, thick);
        }
    }
}
