// Pure: no Dalamud / game types in this folder. See docs/dev/DESIGN.md §4.
using System;
using System.Collections.Generic;

namespace PrimeChat.Core;

/// <summary>
/// Mirror of Dalamud.Game.Text.XivChatType (API 15), same numeric values (ushort).
/// In API 15 IChatMessage.LogKind is the plain channel; source/target relations are separate (RelationKind).
/// The bridge converts with (ChatChannel)(ushort)msg.LogKind. Unknown values are kept as-is (cast), never dropped.
/// SystemError (58) keeps Dalamud's name (saved colour overrides use it as a key) but is NOT an error: the game's LogFilter
/// sheet names kind 58 "Own / Others' Battle System Messages" (defeats, revives, "calls for help", EXP chain) and colours
/// it with its battle-system colour (UiConfigOption.ColorSysBattle). Real errors are ErrorMessage (60, "Error Messages").
/// </summary>
public enum ChatChannel : ushort
{
    None = 0, Debug = 1, Urgent = 2, Notice = 3,
    Say = 10, Shout = 11, TellOutgoing = 12, TellIncoming = 13, Party = 14, Alliance = 15,
    Ls1 = 16, Ls2 = 17, Ls3 = 18, Ls4 = 19, Ls5 = 20, Ls6 = 21, Ls7 = 22, Ls8 = 23,
    FreeCompany = 24, NoviceNetwork = 27, CustomEmote = 28, StandardEmote = 29, Yell = 30,
    CrossParty = 32, PvPTeam = 36, CrossLinkShell1 = 37,
    Damage = 41, Miss = 42, Action = 43, Item = 44, Healing = 45,
    GainBuff = 46, GainDebuff = 47, LoseBuff = 48, LoseDebuff = 49,
    GlamourNotifications = 54, Alarm = 55, Echo = 56, SystemMessage = 57, SystemError = 58,
    GatheringSystemMessage = 59, ErrorMessage = 60, NPCDialogue = 61, LootNotice = 62,
    Progress = 64, LootRoll = 65, Crafting = 66, Gathering = 67, NPCDialogueAnnouncements = 68,
    FreeCompanyAnnouncement = 69, FreeCompanyLoginLogout = 70, RetainerSale = 71,
    PeriodicRecruitmentNotification = 72, Sign = 73, RandomNumber = 74, NoviceNetworkSystem = 75,
    Orchestrion = 76, PvpTeamAnnouncement = 77, PvpTeamLoginLogout = 78, MessageBook = 79,
    GmTell = 80, GmSay = 81, GmShout = 82, GmYell = 83, GmParty = 84, GmFreeCompany = 85,
    GmLinkshell1 = 86, GmLinkshell2 = 87, GmLinkshell3 = 88, GmLinkshell4 = 89,
    GmLinkshell5 = 90, GmLinkshell6 = 91, GmLinkshell7 = 92, GmLinkshell8 = 93, GmNoviceNetwork = 94,
    CrossLinkShell2 = 101, CrossLinkShell3 = 102, CrossLinkShell4 = 103, CrossLinkShell5 = 104,
    CrossLinkShell6 = 105, CrossLinkShell7 = 106, CrossLinkShell8 = 107,

    /// <summary>Prime Chat's own, not a game chat type: a loot notice of gil gained (Core.LootKinds). The game's LogKind sheet
    /// ends at 110 and Dalamud's XivChatType at 107, so the game never sends it.</summary>
    LootGil = 250,
}

/// <summary>Mirror of Dalamud.Game.Text.XivChatRelationKind (byte), same values.</summary>
public enum RelationKind : byte
{
    None = 0, LocalPlayer = 1, PartyMember = 2, AllianceMember = 3, OtherPlayer = 4,
    EngagedEnemy = 5, UnengagedEnemy = 6, FriendlyNpc = 7, PetOrCompanion = 8,
    PetOrCompanionParty = 9, PetOrCompanionAlliance = 10, PetOrCompanionOther = 11,
}

