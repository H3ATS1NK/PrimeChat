using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

public class HudScootTests
{
    private const int ScreenW = 1920;
    private const int ScreenH = 1080;

    private static HudAddonSnapshot Addon(
        ushort id, string name, int x, int y, int w = 220, int h = 90,
        bool visible = true, bool framed = false, bool hudInit = true) =>
        new(id, name, visible, framed, hudInit, x, y, w, h);

    private static List<HudMoveCommand> ApplyAndStep(
        HudScootTracker tracker,
        bool active,
        HudRect chat,
        HudAddonSnapshot[] addons)
    {
        var cmds = new List<HudMoveCommand>();
        tracker.Update(active, chat, ScreenW, ScreenH, addons, cmds);
        foreach (var cmd in cmds)
        {
            for (var i = 0; i < addons.Length; i++)
            {
                if (addons[i].Id == cmd.Id)
                    addons[i] = addons[i] with { X = cmd.X, Y = cmd.Y };
            }
        }
        return cmds;
    }

    [Fact]
    public void Setting_DefaultsOff_MigratesOffOnce_AndRoundTripsOn()
    {
        Assert.False(new ChatSettings().ScootHudUnderChat);

        var oldConfig = JsonConvert.DeserializeObject<ChatSettings>("{\"ScootHudUnderChat\":true}")!;
        Assert.True(oldConfig.ScootHudUnderChat);
        var v = 3;
        Assert.True(ConfigMigration.Apply(ref v, oldConfig)); // 0.1.8 test builds had it on: off once
        Assert.False(oldConfig.ScootHudUnderChat);

        var enabled = new ChatSettings { ScootHudUnderChat = true }; // the player switched it back on: kept
        var json = JsonConvert.SerializeObject(enabled);
        var back = JsonConvert.DeserializeObject<ChatSettings>(json)!;
        v = ConfigMigration.CurrentVersion;
        Assert.False(ConfigMigration.Apply(ref v, back));
        Assert.True(back.ScootHudUnderChat);
    }

    [Fact]
    public void LeftToRight_ScootsCornerPopupsAndNoticesClearOfChat()
    {
        var tracker = new HudScootTracker();
        var chat = new HudRect(16, 700, 620, 360);
        var addons = new[]
        {
            Addon(1, "OperationGuide", 20, 990, 260, 48, hudInit: false),
            Addon(2, "HowToNotice", 24, 920, 240, 56, hudInit: false),
            Addon(3, "_Notification", 24, 850, 200, 52),
            Addon(4, "ItemDetail", 28, 720, 300, 120, hudInit: false),
        };

        var cmds = ApplyAndStep(tracker, true, chat, addons);
        Assert.Equal(4, cmds.Count);
        Assert.All(cmds, c => Assert.False(c.IsRestore));

        foreach (var a in addons)
        {
            var r = new HudRect(a.X, a.Y, a.Width, a.Height);
            Assert.True(a.X > 1200, $"{a.Name} should move to the right side (was X={a.X})");
            Assert.False(r.Intersects(chat), $"{a.Name} should not overlap chat");
        }

        for (var i = 0; i < addons.Length; i++)
        {
            var ri = new HudRect(addons[i].X, addons[i].Y, addons[i].Width, addons[i].Height);
            for (var j = i + 1; j < addons.Length; j++)
            {
                var rj = new HudRect(addons[j].X, addons[j].Y, addons[j].Width, addons[j].Height);
                Assert.False(ri.Intersects(rj), $"{addons[i].Name} overlaps {addons[j].Name}");
            }
        }
    }

