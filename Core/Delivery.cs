using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

public readonly record struct MapPin(uint Territory, uint Map, float X, float Y);

// No player identifiers. The revision is local and changes when the game changes session or group.
public readonly record struct DeliveryContext(long Revision, GroupFacts Group, bool NativeTells, long LastReply = 0)
{
    public const string Changed = "Chat context changed. Check the recipient and channel before confirming again.";
    public const string NativeTell = "Use the game's chat box for tells and replies here. Your draft is unchanged.";

    public static bool NeedsNativeTells(uint use, DutyKind duty) =>
        use is 41 or 48 or 52 or 53 or 61 || duty == DutyKind.Field;

    public static bool IsReply(string text)
    {
        var cmd = text.AsSpan(0, OutgoingBuilder.CommandEnd(text));
        return cmd.Equals("/r", StringComparison.OrdinalIgnoreCase) || cmd.Equals("/reply", StringComparison.OrdinalIgnoreCase);
    }

    public bool KeepNative(bool targetingTell, string raw)
    {
        if (!Group.Ready || NativeTells) return true;
        if (Group.Duty == DutyKind.None) return false;
        return targetingTell || IsReply(raw) || TellTarget.IsCommand(raw[..OutgoingBuilder.CommandEnd(raw)]);
    }

    public string? Refusal(string line)
    {
        if (!Group.Ready || Revision == 0) return "Chat is unavailable while changing areas. Confirm again when ready.";
        var end = OutgoingBuilder.CommandEnd(line);
        var command = line[..end].ToLowerInvariant();
        if (NativeTells && command is "/t" or "/tell" or "/r" or "/reply") return NativeTell;
        if (command == "/dice")
        {
            var args = line.AsSpan(end).TrimStart();
            int i = 0;
            while (i < args.Length && !char.IsWhiteSpace(args[i])) i++;
            command = "/" + args[..i].ToString().ToLowerInvariant();
        }
        return command switch
        {
            "/p" or "/party" when !Group.InParty => "There is no current party. Select a channel before sending.",
            "/a" or "/al" or "/alliance" when !Group.InAlliance => "There is no confirmed alliance. Select a channel before sending.",
            "/fc" or "/freecompany" when !Group.CanUse(SendChannel.FreeCompany) => "Free Company chat is unavailable. Check your channel.",
            _ => null,
        };
    }
}

// Validation runs on the framework thread. Never use an encoder as a substitute for a row lookup.
public sealed class DeliveryChecks(
    Func<uint, bool, bool, PendingItemLink?> resolveItem,
    Func<PendingAutoTranslate, bool> validPhrase,
    Func<string, bool> validWorld,
    IReadOnlyList<string> nativeLinks,
    IReadOnlyList<string> flagWords,
    Func<MapPin?> currentPin)
{
    public DeliveryContext Context { get; set; }
    public const string PhraseError = "Choose that phrase again with Tab, or remove the translation markers to send plain text.";
    public const string LinkError = "This item or quality could not be verified. Select the item again.";
    public const string NativeLink = "Use /pchat native and compose this link in the game's chat box to keep its original target.";

    public string? Refusal(OutgoingLine line)
    {
        var text = line.PreviewText;
        var problem = Context.Refusal(text);
        if (problem != null) return problem;
        if (TellTarget.IsCommand(text[..OutgoingBuilder.CommandEnd(text)]) &&
            (!TellTarget.TryReadCommand(text, out var address) ||
             !TellTarget.TryParse(address, out _, out var world) || !validWorld(world)))
            return "Check the character name and public home world before sending a tell.";

        foreach (var part in line.Parts)
        {
            if (part.Item is { } item)
            {
                if (resolveItem(item.ItemId, item.Hq, item.Collectible) != item) return LinkError;
            }
            else if (part.AutoTranslate is { } phrase)
            {
                if (!validPhrase(phrase)) return PhraseError;
            }
            else
            {
                if (part.Text.Contains(SegmentBuilder.AutoTranslateOpen) || part.Text.Contains(SegmentBuilder.AutoTranslateClose))
                    return PhraseError;
                if (GameBox.Contains(part.Text, nativeLinks)) return NativeLink;
                if (GameBox.Contains(part.Text, flagWords) && (line.Pin == null || line.Pin != currentPin()))
                    return "The flag is missing or has changed. Remove it and select the intended map position again.";
            }
        }
        return null;
    }
}
