// Pure HUD scooting geometry, policy and no-oscillation state tracker (BCL only).
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

public readonly record struct HudRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public int CenterX => X + Width / 2;
    public int CenterY => Y + Height / 2;
    public bool IsValid => Width > 0 && Height > 0;
    public long Area => (long)Math.Max(0, Width) * Math.Max(0, Height);

    public int OverlapWidth(HudRect o) =>
        !IsValid || !o.IsValid ? 0 : Math.Max(0, Math.Min(Right, o.Right) - Math.Max(X, o.X));

    public int OverlapHeight(HudRect o) =>
        !IsValid || !o.IsValid ? 0 : Math.Max(0, Math.Min(Bottom, o.Bottom) - Math.Max(Y, o.Y));

    public long OverlapArea(HudRect o) => (long)OverlapWidth(o) * OverlapHeight(o);

    public bool Intersects(HudRect o, int pad = 0) =>
        IsValid && o.IsValid
        && X - pad < o.Right && Right + pad > o.X
        && Y - pad < o.Bottom && Bottom + pad > o.Y;
}

public readonly record struct HudAddonSnapshot(
    ushort Id,
    string Name,
    bool Visible,
    bool IsFramedWindow,
    bool IsHudInit,
    int X,
    int Y,
    int Width,
    int Height);

public readonly record struct HudMoveCommand(ushort Id, string Name, short X, short Y, bool IsRestore);

public static class HudScootPolicy
{
    public const int EdgeMargin = 8;
    public const int Gap = 8;

    public static readonly string[] DynamicAddonNames =
    {
        "_Notification", "HowToNotice", "OperationGuide", "ItemDetail", "ItemDetailCompare", "ActionDetail", "MiniTalk", "Tooltip",
    };

