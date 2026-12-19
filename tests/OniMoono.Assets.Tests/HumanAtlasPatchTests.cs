using System;
using System.IO;
using System.Linq;
using OniMoono.Assets.Shaders;
using ShaderSurvey;
using Xunit;

namespace OniMoono.Assets.Tests
{
    /// HumanAtlasPatch (fix-duplicant-atlases): `Klei/BatchedAnimationHuman`'s shipped Direct3D 11
    /// and Metal fragment programs read three more atlases, in branches before the red one, with
    /// atlas12's sampler; programs of another shape are not edited. On the frozen Windows and
    /// macOS data (skipped without them) and on samples of the token stream and the MSL.
    public class HumanAtlasPatchTests
    {
        static string WindowsData => Environment.GetEnvironmentVariable("ONI_WIN_DATA") ?? "/mnt/e/oni-builds/BrutalNotIncluded-764025/BrutalNotIncluded-764025_Data";

        const string Human = "Klei/BatchedAnimationHuman";

        static uint F(float f) => BitConverter.SingleToUInt32Bits(f);

        // The game's shape around atlas12's read (U60's pixel program, `fxc /dumpbin`): t11 and s14
        // are atlas12's; t0-t11 declared, then the chain's last level and the red mov.
        static uint[] Sample()
        {
            var body = new System.Collections.Generic.List<uint>();
            for (uint t = 0; t < 12; t++) body.AddRange([0x04001858, 0x00107000, t, 0x00005555]); // dcl_resource_texture2d
            body.AddRange([0x02000068, 2]); // dcl_temps 2
            body.AddRange([0x07000031, 0x00100012, 1, 0x0010102a, 1, 0x00004001, F(12.5f)]); // lt r1.x, v1.z, l(12.5)
            body.AddRange([0x0304001f, 0x0010000a, 1]); // if_nz r1.x
            body.AddRange([0x09000045, 0x001000f2, 0, 0x00101046, 1, 0x00107e46, 11, 0x00106000, 14]); // sample r0, v1.xy, t11, s14
            body.Add(0x01000012); // else
            body.AddRange([0x08000036, 0x001000f2, 0, 0x00004002, F(1), 0, 0, F(1)]); // mov r0, l(1, 0, 0, 1)
            body.Add(0x01000015); // endif
            body.Add(0x0100003e); // ret
            return [0x00000040, (uint)(body.Count + 2), .. body];
        }

        [Fact]
        public void TheDxbcChainGetsThreeLevelsAndThreeResources()
        {
            var tokens = Sample();
            var edited = HumanAtlasPatch.DxbcTokens(tokens, lastSlot: 11, lastSampler: 14, nextSlot: 16);
            Assert.NotNull(edited);
            Assert.Equal((uint)edited.Length, edited[1]);
            // 3 declarations of 4 tokens, 3 levels of lt (7), if (3), sample (9) and else (1), 3 endifs.
            Assert.Equal(tokens.Length + 3 * 4 + 3 * 20 + 3, edited.Length);
            // The new declarations follow t11's.
            int t11 = 2 + 11 * 4;
            for (uint k = 0; k < 3; k++) Assert.Equal<uint>([0x04001858, 0x00107000, 16 + k, 0x00005555], edited.AsSpan(t11 + 4 + 4 * (int)k, 4).ToArray());
            // The levels: 13.5 reads t16 with s14, …, then the red mov and four endifs.
            int at = Array.IndexOf(edited, 0x01000012u) + 1;
            for (int k = 0; k < 3; k++)
            {
                Assert.Equal(F(13.5f + k), edited[at + 6]);
                Assert.Equal(0x0304001fu, edited[at + 7]);
                Assert.Equal((uint)(16 + k), edited[at + 10 + 6]);
                Assert.Equal(14u, edited[at + 10 + 8]);
                Assert.Equal(0x01000012u, edited[at + 19]);
                at += 20;
            }
            Assert.Equal(0x08000036u, edited[at]);
            Assert.Equal<uint>([0x01000015, 0x01000015, 0x01000015, 0x01000015, 0x0100003e], edited[(at + 8)..]);
        }

        [Fact]
        public void ADxbcOfAnotherShapeIsNotEdited()
        {
            var tokens = Sample();
            int lt = Array.IndexOf(tokens, F(12.5f));
            var other = (uint[])tokens.Clone();
            other[lt] = F(11.5f);
            Assert.Null(HumanAtlasPatch.DxbcTokens(other, 11, 14, 16));
            // atlas12 read with another sampler, or the red value not red.
            Assert.Null(HumanAtlasPatch.DxbcTokens(tokens, 11, 13, 16));
            other = (uint[])tokens.Clone();
            other[Array.LastIndexOf(other, F(1))] = F(0.5f);
            Assert.Null(HumanAtlasPatch.DxbcTokens(other, 11, 14, 16));
        }

