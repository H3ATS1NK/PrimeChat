// The game side of Core/GgMessage.cs (after-duty message, opt-in). Framework thread, except OnCompleted (records only).
using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.DutyState;
using PrimeChat.Contracts;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// Duty completion comes from Dalamud's IDutyState.DutyCompleted ("fired when the duty is completed successfully",
/// Dalamud.xml of Dalamud 15.0.4.2; PrimeGuide's DutyGuide uses the same event). The message goes through
/// ChatHost.Send, the one path a line typed in Prime Chat's input box takes (ChatSender: the game's own sanitiser check,
/// 5 lines per 3 s, UIModule.ProcessChatBoxEntry), so it is sent exactly as if the player had typed it.
/// </summary>
internal sealed class GgDriver : IDisposable
{
    private readonly GgMessage gg = new();
    private readonly object gate = new();
    private uint completedTerritory; // set by the event, taken by the next tick
    private bool disposed;

    public GgDriver()
    {
        Svc.DutyState.DutyCompleted += OnCompleted;
    }

    private void OnCompleted(IDutyStateEventArgs e)
    {
        try
        {
            var t = e.TerritoryType.RowId;
            lock (gate) completedTerritory = t != 0 ? t : Svc.ClientState.TerritoryType;
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "gg: duty completed"); }
    }

    /// <summary>Framework tick. <paramref name="typing"/>: the player is typing (see GgFacts).</summary>
    /// <summary>A completion was just seen or a message is waiting: the next tick needs the party count.</summary>
    public bool WantsParty
    {
        get
        {
            if (gg.Pending) return true;
            lock (gate) return completedTerritory != 0;
        }
    }

    /// <param name="otherPlayers">Party members that are other players (ChatHost counts them with
    /// GgMessage.IsOtherPlayer: the party list is read in ChatHost and GroupWatch only).</param>
    /// <param name="inAlliance">The game's alliance flag, from this tick's GroupFacts.</param>
    public void Tick(ChatHost host, int otherPlayers, bool inAlliance, bool typing)
    {
        if (disposed) return;
        var s = host.Settings.Gg ??= new GgSettings();
        var f = Facts(host.IsLoggedIn, otherPlayers, inAlliance, typing);
        uint done;
        lock (gate) { done = completedTerritory; completedTerritory = 0; }
        var now = Environment.TickCount64;
        if (done != 0) gg.OnCompleted(done, f.OtherPlayers, now, s);

        var d = gg.Tick(f, now, s);
        if (d.Step != GgStep.Send) return;

        var line = OutgoingBuilder.Build(d.Text, d.Channel, null, null);
        var territory = f.Territory;
        var text = d.Text;
        var label = SendChannels.Label(d.Channel);
        var r = host.Send(line, (sent, msg) =>
        {
            if (sent) host.Ui?.ReportInfo("Sent \"" + text + "\" to " + label + " (duty complete).");
            else host.Ui?.ReportNotSent("Duty complete message not sent: " + msg);
        }, () => StillInDuty(territory));
        if (r.Ok) gg.MarkSent(text);
        else if (r.Status == SendStatus.RateLimited) { /* the game's queue is busy (your own line): try again next tick */ }
        else
        {
            gg.Drop();
            host.Ui?.ReportNotSent("Duty complete message not sent: " + r.Message);
        }
    }

    private static GgFacts Facts(bool loggedIn, int otherPlayers, bool inAlliance, bool typing)
    {
        if (!loggedIn) return new GgFacts(false, 0, false, false, 0, false, typing);
        var c = Svc.Condition;
        var between = c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51];
        var bound = c[ConditionFlag.BoundByDuty] || c[ConditionFlag.BoundByDuty56] || c[ConditionFlag.BoundByDuty95];
        return new GgFacts(true, Svc.ClientState.TerritoryType, bound, between, otherPlayers, inAlliance, typing);
    }

    private static bool StillInDuty(uint territory)
    {
        try
        {
            var c = Svc.Condition;
            return Svc.ClientState.IsLoggedIn && Svc.ClientState.TerritoryType == territory
                && !(c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51])
                && (c[ConditionFlag.BoundByDuty] || c[ConditionFlag.BoundByDuty56] || c[ConditionFlag.BoundByDuty95]);
        }
        catch (Exception) { return false; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        gg.Drop();
        try { Svc.DutyState.DutyCompleted -= OnCompleted; } catch (Exception ex) { BridgeLog.Warn(ex, "gg: unsubscribe"); }
    }
}