/// <summary>Coarse grouping used by presets, the settings channel picker and colours.</summary>
public enum ChannelGroup : byte
{
    Say, Shout, Yell, Tell, Party, Alliance, FreeCompany, Linkshell, CrossLinkshell, NoviceNetwork, PvPTeam,
    Emote, System, Error, Loot, Combat, Crafting, Gathering, Progress, Npc, Announcements, Gm, Other,
}

/// <summary>Static facts about channels. All methods total (never throw) for any ushort value.</summary>
public static class Channels
{
    private static readonly ChatChannel[] AllArray =
    {
        ChatChannel.Say, ChatChannel.Shout, ChatChannel.Yell,
        ChatChannel.TellIncoming, ChatChannel.TellOutgoing,
        ChatChannel.Party, ChatChannel.CrossParty, ChatChannel.Alliance,
        ChatChannel.FreeCompany, ChatChannel.FreeCompanyAnnouncement, ChatChannel.FreeCompanyLoginLogout,
        ChatChannel.Ls1, ChatChannel.Ls2, ChatChannel.Ls3, ChatChannel.Ls4,
        ChatChannel.Ls5, ChatChannel.Ls6, ChatChannel.Ls7, ChatChannel.Ls8,
        ChatChannel.CrossLinkShell1, ChatChannel.CrossLinkShell2, ChatChannel.CrossLinkShell3, ChatChannel.CrossLinkShell4,
        ChatChannel.CrossLinkShell5, ChatChannel.CrossLinkShell6, ChatChannel.CrossLinkShell7, ChatChannel.CrossLinkShell8,
        ChatChannel.NoviceNetwork, ChatChannel.NoviceNetworkSystem,
        ChatChannel.PvPTeam, ChatChannel.PvpTeamAnnouncement, ChatChannel.PvpTeamLoginLogout,
        ChatChannel.CustomEmote, ChatChannel.StandardEmote,
        ChatChannel.Echo, ChatChannel.SystemMessage, ChatChannel.SystemError, ChatChannel.ErrorMessage,
        ChatChannel.Urgent, ChatChannel.Notice, ChatChannel.PeriodicRecruitmentNotification,
        ChatChannel.LootNotice, ChatChannel.LootGil, ChatChannel.LootRoll, ChatChannel.RetainerSale,
        ChatChannel.Progress, ChatChannel.Crafting, ChatChannel.Gathering, ChatChannel.GatheringSystemMessage,
        ChatChannel.NPCDialogue, ChatChannel.NPCDialogueAnnouncements,
        ChatChannel.Alarm, ChatChannel.GlamourNotifications, ChatChannel.Sign, ChatChannel.RandomNumber,
        ChatChannel.Orchestrion, ChatChannel.MessageBook, ChatChannel.Debug,
        ChatChannel.Damage, ChatChannel.Miss, ChatChannel.Action, ChatChannel.Item, ChatChannel.Healing,
        ChatChannel.GainBuff, ChatChannel.GainDebuff, ChatChannel.LoseBuff, ChatChannel.LoseDebuff,
        ChatChannel.GmTell, ChatChannel.GmSay, ChatChannel.GmShout, ChatChannel.GmYell, ChatChannel.GmParty,
        ChatChannel.GmFreeCompany, ChatChannel.GmLinkshell1, ChatChannel.GmLinkshell2, ChatChannel.GmLinkshell3,
        ChatChannel.GmLinkshell4, ChatChannel.GmLinkshell5, ChatChannel.GmLinkshell6, ChatChannel.GmLinkshell7,
        ChatChannel.GmLinkshell8, ChatChannel.GmNoviceNetwork,
    };

    private static readonly IReadOnlyList<ChatChannel> AllView = Array.AsReadOnly(AllArray);

    /// <summary>Every named channel except None, in settings display order.</summary>
    public static IReadOnlyList<ChatChannel> All => AllView;

