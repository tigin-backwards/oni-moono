using System;
using Brutal.ShaderCApi;
using Brutal.VulkanApi;
using OniMoono.Desktop.Gl;
using OniMoono.Engine.Rendering;
using UnityEngine;

namespace OniMoono.Desktop.Vulkan
{
    internal sealed unsafe partial class VkDevice
    {
        VkDescriptorSetLayout skyMaskSet;
        VkPipelineLayout skyMaskLayout;
        VkPipeline skyMaskPipeline;

        // Carry the world's coverage and the sky's overlay material in the unused alpha
        // of their respective photographs, before the next camera reuses the proxy.
        public override void CaptureColonyMask(RenderTexture destination, RenderTexture source, bool worldCoverage)
        {
            var dest = GlTextures.Prepare(worker, (RenderTextureNative)destination.NativeOrThrow);
            var src = GlTextures.Prepare(worker, (RenderTextureNative)source.NativeOrThrow);
            worker.Post(() =>
            {
                if (deviceLost) return;
                var cb = OutsideRendering();
                var input = src.Vk;
                var target = dest.Vk.Image;
                PrepareForSampling(cb, input, autoGenerateMips: false);
                input.Image.ForSampling(cb);
                target.ForAttachment(cb);
                if (skyMaskPipeline.IsNull()) CreateSkyMaterial(target.Format);

                var set = frames.AllocateSet(skyMaskSet);
                var image = new VkDescriptorImageInfo
                {
                    Sampler = input.Sampler.IsNull() ? defaultSampler : input.Sampler,
                    ImageView = input.Image.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal
                };
                var write = new VkWriteDescriptorSet
                {
                    DstSet = set, DstBinding = 0, DescriptorCount = 1,
                    DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &image
                };
                vk.Device.PInvoke.vkUpdateDescriptorSets.Invoke(vk.Device.Handle, 1, &write, 0, null);

                var color = Attachment(target, null);
                var rect = new VkRect2D(target.Width, target.Height);
                var viewport = new VkViewport { Width = target.Width, Height = target.Height, MaxDepth = 1 };
                cb.BeginRendering(new VkRenderingInfo { RenderArea = rect, LayerCount = 1, ColorAttachmentCount = 1, ColorAttachments = &color });
                cb.SetViewport(0, new ReadOnlySpan<VkViewport>(&viewport, 1));
                cb.SetScissor(0, new ReadOnlySpan<VkRect2D>(&rect, 1));
                cb.BindPipeline(VkPipelineBindPoint.Graphics, skyMaskPipeline);
                int coverage = worldCoverage ? 1 : 0;
                vk.Device.PInvoke.vkCmdPushConstants.Invoke(cb.Handle, skyMaskLayout, VkShaderStageFlags.FragmentBit, 0, 4, &coverage);
                vk.Device.PInvoke.vkCmdBindDescriptorSets.Invoke(cb.Handle, VkPipelineBindPoint.Graphics, skyMaskLayout, 0, 1, &set, 0, null);
                cb.Draw(3, 1, 0, 0);
                cb.EndRendering();
            });
        }

        void CreateSkyMaterial(VkFormat format)
        {
            var binding = new VkDescriptorSetLayoutBinding
            {
                Binding = 0, DescriptorType = VkDescriptorType.CombinedImageSampler,
                DescriptorCount = 1, StageFlags = VkShaderStageFlags.FragmentBit
            };
            var set = skyMaskSet = vk.Device.CreateDescriptorSetLayout(new VkDescriptorSetLayoutCreateInfo { BindingCount = 1, Bindings = &binding }, null);
            var range = new VkPushConstantRange { StageFlags = VkShaderStageFlags.FragmentBit, Size = (Brutal.ByteSize32)4 };
            skyMaskLayout = vk.Device.CreatePipelineLayout(new VkPipelineLayoutCreateInfo
            {
                SetLayoutCount = 1, SetLayouts = &set, PushConstantRangeCount = 1, PushConstantRanges = &range
            }, null);
            using var compiler = new VkShaderCompiler();
            VkShaderModule vertex = default, fragment = default;
            try
            {
                vertex = programs.Module(compiler.CompileStage("""
                    #version 450
                    layout(location=0) out vec2 uv;
                    void main() {
                        uv = vec2((gl_VertexIndex << 1) & 2, gl_VertexIndex & 2);
                        gl_Position = vec4(uv * 2.0 - 1.0, 0.0, 1.0);
                    }
                    """, ShaderKind.VertexShader, "colony sky material"));
                fragment = programs.Module(compiler.CompileStage("""
                    #version 450
                    layout(location=0) in vec2 uv;
                    layout(set=0,binding=0) uniform sampler2D attachment;
                    layout(push_constant) uniform Source { int worldCoverage; } source;
                    layout(location=0) out vec4 result;
                    void main() {
                        vec4 value = textureLod(attachment, uv, 0);
                        float material = any(greaterThan(value.rgb, vec3(0.01))) ? 1 : 0;
                        result = vec4(0, 0, 0, source.worldCoverage != 0 ? value.a : material);
                    }
                    """, ShaderKind.FragmentShader, "colony sky material"));
                skyMaskPipeline = VkSplash.TexturedPipeline(vk, format, skyMaskLayout, vertex, fragment, writeMask: true);
            }
            finally
            {
                if (!fragment.IsNull()) vk.Device.DestroyShaderModule(fragment, null);
                if (!vertex.IsNull()) vk.Device.DestroyShaderModule(vertex, null);
            }
        }

        void DestroySkyMaterial()
        {
            if (!skyMaskPipeline.IsNull()) vk.Device.DestroyPipeline(skyMaskPipeline, null);
            if (!skyMaskLayout.IsNull()) vk.Device.DestroyPipelineLayout(skyMaskLayout, null);
            if (!skyMaskSet.IsNull()) vk.Device.DestroyDescriptorSetLayout(skyMaskSet, null);
        }
    }
}
