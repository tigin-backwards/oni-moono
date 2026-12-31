#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;
using OniMoono.Host.Launch;

namespace OniMoono.Host.Launcher
{
    internal enum ModOptionKind { Switch, Integer, Number, Text, Choice }

    /// One option of a mod's settings: where it is in the file (the JSON names down to it), its
    /// text, and what it takes.
    internal sealed class ModOption
    {
        public required string[] Path;
        public required ModOptionKind Kind;
        public string Title = "", Tooltip = "";
        /// The category as PLib sorts by it (a key or a text), and its text.
        public string CategoryKey = "", Category = "";
        public double? Min, Max;
        /// A nullable number: empty is a value (null).
        public bool Nullable;
        /// The enum's members: its number, its name in a file that keeps names, its text.
        public List<(long Value, string Name, string Text)> Choices = [];
        /// The enum is written by name (a StringEnumConverter).
        public bool ByName;
        /// The value a mod without a file starts with (bool, double, string, long for a choice, null
        /// for a nullable number); not known when the mod computes it.
        public object? Default;
        public bool DefaultKnown;
        public string Id => string.Join('/', Path);
    }

    /// A settings class of a mod: its file and its options in the order the game shows them.
    internal sealed class ModForm
    {
        public required string File;
        public bool Indented;
        public List<ModOption> Options = [];
        /// Options (custom controls, buttons, ones the mod builds in code) the launcher can't show:
        /// how many it knows of, and whether the mod may add more.
        public int InGameOnly;
        public bool MoreInGame;
    }

    /// A mod's PLib settings form, read from its DLL's metadata and IL (docs/LAUNCHER.md, "Mod
    /// settings"): no code of the mod runs. PLib is the settings library most mods with settings
    /// use; it builds the same form in the game from the same attributes.
    internal sealed class ModSettingsReader
    {
        const long MaxDll = 64 << 20;
        /// How deep options inside options go (PLib: 16).
        const int MaxDepth = 6;
        /// The most options and objects of options read for one class (real mods: 423).
        const int MaxOptions = 2000;
        int read;

        readonly string managed, code;
        readonly Func<string, bool> hasDlc;
        readonly Dictionary<string, string> texts = new(StringComparer.Ordinal);
        readonly Dictionary<string, string> translated = new(StringComparer.Ordinal);
        /// Keys of texts taken as written alone, not by their ending (Find).
        readonly HashSet<string> weak = new(StringComparer.Ordinal);
        /// "{SOLIDTRANSFERARM}" and the key or text the mod's code replaces it with.
        readonly Dictionary<string, string> marks = new(StringComparer.Ordinal);

        /// `managed`: the game's Managed folder; `code`: the launcher's language ("" for English).
        ModSettingsReader(string managed, string code, Func<string, bool> hasDlc) => (this.managed, this.code, this.hasDlc) = (managed, code, hasDlc);

        /// The forms of the mod in `folder` (the folder the game loads its DLLs from); none when it
        /// has no PLib settings. `mods`: the game's mods folder, which every settings file is in.
        public static List<ModForm> Read(string folder, string mods, string managed, string code, Func<string, bool> hasDlc)
        {
            var forms = new List<ModForm>();
            using var resolver = new Resolver(folder, managed);
            foreach (var dll in Directory.GetFiles(folder, "*.dll").Order(StringComparer.Ordinal))
            {
                if (new FileInfo(dll).Length > MaxDll) continue;
                ModuleDefinition module;
                try { module = ModuleDefinition.ReadModule(dll, new ReaderParameters { AssemblyResolver = resolver, InMemory = true }); }
                catch (BadImageFormatException) { continue; }
                using (module)
                {
                    if (module.Assembly == null || !module.GetTypeReferences().Any(t => t.Name is "POptions" or "OptionAttribute") && PLib(module) == null) continue;
                    new ModSettingsReader(managed, code, hasDlc).ReadModule(module, folder, mods, forms);
                }
            }
            return forms;
        }

        /// The PLib a mod carries in its own DLL: its options' namespace (some merge it renamed).
        static string? PLib(ModuleDefinition module) => module.GetTypes().FirstOrDefault(t => t.Name == "POptions")?.Namespace;

        /// The mod's and the game's assemblies, and no other folder.
        sealed class Resolver(params string[] folders) : IAssemblyResolver
        {
            readonly Dictionary<string, AssemblyDefinition?> known = new(StringComparer.Ordinal);
            public AssemblyDefinition Resolve(AssemblyNameReference name) => Resolve(name, new ReaderParameters());
            public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
            {
                if (!known.TryGetValue(name.Name, out var found))
                {
                    if (name.Name.AsSpan().IndexOfAny('/', '\\') < 0)
                        foreach (var folder in folders)
                            if (found == null && Path.Combine(folder, name.Name + ".dll") is var path && File.Exists(path))
                                found = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { AssemblyResolver = this, InMemory = true });
                    known[name.Name] = found;
                }
                return found ?? throw new AssemblyResolutionException(name);
            }

            public void Dispose()
            {
                foreach (var a in known.Values) a?.Dispose();
            }
        }

