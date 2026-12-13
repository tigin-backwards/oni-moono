using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using OniMoono.Engine;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    /// Notes the main thread's breadcrumb in its callbacks, and the one it is back in after a
    /// callback it starts (an Awake inside Update) and after one that throws.
    public class CrumbProbe : MonoBehaviour
    {
        public static readonly List<(string Where, int Crumb, int Phase)> Seen = new();
        public static bool Throw, Nest, Coroutine;

        void Update()
        {
            Seen.Add(("Update", Breadcrumbs.Current, Breadcrumbs.CurrentPhase));
            if (Nest)
            {
                Nest = false;
                new GameObject("nested").AddComponent<CrumbNested>();
                Seen.Add(("after nested", Breadcrumbs.Current, 0));
            }
            if (Coroutine)
            {
                Coroutine = false;
                StartCoroutine(Steps());
            }
            if (Throw)
            {
                Throw = false;
                throw new InvalidOperationException("probe");
            }
        }

        IEnumerator Steps()
        {
            Seen.Add(("coroutine", Breadcrumbs.Current, 0));
            yield return null;
            Seen.Add(("coroutine", Breadcrumbs.Current, 0));
        }
    }

    public class CrumbNested : MonoBehaviour
    {
        void Awake() => CrumbProbe.Seen.Add(("Awake", Breadcrumbs.Current, 0));
    }

    /// The breadcrumbs' record (crash_common.h's crash_crumbs; ARCHITECTURE §7, "Breadcrumbs"):
    /// a script callback's id is its type's name id and its message's, written while it runs and
    /// given back after; the names are in the record from the first callback; a phase is a name.
    /// tests/scripts/test_crash_crumbs.py reads such a record as the watcher does.
    public unsafe class BreadcrumbsTests : EngineTest
    {
        static readonly byte* record = (byte*)NativeMemory.AllocZeroed((nuint)Breadcrumbs.RecordBytes);

        public BreadcrumbsTests()
        {
            CrumbProbe.Seen.Clear();
            Breadcrumbs.Attach(record);
        }

        static string NameOf(int id)
        {
            int published = ((int*)record)[5];
            Assert.InRange(id, 1, published);
            uint at = ((uint*)(record + Breadcrumbs.HeaderBytes))[id];
            byte* pool = record + Breadcrumbs.HeaderBytes + 4 * Breadcrumbs.NamesMost;
            int n = 0;
            while (pool[at + n] != 0) n++;
            return Encoding.UTF8.GetString(pool + at, n);
        }

        /// "Type.Message" of a callback's breadcrumb, as the watcher writes it.
        static string Decode(int crumb) => NameOf(crumb >> Breadcrumbs.MessageBits) + "." + NameOf(crumb & ((1 << Breadcrumbs.MessageBits) - 1));

        [Fact]
        public void ACallbackIsItsTypeAndMessageWhileItRuns()
        {
            new GameObject("probe").AddComponent<CrumbProbe>();
            Frame();
            var (_, crumb, phase) = Assert.Single(CrumbProbe.Seen);
            Assert.Equal("OniMoono.Tests.CrumbProbe.Update", Decode(crumb));
            Assert.Equal("frame: Update", NameOf(phase));
            Assert.Equal(0, Breadcrumbs.Current);
            Assert.Equal("between frames", NameOf(Breadcrumbs.CurrentPhase));
        }

        [Fact]
        public void ANestedCallbackGivesTheOuterOneBack()
        {
            new GameObject("probe").AddComponent<CrumbProbe>();
            CrumbProbe.Nest = true;
            Frame();
            Assert.Equal(["Update", "Awake", "after nested"], CrumbProbe.Seen.ConvertAll(s => s.Where));
            Assert.Equal("OniMoono.Tests.CrumbNested.Awake", Decode(CrumbProbe.Seen[1].Crumb));
            Assert.Equal(CrumbProbe.Seen[0].Crumb, CrumbProbe.Seen[2].Crumb);
            Assert.Equal(0, Breadcrumbs.Current);
        }

        [Fact]
        public void AThrowingCallbackGivesItBackToo()
        {
            new GameObject("probe").AddComponent<CrumbProbe>();
            CrumbProbe.Throw = true;
            Frame();
            Assert.Equal(0, Breadcrumbs.Current);
        }

        [Fact]
        public void ACoroutineStepIsItsOwnersCoroutine()
        {
            new GameObject("probe").AddComponent<CrumbProbe>();
            CrumbProbe.Coroutine = true;
            Frame();
            Frame();
            var steps = CrumbProbe.Seen.FindAll(s => s.Where == "coroutine");
            Assert.Equal(2, steps.Count);
            // The first step runs inside Update's StartCoroutine: its own breadcrumb all the same.
            Assert.All(steps, s => Assert.Equal("OniMoono.Tests.CrumbProbe.coroutine", Decode(s.Crumb)));
        }

        [Fact]
        public void NamesMadeBeforeTheRecordAreInIt()
        {
            int id = Breadcrumbs.Name("made before " + Guid.NewGuid());
            var fresh = (byte*)NativeMemory.AllocZeroed((nuint)Breadcrumbs.RecordBytes);
            Breadcrumbs.Attach(fresh);
            try
            {
                int published = ((int*)fresh)[5];
                Assert.True(published >= id);
                uint at = ((uint*)(fresh + Breadcrumbs.HeaderBytes))[id];
                Assert.StartsWith("made before ", Marshal.PtrToStringUTF8((nint)(fresh + Breadcrumbs.HeaderBytes + 4 * Breadcrumbs.NamesMost + at)));
                // The messages come first, each below 64.
                Assert.Equal(1, Breadcrumbs.Message("Awake"));
                Assert.InRange(Breadcrumbs.Message("OnBecameInvisible"), 1, (1 << Breadcrumbs.MessageBits) - 1);
                Assert.Equal(0, Breadcrumbs.Message("NotAMessage"));
            }
            finally
            {
                Breadcrumbs.Attach(record);
            }
        }

        [Fact]
        public void TheDeviceThreadsOperation()
        {
            int op = Breadcrumbs.Name("test: submit");
            int before = ((int*)record)[4];
            Breadcrumbs.Device(op);
            Assert.Equal(op, Breadcrumbs.CurrentDevice);
            Assert.Equal(before + 1, ((int*)record)[4]);
            Assert.Equal("test: submit", NameOf(op));
        }
    }
}
