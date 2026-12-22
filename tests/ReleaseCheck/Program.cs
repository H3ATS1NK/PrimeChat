// Release check: reads a built PrimeChat.dll (or the release latest.zip) and fails on what a public build must not hold.
// Run: dotnet run --project tests/ReleaseCheck -- <path to latest.zip or PrimeChat.dll> [--names <file> | --no-names]
// Exit 0 = PASS, 1 = FAIL, 2 = could not read the file.
//
// Why: the DLL carries its debug file (portable PDB) inside, deflate-compressed. Its document table lists the source
// files by full path, so a build without ContinuousIntegrationBuild puts the builder's drive and user folder in the
// DLL, and a plain byte search of the DLL does not see it. This unpacks the debug file and reads the names.
//
// Private terms (names that must never ship): read from a LOCAL, git-ignored file, never from this repository:
//   --names <file>, else the environment variable PRIMECHAT_PRIVATE_NAMES, else the first ".private-names.txt" in
//   the folder of the checked file or a folder above it. No file found = FAIL (--no-names skips this part).
// One entry per line; blank lines and lines starting with # are ignored:
//   some name       plain term: substring, any case; a space also matches "", "_", "-" or "."
//   word:Term       whole word only, case-sensitive (a world name that is also a common word)
//   ignore:Phrase   a harmless phrase containing a term; blanked out before matching (case-sensitive)
// Hits print as "private term #N" (N = the entry's line among the terms); a term is never printed.
// Searched: every file in the zip as UTF-8 and UTF-16, the unpacked debug file and the source text embedded in it.
// Whole-word terms skip the DLL's identifier heap (type and member names from the game's own structs, such as a
// field called like a world), but not its string literals.
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;