        void ReadModule(ModuleDefinition module, string folder, string mods, List<ModForm> forms)
        {
            var types = Registered(module);
            if (types.Count == 0) return;
            ReadTexts(module, folder);
            int earlier = forms.Count;
            foreach (var type in types)
            {
                // (Inherited, unlike the others.)
                CustomAttribute? attribute = null;
                int bases = 0;
                for (var t = type; t != null && attribute == null && bases++ < 32; t = t.BaseType == null ? null : Resolve(t.BaseType)) attribute = Attribute(t, "ConfigFileAttribute");
                var file = Argument(attribute, 0) as string ?? "config.json";
                bool shared = Argument(attribute, 2) is true;
                var at = shared ? Path.Combine(mods, "config", module.Assembly.Name.Name) : folder;
                // (Newtonsoft's class-level name changes aren't read: those settings stay the game's.)
                if (Attribute(type, "JsonObjectAttribute") is { } json && json.Properties.Any(p => p.Name.StartsWith("NamingStrategy", StringComparison.Ordinal))) continue;
                var form = new ModForm { File = Path.GetFullPath(Path.Combine(at, file)), Indented = Argument(attribute, 1) is true, MoreInGame = BuildsInCode(type) };
                read = 0;
                AddOptions(form, type, [], null, Defaults(type, 0), []);
                // As PLib orders them: by category (none first), then as the class has them.
                form.Options = [.. form.Options.OrderBy(o => o.CategoryKey, StringComparer.CurrentCultureIgnoreCase)];
                if (form.Options.Count == 0) continue;
                // One form a file. Of several DLLs' the first, as PLib keeps the first a mod
                // registers; of two classes in a DLL, registered by the language, the last
                // (the `else`).
                int same = forms.FindIndex(f => f.File == form.File);
                if (same < 0) forms.Add(form);
                else if (same >= earlier) forms[same] = form;
            }
        }

        /// The classes the mod registers: RegisterOptions(mod, typeof(T)); else, for a mod that finds
        /// its class by reflection, its one class with options that no other options class holds.
        static List<TypeDefinition> Registered(ModuleDefinition module)
        {
            var found = new List<TypeDefinition>();
            var plib = PLib(module);
            foreach (var type in module.GetTypes())
            {
                if (plib != null && type.Namespace == plib) continue;
                foreach (var method in type.Methods.Where(x => x.HasBody))
                    foreach (var i in method.Body.Instructions)
                    {
                        if (i.Operand is not MethodReference { Name: "RegisterOptions", DeclaringType.Name: "POptions" }) continue;
                        var p = i.Previous;
                        for (int back = 0; p != null && back < 4; back++, p = p.Previous)
                            if (p.OpCode == OpCodes.Ldtoken && p.Operand is TypeReference named)
                            {
                                if (Resolve(named) is { } t && !found.Contains(t)) found.Add(t);
                                break;
                            }
                    }
            }
            if (found.Count > 0) return found;
            var candidates = module.GetTypes().Where(t => t.Namespace?.StartsWith("PeterHan.PLib", StringComparison.Ordinal) != true && !t.IsEnum
                && t.Properties.Any(p => p.CustomAttributes.Any(a => a.AttributeType.Name is "OptionAttribute" or "DynamicOptionAttribute"))).ToList();
            var held = candidates.SelectMany(t => t.Properties.Select(p => p.PropertyType.FullName)).ToHashSet();
            candidates.RemoveAll(t => held.Contains(t.FullName) || candidates.Any(o => o.BaseType?.FullName == t.FullName));
            return candidates.Count == 1 ? candidates : [];
        }

        /// PLib asks a class with IOptions for more options: the mod builds them in code, unless
        /// CreateOptions gives none.
        static bool BuildsInCode(TypeDefinition type)
        {
            if (!type.Interfaces.Any(i => i.InterfaceType.Name == "IOptions")) return false;
            if (type.Methods.FirstOrDefault(m => m.Name == "CreateOptions" || m.Name.EndsWith(".CreateOptions", StringComparison.Ordinal)) is not { HasBody: true } create) return true;
            return create.Body.Instructions.Any(i => i.Operand is MethodReference r && !(i.OpCode == OpCodes.Newobj && r.DeclaringType.Name == "List`1") && r.Name != "Empty"
                || i.OpCode == OpCodes.Ldfld || i.OpCode == OpCodes.Ldsfld);
        }

