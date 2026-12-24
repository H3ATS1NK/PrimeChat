using System;
using System.Collections.Generic;
using Lumina.Excel.Sheets;
using PrimeChat.Core;

namespace PrimeChat.Game;

/// <summary>
/// The placeholders the game's Link writes into its chat box, in the client's language, from the game's own
/// TextCommandParam sheet (rows 1096/1097 item, 1048 flag, 1042/1043 quest, 1114/1115 status, 1120/1121 Party Finder;
/// the English text of each, "&lt;item&gt;" ..., is always included as well). Read once, on first use (framework thread).
/// </summary>
internal static class GameLinkWords
{
    private static readonly uint[] ItemRows = { 1096, 1097 };
    private const uint FlagRow = 1048;
    private static readonly uint[] LinkRows = { 1096, 1097, 1048, 1042, 1043, 1114, 1115, 1120, 1121 };
    private static string[]? agentOnly;
    public static IReadOnlyList<string> AgentOnly
    {
        get
        {
            Load();
            return agentOnly ??= Array.FindAll(links!, word => Array.IndexOf(flag!, word) < 0 && Array.IndexOf(item!, word) < 0);
        }
    }

    private static string[]? nativeOnly;
    public static IReadOnlyList<string> NativeOnly
    {
        get
        {
            Load();
            return nativeOnly ??= Array.FindAll(links!, word => Array.IndexOf(flag!, word) < 0);
        }
    }

    private static string[]? item;
    private static string[]? flag;
    private static string[]? links;

    public static IReadOnlyList<string> Item { get { Load(); return item!; } }
    public static IReadOnlyList<string> Flag { get { Load(); return flag!; } }
    public static IReadOnlyList<string> Links { get { Load(); return links!; } }

    private static void Load()
    {
        if (item != null && flag != null && links != null) return;
        var its = new List<string>(GameBox.EnglishItem);
        var fl = new List<string>(GameBox.EnglishFlag);
        var all = new List<string>(GameBox.EnglishLinks);
        try
        {
            var sheet = Svc.Data.GetExcelSheet<TextCommandParam>();
            foreach (var id in LinkRows)
            {
                if (!sheet.TryGetRow(id, out var row)) continue;
                var w = row.Param.ExtractText().Trim();
                if (w.Length < 3 || w[0] != '<' || w[^1] != '>') continue;
                if (!all.Exists(x => string.Equals(x, w, StringComparison.OrdinalIgnoreCase))) all.Add(w);
                if (id == FlagRow && !fl.Exists(x => string.Equals(x, w, StringComparison.OrdinalIgnoreCase))) fl.Add(w);
                if (Array.IndexOf(ItemRows, id) >= 0 && !its.Exists(x => string.Equals(x, w, StringComparison.OrdinalIgnoreCase))) its.Add(w);
            }
        }
        catch (Exception ex) { BridgeLog.Warn(ex, "read the game's link placeholders (English ones are used)"); }
        item = its.ToArray();
        flag = fl.ToArray();
        links = all.ToArray();
    }
}
