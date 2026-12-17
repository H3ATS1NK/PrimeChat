// Hybrid GPU-sprite + vector fallback icon renderer for PrimeChat.
// Renders all 45 FFXIV chat, status, channel, and chrome icons using embedded 512x384 RGBA sprite atlases
// (64x64 anti-aliased sculpted cells per style: GameDefault, AetherGlass, Chronicle, TomestoneHud, Storybook)
// with zero-allocation procedural ImDrawList fallback before texture wrap readiness or in offline harnesses.
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using PrimeChat.Contracts;
using PrimeChat.Core;

namespace PrimeChat.UI;

internal static class ChatIcons
{
    public const int AtlasCols = 8;
    public const int AtlasRows = 6;
    public const float AtlasCellPx = 64f;
    public const float AtlasW = 512f;
    public const float AtlasH = 384f;

    private static readonly ImTextureID[] AtlasTex = new ImTextureID[8];
    private static readonly bool[] AtlasReady = new bool[8];
    // 2026-12-17 (a tester: the game crashed in the graphics driver a moment after /pchat closed the main window while a
    // detached tab window stayed open). Dalamud's texture handles are valid for the frame they were read in only: it
    // unloads a shared texture nobody asked for lately. Only the main window refreshed these, so with it closed or
    // collapsed a detached window kept drawing icons from handles of an unloaded texture. The handles now count only in
    // the frame they were read (anything else draws the vector icon), and every window refreshes them (ChatUi.BeginFrame).
    private static int atlasFrame = -1;

    private static readonly ChatIconPack[] SpritePacks =
    {
        ChatIconPack.GameDefault,
        ChatIconPack.AetherGlass,
        ChatIconPack.Chronicle,
        ChatIconPack.TomestoneHud,
        ChatIconPack.Storybook,
    };

    /// <summary>Refreshes cached Dalamud texture handles once per frame (never inside per-message loops).</summary>
    public static void SyncAtlases(IChatHost host)
    {
        var frame = ImGui.GetFrameCount();
        if (frame == atlasFrame) return; // already read in this frame (several windows ask)
        atlasFrame = frame;
        for (var i = 0; i < SpritePacks.Length; i++)
        {
            var p = SpritePacks[i];
            var idx = (int)p;
            if ((uint)idx >= (uint)AtlasTex.Length) continue;
            if (host.TryGetIconPackAtlas(p, out var tex, out var sz) && sz.X >= AtlasW * 0.5f && sz.Y >= AtlasH * 0.5f)
            {
                AtlasTex[idx] = tex;
                AtlasReady[idx] = true;
            }
            else
            {
                AtlasTex[idx] = default;
                AtlasReady[idx] = false;
            }
        }
    }

    private static void DrawSpriteCell(ImDrawListPtr dl, ImTextureID tex, ChatIconId id, Vector2 pos, float size, uint col)
    {
        var cell = (int)id - 1;
        var c = cell % AtlasCols;
        var r = cell / AtlasCols;
        if (cell < 0 || r >= AtlasRows) return;

        // 0.5px texel inset guarantees zero GPU bilinear bleeding between adjacent 64x64 cells
        var u0 = (c * AtlasCellPx + 0.5f) / AtlasW;
        var v0 = (r * AtlasCellPx + 0.5f) / AtlasH;
        var u1 = ((c + 1) * AtlasCellPx - 0.5f) / AtlasW;
        var v1 = ((r + 1) * AtlasCellPx - 0.5f) / AtlasH;

        var p0 = new Vector2(MathF.Round(pos.X), MathF.Round(pos.Y));
        var sz = MathF.Round(size);
        dl.AddImage(tex, p0, new Vector2(p0.X + sz, p0.Y + sz), new Vector2(u0, v0), new Vector2(u1, v1), col);
    }
    public static uint DefaultSemanticColor(ChatIconId id, bool isLight, uint fallbackAbgr)
    {
        uint rgba = id switch
        {
            ChatIconId.Hq => isLight ? 0xB45309FFu : 0xFFE082FFu,
            ChatIconId.Collectible => isLight ? 0x0284C7FFu : 0x7DD3FCFFu,
            ChatIconId.ItemLink => isLight ? 0xC2410CFFu : 0xFDBA74FFu,
            ChatIconId.MapFlag => isLight ? 0xDC2626FFu : 0xFCA5A5FFu,
            ChatIconId.AutoTranslateOpen or ChatIconId.AutoTranslate => isLight ? 0x15803DFFu : 0x4ADE80FFu,
            ChatIconId.AutoTranslateClose => isLight ? 0xDC2626FFu : 0xF87171FFu,
            ChatIconId.CrossWorld => isLight ? 0x2563EBFFu : 0x93C5FDFFu,
            ChatIconId.Gil => isLight ? 0xA16207FFu : 0xFDE047FFu,
            ChatIconId.Clock or ChatIconId.Quest => isLight ? 0xB45309FFu : 0xFBBF24FFu,
            ChatIconId.Sprout => isLight ? 0x15803DFFu : 0x4ADE80FFu,
            ChatIconId.Returner => isLight ? 0x0891B2FFu : 0x38BDF8FFu,
            ChatIconId.MentorFull => isLight ? 0xA16207FFu : 0xFACC15FFu,
            ChatIconId.MentorBattle => isLight ? 0xDC2626FFu : 0xF87171FFu,
            ChatIconId.MentorTrade => isLight ? 0xC2410CFFu : 0xFB923CFFu,
            ChatIconId.PartyLead => isLight ? 0x0369A1FFu : 0x7DD3FCFFu,
            ChatIconId.Rp => isLight ? 0xBE185DFFu : 0xF472B6FFu,
            ChatIconId.Gm => isLight ? 0xB91C1CFFu : 0xEF4444FFu,
            _ => 0u,
        };
        if (rgba == 0) return fallbackAbgr;
        var a = (fallbackAbgr >> 24) & 0xFF;
        var packed = Theme.PackRgba(rgba);
        return (packed & 0x00FFFFFFu) | (a << 24);
    }