    [Fact]
    public void RightToLeft_ScootsBottomRightHudWidgetsToLeftSide()
    {
        var tracker = new HudScootTracker();
        var chat = new HudRect(1280, 700, 620, 360);
        var addons = new[]
        {
            Addon(10, "_MainCommand", 1600, 1020, 280, 40),
            Addon(11, "_Money", 1740, 960, 140, 36),
            Addon(12, "_BagWidget", 1580, 960, 140, 36),
            Addon(13, "_Notification", 1680, 880, 200, 48),
        };

        var cmds = ApplyAndStep(tracker, true, chat, addons);
        Assert.Equal(4, cmds.Count);
        foreach (var a in addons)
        {
            Assert.True(a.X < 640, $"{a.Name} should move to the left side (was X={a.X})");
            Assert.False(new HudRect(a.X, a.Y, a.Width, a.Height).Intersects(chat));
        }

        // Preserve non-overlapping relative layout among moved widgets
        for (var i = 0; i < addons.Length; i++)
        {
            var ri = new HudRect(addons[i].X, addons[i].Y, addons[i].Width, addons[i].Height);
            for (var j = i + 1; j < addons.Length; j++)
            {
                var rj = new HudRect(addons[j].X, addons[j].Y, addons[j].Width, addons[j].Height);
                Assert.False(ri.Intersects(rj), $"{addons[i].Name} overlaps {addons[j].Name}");
            }
        }
    }

    [Fact]
    public void ObstacleAvoidance_NudgesScootedTooltipAboveExistingBottomRightWidgets()
    {
        var tracker = new HudScootTracker();
        var chat = new HudRect(16, 700, 620, 360);
        var mainCmd = Addon(10, "_MainCommand", 1610, 1020, 290, 48);
        var money = Addon(11, "_Money", 1750, 986, 150, 30);
        var bag = Addon(12, "_BagWidget", 1590, 986, 150, 30);
        var detail = Addon(13, "ItemDetail", 24, 880, 280, 180, hudInit: false);
        var addons = new[] { mainCmd, money, bag, detail };

        var cmds = ApplyAndStep(tracker, true, chat, addons);
        Assert.Single(cmds);
        Assert.Equal(detail.Id, cmds[0].Id);

        var moved = addons[3];
        var movedRect = new HudRect(moved.X, moved.Y, moved.Width, moved.Height);
        Assert.True(movedRect.Bottom <= 986, $"ItemDetail (Bottom={movedRect.Bottom}) should nudge above Y=986 widgets");
        Assert.False(movedRect.Intersects(chat));
        Assert.False(movedRect.Intersects(new HudRect(mainCmd.X, mainCmd.Y, mainCmd.Width, mainCmd.Height)));
        Assert.False(movedRect.Intersects(new HudRect(money.X, money.Y, money.Width, money.Height)));
        Assert.False(movedRect.Intersects(new HudRect(bag.X, bag.Y, bag.Width, bag.Height)));
    }

    [Fact]
    public void ZeroPingPongAcrossFrames_AndCleanRestoreOnMoveOrDeactivate()
    {
        var tracker = new HudScootTracker();
        var chat = new HudRect(16, 700, 620, 360);
        var addons = new[]
        {
            Addon(1, "_Notification", 24, 960, 220, 60),
            Addon(2, "_Money", 1760, 1020, 140, 40),
        };

        var cmds1 = ApplyAndStep(tracker, true, chat, addons);
        Assert.Single(cmds1);
        Assert.Equal(1, tracker.ActiveCount);
        var scootedX = addons[0].X;
        var scootedY = addons[0].Y;
        Assert.True(scootedX > 1200);

        // Steady state across frames: zero commands
        for (var f = 0; f < 5; f++)
        {
            var cmds = ApplyAndStep(tracker, true, chat, addons);
            Assert.Empty(cmds);
            Assert.Equal(scootedX, addons[0].X);
            Assert.Equal(scootedY, addons[0].Y);
        }

        // Chat moves away (e.g. top-center): restores to exact original (24, 960)
        var movedChat = new HudRect(650, 20, 620, 300);
        var restoreCmds = ApplyAndStep(tracker, true, movedChat, addons);
        Assert.Single(restoreCmds);
        Assert.True(restoreCmds[0].IsRestore);
        Assert.Equal(24, addons[0].X);
        Assert.Equal(960, addons[0].Y);
        Assert.Equal(0, tracker.ActiveCount);

        // Scoot again then deactivate (e.g. closing chat / /hudlayout)
        ApplyAndStep(tracker, true, chat, addons);
        Assert.Equal(1, tracker.ActiveCount);
        var deactivateCmds = ApplyAndStep(tracker, false, chat, addons);
        Assert.Single(deactivateCmds);
        Assert.True(deactivateCmds[0].IsRestore);
        Assert.Equal(24, addons[0].X);
        Assert.Equal(960, addons[0].Y);
        Assert.Equal(0, tracker.ActiveCount);
    }

