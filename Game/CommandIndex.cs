using System;
using System.Collections.Generic;
using Lumina.Excel.Sheets;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>Loads game TextCommand entries once off-thread and combines them with Dalamud's live plugin commands.</summary>
internal sealed class CommandIndex
{
    private volatile CommandEntry[] gameEntries = Array.Empty<CommandEntry>();
    private CommandCompleter? cached;
    private int cachedPluginCount = -1;

    public void StartLoad()
    {
        System.Threading.Tasks.Task.Run(() =>
        {
            try { gameEntries = LoadGameCommands(); }
            catch (Exception ex) { BridgeLog.Warn(ex, "text command sheet"); }
        });
    }

    public void Search(string query, List<CommandEntry> into, int max = 20)
    {
        GetCompleter().Search(query, into, max);
    }

    private CommandCompleter GetCompleter()
    {
        IReadOnlyDictionary<string, Dalamud.Game.Command.IReadOnlyCommandInfo>? pluginCmds = null;
        try { pluginCmds = Svc.Commands.Commands; }
        catch { /* unavailable in tests/shutdown */ }
        var pCount = pluginCmds?.Count ?? 0;
        var g = gameEntries;
        if (cached != null && cachedPluginCount == pCount && g.Length > 0) return cached;

        var list = new List<CommandEntry>(g.Length + pCount);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in g)
        {
            if (seen.Add(e.Command)) list.Add(e);
        }
        if (pluginCmds != null)
        {
            foreach (var kv in pluginCmds)
            {
                var cmd = (kv.Key ?? "").Trim();
                if (cmd.Length == 0) continue;
                if (!cmd.StartsWith('/')) cmd = "/" + cmd;
                if (!seen.Add(cmd)) continue;
                var help = "";
                try { help = CommandCompleter.FirstLine(kv.Value.HelpMessage); } catch { }
                list.Add(new CommandEntry(cmd, "", "", help, IsPlugin: true));
            }
        }
        cachedPluginCount = pCount;
        return cached = new CommandCompleter(list);
    }

    private static CommandEntry[] LoadGameCommands()
    {
        var sheet = Svc.Data.GetExcelSheet<TextCommand>();
        if (sheet == null) return Array.Empty<CommandEntry>();
        var list = new List<CommandEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in sheet)
        {
            var cmd = row.Command.ExtractText().Trim();
            if (cmd.Length == 0 || !cmd.StartsWith('/')) continue;
            if (!seen.Add(cmd)) continue;
            var shortCmd = row.ShortCommand.ExtractText().Trim();
            var alias = row.Alias.ExtractText().Trim();
            var desc = CommandCompleter.FirstLine(row.Description.ExtractText());
            list.Add(new CommandEntry(cmd, shortCmd, alias, desc, IsPlugin: false));
        }
        return list.ToArray();
    }
}
