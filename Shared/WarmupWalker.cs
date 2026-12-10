// WarmupWalker: compiles (JITs) the methods a plugin's entry points really call, on a background thread, in the order a
// call would first reach them. Self-contained: it uses only the .NET base library (System.Reflection,
// System.Reflection.Metadata, System.Runtime.CompilerServices), so any plugin can compile this one file in as it is.
// Written for Prime Guide, 2026-12-09 (piece M round 3); how to use it: WARMUP_WALKER.md beside this file.
//
// Why: a plugin assembly is JITted afresh on every load (collectible), so the first update and the first draw after a load
// compile hundreds of methods on the game thread (Prime Guide measured 132 ms and 92 ms frames). Compiling the right
// methods first, before the game thread needs them, removes that.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.CompilerServices;
using System.Threading;

namespace PrimeShared;

/// <summary>What to walk, how far, and what to leave alone.</summary>
internal sealed class WarmupWalkOptions
{
    /// <summary>Where the walk starts, in this order (the first is compiled first).</summary>
    public IReadOnlyList<MethodBase> Entries = Array.Empty<MethodBase>();

    /// <summary>The assemblies whose methods are followed into (normally only the plugin's own). Library methods these call
    /// (generic instances included) are compiled one hop from them, never followed into.</summary>
    public IReadOnlyCollection<Assembly> Assemblies = Array.Empty<Assembly>();

    /// <summary>
    /// Assemblies whose load contexts count as "already loaded" besides the walked assembly's own and the default one: pass
    /// one assembly of the host (a Dalamud plugin passes typeof(IDalamudPluginInterface).Assembly), so calls into the host
    /// and the libraries it loaded for itself are compiled. A previous hot reload's copies of the plugin's own lazily loaded
    /// DLLs live in that load's (unloading) context, which is none of these, so they never count.
    /// </summary>
    public IReadOnlyCollection<Assembly> TrustedContextAnchors = Array.Empty<Assembly>();

    public CancellationToken Cancel;

    /// <summary>The walk stops when this much time has passed (the rest is returned in <see cref="WarmupWalkResult.Remaining"/>).</summary>
    public TimeSpan TimeBudget = TimeSpan.MaxValue;

    /// <summary>The walk stops after this many compiled methods (instances included).</summary>
    public int MethodBudget = int.MaxValue;

    /// <summary>A reason to leave a method alone (not compiled, not followed), or null to walk it.</summary>
    public Func<MethodBase, string?>? Skip = null; // explicit: a plugin that sets no Skip (Prime Chat) gets no CS0649

    /// <summary>False: a dry run: lists what would be compiled (Order) and skipped (SkippedCounts), compiles nothing.</summary>
    public bool Compile = true;

    /// <summary>
    /// round 6 2026-12-09: a static method or constructor of a type with a PRECISE static constructor (a static constructor
    /// and no beforefieldinit) can run that static constructor when it is compiled, here on the walker's thread. A static
    /// constructor that reads game memory or throws there poisons the type for the session. Own types: compiled unless this is
    /// false (decide per plugin: true only if no own static constructor touches game memory, host services or UI).
    /// </summary>
    public bool CompileOwnPreciseStaticConstructors = true;

    /// <summary>The same for library types: skipped by default ("library precise static constructor").</summary>
    public bool CompileLibraryPreciseStaticConstructors = false;

    /// <summary>Methods this many calls or fewer from an entry (0 = the entries) are compiled even past the budgets: the
    /// minimum a caller wants before it lets its update run. -1: the budgets apply to everything.</summary>
    public int MustDepth = -1;

    /// <summary>Shared between walks (optional): methods already compiled are not compiled or followed again, and every method
    /// this walk compiles is added. Lets a second walk continue a first one's <see cref="WarmupWalkResult.Remaining"/>.</summary>
    public HashSet<MethodBase>? Done;
}

