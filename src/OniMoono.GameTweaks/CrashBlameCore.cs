using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;

namespace OniMoono.GameTweaks
{
    /// A mod as the crash blame sees it (CrashBlame builds them from KMod.Manager's mods).
    public sealed class BlameMod
    {
        public string Title;
        /// Its install folder (Label.install_path); null or "" for none.
        public string Folder;
        /// The assemblies loaded from it: KMod's loaded_mod_data.dlls and those whose file is in
        /// its folder (a mod whose load failed has no loaded_mod_data).
        public readonly HashSet<Assembly> Assemblies = new HashSet<Assembly>();
        /// The game's KMod.Mod.
        public object Tag;
    }

    /// One mod blamed for a crash: by which rule, and where.
    public sealed class Blame
    {
        public BlameMod Mod;
        /// Definite blame turns the mod off (KMod's foundInStackTrace); a suspect is only shown.
        public bool Definite;
        public string Rule;
        public string Where;

        public override string ToString() => $"{Mod.Title}: {(Definite ? "definite" : "suspect")} ({Rule}){(string.IsNullOrEmpty(Where) ? "" : ": " + Where)}";
    }

    /// A member a MissingMethodException, MissingFieldException or TypeLoadException says is
    /// missing, from the runtime's own message forms (CoreCLR's and Mono's, which Moono's
    /// MonoMissingMembers and MonoMissingTypes reproduce).
    [RunsRarely("after a crash")]
    public sealed class MissingMember
    {
        public enum Kinds { Method, Field, Type }
        public Kinds Kind;
        /// The declaring type's name without namespace and generic arity (Kind Type: the type's).
        public string TypeName;
        /// The type's namespace, where the message gives it ("" for none or unknown).
        public string Namespace = "";
        /// The member's name (".ctor" for a constructor); null for a type.
        public string Name;
        /// Parameter types' simple names (no namespace, no arity, C# aliases as runtime names),
        /// or null when the message gives no signature.
        public string[] Parameters;
        /// The return or field type's simple name, or null when not given.
        public string Return;

        public override string ToString() => Kind == Kinds.Type ? "type " + TypeName
            : $"{Kind.ToString().ToLowerInvariant()} {TypeName}.{Name}{(Parameters == null ? "" : "(" + string.Join(",", Parameters) + ")")}";

        static readonly Regex CoreMethod = new Regex(@"^Method not found: '(?<sig>.*)'\.?$", RegexOptions.Singleline);
        static readonly Regex MonoMethod = new Regex(@"^Method not found: (?<sig>.*?)(?: Due to:.*)?$", RegexOptions.Singleline);
        static readonly Regex CoreField = new Regex(@"^Field not found: '(?<type>[^']*)\.(?<name>[^.']+)'\.?$");
        static readonly Regex MonoField = new Regex(@"^Field not found: (?:(?<ftype>\S+) )?(?<type>\S*)\.(?<name>[^.\s]+)(?: Due to:.*)?$", RegexOptions.Singleline);
        static readonly Regex CoreType = new Regex(@"^Could not load type '(?<type>[^']+)' from assembly '");
        static readonly Regex MonoTypeRef = new Regex(@"expected class '(?<type>[^']+)' in assembly '");
        static readonly Regex MonoType = new Regex(@"^Could not load type (?<type>[^,\s']+), ");

        /// The member `e` says is missing, or null.
        public static MissingMember Of(Exception e)
        {
            string msg = e.Message ?? "";
            if (e is MissingMethodException)
            {
                var m = CoreMethod.Match(msg);
                if (!m.Success) m = MonoMethod.Match(msg);
                return m.Success ? Method(m.Groups["sig"].Value.Trim()) : null;
            }
            if (e is MissingFieldException)
            {
                var m = CoreField.Match(msg);
                if (m.Success) return Member(Kinds.Field, m.Groups["type"].Value, m.Groups["name"].Value, null, null);
                m = MonoField.Match(msg);
                return m.Success ? Member(Kinds.Field, m.Groups["type"].Value, m.Groups["name"].Value, null, m.Groups["ftype"].Success ? Simple(m.Groups["ftype"].Value) : null) : null;
            }
            if (e is TypeLoadException && !(e is EntryPointNotFoundException))
            {
                var m = CoreType.Match(msg);
                if (!m.Success) m = MonoTypeRef.Match(msg);
                if (!m.Success) m = MonoType.Match(msg);
                if (!m.Success) return null;
                var (ns, name) = SplitType(m.Groups["type"].Value);
                return new MissingMember { Kind = Kinds.Type, TypeName = name, Namespace = ns };
            }
            return null;
        }