    private static readonly HashSet<string> DeniedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "ChatLog", "ChatLogPanel_0", "ChatLogPanel_1", "ChatLogPanel_2", "ChatLogPanel_3",
        "NamePlate", "FlyText", "PopUpText", "_ScreenFrame", "ScreenFrame", "ScreenFrameSystem",
        "Filter", "FilterSystem", "Cursor", "CursorAddon", "SoftwareCursor", "PadMouseMode",
        "DragDrop", "DragDropS", "FadeBack", "FadeMiddle", "FadeFore", "NowLoading",
        "HudLayoutScreen", "HudLayoutWindow", "_LocationTitle", "_AreaText", "_WideText",
        "_TextError", "_TextChain", "_Toast",
        "_Exp", "_ActionBar", "_ActionBar01", "_ActionBar02", "_ActionBar03", "_ActionBar04",
        "_ActionBar05", "_ActionBar06", "_ActionBar07", "_ActionBar08", "_ActionBar09",
        "_ActionCross", "_ActionDoubleCrossL", "_ActionDoubleCrossR", "_MainCross",
        "_CastBar", "_TargetInfo", "_TargetInfoMainTarget", "_TargetInfoBuffDebuff", "_TargetInfoCastBar",
        "ContextMenu", "ContextIconMenu", "Talk", "BattleTalk", "_BattleTalk",
        "TalkSubtitle", "CutSceneSelectString", "SelectString", "SelectIconString", "SelectYesno", "SelectOk",
    };

    private static readonly HashSet<string> ExtraHudNames = new(StringComparer.Ordinal)
    {
        "ScenarioTree", "OperationGuide", "HowToNotice", "ItemDetail", "ItemDetailCompare", "ActionDetail", "MiniTalk", "Tooltip",
    };

    private static readonly HashSet<string> TooltipNames = new(StringComparer.Ordinal)
    {
        "ItemDetail", "ItemDetailCompare", "ActionDetail", "Tooltip",
    };

    private static readonly HashSet<string> NonObstacleNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "ChatLog", "ChatLogPanel_0", "ChatLogPanel_1", "ChatLogPanel_2", "ChatLogPanel_3",
        "ItemDetail", "ItemDetailCompare", "ActionDetail", "Tooltip",
        "NamePlate", "FlyText", "PopUpText", "_ScreenFrame", "ScreenFrame", "ScreenFrameSystem",
        "Filter", "FilterSystem", "Cursor", "CursorAddon", "SoftwareCursor", "PadMouseMode",
        "DragDrop", "DragDropS", "FadeBack", "FadeMiddle", "FadeFore", "NowLoading",
        "HudLayoutScreen", "HudLayoutWindow", "_LocationTitle", "_AreaText", "_WideText",
        "_TextError", "_TextChain", "_Toast",
    };

    private static readonly HashSet<string> PriorityCornerNames = new(StringComparer.Ordinal)
    {
        "_Notification", "HowToNotice", "OperationGuide", "ItemDetail", "ItemDetailCompare", "ActionDetail", "MiniTalk", "Tooltip",
        "_Money", "_BagWidget", "_MainCommand", "_DTR", "_ScreenInfo_Back", "_ScreenInfo_Front",
    };

    public static bool IsDenied(string name) => DeniedNames.Contains(name);

    public static bool IsTooltip(string name) => !string.IsNullOrEmpty(name) && TooltipNames.Contains(name);

    public static bool IsObstacle(in HudAddonSnapshot a, int screenW, int screenH)
    {
        if (!a.Visible || string.IsNullOrEmpty(a.Name) || a.Width <= 0 || a.Height <= 0 || screenW <= 0 || screenH <= 0)
            return false;
        if (NonObstacleNames.Contains(a.Name))
            return false;
        if (a.Width >= (int)(screenW * 0.70f) && a.Height >= (int)(screenH * 0.70f))
            return false;
        return true;
    }

    public static bool IsEligible(in HudAddonSnapshot a, int screenW, int screenH)
    {
        if (string.IsNullOrEmpty(a.Name) || DeniedNames.Contains(a.Name)) return false;
        if (a.Width <= 0 || a.Height <= 0 || screenW <= 0 || screenH <= 0) return false;
        var isExtra = ExtraHudNames.Contains(a.Name);
        if (!isExtra && a.IsFramedWindow) return false;
        var maxW = isExtra ? 0.60f : 0.48f;
        var maxH = isExtra ? 0.95f : 0.75f;
        if (a.Width > (int)(screenW * maxW) || a.Height > (int)(screenH * maxH)) return false;
        return isExtra
            || a.IsHudInit
            || a.Name[0] == '_'
            || a.Name.StartsWith("JobHud", StringComparison.Ordinal);
    }

    public static bool ShouldScoot(in HudAddonSnapshot a, HudRect naturalRect, HudRect chatRect)
    {
        var ow = naturalRect.OverlapWidth(chatRect);
        var oh = naturalRect.OverlapHeight(chatRect);
        if (ow <= 0 || oh <= 0) return false;
        if (PriorityCornerNames.Contains(a.Name))
            return ow >= Math.Min(12, naturalRect.Width) && oh >= Math.Min(12, naturalRect.Height);
        return naturalRect.OverlapArea(chatRect) * 4 >= naturalRect.Area;
    }

    [ThreadStatic] private static List<int>? tlsCandX;
    [ThreadStatic] private static List<(int Lo, int Hi)>? tlsBlockedY;
    [ThreadStatic] private static List<int>? tlsCandY;

    public static (short X, short Y)? ComputeTarget(
        HudRect natural,
        HudRect chat,
        int screenW,
        int screenH,
        IReadOnlyList<HudRect> obstacles,
        int? preferredY = null)
    {
        var w = natural.Width;
        var h = natural.Height;
        if (w <= 0 || h <= 0 || screenW <= 0 || screenH <= 0) return null;

        var scootRight = chat.CenterX <= screenW / 2;
        var x0 = screenW - natural.X - w;
        x0 = scootRight ? Math.Max(x0, chat.Right + Gap) : Math.Min(x0, chat.X - Gap - w);
        var minX = EdgeMargin;
        var maxX = Math.Max(minX, screenW - EdgeMargin - w);
        var preferredX = Math.Clamp(x0, minX, maxX);

        var minY = EdgeMargin;
        var maxY = Math.Max(minY, screenH - EdgeMargin - h);
        var prefY = Math.Clamp(preferredY ?? natural.Y, minY, maxY);

        var candX = tlsCandX ??= new List<int>(32);
        candX.Clear();
        AddDistinctClamped(candX, preferredX, minX, maxX);
        AddDistinctClamped(candX, maxX, minX, maxX);
        AddDistinctClamped(candX, minX, minX, maxX);
        AddDistinctClamped(candX, chat.Right + Gap, minX, maxX);
        AddDistinctClamped(candX, chat.X - Gap - w, minX, maxX);
        for (var i = 0; i < obstacles.Count; i++)
        {
            var o = obstacles[i];
            if (!o.IsValid) continue;
            AddDistinctClamped(candX, o.X - Gap - w, minX, maxX);
            AddDistinctClamped(candX, o.Right + Gap, minX, maxX);
        }

        var blocked = tlsBlockedY ??= new List<(int Lo, int Hi)>(32);
        var centerBox = new HudRect(screenW * 3 / 8, screenH * 3 / 8, screenW / 4, screenH / 4);
        var found = false;
        var bestX = 0;
        var bestY = 0;
        var bestScore = long.MaxValue;

        for (var xi = 0; xi < candX.Count; xi++)
        {
            var cx = candX[xi];
            blocked.Clear();
            AddBlockedY(blocked, chat, cx, w, h, pad: 2, minY, maxY);
            for (var i = 0; i < obstacles.Count; i++)
            {
                if (!obstacles[i].IsValid) continue;
                AddBlockedY(blocked, obstacles[i], cx, w, h, pad: 4, minY, maxY);
            }

            if (blocked.Count == 0)
            {
                EvaluateCandidate(cx, prefY, w, h, scootRight, screenW, preferredX, prefY, centerBox, ref found, ref bestX, ref bestY, ref bestScore);
                continue;
            }

            blocked.Sort((a, b) => a.Lo != b.Lo ? a.Lo.CompareTo(b.Lo) : a.Hi.CompareTo(b.Hi));
            var freeStart = minY;
            for (var bi = 0; bi < blocked.Count; bi++)
            {
                var (blo, bhi) = blocked[bi];
                if (blo > freeStart)
                {
                    var cy = Math.Clamp(prefY, freeStart, blo - 1);
                    EvaluateCandidate(cx, cy, w, h, scootRight, screenW, preferredX, prefY, centerBox, ref found, ref bestX, ref bestY, ref bestScore);
                }
                if (bhi + 1 > freeStart) freeStart = bhi + 1;
                if (freeStart > maxY) break;
            }
            if (freeStart <= maxY)
            {
                var cy = Math.Clamp(prefY, freeStart, maxY);
                EvaluateCandidate(cx, cy, w, h, scootRight, screenW, preferredX, prefY, centerBox, ref found, ref bestX, ref bestY, ref bestScore);
            }
        }

        if (found)
            return ((short)Math.Clamp(bestX, short.MinValue, short.MaxValue), (short)Math.Clamp(bestY, short.MinValue, short.MaxValue));

        // Fallback if the entire screen is covered by obstacles: avoid chat, minimize total overlap area.
        var candY = tlsCandY ??= new List<int>(32);
        candY.Clear();
        AddDistinctClamped(candY, prefY, minY, maxY);
        AddDistinctClamped(candY, minY, minY, maxY);
        AddDistinctClamped(candY, maxY, minY, maxY);
        AddDistinctClamped(candY, chat.Y - 2 - h, minY, maxY);
        AddDistinctClamped(candY, chat.Bottom + 2, minY, maxY);
        for (var i = 0; i < obstacles.Count; i++)
        {
            var o = obstacles[i];
            if (!o.IsValid) continue;
            AddDistinctClamped(candY, o.Y - 4 - h, minY, maxY);
            AddDistinctClamped(candY, o.Bottom + 4, minY, maxY);
        }

        var bestOverlap = long.MaxValue;
        for (var xi = 0; xi < candX.Count; xi++)
        {
            var cx = candX[xi];
            for (var yi = 0; yi < candY.Count; yi++)
            {
                var cy = candY[yi];
                var r = new HudRect(cx, cy, w, h);
                if (r.Intersects(chat, pad: 2)) continue;
                long area = 0;
                for (var oi = 0; oi < obstacles.Count; oi++)
                    area += r.OverlapArea(obstacles[oi]);
                var score = ScoreCandidate(cx, cy, w, h, scootRight, screenW, preferredX, prefY, centerBox);
                if (!found || area < bestOverlap || (area == bestOverlap && score < bestScore))
                {
                    found = true;
                    bestOverlap = area;
                    bestScore = score;
                    bestX = cx;
                    bestY = cy;
                }
            }
        }

        return found
            ? ((short)Math.Clamp(bestX, short.MinValue, short.MaxValue), (short)Math.Clamp(bestY, short.MinValue, short.MaxValue))
            : null;
    }

    private static void AddDistinctClamped(List<int> list, int value, int min, int max)
    {
        var v = Math.Clamp(value, min, max);
        for (var i = 0; i < list.Count; i++)
            if (list[i] == v) return;
        list.Add(v);
    }

    private static void AddBlockedY(List<(int Lo, int Hi)> list, HudRect b, int cx, int w, int h, int pad, int minY, int maxY)
    {
        if (!b.IsValid) return;
        if (cx >= b.Right + pad || cx + w <= b.X - pad) return;
        var lo = b.Y - pad - h + 1;
        var hi = b.Bottom + pad - 1;
        if (hi < minY || lo > maxY) return;
        list.Add((Math.Max(minY, lo), Math.Min(maxY, hi)));
    }

    private static long ScoreCandidate(int cx, int cy, int w, int h, bool scootRight, int screenW, int preferredX, int prefY, HudRect centerBox)
    {
        var midX = cx + w / 2;
        var oppositeHalf = scootRight ? midX >= screenW / 2 : midX <= screenW / 2;
        long penalty = oppositeHalf ? 0L : screenW;
        if (new HudRect(cx, cy, w, h).Intersects(centerBox)) penalty += screenW / 2L;
        return penalty + Math.Abs(cx - preferredX) + Math.Abs(cy - prefY);
    }

    private static void EvaluateCandidate(
        int cx, int cy, int w, int h, bool scootRight, int screenW, int preferredX, int prefY, HudRect centerBox,
        ref bool found, ref int bestX, ref int bestY, ref long bestScore)
    {
        var score = ScoreCandidate(cx, cy, w, h, scootRight, screenW, preferredX, prefY, centerBox);
        if (!found || score < bestScore)
        {
            found = true;
            bestScore = score;
            bestX = cx;
            bestY = cy;
        }
    }
}