        void AddOptions(ModForm form, TypeDefinition type, string[] path, (string Key, string Text)? category, Dictionary<string, (bool Known, object? Value)>? defaults, string[] holders)
        {
            // How Newtonsoft saves the class: every public property, or those it marks.
            var json = Attribute(type, "JsonObjectAttribute");
            int mode = json?.ConstructorArguments.FirstOrDefault() is { Value: int m } ? m : json?.Properties.FirstOrDefault(p => p.Name == "MemberSerialization").Argument.Value as int? ?? 0;
            bool optIn = mode == 1 || json == null && Attribute(type, "DataContractAttribute") != null;
            foreach (var p in Properties(type))
            {
                var option = p.CustomAttributes.FirstOrDefault(a => a.AttributeType.Name == "OptionAttribute" || IsSpec(a));
                if (option == null)
                {
                    if (Attribute(p, "DynamicOptionAttribute") != null) form.InGameOnly++;
                    continue;
                }
                if (!Shown(p)) continue;
                if (++read > MaxOptions) return;
                if (p.PropertyType.Name == "LocText") continue; // (a line of text, no setting)
                var name = Attribute(p, "JsonPropertyAttribute") ?? Attribute(p, "DataMemberAttribute");
                bool saved = mode != 2 && Attribute(p, "JsonIgnoreAttribute") == null && (!optIn || name != null) && p.GetMethod != null && p.SetMethod != null && (p.SetMethod.IsPublic || name != null);
                var resolved = Resolve(p.PropertyType);
                var kind = Kind(p.PropertyType, resolved, out bool nullable);
                var converter = Argument(Attribute(p, "JsonConverterAttribute"), 0) as TypeReference ?? (kind == ModOptionKind.Choice ? Argument(Attribute(resolved!, "JsonConverterAttribute"), 0) as TypeReference : null);
                bool byName = kind == ModOptionKind.Choice && converter?.Name == "StringEnumConverter";
                if (!saved || converter != null && !byName || Attribute(p, "DynamicOptionAttribute") != null) { form.InGameOnly++; continue; }
                var (title, tip, categoryKey) = (Argument(option, 0) as string, Argument(option, 1) as string, Argument(option, 2) as string);
                if (string.IsNullOrEmpty(title))
                {
                    // PLib's keys for an option without a title.
                    var key = $"STRINGS.{Namespace(p.DeclaringType).ToUpperInvariant()}.OPTIONS.{p.Name.ToUpperInvariant()}.";
                    (title, tip, categoryKey) = (key + "NAME", key + "TOOLTIP", Text(key + "CATEGORY") != null ? key + "CATEGORY" : "");
                }
                var section = category ?? (categoryKey ?? "", string.IsNullOrEmpty(categoryKey) ? "" : Text(categoryKey) ?? "");
                var jsonName = Argument(name, 0) as string ?? name?.Properties.FirstOrDefault(x => x.Name is "PropertyName" or "Name").Argument.Value as string ?? p.Name;
                string[] at = [.. path, jsonName];
                var given = defaults == null ? (Known: false, Value: null) : defaults.TryGetValue(p.Name, out var d) ? d : (Known: !defaults.ContainsKey(""), Value: null);
                if (kind is not { } control)
                {
                    // An object with options of its own: PLib shows them in its place.
                    if (resolved is { IsValueType: false } && !holders.Append(type.FullName).Contains(resolved.FullName) && resolved.Namespace?.StartsWith("System", StringComparison.Ordinal) != true && holders.Length < MaxDepth)
                    {
                        // (Its defaults: its constructor's, when the class that holds it makes it so.)
                        int before = form.Options.Count + form.InGameOnly;
                        AddOptions(form, resolved, at, section, Defaults(resolved, given), [.. holders, type.FullName]);
                        if (form.Options.Count + form.InGameOnly > before) continue;
                    }
                    form.InGameOnly++;
                    continue;
                }
                var limit = Attribute(p, "LimitAttribute");
                var o = new ModOption
                {
                    Path = at,
                    Kind = control,
                    Nullable = nullable,
                    ByName = byName,
                    Title = Text(title) is { } shown && !string.IsNullOrWhiteSpace(shown) ? shown : Spaced(p.Name),
                    Tooltip = string.IsNullOrEmpty(tip) ? "" : Text(tip) ?? "",
                    CategoryKey = section.Item1,
                    Category = section.Item2,
                };
                if (control is ModOptionKind.Integer or ModOptionKind.Number && Limit(limit, 0) is { } min && Limit(limit, 1) is { } max && min < max) (o.Min, o.Max) = (min, max);
                if (control == ModOptionKind.Choice)
                    foreach (var f in resolved!.Fields.Where(f => f.IsStatic && f.HasConstant))
                    {
                        var label = Argument(Attribute(f, "OptionAttribute"), 0) as string;
                        var member = Attribute(f, "EnumMemberAttribute")?.Properties.FirstOrDefault(x => x.Name == "Value").Argument.Value as string ?? f.Name;
                        o.Choices.Add((f.Constant is ulong u ? unchecked((long)u) : Convert.ToInt64(f.Constant, CultureInfo.InvariantCulture), member, string.IsNullOrEmpty(label) ? f.Name : Text(label) ?? f.Name));
                    }
                o.DefaultKnown = given.Known && TryDefault(o, given.Value, out o.Default);
                form.Options.Add(o);
            }
        }

        /// The options PLib leaves out: those for a DLC the player doesn't have (RequireDLC).
        bool Shown(PropertyDefinition p)
        {
            foreach (var a in p.CustomAttributes)
                if (a.AttributeType.Name == "RequireDLCAttribute" && Argument(a, 0) is string { Length: > 0 } dlc && hasDlc(dlc) != (Argument(a, 1) as bool? ?? true)) return false;
            return true;
        }

        /// (A limit written 0.1f is stored as 0.10000000149: 0.1, as the option's own values are.)
        static double? Limit(CustomAttribute? limit, int index) => Number(Argument(limit, index)) is { } n ? Number((float)n) : null;

        static bool TryDefault(ModOption o, object? constant, out object? value)
        {
            value = null;
            if (constant is Made) return false;
            var number = Number(constant);
            switch (o.Kind)
            {
                case ModOptionKind.Switch: value = number is not (null or 0); return constant == null || number != null;
                case ModOptionKind.Text: value = constant as string ?? ""; return constant is null or string;
                case ModOptionKind.Choice: value = (long)(number ?? 0); return constant == null || number != null;
                default: value = number ?? (o.Nullable ? null : 0.0); return constant == null || number != null;
            }
        }

