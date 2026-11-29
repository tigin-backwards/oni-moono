using System;
using System.Collections.Generic;
using OniMoono.GameTweaks;
using Xunit;

namespace OniMoono.Tests
{
    /// The scene partitioner's node walks (src/OniMoono.GameTweaks/PartitionerWalkCore.cs), for
    /// fast-partitioner-cleanup and fast-partitioner-events: dropping a node's recorded freed
    /// handles, highest place first, leaves its list as the game's descending walk does, whatever
    /// else the record holds; and the nodes walked are the game's.
    public class PartitionerWalkTests
    {
        /// HybridListHashSet as the game has it: a list and each entry's place, removal by swap.
        sealed class Node
        {
            public readonly List<int> List = new();
            public readonly Dictionary<int, int> Place = new();

            public void Add(int h) { if (Place.TryAdd(h, List.Count)) List.Add(h); }

            public void Remove(int h)
            {
                if (!Place.TryGetValue(h, out int at)) return;
                Place.Remove(h);
                List[at] = List[List.Count - 1];
                List.RemoveAt(List.Count - 1);
                if (at < List.Count) Place[List[at]] = at;
            }
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        [InlineData(5)]
        public void DroppingRecordedHandlesMatchesTheWalk(int seed)
        {
            var random = new Random(seed);
            for (int round = 0; round < 300; round++)
            {
                var node = new Node();
                int n = random.Next(0, 400);
                for (int i = 0; i < n; i++) node.Add(random.Next(100000));
                var freed = new HashSet<int>();
                var removed = new List<int>();
                foreach (var h in node.List)
                    if (random.Next(5) == 0) { freed.Add(h); removed.Add(h); }
                // The record also holds handles already gone from this node, ones removed twice,
                // and live ones (ScenePartitioner.Remove without a free).
                for (int i = 0; i < 10; i++) removed.Add(100000 + random.Next(1000));
                if (removed.Count > 0) removed.Add(removed[random.Next(removed.Count)]);
                if (node.List.Count > 0) removed.Add(node.List[random.Next(node.List.Count)]);
                foreach (var h in removed) if (h >= 100000) freed.Add(h);

                var walked = new List<int>(node.List);
                PartitionerWalkCore.Walk(walked, h => freed.Contains(h));

                var dropping = new List<(int Place, int Handle)>();
                var pending = removed.FindAll(h => node.Place.ContainsKey(h) && !freed.Contains(h));
                PartitionerWalkCore.FreedPlaces(node.Place, removed, h => freed.Contains(h), dropping);
                foreach (var (_, h) in dropping) node.Remove(h);

                Assert.Equal(walked, node.List);
                // The record keeps only the handles still in the node and not freed, in order; so
                // a second call drops nothing, and once those are freed it drops them as the walk.
                Assert.Equal(pending, removed);
                PartitionerWalkCore.FreedPlaces(node.Place, removed, h => freed.Contains(h), dropping);
                Assert.Empty(dropping);
                foreach (var h in pending) freed.Add(h);
                walked = new List<int>(node.List);
                PartitionerWalkCore.Walk(walked, h => freed.Contains(h));
                PartitionerWalkCore.FreedPlaces(node.Place, removed, h => freed.Contains(h), dropping);
                foreach (var (_, h) in dropping) node.Remove(h);
                Assert.Equal(walked, node.List);
                Assert.Empty(removed);
            }
        }

        /// A node a load freed tens of thousands of handles in, some recorded twice: one pass
        /// (it was a search of the dropped list for each, 1.4 s at a late-game colony's first scan).
        [Fact]
        public void ManyFreedHandlesInOneNode()
        {
            var node = new Node();
            for (int i = 0; i < 120000; i++) node.Add(i);
            var removed = new List<int>();
            for (int i = 0; i < 120000; i += 2) removed.Add(i);
            for (int i = 0; i < 120000; i += 6) removed.Add(i);
            var walked = new List<int>(node.List);
            PartitionerWalkCore.Walk(walked, h => h % 2 == 0);
            var dropping = new List<(int Place, int Handle)>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            PartitionerWalkCore.FreedPlaces(node.Place, removed, h => h % 2 == 0, dropping);
            Assert.True(clock.Elapsed.TotalSeconds < 2, $"{clock.Elapsed.TotalMilliseconds:F0} ms");
            Assert.Equal(60000, dropping.Count);
            foreach (var (_, h) in dropping) node.Remove(h);
            Assert.Equal(walked, node.List);
            Assert.Empty(removed);
        }