    public static ChannelGroup GroupOf(ChatChannel c)
    {
        var v = (ushort)c;
        if (v is >= 16 and <= 23) return ChannelGroup.Linkshell;
        if (v == 37 || v is >= 101 and <= 107) return ChannelGroup.CrossLinkshell;
        if (v is >= 41 and <= 49) return ChannelGroup.Combat;
        if (v is >= 80 and <= 94) return ChannelGroup.Gm;
        if (c == ChatChannel.LootGil) return ChannelGroup.Loot;
        return c switch
        {
            ChatChannel.Say => ChannelGroup.Say,
            ChatChannel.Shout => ChannelGroup.Shout,
            ChatChannel.Yell => ChannelGroup.Yell,
            ChatChannel.TellIncoming or ChatChannel.TellOutgoing => ChannelGroup.Tell,
            ChatChannel.Party or ChatChannel.CrossParty => ChannelGroup.Party,
            ChatChannel.Alliance => ChannelGroup.Alliance,
            ChatChannel.FreeCompany or ChatChannel.FreeCompanyAnnouncement or ChatChannel.FreeCompanyLoginLogout => ChannelGroup.FreeCompany,
            ChatChannel.NoviceNetwork or ChatChannel.NoviceNetworkSystem => ChannelGroup.NoviceNetwork,
            ChatChannel.PvPTeam or ChatChannel.PvpTeamAnnouncement or ChatChannel.PvpTeamLoginLogout => ChannelGroup.PvPTeam,
            ChatChannel.CustomEmote or ChatChannel.StandardEmote => ChannelGroup.Emote,
            ChatChannel.SystemError => ChannelGroup.Combat, // the game's battle system messages (see the enum)
            ChatChannel.ErrorMessage => ChannelGroup.Error,
            ChatChannel.LootNotice or ChatChannel.LootRoll => ChannelGroup.Loot,
            ChatChannel.Crafting => ChannelGroup.Crafting,
            ChatChannel.Gathering or ChatChannel.GatheringSystemMessage => ChannelGroup.Gathering,
            ChatChannel.Progress => ChannelGroup.Progress,
            ChatChannel.NPCDialogue or ChatChannel.NPCDialogueAnnouncements => ChannelGroup.Npc,
            ChatChannel.Urgent or ChatChannel.Notice or ChatChannel.PeriodicRecruitmentNotification => ChannelGroup.Announcements,
            ChatChannel.Echo or ChatChannel.SystemMessage or ChatChannel.RetainerSale or ChatChannel.Alarm
                or ChatChannel.GlamourNotifications or ChatChannel.Sign or ChatChannel.RandomNumber
                or ChatChannel.Orchestrion or ChatChannel.MessageBook or ChatChannel.Debug => ChannelGroup.System,
            _ => ChannelGroup.Other,
        };
    }

    /// <summary>Human name for a group (settings headers).</summary>
    public static string GroupName(ChannelGroup g) => g switch
    {
        ChannelGroup.FreeCompany => "Free Company",
        ChannelGroup.Linkshell => "Linkshells",
        ChannelGroup.CrossLinkshell => "Cross-world Linkshells",
        ChannelGroup.NoviceNetwork => "Novice Network",
        ChannelGroup.PvPTeam => "PvP Team",
        ChannelGroup.Npc => "NPC",
        ChannelGroup.Gm => "GM",
        _ => g.ToString(),
    };

