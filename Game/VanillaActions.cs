using System;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace PrimeChat.Game;

/// <summary>
/// Local-only game UI actions matching vanilla chat link/menu interactions (Try On, Compare, Item Search, Recipe Search,
/// Open Journal, Examine, Adventurer Plate, Target). Never sends chat; runs on the framework thread; catches and logs.
/// </summary>
internal static unsafe class VanillaActions
{
    public static bool TryOnItem(uint itemId) => RunOnGameThread("try on item", () =>
    {
        if (itemId == 0) return false;
        return AgentTryon.TryOn(0, itemId, 0, 0, 0, false);
    });

    public static bool CompareItem(uint itemId) => RunOnGameThread("compare item", () =>
    {
        if (itemId == 0) return false;
        var agent = AgentItemComp.Instance();
        if (agent == null) return false;
        agent->CompareItem(0, itemId, 0, 0);
        return true;
    });

    public static bool SearchForItem(uint itemId) => RunOnGameThread("search for item", () =>
    {
        if (itemId == 0) return false;
        var finder = ItemFinderModule.Instance();
        if (finder == null) return false;
        finder->SearchForItem(itemId, true);
        return true;
    });

    public static bool SearchRecipesUsing(uint itemId) => RunOnGameThread("search recipes using item", () =>
    {
        if (itemId == 0) return false;
        var agent = AgentRecipeProductList.Instance();
        if (agent == null) return false;
        agent->SearchForRecipesUsingItem(itemId);
        return true;
    });

    public static bool OpenQuestJournal(uint questId) => RunOnGameThread("open quest journal", () =>
    {
        if (questId == 0) return false;
        var agent = AgentQuestJournal.Instance();
        if (agent == null) return false;
        agent->OpenForQuest(questId, 1, 0, true);
        return true;
    });

    public static bool ExaminePlayer(Func<IGameObject?> findPlayer) => RunOnGameThread("examine player", () =>
    {
        var who = findPlayer();
        if (who == null) return false;
        var agent = AgentInspect.Instance();
        if (agent == null) return false;
        agent->ExamineCharacter(who.EntityId, false);
        return true;
    });

    public static bool OpenAdventurerPlate(Func<IGameObject?> findPlayer) => RunOnGameThread("open adventurer plate", () =>
    {
        var who = findPlayer();
        if (who == null || who.Address == IntPtr.Zero) return false;
        var agent = AgentCharaCard.Instance();
        if (agent == null) return false;
        agent->OpenCharaCard((GameObjectStruct*)who.Address);
        return true;
    });

    public static bool TargetPlayer(Func<IGameObject?> findPlayer) => RunOnGameThread("target player", () =>
    {
        var who = findPlayer();
        if (who == null) return false;
        Svc.Targets.Target = who;
        return true;
    });

    private static bool RunOnGameThread(string what, Func<bool> action)
    {
        try
        {
            if (!Svc.ClientState.IsLoggedIn) return false;
            var task = Svc.Framework.RunOnFrameworkThread(() =>
            {
                try { return action(); }
                catch (Exception ex) { BridgeLog.Warn(ex, what); return false; }
            });
            return task.IsCompleted ? task.Result : true;
        }
        catch (Exception ex)
        {
            BridgeLog.Warn(ex, what);
            return false;
        }
    }
}