    [Fact]
    public void DynamicLifecycle_ReScootsWhenGameResetsPosition_AndDropsWhenGameMovesClear()
    {
        var tracker = new HudScootTracker();
        var chat = new HudRect(16, 700, 620, 360);
        var detail = Addon(20, "ItemDetail", 20, 820, 280, 160, hudInit: false);

        var cmd1 = tracker.UpdateSingleDynamic(true, chat, ScreenW, ScreenH, detail);
        Assert.NotNull(cmd1);
        Assert.False(cmd1!.Value.IsRestore);
        Assert.True(cmd1.Value.X > 1200);
        var scootedX = cmd1.Value.X;
        var scootedY = cmd1.Value.Y;

        // Game resets ItemDetail back to (20, 820) on refresh -> immediately re-scoots same-frame
        var cmd2 = tracker.UpdateSingleDynamic(true, chat, ScreenW, ScreenH, detail);
        Assert.NotNull(cmd2);
        Assert.Equal(scootedX, cmd2!.Value.X);
        Assert.Equal(scootedY, cmd2.Value.Y);

        // Game moves ItemDetail elsewhere clear of chat -> stops tracking without overwriting game's (1400, 400)
        var elsewhere = detail with { X = 1400, Y = 400 };
        var cmd3 = tracker.UpdateSingleDynamic(true, chat, ScreenW, ScreenH, elsewhere);
        Assert.Null(cmd3);
        Assert.Equal(0, tracker.ActiveCount);
    }

    [Fact]
    public void RestoreOnHide_RestoresOriginalCoordsWhenAddonBecomesInvisible()
    {
        var tracker = new HudScootTracker();
        var chat = new HudRect(16, 700, 620, 360);
        var addons = new[] { Addon(30, "OperationGuide", 24, 980, 240, 44, hudInit: false) };

        ApplyAndStep(tracker, true, chat, addons);
        Assert.Equal(1, tracker.ActiveCount);

        addons[0] = addons[0] with { Visible = false };
        var cmds = ApplyAndStep(tracker, true, chat, addons);
        Assert.Single(cmds);
        Assert.True(cmds[0].IsRestore);
        Assert.Equal(24, addons[0].X);
        Assert.Equal(980, addons[0].Y);
        Assert.Equal(0, tracker.ActiveCount);
    }

    [Fact]
    public void PairedItemDetailAndCompare_MoveTogetherSideBySide()
    {
        var tracker = new HudScootTracker();
        var chat = new HudRect(16, 700, 620, 360);
        var addons = new[]
        {
            Addon(10, "_MainCommand", 1600, 1020, 300, 48),
            Addon(40, "ItemDetail", 24, 880, 300, 160, hudInit: false),
            // Sits mostly to the right of ItemDetail and outside/barely touching chat
            Addon(41, "ItemDetailCompare", 640, 880, 300, 160, hudInit: false),
        };

        var cmds = ApplyAndStep(tracker, true, chat, addons);
        Assert.Equal(2, cmds.Count);

        var detailRect = new HudRect(addons[1].X, addons[1].Y, addons[1].Width, addons[1].Height);
        var compareRect = new HudRect(addons[2].X, addons[2].Y, addons[2].Width, addons[2].Height);
        Assert.Equal(detailRect.Y, compareRect.Y);
        Assert.False(detailRect.Intersects(compareRect));
        Assert.False(detailRect.Intersects(chat));
        Assert.False(compareRect.Intersects(chat));
    }

