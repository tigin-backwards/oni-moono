using System;
using System.IO;
using OniMoono.Desktop.Gl;
using OniMoono.Engine;
using Xunit;

namespace OniMoono.Tests
{
    /// The Duplicants' program drawn from 16 atlases (HumanAtlases, fix-duplicant-atlases): its
    /// fragment stage gets `atlas13` to `atlas15` at the locations after the program's last, and
    /// their branches before the one that draws red. In the Console collection: one test reads
    /// the log's file.
    [Collection("Console")]
    public class HumanAtlasesTests
    {
        // Klei/BatchedAnimationHuman's GLCore stages, around their samplers and the last atlas read.
        const string VertexLike = "UNITY_LOCATION(16) uniform  sampler2D instanceTex;\nUNITY_LOCATION(19) uniform  sampler2D symbolOverrideInfoTex;\nvoid main()\n{\n}\n";
        const string FragmentLike = "UNITY_LOCATION(10) uniform  sampler2D atlas11;\nUNITY_LOCATION(11) uniform  sampler2D atlas12;\nUNITY_LOCATION(12) uniform  sampler2D atlas0;\n"
            + "UNITY_LOCATION(15) uniform  sampler2D _DiseaseOverlayTex;\nin  vec4 vs_TEXCOORD0;\nvoid main()\n{\n"
            + "                u_xlatb1.x = vs_TEXCOORD0.z<12.5;\n                if(u_xlatb1.x){\n                    u_xlat0 = texture(atlas12, vs_TEXCOORD0.xy);\n"
            + "                } else {\n                    u_xlat0.x = float(1.0);\n                    u_xlat0.y = float(0.0);\n                }\n}\n";

        const string Human = "Klei/BatchedAnimationHuman";

        [Fact]
        public void ThreeAtlasesAreDeclaredAndReadBeforeTheRedBranch()
        {
            var expected = FragmentLike
                .Replace("sampler2D atlas12;\n", "sampler2D atlas12;\nUNITY_LOCATION(20) uniform  sampler2D atlas13;\nUNITY_LOCATION(21) uniform  sampler2D atlas14;\nUNITY_LOCATION(22) uniform  sampler2D atlas15;\n")
                .Replace("                } else {\n                    u_xlat0.x",
                    "                } else if(vs_TEXCOORD0.z<13.5){\n                    u_xlat0 = texture(atlas13, vs_TEXCOORD0.xy);\n"
                    + "                } else if(vs_TEXCOORD0.z<14.5){\n                    u_xlat0 = texture(atlas14, vs_TEXCOORD0.xy);\n"
                    + "                } else if(vs_TEXCOORD0.z<15.5){\n                    u_xlat0 = texture(atlas15, vs_TEXCOORD0.xy);\n"
                    + "                } else {\n                    u_xlat0.x");
            Assert.Equal(expected, HumanAtlases.Rewrite(VertexLike, FragmentLike));
            // The locations follow the last either stage uses.
            Assert.Contains("UNITY_LOCATION(16) uniform  sampler2D atlas13;", HumanAtlases.Rewrite("", FragmentLike));
        }

        [Fact]
        public void AnotherShapeIsNotChanged()
        {
            Assert.Null(HumanAtlases.Rewrite(VertexLike, FragmentLike.Replace("} else {", "} else if(true){")));
            Assert.Null(HumanAtlases.Rewrite(VertexLike, FragmentLike.Replace("sampler2D atlas12;", "sampler2D atlas_12;")));
            // A text that reads more atlases already.
            Assert.Null(HumanAtlases.Rewrite(VertexLike, FragmentLike.Replace("sampler2D atlas0;", "sampler2D atlas13;")));
        }

        [Fact]
        public void OnlyTheDuplicantsShaderAndOnlyWhereEnabled()
        {
            bool enabled = HumanAtlases.Enabled;
            try
            {
                HumanAtlases.Enabled = false;
                Assert.False(HumanAtlases.Applies(Human));
                Assert.Same(FragmentLike, HumanAtlases.Fragment(Human, VertexLike, FragmentLike));
                HumanAtlases.Enabled = true;
                Assert.True(HumanAtlases.Applies(Human + " "));
                Assert.False(HumanAtlases.Applies("Klei/BatchedAnimation"));
                Assert.Same(FragmentLike, HumanAtlases.Fragment("Klei/BatchedAnimation", VertexLike, FragmentLike));
                Assert.Equal(HumanAtlases.Rewrite(VertexLike, FragmentLike), HumanAtlases.Fragment(Human, VertexLike, FragmentLike));
            }
            finally
            {
                HumanAtlases.Enabled = enabled;
            }
        }

        [Fact]
        public void AnUnknownTextIsKeptAndLoggedOnce()
        {
            var unknown = FragmentLike.Replace("} else {", "} else if(true){");
            var path = Path.Combine(Path.GetTempPath(), $"humanatlases-{Guid.NewGuid():N}", "Player.log");
            var stdout = Console.Out;
            bool enabled = HumanAtlases.Enabled;
            try
            {
                HumanAtlases.Enabled = true;
                EngineLog.Open(path);
                Assert.Same(unknown, HumanAtlases.Fragment(Human, VertexLike, unknown));
                Assert.Same(unknown, HumanAtlases.Fragment(Human, VertexLike, unknown));
            }
            finally
            {
                HumanAtlases.Enabled = enabled;
                EngineLog.Close();
                Console.SetOut(stdout);
            }
            Assert.Single(File.ReadAllLines(path), l => l.StartsWith("[engine] duplicant atlases:", StringComparison.Ordinal));
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }
}
