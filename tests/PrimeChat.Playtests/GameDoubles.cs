// Only the external types used by the linked production files are defined here.
// Every pointer belongs to the test process. No game, Dalamud services, hooks or network.
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Dalamud.Bindings.ImGui { public struct ImTextureID; }
namespace Dalamud.Utility { public enum ItemKind { Normal, Hq, Collectible, EventItem } }
namespace Dalamud.Game.ClientState.GamePad { public enum GamepadButtons { None } }
namespace Dalamud.Game.ClientState.Conditions { public enum ConditionFlag { BetweenAreas, BetweenAreas51, BoundByDuty, BoundByDuty56, BoundByDuty95 } }
namespace Dalamud.Game.ClientState.Objects.SubKinds
{
    internal record Name(string TextValue);
    internal record World(uint RowId);
    internal record IPlayerCharacter(Name Name, World HomeWorld, uint EntityId, nint Address, bool IsTargetable);
    internal record PartyMember(Name Name, World World, uint EntityId);
}
namespace Dalamud.Plugin.Services
{
    internal sealed class IPartyList : List<PartyMember>;
}

namespace PrimeChat
{
    internal sealed class Client
    {
        public bool IsLoggedIn = true, IsLoaded = true, IsPvP;
        private IPlayerCharacter? target;
        public int TargetWrites { get; private set; }
        public IPlayerCharacter? Target
        {
            get => target;
            set { TargetWrites++; target = value; }
        }
        public nint PartyList;
        public uint TerritoryType;
        public readonly Dictionary<string, nint> Addons = [];
        public (nint Address, bool IsNull) GetAddonByName(string name)
        {
            var address = name == "_PartyList" ? PartyList : Addons.GetValueOrDefault(name);
            return (address, address == 0);
        }
    }
    internal static class Svc
    {
        public static Client ClientState = new();
        public static Client Targets => ClientState;
        public static Client GameGui => ClientState;
        public static Client PlayerState => ClientState;
        public static readonly Dictionary<ConditionFlag, bool> Condition = new();
        public static ObjectList Objects = new();
        public static FakeLifecycle AddonLifecycle = new();
        public static SheetData Data = new();
        public static (int Length, bool IsAlliance) Party;
    }
    internal static class BridgeLog
    {
        public static void Warn(Exception e, string where) => Fake.Warnings.Add(where);
        public static void Info(string message) { }
    }
}

