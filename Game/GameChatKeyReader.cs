// Framework thread. The player's own keys for the game's chat keybinds (Keybind > Chat), read from the game by name
// every few seconds, so Prime Chat's windows honour them while they have the keyboard (Core/GameChatKeys.cs). Reads only.
using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using PrimeChat.Core;

namespace PrimeChat.Game;

internal sealed unsafe class GameChatKeyReader
{
    private const long RefreshMs = 5000;
    private const int ShiftBit = 1, CtrlBit = 2, AltBit = 4; // the game's KeyModifierFlag

    private volatile IReadOnlyList<GameChatKey> keys = Array.Empty<GameChatKey>();
    private long readAt = long.MinValue / 2;
    private bool warned;

    /// <summary>The binds as last read (empty until the first read, or when the game could not be read). Any thread.</summary>
    public IReadOnlyList<GameChatKey> Keys => keys;

    /// <summary>For diag.txt: how many keys are bound to chat commands.</summary>
    public int Count => keys.Count;

    public void Update(bool loggedIn, long now)
    {
        if (!loggedIn || now - readAt < RefreshMs) return;
        readAt = now;
        try
        {
            var input = UIInputData.Instance();
            if (input == null) return;
            var list = new List<GameChatKey>();
            foreach (var command in GameChatKeys.Commands)
            {
                var name = Utf8String.FromString(command.Name);
                if (name == null) continue;
                try
                {
                    Keybind bind = default;
                    input->GetKeybindByName(name, &bind);
                    for (var i = 0; i < 2; i++)
                    {
                        var setting = bind.KeySettings[i];
                        var vk = (int)setting.Key;
                        if (vk == 0) continue;
                        var mod = (int)setting.KeyModifier;
                        list.Add(new GameChatKey(vk, (mod & CtrlBit) != 0, (mod & ShiftBit) != 0, (mod & AltBit) != 0, command));
                    }
                }
                finally { name->Dtor(true); }
            }
            keys = list.AsReadOnly();
        }
        catch (Exception ex)
        {
            keys = Array.Empty<GameChatKey>(); // the default letters apply
            if (!warned) { warned = true; BridgeLog.Warn(ex, "read the game's chat keybinds"); }
        }
    }
}