        // "Void UnityEngine.Renderer.set_allowOcclusionWhenDynamic(Boolean)" (CoreCLR),
        // "void Klei.CustomSettings.ListSettingConfig..ctor(string,string)" or
        // "System.Collections.IEnumerator .Cmps`1.GetEnumerator()" (Mono).
        static MissingMember Method(string sig)
        {
            int open = sig.IndexOf('(');
            if (open < 0) return null;
            int close = sig.LastIndexOf(')');
            string head = sig.Substring(0, open).Trim(), args = close > open ? sig.Substring(open + 1, close - open - 1) : "";
            // The return type and the member's full name are split at the last space outside <>.
            int split = -1, depth = 0;
            for (int i = 0; i < head.Length; i++)
            {
                char c = head[i];
                if (c == '<' || c == '[') depth++;
                else if (c == '>' || c == ']') depth--;
                else if (c == ' ' && depth == 0) split = i;
            }
            string ret = split < 0 ? null : head.Substring(0, split);
            string full = split < 0 ? head : head.Substring(split + 1);
            // Generic method arguments ("RemoveOffscreenTargets<!0>") are not part of the name.
            int lt = full.IndexOf('<');
            if (lt > 0 && full.EndsWith('>')) full = full.Substring(0, lt);
            string type, name;
            int ctor = full.LastIndexOf("..", StringComparison.Ordinal);
            if (ctor >= 0 && (full.EndsWith("..ctor") || full.EndsWith("..cctor")))
            {
                type = full.Substring(0, ctor);
                name = full.Substring(ctor + 1);
            }
            else
            {
                int dot = full.LastIndexOf('.');
                if (dot < 0) return null;
                type = full.Substring(0, dot);
                name = full.Substring(dot + 1);
            }
            var parameters = new List<string>();
            foreach (var a in SplitArgs(args))
                parameters.Add(Simple(a));
            return Member(Kinds.Method, type, name, parameters.ToArray(), ret == null ? null : Simple(ret));
        }

        static MissingMember Member(Kinds kind, string type, string name, string[] parameters, string ret)
        {
            var (ns, simple) = SplitType(type.Trim().TrimStart('.'));
            return new MissingMember { Kind = kind, TypeName = simple, Namespace = ns, Name = name, Parameters = parameters, Return = ret };
        }

        /// "Ns.Outer/Inner`1" or "Ns.Outer+Inner" → ("Ns", "Inner").
        static (string Namespace, string Name) SplitType(string full)
        {
            full = StripGenericArgs(full);
            int cut = Math.Max(full.LastIndexOf('/'), full.LastIndexOf('+'));
            string outer = cut >= 0 ? full.Substring(0, cut) : full;
            string name = cut >= 0 ? full.Substring(cut + 1) : full;
            string ns = "";
            if (cut < 0)
            {
                int dot = full.LastIndexOf('.');
                if (dot >= 0) { ns = full.Substring(0, dot); name = full.Substring(dot + 1); }
            }
            else
            {
                // A nested type's namespace is its outermost type's.
                int first = Math.Min(IndexOrMax(outer, '/'), IndexOrMax(outer, '+'));
                string top = first == int.MaxValue ? outer : outer.Substring(0, first);
                int dot = top.LastIndexOf('.');
                if (dot >= 0) ns = top.Substring(0, dot);
            }
            return (ns, Arity(name));
        }

        static int IndexOrMax(string s, char c) { int i = s.IndexOf(c); return i < 0 ? int.MaxValue : i; }

        static string StripGenericArgs(string s)
        {
            int depth = 0;
            var sb = new System.Text.StringBuilder();
            foreach (char c in s)
            {
                if (c == '<' || c == '[') { depth++; continue; }
                if (c == '>' || c == ']') { depth--; continue; }
                if (depth == 0) sb.Append(c);
            }
            return sb.ToString();
        }

        static string Arity(string name)
        {
            int tick = name.IndexOf('`');
            return tick >= 0 ? name.Substring(0, tick) : name;
        }

        static IEnumerable<string> SplitArgs(string args)
        {
            int depth = 0, start = 0;
            for (int i = 0; i <= args.Length; i++)
            {
                if (i == args.Length || (args[i] == ',' && depth == 0))
                {
                    var a = args.Substring(start, i - start).Trim();
                    if (a.Length > 0) yield return a;
                    start = i + 1;
                }
                else if (args[i] == '<' || args[i] == '[') depth++;
                else if (args[i] == '>' || args[i] == ']') depth--;
            }
        }

