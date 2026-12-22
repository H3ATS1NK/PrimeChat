// 2026-12-06: the desktop window (an OS window inside the plugin).
using System.Text.RegularExpressions;
using PrimeChat.Core;
using Xunit;

namespace PrimeChat.Tests;

public class DesktopWindowTests
{
    [Fact]
    public void OneLineAtATime_ASecondEnterIsRefusedNotQueued()
    {
        var q = new DesktopSendQueue();
        Assert.True(q.TryQueue(SendChannel.FreeCompany, null, "hello", 100, out var id));
        Assert.False(q.TryQueue(SendChannel.FreeCompany, null, "hello", 120, out _));
        Assert.True(q.Busy);
        var sent = new List<DesktopSend>();
        Assert.True(q.Drain(s => { sent.Add(s); return (true, ""); }));
        Assert.Single(sent);
        Assert.Equal("hello", sent[0].Text);
        Assert.Equal(SendChannel.FreeCompany, sent[0].Channel);
        Assert.False(q.Busy);
        Assert.True(q.TryTakeResult(out var rid, out var ok, out _));
        Assert.Equal(id, rid);
        Assert.True(ok);
        Assert.False(q.Drain(_ => throw new Xunit.Sdk.XunitException("nothing waiting: never called")));
    }

    [Fact]
    public void ClosingDropsTheWaitingLine_ItIsNeverSentLater()
    {
        var q = new DesktopSendQueue();
        q.TryQueue(SendChannel.Say, null, "late", 0, out _);
        q.Clear();
        Assert.False(q.Drain(_ => throw new Xunit.Sdk.XunitException("dropped line was sent")));
    }

    [Fact]
    public void AFailingSendReportsNotSent()
    {
        var q = new DesktopSendQueue();
        q.TryQueue(SendChannel.Say, null, "x", 0, out _);
        q.Drain(_ => throw new InvalidOperationException());
        Assert.True(q.TryTakeResult(out _, out var ok, out var msg));
        Assert.False(ok);
        Assert.Contains("not sent", msg);
        Assert.False(q.Busy);
    }

    [Fact]
    public void InFlight_NoResultUntilTheGameTookIt_AndNeverHandedOverTwice()
    {
        var q = new DesktopSendQueue();
        q.TryQueue(SendChannel.Say, null, "x", 0, out var id);
        var calls = 0;
        Assert.True(q.Drain(_ => { calls++; return null; }));   // queued for the game: in flight
        Assert.False(q.TryTakeResult(out _, out _, out _));      // no "Sent." yet
        Assert.False(q.Drain(_ => { calls++; return null; }));  // never handed over again
        Assert.Equal(1, calls);
        Assert.True(q.Busy);
        Assert.False(q.TryQueue(SendChannel.Say, null, "y", 0, out _)); // still one line at a time
        q.Complete(id, false, "Not sent (you logged out).");    // dropped on logout: the truth, not "Sent."
        Assert.True(q.TryTakeResult(out var rid, out var ok, out var msg));
        Assert.Equal(id, rid);
        Assert.False(ok);
        Assert.Contains("logged out", msg);
        Assert.False(q.Busy);
    }

    [Fact]
    public void InFlight_ClosedMeanwhile_TheLateResultIsIgnored()
    {
        var q = new DesktopSendQueue();
        q.TryQueue(SendChannel.Say, null, "x", 0, out var id);
        q.Drain(_ => null);
        q.Clear();
        q.Complete(id, true, "");
        Assert.False(q.TryTakeResult(out _, out _, out _));
        Assert.True(q.TryQueue(SendChannel.Say, null, "y", 0, out var next));
        q.Complete(id, true, "");                                // an old id never finishes the new line
        Assert.True(q.Busy);
        Assert.True(q.Drain(s => { Assert.Equal(next, s.Id); return (true, ""); }));
    }