    [Fact]
    public void DenylistAndFramedWindows_AreNeverScooted()
    {
        var tracker = new HudScootTracker();
        var chat = new HudRect(16, 700, 620, 360);
        var addons = new[]
        {
            Addon(50, "NamePlate", 20, 750, 200, 80, hudInit: false),
            Addon(51, "FlyText", 20, 750, 200, 80, hudInit: false),
            Addon(52, "_Exp", 20, 1040, 800, 20),
            Addon(53, "_ActionBar", 20, 960, 400, 60),
            Addon(54, "ChatLog", 20, 720, 480, 300),
            Addon(55, "HudLayoutWindow", 20, 720, 300, 200, hudInit: false),
            Addon(56, "ContextMenu", 20, 750, 180, 220, hudInit: false),
            Addon(57, "Talk", 20, 750, 400, 160, hudInit: false),
            Addon(58, "Inventory", 20, 720, 400, 320, framed: true, hudInit: true),
            Addon(59, "Character", 20, 720, 400, 320, framed: true, hudInit: true),
        };

        var cmds = ApplyAndStep(tracker, true, chat, addons);
        Assert.Empty(cmds);
        Assert.Equal(0, tracker.ActiveCount);
    }

    [Fact]
    public void FramedTooltipAddons_AreEligibleAndScoot_WhileFramedPanelsStayPut()
    {
        // In game, itemdetail.uld / actiondetail.uld / itemdetailcompare.uld carry a WindowComponent (WindowNode != null).
        var chat = new HudRect(16, 700, 620, 360);
        var item = Addon(60, "ItemDetail", 40, 740, 340, 260, framed: true, hudInit: false);
        var compare = Addon(61, "ItemDetailCompare", 390, 740, 340, 260, framed: true, hudInit: false);
        var action = Addon(62, "ActionDetail", 50, 780, 320, 180, framed: true, hudInit: false);
        var inventory = Addon(63, "Inventory", 40, 740, 400, 320, framed: true, hudInit: true);

        Assert.True(HudScootPolicy.IsEligible(item, ScreenW, ScreenH));
        Assert.True(HudScootPolicy.IsEligible(compare, ScreenW, ScreenH));
        Assert.True(HudScootPolicy.IsEligible(action, ScreenW, ScreenH));
        Assert.False(HudScootPolicy.IsEligible(inventory, ScreenW, ScreenH));

        var tracker = new HudScootTracker();
        var addons = new[] { item, action, inventory };
        var cmds = ApplyAndStep(tracker, true, chat, addons);

        Assert.Equal(2, cmds.Count);
        Assert.True(addons[0].X > 1200, $"ItemDetail should scoot right (X={addons[0].X})");
        Assert.True(addons[1].X > 1200, $"ActionDetail should scoot right (X={addons[1].X})");
        Assert.Equal(40, addons[2].X); // Inventory stays untouched
    }

    [Fact]
    public void TooltipsSetting_DefaultsOn_RoundTripsOff_AndOldJsonDefaultsOn()
    {
        Assert.True(new ChatSettings().ScootTooltipsUnderChat);

        var oldConfig = JsonConvert.DeserializeObject<ChatSettings>("{\"HideNativeChat\":true}")!;
        Assert.True(oldConfig.ScootTooltipsUnderChat);

        var disabled = new ChatSettings { ScootTooltipsUnderChat = false };
        var back = JsonConvert.DeserializeObject<ChatSettings>(JsonConvert.SerializeObject(disabled))!;
        Assert.False(back.ScootTooltipsUnderChat);
    }

    [Fact]
    public void TooltipsOnlyScope_ScootsTooltipsAroundHudWidgets_AndRestoresWhenDisabled()
    {
        var tracker = new HudScootTracker();
        var chat = new HudRect(16, 700, 620, 360);
        var mainCmd = Addon(70, "_MainCommand", 1610, 1020, 290, 48);
        var notify = Addon(71, "_Notification", 24, 960, 220, 60); // overlapping chat, not a tooltip
        var detail = Addon(72, "ItemDetail", 24, 880, 280, 180, framed: true, hudInit: false);
        var skill = Addon(73, "ActionDetail", 40, 720, 280, 140, framed: true, hudInit: false);
        var addons = new[] { mainCmd, notify, detail, skill };

        var cmds = new List<HudMoveCommand>();
        tracker.Update(true, chat, ScreenW, ScreenH, addons, cmds, scootHud: false, scootTooltips: true);
        foreach (var cmd in cmds)
            for (var i = 0; i < addons.Length; i++)
                if (addons[i].Id == cmd.Id) addons[i] = addons[i] with { X = cmd.X, Y = cmd.Y };

        Assert.Equal(2, cmds.Count);
        Assert.Equal(24, addons[1].X); // _Notification stayed put because scootHud=false
        Assert.True(addons[2].X > 1200);
        Assert.True(addons[3].X > 1200);

        var detailRect = new HudRect(addons[2].X, addons[2].Y, addons[2].Width, addons[2].Height);
        var cmdRect = new HudRect(mainCmd.X, mainCmd.Y, mainCmd.Width, mainCmd.Height);
        Assert.False(detailRect.Intersects(cmdRect)); // still avoided _MainCommand obstacle

        // Turning scootTooltips off restores moved tooltips cleanly
        cmds.Clear();
        tracker.Update(true, chat, ScreenW, ScreenH, addons, cmds, scootHud: false, scootTooltips: false);
        Assert.Equal(2, cmds.Count);
        Assert.All(cmds, c => Assert.True(c.IsRestore));
    }