        static readonly Dictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["void"] = "Void", ["bool"] = "Boolean", ["byte"] = "Byte", ["sbyte"] = "SByte", ["char"] = "Char", ["short"] = "Int16",
            ["ushort"] = "UInt16", ["int"] = "Int32", ["uint"] = "UInt32", ["long"] = "Int64", ["ulong"] = "UInt64", ["single"] = "Single",
            ["float"] = "Single", ["double"] = "Double", ["string"] = "String", ["object"] = "Object", ["intptr"] = "IntPtr", ["uintptr"] = "UIntPtr",
            ["decimal"] = "Decimal",
        };

        /// A type as the comparison needs it: its own name, no namespace, outer type, generic
        /// arguments or arity, with a trailing &, * or [] kept; C# aliases as runtime names.
        public static string Simple(string t)
        {
            t = t.Trim();
            string suffix = "";
            while (t.EndsWith('&') || t.EndsWith('*') || t.EndsWith("[]"))
            {
                int n = t.EndsWith("[]") ? 2 : 1;
                suffix = t.Substring(t.Length - n) + suffix;
                t = t.Substring(0, t.Length - n).TrimEnd();
            }
            t = StripGenericArgs(t);
            int cut = Math.Max(t.LastIndexOf('.'), Math.Max(t.LastIndexOf('/'), t.LastIndexOf('+')));
            if (cut >= 0) t = t.Substring(cut + 1);
            t = Arity(t);
            return (Aliases.TryGetValue(t.ToLowerInvariant(), out var alias) ? alias : t) + suffix;
        }

        /// Whether a reference with these parts is this member: names equal, and the signature's
        /// where both give one.
        public bool Matches(string typeName, string name, string[] parameters, string ret)
        {
            if (typeName != TypeName || name != Name) return false;
            if (Parameters != null && parameters != null)
            {
                if (Parameters.Length != parameters.Length) return false;
                for (int i = 0; i < parameters.Length; i++)
                    if (!SameType(Parameters[i], parameters[i])) return false;
            }
            return Return == null || ret == null || SameType(Return, ret);
        }

