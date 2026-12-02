using static OniMoono.Desktop.Metal.ObjC;

namespace OniMoono.Desktop.Metal
{
    /// The render encoder's per-draw messages (macos-metal.md §15): each method's implementation
    /// looked up once per encoder class (ObjC.Imp, what objc_msgSend's cache lookup finds) and
    /// called through a pointer typed to its signature, without the GC transition: each call is
    /// short, never waits, and never calls back into managed code (the command buffer's
    /// `commit`, waits and drawables keep ObjC's calls). Device thread only.
    internal sealed unsafe class MetalEncoderCalls
    {
        nint cls;
        nint pipeline, depthStencil, stencilRef, cull, winding, depthBias, viewport, scissor;
        nint vertexBuffer, fragmentBuffer, vertexBufferOffset, fragmentBufferOffset;
        nint vertexTexture, fragmentTexture, vertexSampler, fragmentSampler, drawIndexed, draw;

        /// The implementations of `encoder`'s class (looked up when it is not the last one's).
        public void For(nint encoder)
        {
            var c = ClassOf(encoder);
            if (c == cls) return;
            pipeline = Imp(c, S.setRenderPipelineState);
            depthStencil = Imp(c, S.setDepthStencilState);
            stencilRef = Imp(c, S.setStencilReferenceValue);
            cull = Imp(c, S.setCullMode);
            winding = Imp(c, S.setFrontFacingWinding);
            depthBias = Imp(c, S.setDepthBias);
            viewport = Imp(c, S.setViewport);
            scissor = Imp(c, S.setScissorRect);
            vertexBuffer = Imp(c, S.setVertexBuffer);
            fragmentBuffer = Imp(c, S.setFragmentBuffer);
            vertexBufferOffset = Imp(c, S.setVertexBufferOffset);
            fragmentBufferOffset = Imp(c, S.setFragmentBufferOffset);
            vertexTexture = Imp(c, S.setVertexTexture);
            fragmentTexture = Imp(c, S.setFragmentTexture);
            vertexSampler = Imp(c, S.setVertexSamplerState);
            fragmentSampler = Imp(c, S.setFragmentSamplerState);
            drawIndexed = Imp(c, S.drawIndexedPrimitives);
            draw = Imp(c, S.drawPrimitives);
            cls = c;
        }

        public void SetPipeline(nint e, nint state)
            => ((delegate* unmanaged[SuppressGCTransition]<nint, nint, nint, void>)pipeline)(e, S.setRenderPipelineState, state);

        public void SetDepthStencil(nint e, nint state)
            => ((delegate* unmanaged[SuppressGCTransition]<nint, nint, nint, void>)depthStencil)(e, S.setDepthStencilState, state);

        public void SetStencilRef(nint e, uint value)
            => ((delegate* unmanaged[SuppressGCTransition]<nint, nint, nuint, void>)stencilRef)(e, S.setStencilReferenceValue, value);

        public void SetCull(nint e, nint mode)
            => ((delegate* unmanaged[SuppressGCTransition]<nint, nint, nint, void>)cull)(e, S.setCullMode, mode);

        public void SetWinding(nint e, nint w)
            => ((delegate* unmanaged[SuppressGCTransition]<nint, nint, nint, void>)winding)(e, S.setFrontFacingWinding, w);

        public void SetDepthBias(nint e, float bias, float slope, float clamp)
            => ((delegate* unmanaged[SuppressGCTransition]<nint, nint, float, float, float, void>)depthBias)(e, S.setDepthBias, bias, slope, clamp);

        public void SetViewport(nint e, MTLViewport v)
            => ((delegate* unmanaged[SuppressGCTransition]<nint, nint, MTLViewport, void>)viewport)(e, S.setViewport, v);

        public void SetScissor(nint e, MTLScissorRect r)
            => ((delegate* unmanaged[SuppressGCTransition]<nint, nint, MTLScissorRect, void>)scissor)(e, S.setScissorRect, r);

        public void SetBuffer(nint e, bool fragment, nint buffer, nuint offset, nuint index)
        {
            if (fragment) ((delegate* unmanaged[SuppressGCTransition]<nint, nint, nint, nuint, nuint, void>)fragmentBuffer)(e, S.setFragmentBuffer, buffer, offset, index);
            else ((delegate* unmanaged[SuppressGCTransition]<nint, nint, nint, nuint, nuint, void>)vertexBuffer)(e, S.setVertexBuffer, buffer, offset, index);
        }

        public void SetBufferOffset(nint e, bool fragment, nuint offset, nuint index)
        {
            if (fragment) ((delegate* unmanaged[SuppressGCTransition]<nint, nint, nuint, nuint, void>)fragmentBufferOffset)(e, S.setFragmentBufferOffset, offset, index);
            else ((delegate* unmanaged[SuppressGCTransition]<nint, nint, nuint, nuint, void>)vertexBufferOffset)(e, S.setVertexBufferOffset, offset, index);
        }

        public void SetTexture(nint e, bool fragment, nint texture, nuint index)
        {
            if (fragment) ((delegate* unmanaged[SuppressGCTransition]<nint, nint, nint, nuint, void>)fragmentTexture)(e, S.setFragmentTexture, texture, index);
            else ((delegate* unmanaged[SuppressGCTransition]<nint, nint, nint, nuint, void>)vertexTexture)(e, S.setVertexTexture, texture, index);
        }

        public void SetSampler(nint e, bool fragment, nint sampler, nuint index)
        {
            if (fragment) ((delegate* unmanaged[SuppressGCTransition]<nint, nint, nint, nuint, void>)fragmentSampler)(e, S.setFragmentSamplerState, sampler, index);
            else ((delegate* unmanaged[SuppressGCTransition]<nint, nint, nint, nuint, void>)vertexSampler)(e, S.setVertexSamplerState, sampler, index);
        }

        public void DrawIndexed(nint e, nint primitive, nuint count, nint indexBuffer, nuint indexOffset, nint baseVertex)
            => ((delegate* unmanaged[SuppressGCTransition]<nint, nint, nint, nuint, nint, nint, nuint, nuint, nint, nuint, void>)drawIndexed)(
                e, S.drawIndexedPrimitives, primitive, count, Mtl.IndexUInt32, indexBuffer, indexOffset, 1, baseVertex, 0);

        public void Draw(nint e, nint primitive, nuint start, nuint count)
            => ((delegate* unmanaged[SuppressGCTransition]<nint, nint, nint, nuint, nuint, void>)draw)(e, S.drawPrimitives, primitive, start, count);
    }
}