    [Fact]
    public void IsObstacle_DetectsAllHudAndOpenWindows_IgnoresSelfAndOverlays()
    {
        foreach (var name in new[] { "_ActionBar", "_ActionBar01", "_NaviMap", "_ToDoList", "_PartyList", "_TargetInfo", "_Exp" })
            Assert.True(HudScootPolicy.IsObstacle(Addon(1, name, 100, 100, 220, 180, hudInit: true), ScreenW, ScreenH), name);

        foreach (var name in new[] { "Inventory", "Character" })
            Assert.True(HudScootPolicy.IsObstacle(Addon(2, name, 900, 200, 420, 500, framed: true, hudInit: true), ScreenW, ScreenH), name);

        foreach (var name in new[] { "NamePlate", "FlyText", "ChatLog", "ItemDetail", "ActionDetail", "Tooltip" })
            Assert.False(HudScootPolicy.IsObstacle(Addon(3, name, 100, 100, 240, 140), ScreenW, ScreenH), name);

        // Fullscreen transparent overlays must never count as obstacles.
        Assert.False(HudScootPolicy.IsObstacle(Addon(4, "_SomeFullOverlay", 0, 0, ScreenW, ScreenH), ScreenW, ScreenH));
    }

    [Fact]
    public void Solver2D_FindsInwardUnoccupiedSpace_WhenRightColumnIsPackedWithHud()
    {
        var tracker = new HudScootTracker();
        var chat = new HudRect(16, 700, 620, 360);
        // Pack the entire far-right edge from top to bottom.
        var navi = Addon(80, "_NaviMap", 1620, 12, 290, 240);
        var todo = Addon(81, "_ToDoList", 1620, 260, 290, 360);
        var bar4 = Addon(82, "_ActionBar04", 1620, 628, 290, 340);
        var mainCmd = Addon(83, "_MainCommand", 1600, 1020, 310, 48);
        var money = Addon(84, "_Money", 1750, 976, 160, 36);
        var bag = Addon(85, "_BagWidget", 1590, 976, 150, 36);
        var detail = Addon(86, "ItemDetail", 24, 720, 320, 260, framed: true, hudInit: false);
        var skill = Addon(87, "ActionDetail", 40, 740, 300, 180, framed: true, hudInit: false);
        var addons = new[] { navi, todo, bar4, mainCmd, money, bag, detail, skill };

        var cmds = new List<HudMoveCommand>();
        tracker.Update(true, chat, ScreenW, ScreenH, addons, cmds, scootHud: false, scootTooltips: true);
        foreach (var cmd in cmds)
            for (var i = 0; i < addons.Length; i++)
                if (addons[i].Id == cmd.Id) addons[i] = addons[i] with { X = cmd.X, Y = cmd.Y };

        Assert.Equal(2, cmds.Count);
        var detR = new HudRect(addons[6].X, addons[6].Y, addons[6].Width, addons[6].Height);
        var sklR = new HudRect(addons[7].X, addons[7].Y, addons[7].Width, addons[7].Height);

        Assert.True(detR.X >= chat.Right + HudScootPolicy.Gap);
        Assert.False(detR.Intersects(chat));
        Assert.False(sklR.Intersects(chat));
        Assert.False(detR.Intersects(sklR));
        for (var i = 0; i < 6; i++)
        {
            var obsR = new HudRect(addons[i].X, addons[i].Y, addons[i].Width, addons[i].Height);
            Assert.False(detR.Intersects(obsR), $"ItemDetail overlaps {addons[i].Name}");
            Assert.False(sklR.Intersects(obsR), $"ActionDetail overlaps {addons[i].Name}");
        }
    }