/// <summary>What a walk did.</summary>
internal sealed class WarmupWalkResult
{
    public int MethodsCompiled, InstancesCompiled, Failed, Unresolved;
    /// <summary>round 6 2026-12-09: up to 3 names each: compiles that threw, call tokens that did not resolve.</summary>
    public readonly List<string> FailedNames = new(), UnresolvedNames = new();
    public TimeSpan Elapsed;
    public bool BudgetStopped, Cancelled;
    /// <summary>Every method compiled (or found, in a dry run), in order.</summary>
    public readonly List<MethodBase> Order = new();
    /// <summary>How many of <see cref="Order"/> were within <see cref="WarmupWalkOptions.MustDepth"/>.</summary>
    public int WithinMustDepth;
    /// <summary>Found but not compiled because the budget ran out, in the order they would have come.</summary>
    public readonly List<MethodBase> Remaining = new();
    public readonly Dictionary<string, int> SkippedCounts = new();
    /// <summary>Library (foreign) methods compiled one hop from the walked code, per assembly (generic instances included).</summary>
    public readonly Dictionary<string, int> ForeignCompiled = new();
    public readonly Dictionary<string, List<string>> SkippedExamples = new();

    internal void Skipped(string why, MethodBase m)
    {
        SkippedCounts[why] = SkippedCounts.GetValueOrDefault(why) + 1;
        if (!SkippedExamples.TryGetValue(why, out var l)) SkippedExamples[why] = l = new();
        if (l.Count < 3) l.Add(WarmupWalker.Name(m));
    }

    public string Describe() =>
        $"{MethodsCompiled} methods + {InstancesCompiled} generic instances in {Elapsed.TotalMilliseconds:0} ms"
        + (BudgetStopped ? $", budget reached ({Remaining.Count} left)" : "") + (Cancelled ? ", cancelled" : "") + Problems()
        + (SkippedCounts.Count > 0 ? "; skipped " + string.Join(", ", SkippedCounts.Select(k => $"{k.Value} {k.Key}")) : "");

    /// <summary>", 2 failed (A.B, C.D), 1 unresolved in (E.F)" or "".</summary>
    public string Problems() =>
        (Failed > 0 ? $", {Failed} failed ({string.Join(", ", FailedNames)})" : "") + (Unresolved > 0 ? $", {Unresolved} calls unresolved in ({string.Join(", ", UnresolvedNames)})" : "");

    /// <summary>"foreign: Dalamud 410, Lumina 220 compiled; 12 skipped (PrimeNav)": per assembly, largest first, short.</summary>
    public string DescribeForeign()
    {
        var comp = string.Join(", ", ForeignCompiled.OrderByDescending(k => k.Value).Take(5).Select(k => $"{k.Key} {k.Value}"));
        var notLoaded = SkippedCounts.Where(k => k.Key.StartsWith("calls into ", StringComparison.Ordinal)).OrderByDescending(k => k.Value).ToList();
        return $"foreign compiled: {(comp.Length > 0 ? comp : "none")}" + (ForeignCompiled.Count > 5 ? $" +{ForeignCompiled.Count - 5} more" : "")
               + (notLoaded.Count > 0 ? "; not loaded, skipped: " + string.Join(", ", notLoaded.Take(4).Select(k => $"{k.Key.Substring(11).Replace(" (not loaded)", "")} {k.Value}")) : "");
    }
}

