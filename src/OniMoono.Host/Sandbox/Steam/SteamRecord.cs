#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OniMoono.Host.Sandbox.Steam
{
    /// The Steamworks version gate (docs/SANDBOX.md, "Steam"; docs/GAME-UPDATES.md): what the
    /// stand-in and the table were made for, and the game's files compared with it.
    ///
    /// The record (steam-record.json, embedded): the SDK, Steamworks.NET's version, each binding's
    /// managed signature (its parameter and return types and marshaling, read from the game's
    /// com.rlabrecque.steamworks.net.dll), and steam_api64.dll's file version and exports (names,
    /// not the file's hash: build 766087 re-signed every DLL without changing them).
    ///
    /// At start the launcher compares the installed game's bindings: one whose signature changed,
    /// or one the record doesn't have, is refused, as a steam block ("signature changed since the
    /// broker was generated"); Steam stays on for the rest. `--check-steam` (check.sh, every
    /// frozen Windows build) fails on any difference, so the stand-in is made again promptly.
    internal static class SteamRecord
    {
        public const string LibraryName = "steam_api64";

        public static string GameBindings(string dataDir) => Path.Combine(dataDir, "Managed", "com.rlabrecque.steamworks.net.dll");
        public static string GameLibrary(string dataDir) => Path.Combine(dataDir, "Plugins", "x86_64", "steam_api64.dll");

        public static string Embedded()
        {
            using var stream = typeof(SteamRecord).Assembly.GetManifestResourceStream("steam-record.json")
                               ?? throw new InvalidOperationException("steam-record.json is not in the host");
            return new StreamReader(stream).ReadToEnd();
        }

        /// Each binding of `library` in the assembly's NativeMethods: entry point -> signature.
        public static SortedDictionary<string, string> Bindings(string assemblyPath, string library = LibraryName)
        {
            using var pe = new PEReader(File.OpenRead(assemblyPath));
            var md = pe.GetMetadataReader();
            var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
            var provider = new TypeNames();
            foreach (var h in md.TypeDefinitions)
            {
                var type = md.GetTypeDefinition(h);
                if (md.GetString(type.Name) != "NativeMethods" || md.GetString(type.Namespace) != "Steamworks") continue;
                foreach (var mh in type.GetMethods())
                {
                    var method = md.GetMethodDefinition(mh);
                    var import = method.GetImport();
                    if (import.Module.IsNil || md.GetString(md.GetModuleReference(import.Module).Name) != library) continue;
                    var entry = import.Name.IsNil ? md.GetString(method.Name) : md.GetString(import.Name);
                    var sig = method.DecodeSignature(provider, null);
                    var parameters = new string[sig.ParameterTypes.Length];
                    string ret = sig.ReturnType;
                    for (int i = 0; i < parameters.Length; i++) parameters[i] = sig.ParameterTypes[i];
                    foreach (var ph in method.GetParameters())
                    {
                        var p = md.GetParameter(ph);
                        var extra = Flags(md, p);
                        if (p.SequenceNumber == 0) ret += extra;
                        else if (p.SequenceNumber <= parameters.Length) parameters[p.SequenceNumber - 1] += extra;
                    }
                    var convention = (import.Attributes & MethodImportAttributes.CallingConventionMask).ToString();
                    result[entry] = $"{ret} {entry}({string.Join(", ", parameters)}) {convention}";
                }
            }
            return result;
        }

        static string Flags(MetadataReader md, Parameter p)
        {
            var s = new StringBuilder();
            if ((p.Attributes & ParameterAttributes.In) != 0) s.Append(" [In]");
            if ((p.Attributes & ParameterAttributes.Out) != 0) s.Append(" [Out]");
            var marshal = p.GetMarshallingDescriptor();
            if (!marshal.IsNil) s.Append(" [Marshal ").Append(Convert.ToHexString(md.GetBlobBytes(marshal))).Append(']');
            return s.ToString();
        }

        sealed class TypeNames : ISignatureTypeProvider<string, object?>
        {
            public string GetPrimitiveType(PrimitiveTypeCode t) => t.ToString();
            public string GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle h, byte kind)
            {
                var t = r.GetTypeDefinition(h);
                var name = r.GetString(t.Name);
                if (t.IsNested) name = GetTypeFromDefinition(r, t.GetDeclaringType(), 0) + "/" + name;
                else if (!t.Namespace.IsNil) name = r.GetString(t.Namespace) + "." + name;
                return name;
            }
            public string GetTypeFromReference(MetadataReader r, TypeReferenceHandle h, byte kind)
            {
                var t = r.GetTypeReference(h);
                return (t.Namespace.IsNil ? "" : r.GetString(t.Namespace) + ".") + r.GetString(t.Name);
            }
            public string GetTypeFromSpecification(MetadataReader r, object? c, TypeSpecificationHandle h, byte kind) => r.GetTypeSpecification(h).DecodeSignature(this, c);
            public string GetSZArrayType(string e) => e + "[]";
            public string GetArrayType(string e, ArrayShape s) => e + "[" + new string(',', s.Rank - 1) + "]";
            public string GetByReferenceType(string e) => e + "&";
            public string GetPointerType(string e) => e + "*";
            public string GetPinnedType(string e) => e;
            public string GetGenericInstantiation(string g, ImmutableArray<string> a) => g + "<" + string.Join(",", a) + ">";
            public string GetGenericMethodParameter(object? c, int i) => "!!" + i;
            public string GetGenericTypeParameter(object? c, int i) => "!" + i;
            public string GetFunctionPointerType(MethodSignature<string> s) => "fnptr";
            public string GetModifiedType(string m, string u, bool r) => u;
        }

        /// A PE file's export names and its file version ("a.b.c.d", from VS_FIXEDFILEINFO).
        public static (SortedSet<string> Exports, string Version) Library(string path)
        {
            var bytes = File.ReadAllBytes(path);
            using var pe = new PEReader(System.Collections.Immutable.ImmutableArray.Create(bytes));
            var names = new SortedSet<string>(StringComparer.Ordinal);
            var dir = pe.PEHeaders.PEHeader!.ExportTableDirectory;
            if (dir.Size > 0)
            {
                var block = pe.GetSectionData(dir.RelativeVirtualAddress);
                var reader = block.GetReader();
                reader.Offset = 24;
                int count = reader.ReadInt32();
                reader.Offset = 32;
                int namesRva = reader.ReadInt32();
                for (int i = 0; i < count; i++)
                {
                    var at = pe.GetSectionData(namesRva + 4 * i).GetReader().ReadInt32();
                    var name = pe.GetSectionData(at).GetReader();
                    var s = new StringBuilder();
                    for (byte b; (b = name.ReadByte()) != 0;) s.Append((char)b);
                    names.Add(s.ToString());
                }
            }
            string version = "";
            var signature = new byte[] { 0xBD, 0x04, 0xEF, 0xFE };
            int found = bytes.AsSpan().IndexOf(signature);
            if (found >= 0 && found + 16 <= bytes.Length)
            {
                uint ms = BitConverter.ToUInt32(bytes, found + 8), ls = BitConverter.ToUInt32(bytes, found + 12);
                version = $"{ms >> 16}.{ms & 0xFFFF}.{ls >> 16}.{ls & 0xFFFF}";
            }
            return (names, version);
        }

        public static JsonObject Make(string dataDir)
        {
            var (exports, version) = Library(GameLibrary(dataDir));
            var bindings = Bindings(GameBindings(dataDir));
            return new JsonObject
            {
                ["about"] = "What Moono's Steam stand-in and table were made for (tools/SteamBroker/gen.py, SteamRecord): the game's Steamworks.NET bindings and steam_api64.dll. Written by OniMoono --game DIR --check-steam write; docs/GAME-UPDATES.md says when.",
                ["sdk"] = SteamExports.Sdk,
                ["steamworksNet"] = SteamExports.Bindings,
                ["steamApi64"] = new JsonObject
                {
                    ["version"] = version,
                    ["exports"] = new JsonArray(exports.Select(e => (JsonNode?)JsonValue.Create(e)).ToArray()),
                },
                ["bindings"] = new JsonObject(bindings.Select(b => KeyValuePair.Create(b.Key, (JsonNode?)JsonValue.Create(b.Value)))),
            };
        }

        /// The installed bindings that differ from the record: entry -> what changed (a new one,
        /// a changed signature). Bindings the record has and the game no longer does are left out
        /// (nothing calls them).
        public static Dictionary<string, string> Changed(JsonObject record, IReadOnlyDictionary<string, string> installed)
        {
            var recorded = record["bindings"] as JsonObject ?? new JsonObject();
            var changed = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (entry, signature) in installed)
            {
                var was = recorded[entry]?.GetValue<string>();
                if (was == null) changed[entry] = "new in the game's Steamworks.NET";
                else if (was != signature) changed[entry] = $"was {was}, now {signature}";
            }
            return changed;
        }

        /// Every difference between the record and the build at `dataDir`, for --check-steam.
        public static List<string> Differences(JsonObject record, string dataDir)
        {
            var now = Make(dataDir);
            var problems = new List<string>();
            var installed = (now["bindings"] as JsonObject)!.ToDictionary(p => p.Key, p => p.Value!.GetValue<string>());
            foreach (var (entry, why) in Changed(record, installed)) problems.Add($"binding {entry}: {why}");
            foreach (var (entry, _) in record["bindings"] as JsonObject ?? new JsonObject())
                if (!installed.ContainsKey(entry)) problems.Add($"binding {entry}: gone from the game's Steamworks.NET");
            var was = (record["steamApi64"]?["exports"] as JsonArray ?? new JsonArray()).Select(n => n!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
            var exports = (now["steamApi64"]!["exports"] as JsonArray)!.Select(n => n!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
            foreach (var e in exports.Except(was).Order(StringComparer.Ordinal)) problems.Add($"steam_api64.dll: new export {e}");
            foreach (var e in was.Except(exports).Order(StringComparer.Ordinal)) problems.Add($"steam_api64.dll: export {e} gone");
            var version = record["steamApi64"]?["version"]?.GetValue<string>();
            if (version != now["steamApi64"]!["version"]!.GetValue<string>()) problems.Add($"steam_api64.dll: version {now["steamApi64"]!["version"]}, recorded {version}");
            return problems;
        }

        /// `--check-steam check|write` against the build at `gameDir`: 0 when it matches (or was
        /// written), 1 with each difference and what to do.
        public static int Tool(string gameDir, string mode)
        {
            var dataDir = Directory.GetDirectories(gameDir, "*_Data").FirstOrDefault() ?? Path.Combine(gameDir, "OxygenNotIncluded_Data");
            if (!File.Exists(GameLibrary(dataDir)))
            {
                Console.WriteLine($"check-steam {Path.GetFileName(gameDir.TrimEnd('/', '\\'))}: skipped, not a Windows build (no Plugins/x86_64/steam_api64.dll)");
                return 0;
            }
            if (mode == "write")
            {
                var path = Path.Combine(AppContext.BaseDirectory, "steam-record.json");
                var text = Make(dataDir).ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";
                File.WriteAllText(path, text, new UTF8Encoding(false));
                Console.WriteLine($"check-steam: wrote {path} (copy it to src/OniMoono.Host/Sandbox/Steam/steam-record.json)");
                return 0;
            }
            var record = JsonNode.Parse(Embedded()) as JsonObject ?? new JsonObject();
            var problems = Differences(record, dataDir);
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(gameDir));
            if (problems.Count == 0)
            {
                Console.WriteLine($"check-steam {name}: Steamworks matches the stand-in's record ({(record["bindings"] as JsonObject)?.Count} bindings, steam_api64 {record["steamApi64"]?["version"]})");
                return 0;
            }
            Console.WriteLine($"check-steam {name}: Steamworks changed since the sandbox's Steam stand-in was generated:");
            foreach (var p in problems) Console.WriteLine("  " + p);
            Console.WriteLine("  To do (docs/GAME-UPDATES.md): run tools/SteamBroker/gen.py on the new Steamworks.NET, review the table");
            Console.WriteLine("  (src/OniMoono.Host/Sandbox/Steam/steam-exports.json) for each new export, look hard at any new function that");
            Console.WriteLine("  takes a path or starts something, then write the record: OniMoono --game DIR --check-steam write.");
            return 1;
        }
    }
}