public sealed class HudScootTracker
{
    private readonly record struct TrackedEntry(
        ushort Id,
        string Name,
        short OrigX,
        short OrigY,
        short ScootedX,
        short ScootedY,
        int Width,
        int Height);

    private readonly record struct Candidate(HudAddonSnapshot Snapshot, HudRect Natural);

    private readonly Dictionary<ushort, TrackedEntry> tracked = new();
    private readonly List<(ushort Id, HudRect Rect)> cachedObstacles = new();
    private readonly HashSet<ushort> seenIds = new();
    private readonly List<ushort> staleIds = new();
    private readonly List<Candidate> candidates = new();
    private readonly List<HudRect> obstacleRects = new();
    private readonly List<HudRect> tempObstacles = new();

    public int ActiveCount => tracked.Count;
    public int ObstacleCount => cachedObstacles.Count;
    public int TotalScoots { get; private set; }
    public int TotalRestores { get; private set; }

    public bool IsTracked(ushort id) => tracked.ContainsKey(id);

    public void Update(
        bool active,
        HudRect chatRect,
        int screenW,
        int screenH,
        IReadOnlyList<HudAddonSnapshot> addons,
        List<HudMoveCommand> commands,
        bool scootHud = true,
        bool scootTooltips = true,
        IReadOnlyList<HudRect>? extraObstacles = null)
    {
        commands.Clear();
        if (!active || (!scootHud && !scootTooltips) || !chatRect.IsValid || screenW <= 0 || screenH <= 0)
        {
            for (var i = 0; i < addons.Count; i++)
            {
                var a = addons[i];
                if (tracked.TryGetValue(a.Id, out var prev)
                    && string.Equals(prev.Name, a.Name, StringComparison.Ordinal)
                    && a.X == prev.ScootedX && a.Y == prev.ScootedY)
                {
                    commands.Add(new HudMoveCommand(a.Id, a.Name, prev.OrigX, prev.OrigY, true));
                    TotalRestores++;
                }
            }
            tracked.Clear();
            cachedObstacles.Clear();
            return;
        }

        seenIds.Clear();
        candidates.Clear();
        obstacleRects.Clear();
        cachedObstacles.Clear();
        if (extraObstacles != null)
        {
            for (var i = 0; i < extraObstacles.Count; i++)
            {
                var er = extraObstacles[i];
                if (!er.IsValid) continue;
                cachedObstacles.Add((0, er));
                obstacleRects.Add(er);
            }
        }

        var itemDetailIdx = -1;
        var itemDetailCompareIdx = -1;
        for (var i = 0; i < addons.Count; i++)
        {
            var a = addons[i];
            seenIds.Add(a.Id);
            if (!a.Visible) continue;
            if (string.Equals(a.Name, "ItemDetail", StringComparison.Ordinal)) itemDetailIdx = i;
            else if (string.Equals(a.Name, "ItemDetailCompare", StringComparison.Ordinal)) itemDetailCompareIdx = i;
        }

        // Drop tracked entries whose addon disappeared or changed name.
        if (tracked.Count > 0)
        {
            staleIds.Clear();
            foreach (var kv in tracked)
                if (!seenIds.Contains(kv.Key)) staleIds.Add(kv.Key);
            for (var i = 0; i < staleIds.Count; i++) tracked.Remove(staleIds[i]);
        }

        // First determine if ItemDetail is eligible and should scoot so paired ItemDetailCompare follows.
        var scootItemDetailCompareWithDetail = false;
        if (scootTooltips && itemDetailIdx >= 0 && itemDetailCompareIdx >= 0)
        {
            var detail = addons[itemDetailIdx];
            var (dnx, dny, _, _) = ResolveNatural(detail);
            var detailNatural = new HudRect(dnx, dny, detail.Width, detail.Height);
            if (HudScootPolicy.IsEligible(detail, screenW, screenH) && HudScootPolicy.ShouldScoot(detail, detailNatural, chatRect))
                scootItemDetailCompareWithDetail = true;
        }

        for (var i = 0; i < addons.Count; i++)
        {
            var a = addons[i];
            var hasPrev = tracked.TryGetValue(a.Id, out var prev);
            if (hasPrev && !string.Equals(prev.Name, a.Name, StringComparison.Ordinal))
            {
                tracked.Remove(a.Id);
                hasPrev = false;
            }

            var (nx, ny, displacedByUs, _) = ResolveNatural(a);
            if (!a.Visible)
            {
                if (hasPrev)
                {
                    if (displacedByUs)
                    {
                        commands.Add(new HudMoveCommand(a.Id, a.Name, prev.OrigX, prev.OrigY, true));
                        TotalRestores++;
                    }
                    tracked.Remove(a.Id);
                }
                continue;
            }

            var naturalRect = new HudRect(nx, ny, a.Width, a.Height);
            var eligible = HudScootPolicy.IsEligible(a, screenW, screenH);
            var inScope = eligible && AllowedByScope(a.Name, scootHud, scootTooltips);
            var wantsScoot = inScope && (HudScootPolicy.ShouldScoot(a, naturalRect, chatRect)
                || (scootItemDetailCompareWithDetail && i == itemDetailCompareIdx));

            if (!wantsScoot)
            {
                if (hasPrev)
                {
                    if (displacedByUs)
                    {
                        commands.Add(new HudMoveCommand(a.Id, a.Name, prev.OrigX, prev.OrigY, true));
                        TotalRestores++;
                    }
                    tracked.Remove(a.Id);
                }
                if (HudScootPolicy.IsObstacle(a, screenW, screenH))
                {
                    cachedObstacles.Add((a.Id, naturalRect));
                    obstacleRects.Add(naturalRect);
                }
                continue;
            }

            candidates.Add(new Candidate(a, naturalRect));
        }

        if (candidates.Count == 0) return;

        var fromBottom = chatRect.CenterY >= screenH / 2;
        candidates.Sort((ca, cb) =>
        {
            var pa = CandidatePriority(ca.Snapshot.Name);
            var pb = CandidatePriority(cb.Snapshot.Name);
            if (pa != pb) return pa.CompareTo(pb);
            var cmp = fromBottom
                ? cb.Natural.Bottom.CompareTo(ca.Natural.Bottom)
                : ca.Natural.Y.CompareTo(cb.Natural.Y);
            return cmp != 0 ? cmp : ca.Snapshot.Id.CompareTo(cb.Snapshot.Id);
        });

        int? itemDetailDeltaY = null;
        for (var i = 0; i < candidates.Count; i++)
        {
            var (a, natural) = candidates[i];
            var hasPrev = tracked.TryGetValue(a.Id, out var prev);
            var displacedByUs = hasPrev && string.Equals(prev.Name, a.Name, StringComparison.Ordinal)
                && a.X == prev.ScootedX && a.Y == prev.ScootedY;

            int? prefY = string.Equals(a.Name, "ItemDetailCompare", StringComparison.Ordinal) && itemDetailDeltaY.HasValue
                ? natural.Y + itemDetailDeltaY.Value
                : null;

            var target = HudScootPolicy.ComputeTarget(natural, chatRect, screenW, screenH, obstacleRects, prefY);
            if (!target.HasValue)
            {
                if (hasPrev)
                {
                    if (displacedByUs)
                    {
                        commands.Add(new HudMoveCommand(a.Id, a.Name, prev.OrigX, prev.OrigY, true));
                        TotalRestores++;
                    }
                    tracked.Remove(a.Id);
                }
                cachedObstacles.Add((a.Id, natural));
                obstacleRects.Add(natural);
                continue;
            }

            var (tx, ty) = target.Value;
            if (string.Equals(a.Name, "ItemDetail", StringComparison.Ordinal))
                itemDetailDeltaY = ty - natural.Y;

            if (!hasPrev) TotalScoots++;
            tracked[a.Id] = new TrackedEntry(a.Id, a.Name, (short)natural.X, (short)natural.Y, tx, ty, a.Width, a.Height);
            var placed = new HudRect(tx, ty, a.Width, a.Height);
            cachedObstacles.Add((a.Id, placed));
            obstacleRects.Add(placed);

            if (a.X != tx || a.Y != ty)
                commands.Add(new HudMoveCommand(a.Id, a.Name, tx, ty, false));
        }
    }

