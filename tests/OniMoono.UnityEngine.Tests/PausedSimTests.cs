using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OniMoono.GameTweaks;
using OniMoono.Host;
using Xunit;
using Cecil = Mono.Cecil;

namespace OniMoono.Tests
{
    /// The paused-sim game tweak: which paused frames call the sim (PausedSimCore) and the
    /// rewrite that counts the messages the game sends it (SimMessageCount).
    public class PausedSimTests
    {
        const int Window = PausedSimCore.FlowWindow, Rested = Window + 2;

        /// The game was just paused.
        static PausedSimCore Paused()
        {
            var core = new PausedSimCore();
            core.Resume();
            return core;
        }

        /// Paused frames at 100 fps from `now`; returns which called the sim.
        static List<int> Frames(ref PausedSimCore core, int count, ref float now, ref int sent, int messageAt = -1, Func<int, bool> input = null)
        {
            var called = new List<int>();
            for (int i = 0; i < count; i++, now += 0.01f)
            {
                if (i == messageAt) sent++;
                if (core.Call(sent, input?.Invoke(i) ?? false, now)) called.Add(i);
            }
            return called;
        }

        [Fact]
        public void AQuietPauseCallsFiveTimesASecond()
        {
            var core = Paused();
            float now = 10;
            int sent = 0;
            var called = Frames(ref core, 1000, ref now, ref sent);
            Assert.Equal(Enumerable.Range(0, Window), called.Take(Window));
            Assert.InRange(called.Count, Window + 45, Window + 50);
            Assert.All(called.Skip(Window).Zip(called.Skip(Window + 1)), p => Assert.InRange(p.Second - p.First, 19, 21));
        }

        [Fact]
        public void AMessageCallsAtOnceAndUntilItsResultsAreIn()
        {
            var core = Paused();
            float now = 10;
            int sent = 0;
            Frames(ref core, Rested, ref now, ref sent);
            Assert.Equal(new[] { 2, 3, 4 }, Frames(ref core, 15, ref now, ref sent, messageAt: 2));
        }

        [Fact]
        public void AMessageSentForTheResultsStartsAgain()
        {
            var core = Paused();
            float now = 10;
            int sent = 0;
            Frames(ref core, Rested, ref now, ref sent);
            sent++; // a dug tile: its results come back with the second call and make debris
            Assert.True(core.Call(sent, false, now));
            Assert.True(core.Call(sent, false, now));
            sent++;
            for (int i = 0; i < PausedSimCore.Settle; i++) Assert.True(core.Call(sent, false, now));
            Assert.False(core.Call(sent, false, now));
        }

        [Fact]
        public void InputCallsAtOnceAndADragEveryFrame()
        {
            var core = Paused();
            float now = 10;
            int sent = 0;
            Frames(ref core, Rested, ref now, ref sent);
            Assert.Equal(new[] { 1, 2, 3 }, Frames(ref core, 10, ref now, ref sent, input: i => i == 1));
            Assert.Equal(Enumerable.Range(1, 12), Frames(ref core, 15, ref now, ref sent, input: i => i is >= 1 and <= 10));
        }

        [Fact]
        public void TheFirstFrameAfterAPauseOwesTheCallLeftOut()
        {
            var core = Paused();
            float now = 10;
            int sent = 0;
            Frames(ref core, Window, ref now, ref sent);
            Assert.False(core.Resume()); // the last paused frame called the sim
            Frames(ref core, Rested, ref now, ref sent);
            Assert.True(core.Resume());
            Assert.False(core.Resume());
            // Pausing again calls the sim at once, until the flow's window has ended.
            Assert.Equal(Enumerable.Range(0, Window), Frames(ref core, Rested, ref now, ref sent));
        }

        [Fact]
        public void EveryCallsOwnMessagesAreNotCounted()
        {
            int before = SimMessageCount.Sent;
            foreach (int id in new[] { SimMessageCount.PrepareGameData, SimMessageCount.NewGameFrame, SimMessageCount.SetDebugProperties }) SimMessageCount.Note(id);
            Assert.Equal(before, SimMessageCount.Sent);
            SimMessageCount.Note(833038498); // Dig
            Assert.Equal(before + 1, SimMessageCount.Sent);
        }

        /// The game's Sim: its two entry points count and call the P/Invokes behind them, every
        /// other method stays as it was, and the ids left out are the game's.
        [Fact]
        public void TheGamesEntryPointsAreCounted()
        {
            var path = Path.Combine(GameInstall.DataDir, "Managed", "Assembly-CSharp.dll");
            var resolver = new Cecil.DefaultAssemblyResolver();
            resolver.AddSearchDirectory(Path.GetDirectoryName(path));
            using var module = Cecil.ModuleDefinition.ReadModule(path, new Cecil.ReaderParameters { AssemblyResolver = resolver });
            int methods = module.GetType("Sim").Methods.Count;
            Assert.Equal(2, SimMessageCount.RewriteModule(module));
            Assert.Equal(0, SimMessageCount.RewriteModule(module)); // not twice
            var image = new MemoryStream();
            module.Write(image);
            image.Position = 0;
            using var back = Cecil.ModuleDefinition.ReadModule(image, new Cecil.ReaderParameters { AssemblyResolver = resolver });
            var sim = back.GetType("Sim");
            Assert.Equal(methods + 2, sim.Methods.Count);
            foreach (var name in SimMessageCount.Entries)
            {
                var entry = sim.Methods.Single(m => m.Name == name);
                var native = sim.Methods.Single(m => m.Name == SimMessageCount.NativeName(name));
                Assert.False(entry.IsPInvokeImpl);
                Assert.True(native.IsPInvokeImpl);
                Assert.Equal(name, native.PInvokeInfo.EntryPoint);
                Assert.Equal("SimDLL", native.PInvokeInfo.Module.Name);
                Assert.Equal(entry.Parameters.Select(p => p.ParameterType.FullName), native.Parameters.Select(p => p.ParameterType.FullName));
                if (entry.HasBody) // a reference assembly's rewritten method has its body too
                    Assert.Equal(2, entry.Body.Instructions.Count(i => i.OpCode.Code == Cecil.Cil.Code.Call));
            }
            var ids = back.GetType("SimMessageHashes").Fields.Where(f => f.HasConstant).ToDictionary(f => f.Name, f => (int)f.Constant);
            Assert.Equal(SimMessageCount.PrepareGameData, ids["PrepareGameData"]);
            Assert.Equal(SimMessageCount.NewGameFrame, ids["SimFrameManager_NewGameFrame"]);
            Assert.Equal(SimMessageCount.SetDebugProperties, ids["SetDebugProperties"]);
        }
    }
}
