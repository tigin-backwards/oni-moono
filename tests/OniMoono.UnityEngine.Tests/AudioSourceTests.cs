using System;
using System.Threading;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    /// AudioSource.volume as the original reads it back (UnityProbe apigaps "volume").
    public class AudioSourceTests : EngineTest
    {
        [Fact]
        public void VolumeStartsAtOneAndClampsToTheUnitRange()
        {
            var s = new GameObject("source").AddComponent<AudioSource>();
            Assert.Equal(1f, s.volume);
            (float set, float read)[] cases =
            [
                (0.5f, 0.5f), (0.25f, 0.25f), (1f, 1f), (2f, 1f), (1.0000001f, 1f), (-1f, 0f), (0f, 0f),
                (float.PositiveInfinity, 1f), (float.NegativeInfinity, 0f), (1e-30f, 1e-30f), (0.3f, 0.3f),
            ];
            foreach (var (set, read) in cases)
            {
                s.volume = set;
                Assert.Equal(read, s.volume);
            }
            s.volume = float.NaN;
            Assert.True(float.IsNaN(s.volume));
        }

        [Fact]
        public void VolumeIsKeptPerSourceAndCopiedByInstantiate()
        {
            var go = new GameObject("source");
            var s = go.AddComponent<AudioSource>();
            s.volume = 0.4f;
            s.enabled = false;
            Assert.Equal(0.4f, s.volume);
            s.volume = 0.6f;
            s.enabled = true;
            go.SetActive(false);
            Assert.Equal(0.6f, s.volume);
            s.volume = 0.7f;
            go.SetActive(true);
            Assert.Equal(0.7f, UnityEngine.Object.Instantiate(go).GetComponent<AudioSource>().volume);
            Assert.Equal(1f, go.AddComponent<AudioSource>().volume);

            float fromWorker = 0f;
            var thread = new Thread(() => { s.volume = 0.1f; fromWorker = s.volume; });
            thread.Start();
            thread.Join();
            Assert.Equal(0.1f, fromWorker);

            UnityEngine.Object.DestroyImmediate(go);
            Assert.Throws<NullReferenceException>(() => s.volume);
            Assert.Throws<NullReferenceException>(() => s.volume = 0.5f);
        }
    }
}
