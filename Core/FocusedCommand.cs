using System;

namespace PrimeChat.Core;

/// <summary>Resolve the destination at Enter, before a queued send can outlive a tab switch.
/// Ordinary text and commands with their own destination keep their existing behavior.</summary>
public readonly record struct FocusedCommand(string Text, SendChannel Channel, string? Target, string? Hint = null, string? Error = null)
{
    public static FocusedCommand Resolve(string text, SendChannel selected, string? target, TabDefinition? tab,
                                         SendChannel lastLs, SendChannel lastCwls)
    {
        var original = new FocusedCommand(text, selected, target);
        if (!text.StartsWith('/')) return original;

        var end = OutgoingBuilder.CommandEnd(text);
        var word = text.AsSpan(0, end);
        var ls = word.Equals("/l", StringComparison.OrdinalIgnoreCase) || word.Equals("/linkshell", StringComparison.OrdinalIgnoreCase);
        var cwls = word.Equals("/cwl", StringComparison.OrdinalIgnoreCase) || word.Equals("/cwlinkshell", StringComparison.OrdinalIgnoreCase);
        var dice = OutgoingBuilder.IsImplicitDice(word, text.AsSpan(end));
        if (!dice && !ls && !cwls && !OutgoingBuilder.IsMeAction(text)) return original;

        // Count distinct conversations, not log kinds. Party and CrossParty have one destination.
        // Never infer a destination from the tab's name or a preset that the player may have edited.
        SendChannel? only = null;
        var remembered = ls ? lastLs : lastCwls;
        bool mixed = false, includesSelected = false, includesRemembered = false;
        if (tab?.TellPartner != null) only = SendChannel.Tell;
        else if (tab?.Channels != null)
        {
            foreach (var incoming in tab.Channels)
            {
                var send = incoming == ChatChannel.Echo ? SendChannel.Echo : SendChannels.FromIncoming(incoming);
                if (send is not { } c) continue;
                if (ls && c is not (>= SendChannel.Ls1 and <= SendChannel.Ls8)) continue;
                if (cwls && c is not (>= SendChannel.Cwls1 and <= SendChannel.Cwls8)) continue;
                if (c == selected) includesSelected = true;
                if (c == remembered) includesRemembered = true;
                only ??= c;
                if (only != c) mixed = true;
            }
        }

        if (ls || cwls)
        {
            // /l and /cwl explicitly choose a family. Use its focused slot or the same
            // remembered slot that the channel shortcut would use, never vanilla's hidden slot.
            if (mixed && !includesSelected && !includesRemembered)
                return original with { Error = "Pick a linkshell shown in this tab before sending." };
            var slot = !mixed && only != null && only != SendChannel.Tell ? only.Value
                : includesSelected ? selected : remembered;
            return new(SendChannels.Prefix(slot) + text[end..], slot, null, SendChannels.Label(slot));
        }

        var channel = tab == null || includesSelected ? selected : !mixed ? only : null;
        if (channel == null)
            return original with { Error = "Pick a channel shown in this tab before sending this command." };
        if (dice && SendChannels.DiceMode(channel.Value) == null)
            return original with { Error = OutgoingBuilder.Describe(SendRejectReason.UnsupportedDiceChannel) };

        var who = channel == SendChannel.Tell ? tab?.TellPartner ?? (selected == SendChannel.Tell ? target : null) : null;
        return new(text, channel.Value, who, SendChannels.Label(channel.Value));
    }
}