internal static class Program
{
    // a drive letter ("C:\", "d:/"), a UNC path ("\\server"), or a Users folder anywhere in a name
    private static readonly Regex LocalPath = new(@"^[A-Za-z]:[\\/]|^\\\\|[\\/]Users[\\/]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // dev-only parts: never referenced by a release build
    private static readonly string[] ForbiddenAssemblies =
        { "System.IO.Pipes", "System.IO.Pipes.AccessControl", "PresentationFramework", "PresentationCore", "WindowsBase", "System.Xaml" };

    private static readonly Guid CompilationOptionsGuid = new("B5FEEC05-8CD0-4A83-96DA-466284BB4BD8");
    private static readonly Guid EmbeddedSourceGuid = new("0E8A571B-6926-466E-B4AD-8AB04611F5FE");

    private sealed record Term(int Number, Regex Pattern, bool Word);

    private static int Main(string[] args)
    {
        string? input = null, namesArg = null;
        var noNames = false;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--names" && i + 1 < args.Length) namesArg = args[++i];
            else if (args[i] == "--no-names") noNames = true;
            else if (input == null) input = args[i];
            else input = "";
        }
        if (string.IsNullOrEmpty(input)) { Console.Error.WriteLine("usage: ReleaseCheck <latest.zip | PrimeChat.dll> [--names <file> | --no-names]"); return 2; }

        Dictionary<string, byte[]> files;
        try { files = ReadFiles(input); }
        catch (Exception ex) { Console.Error.WriteLine("cannot read " + input + ": " + ex.Message); return 2; }
        if (!files.TryGetValue("PrimeChat.dll", out var dll)) { Console.Error.WriteLine("no PrimeChat.dll in " + input); return 2; }

        var problems = new List<string>();
        using var pe = new PEReader(new MemoryStream(dll));
        var md = pe.GetMetadataReader();

        foreach (var h in md.AssemblyReferences)
        {
            var name = md.GetString(md.GetAssemblyReference(h).Name);
            if (ForbiddenAssemblies.Contains(name, StringComparer.OrdinalIgnoreCase)) problems.Add("references dev-only assembly " + name);
        }

        // Look for field/property accesses in the actual package. A native tell callback
        // forwards its arguments unchanged and needs no account ID member reference.
        foreach (var handle in md.MemberReferences)
        {
            var name = md.GetString(md.GetMemberReference(handle).Name);
            if (name.Equals("AccountId", StringComparison.OrdinalIgnoreCase)
                || name.Equals("get_AccountId", StringComparison.OrdinalIgnoreCase))
                problems.Add("references an account ID field or property");
        }
        foreach (var handle in md.TypeReferences)
            if (md.GetString(md.GetTypeReference(handle).Name) == "AgentMutelist")
                problems.Add("references the direct mute list agent");

        var debugDir = pe.ReadDebugDirectory();
        foreach (var cv in debugDir.Where(e => e.Type == DebugDirectoryEntryType.CodeView))
        {
            var path = pe.ReadCodeViewDebugDirectoryData(cv).Path;
            Console.WriteLine("debug file name: " + (LocalPath.IsMatch(path) ? Mask(path) : path));
            if (LocalPath.IsMatch(path)) problems.Add("debug file name is a local path");
        }

        // texts to search for private terms: (where, text, is it the DLL with its identifier heap blanked)
        var texts = new List<(string Where, string Text, bool WordOnly)>();
        foreach (var (name, bytes) in files) AddDecoded(texts, name, name == "PrimeChat.dll" ? BlankIdentifierHeap(dll, pe, md, out _) : bytes, false);
        AddDecoded(texts, "PrimeChat.dll identifiers", dll, true); // plain terms also see the identifiers

        var embedded = debugDir.Where(e => e.Type == DebugDirectoryEntryType.EmbeddedPortablePdb).ToList();
        if (embedded.Count == 0) Console.WriteLine("embedded debug file: none");
        foreach (var e in embedded)
        {
            AddDecoded(texts, "embedded debug file", UnpackEmbeddedPdb(dll, e), false);
            using var provider = pe.ReadEmbeddedPortablePdbDebugDirectoryData(e);
            var pdb = provider.GetMetadataReader();
            int docs = 0, local = 0, sources = 0;
            string? firstLocal = null;
            foreach (var dh in pdb.Documents)
            {
                docs++;
                var name = pdb.GetString(pdb.GetDocument(dh).Name);
                foreach (var ch in pdb.GetCustomDebugInformation(dh))
                {
                    var cdi = pdb.GetCustomDebugInformation(ch);
                    if (pdb.GetGuid(cdi.Kind) != EmbeddedSourceGuid) continue;
                    sources++;
                    texts.Add(("embedded source " + (LocalPath.IsMatch(name) ? Mask(name) : name), Encoding.UTF8.GetString(UnpackEmbeddedSource(pdb.GetBlobBytes(cdi.Value))), false));
                }
                if (!LocalPath.IsMatch(name)) continue;
                local++;
                firstLocal ??= name;
            }
            Console.WriteLine($"embedded debug file: {docs} source documents, {local} with a drive letter, UNC or Users folder; {sources} embedded source texts");
            // print the shape only: never the user name itself
            if (firstLocal != null) problems.Add($"{local} of {docs} source paths are local paths (first starts with \"{Mask(firstLocal)}\")");

            foreach (var ch in pdb.GetCustomDebugInformation(EntityHandle.ModuleDefinition))
            {
                var cdi = pdb.GetCustomDebugInformation(ch);
                if (pdb.GetGuid(cdi.Kind) != CompilationOptionsGuid) continue;
                var options = ReadOptions(pdb.GetBlobBytes(cdi.Value));
                if (options.TryGetValue("define", out var defines))
                {
                    Console.WriteLine("compile defines: " + defines);
                    if (defines.Split(',').Any(d => d.Trim() == "PRIMECHAT_DEV")) problems.Add("built with the dev define");
                }
            }
        }

        // the plain byte search too (UTF-8 and UTF-16), for strings outside the debug file
        foreach (var enc in new Encoding[] { Encoding.UTF8, Encoding.Unicode })
            if (IndexOf(dll, enc.GetBytes(":\\Users\\")) >= 0 || IndexOf(dll, enc.GetBytes(":/Users/")) >= 0)
                problems.Add("a Users path in the DLL bytes (" + enc.WebName + ")");

        if (noNames) Console.WriteLine("private terms: not checked (--no-names)");
        else CheckPrivateTerms(input, namesArg, texts, problems);

        if (problems.Count == 0) { Console.WriteLine("PASS"); return 0; }
        foreach (var p in problems) Console.WriteLine("FAIL: " + p);
        return 1;
    }

