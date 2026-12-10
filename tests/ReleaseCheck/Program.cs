// Release check: reads a built PrimeChat.dll (or the release latest.zip) and fails on what a public build must not hold.
// Run: dotnet run --project tests/ReleaseCheck -- <path to latest.zip or PrimeChat.dll>
// Exit 0 = PASS, 1 = FAIL, 2 = could not read the file.
//
// Why: the DLL carries its debug file (portable PDB) inside, deflate-compressed. Its document table lists the source
// files by full path, so a build without ContinuousIntegrationBuild puts the builder's drive and user folder in the
// DLL, and a plain byte search of the DLL does not see it. This unpacks the debug file and reads the names.
using System.IO.Compression;
using System.Reflection.Metadata;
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

    private static int Main(string[] args)
    {
        if (args.Length != 1) { Console.Error.WriteLine("usage: ReleaseCheck <latest.zip | PrimeChat.dll>"); return 2; }
        byte[] dll;
        try { dll = ReadDll(args[0]); }
        catch (Exception ex) { Console.Error.WriteLine("cannot read " + args[0] + ": " + ex.Message); return 2; }

        var problems = new List<string>();
        using var pe = new PEReader(new MemoryStream(dll));
        var md = pe.GetMetadataReader();

        foreach (var h in md.AssemblyReferences)
        {
            var name = md.GetString(md.GetAssemblyReference(h).Name);
            if (ForbiddenAssemblies.Contains(name, StringComparer.OrdinalIgnoreCase)) problems.Add("references dev-only assembly " + name);
        }

        var embedded = pe.ReadDebugDirectory().Where(e => e.Type == DebugDirectoryEntryType.EmbeddedPortablePdb).ToList();
        var codeView = pe.ReadDebugDirectory().Where(e => e.Type == DebugDirectoryEntryType.CodeView).ToList();
        foreach (var cv in codeView)
        {
            var path = pe.ReadCodeViewDebugDirectoryData(cv).Path;
            Console.WriteLine("debug file name: " + path);
            if (LocalPath.IsMatch(path)) problems.Add("debug file name is a local path");
        }

        if (embedded.Count == 0) Console.WriteLine("embedded debug file: none");
        foreach (var e in embedded)
        {
            using var provider = pe.ReadEmbeddedPortablePdbDebugDirectoryData(e);
            var pdb = provider.GetMetadataReader();
            int docs = 0, local = 0;
            string? firstLocal = null;
            foreach (var dh in pdb.Documents)
            {
                docs++;
                var name = pdb.GetString(pdb.GetDocument(dh).Name);
                if (!LocalPath.IsMatch(name)) continue;
                local++;
                firstLocal ??= name;
            }
            Console.WriteLine($"embedded debug file: {docs} source documents, {local} with a drive letter, UNC or Users folder");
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

        if (problems.Count == 0) { Console.WriteLine("PASS"); return 0; }
        foreach (var p in problems) Console.WriteLine("FAIL: " + p);
        return 1;
    }

    private static byte[] ReadDll(string path)
    {
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return File.ReadAllBytes(path);
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.Entries.SingleOrDefault(x => x.FullName == "PrimeChat.dll") ?? throw new InvalidDataException("no PrimeChat.dll in the zip");
        using var s = entry.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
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