    [Fact]
    public void Japanese_AtTheByteLimit_IsAccepted_NotCutByALetterLimit()
    {
        // the window's box allows far more letters than the game's 500 bytes; the companion checks then pass legal text
        var prefix = System.Text.Encoding.UTF8.GetByteCount(SendChannels.Prefix(SendChannel.FreeCompany) + " ");
        var text = new string('あ', (OutgoingBuilder.MaxBytes - prefix) / 3);
        var req = new CompanionClientMessage(CompanionClientKind.Send, Channel: SendChannel.FreeCompany, Text: text);
        var v = CompanionInput.Prepare(req, loggedIn: true, receivedAtMs: 0, nowMs: 0, null, "Lamia");
        Assert.True(v.Ok, v.Message);
        var over = new CompanionClientMessage(CompanionClientKind.Send, Channel: SendChannel.FreeCompany, Text: text + "あ");
        Assert.False(CompanionInput.Prepare(over, loggedIn: true, 0, 0, null, "Lamia").Ok);
    }

    [Fact]
    public void Source_FeedRedrawIsThrottled_AndSendResultIsTruthful()
    {
        var code = File.ReadAllText(Path.Combine(Root(), "Game", "DesktopWindowHost.cs"));
        Assert.Contains("now - feedShownAt >= FeedMinMs", code);
        Assert.Contains("if (r.Ok) return null;", code);
        var sender = File.ReadAllText(Path.Combine(Root(), "Game", "ChatSender.cs"));
        Assert.Contains("Tell(done, false, LoggedOutText)", sender);
        Assert.Contains("while (queue.TryDequeue(out var e)) Tell(e.Done, false, LoggedOutText);", sender);
        // the companion answers only once the game took the line or it was dropped
        var companion = File.ReadAllText(Path.Combine(Root(), "Game", "CompanionServer.cs"));
        Assert.Contains("host.Send(verdict.Line, (sent, why) => Reply(c, id, sent, sent ? \"\" : why))", companion);
    }

    [Fact]
    public void TheCompanionChecksApply_StaleIsRefused()
    {
        // the framework thread passes the queue time on: a line that waited too long is refused, never sent late
        var req = new CompanionClientMessage(CompanionClientKind.Send, Channel: SendChannel.Say, Text: "hi");
        var v = CompanionInput.Prepare(req, loggedIn: true, receivedAtMs: 0, nowMs: CompanionInput.MaxWaitMs + 1, null, "Lamia");
        Assert.False(v.Ok);
        Assert.False(CompanionInput.Prepare(req, loggedIn: false, 0, 0, null, "Lamia").Ok);
    }

    [Fact]
    public void ClearDuringDrain_TheNewLineIsKept_TheOldGetsNoResult()
    {
        var q = new DesktopSendQueue();
        q.TryQueue(SendChannel.Say, null, "old", 0, out var oldId);
        var sent = new List<string>();
        q.Drain(s => { sent.Add(s.Text); q.Clear(); q.TryQueue(SendChannel.Say, null, "new", 1, out _); return (true, ""); });
        Assert.True(q.Busy);                                  // the new line still waits
        Assert.False(q.TryTakeResult(out _, out _, out _));   // no result for the cleared one
        q.Drain(s => { sent.Add(s.Text); return (true, ""); });
        Assert.Equal(new[] { "old", "new" }, sent);
        Assert.True(q.TryTakeResult(out var id, out _, out _));
        Assert.NotEqual(oldId, id);
    }

    [Fact]
    public void IdsKeepRisingAcrossClear_SoAnOldWaitIdNeverMatches()
    {
        var q = new DesktopSendQueue();
        q.TryQueue(SendChannel.Say, null, "a", 0, out var a);
        q.Clear();
        q.TryQueue(SendChannel.Say, null, "b", 0, out var b);
        Assert.True(b > a);
        q.Clear();
        Assert.False(q.TryTakeResult(out _, out _, out _));
    }

