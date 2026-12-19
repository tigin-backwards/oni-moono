using System;
using System.Linq;
using OniMoono.Assets.Shaders;
using OniMoono.Desktop.Vulkan;
using ShaderSurvey;
using Xunit;

namespace OniMoono.Tests
{
    /// HumanAtlasSpirv (fix-duplicant-atlases): Unity's Vulkan fragment stage of
    /// `Klei/BatchedAnimationHuman` (the game's Linux data, skipped without it) edited to read
    /// `atlas13` to `atlas15` with atlas12's sampler, before the red branch; the module validates,
    /// declares the three images at the bindings given, and a module of another shape is not edited.
    public class HumanAtlasSpirvTests
    {
        const string Human = "Klei/BatchedAnimationHuman";

        static (byte[] Vertex, byte[] Fragment, ShaderParameters Parameters) Shipped()
        {
            var dir = GameInstall.DataDir;
            var (_, shader) = Data.Shaders(dir).Single(s => Data.NameOf(s.Shader) == Human);
            var blobs = Data.Table(shader, ShaderCompilerPlatform.Vulkan);
            var x = Data.Subprograms(shader).First(s => s.Sub.Platform == ShaderCompilerPlatform.Vulkan);
            var program = VulkanProgram.Read(blobs.Table!.Get(x.Sub.BlobIndex));
            return (program.Stages.Single(s => s.Index == 0).Spirv, program.Stages.Single(s => s.Index == 1).Spirv, Data.Parameters(x, blobs));
        }

        [Fact]
        public void TheShippedFragmentStageIsEditedAndValidates()
        {
            var (vertex, fragment, parameters) = Shipped();
            Assert.True(SpirvTools.Available);
            int next = SpirvReflection.Interface(vertex).Descriptors.Concat(SpirvReflection.Interface(fragment).Descriptors).Where(d => d.Set == 0).Max(d => d.Binding) + 1;
            var edit = HumanAtlasSpirv.Fragment(fragment, parameters.Textures, next);
            Assert.NotNull(edit);
            var (spirv, added) = edit.Value;
            Assert.Null(SpirvTools.Validate(spirv, SpirvTools.EnvVulkan10));
            // The version and generator as shipped.
            Assert.Equal(fragment.AsSpan(4, 8).ToArray(), spirv.AsSpan(4, 8).ToArray());
            var atlas12 = parameters.Textures.Single(t => t.Name == "atlas12");
            Assert.Equal(["atlas13", "atlas14", "atlas15"], added.Select(a => a.Name));
            for (int k = 0; k < 3; k++)
            {
                Assert.Equal(next + k, added[k].Index & 0xFFFF);
                Assert.Equal(atlas12.Index & unchecked((int)0xFFFF0000), added[k].Index & unchecked((int)0xFFFF0000));
                Assert.Equal(atlas12.SamplerIndex, added[k].SamplerIndex);
            }
            // Three more sampled images, no more samplers.
            var before = SpirvReflection.Interface(fragment).Descriptors;
            var after = SpirvReflection.Interface(spirv).Descriptors;
            Assert.Equal(before.Count(d => d.Kind == SpirvReflection.DescriptorKind.SampledImage) + 3, after.Count(d => d.Kind == SpirvReflection.DescriptorKind.SampledImage));
            Assert.Equal(before.Count(d => d.Kind == SpirvReflection.DescriptorKind.Sampler), after.Count(d => d.Kind == SpirvReflection.DescriptorKind.Sampler));
            Assert.Equal(Enumerable.Range(next, 3), after.Where(d => d.Binding >= next).Select(d => d.Binding).Order());
            // The text: three comparisons with 13.5 to 15.5, each read before the red stores.
            var text = SpirvTools.Disassemble(spirv, SpirvTools.EnvVulkan10);
            foreach (var half in new[] { "13.5", "14.5", "15.5" }) Assert.Contains($"OpConstant %float {half}", text);
            static int Samples(string t) => t.Split("OpImageSampleImplicitLod").Length - 1;
            Assert.Equal(Samples(SpirvTools.Disassemble(fragment, SpirvTools.EnvVulkan10)) + 3, Samples(text));
            // An edited stage is not edited again.
            Assert.Null(HumanAtlasSpirv.Fragment(spirv, parameters.Textures.Concat(added).ToList(), next + 3));
        }

        [Fact]
        public void AModuleOfAnotherShapeIsNotEdited()
        {
            var (_, fragment, parameters) = Shipped();
            var text = SpirvTools.Disassemble(fragment, SpirvTools.EnvVulkan10);
            var atlas12 = parameters.Textures.Single(t => t.Name == "atlas12");
            int binding = atlas12.Index & 0xFFFF, sampler = atlas12.SamplerIndex & 0xFFFF;
            Assert.NotNull(HumanAtlasSpirv.Edit(text, 0, binding, sampler, 50));
            // The chain's last comparison another value; atlas12 at another binding; the new
            // bindings taken.
            Assert.Null(HumanAtlasSpirv.Edit(text.Replace("OpConstant %float 12.5", "OpConstant %float 12.25"), 0, binding, sampler, 50));
            Assert.Null(HumanAtlasSpirv.Edit(text, 0, binding + 100, sampler, 50));
            Assert.Null(HumanAtlasSpirv.Edit(text, 0, binding, sampler, binding - 1));
            // Without atlas12 in the parameters.
            Assert.Null(HumanAtlasSpirv.Fragment(fragment, parameters.Textures.Where(t => t.Name != "atlas12").ToList(), 50));
        }
    }
}