    public static bool IconButton(string id, ChatIconId icon, ChatIconPack pack, float buttonSize, float iconSize,
                                  uint iconCol, uint bgCol, uint hoverBgCol, float rounding, bool chamfer = false)
    {
        var p = ImGui.GetCursorScreenPos();
        var size = new Vector2(buttonSize, buttonSize);
        var pressed = ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();
        var dl = ImGui.GetWindowDrawList();
        var fill = hovered ? hoverBgCol : bgCol;
        if ((fill >> 24) != 0)
        {
            if (chamfer) ThemeEngine.ChamferRectFilled(dl, p, p + size, Math.Max(3f, buttonSize * 0.22f), fill);
            else dl.AddRectFilled(p, p + size, fill, rounding);
        }
        var iconPos = p + new Vector2((buttonSize - iconSize) * 0.5f, (buttonSize - iconSize) * 0.5f);
        Draw(dl, icon, pack, iconPos, iconSize, iconCol);
        return pressed;
    }

    public static void Draw(ImDrawListPtr dl, ChatIconId id, ChatIconPack pack, Vector2 pos, float size, uint col)
    {
        if (id == ChatIconId.None || size < 4f) return;
        if (pack == ChatIconPack.TextTagsOnly) return;

        var packIdx = (int)pack;
        if ((uint)packIdx < (uint)AtlasReady.Length && AtlasReady[packIdx] && atlasFrame == ImGui.GetFrameCount())
        {
            var tex = AtlasTex[packIdx];
            if (id == ChatIconId.AutoTranslate)
            {
                // Keep FFXIV's iconic green-open / red-close dual brackets crisp in preview galleries
                var green = DefaultSemanticColor(ChatIconId.AutoTranslateOpen, false, col);
                var red = DefaultSemanticColor(ChatIconId.AutoTranslateClose, false, col);
                DrawSpriteCell(dl, tex, ChatIconId.AutoTranslateOpen, pos - new Vector2(size * 0.16f, 0f), size, green);
                DrawSpriteCell(dl, tex, ChatIconId.AutoTranslateClose, pos + new Vector2(size * 0.16f, 0f), size, red);
                return;
            }
            DrawSpriteCell(dl, tex, id, pos, size, col);
            return;
        }

        var s = size / 24f;
        var alpha = ((col >> 24) & 0xFF) / 255f;
        if (alpha <= 0.01f) return;

        var isDef = pack == ChatIconPack.GameDefault;
        var strokeW = pack switch
        {
            ChatIconPack.AetherGlass => Math.Max(1.1f, 1.75f * s),
            ChatIconPack.Chronicle => Math.Max(1f, 1.50f * s),
            ChatIconPack.TomestoneHud => Math.Max(1.05f, 1.60f * s),
            ChatIconPack.Storybook => Math.Max(0.95f, 1.35f * s),
            _ => Math.Max(1f, 1.85f * s),
        };
        var fillAlpha = pack switch
        {
            ChatIconPack.AetherGlass => 0.22f,
            ChatIconPack.Chronicle => 0.16f,
            ChatIconPack.TomestoneHud => 0.18f,
            ChatIconPack.Storybook => 0.14f,
            _ => 0.95f,
        };
        var fillCol = Theme.MulAlpha(col, fillAlpha);
        var darkCut = Theme.Pack(new Vector4(0.06f, 0.05f, 0.04f, 0.90f * alpha));

        Vector2 P(float x, float y) => new(pos.X + x * s, pos.Y + y * s);

        void PolyFillAndStroke(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, bool close = true)
        {
            dl.PathClear();
            dl.PathLineTo(p0); dl.PathLineTo(p1); dl.PathLineTo(p2); dl.PathLineTo(p3);
            dl.PathFillConvex(fillCol);
            if (!isDef)
            {
                dl.PathClear();
                dl.PathLineTo(p0); dl.PathLineTo(p1); dl.PathLineTo(p2); dl.PathLineTo(p3);
                dl.PathStroke(col, close ? ImDrawFlags.Closed : ImDrawFlags.None, strokeW);
            }
        }

        void Shield(float x0, float y0, float x1, float yMid, float yBot, float xm)
        {
            dl.PathClear();
            dl.PathLineTo(P(x0, y0)); dl.PathLineTo(P(x1, y0)); dl.PathLineTo(P(x1, yMid));
            dl.PathLineTo(P(xm, yBot)); dl.PathLineTo(P(x0, yMid));
            dl.PathFillConvex(fillCol);
            if (!isDef)
            {
                dl.PathClear();
                dl.PathLineTo(P(x0, y0)); dl.PathLineTo(P(x1, y0)); dl.PathLineTo(P(x1, yMid));
                dl.PathLineTo(P(xm, yBot)); dl.PathLineTo(P(x0, yMid));
                dl.PathStroke(col, ImDrawFlags.Closed, strokeW);
            }
        }

        void Crown(float left, float right, float bot, float mid, float peak)
        {
            var cx = (left + right) * 0.5f;
            var lx = left + (right - left) * 0.25f;
            var rx = right - (right - left) * 0.25f;
            var l2 = left + (right - left) * 0.08f;
            var r2 = right - (right - left) * 0.08f;

            // Fill base + 3 peaks as two clean convex pieces
            dl.AddQuadFilled(P(left, bot), P(right, bot), P(r2, mid), P(l2, mid), fillCol);
            dl.AddTriangleFilled(P(l2, mid), P(lx, mid), P(l2, peak + 1.5f), fillCol);
            dl.AddTriangleFilled(P(lx, mid), P(rx, mid), P(cx, peak), fillCol);
            dl.AddTriangleFilled(P(rx, mid), P(r2, mid), P(r2, peak + 1.5f), fillCol);
            if (!isDef)
            {
                dl.PathClear();
                dl.PathLineTo(P(left, bot));
                dl.PathLineTo(P(l2, peak + 1.5f));
                dl.PathLineTo(P(lx, mid));
                dl.PathLineTo(P(cx, peak));
                dl.PathLineTo(P(rx, mid));
                dl.PathLineTo(P(r2, peak + 1.5f));
                dl.PathLineTo(P(right, bot));
                dl.PathStroke(col, ImDrawFlags.Closed, strokeW);
            }
        }

        switch (id)
        {
            // ---- Inline game & link markers ----
            case ChatIconId.Hq:
            {
                // 4-point star + secondary sparkle
                dl.AddTriangleFilled(P(10.5f, 2.5f), P(13f, 10.5f), P(8f, 10.5f), isDef ? col : fillCol);
                dl.AddTriangleFilled(P(10.5f, 18.5f), P(8f, 10.5f), P(13f, 10.5f), isDef ? col : fillCol);
                dl.AddTriangleFilled(P(2.5f, 10.5f), P(10.5f, 8f), P(10.5f, 13f), isDef ? col : fillCol);
                dl.AddTriangleFilled(P(18.5f, 10.5f), P(10.5f, 13f), P(10.5f, 8f), isDef ? col : fillCol);
                if (!isDef)
                {
                    dl.PathClear();
                    dl.PathLineTo(P(10.5f, 2.5f)); dl.PathLineTo(P(13f, 8f)); dl.PathLineTo(P(18.5f, 10.5f));
                    dl.PathLineTo(P(13f, 13f)); dl.PathLineTo(P(10.5f, 18.5f)); dl.PathLineTo(P(8f, 13f));
                    dl.PathLineTo(P(2.5f, 10.5f)); dl.PathLineTo(P(8f, 8f));
                    dl.PathStroke(col, ImDrawFlags.Closed, strokeW);
                }
                if (pack == ChatIconPack.TomestoneHud)
                {
                    dl.AddRectFilled(P(17.5f, 15.5f), P(21f, 19f), fillCol);
                    dl.AddRect(P(17.5f, 15.5f), P(21f, 19f), col, 0f, ImDrawFlags.None, strokeW);
                }
                else
                {
                    dl.AddLine(P(18.5f, 14.5f), P(18.5f, 20.5f), col, strokeW);
                    dl.AddLine(P(15.5f, 17.5f), P(21.5f, 17.5f), col, strokeW);
                }
                break;
            }

            case ChatIconId.Collectible:
            {
                PolyFillAndStroke(P(12, 2.5f), P(19.5f, 9.5f), P(12, 16.5f), P(4.5f, 9.5f));
                if (pack == ChatIconPack.Chronicle)
                    PolyFillAndStroke(P(12, 6), P(15.5f, 9.5f), P(12, 13), P(8.5f, 9.5f));
                dl.PathClear();
                dl.PathLineTo(P(5.5f, 15.8f)); dl.PathLineTo(P(12, 21f)); dl.PathLineTo(P(18.5f, 15.8f));
                dl.PathStroke(col, ImDrawFlags.None, strokeW);
                break;
            }

            case ChatIconId.ItemLink:
            {
                dl.PathClear();
                dl.PathLineTo(P(4.5f, 6)); dl.PathLineTo(P(13.5f, 6)); dl.PathLineTo(P(19.5f, 12));
                dl.PathLineTo(P(13.5f, 18)); dl.PathLineTo(P(4.5f, 18)); dl.PathLineTo(P(9.5f, 12));
                dl.PathStroke(col, ImDrawFlags.Closed, strokeW);
                dl.AddTriangleFilled(P(9.5f, 12), P(13.5f, 6.5f), P(19f, 12), fillCol);
                dl.AddTriangleFilled(P(9.5f, 12), P(19f, 12), P(13.5f, 17.5f), fillCol);
                if (pack == ChatIconPack.TomestoneHud)
                {
                    dl.AddLine(P(4, 10), P(7, 10), col, strokeW);
                    dl.AddLine(P(4, 14), P(7, 14), col, strokeW);
                }
                break;
            }

            case ChatIconId.MapFlag:
            {
                dl.AddLine(P(6, 3.5f), P(6, 20.5f), col, strokeW);
                dl.AddQuadFilled(P(6, 4.5f), P(18.5f, 4.5f), P(15.5f, 8.5f), P(18.5f, 12.5f), fillCol);
                dl.AddTriangleFilled(P(6, 4.5f), P(18.5f, 12.5f), P(6, 12.5f), fillCol);
                if (!isDef)
                {
                    dl.PathClear();
                    dl.PathLineTo(P(6, 4.5f)); dl.PathLineTo(P(18.5f, 4.5f)); dl.PathLineTo(P(15.5f, 8.5f));
                    dl.PathLineTo(P(18.5f, 12.5f)); dl.PathLineTo(P(6, 12.5f));
                    dl.PathStroke(col, ImDrawFlags.Closed, strokeW);
                }
                if (pack == ChatIconPack.AetherGlass) dl.AddCircleFilled(P(6, 20.5f), 1.5f * s, col);
                else dl.AddLine(P(3.5f, 20.5f), P(9f, 20.5f), col, strokeW);
                break;
            }

            case ChatIconId.AutoTranslateOpen:
                dl.PathClear();
                dl.PathLineTo(P(16, 6)); dl.PathLineTo(P(7.5f, 12)); dl.PathLineTo(P(16, 18));
                if (isDef) dl.PathFillConvex(col);
                else dl.PathStroke(col, ImDrawFlags.None, strokeW * 1.15f);
                break;

            case ChatIconId.AutoTranslateClose:
                dl.PathClear();
                dl.PathLineTo(P(8, 6)); dl.PathLineTo(P(16.5f, 12)); dl.PathLineTo(P(8, 18));
                if (isDef) dl.PathFillConvex(col);
                else dl.PathStroke(col, ImDrawFlags.None, strokeW * 1.15f);
                break;

            case ChatIconId.AutoTranslate:
            {
                var green = DefaultSemanticColor(ChatIconId.AutoTranslateOpen, false, col);
                var red = DefaultSemanticColor(ChatIconId.AutoTranslateClose, false, col);
                dl.PathClear(); dl.PathLineTo(P(9, 6.5f)); dl.PathLineTo(P(3.5f, 12)); dl.PathLineTo(P(9, 17.5f));
                dl.PathStroke(green, ImDrawFlags.None, strokeW);
                dl.PathClear(); dl.PathLineTo(P(15, 6.5f)); dl.PathLineTo(P(20.5f, 12)); dl.PathLineTo(P(15, 17.5f));
                dl.PathStroke(red, ImDrawFlags.None, strokeW);
                dl.AddCircleFilled(P(12, 12), 1.5f * s, col);
                break;
            }

            case ChatIconId.CrossWorld:
            {
                if (pack == ChatIconPack.AetherGlass || isDef)
                {
                    dl.AddCircleFilled(P(10.5f, 12), 6.5f * s, fillCol);
                    dl.AddCircle(P(10.5f, 12), 6.5f * s, col, 16, strokeW);
                    dl.AddLine(P(4, 12), P(17, 12), col, strokeW * 0.85f);
                    dl.AddLine(P(10.5f, 5.5f), P(10.5f, 18.5f), col, strokeW * 0.85f);
                }
                else
                {
                    // Hex / octagonal globe for Chronicle & Tomestone
                    dl.PathClear();
                    dl.PathLineTo(P(10.5f, 4.5f)); dl.PathLineTo(P(16.5f, 8)); dl.PathLineTo(P(16.5f, 16));
                    dl.PathLineTo(P(10.5f, 19.5f)); dl.PathLineTo(P(4.5f, 16)); dl.PathLineTo(P(4.5f, 8));
                    dl.PathFillConvex(fillCol);
                    dl.PathClear();
                    dl.PathLineTo(P(10.5f, 4.5f)); dl.PathLineTo(P(16.5f, 8)); dl.PathLineTo(P(16.5f, 16));
                    dl.PathLineTo(P(10.5f, 19.5f)); dl.PathLineTo(P(4.5f, 16)); dl.PathLineTo(P(4.5f, 8));
                    dl.PathStroke(col, ImDrawFlags.Closed, strokeW);
                    dl.AddLine(P(4.5f, 12), P(16.5f, 12), col, strokeW * 0.85f);
                }
                // Hop arrow top-right
                dl.PathClear(); dl.PathLineTo(P(16.5f, 5.5f)); dl.PathLineTo(P(21, 5.5f)); dl.PathLineTo(P(21, 10));
                dl.PathStroke(col, ImDrawFlags.None, strokeW);
                dl.AddLine(P(20.5f, 6), P(14.5f, 12), col, strokeW);
                break;
            }

            case ChatIconId.Gil:
            {
                if (pack == ChatIconPack.Chronicle || pack == ChatIconPack.TomestoneHud)
                {
                    dl.PathClear();
                    dl.PathLineTo(P(7.5f, 4)); dl.PathLineTo(P(16.5f, 4)); dl.PathLineTo(P(20, 7.5f));
                    dl.PathLineTo(P(20, 16.5f)); dl.PathLineTo(P(16.5f, 20)); dl.PathLineTo(P(7.5f, 20));
                    dl.PathLineTo(P(4, 16.5f)); dl.PathLineTo(P(4, 7.5f));
                    dl.PathFillConvex(fillCol);
                    dl.PathClear();
                    dl.PathLineTo(P(7.5f, 4)); dl.PathLineTo(P(16.5f, 4)); dl.PathLineTo(P(20, 7.5f));
                    dl.PathLineTo(P(20, 16.5f)); dl.PathLineTo(P(16.5f, 20)); dl.PathLineTo(P(7.5f, 20));
                    dl.PathLineTo(P(4, 16.5f)); dl.PathLineTo(P(4, 7.5f));
                    dl.PathStroke(col, ImDrawFlags.Closed, strokeW);
                }
                else
                {
                    dl.AddCircleFilled(P(12, 12), 8f * s, fillCol);
                    dl.AddCircle(P(12, 12), 8f * s, col, 18, strokeW);
                }
                var gCol = isDef ? darkCut : col;
                dl.PathClear();
                dl.PathLineTo(P(14.8f, 9)); dl.PathLineTo(P(12, 7.8f)); dl.PathLineTo(P(9, 9.5f));
                dl.PathLineTo(P(9, 14.5f)); dl.PathLineTo(P(12, 16.2f)); dl.PathLineTo(P(15, 14.5f));
                dl.PathLineTo(P(15, 12.2f)); dl.PathLineTo(P(12, 12.2f));
                dl.PathStroke(gCol, ImDrawFlags.None, strokeW);
                break;
            }

            case ChatIconId.Dice:
            {
                if (pack == ChatIconPack.Chronicle)
                    PolyFillAndStroke(P(12, 3), P(20.5f, 12), P(12, 21), P(3.5f, 12));
                else
                {
                    var r = pack == ChatIconPack.AetherGlass ? 4f * s : 1.5f * s;
                    dl.AddRectFilled(P(4.2f, 4.2f), P(19.8f, 19.8f), fillCol, r);
                    dl.AddRect(P(4.2f, 4.2f), P(19.8f, 19.8f), col, r, ImDrawFlags.None, strokeW);
                }
                var pip = isDef ? darkCut : col;
                dl.AddCircleFilled(P(8.8f, 8.8f), 1.3f * s, pip);
                dl.AddCircleFilled(P(12f, 12f), 1.3f * s, pip);
                dl.AddCircleFilled(P(15.2f, 15.2f), 1.3f * s, pip);
                break;
            }

            case ChatIconId.Clock:
                dl.AddCircleFilled(P(12, 12), 8f * s, fillCol);
                dl.AddCircle(P(12, 12), 8f * s, col, 18, strokeW);
                dl.PathClear();
                dl.PathLineTo(P(12, 7.5f)); dl.PathLineTo(P(12, 12)); dl.PathLineTo(P(15.5f, 14));
                dl.PathStroke(isDef ? darkCut : col, ImDrawFlags.None, strokeW);
                break;

            case ChatIconId.Quest:
                Shield(6.5f, 4f, 17.5f, 14f, 20f, 12f);
                dl.AddLine(P(12, 7.5f), P(12, 12.5f), isDef ? darkCut : col, strokeW * 1.15f);
                dl.AddCircleFilled(P(12, 15.2f), 1.2f * s, isDef ? darkCut : col);
                break;

            // ---- Player status & veteran badges ----
            case ChatIconId.Sprout:
            {
                dl.AddLine(P(12, 20.5f), P(12, 10.5f), col, strokeW);
                dl.AddTriangleFilled(P(12, 11.5f), P(5, 9.5f), P(6.5f, 5f), isDef ? col : fillCol);
                dl.AddTriangleFilled(P(12, 11.5f), P(6.5f, 5f), P(11, 7.5f), isDef ? col : fillCol);
                dl.AddTriangleFilled(P(12, 13.5f), P(19, 11.5f), P(17.5f, 7f), isDef ? col : fillCol);
                dl.AddTriangleFilled(P(12, 13.5f), P(17.5f, 7f), P(13, 9.5f), isDef ? col : fillCol);
                if (!isDef)
                {
                    dl.PathClear(); dl.PathLineTo(P(12, 11.5f)); dl.PathLineTo(P(5, 9.5f)); dl.PathLineTo(P(6.5f, 5f)); dl.PathLineTo(P(11, 7.5f));
                    dl.PathStroke(col, ImDrawFlags.Closed, strokeW);
                    dl.PathClear(); dl.PathLineTo(P(12, 13.5f)); dl.PathLineTo(P(19, 11.5f)); dl.PathLineTo(P(17.5f, 7f)); dl.PathLineTo(P(13, 9.5f));
                    dl.PathStroke(col, ImDrawFlags.Closed, strokeW);
                }
                break;
            }

            case ChatIconId.Returner:
            {
                dl.AddLine(P(12, 12.5f), P(12, 20.5f), col, strokeW);
                if (pack == ChatIconPack.TomestoneHud)
                {
                    dl.AddRectFilled(P(9.2f, 5.2f), P(14.8f, 10.8f), fillCol);
                    dl.AddRect(P(9.2f, 5.2f), P(14.8f, 10.8f), col, 0f, ImDrawFlags.None, strokeW);
                    dl.AddLine(P(4.5f, 8), P(9.2f, 8), col, strokeW);
                    dl.AddLine(P(14.8f, 8), P(19.5f, 8), col, strokeW);
                    dl.AddLine(P(12, 3), P(12, 5.2f), col, strokeW);
                }
                else
                {
                    dl.AddCircleFilled(P(12, 8.8f), 2.3f * s, fillCol);
                    dl.AddCircle(P(12, 8.8f), 2.3f * s, col, 12, strokeW);
                    dl.AddCircleFilled(P(7.5f, 8.8f), 2.1f * s, fillCol);
                    dl.AddCircle(P(7.5f, 8.8f), 2.1f * s, col, 10, strokeW * 0.85f);
                    dl.AddCircleFilled(P(16.5f, 8.8f), 2.1f * s, fillCol);
                    dl.AddCircle(P(16.5f, 8.8f), 2.1f * s, col, 10, strokeW * 0.85f);
                    dl.AddCircleFilled(P(12, 4.8f), 2.1f * s, fillCol);
                    dl.AddCircle(P(12, 4.8f), 2.1f * s, col, 10, strokeW * 0.85f);
                }
                break;
            }

            case ChatIconId.MentorFull:
                Crown(3.8f, 20.2f, 17.5f, 11.8f, 5.2f);
                dl.AddLine(P(4.5f, 20f), P(19.5f, 20f), col, strokeW);
                break;

            case ChatIconId.MentorBattle:
                Crown(3f, 17.5f, 17.5f, 11.8f, 5.5f);
                dl.AddLine(P(14.5f, 19.5f), P(21f, 4.5f), col, strokeW * 1.15f);
                dl.AddLine(P(17.5f, 7f), P(21f, 8.8f), col, strokeW);
                break;

            case ChatIconId.MentorTrade:
                Crown(3f, 17.5f, 17.5f, 11.8f, 5.5f);
                dl.AddRectFilled(P(15.5f, 4.5f), P(21f, 8f), isDef ? col : fillCol);
                dl.AddRect(P(15.5f, 4.5f), P(21f, 8f), col, 0f, ImDrawFlags.None, strokeW);
                dl.AddLine(P(18.2f, 8f), P(18.2f, 19f), col, strokeW * 1.1f);
                break;

            case ChatIconId.PartyLead:
                Shield(4.5f, 3.2f, 19.5f, 13f, 20.8f, 12f);
                PolyFillAndStroke(P(12, 7.5f), P(15, 11.5f), P(12, 15.5f), P(9, 11.5f));
                break;

            case ChatIconId.Rp:
            {
                dl.AddQuadFilled(P(3.5f, 6), P(12, 8.2f), P(12, 19.2f), P(3.5f, 17.2f), fillCol);
                dl.AddQuadFilled(P(12, 8.2f), P(20.5f, 6), P(20.5f, 17.2f), P(12, 19.2f), fillCol);
                dl.PathClear();
                dl.PathLineTo(P(3.5f, 6)); dl.PathLineTo(P(12, 8.2f)); dl.PathLineTo(P(20.5f, 6));
                dl.PathLineTo(P(20.5f, 17.2f)); dl.PathLineTo(P(12, 19.2f)); dl.PathLineTo(P(3.5f, 17.2f));
                dl.PathStroke(col, ImDrawFlags.Closed, strokeW);
                dl.AddLine(P(12, 8.2f), P(12, 19.2f), isDef ? darkCut : col, strokeW);
                break;
            }

            case ChatIconId.Gm:
            {
                Shield(4.5f, 3.2f, 19.5f, 13f, 20.8f, 12f);
                var star = isDef ? darkCut : col;
                dl.AddLine(P(12, 7.2f), P(12, 15.8f), star, strokeW);
                dl.AddLine(P(7.8f, 11.5f), P(16.2f, 11.5f), star, strokeW);
                dl.AddLine(P(9f, 8.5f), P(15f, 14.5f), star, strokeW * 0.85f);
                dl.AddLine(P(15f, 8.5f), P(9f, 14.5f), star, strokeW * 0.85f);
                break;
            }

            // ---- Chat channel emblems ----
            case ChatIconId.ChSay:
            case ChatIconId.ChEmote:
            {
                var r = pack == ChatIconPack.AetherGlass ? 3f * s : 0f;
                dl.AddRectFilled(P(4, 5), P(20, 15.5f), fillCol, r);
                dl.AddTriangleFilled(P(6.5f, 15.5f), P(11f, 15.5f), P(6.5f, 19.5f), fillCol);
                if (!isDef)
                {
                    dl.PathClear();
                    dl.PathLineTo(P(4, 5)); dl.PathLineTo(P(20, 5)); dl.PathLineTo(P(20, 15.5f));
                    dl.PathLineTo(P(11, 15.5f)); dl.PathLineTo(P(6.5f, 19.5f)); dl.PathLineTo(P(6.5f, 15.5f)); dl.PathLineTo(P(4, 15.5f));
                    dl.PathStroke(col, ImDrawFlags.Closed, strokeW);
                }
                if (id == ChatIconId.ChEmote)
                    dl.AddCircleFilled(P(12, 10.2f), 1.6f * s, isDef ? darkCut : col);
                break;
            }

            case ChatIconId.ChShout:
            {
                dl.AddRectFilled(P(4, 9.5f), P(8.8f, 14.5f), fillCol);
                dl.AddQuadFilled(P(8.8f, 9.5f), P(15.5f, 5.2f), P(15.5f, 18.8f), P(8.8f, 14.5f), fillCol);
                if (!isDef)
                {
                    dl.PathClear();
                    dl.PathLineTo(P(4, 9.5f)); dl.PathLineTo(P(8.8f, 9.5f)); dl.PathLineTo(P(15.5f, 5.2f));
                    dl.PathLineTo(P(15.5f, 18.8f)); dl.PathLineTo(P(8.8f, 14.5f)); dl.PathLineTo(P(4, 14.5f));
                    dl.PathStroke(col, ImDrawFlags.Closed, strokeW);
                }
                dl.AddLine(P(18.2f, 8.5f), P(18.2f, 15.5f), col, strokeW);
                dl.AddLine(P(20.5f, 6.5f), P(20.5f, 17.5f), col, strokeW);
                break;
            }

            case ChatIconId.ChYell:
                dl.AddLine(P(12, 4.5f), P(12, 13.5f), col, strokeW * 1.25f);
                dl.AddCircleFilled(P(12, 17.5f), 1.5f * s, col);
                dl.PathClear(); dl.PathLineTo(P(7.5f, 7)); dl.PathLineTo(P(4, 12)); dl.PathLineTo(P(7.5f, 17));
                dl.PathStroke(col, ImDrawFlags.None, strokeW);
                dl.PathClear(); dl.PathLineTo(P(16.5f, 7)); dl.PathLineTo(P(20, 12)); dl.PathLineTo(P(16.5f, 17));
                dl.PathStroke(col, ImDrawFlags.None, strokeW);
                break;

            case ChatIconId.ChTell:
            {
                var r = pack == ChatIconPack.AetherGlass ? 3f * s : 0f;
                dl.AddRectFilled(P(3.5f, 6), P(20.5f, 18), fillCol, r);
                dl.AddRect(P(3.5f, 6), P(20.5f, 18), col, r, ImDrawFlags.None, strokeW);
                dl.PathClear(); dl.PathLineTo(P(4.2f, 6.8f)); dl.PathLineTo(P(12, 13.2f)); dl.PathLineTo(P(19.8f, 6.8f));
                dl.PathStroke(isDef ? darkCut : col, ImDrawFlags.None, strokeW);
                break;
            }

            case ChatIconId.ChParty:
            {
                dl.AddCircleFilled(P(9f, 8.5f), 2.7f * s, fillCol);
                dl.AddCircle(P(9f, 8.5f), 2.7f * s, col, 12, strokeW);
                dl.AddQuadFilled(P(4.2f, 18.5f), P(13.8f, 18.5f), P(12.2f, 13.5f), P(5.8f, 13.5f), fillCol);
                dl.PathClear();
                dl.PathLineTo(P(4.2f, 18.5f)); dl.PathLineTo(P(5.8f, 13.5f)); dl.PathLineTo(P(12.2f, 13.5f)); dl.PathLineTo(P(13.8f, 18.5f));
                dl.PathStroke(col, ImDrawFlags.None, strokeW);

                dl.AddCircleFilled(P(16.2f, 9.5f), 2.1f * s, fillCol);
                dl.AddCircle(P(16.2f, 9.5f), 2.1f * s, col, 10, strokeW);
                dl.PathClear();
                dl.PathLineTo(P(14.8f, 14f)); dl.PathLineTo(P(18.5f, 14f)); dl.PathLineTo(P(19.8f, 18.5f));
                dl.PathStroke(col, ImDrawFlags.None, strokeW);
                break;
            }

            case ChatIconId.ChAlliance:
                dl.AddCircleFilled(P(12, 6), 2.3f * s, fillCol);
                dl.AddCircle(P(12, 6), 2.3f * s, col, 10, strokeW);
                dl.AddCircleFilled(P(6, 16.5f), 2.3f * s, fillCol);
                dl.AddCircle(P(6, 16.5f), 2.3f * s, col, 10, strokeW);
                dl.AddCircleFilled(P(18, 16.5f), 2.3f * s, fillCol);
                dl.AddCircle(P(18, 16.5f), 2.3f * s, col, 10, strokeW);
                dl.AddLine(P(10.5f, 8), P(7.2f, 14.2f), col, strokeW);
                dl.AddLine(P(13.5f, 8), P(16.8f, 14.2f), col, strokeW);
                dl.AddLine(P(8.5f, 16.5f), P(15.5f, 16.5f), col, strokeW);
                break;

            case ChatIconId.ChFreeCompany:
            {
                Shield(4.5f, 4.5f, 19.5f, 13f, 20.5f, 12f);
                var cross = isDef ? darkCut : col;
                dl.AddLine(P(12, 8), P(12, 15.5f), cross, strokeW * 1.15f);
                dl.AddLine(P(8.5f, 11.5f), P(15.5f, 11.5f), cross, strokeW * 1.15f);
                break;
            }

            case ChatIconId.ChLinkshell:
            {
                if (pack == ChatIconPack.TomestoneHud || pack == ChatIconPack.Chronicle)
                {
                    dl.PathClear();
                    dl.PathLineTo(P(6, 4.5f)); dl.PathLineTo(P(18, 4.5f)); dl.PathLineTo(P(20, 8));
                    dl.PathLineTo(P(20, 16)); dl.PathLineTo(P(18, 19.5f)); dl.PathLineTo(P(6, 19.5f));
                    dl.PathLineTo(P(4, 16)); dl.PathLineTo(P(4, 8));
                    dl.PathFillConvex(fillCol);
                    dl.PathClear();
                    dl.PathLineTo(P(6, 4.5f)); dl.PathLineTo(P(18, 4.5f)); dl.PathLineTo(P(20, 8));
                    dl.PathLineTo(P(20, 16)); dl.PathLineTo(P(18, 19.5f)); dl.PathLineTo(P(6, 19.5f));
                    dl.PathLineTo(P(4, 16)); dl.PathLineTo(P(4, 8));
                    dl.PathStroke(col, ImDrawFlags.Closed, strokeW);
                    dl.PathClear();
                    dl.PathLineTo(P(9, 8.5f)); dl.PathLineTo(P(15, 8.5f)); dl.PathLineTo(P(15, 15.5f));
                    dl.PathLineTo(P(9, 15.5f)); dl.PathLineTo(P(9, 11.5f)); dl.PathLineTo(P(12.5f, 11.5f));
                    dl.PathStroke(isDef ? darkCut : col, ImDrawFlags.None, strokeW);
                }
                else
                {
                    dl.AddCircle(P(12, 12), 7.5f * s, col, 18, strokeW);
                    dl.AddCircleFilled(P(11.5f, 12.2f), 3.2f * s, fillCol);
                    dl.AddCircle(P(11.5f, 12.2f), 3.2f * s, col, 12, strokeW);
                }
                break;
            }

            case ChatIconId.ChNovice:
                Draw(dl, ChatIconId.Sprout, pack, pos, size, col);
                break;

            case ChatIconId.ChPvp:
                dl.AddLine(P(5, 19), P(19, 5), col, strokeW * 1.2f);
                dl.AddLine(P(5, 5), P(19, 19), col, strokeW * 1.2f);
                dl.AddLine(P(4.5f, 15.5f), P(8.5f, 19.5f), col, strokeW);
                dl.AddLine(P(15.5f, 19.5f), P(19.5f, 15.5f), col, strokeW);
                break;

            case ChatIconId.ChSystem:
                dl.AddRectFilled(P(4.5f, 5.5f), P(19.5f, 18.5f), fillCol, 2f * s);
                dl.AddRect(P(4.5f, 5.5f), P(19.5f, 18.5f), col, 2f * s, ImDrawFlags.None, strokeW);
                dl.AddLine(P(7.5f, 10), P(16.5f, 10), isDef ? darkCut : col, strokeW);
                dl.AddLine(P(7.5f, 14), P(13.5f, 14), isDef ? darkCut : col, strokeW);
                break;

            // ---- Window chrome & controls ----
            case ChatIconId.UiSearch:
                if (pack == ChatIconPack.TomestoneHud || pack == ChatIconPack.Chronicle)
                    PolyFillAndStroke(P(10.5f, 4), P(16.5f, 10.5f), P(10.5f, 17), P(4.5f, 10.5f));
                else
                {
                    dl.AddCircleFilled(P(10.5f, 10.5f), 5.8f * s, fillCol);
                    dl.AddCircle(P(10.5f, 10.5f), 5.8f * s, col, 16, strokeW);
                }
                dl.AddLine(P(15, 15), P(20, 20), col, strokeW * 1.25f);
                break;

            case ChatIconId.UiFilter:
                dl.AddQuadFilled(P(4, 5), P(20, 5), P(14, 12.2f), P(10, 12.2f), fillCol);
                dl.AddQuadFilled(P(10, 12.2f), P(14, 12.2f), P(14, 19), P(10, 17), fillCol);
                if (!isDef)
                {
                    dl.PathClear();
                    dl.PathLineTo(P(4, 5)); dl.PathLineTo(P(20, 5)); dl.PathLineTo(P(14, 12.2f));
                    dl.PathLineTo(P(14, 19)); dl.PathLineTo(P(10, 17)); dl.PathLineTo(P(10, 12.2f));
                    dl.PathStroke(col, ImDrawFlags.Closed, strokeW);
                }
                break;

            case ChatIconId.UiGamepad:
            {
                var r = pack == ChatIconPack.AetherGlass ? 4.5f * s : 1.5f * s;
                dl.AddRectFilled(P(3.5f, 7.2f), P(20.5f, 16.8f), fillCol, r);
                dl.AddRect(P(3.5f, 7.2f), P(20.5f, 16.8f), col, r, ImDrawFlags.None, strokeW);
                var fg = isDef ? darkCut : col;
                dl.AddLine(P(7.8f, 10), P(7.8f, 14), fg, strokeW);
                dl.AddLine(P(5.8f, 12), P(9.8f, 12), fg, strokeW);
                dl.AddCircleFilled(P(16.5f, 10.7f), 1.1f * s, fg);
                dl.AddCircleFilled(P(14.5f, 13.0f), 1.1f * s, fg);
                break;
            }

            case ChatIconId.UiPopOut:
                dl.PathClear();
                dl.PathLineTo(P(10.5f, 5.2f)); dl.PathLineTo(P(5, 5.2f)); dl.PathLineTo(P(5, 19));
                dl.PathLineTo(P(18.8f, 19)); dl.PathLineTo(P(18.8f, 13.5f));
                dl.PathStroke(col, ImDrawFlags.None, strokeW);
                dl.PathClear(); dl.PathLineTo(P(14, 4.5f)); dl.PathLineTo(P(19.5f, 4.5f)); dl.PathLineTo(P(19.5f, 10));
                dl.PathStroke(col, ImDrawFlags.None, strokeW);
                dl.AddLine(P(19.2f, 4.8f), P(11.5f, 12.5f), col, strokeW);
                break;

            case ChatIconId.UiPopIn:
                dl.PathClear();
                dl.PathLineTo(P(10.5f, 5.2f)); dl.PathLineTo(P(5, 5.2f)); dl.PathLineTo(P(5, 19));
                dl.PathLineTo(P(18.8f, 19)); dl.PathLineTo(P(18.8f, 13.5f));
                dl.PathStroke(col, ImDrawFlags.None, strokeW);
                dl.PathClear(); dl.PathLineTo(P(12.2f, 6.5f)); dl.PathLineTo(P(12.2f, 11.8f)); dl.PathLineTo(P(17.5f, 11.8f));
                dl.PathStroke(col, ImDrawFlags.None, strokeW);
                dl.AddLine(P(19.5f, 4.5f), P(12.5f, 11.5f), col, strokeW);
                break;

            case ChatIconId.UiSettings:
            {
                dl.AddCircleFilled(P(12, 12), 4.2f * s, fillCol);
                dl.AddCircle(P(12, 12), 4.2f * s, col, 14, strokeW);
                dl.AddLine(P(12, 3.2f), P(12, 6.2f), col, strokeW * 1.2f);
                dl.AddLine(P(12, 17.8f), P(12, 20.8f), col, strokeW * 1.2f);
                dl.AddLine(P(3.2f, 12), P(6.2f, 12), col, strokeW * 1.2f);
                dl.AddLine(P(17.8f, 12), P(20.8f, 12), col, strokeW * 1.2f);
                dl.AddLine(P(5.8f, 5.8f), P(8f, 8f), col, strokeW * 1.1f);
                dl.AddLine(P(16f, 16f), P(18.2f, 18.2f), col, strokeW * 1.1f);
                dl.AddLine(P(18.2f, 5.8f), P(16f, 8f), col, strokeW * 1.1f);
                dl.AddLine(P(8f, 16f), P(5.8f, 18.2f), col, strokeW * 1.1f);
                break;
            }

            case ChatIconId.UiJump:
                dl.AddLine(P(12, 4), P(12, 14.8f), col, strokeW * 1.15f);
                dl.PathClear(); dl.PathLineTo(P(7.2f, 10.2f)); dl.PathLineTo(P(12, 15.2f)); dl.PathLineTo(P(16.8f, 10.2f));
                dl.PathStroke(col, ImDrawFlags.None, strokeW * 1.15f);
                dl.AddLine(P(5, 19), P(19, 19), col, strokeW * 1.15f);
                break;

            case ChatIconId.UiClose:
                dl.AddLine(P(6, 6), P(18, 18), col, strokeW * 1.15f);
                dl.AddLine(P(18, 6), P(6, 18), col, strokeW * 1.15f);
                break;

            case ChatIconId.UiAdd:
                dl.AddLine(P(12, 5.5f), P(12, 18.5f), col, strokeW * 1.15f);
                dl.AddLine(P(5.5f, 12), P(18.5f, 12), col, strokeW * 1.15f);
                break;

            case ChatIconId.UiLock:
                dl.PathClear();
                dl.PathLineTo(P(8, 10.5f)); dl.PathLineTo(P(8, 7.5f)); dl.PathLineTo(P(10, 5.5f));
                dl.PathLineTo(P(14, 5.5f)); dl.PathLineTo(P(16, 7.5f)); dl.PathLineTo(P(16, 10.5f));
                dl.PathStroke(col, ImDrawFlags.None, strokeW);
                dl.AddRectFilled(P(6, 10.5f), P(18, 19.5f), fillCol, 2f * s);
                dl.AddRect(P(6, 10.5f), P(18, 19.5f), col, 2f * s, ImDrawFlags.None, strokeW);
                break;

            case ChatIconId.UiMore:
                dl.PathClear(); dl.PathLineTo(P(6, 7)); dl.PathLineTo(P(11, 12)); dl.PathLineTo(P(6, 17));
                dl.PathStroke(col, ImDrawFlags.None, strokeW);
                dl.PathClear(); dl.PathLineTo(P(13, 7)); dl.PathLineTo(P(18, 12)); dl.PathLineTo(P(13, 17));
                dl.PathStroke(col, ImDrawFlags.None, strokeW);
                break;

            case ChatIconId.UiScene:
            {
                // Ribbon bookmark + small 4-point star
                dl.AddQuadFilled(P(6.5f, 4), P(17.5f, 4), P(17.5f, 17.5f), P(6.5f, 17.5f), fillCol);
                dl.AddTriangleFilled(P(6.5f, 17.5f), P(12, 14.5f), P(6.5f, 20.5f), fillCol);
                dl.AddTriangleFilled(P(17.5f, 17.5f), P(17.5f, 20.5f), P(12, 14.5f), fillCol);
                if (!isDef)
                {
                    dl.PathClear();
                    dl.PathLineTo(P(6.5f, 4)); dl.PathLineTo(P(17.5f, 4)); dl.PathLineTo(P(17.5f, 20.5f));
                    dl.PathLineTo(P(12, 14.8f)); dl.PathLineTo(P(6.5f, 20.5f));
                    dl.PathStroke(col, ImDrawFlags.Closed, strokeW);
                }
                dl.AddLine(P(12, 7.2f), P(12, 11.8f), col, strokeW * 0.95f);
                dl.AddLine(P(9.7f, 9.5f), P(14.3f, 9.5f), col, strokeW * 0.95f);
                break;
            }

            case ChatIconId.UiExport:
            {
                // Open storybook folio + feather quill stroke
                dl.AddQuadFilled(P(3.5f, 7), P(11.5f, 8.8f), P(11.5f, 19), P(3.5f, 17.2f), fillCol);
                dl.AddQuadFilled(P(11.5f, 8.8f), P(19.5f, 7), P(19.5f, 17.2f), P(11.5f, 19), fillCol);
                dl.PathClear();
                dl.PathLineTo(P(3.5f, 7)); dl.PathLineTo(P(11.5f, 8.8f)); dl.PathLineTo(P(17.5f, 7.5f));
                dl.PathLineTo(P(19.5f, 17.2f)); dl.PathLineTo(P(11.5f, 19)); dl.PathLineTo(P(3.5f, 17.2f));
                dl.PathStroke(col, ImDrawFlags.Closed, strokeW);
                dl.AddLine(P(11.5f, 8.8f), P(11.5f, 19), col, strokeW);
                // Quill nib slanted across top-right
                dl.AddLine(P(13.5f, 13.5f), P(20.5f, 4), col, strokeW * 1.25f);
                dl.PathClear(); dl.PathLineTo(P(16, 10)); dl.PathLineTo(P(20.5f, 4)); dl.PathLineTo(P(20.5f, 8.5f));
                dl.PathStroke(col, ImDrawFlags.None, strokeW);
                break;
            }

            case ChatIconId.UiVeil:
            {
                dl.AddCircle(P(12, 12), 5.5f * s, col, 14, strokeW);
                dl.AddCircleFilled(P(12, 12), 2.2f * s, col);
                dl.AddLine(P(5, 19), P(19, 5), col, strokeW * 1.3f);
                break;
            }
        }
    }
}