        /// The partitioner's handles and nodes, run as the game and as the tweaks at once: one slot
        /// table (a 24-bit slot and a byte version per handle, freed slots reused last-in first-out,
        /// as HandleVector), the game's node lists (Sim1000ms scans each dirty node in full, a walk
        /// drops every freed handle it meets) and the tweaks' (the handles removed by node, dropped
        /// by FreedPlaces at a dirty node's scan or walk, kept past a scan by KeepListed).
        sealed class World
        {
            readonly List<byte> versions = new();
            readonly Stack<int> free = new();
            readonly Dictionary<int, int[]> live = new();
            public readonly Node[] Game, Ours;
            readonly bool[] dirty;
            readonly Dictionary<int, List<int>> removed = new();
            readonly bool carry;
            int carried;
            // partitioner-slot-quarantine: freed slots held until a sweep has passed (null: off).
            public readonly SlotQuarantine<int> Held;
            /// Adds whose new handle was still listed in a node: a stale copy naming the new owner.
            public int Aliases;
            readonly List<(int Place, int Handle)> dropping = new();

            public World(int nodes, bool carry, bool quarantine = false, int cap = SlotQuarantine<int>.DefaultCap)
            {
                if (quarantine) Held = new SlotQuarantine<int>(cap);
                Game = new Node[nodes];
                Ours = new Node[nodes];
                for (int i = 0; i < nodes; i++) { Game[i] = new Node(); Ours[i] = new Node(); }
                dirty = new bool[nodes];
                this.carry = carry;
            }

            public bool Freed(int h) => !(live.ContainsKey(h & 0xFFFFFF) && versions[h & 0xFFFFFF] == (byte)(h >> 24));

            public int Add(params int[] nodes)
            {
                int slot = free.Count > 0 ? free.Pop() : Push();
                int h = slot | versions[slot] << 24;
                foreach (var node in Game) if (node.Place.ContainsKey(h)) { Aliases++; break; }
                live[slot] = nodes;
                foreach (var n in nodes) { dirty[n] = true; Game[n].Add(h); Ours[n].Add(h); }
                return h;
            }

            int Push() { versions.Add(0); return versions.Count - 1; }

            public void Free(int h)
            {
                int slot = h & 0xFFFFFF;
                foreach (var n in live[slot])
                {
                    dirty[n] = true;
                    if (!removed.TryGetValue(n, out var list)) removed[n] = list = new List<int>();
                    list.Add(h);
                }
                live.Remove(slot);
                versions[slot]++;
                if (Held != null) Held.Hold(slot, free);
                else free.Push(slot);
            }

            public void Move(int h, params int[] nodes)
            {
                int slot = h & 0xFFFFFF;
                foreach (var n in live[slot]) { Game[n].Remove(h); Ours[n].Remove(h); }
                live[slot] = nodes;
                foreach (var n in nodes) { dirty[n] = true; Game[n].Add(h); Ours[n].Add(h); }
            }

            void Drop(int n)
            {
                if (!removed.TryGetValue(n, out var list)) return;
                PartitionerWalkCore.FreedPlaces(Ours[n].Place, list, Freed, dropping);
                foreach (var (_, h) in dropping) Ours[n].Remove(h);
            }

            static void GameWalk(Node node, Func<int, bool> freed)
            {
                for (int i = node.List.Count - 1; i >= 0; i--)
                    if (freed(node.List[i])) node.Remove(node.List[i]);
            }

            public int Slots => versions.Count;

            public void Sweep()
            {
                Held?.SweepStarting();
                for (int n = 0; n < dirty.Length; n++)
                {
                    if (!dirty[n]) continue;
                    GameWalk(Game[n], Freed);
                    Drop(n);
                    dirty[n] = false;
                }
                if (!carry) removed.Clear();
                foreach (var n in new List<int>(removed.Keys))
                    if (PartitionerWalkCore.KeepListed(Ours[n].Place, removed[n]) == 0) removed.Remove(n);
                carried = removed.Count;
                Held?.SweepDone(free);
            }

