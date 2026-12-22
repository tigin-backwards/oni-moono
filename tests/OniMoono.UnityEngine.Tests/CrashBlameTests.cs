using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using OniMoono.GameTweaks;
using OniMoono.Host;
using Xunit;

namespace OniMoono.Tests
{
    /// The fix-crash-blame tweak's rules (src/OniMoono.GameTweaks/CrashBlameCore.cs) and its
    /// reference reader (src/OniMoono.Host/CrashBlameRefs.cs), on a made-up game and mods
    /// compiled here into files in their own folders, as KMod loads mods.
    public class CrashBlameTests
    {
        const string GameSource = @"
namespace Made
{
    public class Game
    {
        public static void Throw() => throw new System.InvalidOperationException(""game"");
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static int Run(string s) { if (s == null) throw new System.ArgumentNullException(nameof(s)); return s.Length; }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static int Patched(string s) { if (s == null) throw new System.ArgumentNullException(nameof(s)); return s.Length; }
        public static void Gone(int a) { }
        public static void ThrowMissing() => throw new System.MissingMethodException(""Method not found: 'Void Made.Game.Gone(Int32)'."");
        public static void Wrap(System.Action a) { try { a(); } catch (System.Exception e) { throw new System.InvalidOperationException(""wrapped"", e); } }
    }
}";

        const string ModASource = @"
namespace ModA
{
    public static class Code
    {
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static void Boom() { object o = null; o.ToString(); }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static void CallGame() => Made.Game.Throw();
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static int ParseBad() => int.Parse(""x"");
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static void OutOfMemory() => throw new System.OutOfMemoryException();
        public static void UsesGone() => Made.Game.Gone(1);
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        public static void CallMissing() => Made.Game.ThrowMissing();
        public static bool Prefix() => true;
        public static System.Collections.Generic.IEnumerable<HarmonyLib.CodeInstruction> Transpiler(System.Collections.Generic.IEnumerable<HarmonyLib.CodeInstruction> i) => i;
    }
}";

        const string ModBSource = @"
namespace ModB
{
    public static class Code
    {
        public static void Postfix() { }
        public static void UsesGone() => Made.Game.Gone(2);
        public static void UsesOther() => Made.Game.Throw();
    }
}";

        sealed class Built
        {
            public Assembly Game, ModA, ModB;
            public string GamePath, ModAPath, ModBPath, ModAFolder, ModBFolder;
        }

        static readonly Lazy<Built> built = new(Build);