    public HudMoveCommand? UpdateSingleDynamic(
        bool active,
        HudRect chatRect,
        int screenW,
        int screenH,
        in HudAddonSnapshot a,
        bool scootHud = true,
        bool scootTooltips = true)
    {
        if (!active || (!scootHud && !scootTooltips) || !chatRect.IsValid || screenW <= 0 || screenH <= 0) return null;

        var hasPrev = tracked.TryGetValue(a.Id, out var prev);
        if (hasPrev && !string.Equals(prev.Name, a.Name, StringComparison.Ordinal))
        {
            tracked.Remove(a.Id);
            RemoveCachedObstacle(a.Id);
            hasPrev = false;
        }

        var (nx, ny, displacedByUs, _) = ResolveNatural(a);
        if (!a.Visible)
        {
            if (hasPrev)
            {
                tracked.Remove(a.Id);
                RemoveCachedObstacle(a.Id);
                if (displacedByUs)
                {
                    TotalRestores++;
                    return new HudMoveCommand(a.Id, a.Name, prev.OrigX, prev.OrigY, true);
                }
            }
            return null;
        }

        if (!HudScootPolicy.IsEligible(a, screenW, screenH))
        {
            if (HudScootPolicy.IsObstacle(a, screenW, screenH)) UpsertCachedObstacle(a.Id, new HudRect(nx, ny, a.Width, a.Height));
            else RemoveCachedObstacle(a.Id);
            return null;
        }

        var natural = new HudRect(nx, ny, a.Width, a.Height);
        if (!AllowedByScope(a.Name, scootHud, scootTooltips))
        {
            if (hasPrev)
            {
                tracked.Remove(a.Id);
                if (HudScootPolicy.IsObstacle(a, screenW, screenH)) UpsertCachedObstacle(a.Id, natural);
                else RemoveCachedObstacle(a.Id);
                if (displacedByUs)
                {
                    TotalRestores++;
                    return new HudMoveCommand(a.Id, a.Name, prev.OrigX, prev.OrigY, true);
                }
            }
            else if (HudScootPolicy.IsObstacle(a, screenW, screenH))
            {
                UpsertCachedObstacle(a.Id, natural);
            }
            return null;
        }

        TrackedEntry detailEntry = default;
        var pairScoot = string.Equals(a.Name, "ItemDetailCompare", StringComparison.Ordinal)
            && TryGetTrackedByName("ItemDetail", out detailEntry);

        if (!pairScoot && !HudScootPolicy.ShouldScoot(a, natural, chatRect))
        {
            if (hasPrev)
            {
                tracked.Remove(a.Id);
                if (HudScootPolicy.IsObstacle(a, screenW, screenH)) UpsertCachedObstacle(a.Id, natural);
                else RemoveCachedObstacle(a.Id);
                if (displacedByUs)
                {
                    TotalRestores++;
                    return new HudMoveCommand(a.Id, a.Name, prev.OrigX, prev.OrigY, true);
                }
            }
            else if (HudScootPolicy.IsObstacle(a, screenW, screenH))
            {
                UpsertCachedObstacle(a.Id, natural);
            }
            return null;
        }

        tempObstacles.Clear();
        for (var i = 0; i < cachedObstacles.Count; i++)
            if (cachedObstacles[i].Id != a.Id) tempObstacles.Add(cachedObstacles[i].Rect);

        int? prefY = pairScoot ? natural.Y + (detailEntry.ScootedY - detailEntry.OrigY) : null;
        var target = HudScootPolicy.ComputeTarget(natural, chatRect, screenW, screenH, tempObstacles, prefY);
        if (!target.HasValue) return null;

        var (tx, ty) = target.Value;
        if (!hasPrev) TotalScoots++;
        tracked[a.Id] = new TrackedEntry(a.Id, a.Name, (short)nx, (short)ny, tx, ty, a.Width, a.Height);
        UpsertCachedObstacle(a.Id, new HudRect(tx, ty, a.Width, a.Height));

        return a.X != tx || a.Y != ty ? new HudMoveCommand(a.Id, a.Name, tx, ty, false) : null;
    }

