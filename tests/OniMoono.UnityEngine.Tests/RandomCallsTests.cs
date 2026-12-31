using System;
using System.Globalization;
using System.Linq;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    /// Answers the original player gave to tools/UnityProbe's random calls and the questions they
    /// left (RandomCalls.cs, `random`), where Moono's differed.
    public class RandomCallsTests : EngineTest
    {
        static float[] Floats(string text) => Array.ConvertAll(text.Split(' '), t => float.Parse(t, CultureInfo.InvariantCulture));

        static void Near(string expected, params float[] actual)
        {
            var want = Floats(expected);
            Assert.Equal(want.Length, actual.Length);
            for (int i = 0; i < want.Length; i++)
                Assert.True(MathF.Abs(want[i] - actual[i]) <= 2e-6f * MathF.Max(1f, MathF.Abs(want[i])), $"{i}: {actual[i]:R}, not {want[i]:R} ({string.Join(" ", actual)})");
        }

        static void Near(string expected, Quaternion q) => Near(expected, q.x, q.y, q.z, q.w);
        static void Near(string expected, Vector3 v) => Near(expected, v.x, v.y, v.z);

        // Parent scale, whether it is turned, then the child's local position, rotation and scale once
        // under it, and its local rotation once `rotation` is set to Euler(5, 6, 7).
        [Theory]
        [InlineData("2 2 2", false, "1 -0.5 -0.5", "0.5 0.75 1", "0.04667035 0.0495293736 0.0586282462 0.995957553")]
        [InlineData("1 2 1", false, "2 -0.5 -1", "0.694387555 1.3080945 1.415252", "0.04667035 0.0495293736 0.0586282462 0.995957553")]
        [InlineData("1 2 1", true, "1.4091928 -1.00100863 -0.07812022", "0.9433594 0.9801277 1.41889679", "-0.07939588 -0.100845389 -0.182105765 0.974866152")]
        [InlineData("-1 1 1", false, "-2 -1 -1", "-1 1.5 2", "0.04667035 -0.0495293736 -0.0586282462 0.995957553")]
        [InlineData("-1 1 1", true, "-1.4091928 -2.00201726 -0.07812022", "-1 1.5 2", "-0.07939588 0.100845389 0.182105765 0.974866152")]
        [InlineData("-1 -2 1", true, "-1.4091928 1.00100863 -0.07812022", "-0.9433594 -0.9801277 1.41889679", "0.07939588 0.100845389 -0.182105765 0.974866152")]
        [InlineData("1 0 1", false, "2 0 -1", "1.78609085 1.75789356 3.40817666", "0.04667035 0.0495293736 0.0586282462 0.995957553")]
        public void AChildKeepsItsPlaceUnderAScaledParent(string scale, bool turned, string position, string localScale, string turnedTo)
        {
            foreach (bool instantiated in new[] { false, true })
            {
                var parent = new GameObject("parent").transform;
                var s = Floats(scale);
                parent.localScale = new Vector3(s[0], s[1], s[2]);
                if (turned) parent.localRotation = Quaternion.Euler(10f, 20f, 30f);
                parent.localPosition = new Vector3(1f, 2f, 3f);
                var child = new GameObject("child").transform;
                child.localPosition = new Vector3(3f, 1f, 2f);
                child.localRotation = Quaternion.Euler(40f, 50f, 60f);
                child.localScale = new Vector3(1f, 1.5f, 2f);
                if (instantiated) child = UnityEngine.Object.Instantiate(child, parent, true);
                else child.SetParent(parent, true);

                Near(position, child.localPosition);
                Near(localScale, child.localScale);
                Near("0.4670123 0.188937992 0.300646633 0.809823155", child.rotation);
                Near("1 1.5 2", child.lossyScale);

                child.rotation = Quaternion.Euler(5f, 6f, 7f);
                Near(turnedTo, child.localRotation);
                Near("0.04667035 0.0495293736 0.0586282462 0.995957553", child.rotation);
            }
        }

        [Theory]
        [InlineData("1 0 0", "0 1 0 0", "0 0 -1.5")]
        [InlineData("0 -1 0", "1 0 0 0", "0 0 -1.5")]
        [InlineData("0 0 1", "1 0 0 0", "-1.5 0 0")]
        [InlineData("0.6 0.8 0", "0.8 -0.6 0 0", "0 0 -1.5")]
        [InlineData("0 0.6 -0.8", "1 0 0 0", "-1.5 0 0")]
        [InlineData("0.7 0.1 0.707", "0.7140911 -0.09804152 -0.69315356 0", "1.0498414 0.149977356 -1.06066024")]
        public void OppositeDirectionsTurnTheOriginalsWay(string direction, string rotation, string between)
        {
            var d = Floats(direction);
            var v = new Vector3(d[0], d[1], d[2]);
            Near(rotation, Quaternion.FromToRotation(v, -v));
            Near(between, Vector3.Slerp(v, -v * 2f, 0.5f));
        }

        [Fact]
        public void ARotationFacingAlmostBackHasAPositiveLargestAxis()
            => Near("0.9486833 0 0 -0.316227823", Quaternion.LookRotation(new Vector3(0f, 0.6f, -0.8f), new Vector3(0f, 0.6f, -0.8f)));

        [Theory]
        [InlineData(-0.5f)]
        [InlineData(1.17f)]
        public void AHueFarOutsideTheCircleIsBlack(float hue) => Assert.Equal(new Color(0f, 0f, 0f, 1f), Color.HSVToRGB(hue, 0.5f, 0.8f, true));

        [Fact]
        public void ARayFromInsideABoxEnteredBehindItsOrigin()
        {
            Assert.True(new Bounds(Vector3.zero, Vector3.one * 2f).IntersectRay(new Ray(new Vector3(0.5f, 0f, 0f), Vector3.right), out float distance));
            Assert.Equal(-1.5f, distance);
        }

        // Wrap mode set, wrap mode read, m_PostInfinity as JSON has it, and the curve past its end at 4.61.
        [Theory]
        [InlineData(0, 0, 3, true)]
        [InlineData(1, 8, 2, false)]
        [InlineData(2, 2, 1, true)]
        [InlineData(3, 8, 2, false)]
        [InlineData(8, 8, 2, false)]
        public void ACurveKeepsThreeWrapModesAndDefaultLoops(int set, int read, int stored, bool loops)
        {
            var c = new AnimationCurve(new Keyframe(1f, 1f), new Keyframe(2f, 3f), new Keyframe(4f, 7f)) { postWrapMode = (WrapMode)set };
            Assert.Equal((WrapMode)read, c.postWrapMode);
            Near(loops ? "1.618789" : "7", c.Evaluate(-6f + 17 * 0.61f));
            string json = JsonUtility.ToJson(new Holder { curve = c });
            Assert.Contains("\"m_PostInfinity\":" + stored, json);
            Assert.Equal((WrapMode)read, JsonUtility.FromJson<Holder>(json).curve.postWrapMode);
        }

        [Serializable]
        public class Holder
        {
            public AnimationCurve curve;
            public Gradient gradient;
            public RectOffset offset;
            public long l = 5;
            public double d = 5;
        }

        [Fact]
        public void CurvesGradientsAndOffsetsComeBackFromJson()
        {
            var made = new Holder { curve = new AnimationCurve(new Keyframe(1f, 2f, 3f, 4f, 0.5f, 0.6f) { weightedMode = WeightedMode.In }, new Keyframe(2f, 5f)), gradient = new Gradient(), offset = new RectOffset(1, 2, 3, 4) };
            made.gradient.SetKeys([new GradientColorKey(Color.red, 0.2f), new GradientColorKey(Color.blue, 0.9f)], [new GradientAlphaKey(0.5f, 0.4f)]);
            string json = JsonUtility.ToJson(made);
            var back = JsonUtility.FromJson<Holder>(json);
            Assert.Equal(json, JsonUtility.ToJson(back));
            Assert.Equal(3f, back.curve[0].inTangent);
            Assert.Equal(Color.blue, back.gradient.colorKeys[1].color);
            Assert.Equal(4, back.offset.bottom);

            // The root: a vector is read, a curve is neither written nor read.
            Assert.Equal(new Vector3(1f, 2f, 0f), JsonUtility.FromJson<Vector3>("{\"x\":1,\"y\":2}"));
            Assert.Equal("{}", JsonUtility.ToJson(made.curve));
            Assert.Equal(0, JsonUtility.FromJson<AnimationCurve>("{\"m_Curve\":[{\"time\":1}]}").length);
            // A key that names no weight has the default one.
            Assert.Equal(1f / 3f, JsonUtility.FromJson<Holder>("{\"curve\":{\"m_Curve\":[{\"time\":2}]}}").curve[0].inWeight);
        }

        [Fact]
        public void AKeyAddedByTimeAndValueIsSmoothedWithItsNeighbors()
        {
            var c = new AnimationCurve(new Keyframe(0f, 0f, 5f, 5f), new Keyframe(1f, 2f, 5f, 5f), new Keyframe(3f, 0f, 5f, 5f), new Keyframe(4f, 0f, 5f, 5f));
            Assert.Equal(2, c.AddKey(2f, 4f));
            Assert.Equal([5f, 2f, -1f, -2f, 5f], c.keys.Select(k => k.inTangent));
            Assert.Equal([5f, 2f, -1f, -2f, 5f], c.keys.Select(k => k.outTangent));
            Assert.Equal([0f, 1f / 3f, 1f / 3f, 1f / 3f, 0f], c.keys.Select(k => k.inWeight));

            Assert.Equal(2, c.AddKey(new Keyframe(1.5f, 9f)));
            Assert.Equal(0f, c[2].inTangent);
            Assert.Equal(2f, c[1].inTangent);
        }

        [Fact]
        public void AGradientKeepsTimesInRangeAndColorsOpaque()
        {
            var g = new Gradient();
            g.SetKeys([new GradientColorKey(new Color(1f, 0f, 0f, 0.2f), -0.1f), new GradientColorKey(Color.blue, 1.2f)], [new GradientAlphaKey(1f, 0.3f)]);
            Assert.Equal(0f, g.colorKeys[0].time);
            Assert.Equal(1f, g.colorKeys[0].color.a);
            Assert.Equal(1f, g.colorKeys[1].time);
            // One key is kept as two, at both ends.
            Assert.Equal([0f, 1f], g.alphaKeys.Select(k => k.time));
            g.alphaKeys = [new GradientAlphaKey(1f, 0.3f), new GradientAlphaKey(1f, 0.6f)];
            Assert.Equal(19661 / 65535f, g.alphaKeys[0].time);
        }

        [Fact]
        public void ARandomPointInASphereAndARotationAreTheOriginals()
        {
            // Range(0, 1) is one minus the value drawn, so the two radii differ.
            UnityEngine.Random.InitState(42);
            _ = UnityEngine.Random.value;
            _ = UnityEngine.Random.value;
            float drawn = UnityEngine.Random.value;
            UnityEngine.Random.InitState(42);
            Near(MathF.Cbrt(drawn).ToString("R", CultureInfo.InvariantCulture), UnityEngine.Random.insideUnitSphere.magnitude);
            for (int seed = 0; seed < 50; seed++)
            {
                UnityEngine.Random.InitState(seed);
                Assert.True(UnityEngine.Random.rotation.w >= 0f);
            }
        }

        static Texture2D Ramp(int width, int height, TextureFormat format, bool mips, Func<int, int, Color> at)
        {
            var t = new Texture2D(width, height, format, mips);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++) t.SetPixel(x, y, at(x, y));
            return t;
        }

        [Theory]
        [InlineData(TextureWrapMode.Clamp, "1 1 1.75 4 10 64 64")]
        [InlineData(TextureWrapMode.Repeat, "16.75 1 1.75 4 10 48.25 10")]
        [InlineData(TextureWrapMode.Mirror, "1 1 1.75 4 10 64 64")]
        [InlineData(TextureWrapMode.MirrorOnce, "1 1 1.75 4 10 64 64")]
        public void ABilinearPixelStartsAtTheTexelsCorner(TextureWrapMode wrap, string expected)
        {
            var t = Ramp(4, 1, TextureFormat.RGBAFloat, false, (x, _) => new Color(1 << (2 * x), 0f, 0f, 1f));
            t.wrapMode = wrap;
            Assert.Equal(wrap == TextureWrapMode.Repeat ? 64f : 1f, t.GetPixel(-1, 0).r);
            Assert.Equal(wrap == TextureWrapMode.Repeat ? 4f : 64f, t.GetPixel(5, 0).r);
            Assert.Empty(t.GetPixels(-1, 9, 0, 2));
            t.SetPixel(5, 0, new Color(9f, 0f, 0f));
            Assert.Equal(9f, t.GetPixel(wrap == TextureWrapMode.Repeat ? 1 : 3, 0).r);
            t.SetPixel(5, 0, new Color(wrap == TextureWrapMode.Repeat ? 4f : 64f, 0f, 0f));
            Near(expected, Array.ConvertAll([-1, 0, 1, 4, 6, 13, 22], i => t.GetPixelBilinear(i / 16f, 0.5f).r));
        }

        [Theory]
        [InlineData(TextureFormat.R8, 1f, 1f, 1f)]
        [InlineData(TextureFormat.R16, 1f, 1f, 1f)]
        [InlineData(TextureFormat.RHalf, 1f, 1f, 1f)]
        [InlineData(TextureFormat.RFloat, 1f, 1f, 1f)]
        [InlineData(TextureFormat.RG16, 0f, 1f, 1f)]
        [InlineData(TextureFormat.RGHalf, 0f, 1f, 1f)]
        [InlineData(TextureFormat.RGFloat, 0f, 1f, 1f)]
        public void ChannelsAFormatLacksReadOne(TextureFormat format, float g, float b, float a)
            => Assert.Equal(new Color(0f, g, b, a), Ramp(1, 1, format, false, (_, _) => default).GetPixel(0, 0));

        [Theory]
        [InlineData(TextureFormat.Alpha8, 3, "0 0 0 51")]
        [InlineData(TextureFormat.R8, 3, "51 255 255 255")]
        [InlineData(TextureFormat.R16, 1, "17 17 17 255")]
        [InlineData(TextureFormat.RGB565, 1, "16 16 16 255")]
        [InlineData(TextureFormat.RGBA32, 3, "51 51 51 51")]
        public void BytesOfAPixel(TextureFormat format, int step, string expected)
        {
            float v = step / 15f;
            var c = Ramp(1, 1, format, false, (_, _) => new Color(v, v, v, v)).GetPixels32()[0];
            Near(expected, c.r, c.g, c.b, c.a);
        }

        /// The levels of 16x2 ramps, as the original's Apply filled them.
        [Theory]
        [InlineData(TextureFormat.R8, "04,19,2d,41,56,6a,7e,93,0e,37,60,88,22,74,4b")]
        [InlineData(TextureFormat.RG16, "04,82,19,8d,2d,99,41,a5,56,b0,6a,bc,7e,c8,93,d3,0e,87,37,9f,60,b6,88,cd,22,93,74,c1,4b,aa")]
        [InlineData(TextureFormat.R16, "19,05,7e,19,e3,2d,48,42,ad,56,12,6b,76,7f,db,93,4b,0f,15,38,df,60,a8,89,b0,23,43,75,79,4c")]
        [InlineData(TextureFormat.RGB565, "00,04,43,1c,c6,2c,09,3d,6d,55,d0,6d,33,7e,95,96,21,0c,e7,34,8e,5d,54,86,84,1c,f1,6d,2a,45")]
        public void MipLevelsRoundDownAcrossAndThenDown(TextureFormat format, string expected)
        {
            var t = Ramp(16, 2, format, true, (x, y) => y == 0 ? new Color(x / 15f, x / 15f, x / 15f, x / 15f) : new Color(x * 0.013f, 1f - x * 0.021f, x * 0.031f, 1f - x * 0.017f));
            t.Apply(true);
            var all = t.GetRawTextureData();
            var levels = Convert.FromHexString(expected.Replace(",", ""));
            Assert.Equal(levels, all[^levels.Length..]);
        }

        [Fact]
        public void AnOddLevelSamplesBetweenItsTexels()
        {
            var t = Ramp(5, 3, TextureFormat.RGBAFloat, true, (x, y) => new Color(Mathf.Pow(2f, x + 5 * y), x, y, 1f));
            t.Apply(true);
            var level = t.GetPixels(1);
            Near("56 0.75 1 1", level[0].r, level[0].g, level[0].b, level[0].a);
            Near("320 3.25 1 1", level[1].r, level[1].g, level[1].b, level[1].a);
        }

        [Fact]
        public void NumbersThatDoNotFitInJson()
        {
            Assert.Equal(0, JsonUtility.FromJson<Holder>("{\"l\":99999999999999999999}").l);
            Assert.Equal(0d, JsonUtility.FromJson<Holder>("{\"d\":\"NaN\"}").d);
            Assert.Equal("JSON parse error: Number too big to be stored in double.",
                Assert.Throws<ArgumentException>(() => JsonUtility.FromJson<Holder>("{\"d\":1e400}")).Message);
        }
    }
}