internal static class WarmupWalker
{
    /// <summary>
    /// Breadth-first from the entries: a method is compiled, then the methods its IL calls (call, callvirt, newobj, ldftn,
    /// ldvirtftn: lambdas and local functions included) are queued behind everything already found, so the order is by call
    /// depth. Never resolves a call whose types live in an assembly that is not loaded yet (see WARMUP_WALKER.md).
    /// </summary>
    public static WarmupWalkResult Walk(WarmupWalkOptions o)
    {
        var res = new WarmupWalkResult();
        var sw = Stopwatch.StartNew();
        var walkable = new HashSet<Assembly>(o.Assemblies);
        var seen = new HashSet<MethodBase>();
        var done = o.Done ?? new HashSet<MethodBase>();
        var queue = new Queue<(MethodBase M, int Depth)>();
        foreach (var e in o.Entries) if (e != null && seen.Add(e)) queue.Enqueue((e, 0));
        var readers = new Dictionary<Module, Scope?>();
        while (queue.Count > 0)
        {
            if (o.Cancel.IsCancellationRequested) { res.Cancelled = true; break; }
            // the budgets stop the walk only past MustDepth (breadth-first: once the next one is deeper, all the rest are)
            if ((sw.Elapsed >= o.TimeBudget || res.MethodsCompiled + res.InstancesCompiled >= o.MethodBudget)
                && (o.MustDepth < 0 || queue.Peek().Depth > o.MustDepth))
            {
                res.BudgetStopped = true;
                res.Remaining.AddRange(queue.Select(q => q.M));
                break;
            }
            var (m, depth) = queue.Dequeue();
            if (done.Contains(m)) continue;
            var own = walkable.Contains(m.Module.Assembly);
            if (WhyNot(m, o, own) is { } why) { res.Skipped(why, m); continue; }
            var instance = IsInstance(m);
            if (o.Compile)
            {
                try
                {
                    if (instance) RuntimeHelpers.PrepareMethod(m.MethodHandle, Instantiation(m));
                    else RuntimeHelpers.PrepareMethod(m.MethodHandle);
                }
                catch { res.Failed++; if (res.FailedNames.Count < 3) res.FailedNames.Add(Name(m)); continue; }
            }
            if (!own)
            {
                res.InstancesCompiled++;
                var an = m.Module.Assembly.GetName().Name ?? "?";
                res.ForeignCompiled[an] = res.ForeignCompiled.GetValueOrDefault(an) + 1;
            }
            else res.MethodsCompiled++;
            res.Order.Add(m);
            done.Add(m);
            if (depth <= o.MustDepth) res.WithinMustDepth++;
            if (!own) continue; // library code: compiled one hop from ours, never followed into
            if (!readers.TryGetValue(m.Module, out var scope)) readers[m.Module] = scope = Scope.For(m.Module, o.TrustedContextAnchors);
            foreach (var c in Callees(m, scope, res))
            {
                if (!done.Contains(c) && seen.Add(c)) queue.Enqueue((c, depth + 1));
            }
        }
        res.Elapsed = sw.Elapsed;
        return res;
    }

    public static string Name(MethodBase m) => $"{m.DeclaringType?.FullName}.{m.Name}";

    private static string? WhyNot(MethodBase m, WarmupWalkOptions o, bool own)
    {
        try
        {
            if ((m.IsStatic || m is ConstructorInfo) && m.DeclaringType is { } dt && dt.TypeInitializer != null
                && (dt.Attributes & TypeAttributes.BeforeFieldInit) == 0
                && !(own ? o.CompileOwnPreciseStaticConstructors : o.CompileLibraryPreciseStaticConstructors))
                return own ? "own precise static constructor" : "library precise static constructor";
            if (m.IsAbstract) return "abstract or interface";
            if (m.ContainsGenericParameters) return "open generic";
            if ((m.Attributes & MethodAttributes.PinvokeImpl) != 0) return "native";
            if ((m.MethodImplementationFlags & (MethodImplAttributes.InternalCall | MethodImplAttributes.Runtime)) != 0) return "runtime-made (delegate, internal call)";
            if (m.DeclaringType is { } t && typeof(Delegate).IsAssignableFrom(t)) return "runtime-made (delegate, internal call)";
            return o.Skip?.Invoke(m);
        }
        catch { return "unreadable"; }
    }

    private static bool IsInstance(MethodBase m) => m.IsGenericMethod || m.DeclaringType is { IsGenericType: true };

    private static RuntimeTypeHandle[] Instantiation(MethodBase m) =>
        (m.DeclaringType is { IsGenericType: true } t ? t.GetGenericArguments() : Type.EmptyTypes)
        .Concat(m.IsGenericMethod ? m.GetGenericArguments() : Type.EmptyTypes).Select(a => a.TypeHandle).ToArray();

    private static Dictionary<short, OpCode>? opCodes;

