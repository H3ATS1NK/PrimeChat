using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

// Both parts are explicit commands. Changing tab, leaving a party or loading part two never
// turns message text into a new command. Every part still needs a separate confirmation.
public sealed record AddressedPost(string First, string Next)
{
    public static AddressedPost? Split(string text, SendChannel channel, string target,
        IReadOnlyList<PendingItemLink> items, IReadOnlyList<PendingAutoTranslate> phrases)
    {
        if (string.IsNullOrWhiteSpace(text) || text.TrimStart().StartsWith('/') || !Enum.IsDefined(channel)) return null;
        if (channel == SendChannel.Tell && !TellTarget.IsQualified(target)) return null;
        var prefix = SendChannels.Prefix(channel) + (channel == SendChannel.Tell ? " " + target : "") + " ";
        var room = OutgoingBuilder.MaxBytes - System.Text.Encoding.UTF8.GetByteCount(prefix)
            - items.Count * OutgoingBuilder.ItemLinkByteCost - phrases.Count * OutgoingBuilder.AutoTranslateByteCost;
        if (!RpPostSplitter.TrySplit(text, room, out var first, out var rest)) return null;

        // A staged line only stores text. Keep every linked occurrence on the first side.
        foreach (var item in items)
            if (!first.Contains(item.Token, StringComparison.Ordinal) || rest.Contains(item.Token, StringComparison.Ordinal)) return null;
        foreach (var phrase in phrases)
            if (!first.Contains(phrase.Token, StringComparison.Ordinal) || rest.Contains(phrase.Token, StringComparison.Ordinal)) return null;
        if (rest.Contains(SegmentBuilder.AutoTranslateOpen) || rest.Contains(SegmentBuilder.AutoTranslateClose)) return null;
        if (!OutgoingBuilder.Build(prefix + first, channel, target, items, phrases).Ok ||
            !OutgoingBuilder.Build(prefix + rest, channel, target, null).Ok) return null;
        return new(prefix + first, prefix + rest);
    }
}
