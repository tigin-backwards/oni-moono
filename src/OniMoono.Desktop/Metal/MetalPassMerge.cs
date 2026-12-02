using System;
using System.Collections.Generic;
using static OniMoono.Desktop.Metal.ObjC;

namespace OniMoono.Desktop.Metal
{
    /// Fewer render passes on the same attachments (macos-metal.md §20, "Passes kept open"). On a
    /// tile-based GPU each pass boundary stores every attachment and the next pass loads it again:
    /// at 3840x2160 a color and a Depth32Float_Stencil8 surface are 75 MB each way, about 0.3 ms of
    /// the GPU. Two of the game's habits broke passes where Unity's player keeps one encoder:
    /// - a camera sets the target it already draws into (CameraScreen three times running, the
    ///   back buffer twice): the open pass is kept when the new target's attachments are the
    ///   same textures, levels, sizes and orientation;
    /// - that camera then clears depth alone (Camera.clearFlags Depth): with a pass open, the
    ///   depth and stencil are cleared by a draw over the whole target (depth test Always and
    ///   written, stencil replaced with 0, no color written), which leaves what a clear load
    ///   action leaves. Only Depth32Float formats: a float depth from the vertex stage is stored
    ///   as it is, where a 16-bit unorm one would be rounded by the rasterizer. A color clear
    ///   still ends the pass (its value then goes in as the next pass's load action, exactly).
    /// ONI_METAL_PASS_MERGE=0 turns both off (the A/B switch).
    internal static class MetalPassMerge
    {
        public static readonly bool On = Environment.GetEnvironmentVariable("ONI_METAL_PASS_MERGE") != "0";

        /// Whether a target set while a pass is open keeps the pass: the same color textures,
        /// resolve textures and levels (up to `count`, each of them), the same depth texture,
        /// samples and size, and the same row order (the viewport and winding depend on it).
        public static bool SameAttachments(
            int countBefore, ReadOnlySpan<nint> colorsBefore, ReadOnlySpan<nint> resolvesBefore, ReadOnlySpan<int> levelsBefore, nint depthBefore,
            int samplesBefore, int widthBefore, int heightBefore, bool topFirstBefore,
            int count, ReadOnlySpan<nint> colors, ReadOnlySpan<nint> resolves, ReadOnlySpan<int> levels, nint depth,
            int samples, int width, int height, bool topFirst)
        {
            if (countBefore != count || depthBefore != depth || samplesBefore != samples || widthBefore != width || heightBefore != height || topFirstBefore != topFirst)
                return false;
            bool any = depth != 0;
            for (int i = 0; i < count; i++)
            {
                if (colorsBefore[i] != colors[i] || resolvesBefore[i] != resolves[i] || levelsBefore[i] != levels[i]) return false;
                any |= colors[i] != 0;
            }
            // A target with no storage (Metal refused it) starts no pass.
            return any;
        }

        /// Whether a clear asked for while a pass is open is drawn into it: depth (and its
        /// stencil) alone, a Depth32Float depth texture.
        public static bool ClearByDraw(bool color, bool depth, int colorCount, nint depthTexture, nint depthFormat)
            => depth && !(color && colorCount > 0) && depthTexture != 0 && depthFormat is Mtl.Depth32Float or Mtl.Depth32FloatStencil8;
    }

    internal sealed unsafe partial class MetalDevice
    {
        /// The pipelines of the depth clear drawn into an open pass, by the pass's attachment
        /// formats (MetalPipelineKey's colors, depth, stencil, samples).
        readonly Dictionary<(ulong Colors, int Depth, int Stencil, int Samples), nint> clearPipelines = new();
        nint clearLibrary, clearVertex, clearFragment, clearDepthState;
        long clearsDrawn;

        // A triangle over the whole viewport at the depth given (slot 16, clear of the programs'
        // buffers), writing no color.
        const string ClearSource = """
            #include <metal_stdlib>
            using namespace metal;
            struct ClearOut { float4 position [[position]]; };
            vertex ClearOut clearVertex(uint id [[vertex_id]], constant float& depth [[buffer(16)]])
            {
                float2 p = float2((id << 1) & 2, id & 2);
                ClearOut o;
                o.position = float4(p * 2.0 - 1.0, depth, 1.0);
                return o;
            }
            fragment void clearFragment() {}
            """;

        const int ClearDepthSlot = 16;