    [Fact]
    public void ChannelFollowsTheTab()
    {
        Assert.Equal((SendChannel.FreeCompany, (string?)null), DesktopChannels.ForTab(new[] { ChatChannel.FreeCompany }, null));
        Assert.Equal((SendChannel.Tell, "Ann Lee@Lamia"), DesktopChannels.ForTab(new[] { ChatChannel.TellIncoming }, " Ann Lee@Lamia "));
        // a mixed tab: picker order, so Say before Party before Free Company
        Assert.Equal(SendChannel.Say, DesktopChannels.ForTab(new[] { ChatChannel.FreeCompany, ChatChannel.Party, ChatChannel.Say }, null)!.Value.Channel);
        Assert.Equal(SendChannel.Party, DesktopChannels.ForTab(new[] { ChatChannel.FreeCompany, ChatChannel.Party }, null)!.Value.Channel);
        // nothing to talk in: keep the current channel
        Assert.Null(DesktopChannels.ForTab(Array.Empty<ChatChannel>(), null));
        Assert.Null(DesktopChannels.ForTab(null, "  "));
    }

    [Theory]
    [InlineData("a{b}c\\", @"a\{b\}c\\")]
    [InlineData("x\ny", @"x\line y")]
    [InlineData("é", @"\u233?")]
    [InlineData("\u3042", "\\u12354?")]
    [InlineData("\ue040", "\\u-8128?")] // game icon (private use): signed 16-bit
    [InlineData("a\u0001b", "ab")]
    public void RtfEscape(string input, string expected) => Assert.Equal(expected, DesktopRtf.Escape(input));

    [Fact]
    public void Rtf_IsOneDocument_WithEveryLine()
    {
        var lines = new List<ChatMessage>
        {
            new() { Channel = ChatChannel.FreeCompany, SenderName = "Ann Lee", Time = DateTimeOffset.UnixEpoch },
            new() { Channel = ChatChannel.Say, SenderName = "", Time = DateTimeOffset.UnixEpoch },
        };
        var rtf = DesktopRtf.Build(lines, -5, 11f, showTags: true);
        Assert.StartsWith(@"{\rtf1", rtf);
        Assert.EndsWith("}", rtf);
        Assert.Equal(2, Regex.Matches(rtf, @"\\par ").Count);
        Assert.Contains("Ann Lee", rtf);
        Assert.Contains(@"\fs22", rtf);
    }

    [Fact]
    public void Rtf_FormatsTellsEmotesAndOutOfRangeFrom()
    {
        var empty = DesktopRtf.Build(Array.Empty<ChatMessage>(), 10, 11f, showTags: false);
        Assert.StartsWith(@"{\rtf1", empty);
        Assert.EndsWith("}", empty);

        var lines = new List<ChatMessage>
        {
            new() { Channel = ChatChannel.TellOutgoing, SenderName = "Ann Lee", SenderWorld = "Phoenix", Time = DateTimeOffset.UnixEpoch, Segments = new[] { Segment.Plain("hi") } },
            new() { Channel = ChatChannel.TellIncoming, SenderName = "Ann Lee", SenderWorld = "Phoenix", Time = DateTimeOffset.UnixEpoch, Segments = new[] { Segment.Plain("hey") } },
            new() { Channel = ChatChannel.GmTell, SenderName = "GM Bob", Time = DateTimeOffset.UnixEpoch, Segments = new[] { Segment.Plain("hello") } },
            new() { Channel = ChatChannel.CustomEmote, SenderName = "Ann Lee", Time = DateTimeOffset.UnixEpoch, Segments = new[] { Segment.Plain("waves.") } },
        };
        var rtf = DesktopRtf.Build(lines, 0, 11f, showTags: false);
        Assert.Contains(@"\cf2 >> Ann Lee@Phoenix: \cf5 hi\par", rtf);
        Assert.Contains(@"\cf2 Ann Lee@Phoenix >> \cf5 hey\par", rtf);
        Assert.Contains(@"\cf2 GM Bob >> \cf5 hello\par", rtf);
        Assert.Contains(@"\cf2 Ann Lee \cf3 waves.\par", rtf);
    }

