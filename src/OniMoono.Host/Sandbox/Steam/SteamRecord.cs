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
    /// The records (embedded), one a system: steam-record.json (Windows), steam-record-linux.json
    /// and steam-record-macos.json. Each holds the SDK, Steamworks.NET's version, each binding's
    /// managed signature (its parameter and return types and marshaling, read from the game's
    /// com.rlabrecque.steamworks.net.dll for that system) and Valve's library's exports and
    /// version: steam_api64.dll's file version, libsteam_api.so's SHA-256 (Linux has no version
    /// resource and no re-signing), libsteam_api.dylib's bundle version. Exports by name, not the
    /// file's hash: build 766087 re-signed every Windows DLL without changing them.
    ///
    /// At start the launcher compares the installed game's bindings: one whose signature changed,
    /// or one the record doesn't have, is refused, as a steam block ("signature changed since the
    /// broker was generated"); Steam stays on for the rest. `--check-steam` (check.sh, every
    /// frozen build of each system) fails on any difference, so the stand-in is made again promptly.
    [RunsRarely("for a check from the command line")]
    internal static class SteamRecord
    {
        public const string Windows = "windows", Linux = "linux", MacOS = "macos";

        /// This system's name in the records.
        public static string Here => OperatingSystem.IsWindows() ? Windows : OperatingSystem.IsMacOS() ? MacOS : Linux;

        /// The name Steamworks.NET binds on `platform`.
        public static string LibraryNameOf(string platform) => platform == Windows ? "steam_api64" : "steam_api";

        public static string ResourceOf(string platform) => platform == Windows ? "steam-record.json" : $"steam-record-{platform}.json";

        public static string GameBindings(string dataDir) => Path.Combine(dataDir, "Managed", "com.rlabrecque.steamworks.net.dll");

        /// Valve's library in the game at `dataDir` (its *_Data folder; macOS: the app's
        /// Contents/Resources/Data) for `platform`.
        public static string GameLibrary(string dataDir, string? platform = null)
        {
            switch (platform ?? Here)
            {
                case Windows:
                    return Path.Combine(dataDir, "Plugins", "x86_64", "steam_api64.dll");
                case MacOS:
                    return Path.GetFullPath(Path.Combine(dataDir, "..", "..", "PlugIns", "steam_api.bundle", "Contents", "MacOS", "libsteam_api.dylib"));
                default:
                    string[] candidates =
                    [
                        Path.Combine(dataDir, "Plugins", "AnyCPU", "libsteam_api.so"), Path.Combine(dataDir, "Plugins", "x86_64", "libsteam_api.so"),
                        Path.Combine(dataDir, "Plugins", "libsteam_api.so"),
                    ];
                    return candidates.FirstOrDefault(File.Exists) ?? candidates[0];
            }
        }

        public static string Embedded(string? platform = null)
        {
            var name = ResourceOf(platform ?? Here);
            using var stream = typeof(SteamRecord).Assembly.GetManifestResourceStream(name)
                               ?? throw new InvalidOperationException($"{name} is not in the host");
            return new StreamReader(stream).ReadToEnd();
        }

        /// The record's library part ("steamApi64" in the Windows record, "library" in the others).
        public static JsonObject? LibraryOf(JsonObject record) => (record["steamApi64"] ?? record["library"]) as JsonObject;

        /// Each binding of `library` in the assembly's NativeMethods: entry point -> signature.
        public static SortedDictionary<string, string> Bindings(string assemblyPath, string? library = null)
        {
            library ??= LibraryNameOf(Here);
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

        /// Valve's library's export names and version: a PE file's (its file version, from
        /// VS_FIXEDFILEINFO), an ELF shared object's (its defined dynamic symbols; "sha256 …" of the
        /// file), or a Mach-O image's (its arm64 slice's export trie, without the leading
        /// underscore; the bundle's CFBundleVersion, else "sha256 …").
        public static (SortedSet<string> Exports, string Version) Library(string path)
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 4 && bytes[0] == 0x7F && bytes[1] == (byte)'E' && bytes[2] == (byte)'L' && bytes[3] == (byte)'F') return (ElfExports(bytes), Sha(bytes));
            if (bytes.Length >= 4 && (BitConverter.ToUInt32(bytes, 0) is MachOExports.MH_MAGIC_64 or 0xBEBAFECA)) return (MachONames(bytes), BundleVersion(path) ?? Sha(bytes));
            return PeLibrary(bytes);
        }

        static string Sha(byte[] bytes) => "sha256 " + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant()[..16];

        /// An ELF64 file's defined, global or weak, function and object symbols in .dynsym.
        public static SortedSet<string> ElfExports(byte[] f)
        {
            var names = new SortedSet<string>(StringComparer.Ordinal);
            long shoff = BitConverter.ToInt64(f, 0x28);
            int shentsize = BitConverter.ToUInt16(f, 0x3A), shnum = BitConverter.ToUInt16(f, 0x3C);
            for (int i = 0; i < shnum; i++)
            {
                long sh = shoff + (long)i * shentsize;
                if (BitConverter.ToUInt32(f, (int)sh + 4) != 11 /* SHT_DYNSYM */) continue;
                long off = BitConverter.ToInt64(f, (int)sh + 0x18), size = BitConverter.ToInt64(f, (int)sh + 0x20), entsize = BitConverter.ToInt64(f, (int)sh + 0x38);
                int link = BitConverter.ToInt32(f, (int)sh + 0x28);
                long strOff = BitConverter.ToInt64(f, (int)(shoff + (long)link * shentsize) + 0x18);
                for (long at = off + entsize; at + entsize <= off + size; at += entsize)
                {
                    int name = BitConverter.ToInt32(f, (int)at);
                    byte info = f[at + 4];
                    ushort shndx = BitConverter.ToUInt16(f, (int)at + 6);
                    int bind = info >> 4, type = info & 0xF;
                    if (shndx == 0 || bind is not (1 or 2) || type is not (1 or 2)) continue;
                    int end = Array.IndexOf(f, (byte)0, (int)(strOff + name));
                    names.Add(Encoding.ASCII.GetString(f, (int)(strOff + name), end - (int)(strOff + name)));
                }
            }
            return names;
        }

        static SortedSet<string> MachONames(byte[] file)
        {
            var names = new SortedSet<string>(StringComparer.Ordinal);
            var slice = MachOExports.Slice(file, MachOExports.CPU_TYPE_ARM64) ?? throw new InvalidDataException("no arm64 image");
            var image = slice.Span;
            if (MachOExports.TrieInFile(image) is not { } trie) return names;
            foreach (var n in MachOExports.Names(image.Slice((int)trie.At, trie.Size))) names.Add(n.StartsWith('_') ? n[1..] : n);
            return names;
        }

        /// A bundle's CFBundleVersion: the library in Contents/MacOS, its Info.plist beside.
        static string? BundleVersion(string library)
        {
            var plist = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(library) ?? "") ?? "", "Info.plist");
            if (!File.Exists(plist)) return null;
            var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(plist), @"<key>CFBundleVersion</key>\s*<string>([^<]+)</string>");
            return m.Success ? m.Groups[1].Value : null;
        }

        static (SortedSet<string> Exports, string Version) PeLibrary(byte[] bytes)
        {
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

        public static JsonObject Make(string dataDir, string? platform = null)
        {
            platform ??= Here;
            var (exports, version) = Library(GameLibrary(dataDir, platform));
            var bindings = Bindings(GameBindings(dataDir), LibraryNameOf(platform));
            var library = new JsonObject
            {
                ["version"] = version,
                ["exports"] = new JsonArray(exports.Select(e => (JsonNode?)JsonValue.Create(e)).ToArray()),
            };
            var record = new JsonObject
            {
                ["about"] = platform == Windows
                    ? "What Moono's Steam stand-in and table were made for (tools/SteamBroker/gen.py, SteamRecord): the game's Steamworks.NET bindings and steam_api64.dll. Written by OniMoono --game DIR --check-steam write; docs/GAME-UPDATES.md says when."
                    : $"What Moono's Steam stand-in and table were made for on {(platform == MacOS ? "macOS" : "Linux")} (tools/SteamBroker/gen.py, SteamRecord): the game's Steamworks.NET bindings and {Path.GetFileName(GameLibrary(dataDir, platform))}. Written by OniMoono --game DIR --check-steam write; docs/GAME-UPDATES.md says when.",
                ["platform"] = platform,
                ["sdk"] = SteamExports.Sdk,
                ["steamworksNet"] = SteamExports.Bindings,
            };
            if (platform == Windows) record.Remove("platform");
            record[platform == Windows ? "steamApi64" : "library"] = library;
            record["bindings"] = new JsonObject(bindings.Select(b => KeyValuePair.Create(b.Key, (JsonNode?)JsonValue.Create(b.Value))));
            return record;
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
        public static List<string> Differences(JsonObject record, string dataDir, string? platform = null)
        {
            platform ??= Here;
            var now = Make(dataDir, platform);
            var file = Path.GetFileName(GameLibrary(dataDir, platform));
            var problems = new List<string>();
            var installed = (now["bindings"] as JsonObject)!.ToDictionary(p => p.Key, p => p.Value!.GetValue<string>());
            foreach (var (entry, why) in Changed(record, installed)) problems.Add($"binding {entry}: {why}");
            foreach (var (entry, _) in record["bindings"] as JsonObject ?? new JsonObject())
                if (!installed.ContainsKey(entry)) problems.Add($"binding {entry}: gone from the game's Steamworks.NET");
            var was = (LibraryOf(record)?["exports"] as JsonArray ?? new JsonArray()).Select(n => n!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
            var exports = (LibraryOf(now)!["exports"] as JsonArray)!.Select(n => n!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
            foreach (var e in exports.Except(was).Order(StringComparer.Ordinal)) problems.Add($"{file}: new export {e}");
            foreach (var e in was.Except(exports).Order(StringComparer.Ordinal)) problems.Add($"{file}: export {e} gone");
            var version = LibraryOf(record)?["version"]?.GetValue<string>();
            if (version != LibraryOf(now)!["version"]!.GetValue<string>()) problems.Add($"{file}: version {LibraryOf(now)!["version"]}, recorded {version}");
            return problems;
        }

        /// The system a game build at `gameDir` is for, and its data folder: Windows (its
        /// steam_api64.dll), macOS (an .app, or the folder holding one) or Linux (its
        /// libsteam_api.so); null when none of them.
        public static (string Platform, string DataDir)? BuildOf(string gameDir)
        {
            var app = gameDir.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? gameDir
                : Directory.Exists(gameDir) ? Directory.GetDirectories(gameDir, "*.app").FirstOrDefault() : null;
            if (app != null && Directory.Exists(Path.Combine(app, "Contents", "Resources", "Data"))) return (MacOS, Path.Combine(app, "Contents", "Resources", "Data"));
            var dataDir = Directory.Exists(gameDir) ? Directory.GetDirectories(gameDir, "*_Data").FirstOrDefault() : null;
            if (dataDir == null) return null;
            if (File.Exists(GameLibrary(dataDir, Windows))) return (Windows, dataDir);
            if (File.Exists(GameLibrary(dataDir, Linux))) return (Linux, dataDir);
            return null;
        }

        /// `--check-steam check|write` against the build at `gameDir` (Windows, Linux or macOS):
        /// 0 when it matches its system's record (or was written), 1 with each difference and what
        /// to do.
        public static int Tool(string gameDir, string mode)
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(gameDir));
            if (BuildOf(gameDir) is not { } build)
            {
                Console.WriteLine($"check-steam {name}: skipped, no Steam library found (Windows' steam_api64.dll, Linux's libsteam_api.so, macOS's steam_api.bundle)");
                return 0;
            }
            var (platform, dataDir) = build;
            if (!File.Exists(GameLibrary(dataDir, platform)) || !File.Exists(GameBindings(dataDir)))
            {
                Console.WriteLine($"check-steam {name}: skipped, its Steam library or Steamworks.NET is missing");
                return 0;
            }
            if (mode == "write")
            {
                var path = Path.Combine(AppContext.BaseDirectory, ResourceOf(platform));
                var text = Make(dataDir, platform).ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";
                File.WriteAllText(path, text, new UTF8Encoding(false));
                Console.WriteLine($"check-steam: wrote {path} (copy it to src/OniMoono.Host/Sandbox/Steam/{ResourceOf(platform)})");
                return 0;
            }
            var record = JsonText.Parse(Embedded(platform)) as JsonObject ?? new JsonObject();
            var problems = Differences(record, dataDir, platform);
            var file = Path.GetFileName(GameLibrary(dataDir, platform));
            if (problems.Count == 0)
            {
                Console.WriteLine($"check-steam {name}: Steamworks matches the stand-in's {platform} record ({(record["bindings"] as JsonObject)?.Count} bindings, {file} {LibraryOf(record)?["version"]})");
                return 0;
            }
            Console.WriteLine($"check-steam {name}: Steamworks changed since the sandbox's Steam stand-in was generated ({platform}):");
            foreach (var p in problems) Console.WriteLine("  " + p);
            Console.WriteLine("  To do (docs/GAME-UPDATES.md): run tools/SteamBroker/gen.py on the new Steamworks.NET, review the table");
            Console.WriteLine("  (src/OniMoono.Host/Sandbox/Steam/steam-exports.json) for each new export, look hard at any new function that");
            Console.WriteLine($"  takes a path or starts something, then write the record: OniMoono --game DIR --check-steam write ({ResourceOf(platform)}).");
            return 1;
        }
    }
}