        /// The depth (and stencil) of the open pass cleared by a draw; false when there is no
        /// pipeline for it (the caller ends the pass and clears as before).
        bool DrawDepthClear(float depthValue)
        {
            var pipeline = ClearPipeline();
            if (pipeline == 0 || clearDepthState == 0) return false;
            var encoder = renderEncoder;
            if (boundPipeline != pipeline)
            {
                enc.SetPipeline(encoder, pipeline);
                boundPipeline = pipeline;
            }
            if (boundDepthState != clearDepthState)
            {
                enc.SetDepthStencil(encoder, clearDepthState);
                boundDepthState = clearDepthState;
            }
            if (boundStencilRef != 0)
            {
                enc.SetStencilRef(encoder, 0);
                boundStencilRef = 0;
            }
            if (boundCull != Mtl.CullNone)
            {
                enc.SetCull(encoder, Mtl.CullNone);
                boundCull = Mtl.CullNone;
            }
            if (boundBias != (0f, 0f))
            {
                enc.SetDepthBias(encoder, 0f, 0f, 0f);
                boundBias = (0f, 0f);
            }
            // The whole target, whatever the game's viewport and scissor (as a clear); those are
            // set again after.
            enc.SetViewport(encoder, new MTLViewport { OriginX = 0, OriginY = 0, Width = renderWidth, Height = renderHeight, ZNear = 0, ZFar = 1 });
            enc.SetScissor(encoder, new MTLScissorRect { X = 0, Y = 0, Width = (nuint)renderWidth, Height = (nuint)renderHeight });
            viewportSet = scissorSet = false;
            // Reversed, as the load action's clear value (DepthAttachments).
            float depth = 1f - depthValue;
            Call(encoder, S.setVertexBytes, (nint)(&depth), sizeof(float), ClearDepthSlot);
            Mtl.Draw(encoder, Mtl.PrimitiveTriangle, 0, 3);
            ApplyViewport();
            ApplyScissor();
            clearsDrawn++;
            if (MetalPassLog.On) passLog.Draw("(depth clear drawn)", 3);
            return true;
        }

        nint ClearPipeline()
        {
            ulong colors = 0;
            for (int i = 0; i < colorCount; i++) colors |= (ulong)(colorFormats[i] & 0xFF) << (8 * i);
            var key = (colors, (int)depthFormat, hasStencil ? (int)depthFormat : 0, samples);
            if (clearPipelines.TryGetValue(key, out var known)) return known;
            using var pool = Pool();
            nint err = 0;
            if (clearLibrary == 0)
            {
                clearLibrary = Send(Device, S.newLibraryWithSource, NSString(ClearSource), 0, (nint)(&err));
                if (clearLibrary == 0)
                {
                    OniMoono.Engine.EngineLog.Engine($"metal: the depth clear's program did not compile ({Error(err)}): clears end the pass");
                    clearPipelines[key] = 0;
                    return 0;
                }
                clearVertex = Send(clearLibrary, S.newFunctionWithName, NSString("clearVertex"));
                clearFragment = Send(clearLibrary, S.newFunctionWithName, NSString("clearFragment"));
                var d = New("MTLDepthStencilDescriptor");
                var s = New("MTLStencilDescriptor");
                Call(d, S.setDepthCompareFunction, Mtl.CompareAlways);
                CallBool(d, S.setDepthWriteEnabled, true);
                Call(s, S.setStencilCompareFunction, Mtl.CompareAlways);
                Call(s, S.setDepthStencilPassOperation, Mtl.StencilReplace);
                Call(s, S.setStencilFailureOperation, Mtl.StencilReplace);
                Call(s, S.setDepthFailureOperation, Mtl.StencilReplace);
                Call(s, S.setReadMask, 0xFF);
                Call(s, S.setWriteMask, 0xFF);
                Call(d, S.setFrontFaceStencil, s);
                Call(d, S.setBackFaceStencil, s);
                clearDepthState = Send(Device, S.newDepthStencilStateWithDescriptor, d);
                ObjC.Release(ref s);
                ObjC.Release(ref d);
            }
            var pd = New("MTLRenderPipelineDescriptor");
            Call(pd, S.setVertexFunction, clearVertex);
            Call(pd, S.setFragmentFunction, clearFragment);
            var attachments = Send(pd, S.colorAttachments);
            for (int i = 0; i < colorCount; i++)
            {
                if (colorFormats[i] == 0) continue;
                var a = Index(attachments, i);
                Call(a, S.setPixelFormat, colorFormats[i]);
                Call(a, S.setWriteMask, 0);
            }
            Call(pd, S.setDepthAttachmentPixelFormat, depthFormat);
            if (hasStencil) Call(pd, S.setStencilAttachmentPixelFormat, depthFormat);
            Call(pd, S.setRasterSampleCount, Math.Max(1, samples));
            var state = Send(Device, S.newRenderPipelineStateWithDescriptor, pd, (nint)(&err));
            ObjC.Release(ref pd);
            if (state == 0) OniMoono.Engine.EngineLog.Engine($"metal: no pipeline for the depth clear drawn into {lastTarget.Label} ({Error(err)}): its clears end the pass");
            clearPipelines[key] = state;
            return state;
        }

        void ReleaseClears()
        {
            foreach (var p in new List<nint>(clearPipelines.Values))
            {
                var s = p;
                ObjC.Release(ref s);
            }
            clearPipelines.Clear();
            ObjC.Release(ref clearDepthState);
            ObjC.Release(ref clearVertex);
            ObjC.Release(ref clearFragment);
            ObjC.Release(ref clearLibrary);
        }
    }
}