    [Fact]
    public void Source_DiagNeverLogsExceptionMessages_AndReadsDesktopLazily()
    {
        var host = File.ReadAllText(Path.Combine(Root(), "Game", "DesktopWindowHost.cs"));
        Assert.DoesNotContain("ex.Message", host);
        Assert.DoesNotContain("e.Exception.Message", host);
        var diag = File.ReadAllText(Path.Combine(Root(), "Game", "HideDiag.cs"));
        Assert.Contains("h.DesktopIfCreated", diag);
        Assert.DoesNotContain("var dw = h.Desktop;", diag);
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "PrimeChat.csproj"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Fact]
    public void Source_SendsOnlyFromEnter_AndStopsWithThePlugin()
    {
        var code = Regex.Replace(File.ReadAllText(Path.Combine(Root(), "Game", "DesktopWindowHost.cs")), @"//.*?$", "", RegexOptions.Multiline);
        // the only queueing is in the Enter handler, once per press
        Assert.Single(Regex.Matches(code, @"Sends\.TryQueue\("));
        var at = code.IndexOf("Sends.TryQueue(", StringComparison.Ordinal);
        var handler = code.LastIndexOf("private void OnInputKeyDown", at, StringComparison.Ordinal);
        Assert.True(handler > 0 && at - handler < 1200, "TryQueue must sit in OnInputKeyDown");
        Assert.Contains("if (e.KeyCode != Keys.Enter) return;", code);
        Assert.Contains("if (enterDown) return;", code);
        // its own background STA thread, joined on unload; no WinForms error dialog; no Application-wide settings
        Assert.Contains("IsBackground = true", code);
        Assert.Contains("SetApartmentState(ApartmentState.STA)", code);
        Assert.Contains("Application.ThreadException += OnThreadException", code);
        Assert.Matches(new Regex(@"public void Dispose\(\)\s*\{\s*disposed = true;\s*Close\(\);[\s\S]*?\.Join\(3000\)"), code);
        Assert.DoesNotContain("SetUnhandledExceptionMode", code);
        Assert.DoesNotContain("EnableVisualStyles", code);
        Assert.DoesNotContain("SetHighDpiMode", code);
        // host side: drained on the framework thread, disposed with the host
        var host = File.ReadAllText(Path.Combine(Root(), "Game", "ChatHost.cs"));
        Assert.Contains("desktop?.Tick(this)", host);
        Assert.Contains("desktop?.Dispose()", host);
    }

    [Fact]
    public void Source_GameSendTell_OnlySwitchesTheInput_NeverSends()
    {
        var code = Regex.Replace(File.ReadAllText(Path.Combine(Root(), "Game", "InputFocus.cs")), @"//.*?$", "", RegexOptions.Multiline);
        var at = code.IndexOf("private byte OnSetContextTellTarget", StringComparison.Ordinal);
        var end = code.IndexOf("public static bool NativeChatInputActive", at, StringComparison.Ordinal);
        Assert.True(at > 0 && end > at);
        var hook = code.Substring(at, end - at);
        // the game's own call runs first and unchanged; then only the target is noted and handed to the input
        Assert.Matches(new Regex(@"r = tellHook!\.OriginalDisposeSafe\(self, playerName, worldName, worldId, accountId, contentId, reason, setChatType\);"), hook);
        // Only the delegate, the detour signature and the unchanged original call may mention this argument.
        Assert.Equal(3, Regex.Matches(code, @"\baccountId\b", RegexOptions.IgnoreCase).Count);
        Assert.Contains("if (ui == null || !nativeHidden || !s.RedirectGameChatKey) return;", hook);
        Assert.Contains("r = channelHook!.OriginalDisposeSafe(self, channel, linkshellIndex, target, setChatType);", hook);
        Assert.Contains("ui.StartTellFromGame(target);", hook);
        foreach (var bad in new[] { ".Send(", "ProcessChatBoxEntry", "File.", "Save(" })
            Assert.DoesNotContain(bad, hook);
        var host = File.ReadAllText(Path.Combine(Root(), "Game", "ChatHost.cs"));
        Assert.Contains("focus.StartTellHook();", host);
        Assert.Contains("focus.DisposeTellHook();", host);
    }