    /// <summary>Human name for settings/tooltips: "Party", "Linkshell 1", "CWLS 1", "Tell (in)".</summary>
    public static string DisplayName(ChatChannel c)
    {
        var v = (ushort)c;
        if (v is >= 16 and <= 23) return "Linkshell " + (v - 15);
        if (v == 37) return "CWLS 1";
        if (v is >= 101 and <= 107) return "CWLS " + (v - 99);
        if (v is >= 86 and <= 93) return "GM Linkshell " + (v - 85);
        return c switch
        {
            ChatChannel.None => "None",
            ChatChannel.Debug => "Debug",
            ChatChannel.Urgent => "Urgent",
            ChatChannel.Notice => "Notice",
            ChatChannel.Say => "Say",
            ChatChannel.Shout => "Shout",
            ChatChannel.TellOutgoing => "Tell (out)",
            ChatChannel.TellIncoming => "Tell (in)",
            ChatChannel.Party => "Party",
            ChatChannel.Alliance => "Alliance",
            ChatChannel.FreeCompany => "Free Company",
            ChatChannel.NoviceNetwork => "Novice Network",
            ChatChannel.CustomEmote => "Custom Emote",
            ChatChannel.StandardEmote => "Standard Emote",
            ChatChannel.Yell => "Yell",
            ChatChannel.CrossParty => "Cross-world Party",
            ChatChannel.PvPTeam => "PvP Team",
            ChatChannel.Damage => "Damage",
            ChatChannel.Miss => "Miss",
            ChatChannel.Action => "Actions",
            ChatChannel.Item => "Items used",
            ChatChannel.Healing => "Healing",
            ChatChannel.GainBuff => "Buff gained",
            ChatChannel.GainDebuff => "Debuff gained",
            ChatChannel.LoseBuff => "Buff lost",
            ChatChannel.LoseDebuff => "Debuff lost",
            ChatChannel.GlamourNotifications => "Glamour",
            ChatChannel.Alarm => "Alarm",
            ChatChannel.Echo => "Echo",
            ChatChannel.SystemMessage => "System",
            ChatChannel.SystemError => "Battle system",
            ChatChannel.GatheringSystemMessage => "Gathering system",
            ChatChannel.ErrorMessage => "Error",
            ChatChannel.NPCDialogue => "NPC dialogue",
            ChatChannel.LootNotice => "Item loot",
            ChatChannel.LootGil => "Gil",
            ChatChannel.Progress => "Progress",
            ChatChannel.LootRoll => "Loot rolls",
            ChatChannel.Crafting => "Crafting",
            ChatChannel.Gathering => "Gathering",
            ChatChannel.NPCDialogueAnnouncements => "NPC announcements",
            ChatChannel.FreeCompanyAnnouncement => "FC announcements",
            ChatChannel.FreeCompanyLoginLogout => "FC login/logout",
            ChatChannel.RetainerSale => "Retainer sales",
            ChatChannel.PeriodicRecruitmentNotification => "Recruitment",
            ChatChannel.Sign => "Sign",
            ChatChannel.RandomNumber => "Random number",
            ChatChannel.NoviceNetworkSystem => "Novice Network system",
            ChatChannel.Orchestrion => "Orchestrion",
            ChatChannel.PvpTeamAnnouncement => "PvP Team announcements",
            ChatChannel.PvpTeamLoginLogout => "PvP Team login/logout",
            ChatChannel.MessageBook => "Message book",
            ChatChannel.GmTell => "GM tell",
            ChatChannel.GmSay => "GM say",
            ChatChannel.GmShout => "GM shout",
            ChatChannel.GmYell => "GM yell",
            ChatChannel.GmParty => "GM party",
            ChatChannel.GmFreeCompany => "GM free company",
            ChatChannel.GmNoviceNetwork => "GM novice network",
            _ => "Channel " + v,
        };
    }

    /// <summary>Short tag drawn before a message when the tab mixes channels: "P", "FC", "LS1", "CW1", "T".</summary>
    public static string ShortTag(ChatChannel c)
    {
        var v = (ushort)c;
        if (v is >= 16 and <= 23) return LsTags[v - 16];
        if (v == 37) return "CW1";
        if (v is >= 101 and <= 107) return CwTags[v - 101];
        if (v is >= 41 and <= 49) return "Cbt";
        if (v is >= 80 and <= 94) return "GM";
        if (c == ChatChannel.LootGil) return "Gil";
        return c switch
        {
            ChatChannel.Say => "S",
            ChatChannel.Shout => "Sh",
            ChatChannel.Yell => "Y",
            ChatChannel.TellIncoming or ChatChannel.TellOutgoing => "T",
            ChatChannel.Party => "P",
            ChatChannel.CrossParty => "P",
            ChatChannel.Alliance => "A",
            ChatChannel.FreeCompany or ChatChannel.FreeCompanyAnnouncement or ChatChannel.FreeCompanyLoginLogout => "FC",
            ChatChannel.NoviceNetwork or ChatChannel.NoviceNetworkSystem => "N",
            ChatChannel.PvPTeam or ChatChannel.PvpTeamAnnouncement or ChatChannel.PvpTeamLoginLogout => "PvP",
            ChatChannel.CustomEmote or ChatChannel.StandardEmote => "Em",
            ChatChannel.Echo => "E",
            ChatChannel.SystemError => "Cbt",
            ChatChannel.ErrorMessage => "Err",
            ChatChannel.LootNotice or ChatChannel.LootRoll => "Loot",
            ChatChannel.Crafting => "Craft",
            ChatChannel.Gathering or ChatChannel.GatheringSystemMessage => "Gath",
            ChatChannel.NPCDialogue or ChatChannel.NPCDialogueAnnouncements => "NPC",
            ChatChannel.RetainerSale => "Ret",
            ChatChannel.Progress => "Prog",
            _ => "Sys",
        };
    }

