using System;
using static OniMoono.Desktop.Vulkan.Vk;

namespace OniMoono.Desktop.Vulkan
{
    // The usual screen canvases draw once over transparent black. The presenter's two slots
    // each have a descriptor set so a new game frame cannot change an in-flight HUD draw.
    internal sealed unsafe class VkAsyncCameraHud : IDisposable
    {
        readonly VkContext vk;
        VkSampler sampler;
        VkDescriptorSetLayout setLayout;
        VkDescriptorPool pool;
        VkPipelineLayout layout;
        VkShaderModule vertex, fragment;
        VkPipeline pipeline;
        VkBufferAlloc quad;
        readonly VkDescriptorSet[] sets = new VkDescriptorSet[2];
        readonly long[] bound = new long[2];

        public VkAsyncCameraHud(VkContext vk, VkPrograms programs, VkFormat format)
        {
            this.vk = vk;
            try
            {
                vertex = programs.Module(Convert.FromBase64String(VkSplash.VertexSpirv));
                fragment = programs.Module(Convert.FromBase64String(VkSplash.FragmentSpirv));
                sampler = vk.Device.CreateSampler(new VkSamplerCreateInfo
                {
                    MagFilter = VkFilter.Nearest, MinFilter = VkFilter.Nearest,
                    AddressModeU = VkSamplerAddressMode.ClampToEdge, AddressModeV = VkSamplerAddressMode.ClampToEdge, AddressModeW = VkSamplerAddressMode.ClampToEdge
                });
                var binding = new VkDescriptorSetLayoutBinding { DescriptorType = VkDescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = VkShaderStageFlags.FragmentBit };
                setLayout = vk.Device.CreateDescriptorSetLayout(new VkDescriptorSetLayoutCreateInfo { BindingCount = 1, Bindings = &binding });
                var size = new VkDescriptorPoolSize { Type = VkDescriptorType.CombinedImageSampler, DescriptorCount = 2 };
                pool = vk.Device.CreateDescriptorPool(new VkDescriptorPoolCreateInfo { MaxSets = 2, PoolSizeCount = 1, PoolSizes = &size });
                var sl = setLayout;
                var alloc = new VkDescriptorSetAllocateInfo { DescriptorPool = pool, DescriptorSetCount = 1, SetLayouts = &sl };
                for (int i = 0; i < sets.Length; i++)
                {
                    VkDescriptorSet set;
                    VkCheck.Ok(vk.Device.Fn.vkAllocateDescriptorSets(vk.Device.Handle, &alloc, &set), "vkAllocateDescriptorSets (map HUD)");
                    sets[i] = set;
                }
                var range = new VkPushConstantRange { StageFlags = VkShaderStageFlags.VertexBit, Size = 8 };
                layout = vk.Device.CreatePipelineLayout(new VkPipelineLayoutCreateInfo
                {
                    SetLayoutCount = 1, SetLayouts = &sl,
                    PushConstantRangeCount = 1, PushConstantRanges = &range
                });
                pipeline = VkSplash.TexturedPipeline(vk, format, layout, vertex, fragment);
                // One full-screen triangle, interpolated UVs top row first.
                ReadOnlySpan<float> vertices = [0, 0, 0, 0, 1, 2, 0, 2, 0, 1, 0, 2, 0, 2, 1];
                quad = VkBufferAlloc.Create(vk, vertices.Length * sizeof(float), VkBufferUsageFlags.VertexBufferBit, hostWrite: true);
                vertices.CopyTo(new Span<float>(quad.Mapped, vertices.Length));
            }
            catch { Dispose(); throw; }
        }

        public void Draw(VulkanCommands cb, VkImageResource hud, VkImageView target, int width, int height, int slot)
        {
            hud.ForSampling(cb);
            var set = sets[slot];
            if (bound[slot] != hud.Serial)
            {
                var image = new VkDescriptorImageInfo { Sampler = sampler, ImageView = hud.View, ImageLayout = VkImageLayout.ShaderReadOnlyOptimal };
                var write = new VkWriteDescriptorSet { DstSet = set, DescriptorCount = 1, DescriptorType = VkDescriptorType.CombinedImageSampler, ImageInfo = &image };
                vk.Device.Fn.vkUpdateDescriptorSets(vk.Device.Handle, 1, &write, 0, null);
                bound[slot] = hud.Serial;
            }
            var color = new VkRenderingAttachmentInfo
            {
                ImageView = target, ImageLayout = VkImageLayout.ColorAttachmentOptimal,
                LoadOp = VkAttachmentLoadOp.Load, StoreOp = VkAttachmentStoreOp.Store
            };
            cb.BeginRendering(new VkRenderingInfo { RenderArea = new VkRect2D(width, height), LayerCount = 1, ColorAttachmentCount = 1, ColorAttachments = &color });
            cb.BindPipeline(VkPipelineBindPoint.Graphics, pipeline);
            var viewport = new VkViewport { Width = width, Height = height, MaxDepth = 1 };
            cb.SetViewport(0, new ReadOnlySpan<VkViewport>(&viewport, 1));
            var rect = new VkRect2D(width, height);
            cb.SetScissor(0, new ReadOnlySpan<VkRect2D>(&rect, 1));
            vk.Device.Fn.vkCmdBindDescriptorSets(cb.Handle, VkPipelineBindPoint.Graphics, layout, 0, 1, &set, 0, null);
            float* unit = stackalloc float[] { 1, 1 };
            vk.Device.Fn.vkCmdPushConstants(cb.Handle, layout, VkShaderStageFlags.VertexBit, 0, 8, unit);
            var buffer = quad.Buffer;
            ulong offset = (ulong)0;
            vk.Device.Fn.vkCmdBindVertexBuffers(cb.Handle, 0, 1, &buffer, &offset);
            cb.Draw(3, 1, 0, 0);
            cb.EndRendering();
            hud.ForAttachment(cb);
        }

        public void Dispose()
        {
            quad?.Destroy(vk);
            if (!pipeline.IsNull) vk.Device.DestroyPipeline(pipeline);
            if (!layout.IsNull) vk.Device.DestroyPipelineLayout(layout);
            if (!pool.IsNull) vk.Device.DestroyDescriptorPool(pool);
            if (!setLayout.IsNull) vk.Device.DestroyDescriptorSetLayout(setLayout);
            if (!sampler.IsNull) vk.Device.DestroySampler(sampler);
            if (!fragment.IsNull) vk.Device.DestroyShaderModule(fragment);
            if (!vertex.IsNull) vk.Device.DestroyShaderModule(vertex);
        }
    }
}