            public void Walk(int n)
            {
                GameWalk(Game[n], Freed);
                if (dirty[n] || carried != 0) Drop(n);
            }

            public int Records => removed.Count;

            public void AssertSame()
            {
                for (int n = 0; n < Game.Length; n++) Assert.Equal(Game[n].List, Ours[n].List);
            }
        }

        /// A FetchChore's handle freed in its node; its slot handed out 256 times (a Faller's
        /// add and free each), so the last handle equals the chore's; a scan, which keeps the copy
        /// (it looks up); the new owner freed elsewhere; the chore's node dirtied. The game's next
        /// scan drops the copy there. Without the record kept past the scan, it stayed (#134).
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void WrappedHandleIsDroppedAtTheNodesNextScan(bool carry)
        {
            var world = new World(3, carry);
            int other = world.Add(0);
            int chore = world.Add(0);
            world.Sweep();
            world.Free(chore);
            int faller = 0;
            for (int i = 0; i < 256; i++)
            {
                faller = world.Add(1);
                if (i < 255) world.Free(faller);
            }
            Assert.Equal(chore, faller);
            world.Sweep();
            Assert.Contains(chore, world.Game[0].List);
            world.AssertSame();
            world.Free(faller);
            world.Free(world.Add(0));
            world.Sweep();
            Assert.Equal(new List<int> { other }, world.Game[0].List);
            if (carry) world.AssertSame();
            else Assert.Equal(new List<int> { other, chore }, world.Ours[0].List);

            // The same, the copy dropped by a walk of the node (fast-partitioner-events) instead.
            world = new World(3, carry);
            other = world.Add(0);
            chore = world.Add(0);
            world.Sweep();
            world.Free(chore);
            for (int i = 0; i < 256; i++)
            {
                faller = world.Add(1);
                if (i < 255) world.Free(faller);
            }
            world.Sweep();
            world.Free(faller);
            world.Walk(0);
            Assert.Equal(new List<int> { other }, world.Game[0].List);
            if (carry) world.AssertSame();
            else Assert.Contains(chore, world.Ours[0].List);
        }

        /// Random adds, frees, moves, scans and walks, with bursts of a slot's add and free that
        /// wrap its version: the tweaks' lists stay the game's, and their records drain.
        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        public void RecordsKeepTheGamesListsThroughWrappedVersions(int seed)
        {
            var random = new Random(seed);
            const int nodes = 6;
            var world = new World(nodes, carry: true);
            var handles = new List<int>();
            int[] Some() { var set = new HashSet<int>(); int k = random.Next(1, 3); while (set.Count < k) set.Add(random.Next(nodes)); return new List<int>(set).ToArray(); }
            for (int step = 0; step < 20000; step++)
            {
                int op = random.Next(100);
                if (op < 30 || handles.Count == 0) handles.Add(world.Add(Some()));
                else if (op < 55)
                {
                    int i = random.Next(handles.Count);
                    world.Free(handles[i]);
                    handles.RemoveAt(i);
                }
                else if (op < 65) world.Move(handles[random.Next(handles.Count)], Some());
                else if (op < 70)
                {
                    // A burst: one slot freed and reused up to 300 times, the last kept.
                    int n = random.Next(200, 300), h = 0;
                    for (int i = 0; i < n; i++)
                    {
                        h = world.Add(Some());
                        if (i < n - 1) world.Free(h);
                    }
                    handles.Add(h);
                }
                else if (op < 80) world.Sweep();
                else world.Walk(random.Next(nodes));
                world.AssertSame();
            }
            // Everything freed, every node dirtied and scanned: nothing listed, nothing recorded.
            foreach (var h in handles) world.Free(h);
            world.Free(world.Add(0, 1, 2, 3, 4, 5));
            world.Sweep();
            world.AssertSame();
            for (int n = 0; n < nodes; n++) Assert.Empty(world.Ours[n].List);
            Assert.Equal(0, world.Records);
        }

