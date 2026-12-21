// See docs/dev/DESIGN.md §6.2.
using System;
using System.Collections.Generic;
using System.Text;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Utility;
using Lumina.Excel.Sheets;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// Captures the lines the game will actually show (IChatGui.ChatMessageUnhandled, i.e. after other plugins decided),
/// converts them to Core messages and hands them to the ChatStore and the history queue.
/// Read-only: never modifies, blocks or re-sends anything. Runs on the framework thread; never throws into the game.
/// Logs carry no chat content (only the place and the exception).
/// </summary>
internal sealed class ChatCapture : IDisposable
{
    private readonly ChatHost host;
    private readonly SegmentBuilder builder = new();
    private readonly StringBuilder nameBuf = new();
    private readonly PartyRoster roster = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<uint, string> worldNames = new(); // framework thread and the name menu (draw thread)
    private static readonly byte[] LinkTerminator = SafeTerminator();
    private bool subscribed;
    private volatile GilTemplates? gilTemplates; // the gil notices in the client's language (Game/GilSheet), built once off this thread

    public ChatCapture(ChatHost host)
    {
        this.host = host;
        builder.KeepGraphicIcons = true;
    }

    public void Start()
    {
        if (subscribed) return;
        Svc.Chat.ChatMessageUnhandled += OnChat;
        if (gilTemplates == null)
        {
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var t = GilSheet.Build();
                    gilTemplates = t;
                    BridgeLog.Info("gil notices: " + t.Count + " from the LogMessage sheet");
                }
                catch (Exception ex) { BridgeLog.Warn(ex, "gil notices"); }
            });
        }
        subscribed = true;
    }

    public void Dispose()
    {
        if (!subscribed) return;
        Svc.Chat.ChatMessageUnhandled -= OnChat;
        subscribed = false;
    }

    private void OnChat(IChatMessage message)
    {
        try
        {
            var msg = Convert(message);
            if (msg == null) return;
            host.Store.Add(msg);
            host.AppendHistory(msg);
            host.OnCaptured(msg);
        }
        catch (Exception ex)
        {
            builder.Reset();
            BridgeLog.Warn(ex, "chat capture");
        }
    }

    private ChatMessage? Convert(IChatMessage m)
    {
        var channel = (ChatChannel)(ushort)m.LogKind;
        var time = m.Timestamp > 0 ? DateTimeOffset.FromUnixTimeSeconds(m.Timestamp) : DateTimeOffset.UtcNow;

        // ---- sender ----
        string name = "";
        uint worldId = 0;
        string world = "";
        string homeWorld = "";
        uint senderIconId = 0;
        uint linkWorldId = 0; // the sender's home world from the player link (0: no link or no world)
        SeString? sender = null;
        try { sender = m.Sender; } catch (Exception ex) { BridgeLog.Warn(ex, "chat capture: sender"); }
        if (sender != null)
        {
            PlayerPayload? pp = null;
            foreach (var p in sender.Payloads)
            {
                if (pp == null && p is PlayerPayload x) pp = x;
                else if (senderIconId == 0 && p is IconPayload ic && ic.Icon != BitmapFontIcon.None) senderIconId = (uint)ic.Icon;
            }
            if (pp != null)
            {
                name = CleanName(pp.PlayerName);
                (worldId, world, homeWorld) = WorldFor(pp);
                try { linkWorldId = pp.World.RowId; } catch { linkWorldId = 0; }
            }
            else
            {
                // A name without a player link (your own lines, NPCs, some system lines): no world known. Read from the game's
                // own sender: a plugin that marks names (PartyIcons puts the job's short name before yours) changes this
                // text, and Prime Chat draws its own marks (Core.PartyTags), so theirs would show twice and break the name.
                string? original = null;
                try { original = m.OriginalSender.ExtractText(); } catch (Exception ex) { BridgeLog.Warn(ex, "chat capture: original sender"); }
                name = CleanName(original ?? sender.TextValue);
                if (name.Length > 0) SendersNoLink++;
            }
        }

        var fromLocal = m.SourceKind == XivChatRelationKind.LocalPlayer
                        || channel == ChatChannel.TellOutgoing
                        || SenderWorlds.IsLocalName(name, linkWorldId, host.LocalPlayerName, host.LocalHomeWorldId);

        // ---- body ----
        builder.Reset();
        SeString? body = null;
        try { body = m.Message; } catch (Exception ex) { BridgeLog.Warn(ex, "chat capture: message"); }
        if (body != null)
        {
            foreach (var p in body.Payloads)
            {
                try { Walk(p); }
                catch (Exception ex) { BridgeLog.Warn(ex, "chat capture: payload " + p.GetType().Name); }
            }
        }
        var segments = builder.Build();
        var (job, alliance) = GroupFacts(name, worldId, channel);

        return new ChatMessage
        {
            Time = time,
            Channel = LootKinds.Classify(channel, segments, gilTemplates), // a loot notice that is gil gets its own channel
            Source = (RelationKind)(byte)m.SourceKind,
            Target = (RelationKind)(byte)m.TargetKind,
            SenderName = name,
            SenderWorldId = worldId,
            SenderWorld = world,
            SenderHomeWorld = homeWorld,
            FromLocalPlayer = fromLocal,
            SenderIconId = senderIconId,
            SenderJob = job,
            SenderAlliance = alliance,
            Segments = segments,
        };
    }

    /// <summary>The sender's job when they are in the player's party or alliance now (Core.PartyTags.JobOf), else 0, and on
    /// an alliance line their alliance group (Core.AllianceLetters.GroupOf), else 0. Read when the line arrives, so the tags
    /// show what was true then, in history too.</summary>
    private (byte Job, byte Alliance) GroupFacts(string name, uint worldId, ChatChannel channel)
    {
        if (name.Length == 0) return (0, 0);
        try
        {
            var members = roster.Read();
            var job = PartyTags.JobOf(members, name, worldId);
            var alliance = channel == ChatChannel.Alliance ? AllianceLetters.GroupOf(members, name, worldId) : (byte)0;
            return (job, alliance);
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "chat capture: party job");
            return (0, 0);
        }
    }

    /// <summary>Diagnostics: the last alliance the roster read (no names).</summary>
    internal string LastAlliance => roster.LastAlliance;

    private void Walk(Payload p)
    {
        switch (p)
        {
            case TextPayload t:
                builder.Text(t.Text ?? "");
                break;
            case AutoTranslatePayload at:
                builder.AutoTranslate(at.Text);
                break;
            case UIForegroundPayload fg:
                if (fg.IsEnabled)
                {
                    uint rgba;
                    try { rgba = fg.RGBA | 0xFF; } // force opaque: a 0 alpha would make the text invisible
                    catch
                    {
                        builder.PushChannelColor(); // not in the colour sheet: the channel colour, and the pop still matches
                        break;
                    }
                    builder.PushColor(rgba);
                }
                else builder.PopColor();
                break;
            case UIGlowPayload:
                break;
            case ItemPayload ip:
            {
                var id = ip.Kind == ItemKind.EventItem ? ip.RawItemId : ip.ItemId;
                builder.BeginLink(LinkInfo.ForItem(id, ip.IsHQ, ip.Kind == ItemKind.Collectible));
                break;
            }
            case MapLinkPayload mp:
            {
                string place = "";
                float x = 0, y = 0;
                try { place = mp.PlaceName ?? ""; } catch { /* sheet row missing */ }
                try { x = mp.XCoord; y = mp.YCoord; } catch { }
                builder.BeginLink(new LinkInfo
                {
                    Kind = LinkKind.Map,
                    TerritoryId = mp.TerritoryType.RowId,
                    MapId = mp.Map.RowId,
                    RawX = mp.RawX,
                    RawY = mp.RawY,
                    X = x,
                    Y = y,
                    PlaceName = place,
                });
                break;
            }
            case PlayerPayload pp:
            {
                var (wid, wname, _) = WorldFor(pp);
                builder.BeginLink(LinkInfo.ForPlayer(CleanName(pp.PlayerName), wid, wname));
                break;
            }
            case QuestPayload qp:
                builder.BeginLink(new LinkInfo { Kind = LinkKind.Quest, RowId = qp.Quest.RowId });
                break;
            case StatusPayload sp:
                builder.BeginLink(new LinkInfo { Kind = LinkKind.Status, RowId = sp.Status.RowId });
                break;
            case PartyFinderPayload pf:
                builder.BeginLink(PartyFinderLinks.ForListing(PartyFinderListingId(pf)));
                break;
            case DalamudLinkPayload dl:
            {
                // another plugin's link: a click hands it to that plugin (LinkActions.RunPluginLink); this session only
                string plugin; uint command;
                try { plugin = dl.Plugin ?? ""; command = dl.CommandId; } catch { plugin = ""; command = 0; }
                builder.BeginLink(LinkInfo.ForPlugin(plugin, command));
                break;
            }
            case RawPayload raw:
            {
                // the link terminator, or a chunk Dalamud has no class for: the game's <color> and <color(stackcolor)>
                // share the colour stack with UIForeground (Core.SeColors), so skipping them would leave an item link's
                // rarity colour on everything after the link
                var data = raw.Data;
                if (IsTerminator(data)) builder.EndLink();
                else if (AchievementLinks.TryParse(data, out var achId)) builder.BeginLink(LinkInfo.ForRow(LinkKind.Achievement, achId));
                else if (EmoteLinks.TryParse(data, out var emoteId)) builder.BeginLink(LinkInfo.ForRow(LinkKind.Emote, emoteId));
                else builder.Chunk(data);
                break;
            }
            case EmphasisItalicPayload it:
                builder.Italic(it.IsEnabled);
                break;
            case NewLinePayload:
                builder.NewLine();
                break;
            case IconPayload ic:
                builder.Icon((uint)ic.Icon);
                break;
        }
    }

    /// <summary>Home world id (always kept when known) and display world name (only when it differs from the local player's current world).</summary>
    private (uint Id, string Name, string Home) WorldFor(PlayerPayload pp)
    {
        uint wid;
        try { wid = pp.World.RowId; } catch { wid = 0; }
        Remember(pp, wid);
        if (wid != 0) SendersWithWorld++; else SendersLinkNoWorld++;
        // kept with the line from now on (and in history): see SenderWorlds
        var (id, shown) = SenderWorlds.AtArrival(wid, host.LocalWorldId, WorldName);
        return (id, shown, SenderWorlds.HomeName(wid, WorldName)); // the home world name too: tells go to Name@HomeWorld
    }

    // diag only (counts): what the game gave us about each named sender when the line arrived
    public int SendersWithWorld { get; private set; }
    public int SendersLinkNoWorld { get; private set; }
    public int SendersNoLink { get; private set; }

    // 2026-12-06 tell world: name -> home world of players seen in chat, for completing "/t First Last" (memory only)
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> knownWorlds = new(StringComparer.OrdinalIgnoreCase); // written at capture, read by the input bar (draw thread)

    private void Remember(PlayerPayload pp, uint wid)
    {
        if (wid == 0) return;
        string name;
        try { name = CleanName(pp.PlayerName); } catch { return; }
        if (name.Length == 0) return;
        var w = WorldName(wid);
        if (w.Length == 0) return;
        if (knownWorlds.Count > 2000) knownWorlds.Clear();
        // two different worlds seen for one name = namesakes: remembered as "" so no world is picked for a typed tell
        knownWorlds.AddOrUpdate(name, w, (_, known) => SenderWorlds.Remember(known, w));
    }

    internal string? KnownWorld(string playerName) =>
        knownWorlds.TryGetValue((playerName ?? "").Trim(), out var w) && w.Length > 0 ? w : null;

    internal string WorldName(uint wid)
    {
        if (worldNames.TryGetValue(wid, out var n)) return n;
        n = "";
        try
        {
            var sheet = Svc.Data.GetExcelSheet<World>();
            if (sheet.TryGetRow(wid, out var row)) n = row.Name.ExtractText();
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "world name lookup"); }
        if (worldNames.Count > 512) worldNames.Clear();
        worldNames[wid] = n;
        return n;
    }

    /// <summary>Drops the game's private-use glyphs (party numbers, cross-world mark...) and trims.</summary>
    private string CleanName(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var clean = true;
        foreach (var c in s)
            if (c is >= '' and <= '' || char.IsControl(c)) { clean = false; break; }
        if (clean) return s.Trim();
        nameBuf.Clear();
        foreach (var c in s)
            if (!(c is >= '' and <= '') && !char.IsControl(c)) nameBuf.Append(c);
        return nameBuf.ToString().Trim();
    }

    /// <summary>
    /// The full listing id, built as the game's chat builds it for its own click: link parameters 1, 5 and 6
    /// (PartyFinderLinks.Compose). Dalamud's ListingId is parameter 1 alone, so it is the answer when the raw link
    /// cannot be read. Encode() of a payload read from chat gives back the bytes the game sent.
    /// </summary>
    private static ulong PartyFinderListingId(PartyFinderPayload pf)
    {
        uint p1 = 0;
        try
        {
            p1 = pf.ListingId;
            var link = new Lumina.Text.ReadOnly.ReadOnlySeString(pf.Encode());
            foreach (var payload in link)
            {
                if (payload.MacroCode != Lumina.Text.Payloads.MacroCode.Link) continue;
                uint a = 0, b = 0, c = 0;
                var i = 0;
                foreach (var e in payload)
                {
                    if (i == 1 && e.TryGetUInt(out var v1)) a = v1;
                    else if (i == 5 && e.TryGetUInt(out var v5)) b = v5;
                    else if (i == 6 && e.TryGetUInt(out var v6)) c = v6;
                    i++;
                }
                return a == p1 ? PartyFinderLinks.Compose(a, b, c) : p1; // the low part must agree with Dalamud's own reading
            }
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "party finder link"); }
        return p1;
    }

    private static bool IsTerminator(byte[]? d) =>
        d != null && LinkTerminator.Length > 0 && d.AsSpan().SequenceEqual(LinkTerminator);

    private static byte[] SafeTerminator()
    {
        try { return RawPayload.LinkTerminator.Data ?? Array.Empty<byte>(); }
        catch { return Array.Empty<byte>(); }
    }
}