    public void BuildRestoreAll(
        IReadOnlyList<(ushort Id, string Name, int X, int Y)> live,
        List<HudMoveCommand> commands)
    {
        commands.Clear();
        for (var i = 0; i < live.Count; i++)
        {
            var item = live[i];
            if (tracked.TryGetValue(item.Id, out var prev)
                && string.Equals(prev.Name, item.Name, StringComparison.Ordinal)
                && item.X == prev.ScootedX && item.Y == prev.ScootedY)
            {
                commands.Add(new HudMoveCommand(item.Id, item.Name, prev.OrigX, prev.OrigY, true));
                TotalRestores++;
            }
        }
        tracked.Clear();
        cachedObstacles.Clear();
    }

    private (int NatX, int NatY, bool DisplacedByUs, bool WasTracked) ResolveNatural(in HudAddonSnapshot a)
    {
        if (tracked.TryGetValue(a.Id, out var prev) && string.Equals(prev.Name, a.Name, StringComparison.Ordinal))
        {
            if (a.X == prev.ScootedX && a.Y == prev.ScootedY)
                return (prev.OrigX, prev.OrigY, true, true);
            return (a.X, a.Y, false, true);
        }
        return (a.X, a.Y, false, false);
    }

    private bool TryGetTrackedByName(string name, out TrackedEntry entry)
    {
        foreach (var kv in tracked)
        {
            if (string.Equals(kv.Value.Name, name, StringComparison.Ordinal))
            {
                entry = kv.Value;
                return true;
            }
        }
        entry = default;
        return false;
    }

    private void UpsertCachedObstacle(ushort id, HudRect rect)
    {
        for (var i = 0; i < cachedObstacles.Count; i++)
        {
            if (cachedObstacles[i].Id == id)
            {
                cachedObstacles[i] = (id, rect);
                return;
            }
        }
        cachedObstacles.Add((id, rect));
    }

    private void RemoveCachedObstacle(ushort id)
    {
        for (var i = 0; i < cachedObstacles.Count; i++)
        {
            if (cachedObstacles[i].Id == id)
            {
                cachedObstacles.RemoveAt(i);
                return;
            }
        }
    }

    private static bool AllowedByScope(string name, bool scootHud, bool scootTooltips) =>
        HudScootPolicy.IsTooltip(name) ? scootTooltips : scootHud;

    private static int CandidatePriority(string name) => name switch
    {
        "ItemDetail" => 0,
        "ItemDetailCompare" => 1,
        _ => 2,
    };
}