    private static IEnumerable<MethodBase> Callees(MethodBase m, Scope? scope, WarmupWalkResult res)
    {
        byte[]? il;
        try { il = m.GetMethodBody()?.GetILAsByteArray(); } catch { yield break; }
        if (il == null) yield break;
        opCodes ??= typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(f => (OpCode)f.GetValue(null)!).GroupBy(x => x.Value).ToDictionary(g => g.Key, g => g.First());
        Type[]? targs = null, margs = null;
        try { targs = m.DeclaringType is { IsGenericType: true } dt ? dt.GetGenericArguments() : null; } catch { }
        try { margs = m.IsGenericMethod ? m.GetGenericArguments() : null; } catch { }
        var i = 0;
        while (i < il.Length)
        {
            short v = il[i++];
            if (v == 0xFE && i < il.Length) v = (short)(0xFE00 | il[i++]);
            if (!opCodes.TryGetValue(v, out var op)) yield break;
            var size = op.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                // a corrupt (negative or huge) case count ends the read of this method instead of walking backwards
                OperandType.InlineSwitch => i + 4 <= il.Length && BitConverter.ToInt32(il, i) is var cases && cases >= 0 && cases <= (il.Length - i - 4) / 4 ? 4 + 4 * cases : il.Length,
                _ => 4,
            };
            if (op.OperandType == OperandType.InlineMethod && i + 4 <= il.Length)
            {
                var token = BitConverter.ToInt32(il, i);
                MethodBase? callee = null;
                if (scope != null && scope.WouldLoad(token) is { } asm) res.Skipped($"calls into {asm} (not loaded)", m);
                else if (scope == null && (token >> 24) != 0x06) { } // no metadata to check: only the module's own methods
                else try { callee = m.Module.ResolveMethod(token, targs, margs); }
                    catch { res.Unresolved++; if (res.UnresolvedNames.Count < 3 && !res.UnresolvedNames.Contains(Name(m))) res.UnresolvedNames.Add(Name(m)); }
                if (callee != null) yield return callee;
            }
            i += size;
        }
    }

    /// <summary>
    /// The module's metadata (read in place, nothing loaded): says whether resolving a call token would need an assembly that
    /// is not loaded yet (its type, its parameter types, or its generic arguments).
    /// </summary>
    private sealed class Scope
    {
        private readonly MetadataReader md;
        private readonly Dictionary<string, List<AssemblyName>> loaded = new(StringComparer.OrdinalIgnoreCase);

        private Scope(MetadataReader md, Assembly walked, IEnumerable<Assembly> anchors)
        {
            this.md = md;
            // loaded = in the walked assembly's own load context, the default one, or a trusted anchor's (the host's: Dalamud
            // loads itself and its libraries in its own context; round 4 counted those as "not loaded" and skipped ~1,600 calls).
            // Never "any context": after a hot reload a previous load's copy of a lazily loaded DLL sits in the old (unloading)
            // context under the same name, and resolving against it would load the DLL into this one. Matched by name, a
            // version at least the referenced one, and the same public key token.
            var contexts = new HashSet<System.Runtime.Loader.AssemblyLoadContext> { System.Runtime.Loader.AssemblyLoadContext.Default };
            foreach (var a in anchors.Prepend(walked))
                if (System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(a) is { } c) contexts.Add(c);
            foreach (var a in contexts.SelectMany(c => c.Assemblies))
            {
                var n = a.GetName();
                if (n.Name == null) continue;
                if (!loaded.TryGetValue(n.Name, out var l)) loaded[n.Name] = l = new();
                l.Add(n);
            }
        }

        public static unsafe Scope? For(Module module, IEnumerable<Assembly> anchors)
        {
            try { return module.Assembly.TryGetRawMetadata(out var blob, out var len) ? new Scope(new MetadataReader(blob, len), module.Assembly, anchors) : null; }
            catch { return null; }
        }

        /// <summary>The name of a not-loaded assembly the token needs, or null.</summary>
        public string? WouldLoad(int token)
        {
            try
            {
                var h = MetadataTokens.EntityHandle(token);
                return h.Kind switch
                {
                    HandleKind.MethodDefinition => null,
                    HandleKind.MemberReference => Member((MemberReferenceHandle)h),
                    HandleKind.MethodSpecification => Spec((MethodSpecificationHandle)h),
                    _ => "an unknown token kind",
                };
            }
            catch { return "unreadable metadata"; }
        }

        private string? Spec(MethodSpecificationHandle h)
        {
            var s = md.GetMethodSpecification(h);
            var inner = s.Method.Kind == HandleKind.MemberReference ? Member((MemberReferenceHandle)s.Method) : null;
            if (inner != null) return inner;
            foreach (var a in s.DecodeSignature(new Needs(this), null)) if (a != null) return a;
            return null;
        }

        private string? Member(MemberReferenceHandle h)
        {
            var r = md.GetMemberReference(h);
            var parent = r.Parent.Kind switch
            {
                HandleKind.TypeReference => OfReference((TypeReferenceHandle)r.Parent),
                HandleKind.TypeSpecification => md.GetTypeSpecification((TypeSpecificationHandle)r.Parent).DecodeSignature(new Needs(this), null),
                _ => null,
            };
            if (parent != null) return parent;
            if (r.GetKind() != MemberReferenceKind.Method) return null;
            var sig = r.DecodeMethodSignature(new Needs(this), null);
            return sig.ReturnType ?? sig.ParameterTypes.FirstOrDefault(p => p != null);
        }

        internal string? OfReference(TypeReferenceHandle h)
        {
            var t = md.GetTypeReference(h);
            switch (t.ResolutionScope.Kind)
            {
                case HandleKind.AssemblyReference:
                    var ar = md.GetAssemblyReference((AssemblyReferenceHandle)t.ResolutionScope);
                    var name = md.GetString(ar.Name);
                    return IsLoaded(ar, name) ? null : name;
                case HandleKind.TypeReference: return OfReference((TypeReferenceHandle)t.ResolutionScope); // nested type
                default: return null; // this module
            }
        }

        private bool IsLoaded(AssemblyReference ar, string name)
        {
            if (!loaded.TryGetValue(name, out var cands)) return false;
            // a reference WITH a public key (token) matches only a loaded assembly with the same key (token); a reference without
            // one (an unsigned reference) matches a loaded assembly of that name and at least that version, signed or not,
            // which is how the runtime's own binder treats it
            var key = ar.PublicKeyOrToken.IsNil ? Array.Empty<byte>() : md.GetBlobBytes(ar.PublicKeyOrToken);
            var fullKey = (ar.Flags & System.Reflection.AssemblyFlags.PublicKey) != 0;
            foreach (var c in cands)
            {
                if (c.Version != null && ar.Version != null && c.Version < ar.Version) continue;
                var have = (fullKey ? c.GetPublicKey() : c.GetPublicKeyToken()) ?? Array.Empty<byte>();
                if (key.Length == 0 || have.AsSpan().SequenceEqual(key)) return true;
            }
            return false;
        }

        internal string? OfSpec(TypeSpecificationHandle h) => md.GetTypeSpecification(h).DecodeSignature(new Needs(this), null);
    }

    /// <summary>Decodes a signature into "the first not-loaded assembly it names" (null: none).</summary>
    private sealed class Needs : ISignatureTypeProvider<string?, object?>
    {
        private readonly Scope s;
        public Needs(Scope s) => this.s = s;
        public string? GetArrayType(string? e, ArrayShape shape) => e;
        public string? GetByReferenceType(string? e) => e;
        public string? GetFunctionPointerType(MethodSignature<string?> sig) => sig.ReturnType ?? sig.ParameterTypes.FirstOrDefault(p => p != null);
        public string? GetGenericInstantiation(string? g, System.Collections.Immutable.ImmutableArray<string?> args) => g ?? args.FirstOrDefault(a => a != null);
        public string? GetGenericMethodParameter(object? c, int i) => null;
        public string? GetGenericTypeParameter(object? c, int i) => null;
        public string? GetModifiedType(string? mod, string? un, bool req) => un ?? mod;
        public string? GetPinnedType(string? e) => e;
        public string? GetPointerType(string? e) => e;
        public string? GetPrimitiveType(PrimitiveTypeCode c) => null;
        public string? GetSZArrayType(string? e) => e;
        public string? GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle h, byte k) => null;
        public string? GetTypeFromReference(MetadataReader r, TypeReferenceHandle h, byte k) => s.OfReference(h);
        public string? GetTypeFromSpecification(MetadataReader r, object? c, TypeSpecificationHandle h, byte k) => s.OfSpec(h);
    }
}
