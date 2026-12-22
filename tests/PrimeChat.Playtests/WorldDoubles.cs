// Synthetic addon lifecycle, local player, party and sheet rows for production game code.
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace Dalamud.Game.Addon.Lifecycle
{
    internal enum AddonEvent { PostSetup, PostShow, PostUpdate, PreFinalize }
}

namespace Dalamud.Game.Addon.Lifecycle.AddonArgTypes
{
    internal record Addon(nint Address);
    internal record AddonArgs(string AddonName, Addon Addon);
}

namespace Dalamud.Plugin.Services
{
    internal interface IAddonLifecycle
    {
        delegate void AddonEventDelegate(AddonEvent type, AddonArgs args);
    }
}

namespace PrimeChat
{
    internal sealed class FakeLifecycle
    {
        private readonly Dictionary<(AddonEvent, string), IAddonLifecycle.AddonEventDelegate> listeners = [];
        public int Count => listeners.Count;
        public void RegisterListener(AddonEvent evt, string[] names, IAddonLifecycle.AddonEventDelegate handler)
        {
            foreach (var name in names) listeners.Add((evt, name), handler);
        }
        public void UnregisterListener(AddonEvent evt, string[] names, IAddonLifecycle.AddonEventDelegate handler)
        {
            foreach (var name in names)
                if (listeners.GetValueOrDefault((evt, name)) == handler) listeners.Remove((evt, name));
        }
        public void Raise(AddonEvent evt, string name) =>
            listeners.GetValueOrDefault((evt, name))?.Invoke(evt, new(name, new(Svc.GameGui.Addons[name])));
    }

    internal sealed class ObjectList : List<object>
    {
        public IPlayerCharacter? LocalPlayer;
    }

    internal sealed class SheetData
    {
        private readonly Dictionary<Type, object> sheets = [];
        public Sheet<T> GetExcelSheet<T>() where T : IRow
        {
            if (!sheets.TryGetValue(typeof(T), out var sheet)) sheets[typeof(T)] = sheet = new Sheet<T>();
            return (Sheet<T>)sheet;
        }
    }

    internal sealed class Sheet<T> : List<T> where T : IRow
    {
        public bool TryGetRow(uint id, out T row)
        {
            foreach (var found in this)
                if (found.RowId == id) { row = found; return true; }
            row = default!;
            return false;
        }
    }
}

namespace Lumina.Excel.Sheets
{
    internal interface IRow { uint RowId { get; } }
    internal record Row(uint RowId);
    internal record TerritoryType(uint RowId, Row ContentFinderCondition) : IRow;
    internal record ContentMemberType(uint RowId, int MembersPerParty, int PartyCount) : IRow;
    internal record Label(string Text) { public string ExtractText() => Text; }
    internal record ContentFinderCondition(uint RowId, Row TerritoryType, Row ContentType, Row ContentMemberType, Label Name) : IRow;
}

namespace FFXIVClientStructs.FFXIV.Client.Game
{
    internal unsafe struct GameMain
    {
        public static GameMain* Current;
        public static GameMain* Instance() => Current;
        public uint CurrentContentFinderConditionId;
    }
}