    [Fact]
    public void Source_PlayerActions_RequireClicksAndUseTheGamesMenu()
    {
        var menu = TestSource.Body(TestSource.Read("UI", "LinkInteraction.cs"), "private void PlayerItems(");
        Assert.Contains("if (ui.Host.PlayerActionsAvailable)", menu);
        foreach (var action in Enum.GetValues<PlayerAction>())
            Assert.Matches(@"if \(ImGui\.MenuItem\(""[^""]+""\)\)\s+ui\.Host\.RunPlayerAction\(PlayerAction\." + action + ",", menu);

        var host = TestSource.Read("Game", "ChatHost.cs");
        var click = TestSource.Body(host, "public void RunPlayerAction(");
        Assert.Contains("Svc.Framework.RunOnFrameworkThread", click);
        Assert.Contains("!PlayerActions.AvailableNow()", click);
        Assert.Contains("PlayerActionTarget.TryResolve", click);
        Assert.DoesNotContain("UpdateNearby(", host);
        var actions = TestSource.Read("Game", "PlayerActions.cs");
        Assert.Contains("Svc.ClientState.IsPvP", actions);
        Assert.Contains("OpenContextMenuFromTarget(", actions);
        Assert.Contains("OpenContextMenuFromPartyAddon(", actions);
        Assert.Contains("invite->InviteToParty(", actions);
        Assert.Matches(@"case PlayerAction\.Target:\s+Svc\.Targets\.Target = who;", actions);
        Assert.Single(Regex.Matches(actions, @"Svc\.Targets\.Target\s*="));
        foreach (var file in Directory.GetFiles(Path.Combine(Root(), "Game"), "*.cs"))
        {
            var code = File.ReadAllText(file);
            foreach (var forbidden in new[] { "AgentMutelist", "->AccountId", ".AccountId", "/kick ", "/blacklist add", "/friendlist add" })
                Assert.DoesNotContain(forbidden, code, StringComparison.OrdinalIgnoreCase);
            if (!file.EndsWith("PlayerActions.cs")) Assert.DoesNotContain("Svc.Targets.Target =", code);
        }
    }

    [Fact]
    public void Source_NoViewportForcing()
    {
        foreach (var f in Directory.GetFiles(Root(), "*.cs", SearchOption.AllDirectories))
        {
            if (f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || f.Contains(Path.DirectorySeparatorChar + "tests" + Path.DirectorySeparatorChar)) continue;
            var code = Regex.Replace(File.ReadAllText(f), @"//.*?$", "", RegexOptions.Multiline);
            Assert.False(Regex.IsMatch(code, @"ViewportsEnable\s*[|&]?="), Path.GetFileName(f) + " sets ViewportsEnable");
            Assert.DoesNotContain("dalamudConfig.json", code);
        }
    }

