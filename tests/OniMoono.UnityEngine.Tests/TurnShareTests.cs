using System;
using System.Collections.Generic;
using OniMoono.GameTweaks;
using Xunit;

namespace OniMoono.Tests
{
    /// The critter-needs-first game tweak's share of the critters' turns
    /// (src/OniMoono.GameTweaks/TurnShare.cs) and the critters that wait for one
    /// (WaitingTurns.cs), compiled in here.
    public class TurnShareTests
    {
        static readonly Func<string, bool> always = _ => true;

        [Fact]
        public void OneAskInFiveTurnsAndTheNeedsTakeThemInRotation()
        {
            var share = new TurnShare();
            var asks = new int[3];
            bool third = false;
            Func<bool>[] needs = { () => { asks[0]++; return true; }, () => { asks[1]++; return true; }, () => { if (third) asks[2]++; return third; } };
            for (int frame = 0; frame < 100; frame++) Assert.Equal(1, share.Serve(5, needs));
            // The third has none waiting: the other two take its asks.
            Assert.Equal(new[] { 50, 50, 0 }, asks);
            third = true;
            Array.Clear(asks);
            for (int frame = 0; frame < 300; frame++) share.Serve(5, needs);
            Assert.Equal(new[] { 100, 100, 100 }, asks);
            // brain-rate giving the group 1 turn a frame: one ask every 5 frames.
            int total = 0;
            for (int frame = 0; frame < 100; frame++) total += share.Serve(1, needs);
            Assert.Equal(20, total);
            // more-critter-turns giving it 40: 8 asks a frame, in rotation still.
            Array.Clear(asks);
            for (int frame = 0; frame < 30; frame++) Assert.Equal(8, share.Serve(40, needs));
            Assert.Equal(new[] { 80, 80, 80 }, asks);
        }

        [Fact]
        public void NoneWaitingSavesUpOneAskAtMost()
        {
            var share = new TurnShare();
            bool waits = false;
            Func<bool>[] needs = { () => waits };
            for (int frame = 0; frame < 100; frame++) Assert.Equal(0, share.Serve(5, needs));
            waits = true;
            Assert.Equal(1, share.Serve(0, needs));
            Assert.Equal(0, share.Serve(0, needs));
        }

        [Fact]
        public void TheFirstStillReadyIsAsked()
        {
            var turns = new WaitingTurns<string>();
            foreach (var key in new[] { "a", "b", "c", "a" }) turns.Add(key);
            Assert.Equal(3, turns.Count);
            turns.Remove("a");
            var asked = new List<string>();
            Assert.True(turns.Serve(key => key != "b", asked.Add));
            Assert.Equal(new[] { "c" }, asked);
            Assert.Equal(0, turns.Count);
            Assert.False(turns.Serve(always, asked.Add));
        }

        [Fact]
        public void APlaceLeftIsNotTakenUpAgain()
        {
            var turns = new WaitingTurns<string>();
            turns.Add("a");
            turns.Add("b");
            turns.Remove("a");
            turns.Add("a");
            var asked = new List<string>();
            while (turns.Serve(always, asked.Add)) { }
            Assert.Equal(new[] { "b", "a" }, asked);
            turns.Add("c");
            turns.Clear();
            Assert.False(turns.Serve(always, asked.Add));
        }

        [Fact]
        public void ACrowdOfHungryCrittersLeavesTheOthersTheirTurns()
        {
            // #233: 1,300 critters that wait for a turn to eat again right after each one, and
            // 400 others; 5 turns a frame, the priority queue first. A groomer calls one of the
            // others every 50 frames, through the same queue.
            const int Hungry = 1300, N = 1700, PerFrame = 5, Frames = 20000;
            var critters = new string[N];
            var index = new Dictionary<string, int>();
            for (int i = 0; i < N; i++) index[critters[i] = "c" + i] = i;
            var last = new int[N];
            var priority = new Queue<string>();
            var waiting = new WaitingTurns<string>();
            for (int i = 0; i < Hungry; i++) waiting.Add(critters[i]);
            var share = new TurnShare();
            Func<bool>[] needs = { () => waiting.Serve(always, priority.Enqueue) };
            int next = 0, worst = 0, worstCall = 0, called = -1, calledAt = 0;
            for (int frame = 1; frame <= Frames; frame++)
            {
                if (frame % 50 == 0)
                {
                    called = Hungry + frame / 50 % (N - Hungry);
                    calledAt = frame;
                    priority.Enqueue(critters[called]);
                }
                for (int t = 0; t < PerFrame; t++)
                {
                    int i;
                    if (priority.Count > 0) i = index[priority.Dequeue()];
                    else { i = next; next = (next + 1) % N; }
                    if (i < Hungry) { waiting.Remove(critters[i]); waiting.Add(critters[i]); }
                    else worst = Math.Max(worst, frame - last[i]);
                    if (i == called) { worstCall = Math.Max(worstCall, frame - calledAt); called = -1; }
                    last[i] = frame;
                }
                share.Serve(PerFrame, needs);
            }
            // The round robin keeps 4 in 5, less the calls: a round takes a quarter of N, not more.
            Assert.True(worst <= N / (PerFrame - 1) + 5, $"another critter waited {worst} frames");
            Assert.Equal(0, worstCall);
        }

        [Fact]
        public void AFrameAllocatesNothing()
        {
            var critters = new string[500];
            for (int i = 0; i < critters.Length; i++) critters[i] = "c" + i;
            var waiting = new WaitingTurns<string>();
            var share = new TurnShare();
            Action<string> ask = _ => { };
            Func<bool>[] needs = { () => waiting.Serve(always, ask) };
            void Frames(int count)
            {
                for (int frame = 0; frame < count; frame++)
                {
                    for (int t = 0; t < 4; t++)
                    {
                        var c = critters[(frame * 4 + t) % critters.Length];
                        waiting.Remove(c);
                        waiting.Add(c);
                    }
                    share.Serve(5, needs);
                }
            }
            Frames(5000);
            long before = GC.GetAllocatedBytesForCurrentThread();
            Frames(10000);
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }
}
