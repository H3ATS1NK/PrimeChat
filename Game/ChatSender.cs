// See docs/dev/DESIGN.md §6.3.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using PrimeChat.Contracts;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// Sends a line the player typed and confirmed with Enter through the game's own chat processing
/// (UIModule.ProcessChatBoxEntry: the same entry point the native chat box uses, so /commands, /tell, /p, /fc, /l1,
/// /cwl1 and plain text all behave exactly as if typed in the native chat).
///
/// Hard rules: never builds text itself (only encodes the OutgoingLine parts the player confirmed); never alters it
/// (if the game's sanitiser would change a single byte, the line is refused, not sent); never retries; at most one
/// line per frame and 5 per 3 seconds; one line is processed per framework tick.
/// </summary>
internal sealed unsafe class ChatSender(DeliveryChecks checks)
{
    /// <summary>Exactly the flags the design names (DESIGN §6.3 step 2); verify in game that accents survive (§8.3.2).</summary>
    private const AllowedEntities TextFlags = AllowedEntities.UppercaseLetters | AllowedEntities.LowercaseLetters
        | AllowedEntities.Numbers | AllowedEntities.SpecialCharacters | AllowedEntities.OtherCharacters | AllowedEntities.CJK;

    private const int MaxPerWindow = 5;
    private const long WindowMs = 3000;

    // each line with who to tell when the game took it or it was dropped (framework thread; callbacks never throw into Drain)
    private sealed record Confirmed(byte[] Bytes, OutgoingLine Line, long Revision, long? Reply, long At, Action<bool, string>? Done);
    private readonly Queue<Confirmed> queue = new();
    private readonly Queue<long> recent = new();
    private long lastQueuedFrame = -1;

    public SendResult Send(OutgoingLine? line, long frame, Action<bool, string>? done = null)
    {
        if (line == null)
            return new SendResult(SendStatus.Rejected, SendRejectReason.Empty, "Nothing to send.");
        if (!Svc.ClientState.IsLoggedIn)
            return new SendResult(SendStatus.NotLoggedIn, SendRejectReason.None, "Not logged in: nothing was sent.");
        if (!line.Ok || line.Parts.Count == 0)
            return new SendResult(SendStatus.Rejected, line.Ok ? SendRejectReason.Empty : line.Reject, RejectText(line.Ok ? SendRejectReason.Empty : line.Reject));

        if (frame == lastQueuedFrame || queue.Count > 0)
            return new SendResult(SendStatus.RateLimited, SendRejectReason.None, "One line at a time: not sent, press Enter again.");
        var now = Environment.TickCount64;
        while (recent.Count > 0 && now - recent.Peek() > WindowMs) recent.Dequeue();
        if (recent.Count >= MaxPerWindow)
            return new SendResult(SendStatus.RateLimited, SendRejectReason.None, "Slow down: at most 5 lines in 3 seconds. Not sent; press Enter again in a moment.");

        byte[] bytes;
        try
        {
            if (checks.Refusal(line) is { } refusal)
                return new SendResult(SendStatus.Refused, SendRejectReason.None, refusal);
            bytes = Encode(line);
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "send: encode");
            return new SendResult(SendStatus.Refused, SendRejectReason.None, "Could not verify or encode the message. Nothing was sent.");
        }
        if (bytes.Length == 0)
            return new SendResult(SendStatus.Rejected, SendRejectReason.Empty, "Nothing to send.");
        if (bytes.Length > OutgoingBuilder.MaxBytes)
            return new SendResult(SendStatus.Refused, SendRejectReason.TooLong, $"Too long for the game ({bytes.Length}/{OutgoingBuilder.MaxBytes} bytes with links): not sent. Shorten it.");