    [Fact]
    public void DesktopRtf_BuildFeed_Colours_Italics_Dividers_And_Spam()
    {
        var day1 = new DateTimeOffset(2026, 6, 1, 14, 5, 0, TimeSpan.Zero);
        var msgs = new List<ChatMessage>
        {
            new()
            {
                Id = 1,
                Time = day1,
                Channel = ChatChannel.Party,
                SenderName = "Y'shtola",
                Segments = new[]
                {
                    Segment.Plain("deal "),
                    new Segment { Text = "100", Color = 0xFF2211FF },
                    Segment.Plain("pts "),
                    new Segment { Text = "quietly", Italic = true },
                },
            },
            new()
            {
                Id = 2,
                Time = day1.AddSeconds(10),
                Channel = ChatChannel.Party,
                SenderName = "Y'shtola",
                Segments = new[] { Segment.Plain("second line") },
            },
            new()
            {
                Id = 3,
                Time = day1.AddSeconds(20),
                Channel = ChatChannel.Damage,
                Segments = new[] { Segment.Plain("You hit for 999.") },
            },
            new()
            {
                Id = 4,
                Time = day1.AddSeconds(30),
                Channel = ChatChannel.SystemMessage,
                Segments = new[] { Segment.Plain("You obtain a Potion.") },
            },
            new()
            {
                Id = 5,
                Time = day1.AddSeconds(31),
                Channel = ChatChannel.SystemMessage,
                Segments = new[] { Segment.Plain("You obtain an Antidote.") },
            },
        };

        var opts = new DisplayOptions
        {
            GroupConsecutive = true,
            GroupWindow = TimeSpan.FromMinutes(3),
            ApplySpam = true,
            FoldMinRun = 2,
            DayDividers = true,
            TimeZone = TimeZoneInfo.Utc,
            LootKeywords = new[] { "You obtain" },
            Spam = new Dictionary<SpamCategory, SpamMode>
            {
                [SpamCategory.Combat] = SpamMode.Hide,
                [SpamCategory.Loot] = SpamMode.Fold,
            },
        };

        var rows = new List<DisplayRow>();
        RowBuilder.Build(msgs, opts, 0, new HashSet<long>(), rows);

        var style = new DesktopFeedStyle
        {
            FontPt = 11f,
            ShowTags = true,
            ShowTimestamps = false,
            ColourOverrides = new Dictionary<ChatChannel, uint>
            {
                [ChatChannel.Party] = 0x33AAFFFF,
            },
        };

        var rtf = DesktopRtf.BuildFeed(msgs, rows, 0, style);
        Assert.Contains(@"\red51\green170\blue255", rtf); // per-channel party override
        Assert.Contains(@"\red255\green34\blue17", rtf);  // segment explicit colour
        Assert.Contains(@"\i quietly\i0", rtf);           // italic segment
        Assert.Contains("100", rtf);
        Assert.Contains("pts", rtf);
        Assert.DoesNotContain("100 pts", rtf);             // no stray space after digit-ending segment
        Assert.Contains(@"\li360", rtf);                   // grouped continuation indent
        Assert.Contains("--- ", rtf);                      // day divider
        Assert.Contains("2 loot messages", rtf);           // folded spam summary
        Assert.DoesNotContain("Potion", rtf);
        Assert.DoesNotContain("999", rtf);                 // hidden combat spam
        Assert.DoesNotContain("14:05", rtf);               // ShowTimestamps = false
    }

    [Fact]
    public void DesktopWindow_KeepOnScreen_ClampsOffscreenBounds()
    {
        var rect = new ScreenRect(new System.Numerics.Vector2(0, 0), new System.Numerics.Vector2(1920, 1040));
        var screens = new List<MonitorArea> { new(rect, rect) };
        var kept = PopOut.KeepOnScreen(
            new System.Numerics.Vector2(1500, 800),
            new System.Numerics.Vector2(760, 480),
            new System.Numerics.Vector2(360, 220),
            screens);
        Assert.NotNull(kept);
        var (pos, size) = kept.Value;
        Assert.InRange(pos.X, 0f, 1920f - size.X);
        Assert.InRange(pos.Y, 0f, 1040f - size.Y);
        Assert.Equal(760f, size.X);
        Assert.Equal(480f, size.Y);

        var unplugged = PopOut.KeepOnScreen(
            new System.Numerics.Vector2(-5000, -5000),
            new System.Numerics.Vector2(760, 480),
            new System.Numerics.Vector2(360, 220),
            screens);
        Assert.Null(unplugged);
    }
}