internal static unsafe class Fake
{
    public static readonly List<string> Calls = [], Warnings = [];
    private static readonly HashSet<nint> Blocks = [];
    public static bool MissingAgent, AlterText, FailAfterSend;
    public static T* New<T>() where T : unmanaged
    {
        var p = (T*)NativeMemory.AllocZeroed((nuint)sizeof(T));
        Blocks.Add((nint)p);
        return p;
    }
    public static T* Agent<T>() where T : unmanaged => MissingAgent ? null : New<T>();
    public static void Free(void* ptr)
    {
        if (!Blocks.Remove((nint)ptr)) throw new InvalidOperationException("Unknown test allocation");
        NativeMemory.Free(ptr);
    }
    public static void Reset()
    {
        foreach (var address in Blocks.ToArray()) Free((void*)address);
        MissingAgent = AlterText = FailAfterSend = false;
        Calls.Clear();
        Warnings.Clear();
        PrimeChat.Svc.ClientState = new();
        PrimeChat.Svc.Objects = new();
        PrimeChat.Svc.AddonLifecycle = new();
        PrimeChat.Svc.Data = new();
        PrimeChat.Svc.Party = default;
        FFXIVClientStructs.FFXIV.Client.Game.GameMain.Current = null;
        foreach (var flag in Enum.GetValues<ConditionFlag>()) PrimeChat.Svc.Condition[flag] = false;
        FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentHUD.Current = null;
    }
}
namespace FFXIVClientStructs.FFXIV.Client.Game.Character
{
    internal unsafe struct Character
    {
        public ulong ContentId;
        public fixed byte FreeCompanyTag[6];
        public bool WorldVisit;
        public readonly bool IsWanderer() => WorldVisit;
        public bool Traveler, Voyager;
        public readonly bool IsTraveler() => Traveler;
        public readonly bool IsVoyager() => Voyager;
    }
}
namespace FFXIVClientStructs.FFXIV.Client.Game.Object { internal struct GameObject; }
namespace FFXIVClientStructs.FFXIV.Component.GUI { internal struct AtkUnitBase { public bool IsVisible; public int Id; } }
namespace FFXIVClientStructs.FFXIV.Client.UI.Agent
{
    internal struct HudMember { public uint EntityId; }
    [global::System.Runtime.CompilerServices.InlineArray(10)]
    internal struct HudMembers { private HudMember first; public readonly int Length => 10; }
    internal unsafe struct AgentHUD
    {
        public static AgentHUD* Current;
        public static AgentHUD* Instance() => Fake.MissingAgent ? null : Current;
        public short PartyMemberCount;
        public HudMembers PartyMembers;
        public void OpenContextMenuFromTarget(GameObject* obj) => Fake.Calls.Add($"menu:{(nint)obj}");
        public void OpenContextMenuFromPartyAddon(int owner, int slot) => Fake.Calls.Add($"party:{owner}:{slot}");
    }
    internal unsafe struct AgentInspect
    {
        public static AgentInspect* Instance() => Fake.Agent<AgentInspect>();
        public void ExamineCharacter(uint id, bool flag) => Fake.Calls.Add($"inspect:{id}");
    }
    internal unsafe struct AgentCharaCard
    {
        public static AgentCharaCard* Instance() => Fake.Agent<AgentCharaCard>();
        public void OpenCharaCard(GameObject* obj) => Fake.Calls.Add($"plate:{(nint)obj}");
    }
}
namespace FFXIVClientStructs.FFXIV.Client.UI.Info
{
    internal unsafe struct InfoProxyPartyInvite
    {
        public static InfoProxyPartyInvite* Instance() => Fake.Agent<InfoProxyPartyInvite>();
        public void InviteToParty(ulong id, string name, ushort world) => Fake.Calls.Add($"invite:{id}:{name}:{world}");
    }
    internal unsafe struct InfoProxyDetail
    {
        public static InfoProxyDetail* Instance() => Fake.Agent<InfoProxyDetail>();
        public void RequestDetailData(ulong id, bool show) => Fake.Calls.Add($"detail:{id}");
    }
}
namespace FFXIVClientStructs.FFXIV.Client.System.String
{
    [Flags] internal enum AllowedEntities { UppercaseLetters=1, LowercaseLetters=2, Numbers=4, SpecialCharacters=8, OtherCharacters=16, CJK=32, Payloads=64 }
    internal unsafe struct Utf8String
    {
        private GCHandle bytes;
        public static int Alive;
        public static Utf8String* FromSequence(byte[] data)
        {
            var p = Fake.New<Utf8String>();
            p->bytes = GCHandle.Alloc(data.ToArray());
            Alive++;
            return p;
        }
        public ReadOnlySpan<byte> AsSpan() => (byte[])bytes.Target!;
        public void SanitizeString(AllowedEntities flags, void* unused)
        {
            if (Fake.AlterText) ((byte[])bytes.Target!)[0] = 0;
        }
        public void Dtor(bool free)
        {
            bytes.Free();
            Alive--;
            fixed (Utf8String* ptr = &this) Fake.Free(ptr);
        }
    }
}
namespace FFXIVClientStructs.FFXIV.Client.UI
{
    internal unsafe struct UIModule
    {
        public static UIModule* Instance() => Fake.Agent<UIModule>();
        public void ProcessChatBoxEntry(Utf8String* s, nint unused, bool save)
        {
            Fake.Calls.Add(Encoding.UTF8.GetString(s->AsSpan()));
            if (Fake.FailAfterSend) throw new InvalidOperationException("Simulated native failure");
        }
    }
}
// Markers make payload order observable. These are deliberately not the game's wire encoding.
namespace Dalamud.Game.Text.SeStringHandling
{
    internal record SeString(string Text)
    {
        public static SeString CreateItemLink(uint id, Dalamud.Utility.ItemKind kind) => new($"[item:{id}:{kind}]");
        public byte[] Encode() => Encoding.UTF8.GetBytes(Text);
    }
}
namespace Dalamud.Game.Text.SeStringHandling.Payloads
{
    internal record AutoTranslatePayload(uint Group, uint Key)
    {
        public byte[] Encode() => Encoding.UTF8.GetBytes($"[phrase:{Group}:{Key}]");
    }
}