    private static readonly string[] LsTags = { "LS1", "LS2", "LS3", "LS4", "LS5", "LS6", "LS7", "LS8" };
    private static readonly string[] CwTags = { "CW2", "CW3", "CW4", "CW5", "CW6", "CW7", "CW8" };

    /// <summary>True for channels where a player speaks (say, tells, party, FC, LS, CWLS, novice, yell, shout, custom emote, GM chat).</summary>
    public static bool IsPlayerChat(ChatChannel c)
    {
        var v = (ushort)c;
        if (v is >= 16 and <= 23) return true;       // LS1-8
        if (v == 37 || v is >= 101 and <= 107) return true; // CWLS
        if (v is >= 80 and <= 94) return true;       // GM chat
        return c is ChatChannel.Say or ChatChannel.Shout or ChatChannel.Yell or ChatChannel.TellIncoming
            or ChatChannel.TellOutgoing or ChatChannel.Party or ChatChannel.CrossParty or ChatChannel.Alliance
            or ChatChannel.FreeCompany or ChatChannel.NoviceNetwork or ChatChannel.PvPTeam or ChatChannel.CustomEmote;
    }

    /// <summary>Damage..LoseDebuff (41..49).</summary>
    public static bool IsCombat(ChatChannel c) => (ushort)c is >= 41 and <= 49;

    public static bool IsTell(ChatChannel c) => c is ChatChannel.TellIncoming or ChatChannel.TellOutgoing or ChatChannel.GmTell;

    /// <summary>Fallback colour (0xRRGGBBAA) used when the game's colour can't be read and the player set none.</summary>
    public static uint DefaultColor(ChatChannel c)
    {
        var v = (ushort)c;
        if (v is >= 16 and <= 23) return 0xD4FF7DFF;                 // LS
        if (v == 37 || v is >= 101 and <= 107) return 0xD4FF7DFF;    // CWLS
        return c switch
        {
            ChatChannel.Party or ChatChannel.CrossParty => 0x66E5FFFF,
            ChatChannel.Alliance => 0xFF7F00FF,
            ChatChannel.FreeCompany => 0xABDBE5FF,
            ChatChannel.FreeCompanyAnnouncement or ChatChannel.FreeCompanyLoginLogout => 0xABDBE5FF,
            ChatChannel.TellIncoming or ChatChannel.TellOutgoing or ChatChannel.GmTell => 0xFFB8DEFF,
            ChatChannel.Shout => 0xFFA666FF,
            ChatChannel.Yell => 0xFFFF00FF,
            ChatChannel.NoviceNetwork or ChatChannel.NoviceNetworkSystem => 0xD4FF7DFF,
            ChatChannel.CustomEmote or ChatChannel.StandardEmote => 0xBAFFF0FF,
            ChatChannel.Echo => 0xCCCCCCFF,
            ChatChannel.SystemMessage => 0xCCCCCCFF,
            ChatChannel.ErrorMessage => 0xFF4A4AFF,
            ChatChannel.Urgent => 0xFF4A4AFF,
            ChatChannel.LootNotice => 0xFFDE73FF,
            ChatChannel.LootGil => 0xF0B44CFF, // amber: apart from the item loot yellow
            ChatChannel.Progress => 0xFFDE73FF,
            _ => 0xEEEEEEFF,
        };
    }
}