        static Built Build()
        {
            var root = Path.Combine(Path.GetTempPath(), "moono-crash-blame-" + Guid.NewGuid().ToString("N"));
            var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")).Split(Path.PathSeparator)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(p) is "netstandard.dll" or "mscorlib.dll")
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();
            var harmony = MetadataReference.CreateFromFile(typeof(Harmony).Assembly.Location);
            string Compile(string name, string folder, string source, params MetadataReference[] extra)
            {
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, name + ".dll");
                var c = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source)], tpa.Concat(extra),
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));
                var r = c.Emit(path);
                Assert.True(r.Success, string.Join("\n", r.Diagnostics));
                return path;
            }
            var b = new Built { ModAFolder = Path.Combine(root, "mods", "Local", "ModA"), ModBFolder = Path.Combine(root, "mods", "Local", "ModB") };
            b.GamePath = Compile("MadeGame", Path.Combine(root, "game"), GameSource);
            var game = MetadataReference.CreateFromFile(b.GamePath);
            b.ModAPath = Compile("ModA", b.ModAFolder, ModASource, game, harmony);
            b.ModBPath = Compile("ModB", b.ModBFolder, ModBSource, game);
            b.Game = Assembly.LoadFrom(b.GamePath);
            b.ModA = Assembly.LoadFrom(b.ModAPath);
            b.ModB = Assembly.LoadFrom(b.ModBPath);
            return b;
        }

        static readonly string runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location);

        static (CrashBlameCore Core, List<string> Log, BlameMod A, BlameMod B) Setup(Func<BlameMod, MissingMember, bool> references = null)
        {
            var b = built.Value;
            var log = new List<string>();
            var core = new CrashBlameCore
            {
                IsFramework = a => a == typeof(Harmony).Assembly || (!a.IsDynamic && Path.GetDirectoryName(a.Location) == runtimeDir),
                OriginalOf = Harmony.GetOriginalMethodFromStackframe,
                PatchesOf = PatchesOf,
                References = references,
                Log = log.Add,
            };
            var a = new BlameMod { Title = "Mod A", Folder = b.ModAFolder };
            a.Assemblies.Add(b.ModA);
            var bm = new BlameMod { Title = "Mod B", Folder = b.ModBFolder };
            bm.Assemblies.Add(b.ModB);
            return (core, log, a, bm);
        }

        static IEnumerable<(MethodInfo, string)> PatchesOf(MethodBase original)
        {
            var info = Harmony.GetPatchInfo(original);
            if (info == null) yield break;
            foreach (var p in info.Prefixes) yield return (p.PatchMethod, "prefix");
            foreach (var p in info.Postfixes) yield return (p.PatchMethod, "postfix");
            foreach (var p in info.Transpilers) yield return (p.PatchMethod, "transpiler");
        }

        static Exception Catch(Action a)
        {
            try { a(); }
            catch (Exception e) { return e; }
            throw new InvalidOperationException("nothing thrown");
        }

        static Action Call(Assembly assembly, string type, string method, params object[] args) =>
            () =>
            {
                try { assembly.GetType(type, true).GetMethod(method).Invoke(null, args); }
                catch (TargetInvocationException e) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw(); }
            };

        static string Blames(List<Blame> blames) => string.Join("; ", blames.Select(x => $"{x.Mod.Title} {(x.Definite ? "definite" : "suspect")} {x.Rule}"));

        [Fact]
        public void TheModWhoseCodeThrewIsBlamed()
        {
            var (core, _, a, b) = Setup();
            var e = Catch(Call(built.Value.ModA, "ModA.Code", "Boom"));
            var blames = core.Analyze([a, b], e, "");
            Assert.Equal("Mod A definite throw site in its code", Blames(blames));
        }

        [Fact]
        public void ARuntimeMethodItCalledIsNotTheThrowSite()
        {
            var (core, _, a, b) = Setup();
            var e = Catch(Call(built.Value.ModA, "ModA.Code", "ParseBad"));
            Assert.IsType<FormatException>(e);
            Assert.Equal("Mod A definite throw site in its code", Blames(core.Analyze([a, b], e, "")));
        }

        [Fact]
        public void AModThatCalledTheGameCodeThatThrewIsOnlyASuspect()
        {
            var (core, _, a, b) = Setup();
            var e = Catch(Call(built.Value.ModA, "ModA.Code", "CallGame"));
            Assert.Equal("Mod A suspect its code called the code that threw", Blames(core.Analyze([a, b], e, "")));
        }

        [Fact]
        public void TheInnermostExceptionsThrowSiteCounts()
        {
            var (core, _, a, b) = Setup();
            var boom = (Action)Delegate.CreateDelegate(typeof(Action), built.Value.ModA.GetType("ModA.Code").GetMethod("Boom"));
            var e = Catch(Call(built.Value.Game, "Made.Game", "Wrap", boom));
            Assert.IsType<InvalidOperationException>(e);
            Assert.NotNull(e.InnerException);
            Assert.Equal("Mod A definite throw site in its code", Blames(core.Analyze([a, b], e, "")));
        }

        [Fact]
        public void NoModIsBlamedForTheRuntimesOwnExceptions()
        {
            var (core, log, a, b) = Setup();
            var e = Catch(Call(built.Value.ModA, "ModA.Code", "OutOfMemory"));
            Assert.Empty(core.Analyze([a, b], e, ""));
            Assert.Contains(log, l => l.Contains("OutOfMemoryException"));
            Assert.Empty(core.Analyze([a, b], new InvalidOperationException("x", new InsufficientExecutionStackException()), ""));
        }

        [Fact]
        public void TheGamesOwnExceptionBlamesNoMod()
        {
            var (core, _, a, b) = Setup();
            var e = Catch(Call(built.Value.Game, "Made.Game", "Run", new object[] { null }));
            Assert.Empty(core.Analyze([a, b], e, ""));
        }

        [Fact]
        public void AnAssemblySeveralModsLoadMakesEachASuspect()
        {
            var (core, _, a, b) = Setup();
            b.Assemblies.Add(built.Value.ModA);
            var e = Catch(Call(built.Value.ModA, "ModA.Code", "Boom"));
            var blames = core.Analyze([a, b], e, "");
            Assert.Equal(2, blames.Count);
            Assert.All(blames, x => Assert.False(x.Definite));
        }

        [Fact]
        public void TheMessageNamingAFolderOrAnAssemblyBlamesItsMod()
        {
            var (core, _, a, b) = Setup();
            var file = Path.Combine(b.Folder, "anim", "x.bytes").Replace('/', '\\');
            Assert.Equal("Mod B definite the message names its folder", Blames(core.Analyze([a, b], new FileNotFoundException($"Could not find file '{file}'."), "")));
            Assert.Equal("Mod B definite the message names its folder", Blames(core.Analyze([a, b], null, $"Exception while loading mod ModB at {b.Folder}.")));
            Assert.Equal("Mod A definite the message names its assembly",
                Blames(core.Analyze([a, b], new TypeLoadException("Method 'X' in type 'ModA.Code' from assembly 'ModA, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null' does not have an implementation."), "")));
            // A namespace or a longer folder name is not the mod's.
            Assert.Empty(core.Analyze([a, b], new InvalidCastException("Unable to cast object of type 'ModA.Code' to type 'X'."), ""));
            Assert.Empty(core.Analyze([a, b], new FileNotFoundException($"Could not find file '{b.Folder}Extra/x'."), ""));
        }

        [Fact]
        public void APrefixOrTranspilerOnTheMethodThatThrewIsASuspectAndAPostfixIsNot()
        {
            var b = built.Value;
            var (core, _, a, modB) = Setup();
            var harmony = new Harmony("crash-blame-tests");
            var run = b.Game.GetType("Made.Game").GetMethod("Run");
            var patched = b.Game.GetType("Made.Game").GetMethod("Patched");
            try
            {
                harmony.Patch(run, prefix: new HarmonyMethod(b.ModA.GetType("ModA.Code").GetMethod("Prefix")), postfix: new HarmonyMethod(b.ModB.GetType("ModB.Code").GetMethod("Postfix")));
                var e = Catch(() => run.Invoke(null, [null]));
                e = e is TargetInvocationException t ? t.InnerException : e;
                Assert.IsType<ArgumentNullException>(e);
                Assert.Equal("Mod A suspect prefixes the method that threw", Blames(core.Analyze([a, modB], e, "")));

                harmony.Patch(patched, transpiler: new HarmonyMethod(b.ModA.GetType("ModA.Code").GetMethod("Transpiler")));
                e = Catch(() => patched.Invoke(null, [null]));
                e = e is TargetInvocationException t2 ? t2.InnerException : e;
                Assert.Equal("Mod A suspect transpiles the method that threw", Blames(core.Analyze([a, modB], e, "")));
            }
            finally { harmony.UnpatchAll("crash-blame-tests"); }
        }

        [Fact]
        public void TheOnlyModReferencingAMissingMemberIsBlamed()
        {
            var b = built.Value;
            var e = new MissingMethodException("Method not found: 'Void Made.Game.Gone(Int32)'.");
            var (core, _, a, modB) = Setup((m, missing) => m.Assemblies.Any(x => CrashBlameRefs.References(x.Location, (int)missing.Kind, missing.TypeName, missing.Namespace, missing.Name, missing.Parameters, missing.Return)));
            // Both reference it, and neither's code ran: suspects.
            Assert.Equal("Mod A suspect one of 2 mods referencing the missing method Game.Gone(Int32); Mod B suspect one of 2 mods referencing the missing method Game.Gone(Int32)",
                Blames(core.Analyze([a, modB], e, "")));
            // Only Mod A loaded.
            Assert.Equal("Mod A definite the only mod referencing the missing method Game.Gone(Int32)", Blames(core.Analyze([a], e, "")));
            // Another signature is another member.
            Assert.False(CrashBlameRefs.References(b.ModAPath, 0, "Game", "Made", "Gone", ["String"], "Void"));
            Assert.True(CrashBlameRefs.References(b.ModBPath, 0, "Game", "Made", "Gone", null, null));
            Assert.True(CrashBlameRefs.References(b.ModBPath, 2, "Game", "Made", null, null, null));
            Assert.False(CrashBlameRefs.References(b.ModBPath, 2, "Gone", "Made", null, null, null));
        }

        [Fact]
        public void OfModsReferencingAMissingMemberTheOneWhoseCodeRanIsBlamed()
        {
            var (core, _, a, b) = Setup((m, missing) => true);
            // The game's code threw it, called by Mod A's; both mods reference the member.
            var e = Catch(Call(built.Value.ModA, "ModA.Code", "CallMissing"));
            Assert.IsType<MissingMethodException>(e);
            Assert.Equal("Mod A definite the only one of 2 mods referencing the missing method Game.Gone(Int32) whose code was running", Blames(core.Analyze([a, b], e, "")));
        }

        [Fact]
        public void ALoggedErrorBlamesTheModThatLoggedIt()
        {
            var (core, _, a, b) = Setup();
            // A frame of Mod A's code: its Boom's frame from a caught exception.
            var e = Catch(Call(built.Value.ModA, "ModA.Code", "Boom"));
            var fromModA = new StackTrace(new StackTrace(e, false).GetFrame(0));
            Assert.Equal("Mod A definite logged the error from its code", Blames(core.Analyze([a, b], null, "Something failed", fromModA)));
            // Without an exception, a suspect rule never applies.
            var game = Catch(Call(built.Value.ModA, "ModA.Code", "CallGame"));
            Assert.Empty(core.Analyze([a, b], null, "Something failed", new StackTrace(new StackTrace(game, false).GetFrame(0))));
        }

        [Theory]
        [InlineData("Method not found: 'Void UnityEngine.Renderer.set_allowOcclusionWhenDynamic(Boolean)'.", "method Renderer.set_allowOcclusionWhenDynamic(Boolean)", "Void")]
        [InlineData("Method not found: void Klei.CustomSettings.ListSettingConfig..ctor(string,string,string,System.Collections.Generic.List`1<Klei.CustomSettings.SettingLevel>)",
            "method ListSettingConfig..ctor(String,String,String,List)", "Void")]
        [InlineData("Method not found: System.Collections.IEnumerator .Cmps`1.GetEnumerator()", "method Cmps.GetEnumerator()", "IEnumerator")]
        [InlineData("Method not found: void .Accessory..ctor(string,ResourceSet,AccessorySlot,HashedString,KAnim/Build/Symbol)",
            "method Accessory..ctor(String,ResourceSet,AccessorySlot,HashedString,Symbol)", "Void")]
        [InlineData("Method not found: void .Mode.RemoveOffscreenTargets<!0>(System.Collections.Generic.ICollection`1<!!0>,Vector2I,Vector2I,System.Action`1<!!0>)",
            "method Mode.RemoveOffscreenTargets(ICollection,Vector2I,Vector2I,Action)", "Void")]
        public void MissingMethodsAreReadFromBothRuntimesMessages(string message, string member, string ret)
        {
            var m = MissingMember.Of(new MissingMethodException(message));
            Assert.Equal(member, m.ToString());
            Assert.Equal(ret, m.Return);
        }

        [Fact]
        public void MissingFieldsAndTypesAreReadFromBothRuntimesMessages()
        {
            var f = MissingMember.Of(new MissingFieldException("Field not found: System.Collections.Generic.List`1<Crop/CropVal> TUNING.CROPS.CROP_TYPES Due to: Could not find field in class"));
            Assert.Equal(("CROPS", "TUNING", "CROP_TYPES", "List"), (f.TypeName, f.Namespace, f.Name, f.Return));
            f = MissingMember.Of(new MissingFieldException("Field not found: 'TemperatureOverlayInfraredVisualizerBase.updateCBHandle'."));
            Assert.Equal(("TemperatureOverlayInfraredVisualizerBase", "updateCBHandle"), (f.TypeName, f.Name));
            var t = MissingMember.Of(new TypeLoadException("Could not load type 'Worker' from assembly 'Assembly-CSharp, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null'."));
            Assert.Equal((MissingMember.Kinds.Type, "Worker"), (t.Kind, t.TypeName));
            t = MissingMember.Of(new TypeLoadException("Could not resolve type with token 01000071 from typeref (expected class 'Klei.AI.Worker' in assembly 'Assembly-CSharp, Version=0.0.0.0')"));
            Assert.Equal(("Worker", "Klei.AI"), (t.TypeName, t.Namespace));
            t = MissingMember.Of(new TypeLoadException("Could not load type MinionStatsPanel, Assembly-CSharp, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null"));
            Assert.Equal("MinionStatsPanel", t.TypeName);
            Assert.Null(MissingMember.Of(new TypeLoadException("Failure has occurred while loading a type.")));
            Assert.Null(MissingMember.Of(new EntryPointNotFoundException("Unable to find an entry point named 'x' in DLL 'y'.")));
        }

        [Fact]
        public void AnExceptionsInnerOnesComeFirst()
        {
            var inner = new InvalidOperationException("inner");
            var loader = new TypeLoadException("loader");
            var outer = new TargetInvocationException(new AggregateException(inner, new ReflectionTypeLoadException([], [loader])));
            Assert.Equal(["inner", "loader", "ReflectionTypeLoadException", "AggregateException", "TargetInvocationException"],
                CrashBlameCore.Flatten(outer).Select(x => x is InvalidOperationException or TypeLoadException ? x.Message : x.GetType().Name));
        }
    }
}