        /// partitioner-slot-quarantine: the same churn as above (a FetchChore's handle freed in
        /// its node, its slot's next owners added and freed 512 times before a scan) never hands
        /// the chore's slot out again before the scan, so no new handle equals the stale copy,
        /// and the scan drops it; afterwards the slot is reused. With the cleanup tweaks' records
        /// kept past a scan or not, as they make no difference then.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void QuarantineKeepsAFreedSlotUntilTheScan(bool carry)
        {
            var world = new World(3, carry, quarantine: true);
            int other = world.Add(0);
            int chore = world.Add(0);
            world.Sweep();
            world.Free(chore);
            for (int i = 0; i < 512; i++)
            {
                int faller = world.Add(1);
                Assert.NotEqual(chore & 0xFFFFFF, faller & 0xFFFFFF);
                world.Free(faller);
            }
            Assert.Equal(0, world.Aliases);
            Assert.Contains(chore, world.Game[0].List);
            world.Sweep();
            Assert.Equal(new List<int> { other }, world.Game[0].List);
            world.AssertSame();
            Assert.Equal(0, world.Records);
            // The 513 slots freed before the scan (each faller got a new one) are free again, the
            // last freed on top: the last faller's first, the chore's at the bottom.
            Assert.Equal(0, world.Held.Count);
            int next = world.Add(1);
            Assert.NotEqual(chore & 0xFFFFFF, next & 0xFFFFFF);

            // Without the tweak the same churn wraps the chore's version (the bug, #134).
            var game = new World(3, carry);
            game.Add(0);
            chore = game.Add(0);
            game.Sweep();
            game.Free(chore);
            for (int i = 0; i < 512; i++) game.Free(game.Add(1));
            Assert.True(game.Aliases >= 1);
        }

        /// A slot freed while a scan runs waits for the next one; the slots freed before it go
        /// back in the order they were freed (the last on top, as the game pushes them); a scan
        /// that was skipped lets nothing go; a cleared table drops what is held.
        [Fact]
        public void QuarantineGenerations()
        {
            var held = new SlotQuarantine<int>();
            var free = new Stack<int>();
            held.Hold(1, free);
            held.Hold(2, free);
            held.SweepStarting();
            held.Hold(3, free);
            Assert.Equal(2, held.SweepDone(free));
            Assert.Equal(new[] { 2, 1 }, free.ToArray());
            Assert.Equal(1, held.Count);
            // Done without a start (the prefix did not run): nothing.
            Assert.Equal(0, held.SweepDone(free));
            held.SweepStarting();
            held.SweepSkipped();
            Assert.Equal(0, held.SweepDone(free));
            held.SweepStarting();
            Assert.Equal(1, held.SweepDone(free));
            Assert.Equal(new[] { 3, 2, 1 }, free.ToArray());
            held.Hold(4, free);
            held.SweepStarting();
            held.Clear();
            Assert.Equal(0, held.SweepDone(free));
            Assert.Equal(0, held.Count);
            Assert.Equal(3, held.Released);
        }

        /// Without scans (a paused game, a load) the held slots never pass the cap: at the cap
        /// they all go back and the table stops growing. Each was freed once since it was handed
        /// out, so a version moves by one every `cap` frees at most: 10,000 frees with a cap of
        /// 64 (under 256 × 64) wrap none, and the stale copy of a handle freed first never
        /// matches a new one.
        [Fact]
        public void QuarantineIsBoundedWithoutScans()
        {
            var world = new World(2, carry: true, quarantine: true, cap: 64);
            var keep = new List<int>();
            for (int i = 0; i < 10; i++) keep.Add(world.Add(0));
            int chore = world.Add(0);
            world.Sweep();
            world.Free(chore);
            for (int i = 0; i < 10000; i++) world.Free(world.Add(i % 2));
            Assert.Equal(0, world.Aliases);
            Assert.Contains(chore, world.Game[0].List);
            Assert.True(world.Held.Count <= 64);
            Assert.True(world.Slots <= 11 + 64 + 1, $"{world.Slots} slots");
            Assert.True(world.Held.Spilled > 0);
            Assert.True(world.Held.Peak <= 64);
            world.Sweep();
            world.AssertSame();
            Assert.DoesNotContain(chore, world.Game[0].List);
            foreach (var h in keep) Assert.Contains(h, world.Game[0].List);
        }