    private static void CheckPrivateTerms(string input, string? namesArg, List<(string Where, string Text, bool WordOnly)> texts, List<string> problems)
    {
        var file = namesArg ?? Environment.GetEnvironmentVariable("PRIMECHAT_PRIVATE_NAMES");
        if (string.IsNullOrEmpty(file))
            for (var d = Path.GetDirectoryName(Path.GetFullPath(input)); d != null && file == null; d = Path.GetDirectoryName(d))
                if (File.Exists(Path.Combine(d, ".private-names.txt"))) file = Path.Combine(d, ".private-names.txt");
        if (string.IsNullOrEmpty(file) || !File.Exists(file))
        {
            problems.Add("no private-names file found (give --names <file>, or --no-names to skip)");
            return;
        }

        var terms = new List<Term>();
        var ignores = new List<string>();
        var n = 0;
        foreach (var raw in File.ReadAllLines(file))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.StartsWith("ignore:", StringComparison.Ordinal)) { ignores.Add(line["ignore:".Length..]); continue; }
            n++;
            if (line.StartsWith("word:", StringComparison.Ordinal))
            {
                var w = line["word:".Length..];
                terms.Add(new Term(n, new Regex(@"(?<![\p{L}\p{N}_])" + Regex.Escape(w) + @"(?![\p{L}\p{N}_])", RegexOptions.CultureInvariant), true));
            }
            else
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape);
                terms.Add(new Term(n, new Regex(string.Join(@"[ _\-.]?", parts), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), false));
            }
        }
        var plain = terms.Count(t => !t.Word);
        Console.WriteLine($"private terms: {terms.Count} ({plain} plain, {terms.Count - plain} whole-word), {ignores.Count} ignore phrases, {texts.Count} texts searched");
        if (plain == 0) problems.Add("the private-names file has no plain term (character name)");

        foreach (var (where, text0, identifiersOnly) in texts)
        {
            var text = text0;
            foreach (var ig in ignores) text = text.Replace(ig, new string(' ', ig.Length), StringComparison.Ordinal);
            foreach (var t in terms)
            {
                if (identifiersOnly && t.Word) continue; // whole-word terms do not look at identifiers
                var m = t.Pattern.Match(text);
                if (!m.Success) continue;
                // the text around the hit with every term masked, printable characters only: shows where, never what
                var from = Math.Max(0, m.Index - 30);
                var around = text.Substring(from, Math.Min(text.Length, m.Index + m.Length + 30) - from);
                foreach (var t2 in terms) around = t2.Pattern.Replace(around, "[term]");
                around = new string(around.Select(c => c >= ' ' && c < 0x7F ? c : '.').ToArray());
                problems.Add($"private term #{t.Number} ({(t.Word ? "whole-word" : "plain")}) found in {where}, {t.Pattern.Matches(text).Count} time(s); first: \"{around}\"");
            }
        }
    }

    /// <summary>The DLL with its #Strings heap (type, member and namespace names) zeroed.</summary>
    private static byte[] BlankIdentifierHeap(byte[] dll, PEReader pe, MetadataReader md, out int size)
    {
        var copy = (byte[])dll.Clone();
        var start = pe.PEHeaders.MetadataStartOffset + md.GetHeapMetadataOffset(HeapIndex.String);
        size = md.GetHeapSize(HeapIndex.String);
        Array.Clear(copy, start, size);
        return copy;
    }

    private static void AddDecoded(List<(string, string, bool)> texts, string where, byte[] bytes, bool identifiers)
    {
        texts.Add((where + " (UTF-8)", Encoding.UTF8.GetString(bytes), identifiers));
        texts.Add((where + " (UTF-16)", Encoding.Unicode.GetString(bytes), identifiers));
        if (bytes.Length > 1) texts.Add((where + " (UTF-16, odd offset)", Encoding.Unicode.GetString(bytes, 1, bytes.Length - 1), identifiers));
    }

    /// <summary>Embedded portable PDB data: "MPDB", uncompressed size, deflate stream.</summary>
    private static byte[] UnpackEmbeddedPdb(byte[] dll, DebugDirectoryEntry e)
    {
        var size = BitConverter.ToInt32(dll, e.DataPointer + 4);
        using var z = new DeflateStream(new MemoryStream(dll, e.DataPointer + 8, e.DataSize - 8), CompressionMode.Decompress);
        var buf = new byte[size];
        z.ReadExactly(buf);
        return buf;
    }

    /// <summary>Embedded source blob: int32 (0 = stored as is, else the uncompressed size of the deflate data that follows).</summary>
    private static byte[] UnpackEmbeddedSource(byte[] blob)
    {
        var size = BitConverter.ToInt32(blob, 0);
        if (size == 0) return blob[4..];
        using var z = new DeflateStream(new MemoryStream(blob, 4, blob.Length - 4), CompressionMode.Decompress);
        var buf = new byte[size];
        z.ReadExactly(buf);
        return buf;
    }

    private static Dictionary<string, byte[]> ReadFiles(string path)
    {
        var d = new Dictionary<string, byte[]>();
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { d["PrimeChat.dll"] = File.ReadAllBytes(path); return d; }
        using var zip = ZipFile.OpenRead(path);
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/')) continue;
            using var s = entry.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            d[entry.FullName] = ms.ToArray();
        }
        return d;
    }

    /// <summary>"C:\Users\name\x\y.cs" -> "C:\Users\...": enough to see the kind of path, never the name.</summary>
    private static string Mask(string path)
    {
        var m = Regex.Match(path, @"^(?:[A-Za-z]:[\\/]|\\\\)?(?:[^\\/]*[\\/])??(?:Users[\\/])?", RegexOptions.IgnoreCase);
        return (m.Success ? m.Value : "") + "...";
    }

    /// <summary>Compilation options blob: pairs of null-terminated UTF-8 strings.</summary>
    private static Dictionary<string, string> ReadOptions(byte[] blob)
    {
        var parts = Encoding.UTF8.GetString(blob).Split('\0');
        var d = new Dictionary<string, string>();
        for (var i = 0; i + 1 < parts.Length; i += 2) d[parts[i]] = parts[i + 1];
        return d;
    }

    private static int IndexOf(byte[] hay, byte[] needle)
    {
        for (var i = 0; i <= hay.Length - needle.Length; i++)
        {
            var j = 0;
            while (j < needle.Length && hay[i + j] == needle[j]) j++;
            if (j == needle.Length) return i;
        }
        return -1;
    }
}