        [Fact]
        public void TheShippedPixelProgramIsEditedAndChecks()
        {
            if (!File.Exists(Path.Combine(WindowsData, "globalgamemanagers"))) Assert.Skip(D3d11DataTests.NeedsWindowsData + WindowsData);
            var (_, shader) = Data.Shaders(WindowsData).Single(s => Data.NameOf(s.Shader) == Human);
            var blobs = Data.Table(shader, ShaderCompilerPlatform.D3D11);
            var pixels = Data.Subprograms(shader).Where(x => x.Sub.Platform == ShaderCompilerPlatform.D3D11 && x.Sub.Stage == "progFragment").ToList();
            Assert.NotEmpty(pixels);
            foreach (var x in pixels)
            {
                var entry = D3d11Program.Read(blobs.Table!.Get(x.Sub.BlobIndex));
                var bindings = D3d11Bindings.From(Data.Parameters(x, blobs));
                Assert.Empty(bindings.Check(entry));
                var edit = HumanAtlasPatch.Dxbc(entry, bindings);
                Assert.NotNull(edit);
                var (program, added) = edit.Value;
                // Read again (checksum, declarations) and checked against the bindings with the three.
                var reread = DxbcContainer.Read(program.Dxbc.Bytes);
                Assert.Equal(entry.Dxbc.Shader.Resources.Length + 3, reread.Shader.Resources.Length);
                Assert.Equal(entry.Dxbc.Shader.Samplers.Length, reread.Shader.Samplers.Length);
                Assert.Equal(entry.Dxbc.Shader.Instructions + 18, reread.Shader.Instructions);
                Assert.Equal(["atlas13", "atlas14", "atlas15"], added.Select(a => a.Name));
                var atlas12 = bindings.Textures.Single(t => t.Name == "atlas12");
                Assert.All(added, a => Assert.Equal(atlas12.Sampler, a.Sampler));
                Assert.Empty(bindings.WithTextures(added).Check(program));
                Assert.Equal(entry.PrefixResourceCount + 3, program.PrefixResourceCount);
                // An edited program is not edited again.
                Assert.Null(HumanAtlasPatch.Dxbc(program, bindings.WithTextures(added)));
            }
        }

        const string MslSample =
            "    texture2d<float, access::sample > atlas12 [[ texture(11) ]] ,\n" +
            "    texture2d<float, access::sample > atlas0 [[ texture(12) ]] ,\n" +
            "    texture2d<float, access::sample > _DiseaseOverlayTex [[ texture(15) ]] ,\n" +
            "{\n" +
            "                    u_xlatb1.x = input.TEXCOORD0.z<12.5;\n" +
            "                    if(u_xlatb1.x){\n" +
            "                        u_xlat0 = atlas12.sample(sampleratlas12, input.TEXCOORD0.xy);\n" +
            "                    } else {\n" +
            "                        u_xlat0.x = float(1.0);\n" +
            "                    }\n" +
            "}\n";

        static readonly ShaderTextureParameter[] MslTextures =
            [new("atlas12", 11, 14, 2, false), new("atlas0", 12, 2, 2, false), new("_DiseaseOverlayTex", 15, 0, 2, false)];

        [Fact]
        public void TheMslGetsThreeTexturesAndBranches()
        {
            var edit = HumanAtlasPatch.Msl(MslSample, MslTextures);
            Assert.NotNull(edit);
            var expected = MslSample
                .Replace("atlas12 [[ texture(11) ]] ,\n", "atlas12 [[ texture(11) ]] ,\n"
                    + "    texture2d<float, access::sample > atlas13 [[ texture(16) ]] ,\n"
                    + "    texture2d<float, access::sample > atlas14 [[ texture(17) ]] ,\n"
                    + "    texture2d<float, access::sample > atlas15 [[ texture(18) ]] ,\n")
                .Replace("                    } else {\n                        u_xlat0.x",
                    "                    } else if(input.TEXCOORD0.z<13.5){\n                        u_xlat0 = atlas13.sample(sampleratlas12, input.TEXCOORD0.xy);\n"
                    + "                    } else if(input.TEXCOORD0.z<14.5){\n                        u_xlat0 = atlas14.sample(sampleratlas12, input.TEXCOORD0.xy);\n"
                    + "                    } else if(input.TEXCOORD0.z<15.5){\n                        u_xlat0 = atlas15.sample(sampleratlas12, input.TEXCOORD0.xy);\n"
                    + "                    } else {\n                        u_xlat0.x");
            Assert.Equal(expected, edit.Value.Source);
            Assert.Equal([new("atlas13", 16, 14, 2, false), new("atlas14", 17, 14, 2, false), new ShaderTextureParameter("atlas15", 18, 14, 2, false)], edit.Value.Added);
        }

        [Fact]
        public void AnMslOfAnotherShapeIsNotEdited()
        {
            Assert.Null(HumanAtlasPatch.Msl(MslSample.Replace("} else {", "} else if(true){"), MslTextures));
            Assert.Null(HumanAtlasPatch.Msl(MslSample, MslTextures.Where(t => t.Name != "atlas12").ToArray()));
            Assert.Null(HumanAtlasPatch.Msl(MslSample.Replace("atlas0 [[", "atlas13 [["), MslTextures));
        }

        [Fact]
        public void TheShippedMetalFragmentProgramIsEdited()
        {
            var dir = GameData.MacDataDir;
            if (dir == null) Assert.Skip(ShaderDataTests.NoMacData);
            var (_, shader) = Data.Shaders(dir).Single(s => Data.NameOf(s.Shader) == Human);
            var blobs = Data.Table(shader, ShaderCompilerPlatform.Metal);
            var fragments = Data.Subprograms(shader).Where(x => x.Sub.Platform == ShaderCompilerPlatform.Metal && x.Sub.Stage == "progFragment").ToList();
            Assert.NotEmpty(fragments);
            foreach (var x in fragments)
            {
                var program = MetalProgram.Read(blobs.Table!.Get(x.Sub.BlobIndex));
                var parameters = Data.Parameters(x, blobs);
                var edit = HumanAtlasPatch.Msl(program.Source, parameters.Textures);
                Assert.NotNull(edit);
                Assert.Equal(3, edit.Value.Source.Split("sampleratlas12, input.TEXCOORD0.xy)").Length - 2);
                Assert.Contains("atlas15 [[ texture(18) ]]", edit.Value.Source);
                Assert.All(edit.Value.Added, a => Assert.Equal(parameters.Textures.Single(t => t.Name == "atlas12").SamplerIndex, a.SamplerIndex));
            }
        }
    }
}