        /// Random adds, frees, moves, scans and walks with the tweak, bursts of one slot's add and
        /// free included, with the cleanup tweaks' records kept past a scan or not: no add ever
        /// gets a handle still listed in a node, the tweaks' lists stay the game's, the records
        /// drain, and the slots held never outnumber the frees since the scan before last.
        [Theory]
        [InlineData(1, true)]
        [InlineData(2, true)]
        [InlineData(3, false)]
        [InlineData(4, false)]
        public void QuarantineThroughRandomChurn(int seed, bool carry)
        {
            var random = new Random(seed);
            const int nodes = 6;
            var world = new World(nodes, carry, quarantine: true);
            var handles = new List<int>();
            int[] Some() { var set = new HashSet<int>(); int k = random.Next(1, 3); while (set.Count < k) set.Add(random.Next(nodes)); return new List<int>(set).ToArray(); }
            int freesSinceSweep = 0;
            for (int step = 0; step < 20000; step++)
            {
                int op = random.Next(100);
                if (op < 30 || handles.Count == 0) handles.Add(world.Add(Some()));
                else if (op < 55)
                {
                    int i = random.Next(handles.Count);
                    world.Free(handles[i]);
                    handles.RemoveAt(i);
                    freesSinceSweep++;
                }
                else if (op < 65) world.Move(handles[random.Next(handles.Count)], Some());
                else if (op < 70)
                {
                    int n = random.Next(200, 600), h = 0;
                    for (int i = 0; i < n; i++)
                    {
                        h = world.Add(Some());
                        if (i < n - 1) { world.Free(h); freesSinceSweep++; }
                    }
                    handles.Add(h);
                }
                else if (op < 80)
                {
                    world.Sweep();
                    Assert.Equal(0, world.Held.Count);
                    freesSinceSweep = 0;
                }
                else world.Walk(random.Next(nodes));
                Assert.Equal(freesSinceSweep, world.Held.Count);
                world.AssertSame();
            }
            Assert.Equal(0, world.Aliases);
            foreach (var h in handles) world.Free(h);
            world.Free(world.Add(0, 1, 2, 3, 4, 5));
            world.Sweep();
            world.AssertSame();
            for (int n = 0; n < nodes; n++) Assert.Empty(world.Ours[n].List);
            Assert.Equal(0, world.Records);
            Assert.Equal(0, world.Aliases);
        }

        /// TriggerEventInternal's node bounds as the game writes them (GetNodeExtents, the clamps).
        static (int, int, int, int) Games(int x, int y, int width, int height, int nodeSize, int nodesY, int nodesX)
        {
            int ClampNodeX(int v) => Math.Min(Math.Max(v, 0), nodesX - 1);
            int ClampNodeY(int v) => Math.Min(Math.Max(v, 0), nodesY - 1);
            int ex = ClampNodeX(x / nodeSize), ey = ClampNodeY(y / nodeSize);
            int ew = 1 + ClampNodeX((x + width) / nodeSize) - ex, eh = 1 + ClampNodeY((y + height) / nodeSize) - ey;
            int num = Math.Min(ey + eh, nodesY), num2 = Math.Max(ey, 0), num3 = Math.Max(ex, 0), num4 = Math.Min(ex + ew, nodesX);
            return (num2, num, num3, num4);
        }

        [Fact]
        public void WalksTheGamesNodes()
        {
            var random = new Random(3);
            for (int i = 0; i < 20000; i++)
            {
                int x = random.Next(-20, 400), y = random.Next(-20, 400), w = random.Next(1, 40), h = random.Next(1, 40);
                Assert.Equal(Games(x, y, w, h, 16, 24, 20), PartitionerWalkCore.WalkedNodes(x, y, w, h, 16, 24, 20));
            }
            Assert.Equal((0, 2, 0, 2), PartitionerWalkCore.WalkedNodes(15, 15, 1, 1, 16, 24, 20));
            Assert.Equal((0, 1, 0, 1), PartitionerWalkCore.WalkedNodes(14, 14, 1, 1, 16, 24, 20));
        }
    }
}