    [Fact]
    public void Solver2D_AvoidsOpenInventoryAndExtraChatWindows()
    {
        var tracker = new HudScootTracker();
        var chat = new HudRect(16, 700, 620, 360);
        var inv = Addon(90, "Inventory", 1420, 200, 460, 560, framed: true, hudInit: true);
        var mainCmd = Addon(91, "_MainCommand", 1600, 1020, 310, 48);
        var detail = Addon(92, "ItemDetail", 40, 720, 320, 280, framed: true, hudInit: false);
        var extraChat = new HudRect(1080, 620, 330, 420);
        var addons = new[] { inv, mainCmd, detail };

        var cmds = new List<HudMoveCommand>();
        tracker.Update(true, chat, ScreenW, ScreenH, addons, cmds, scootHud: false, scootTooltips: true,
            extraObstacles: new[] { extraChat });
        foreach (var cmd in cmds)
            for (var i = 0; i < addons.Length; i++)
                if (addons[i].Id == cmd.Id) addons[i] = addons[i] with { X = cmd.X, Y = cmd.Y };

        Assert.Single(cmds);
        var detR = new HudRect(addons[2].X, addons[2].Y, addons[2].Width, addons[2].Height);
        Assert.False(detR.Intersects(chat));
        Assert.False(detR.Intersects(extraChat));
        Assert.False(detR.Intersects(new HudRect(inv.X, inv.Y, inv.Width, inv.Height)));
        Assert.False(detR.Intersects(new HudRect(mainCmd.X, mainCmd.Y, mainCmd.Width, mainCmd.Height)));
    }
}

public class TooltipAndTitleScreenTests
{
    private static string Src(string rel)
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir, "PrimeChat.csproj"))) dir = System.IO.Path.GetDirectoryName(dir);
        return System.IO.File.ReadAllText(System.IO.Path.Combine(dir!, rel));
    }

    [Fact]
    public void TextTooltip_IsEligibleAndMirroredAwayFromChat()
    {
        var tip = new HudAddonSnapshot(7, "Tooltip", true, false, false, 120, 700, 260, 80);
        Assert.True(HudScootPolicy.IsEligible(tip, 1920, 1080));
        var chat = new HudRect(20, 600, 520, 300);
        Assert.True(HudScootPolicy.ShouldScoot(tip, new HudRect(120, 700, 260, 80), chat));
        var t = HudScootPolicy.ComputeTarget(new HudRect(120, 700, 260, 80), chat, 1920, 1080, Array.Empty<HudRect>());
        Assert.NotNull(t);
        Assert.True(t!.Value.X >= chat.Right + HudScootPolicy.Gap); // on the other side, fully on screen
        Assert.InRange((int)t.Value.Y, 8, 1080 - 8 - 80);
    }

    [Fact]
    public void TextTooltip_NotOverlapping_IsLeftAlone()
    {
        var tip = new HudAddonSnapshot(7, "Tooltip", true, false, false, 1200, 300, 260, 80);
        Assert.False(HudScootPolicy.ShouldScoot(tip, new HudRect(1200, 300, 260, 80), new HudRect(20, 600, 520, 300)));
    }

    [Fact]
    public void ChatWindow_IsNotDrawnWhileLoggedOut_AndSettingsStaysReachable()
    {
        Assert.Contains("DrawConditions() => ui.Host.IsLoggedIn", Src("UI/ChatWindow.cs"));
        var plugin = Src("Plugin.cs");
        Assert.Contains("if (!Host.IsLoggedIn) return;", plugin);
        Assert.DoesNotContain("DrawConditions", Src("UI/SettingsWindow.cs"));
    }
}