        static double? Number(object? o) => o switch
        {
            int i => i,
            long l => l,
            // (0.1f as it is written, not as a double widens it.)
            float f when float.IsFinite(f) => double.Parse(f.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture),
            double d when double.IsFinite(d) => d,
            _ => null,
        };

        static ModOptionKind? Kind(TypeReference type, TypeDefinition? resolved, out bool nullable)
        {
            nullable = false;
            if (type is GenericInstanceType { ElementType.FullName: "System.Nullable`1" } n)
            {
                nullable = true;
                type = n.GenericArguments[0];
                return type.FullName switch { "System.Int32" => ModOptionKind.Integer, "System.Single" => ModOptionKind.Number, _ => null };
            }
            return type.FullName switch
            {
                "System.Boolean" => ModOptionKind.Switch,
                "System.Int32" => ModOptionKind.Integer,
                "System.Single" => ModOptionKind.Number,
                "System.String" => ModOptionKind.Text,
                _ => resolved?.IsEnum == true ? ModOptionKind.Choice : null,
            };
        }

        /// The public properties as reflection lists them: the class's, then its bases'.
        static IEnumerable<PropertyDefinition> Properties(TypeDefinition type)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int depth = 0;
            for (var t = type; t != null && t.FullName != "System.Object" && depth++ < 32; t = t.BaseType == null ? null : Resolve(t.BaseType))
                foreach (var p in t.Properties)
                    if (!p.HasParameters && (p.GetMethod ?? p.SetMethod) is { IsStatic: false } && (p.GetMethod?.IsPublic == true || p.SetMethod?.IsPublic == true) && seen.Add(p.Name)) yield return p;
        }

        // ----- Defaults -----

        /// An object the constructor makes with its own parameterless constructor, and the
        /// properties it then sets on it (`new Inner { A = 1 }`).
        sealed record Made(string Type, Dictionary<string, (bool Known, object? Value)> Set);

        /// What the parameterless constructor sets each property to, from its IL: a constant,
        /// an object it makes, or not known (computed, or set after a branch). `""` in it: any property not listed isn't
        /// known either (the constructor calls code of the mod's). Null: nothing is known.
        static Dictionary<string, (bool Known, object? Value)>? Defaults(TypeDefinition type, int depth)
        {
            var constructor = type.Methods.FirstOrDefault(m => m.IsConstructor && !m.IsStatic && !m.HasParameters);
            if (constructor?.HasBody != true || depth > 16) return null;
            var set = new Dictionary<string, (bool, object?)>(StringComparer.Ordinal);
            // The field behind each property: the getter's `return field`.
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var p in type.Properties)
            {
                var get = p.GetMethod?.HasBody == true ? p.GetMethod.Body.Instructions.Where(i => i.OpCode != OpCodes.Nop).Take(3).ToList() : [];
                if (get.Count == 3 && get[1].OpCode == OpCodes.Ldfld && get[1].Operand is FieldReference f && get[2].OpCode.Code is Code.Ret or Code.Stloc_0) fields[f.Name] = p.Name;
                else set[p.Name] = (false, null); // (A computed property: not known until its setter is called.)
            }
            bool branched = false;
            // The objects made and not stored yet, the last one on top.
            var making = new Stack<Made>();
            (bool, object?) Stored(Instruction? value, string takes)
            {
                if (making.TryPeek(out var made) && made.Type == takes && value != null && value.OpCode.Code is Code.Newobj or Code.Call or Code.Callvirt) return (!branched, making.Pop());
                return Value(value, branched);
            }
            foreach (var i in constructor.Body.Instructions)
            {
                if (i.OpCode.FlowControl is FlowControl.Cond_Branch or FlowControl.Branch) branched = true;
                if (i.OpCode == OpCodes.Newobj && i.Operand is MethodReference { Parameters.Count: 0 } made) making.Push(new Made(made.DeclaringType.FullName, new(StringComparer.Ordinal)));
                else if (i.OpCode == OpCodes.Stfld && i.Operand is FieldReference field)
                {
                    if (field.DeclaringType.FullName == type.FullName && fields.TryGetValue(field.Name, out var property)) set[property] = Stored(i.Previous, field.FieldType.FullName);
                }
                else if (i.OpCode == OpCodes.Ldflda) set[""] = (false, null);
                else if (i.OpCode.Code is Code.Call or Code.Callvirt && i.Operand is MethodReference call)
                {
                    bool own = call.DeclaringType.FullName == type.FullName;
                    if (call.Name == ".ctor")
                    {
                        // The base class's constructor, run first; or another of this class's.
                        if (own) return null;
                        if (call.DeclaringType.FullName == "System.Object") continue;
                        if (Resolve(call.DeclaringType) is not { } parent || call.Parameters.Count > 0 || Defaults(parent, depth + 1) is not { } inherited) { set[""] = (false, null); continue; }
                        foreach (var (k, v) in inherited) set.TryAdd(k, v);
                    }
                    else if (call.Name.StartsWith("set_", StringComparison.Ordinal) && call.Parameters.Count == 1)
                    {
                        var name = call.Name[4..];
                        var value = Stored(i.Previous, call.Parameters[0].ParameterType.FullName);
                        if (own || Within(type, call.DeclaringType.FullName)) set[name] = value;
                        else if (making.TryPeek(out var target) && target.Type == call.DeclaringType.FullName) target.Set[name] = value;
                        // On an object read back (`Inner.A = 1`): that object's aren't known.
                        else foreach (var p in type.Properties.Where(p => p.PropertyType.FullName == call.DeclaringType.FullName)) set[p.Name] = (false, null);
                    }
                    else if (call.HasThis && Within(type, call.DeclaringType.FullName) && !call.Name.StartsWith("get_", StringComparison.Ordinal)) set[""] = (false, null);
                }
            }
            return set;
        }

        /// The defaults of an object in a property: its class's, with what the holder's constructor
        /// set on it.
        static Dictionary<string, (bool Known, object? Value)>? Defaults(TypeDefinition type, (bool Known, object? Value) given)
        {
            if (!given.Known || given.Value is not (null or Made) || Defaults(type, 0) is not { } set) return null;
            if (given.Value is Made made)
                foreach (var (k, v) in made.Set) set[k] = v;
            return set;
        }

        static bool Within(TypeDefinition type, string name)
        {
            int depth = 0;
            for (var t = type; t != null && depth++ < 32; t = t.BaseType == null ? null : Resolve(t.BaseType))
                if (t.FullName == name) return t.FullName != "System.Object";
            return false;
        }

        static (bool, object?) Value(Instruction? i, bool branched)
        {
            if (branched || i == null) return (false, null);
            if (i.OpCode == OpCodes.Newobj && i.Operand is MethodReference made)
            {
                if (made.DeclaringType is GenericInstanceType { ElementType.FullName: "System.Nullable`1" }) return Value(i.Previous, false);
                return (false, null);
            }
            if (i.OpCode.Code is Code.Conv_R4 or Code.Conv_R8 or Code.Conv_I4) return Value(i.Previous, false) is (true, int n) ? (true, n) : (false, null);
            return i.OpCode.Code switch
            {
                Code.Ldnull => (true, null),
                Code.Ldstr or Code.Ldc_R4 or Code.Ldc_R8 or Code.Ldc_I4 or Code.Ldc_I8 => (true, i.Operand),
                Code.Ldc_I4_S => (true, (int)(sbyte)i.Operand),
                Code.Ldc_I4_M1 => (true, -1),
                >= Code.Ldc_I4_0 and <= Code.Ldc_I4_8 => (true, i.OpCode.Code - Code.Ldc_I4_0),
                _ => (false, null),
            };
        }

        // ----- Texts -----

        /// The mod's texts by the keys the game knows them by: its LocString fields (their
        /// constants, in the static constructors), the ones it adds in code, its translation files'
        /// English; and its translations for the launcher's language.
        void ReadTexts(ModuleDefinition module, string folder)
        {
            var names = new List<(string[] Keys, string Text)>();
            LocStrings(module, texts, names);
            foreach (var method in module.GetTypes().SelectMany(t => t.Methods).Where(x => x.HasBody))
                foreach (var i in method.Body.Instructions)
                    if (i.OpCode == OpCodes.Ldstr && i.Operand is string { Length: > 2 } mark && mark[0] == '{' && mark[^1] == '}')
                    {
                        // ("{SOLIDTRANSFERARM}", SOLIDTRANSFERARM.NAME) or ("{X}", "text"), to be replaced.
                        if (i.Next is { } with && with.OpCode == OpCodes.Ldsfld && with.Operand is FieldReference { FieldType.Name: "LocString" } f) marks.TryAdd(mark, $"{f.DeclaringType.FullName.Replace('/', '.')}.{f.Name}");
                        else if (i.Next is { } plain && plain.OpCode == OpCodes.Ldstr && plain.Next?.Operand is MethodReference) marks.TryAdd(mark, (string)plain.Operand);
                    }
                    else if (i.OpCode == OpCodes.Ldstr && i.Operand is string key && IsKey(key)
                        && i.Next is { } next && next.OpCode == OpCodes.Ldstr && next.Operand is string value && !IsKey(value) && next.Next?.Operand is MethodReference
                        && texts.TryAdd(key, value) && !key.StartsWith("STRINGS.", StringComparison.Ordinal)) weak.Add(key);
            var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
            foreach (var file in Directory.EnumerateFiles(folder, "*.po*", options).Order(StringComparer.Ordinal).Take(100))
            {
                if (new FileInfo(file).Length > 8 << 20 || file.Contains(Install.ArchiveChoice.ArchivedVersions + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
                string text;
                try { text = File.ReadAllText(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                foreach (Match entry in Regex.Matches(text, "(?m)^msgctxt \"(.+)\"\\s*\\n(?:#.*\\n)*msgid \"(.+)\"\\s*$"))
                    if (texts.TryAdd(entry.Groups[1].Value, entry.Groups[2].Value.Replace("\\n", "\n").Replace("\\\"", "\""))) weak.Add(entry.Groups[1].Value);
                // zh.po, zh_klei.po, zh-CN.po.
                var name = Path.GetFileNameWithoutExtension(file);
                if (code.Length == 0 || !file.EndsWith(".po", StringComparison.OrdinalIgnoreCase) || !Regex.IsMatch(name, $"(^|[_-]){Regex.Escape(code)}([_-]|$)", RegexOptions.IgnoreCase)) continue;
                try { foreach (var (k, v) in PoStrings.Read(text)) translated.TryAdd(k, v); }
                catch (FormatException) { }
            }
            // A field has several keys, and a translation may be under another than an option names
            // (MyMod.STRINGS.A for STRINGS.A).
            foreach (var (keys, english) in names)
            {
                if (keys.Select(k => translated.GetValueOrDefault(k)).FirstOrDefault(t => t != null) is not { } text) continue;
                // (Not a key that is another field's: two classes of the same name.)
                foreach (var key in keys)
                    if (texts[key] == english) translated.TryAdd(key, text);
            }
        }

        /// A string's key, not a text: STRINGS.A.B, or the mod's own (MyMod.LOCSTRINGS.A_Title).
        static bool IsKey(string text) => text.StartsWith("STRINGS.", StringComparison.Ordinal) && !text.EndsWith('.') && !text.Contains(' ') || Regex.IsMatch(text, "^[A-Za-z_][A-Za-z0-9_]*(\\.[A-Za-z_][A-Za-z0-9_]*){2,}$");

        /// The text behind an option's title, tooltip or category, as the mod fills it in; null for
        /// a key without one.
        string? Text(string text) => Raw(text) is { } raw ? Regex.Replace(raw, @"\{([A-Za-z_]\w*)\}", m => Filled(m.Value, m.Groups[1].Value) ?? m.Value) : null;

        /// What a mod puts for "{SOLIDTRANSFERARM}": what its code pairs it with, else the game's
        /// name for that building, critter, plant or element.
        string? Filled(string mark, string id)
        {
            if (marks.TryGetValue(mark, out var with) && Raw(with) is { Length: > 0 } text) return text;
            GameTexts(managed, code);
            return gameNames!.TryGetValue(id, out var key) ? Raw(key) : null;
        }

        string? Raw(string text)
        {
            if (!IsKey(text) && !texts.ContainsKey(text)) return text;
            if (Find(text, texts, translated, weak) is { } own) return Clean(own);
            var game = GameTexts(managed, code);
            return Find(text, game.English, game.Translated, null) is { } g ? Clean(g) : null;
        }

        static string? Find(string key, Dictionary<string, string> english, Dictionary<string, string> translated, HashSet<string>? weak)
        {
            if (translated.TryGetValue(key, out var text) || english.TryGetValue(key, out text)) return text;
            if (weak == null) return null;
            // A mod that registers its strings under another root: the longest ending one text alone has.
            for (int dot = key.IndexOf('.'); dot > 0 && key.IndexOf('.', dot + 1) > 0; dot = key.IndexOf('.', dot + 1))
            {
                var end = key[dot..];
                var hits = english.Where(x => x.Key.EndsWith(end, StringComparison.OrdinalIgnoreCase) && !weak.Contains(x.Key)).ToList();
                if (hits.Select(h => h.Value).Distinct().Count() == 1)
                    return hits.Select(h => translated.GetValueOrDefault(h.Key)).FirstOrDefault(t => t != null)
                        ?? translated.FirstOrDefault(t => t.Key.EndsWith(end, StringComparison.OrdinalIgnoreCase)).Value ?? hits[0].Value;
                if (hits.Count > 0) break;
            }
            return null;
        }

        static string Clean(string text) => Regex.Replace(text, "</?link[^>]*>", "").Trim();

        /// The game's texts (some mods name their options after a building), read once when asked for.
        static (Dictionary<string, string> English, Dictionary<string, string> Translated)? gameTexts;
        static readonly object gameTextsGate = new();
        /// An id ("SOLIDTRANSFERARM") and the key of its name.
        static Dictionary<string, string>? gameNames;

        static (Dictionary<string, string> English, Dictionary<string, string> Translated) GameTexts(string managed, string code)
        {
            lock (gameTextsGate)
            {
                if (gameTexts is { } have) return have;
                var (english, translated) = (new Dictionary<string, string>(StringComparer.Ordinal), new Dictionary<string, string>(StringComparer.Ordinal));
                try
                {
                    using var module = ModuleDefinition.ReadModule(Path.Combine(managed, "Assembly-CSharp.dll"));
                    LocStrings(module, english);
                    var po = Path.Combine(managed, "..", "StreamingAssets", "strings", $"strings_preinstalled_{code}_klei.po");
                    if (code.Length > 0 && File.Exists(po)) translated = PoStrings.Read(File.ReadAllText(po));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException or FormatException) { }
                gameNames = new(StringComparer.OrdinalIgnoreCase);
                foreach (var root in new[] { "STRINGS.BUILDINGS.PREFABS.", "STRINGS.CREATURES.SPECIES.", "STRINGS.ELEMENTS.", "STRINGS.ITEMS.", "STRINGS." })
                    foreach (var key in english.Keys.Where(k => k.StartsWith(root, StringComparison.Ordinal) && k.EndsWith(".NAME", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
                        gameNames.TryAdd(key[(key.LastIndexOf('.', key.Length - 6) + 1)..^5], key);
                gameTexts = (english, translated);
                return (english, translated);
            }
        }

        /// `static LocString NAME = "text"` in static constructors, by the keys the game gives them;
        /// `names`: each field's keys together.
        static void LocStrings(ModuleDefinition module, Dictionary<string, string> into, List<(string[] Keys, string Text)>? names = null)
        {
            foreach (var type in module.GetTypes())
            {
                if (type.Methods.FirstOrDefault(m => m.Name == ".cctor") is not { HasBody: true } constructor) continue;
                // The strings made since the last field was set; null: one worked out in code.
                var made = new List<string?>();
                foreach (var i in constructor.Body.Instructions)
                    if (i.OpCode == OpCodes.Ldstr) made.Add((string)i.Operand);
                    else if (i.OpCode == OpCodes.Ldsfld) made.Add(null);
                    else if (i.OpCode == OpCodes.Stsfld && i.Operand is FieldReference field)
                    {
                        if (made.LastOrDefault() is { } text && field.FieldType.Name == "LocString")
                        {
                            var keys = Keys(type, field.Name).ToArray();
                            foreach (var key in keys) into.TryAdd(key, text);
                            names?.Add((keys, text));
                        }
                        made.Clear();
                    }
                    else if (i.OpCode == OpCodes.Call && i.Operand is MethodReference call)
                    {
                        if (call.Name == "Concat")
                        {
                            // (An array holds all of them.)
                            int n = call.Parameters.Count > 1 ? Math.Min(call.Parameters.Count, made.Count) : made.Count;
                            var parts = made.TakeLast(n).ToList();
                            made.RemoveRange(made.Count - n, n);
                            made.Add(n < call.Parameters.Count || parts.Contains(null) ? null : string.Concat(parts));
                        }
                        // (UI.FormatAsLink("Auto-Sweeper", "SOLIDTRANSFERARM"): the text, not its id.)
                        else if (call is { Name: "FormatAsLink", Parameters.Count: 2 } && made.Count > 1) made.RemoveAt(made.Count - 1);
                    }
            }
        }

        static IEnumerable<string> Keys(TypeDefinition type, string field)
        {
            var path = type.Name;
            for (var t = type.DeclaringType; t != null; t = t.DeclaringType) path = t.Name + "." + path;
            var key = path + "." + field;
            yield return key;
            if (!string.IsNullOrEmpty(Namespace(type))) yield return Namespace(type) + "." + key;
            if (key.StartsWith("STRINGS.", StringComparison.Ordinal)) yield break;
            yield return "STRINGS." + key;
            if (key.IndexOf(".STRINGS.", StringComparison.Ordinal) is > 0 and var at) yield return key[(at + 1)..];
        }

        /// "MaxStorageCount" as "Max storage count": an option whose text isn't found.
        static string Spaced(string name)
        {
            var words = Regex.Replace(name, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])|_", " ").Trim();
            return words.Length == 0 ? name : char.ToUpperInvariant(words[0]) + Regex.Replace(words[1..], @"\b[A-Z](?=[a-z])", m => m.Value.ToLowerInvariant());
        }

        // ----- Metadata -----

        static string Namespace(TypeDefinition type)
        {
            while (type.DeclaringType != null) type = type.DeclaringType;
            return type.Namespace;
        }

        static TypeDefinition? Resolve(TypeReference type)
        {
            try { return type.Resolve(); }
            catch (Exception e) when (e is AssemblyResolutionException or BadImageFormatException or IOException) { return null; }
        }

        /// An attribute of the mod's that PLib takes as an option (IOptionSpec).
        static bool IsSpec(CustomAttribute a) => a.AttributeType.Namespace != "System" && Resolve(a.AttributeType)?.Interfaces.Any(i => i.InterfaceType.Name == "IOptionSpec") == true;

        static CustomAttribute? Attribute(ICustomAttributeProvider of, string name) => of.CustomAttributes.FirstOrDefault(a => a.AttributeType.Name == name);

        static object? Argument(CustomAttribute? a, int index)
        {
            if (a == null) return null;
            // (Arguments of an enum type can't be read without the assembly it is in.)
            try { return a.ConstructorArguments.Count > index ? a.ConstructorArguments[index].Value : null; }
            catch (Exception e) when (e is AssemblyResolutionException or ResolutionException) { return null; }
        }
    }

    /// A mod's settings file (PLib's JSON, written by Newtonsoft): its values read, and changes put
    /// into it with everything else in it kept (but comments, which PLib drops too).
    internal sealed class ModSettingsFile
    {
        const long MaxSize = 8 << 20;
        static readonly JsonDocumentOptions lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
        readonly JsonObject root;

        ModSettingsFile(JsonObject root) => this.root = root;

        /// The file (empty when there is none: every value is the mod's default); null with
        /// `problem` when it can't be read or isn't one the launcher writes (Refusal).
        public static ModSettingsFile? Read(string path, string mods, out string? problem)
        {
            problem = Refusal(path, mods);
            if (problem != null) return null;
            try
            {
                if (!File.Exists(path)) return new ModSettingsFile([]);
                if (new FileInfo(path).Length > MaxSize) throw new FormatException("the file is too large");
                var text = File.ReadAllText(path);
                if (text.Trim().Length == 0) return new ModSettingsFile([]);
                var root = JsonNode.Parse(text, documentOptions: lenient) as JsonObject ?? throw new FormatException("not a JSON object");
                Check(root);
                return new ModSettingsFile(root);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException or ArgumentException or InvalidOperationException)
            {
                problem = e.Message;
                return null;
            }
        }

        /// Every name and text read once: a repeated name or half a character throws here, not
        /// when a value is asked for or put in.
        static void Check(JsonNode? node)
        {
            if (node is JsonObject o)
                foreach (var (_, value) in o) Check(value);
            else if (node is JsonArray a)
                foreach (var value in a) Check(value);
            else if (node?.GetValueKind() == JsonValueKind.String) node.GetValue<string>();
        }

        /// Why the launcher leaves a settings file alone: it is outside the mods folder, or reached
        /// through a link in it. A mod in the sandbox names the file and can make links, and the
        /// launcher runs outside the sandbox.
        public static string? Refusal(string path, string mods)
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mods));
            var full = Path.GetFullPath(path);
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)) return "the file is outside the mods folder";
            // (A stream name, "a.json:x", on Windows.)
            if (full.IndexOf(':', root.Length) >= 0 || Path.GetExtension(full).ToLowerInvariant() is ".dll" or ".exe" || Path.GetFileName(full).Equals("mods.json", StringComparison.OrdinalIgnoreCase)) return "not a settings file";
            for (var at = full; at.Length > root.Length; at = Path.GetDirectoryName(at)!)
            {
                try
                {
                    if ((File.GetAttributes(at) & FileAttributes.ReparsePoint) != 0 && new FileInfo(at).LinkTarget != null) return $"{Path.GetFileName(at)} is a link";
                }
                catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return e.Message; }
            }
            return null;
        }

        /// The option's value in the file, as ModOption.Default has it; its default when the file
        /// lacks it; Known false when neither says.
        public (bool Known, object? Value) Get(ModOption o)
        {
            JsonNode? node = root;
            foreach (var name in o.Path)
            {
                if (node is not JsonObject at || Name(at, name) is not { } key) return (o.DefaultKnown, o.Default);
                node = at[key];
            }
            if (node == null) return o.Nullable || o.Kind == ModOptionKind.Text ? (true, o.Nullable ? null : "") : (o.DefaultKnown, o.Default);
            if (node is not JsonValue v) return (false, null);
            // (Newtonsoft takes a number or a bool written as text too.)
            var text = v.GetValueKind() switch { JsonValueKind.String => v.GetValue<string>(), JsonValueKind.True => "true", JsonValueKind.False => "false", _ => v.ToJsonString() };
            switch (o.Kind)
            {
                case ModOptionKind.Text: return (true, text);
                case ModOptionKind.Switch when bool.TryParse(text, out var on): return (true, on);
                case ModOptionKind.Switch when long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n): return (true, n != 0);
                case ModOptionKind.Integer or ModOptionKind.Number when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n): return (true, n);
                case ModOptionKind.Choice when long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number): return (true, number);
                case ModOptionKind.Choice when o.Choices.FirstOrDefault(c => c.Name.Equals(text, StringComparison.OrdinalIgnoreCase)) is { Name: not null } choice: return (true, choice.Value);
            }
            return (false, null);
        }

        /// A value put in, in the form the file has it in (an enum by name or by number).
        public void Set(ModOption o, object? value)
        {
            var at = root;
            foreach (var name in o.Path[..^1])
            {
                var key = Name(at, name) ?? name;
                if (at[key] is not JsonObject inner) at[key] = inner = [];
                at = inner;
            }
            var last = Name(at, o.Path[^1]) ?? o.Path[^1];
            at[last] = value switch
            {
                null => null,
                bool b => JsonValue.Create(b),
                string s => JsonValue.Create(s),
                double d when o.Kind == ModOptionKind.Integer => JsonValue.Create((int)d),
                double d => JsonValue.Create((float)d),
                long l => ByName(at[last], o) && o.Choices.FirstOrDefault(c => c.Value == l).Name is { } name ? JsonValue.Create(name) : JsonValue.Create(l),
                _ => throw new ArgumentException($"no JSON for {value.GetType()}"),
            };
        }

        static bool ByName(JsonNode? now, ModOption o) => now is JsonValue v && v.GetValueKind() is JsonValueKind.String or JsonValueKind.Number ? now.GetValueKind() == JsonValueKind.String : o.ByName;

        /// The name as the object has it: as written, else in any case (as Newtonsoft matches it).
        static string? Name(JsonObject at, string name) => at.ContainsKey(name) ? name : at.Select(p => p.Key).FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));

        /// The file read again, `changes` put in and written whole beside it, then moved over it;
        /// why it could not, or null.
        public static string? Save(ModForm form, string mods, IReadOnlyList<(ModOption Option, object? Value)> changes)
        {
            if (Read(form.File, mods, out var problem) is not { } file) return problem;
            var temp = form.File + ".moono-tmp";
            try
            {
                foreach (var (option, value) in changes) file.Set(option, value);
                Directory.CreateDirectory(Path.GetDirectoryName(form.File)!);
                File.Delete(temp); // (A leftover, or a link: removed, never written through.)
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                    stream.Write(new UTF8Encoding(false).GetBytes(file.root.ToJsonString(new JsonSerializerOptions { WriteIndented = form.Indented, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping })));
                File.Move(temp, form.File, overwrite: true);
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                try { File.Delete(temp); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
                return e.Message;
            }
        }
    }
}