        // A generic parameter ("!0", "T") matches any type: the message and the reference name it differently.
        static bool SameType(string a, string b) => a == b || a.StartsWith('!') || b.StartsWith('!') || a.Length == 1 || b.Length == 1;
    }

    /// The crash blame's rules (docs/tweaks/fix-crash-blame.md): which mods a crash's exception
    /// shows were at fault, from what the runtime knows at the time of the crash. No list of
    /// methods, types or mods, and no count tuned to past crashes. Plain .NET: the game's,
    /// Harmony's and the metadata reader's parts are given (CrashBlame), and the unit tests give
    /// their own.
    [RunsRarely("after a crash")]
    public sealed class CrashBlameCore
    {
        /// Whether an assembly is the runtime's, the player's (Moono's engine) or the patch
        /// library's: its frames are neither a mod's nor the game's, and never a throw site.
        public Func<Assembly, bool> IsFramework;
        /// A dynamic frame's original method (Harmony's replacement of a patched method), or null.
        public Func<StackFrame, MethodBase> OriginalOf;
        /// The patches on a method, with their kind ("prefix", "postfix", "transpiler",
        /// "finalizer"), from Harmony at the time of the crash.
        public Func<MethodBase, IEnumerable<(MethodInfo Patch, string Kind)>> PatchesOf;
        /// Whether a mod's assemblies reference a missing member (their metadata, read now).
        public Func<BlameMod, MissingMember, bool> References;
        /// Each decision, as it is made.
        public Action<string> Log;

        /// The mods `exception` blames. `message` is the logged text the crash dialog shows
        /// (without the exception's own text). Without an exception object, `logSite` is the code
        /// that logged the error (its first frame), and only the definite rules apply to it.
        public List<Blame> Analyze(IReadOnlyList<BlameMod> mods, Exception exception, string message, StackTrace logSite = null)
        {
            var blames = new Dictionary<BlameMod, Blame>();
            void Add(BlameMod mod, bool definite, string rule, string where)
            {
                if (blames.TryGetValue(mod, out var had) && (had.Definite || !definite)) return;
                blames[mod] = new Blame { Mod = mod, Definite = definite, Rule = rule, Where = where };
            }
            var chain = exception == null ? new List<Exception>() : Flatten(exception);
            foreach (var e in chain)
                if (e is OutOfMemoryException || e is InsufficientExecutionStackException || e is StackOverflowException)
                {
                    Log?.Invoke($"no mod blamed: {e.GetType().FullName} is the runtime's, whoever's code ran");
                    return new List<Blame>();
                }

            var frames = new List<Frame>();
            if (exception != null)
            {
                foreach (var e in chain)
                    foreach (var f in new StackTrace(e, false).GetFrames() ?? Array.Empty<StackFrame>())
                        if (f != null) frames.Add(Classify(f));
            }
            else if (logSite != null)
                foreach (var f in logSite.GetFrames() ?? Array.Empty<StackFrame>())
                    if (f != null) frames.Add(Classify(f));

            // The throw site: the first frame that is neither the runtime's, the player's nor the
            // patch library's (the innermost exception's first). Its code is a mod's, or a
            // patched method's replacement, or the game's.
            int site = frames.FindIndex(f => f.Method != null);
            if (site >= 0)
            {
                var f = frames[site];
                if (f.Original == null)
                {
                    var owners = Owners(mods, f.Method);
                    string what = exception != null ? "throw site in its code" : "logged the error from its code";
                    if (owners.Count == 1) Add(owners[0], true, what, Describe(f));
                    else if (exception != null)
                        foreach (var m in owners) Add(m, false, what + ", an assembly " + owners.Count + " mods load", Describe(f));
                }
                else if (exception != null)
                {
                    // A patched method threw in its own body: a transpiler rewrote that body, a
                    // prefix may have skipped or changed what it relies on.
                    foreach (var (patch, kind) in Patches(f.Original))
                        if (kind == "transpiler" || kind == "prefix")
                            foreach (var m in Owners(mods, patch))
                                Add(m, false, (kind == "transpiler" ? "transpiles" : "prefixes") + " the method that threw", Describe(f));
                }
                if (exception != null)
                {
                    // The nearest mod code below the throw site: it called the code that threw.
                    for (int i = site + 1; i < frames.Count; i++)
                    {
                        if (frames[i].Method == null || frames[i].Original != null) continue;
                        var owners = Owners(mods, frames[i].Method);
                        if (owners.Count == 0) continue;
                        foreach (var m in owners) Add(m, false, "its code called the code that threw", Describe(frames[i]));
                        break;
                    }
                }
            }

            // A member a mod was compiled against that the game (or another mod) no longer has.
            if (References != null)
                foreach (var e in chain)
                {
                    var missing = MissingMember.Of(e);
                    if (missing == null) continue;
                    var referencing = new List<BlameMod>();
                    foreach (var m in mods)
                    {
                        bool refs;
                        try { refs = References(m, missing); }
                        catch (Exception x) { Log?.Invoke($"{m.Title}: its references not read ({x.GetType().Name}: {x.Message})"); refs = false; }
                        if (refs) referencing.Add(m);
                    }
                    var running = referencing.FindAll(m => Executing(m, frames, mods));
                    if (referencing.Count == 1) Add(referencing[0], true, "the only mod referencing the missing " + missing, "");
                    else if (running.Count == 1) Add(running[0], true, $"the only one of {referencing.Count} mods referencing the missing {missing} whose code was running", "");
                    else
                        foreach (var m in running.Count > 0 ? running : referencing)
                            Add(m, false, $"one of {referencing.Count} mods referencing the missing {missing}", "");
                    break;
                }

            // The message names a mod: its folder, or one of its assemblies.
            var texts = new List<string>();
            if (!string.IsNullOrEmpty(message)) texts.Add(message);
            foreach (var e in chain) if (!string.IsNullOrEmpty(e.Message)) texts.Add(e.Message);
            var nameOwners = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in mods)
                foreach (var name in AssemblyNames(m))
                    nameOwners[name] = nameOwners.TryGetValue(name, out var n) ? n + 1 : 1;
            foreach (var m in mods)
            {
                if (NamesFolder(texts, m.Folder)) { Add(m, true, "the message names its folder", m.Folder); continue; }
                foreach (var name in AssemblyNames(m))
                    if (texts.Exists(t => NamesAssembly(t, name)))
                    {
                        if (nameOwners[name] == 1) Add(m, true, "the message names its assembly", name);
                        else Add(m, false, $"the message names an assembly {nameOwners[name]} mods load", name);
                        break;
                    }
            }

            var result = new List<Blame>();
            foreach (var b in blames.Values) if (b.Definite) result.Add(b);
            foreach (var b in blames.Values) if (!b.Definite) result.Add(b);
            return result;
        }

        /// A frame: the method whose code it runs (null for the runtime's, the player's, the
        /// patch library's and an unknown dynamic method's), and for a patched method's
        /// replacement, the original.
        struct Frame
        {
            public MethodBase Method, Original;
            public StackFrame Raw;
        }

        Frame Classify(StackFrame f)
        {
            var method = f.GetMethod();
            if (method == null) return default;
            if (method.DeclaringType == null)
            {
                MethodBase original = null;
                try { original = OriginalOf?.Invoke(f); }
                catch (Exception) { }
                if (original == null || original.DeclaringType == null) return default;
                if (IsFramework(original.DeclaringType.Assembly)) return default;
                return new Frame { Method = original, Original = original, Raw = f };
            }
            if (IsFramework(method.DeclaringType.Assembly)) return default;
            return new Frame { Method = method, Raw = f };
        }

        IEnumerable<(MethodInfo Patch, string Kind)> Patches(MethodBase original)
        {
            if (PatchesOf == null) return Array.Empty<(MethodInfo, string)>();
            try { return new List<(MethodInfo, string)>(PatchesOf(original)); }
            catch (Exception) { return Array.Empty<(MethodInfo, string)>(); }
        }

        static List<BlameMod> Owners(IReadOnlyList<BlameMod> mods, MethodBase method)
        {
            var owners = new List<BlameMod>();
            var assembly = method.DeclaringType?.Assembly ?? method.Module.Assembly;
            foreach (var m in mods)
                if (m.Assemblies.Contains(assembly)) owners.Add(m);
            return owners;
        }

        /// The mod's code was running: a frame of its own, or the replacement of a method it patches.
        bool Executing(BlameMod mod, List<Frame> frames, IReadOnlyList<BlameMod> mods)
        {
            foreach (var f in frames)
            {
                if (f.Method == null) continue;
                if (f.Original == null) { if (Owners(mods, f.Method).Contains(mod)) return true; }
                else
                    foreach (var (patch, _) in Patches(f.Original))
                        if (mod.Assemblies.Contains(patch.DeclaringType?.Assembly ?? patch.Module.Assembly)) return true;
            }
            return false;
        }

        static string Describe(Frame f)
        {
            var m = f.Method;
            string type = m.DeclaringType == null ? "" : m.DeclaringType.FullName + ".";
            return (f.Original != null ? "the patched " : "") + type + m.Name + " (" + (m.DeclaringType?.Assembly.GetName().Name ?? "?") + ")";
        }

        /// The exception and every exception inside it, innermost first.
        public static List<Exception> Flatten(Exception e)
        {
            var list = new List<Exception>();
            var seen = new HashSet<Exception>();
            void Visit(Exception x)
            {
                if (x == null || !seen.Add(x)) return;
                if (x is AggregateException a) foreach (var inner in a.InnerExceptions) Visit(inner);
                else if (x is ReflectionTypeLoadException r && r.LoaderExceptions != null) foreach (var inner in r.LoaderExceptions) Visit(inner);
                else Visit(x.InnerException);
                list.Add(x);
            }
            Visit(e);
            return list;
        }

        static HashSet<string> AssemblyNames(BlameMod m)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in m.Assemblies)
            {
                string name;
                try { name = a.GetName().Name; }
                catch (Exception) { continue; }
                if (!string.IsNullOrEmpty(name)) names.Add(name);
            }
            return names;
        }

        /// The text names the assembly as the runtime does ('Name, Version=…', Name.dll), not as
        /// a namespace ("Name.Type").
        public static bool NamesAssembly(string text, string name) =>
            Regex.IsMatch(text, @"(?<![\w.])" + Regex.Escape(name) + @"(?:\.dll)?(?![\w.])", RegexOptions.IgnoreCase);

        /// The text names the folder, or a path inside it.
        public static bool NamesFolder(List<string> texts, string folder)
        {
            if (string.IsNullOrEmpty(folder)) return false;
            string a = folder.Replace('\\', '/').TrimEnd('/');
            if (a.Length == 0) return false;
            var pattern = new Regex(@"(?<![\w.-])" + Regex.Escape(a).Replace("/", @"[/\\]") + @"(?![\w.-]*[\w-])", RegexOptions.IgnoreCase);
            foreach (var t in texts)
                if (pattern.IsMatch(t)) return true;
            return false;
        }
    }
}