        bool unchanged;
        try { unchanged = SanitiserKeeps(bytes, line.HasPayloads); }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "send: sanitiser check");
            return new SendResult(SendStatus.Refused, SendRejectReason.None, "Could not check the text with the game: not sent.");
        }
        if (!unchanged)
            return new SendResult(SendStatus.Refused, SendRejectReason.InvalidCharacters, "The game would change this text (unsupported characters): not sent.");

        queue.Enqueue(new Confirmed(bytes, line, checks.Context.Revision,
            DeliveryContext.IsReply(line.PreviewText) ? checks.Context.LastReply : null, now, done));
        recent.Enqueue(now);
        lastQueuedFrame = frame;
        return new SendResult(SendStatus.Queued, SendRejectReason.None, "");
    }

    /// <summary>Framework thread: hands at most one queued line to the game. Never retries a failed line.</summary>
    public void Drain()
    {
        if (queue.Count == 0) return;
        var (bytes, line, revision, reply, queuedAt, done) = queue.Dequeue();
        Utf8String* s = null;
        var handed = false; // ProcessChatBoxEntry was called: never report "not sent" after that
        try
        {
            if (!Svc.ClientState.IsLoggedIn) { Tell(done, false, LoggedOutText); return; } // logged out in between: drop, never re-send later
            if (revision != checks.Context.Revision || (reply.HasValue && reply != checks.Context.LastReply) ||
                Environment.TickCount64 - queuedAt > CompanionInput.MaxWaitMs)
            {
                Tell(done, false, DeliveryContext.Changed);
                return;
            }
            if (checks.Refusal(line) is { } refusal)
            {
                Tell(done, false, refusal);
                return;
            }
            var ui = UIModule.Instance();
            if (ui == null) { BridgeLog.Info("send: UIModule not available, line dropped"); Tell(done, false, NotReadyText); return; }
            s = Utf8String.FromSequence(bytes);
            handed = true;
            ui->ProcessChatBoxEntry(s, IntPtr.Zero, false);
            Tell(done, true, "");
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, "send: ProcessChatBoxEntry");
            // every dequeued line gets exactly one answer, so nothing waits on "Sending..." forever
            Tell(done, false, handed ? "The game reported an error with this line: check your chat before sending it again." : "Not sent: the game did not take the line.");
        }
        finally
        {
            if (s != null) s->Dtor(true);
        }
    }

    public const string LoggedOutText = "Not sent (you logged out).";
    public const string NotReadyText = "Not sent: the game's chat was not ready.";

    /// <summary>Drops every queued line (logout, unload); whoever sent each one hears "not sent".</summary>
    public void Clear()
    {
        while (queue.TryDequeue(out var e)) Tell(e.Done, false, LoggedOutText);
    }

    private static void Tell(Action<bool, string>? done, bool sent, string message)
    {
        if (done == null) return;
        try { done(sent, message); }
        catch (Exception ex) { BridgeLog.Warn(ex, "send: result callback"); }
    }

    /// <summary>Text parts as UTF-8; item parts as the game's real item-link payload. Nothing else is added.</summary>
    private static byte[] Encode(OutgoingLine line)
    {
        using var ms = new MemoryStream(256);
        foreach (var part in line.Parts)
        {
            if (part.Item is { } item)
            {
                var b = SeString.CreateItemLink(item.ItemId,
                    item.ItemId >= 2_000_000 ? ItemKind.EventItem : item.Collectible ? ItemKind.Collectible :
                    item.Hq ? ItemKind.Hq : ItemKind.Normal).Encode();
                ms.Write(b, 0, b.Length);
            }
            else if (part.AutoTranslate is { } at)
            {
                var b = new Dalamud.Game.Text.SeStringHandling.Payloads.AutoTranslatePayload(at.Group, at.Key).Encode();
                ms.Write(b, 0, b.Length);
            }
            else if (!string.IsNullOrEmpty(part.Text))
            {
                var b = Encoding.UTF8.GetBytes(part.Text);
                ms.Write(b, 0, b.Length);
            }
        }
        return ms.ToArray();
    }

    /// <summary>True when the game's own sanitiser leaves every byte as it is.</summary>
    private static bool SanitiserKeeps(byte[] bytes, bool hasItemLinks)
    {
        var flags = TextFlags | (hasItemLinks ? AllowedEntities.Payloads : 0);
        Utf8String* s = null;
        try
        {
            s = Utf8String.FromSequence(bytes);
            var before = s->AsSpan().ToArray();
            s->SanitizeString(flags, null);
            return s->AsSpan().SequenceEqual(before) && before.AsSpan().SequenceEqual(bytes);
        }
        finally
        {
            if (s != null) s->Dtor(true);
        }
    }

    private static string RejectText(SendRejectReason r) => r switch
    {
        SendRejectReason.Empty => "Nothing to send.",
        SendRejectReason.UnsupportedDiceChannel => OutgoingBuilder.Describe(r),
        SendRejectReason.TooLong => "Too long: the game allows 500 bytes. Not sent.",
        SendRejectReason.InvalidCharacters => "Contains a line break or control character: not sent.",
        SendRejectReason.NoTellTarget => "Who to? Enter a tell target (First Last@World).",
        _ => "Not sent.",
    };
}
