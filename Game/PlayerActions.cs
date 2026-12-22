using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>Framework thread only. Resolve the clicked identity once, immediately before the action.</summary>
internal static unsafe class PlayerActions
{
    internal static bool AvailableNow() => PlayerActionTarget.Available(
        Svc.ClientState.IsLoggedIn, Svc.PlayerState.IsLoaded, Svc.ClientState.IsPvP,
        Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51]);

    internal static string? Run(PlayerAction action, PlayerActionTarget target, IPartyList party)
    {
        const string unavailable = "This action isn't available right now.";
        if (action == PlayerAction.Invite)
        {
            var invite = InfoProxyPartyInvite.Instance();
            if (invite == null) return unavailable;
            invite->InviteToParty(0, target.Name, (ushort)target.World);
            return null;
        }

        IPlayerCharacter? who = null;
        foreach (var obj in Svc.Objects)
        {
            if (obj is not IPlayerCharacter pc || !target.Matches(pc.Name.TextValue, pc.HomeWorld.RowId)) continue;
            if (who != null) return "More than one player matches. Use the game's player menu.";
            who = pc;
        }

        if (who == null || !who.IsTargetable || who.Address == IntPtr.Zero)
        {
            if (action == PlayerAction.Menu && TryPartyMenu(target, party)) return null;
            return "This player needs to be nearby and targetable.";
        }

        switch (action)
        {
            case PlayerAction.Menu:
                var hud = AgentHUD.Instance();
                if (hud == null) return unavailable;
                // The game supplies available social actions, resolves the player and handles confirmation.
                hud->OpenContextMenuFromTarget((GameObject*)who.Address);
                return null;
            case PlayerAction.Target:
                Svc.Targets.Target = who;
                return null;
            case PlayerAction.Examine:
                var inspect = AgentInspect.Instance();
                if (inspect == null) return unavailable;
                inspect->ExamineCharacter(who.EntityId, false);
                return null;
            case PlayerAction.Plate:
                var card = AgentCharaCard.Instance();
                if (card == null) return unavailable;
                card->OpenCharaCard((GameObject*)who.Address);
                return null;
            case PlayerAction.SearchInfo:
                var detail = InfoProxyDetail.Instance();
                var contentId = ((Character*)who.Address)->ContentId;
                if (detail == null || contentId == 0) return unavailable;
                detail->RequestDetailData(contentId, true);
                return null;
            default:
                return unavailable;
        }
    }

    // Party list order may differ from HUD order. Use the current member's entity to find
    // the displayed slot. Never construct a kick command from a name or an old slot number.
    private static bool TryPartyMenu(PlayerActionTarget target, IPartyList party)
    {
        uint entity = 0;
        foreach (var member in party)
        {
            if (!target.Matches(member.Name.TextValue, member.World.RowId)) continue;
            if (entity != 0 || member.EntityId is 0 or 0xE0000000) return false;
            entity = member.EntityId;
        }
        if (entity == 0) return false;
        var hud = AgentHUD.Instance();
        var addon = (AtkUnitBase*)Svc.GameGui.GetAddonByName("_PartyList").Address;
        if (hud == null || addon == null || !addon->IsVisible || addon->Id == 0) return false;
        var count = hud->PartyMemberCount;
        if (count < 1 || count > hud->PartyMembers.Length) return false;
        Span<uint> entities = stackalloc uint[count];
        for (var i = 0; i < count; i++) entities[i] = hud->PartyMembers[i].EntityId;
        var slot = PlayerActionTarget.UniquePartySlot(entities, entity);
        if (slot < 0) return false;
        hud->OpenContextMenuFromPartyAddon(addon->Id, slot);
        return true;
    }
}
