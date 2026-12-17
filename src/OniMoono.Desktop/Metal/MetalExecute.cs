using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OniMoono.Desktop.Gl;
using OniMoono.Engine;
using OniMoono.Engine.Rendering;
using UnityEngine;
using static OniMoono.Desktop.Gl.GlConst;
using static OniMoono.Desktop.Metal.ObjC;

namespace OniMoono.Desktop.Metal
{
    /// The device thread's encoding. One command buffer per frame (more for a frame past
    /// MetalEncoderBudget's passes); within it, render passes and blit passes in the order the
    /// work was recorded. A render pass starts at the first draw
    /// after its target is set (or a clear asked for: a clear before the pass's first draw is
    /// its load action, one after its draws ends the pass and starts it again with clear load
    /// actions); every pass stores, and a pass started again loads, so a target drawn in parts
    /// (a blit in between, a readback, a flush) keeps what it holds.
    ///
    /// Viewport and scissor rectangles come from the bottom left (as OpenGL's); Metal's have their
    /// origin at the top left, so they are turned over in the back buffer and in a ScreenRows
    /// render texture (stored top row first) and kept in a render texture, rendered upside down
    /// with its rows in OpenGL's order (as the Direct3D 11 device's). Depth is reversed: cleared
    /// to 1 - the value asked for.
    internal sealed unsafe partial class MetalDevice
    {
        /// Vertex buffer slots: channel c at 30 - c (19 to 30), the constant inputs at 18, clear of
        /// the programs' constant buffers (0 to 5, macos-metal.md §2.2).
        const int ChannelSlotBase = 30, ConstantSlot = 18, ImmediateSlot = 30;

        nint commandBuffer, renderEncoder, blitEncoder;
        /// Committed command buffers not yet taken back, with their serial; Frame: the serial's own
        /// command buffer, not its uploads' (only its end frees what the serial's work reads).
        readonly Queue<(nint Buffer, long Serial, bool Frame)> inFlight = new();
        /// The command buffer being encoded (each new one the next number), and the last whose
        /// work is known to have finished, with every one before it (the queue runs in order).
        long encodingSerial, completedSerial;

        struct RetiredMeshBuffer
        {
            public long Serial;
            public MetalMesh Mesh;
            public nint Buffer;
            public long Size;
        }

        /// Mesh buffers replaced by an upload, each with the command buffer that may still read it:
        /// the mesh's spares once that one has finished (MetalMesh).
        readonly Queue<RetiredMeshBuffer> retiredMeshBuffers = new();

        void RetireMeshBuffer(MetalMesh m, nint buffer, long size)
            => retiredMeshBuffers.Enqueue(new RetiredMeshBuffer { Serial = encodingSerial, Mesh = m, Buffer = buffer, Size = size });

        /// Command buffers up to `serial` have finished: the mesh buffers they read are spares.
        void Completed(long serial)
        {
            if (serial > completedSerial) completedSerial = serial;
            staging.Completed(completedSerial);
            while (retiredMeshBuffers.Count > 0 && retiredMeshBuffers.Peek().Serial <= completedSerial)
            {
                var r = retiredMeshBuffers.Dequeue();
                if (r.Mesh.Released || !r.Mesh.AddSpare(r.Buffer, r.Size)) ObjC.Release(ref r.Buffer);
            }
        }

        /// The finished command buffers at the queue's head, taken back without waiting.
        void TakeFinished()
        {
            while (inFlight.Count > 0 && (nint)SendU(inFlight.Peek().Buffer, S.status) >= Mtl.StatusCompleted)
            {
                var (done, serial, frame) = inFlight.Dequeue();
                CheckCompleted(done);
                ObjC.Release(ref done);
                if (frame) Completed(serial);
            }
        }

        /// Frames in flight before the device thread waits for the oldest (Unity's two).
        const int MaxInFlight = 2;

        // The current target.
        BoundTarget lastTarget = new(null, null, 0, false, null);
        readonly nint[] colorTextures = new nint[8], resolveTextures = new nint[8];
        readonly int[] colorLevels = new int[8];
        readonly nint[] colorFormats = new nint[8];
        int colorCount, samples = 1;
        nint depthTexture, depthFormat;
        bool hasStencil;
        /// The target's textures (colors and depth, at most nine; a list, as each draw asks).
        readonly MetalTexture[] targetTextures = new MetalTexture[9];
        int targetCount;

        bool IsTarget(MetalTexture t)
        {
            for (int i = 0; i < targetCount; i++)
                if (targetTextures[i] == t) return true;
            return false;
        }

        void AddTarget(MetalTexture t)
        {
            if (!IsTarget(t)) targetTextures[targetCount++] = t;
        }

        void ClearTargets()
        {
            Array.Clear(targetTextures, 0, targetCount);
            targetCount = 0;
        }
        bool topFirst = true, flipped;
        int renderWidth = 1, renderHeight = 1;
        Rect viewport = new(0, 0, 1, 1);
        Rect? scissor;
        nint backDepth;
        int backDepthWidth, backDepthHeight;

        // A clear waiting for the target's next pass.
        bool clearColor, clearDepth;
        Color clearColorValue;
        float clearDepthValue;

        // What the open render encoder has (reset with each encoder).
        nint boundPipeline, boundDepthState;
        int boundStencilRef = -1;
        nint boundCull = -1, boundWinding = -1;
        readonly MetalBoundBytes boundBytes = new();
        readonly MetalEncoderCalls enc = new();
        // The open render encoder's viewport and scissor (each set again only when it changes).
        MTLViewport appliedViewport;
        MTLScissorRect appliedScissor;
        bool viewportSet, scissorSet;
        (float, float) boundBias = (float.NaN, float.NaN);
        readonly MetalBoundBuffers boundBuffers = new();
        readonly nint[][] boundTextures = [new nint[32], new nint[32]], boundSamplers = [new nint[32], new nint[32]];

        long draws, passes, blits, pipelinesMade;
        bool feedbackReported;
        readonly HashSet<string> fewerTargets = new(), pipelineFailures = new();

        // ----- Command buffers and encoders -----

        /// The next command buffer, or none when the queue gives none (MetalRefusals): encoding
        /// asks again (CommandBuffer) until one comes, and work recorded meanwhile is left out.
        void NewCommandBuffer()
        {
            Breadcrumbs.Device(DeviceCrumbs.MetalCommandBuffer);
            commandBuffer = Retain(Created(Send(queue, S.commandBuffer), MetalRefusals.CommandBuffer, false, () => "commandBuffer"));
            encodingSerial++;
        }

        /// The command buffer being encoded, asked for again when the queue gave none; 0 while it
        /// gives none.
        nint CommandBuffer()
        {
            if (commandBuffer == 0) NewCommandBuffer();
            return commandBuffer;
        }

        /// Passes in the command buffer being encoded, at most MetalEncoderBudget.Limit each.
        readonly MetalEncoderBudget encoderBudget = new(MetalEncoderBudget.DefaultLimit);
        bool budgetSplitLogged;

        /// The command buffer a new pass (render or blit encoder) goes into, with no encoder
        /// open: once the one being encoded holds the budget's passes it is committed, as a
        /// readback commits it, and the pass starts the next one (MetalEncoderBudget). 0 while the
        /// queue gives none.
        nint PassBuffer()
        {
            if (encoderBudget.Full && commandBuffer != 0)
            {
                Commit(wait: false);
                encoderBudget.Committed(full: true);
                if (!budgetSplitLogged)
                {
                    budgetSplitLogged = true;
                    EngineLog.Engine($"metal: a frame's command buffer reached {encoderBudget.Limit} passes; committed, its next passes go into another");
                }
            }
            var buffer = CommandBuffer();
            if (buffer != 0) encoderBudget.Started();
            return buffer;
        }

        /// Ends the open encoder, if any.
        void EndEncoder()
        {
            if (renderEncoder != 0) EndRenderPass();
            if (blitEncoder != 0)
            {
                Call(blitEncoder, S.endEncoding);
                blitEncoder = 0;
            }
        }

        /// Ends the open render pass (its depth counted as stored: PassTraffic).
        void EndRenderPass()
        {
            if (backDepthPass)
            {
                // Not kept past the frame, as Unity's player leaves its back buffer's depth
                // (DontCare at the frame's last pass): the next frame's first pass clears it or
                // loads what is undefined there too.
                nint store = endingFrame ? Mtl.StoreDontCare : Mtl.StoreStore;
                Call(renderEncoder, S.setDepthStoreAction, store);
                if (hasStencilPass) Call(renderEncoder, S.setStencilStoreAction, store);
                backDepthPass = false;
            }
            Call(renderEncoder, S.endEncoding);
            renderEncoder = 0;
            staleEncoder = false;
            traffic.Ended();
            if (MetalPassLog.On) passLog.Ended();
        }

        /// The open pass draws into the back buffer's depth, its store action left to its end;
        /// endingFrame: the frame's present ends it.
        bool backDepthPass, hasStencilPass, endingFrame;

        readonly MetalPassTraffic traffic = new();
        readonly MetalPassLog passLog = new();

        /// The open pass's attachments, for the pass log: size, samples, each color's
        /// MTLPixelFormat and bytes a texel, and the depth's, each cleared or loaded.
        string PassAttachments()
        {
            var b = new System.Text.StringBuilder();
            b.Append(System.Globalization.CultureInfo.InvariantCulture, $"{renderWidth}x{renderHeight}{(samples > 1 ? $" x{samples}" : "")}");
            for (int i = 0; i < colorCount; i++)
                if (colorTextures[i] != 0)
                    b.Append(System.Globalization.CultureInfo.InvariantCulture, $", color {colorFormats[i]} ({MetalFormats.TexelBytes(colorFormats[i])} B) {(clearColor ? "cleared" : "loaded")}");
            if (depthTexture != 0) b.Append(System.Globalization.CultureInfo.InvariantCulture, $", depth {depthFormat} {(clearDepth ? "cleared" : "loaded")}");
            return b.ToString();
        }

        /// The open blit encoder (the render pass ended first; a clear it waited with stays
        /// waiting, as a blit never writes the target).
        nint BlitEncoder()
        {
            if (blitEncoder != 0) return blitEncoder;
            if (renderEncoder != 0) EndRenderPass();
            var buffer = PassBuffer();
            if (buffer == 0) return 0;
            Breadcrumbs.Device(DeviceCrumbs.MetalBlitEncoder);
            blitEncoder = Send(buffer, S.blitCommandEncoder);
            blits++;
            return blitEncoder;
        }

        // The uploads' command buffer of the one being encoded (0 until an upload needs it), and
        // its blit encoder: committed just before it, so its blits run before any of its passes.
        nint uploadsBuffer, uploadsEncoder;
        long uploadBreaks;

        /// The blit encoder a texture's upload goes into, as VkDevice.ForUpdate chooses: the
        /// uploads' command buffer, ahead of every pass of the frame, while the command buffer
        /// being encoded has not used the texture (sampled it, drawn into it, read it back);
        /// else this point of the frame, which ends an open render pass (OpenGL's order: a draw
        /// recorded before the upload reads the old texels).
        nint UploadEncoder(MetalTexture t)
        {
            if (t.UsedIn == encodingSerial)
            {
                if (renderEncoder != 0) uploadBreaks++;
                return BlitEncoder();
            }
            if (uploadsEncoder != 0) return uploadsEncoder;
            if (uploadsBuffer == 0)
            {
                Breadcrumbs.Device(DeviceCrumbs.MetalCommandBuffer);
                uploadsBuffer = Retain(Created(Send(queue, S.commandBuffer), MetalRefusals.CommandBuffer, false, () => "commandBuffer, for uploads"));
                // None: the upload goes at this point of the frame.
                if (uploadsBuffer == 0) return BlitEncoder();
            }
            Breadcrumbs.Device(DeviceCrumbs.MetalBlitEncoder);
            uploadsEncoder = Send(uploadsBuffer, S.blitCommandEncoder);
            blits++;
            return uploadsEncoder;
        }

        /// Commits the uploads' command buffer, if any, ahead of the one being encoded.
        void CommitUploads(bool wait)
        {
            if (uploadsBuffer == 0) return;
            if (uploadsEncoder != 0) Call(uploadsEncoder, S.endEncoding);
            uploadsEncoder = 0;
            Breadcrumbs.Device(DeviceCrumbs.MetalUploadsCommit);
            Call(uploadsBuffer, S.commit);
            if (wait)
            {
                Breadcrumbs.Device(DeviceCrumbs.MetalWait);
                Call(uploadsBuffer, S.waitUntilCompleted);
                CheckCompleted(uploadsBuffer);
                ObjC.Release(ref uploadsBuffer);
            }
            else inFlight.Enqueue((uploadsBuffer, encodingSerial, false));
            uploadsBuffer = 0;
        }

        /// Commits the command buffer (the open encoder ended first; the uploads' command buffer
        /// before it) and makes the next; `wait`: until the GPU has run it. Otherwise command
        /// buffers of at most MaxInFlight serials stay unfinished: the oldest are waited for.
        void Commit(bool wait, bool next = true)
        {
            if (commandBuffer == 0)
            {
                // The queue gave none (MetalRefusals): nothing to commit; the uploads' buffer, if
                // any, goes, the wait is for those in flight, and the next is asked for.
                CommitUploads(wait);
                if (wait) WaitInFlight(encodingSerial);
                if (next) NewCommandBuffer();
                return;
            }
            EndEncoder();
            CommitUploads(wait);
            long started = presenting ? MetalTimings.Start() : 0;
            Breadcrumbs.Device(DeviceCrumbs.MetalCommit);
            Call(commandBuffer, S.commit);
            encoderBudget.Committed();
            MetalTimings.Add(ref MetalTimings.CommitCalls, started);
            long committed = encodingSerial;
            if (wait)
            {
                Breadcrumbs.Device(DeviceCrumbs.MetalWait);
                Call(commandBuffer, S.waitUntilCompleted);
                CheckCompleted(commandBuffer);
                ObjC.Release(ref commandBuffer);
            }
            else
            {
                inFlight.Enqueue((commandBuffer, committed, true));
                commandBuffer = 0;
                TakeFinished();
                while (inFlight.Count > 0 && inFlight.Peek().Serial <= committed - MaxInFlight)
                {
                    var (oldest, serial, frame) = inFlight.Dequeue();
                    long waited = presenting ? MetalTimings.Start() : 0;
                    Breadcrumbs.Device(DeviceCrumbs.MetalWait);
                    Call(oldest, S.waitUntilCompleted);
                    MetalTimings.Add(ref MetalTimings.InFlightWait, waited);
                    CheckCompleted(oldest);
                    ObjC.Release(ref oldest);
                    if (frame) Completed(serial);
                }
            }
            if (wait) WaitInFlight(committed);
            if (next) NewCommandBuffer();
        }

        /// Every command buffer in flight taken back (the queue runs in order: the last one
        /// waited for has finished them), up to `committed` done.
        void WaitInFlight(long committed)
        {
            while (inFlight.Count > 0)
            {
                var (c, _, _) = inFlight.Dequeue();
                if (inFlight.Count == 0)
                {
                    Breadcrumbs.Device(DeviceCrumbs.MetalWait);
                    Call(c, S.waitUntilCompleted);
                }
                CheckCompleted(c);
                ObjC.Release(ref c);
            }
            Completed(committed);
        }

        /// A command buffer that has finished: its GPU time (frame stats), and when it ended in an
        /// error, logged (once per message) and counted.
        void CheckCompleted(nint buffer)
        {
            if (PlayerLoop.FrameStats) MetalTimings.Gpu(SendDouble(buffer, S.GPUStartTime), SendDouble(buffer, S.GPUEndTime));
            if ((nint)SendU(buffer, S.status) != Mtl.StatusError) return;
            System.Threading.Interlocked.Increment(ref failedCommands);
            var e = Send(buffer, S.error);
            string error = Error(e);
            if (failuresLogged.Add("command buffer: " + error)) EngineLog.Engine($"metal: a command buffer failed: {error}");
            // MTLCommandBufferError: AccessRevoked (4) and DeviceRemoved (11) leave no device to
            // go on with; the game quits at its next Present.
            long code = e == 0 ? 0 : (long)Send(e, Sel("code"));
            if (code is 4 or 11) lost = $"a command buffer failed ({error}, MTLCommandBufferError {code})";
        }

        /// The render encoder of the current target, its pass started when it is not (with the
        /// waiting clear as its load actions).
        nint RenderEncoder()
        {
            if (renderEncoder != 0)
            {
                if (!staleEncoder) return renderEncoder;
                // Left open for another target (SetTargetNow): it ends here.
                EndRenderPass();
            }
            if (blitEncoder != 0)
            {
                Call(blitEncoder, S.endEncoding);
                blitEncoder = 0;
            }
            // A render texture whose storage Metal refused (MetalRefusals) has no pass: its draws
            // and clears are left out.
            bool attached = depthTexture != 0;
            for (int i = 0; i < colorCount; i++) attached |= colorTextures[i] != 0;
            if (!attached && colorCount > 0) return 0;
            var buffer = PassBuffer();
            if (buffer == 0) return 0;
            long started = MetalTimings.Start();
            var rpd = Send(Class("MTLRenderPassDescriptor"), S.renderPassDescriptor);
            var attachments = Send(rpd, S.colorAttachments);
            for (int i = 0; i < colorCount; i++)
            {
                if (colorTextures[i] == 0) continue;
                var a = Index(attachments, i);
                Call(a, S.setTexture, colorTextures[i]);
                Call(a, S.setLevel, colorLevels[i]);
                Call(a, S.setLoadAction, clearColor ? Mtl.LoadClear : Mtl.LoadLoad);
                if (clearColor) Mtl.SetClearColor(a, new MTLClearColor(clearColorValue.r, clearColorValue.g, clearColorValue.b, clearColorValue.a));
                if (resolveTextures[i] != 0)
                {
                    Call(a, S.setResolveTexture, resolveTextures[i]);
                    Call(a, S.setResolveLevel, colorLevels[i]);
                    Call(a, S.setStoreAction, Mtl.StoreStoreAndMultisampleResolve);
                }
                else Call(a, S.setStoreAction, Mtl.StoreStore);
            }
            if (depthTexture != 0) DepthAttachments(rpd, depthTexture, hasStencil, clearDepth, 1f - clearDepthValue);
            // The back buffer's depth: stored unless the frame ends with the pass (EndRenderPass).
            backDepthPass = MetalPassMerge.On && depthTexture != 0 && depthTexture == backDepth;
            hasStencilPass = hasStencil;
            if (backDepthPass)
            {
                Call(Send(rpd, S.depthAttachment), S.setStoreAction, Mtl.StoreUnknown);
                if (hasStencil) Call(Send(rpd, S.stencilAttachment), S.setStoreAction, Mtl.StoreUnknown);
            }
            long pixels = (long)renderWidth * renderHeight * Math.Max(1, samples);
            long colorBytes = 0, resolveBytes = 0;
            for (int i = 0; i < colorCount; i++)
            {
                if (colorTextures[i] == 0) continue;
                colorBytes += pixels * MetalFormats.TexelBytes(colorFormats[i]);
                if (resolveTextures[i] != 0) resolveBytes += (long)renderWidth * renderHeight * MetalFormats.TexelBytes(colorFormats[i]);
            }
            if (!attached)
            {
                Call(rpd, S.setRenderTargetWidth, renderWidth);
                Call(rpd, S.setRenderTargetHeight, renderHeight);
            }
            Breadcrumbs.Device(DeviceCrumbs.MetalRenderEncoder);
            renderEncoder = Created(Send(buffer, S.renderCommandEncoderWithDescriptor, rpd), MetalRefusals.RenderPass, false, () => $"renderCommandEncoderWithDescriptor, {lastTarget.Label}");
            if (renderEncoder == 0) return 0;
            traffic.Started(colorBytes, clearColor, resolveBytes, depthTexture, depthTexture == 0 ? 0 : pixels * MetalFormats.DepthBytes(depthFormat), clearDepth, samples > 1);
            if (MetalPassLog.On) passLog.Started(renderEncoder, lastTarget.Label, PassAttachments);
            clearColor = clearDepth = false;
            passes++;
            enc.For(renderEncoder);
            ForgetEncoderState();
            ApplyViewport();
            ApplyScissor();
            MetalTimings.Add(ref MetalTimings.Targets, started);
            return renderEncoder;
        }

        void ForgetEncoderState()
        {
            boundPipeline = boundDepthState = 0;
            boundStencilRef = -1;
            boundCull = boundWinding = -1;
            boundBias = (float.NaN, float.NaN);
            boundBuffers.Forget();
            foreach (var a in boundTextures) Array.Clear(a);
            foreach (var a in boundSamplers) Array.Clear(a);
            boundBytes.Forget();
            viewportSet = scissorSet = false;
        }

        /// A waiting clear is made (its pass started, so its load actions run).
        void FlushClear()
        {
            if (clearColor || clearDepth) RenderEncoder();
        }

        // ----- Targets -----

        void BackDepth(int w, int h)
        {
            if (backDepth != 0 && backDepthWidth == w && backDepthHeight == h) return;
            // A pass open on the old one (SetTargetNow keeps passes) ends first.
            EndEncoder();
            ObjC.Release(ref backDepth);
            // None (MetalRefusals): the back buffer is drawn without depth, and the next target
            // change asks again.
            backDepth = NewTexture(Mtl.Texture2D, Mtl.Depth32FloatStencil8, w, h, 1, 1, 1, 1, Mtl.UsageRenderTarget);
            if (backDepth == 0) return;
            backDepthWidth = w;
            backDepthHeight = h;
            traffic.Read(backDepth);
            // Cleared to the far plane, as a new surface is.
            EndEncoder();
            var rpd = Send(Class("MTLRenderPassDescriptor"), S.renderPassDescriptor);
            DepthAttachments(rpd, backDepth, true, clear: true, 0f);
            ClearPass(rpd, "the back buffer's depth clear");
        }

        void SetTarget(BoundTarget t)
        {
            long started = MetalTimings.Start();
            SetTargetNow(t);
            MetalTimings.Add(ref MetalTimings.Targets, started);
        }

        // The attachments of the open pass while the target is another (MetalPassMerge).
        readonly nint[] colorsBefore = new nint[8], resolvesBefore = new nint[8];
        readonly int[] levelsBefore = new int[8];
        int countBefore, samplesBefore, widthBefore, heightBefore;
        nint depthBefore;
        bool topFirstBefore;
        /// The open render encoder is not the current target's: a target was set after its draws
        /// and nothing has been drawn, cleared or encoded since. The next encoding ends it, unless
        /// the target set is its own again, which takes it back.
        bool staleEncoder;

        void SetTargetNow(BoundTarget t)
        {
            // The old target's waiting clear is made before it goes.
            FlushClear();
            if (!MetalPassMerge.On || renderEncoder == 0)
            {
                EndEncoder();
                SetAttachments(t);
                return;
            }
            // A pass stays open until something else is encoded (MetalPassMerge): a target set
            // and set back with nothing drawn between keeps one pass.
            if (!staleEncoder)
            {
                Array.Copy(colorTextures, colorsBefore, 8);
                Array.Copy(resolveTextures, resolvesBefore, 8);
                Array.Copy(colorLevels, levelsBefore, 8);
                (countBefore, samplesBefore, widthBefore, heightBefore, depthBefore, topFirstBefore) = (colorCount, samples, renderWidth, renderHeight, depthTexture, topFirst);
            }
            SetAttachments(t);
            if (renderEncoder == 0) return;
            bool same = MetalPassMerge.SameAttachments(countBefore, colorsBefore, resolvesBefore, levelsBefore, depthBefore, samplesBefore, widthBefore, heightBefore, topFirstBefore,
                colorCount, colorTextures, resolveTextures, colorLevels, depthTexture, samples, renderWidth, renderHeight, topFirst);
            if (same)
            {
                passesKept++;
                staleEncoder = false;
                ApplyViewport();
                ApplyScissor();
            }
            else staleEncoder = true;
        }

        long passesKept;

        /// The target's attachments, size and row order (the pass, if one is open, still the old
        /// target's until SetTargetNow ends it).
        void SetAttachments(BoundTarget t)
        {
            lastTarget = t;
            ClearTargets();
            Array.Clear(colorTextures);
            Array.Clear(resolveTextures);
            Array.Clear(colorLevels);
            Array.Clear(colorFormats);
            colorCount = 0;
            samples = 1;
            depthTexture = depthFormat = 0;
            hasStencil = false;
            int width = int.MaxValue, height = int.MaxValue;
            if (t.Colors == null)
            {
                var screen = drawingMapHud ? mapHudScreen : CurrentScreen;
                topFirst = true;
                colorTextures[0] = screen.Texture;
                colorFormats[0] = ScreenFormat;
                colorCount = 1;
                // A screen texture Metal refused (MetalRefusals) takes no draws: no pass.
                if (screen.Texture != 0) BackDepth(screen.Width, screen.Height);
                depthTexture = screen.Texture != 0 ? backDepth : 0;
                depthFormat = depthTexture != 0 ? Mtl.Depth32FloatStencil8 : 0;
                hasStencil = depthTexture != 0;
                (width, height) = (screen.Width, screen.Height);
            }
            else
            {
                topFirst = t.ScreenRows;
                var depthOf = t.Colors.Length == 1 && (t.Depth == null || t.Depth == t.Colors[0]) ? t.Colors[0]?.Mtl : t.Depth?.Mtl;
                bool depthOnly = t.Colors.Length == 1 && t.Colors[0]?.Mtl is { DepthOnly: true };
                if (!depthOnly)
                    for (int i = 0; i < t.Colors.Length && i < 8; i++)
                    {
                        var c = t.Colors[i]?.Mtl;
                        colorCount = i + 1;
                        if (c == null || c.Texture == 0 || c.DepthOnly) continue;
                        int level = c.Multisampled != 0 ? 0 : Math.Clamp(t.Level, 0, c.Levels - 1);
                        colorTextures[i] = c.Multisampled != 0 ? c.Multisampled : c.Texture;
                        resolveTextures[i] = c.Multisampled != 0 ? c.Texture : 0;
                        colorLevels[i] = level;
                        colorFormats[i] = c.Format;
                        samples = c.Samples;
                        AddTarget(c);
                        c.UsedIn = encodingSerial;
                        width = Math.Min(width, Math.Max(1, c.Width >> level));
                        height = Math.Min(height, Math.Max(1, c.Height >> level));
                    }
                // Every attachment of a pass has one size and sample count (as Direct3D's views):
                // a depth texture unlike the colors is left out, logged once.
                if (depthOf?.DepthTexture is { } dt && dt != 0)
                {
                    int depthSamples = depthOf.DepthOnly ? 1 : depthOf.Samples;
                    bool fits = width == int.MaxValue || (depthOf.Width == width && depthOf.Height == height && (colorCount == 0 || depthSamples == samples));
                    if (fits)
                    {
                        depthTexture = dt;
                        depthFormat = depthOf.DepthFormat;
                        hasStencil = depthOf.HasStencil;
                        AddTarget(depthOf);
                        depthOf.UsedIn = encodingSerial;
                        if (colorCount == 0 || colorTextures[0] == 0) samples = depthSamples;
                        width = Math.Min(width, depthOf.Width);
                        height = Math.Min(height, depthOf.Height);
                    }
                    else if (fewerTargets.Add($"depth {depthOf.Width}x{depthOf.Height}x{depthSamples} {width}x{height}x{samples}"))
                        EngineLog.Engine($"metal: a {depthOf.Width}x{depthOf.Height} depth texture ({depthSamples} samples) with {width}x{height} color targets ({samples} samples, level {t.Level}): drawn without depth");
                }
            }
            if (width == int.MaxValue) (width, height) = (1, 1);
            renderWidth = width;
            renderHeight = height;
            flipped = !topFirst;
            clearColor = clearDepth = false;
        }

        /// A texture whose storage goes is no longer the target's; true when it was.
        bool Unbind(MetalTexture t)
        {
            // The open pass, if any, may be of it (staleEncoder).
            if (staleEncoder) EndEncoder();
            if (!IsTarget(t)) return false;
            FlushClear();
            EndEncoder();
            Array.Clear(colorTextures);
            Array.Clear(resolveTextures);
            colorCount = 0;
            depthTexture = 0;
            ClearTargets();
            return true;
        }

        void SetViewportNow(Rect pixels)
        {
            viewport = pixels;
            if (renderEncoder != 0 && !staleEncoder) ApplyViewport();
        }

        /// The viewport (from the bottom left): the same rectangle in a render texture, turned over
        /// in the back buffer. Depth 0..1.
        void ApplyViewport()
        {
            int h = Math.Max(1, (int)viewport.height);
            var v = new MTLViewport
            {
                OriginX = (int)viewport.x, OriginY = topFirst ? renderHeight - (int)viewport.y - h : (int)viewport.y,
                Width = Math.Max(1, (int)viewport.width), Height = h, ZNear = 0, ZFar = 1,
            };
            if (viewportSet && v.OriginX == appliedViewport.OriginX && v.OriginY == appliedViewport.OriginY && v.Width == appliedViewport.Width && v.Height == appliedViewport.Height) return;
            enc.SetViewport(renderEncoder, v);
            appliedViewport = v;
            viewportSet = true;
        }

        bool ViewportEmpty => (int)viewport.width <= 0 || (int)viewport.height <= 0;

        void SetScissorNow(Rect? pixels)
        {
            scissor = pixels;
            if (renderEncoder != 0 && !staleEncoder) ApplyScissor();
        }

        /// The scissor (the whole target when there is none: Metal's test cannot be turned off).
        void ApplyScissor()
        {
            int x0 = 0, y0 = 0, x1 = renderWidth, y1 = renderHeight;
            if (scissor is { } s)
            {
                x0 = Math.Clamp((int)s.x, 0, renderWidth);
                y0 = Math.Clamp((int)s.y, 0, renderHeight);
                x1 = Math.Clamp((int)s.x + Math.Max(0, (int)s.width), 0, renderWidth);
                y1 = Math.Clamp((int)s.y + Math.Max(0, (int)s.height), 0, renderHeight);
                if (topFirst) (y0, y1) = (renderHeight - y1, renderHeight - y0);
            }
            var rect = new MTLScissorRect { X = (nuint)x0, Y = (nuint)y0, Width = (nuint)Math.Max(0, x1 - x0), Height = (nuint)Math.Max(0, y1 - y0) };
            if (scissorSet && rect.X == appliedScissor.X && rect.Y == appliedScissor.Y && rect.Width == appliedScissor.Width && rect.Height == appliedScissor.Height) return;
            enc.SetScissor(renderEncoder, rect);
            appliedScissor = rect;
            scissorSet = true;
        }

        bool ScissorEmpty => scissor is { } s && ((int)s.width <= 0 || (int)s.height <= 0);

        /// Clears fill the whole target, whatever the scissor (as GlDevice.Clear): the target's
        /// next pass clears as it loads, a pass already open is ended first.
        void ClearNow(bool color, bool depth, Color background, float depthValue)
        {
            if (lost != null) return;
            if (staleEncoder) EndEncoder();
            if (renderEncoder != 0)
            {
                // Depth alone, into the open pass (MetalPassMerge).
                if (MetalPassMerge.On && MetalPassMerge.ClearByDraw(color, depth, colorCount, depthTexture, depthFormat) && DrawDepthClear(depthValue))
                {
                    MarkDrawn();
                    return;
                }
                traffic.EndedByClear();
                EndRenderPass();
            }
            if (color && colorCount > 0)
            {
                clearColor = true;
                clearColorValue = background;
            }
            if (depth && depthTexture != 0)
            {
                clearDepth = true;
                clearDepthValue = depthValue;
            }
            MarkDrawn();
        }

        void MarkDrawn()
        {
            for (int i = 0; i < targetCount; i++) targetTextures[i].Dirty = true;
            if (lastTarget.Colors == null) (drawingMapHud ? mapHudScreen : CurrentScreen).Drew();
        }

        // ----- Draws -----

        void RunDraw(ProgramInputs r)
        {
            long started = MetalTimings.Start();
            DrawNow(r);
            MetalTimings.Add(ref MetalTimings.Draws, started);
        }

        void DrawNow(ProgramInputs r)
        {
            var mesh = r.Mesh?.Mtl;
            if (lost != null || r.Program.Mtl is not { } program || program.Refused != null || mesh == null || mesh.Buffer == 0 || r.SubMesh.Count <= 0 || ViewportEmpty || ScissorEmpty) return;
            var textures = Textures(r, program);
            // A draw whose pipeline, depth-stencil state, render pass or constants Metal refuses
            // is left out (MetalRefusals).
            var pipeline = Pipeline(program, Vulkan.VkPipelines.LayoutKey(r.Layout), r.Layout, r.State);
            if (pipeline == 0) return;
            var depth = DepthState(r.State, depthTexture != 0, hasStencil);
            if (depth == 0) return;
            var encoder = RenderEncoder();
            if (encoder == 0 || !Bind(encoder, r, program, pipeline, depth, textures)) return;
            for (int i = 0; i < program.Inputs.Length; i++)
            {
                var input = program.Inputs[i];
                int c = input.Channel;
                if (c >= 0 && !input.Integer && r.Layout.Components[c] != 0)
                {
                    if (mesh.ChannelOffsets[c] < 0)
                    {
                        CommandFailed(new InvalidOperationException($"metal: a mesh layout names channel {(Channel)c}, which its upload did not write"));
                        return;
                    }
                    VertexBuffer(encoder, mesh.Buffer, mesh.ChannelOffsets[c], ChannelSlotBase - c);
                }
                else VertexBuffer(encoder, constants, 0, ConstantSlot);
            }
            enc.DrawIndexed(encoder, Primitive(r.SubMesh.Mode), (nuint)r.SubMesh.Count, mesh.Buffer, (nuint)(mesh.IndexOffset + (long)r.SubMesh.Offset * 4), r.SubMesh.BaseVertex);
            draws++;
            if (MetalPassLog.On) passLog.Draw(program.Name, r.SubMesh.Count);
            Drew(program);
        }

        void ExecuteImmediate(ProgramInputs recorded, ImmediatePrimitive primitive, float[] data, int at, bool compact, int count, int[] indices)
        {
            long started = MetalTimings.Start();
            ExecuteImmediateNow(recorded, primitive, data, at, compact, count, indices);
            MetalTimings.Add(ref MetalTimings.Draws, started);
            MetalTimings.Add(ref MetalTimings.Immediate, started);
        }

        void ExecuteImmediateNow(ProgramInputs recorded, ImmediatePrimitive primitive, float[] data, int at, bool compact, int count, int[] indices)
        {
            if (lost != null || recorded.Program.Mtl is not { } program || program.Refused != null || ViewportEmpty || ScissorEmpty) return;
            var textures = Textures(recorded, program);
            var pipeline = Pipeline(program, Vulkan.VkPipelines.ImmediateLayout, null, recorded.State);
            if (pipeline == 0) return;
            var depth = DepthState(recorded.State, depthTexture != 0, hasStencil);
            if (depth == 0) return;
            var encoder = RenderEncoder();
            if (encoder == 0) return;
            // The vertices and indices staged before anything is bound: without either
            // (MetalRefusals) the draw is left out.
            int floats = count * ImmediateVertex.Floats;
            var (vertices, vertexOffset, vertexBytes, ownVertices) = staging.Take((long)floats * 4, encodingSerial);
            if (vertices == 0) return;
            var ib = indices != null ? MemoryMarshal.AsBytes(indices.AsSpan()) : default;
            var (indexBuffer, indexOffset, indexBytes, ownIndices) = indices != null ? staging.Take(ib.Length, encodingSerial) : default;
            if ((indices != null && indexBuffer == 0) || !Bind(encoder, recorded, program, pipeline, depth, textures))
            {
                if (ownVertices) ObjC.Release(ref vertices);
                if (ownIndices) ObjC.Release(ref indexBuffer);
                return;
            }
            ImmediateVertex.CopyFull(data.AsSpan(at), compact, count, new Span<float>((void*)vertexBytes, floats));
            VertexBuffer(encoder, vertices, vertexOffset, ImmediateSlot);
            VertexBuffer(encoder, constants, 0, ConstantSlot);
            if (indices != null)
            {
                ib.CopyTo(new Span<byte>((byte*)indexBytes, ib.Length));
                enc.DrawIndexed(encoder, Mtl.PrimitiveTriangle, (nuint)indices.Length, indexBuffer, (nuint)indexOffset, 0);
                if (ownIndices) ObjC.Release(ref indexBuffer);
            }
            else
            {
                var type = primitive switch
                {
                    ImmediatePrimitive.Lines => Mtl.PrimitiveLine,
                    ImmediatePrimitive.LineStrip => Mtl.PrimitiveLineStrip,
                    ImmediatePrimitive.TriangleStrip => Mtl.PrimitiveTriangleStrip,
                    _ => Mtl.PrimitiveTriangle,
                };
                enc.Draw(encoder, type, 0, (nuint)count);
            }
            // The encoder keeps the buffer while its command buffer runs.
            boundBuffers.Forget(0, ImmediateSlot);
            if (ownVertices) ObjC.Release(ref vertices);
            draws++;
            if (MetalPassLog.On) passLog.Draw(program.Name, indices?.Length ?? count);
            Drew(program);
        }

        void Drew(MetalShaders program)
        {
            if (!program.Drawn)
            {
                program.Drawn = true;
                if (LogCoverage) EngineLog.Engine($"metal coverage: {program.Coverage}");
            }
            MarkDrawn();
        }

        /// Each program's first draw logged (ONI_METAL_COVERAGE=1).
        static readonly bool LogCoverage = Environment.GetEnvironmentVariable("ONI_METAL_COVERAGE") == "1";

        void VertexBuffer(nint encoder, nint buffer, long offset, int slot) => StageBuffer(encoder, 0, buffer, offset, slot);

        /// A buffer at a stage's slot (MetalBoundBuffers: nothing, its offset, or the buffer).
        void StageBuffer(nint encoder, int stage, nint buffer, long offset, int slot)
        {
            switch (boundBuffers.Bind(stage, slot, buffer, offset))
            {
                case BufferBind.Offset:
                    enc.SetBufferOffset(encoder, stage == 1, (nuint)offset, (nuint)slot);
                    break;
                case BufferBind.Buffer:
                    enc.SetBuffer(encoder, stage == 1, buffer, (nuint)offset, (nuint)slot);
                    break;
            }
        }

        static nint Primitive(uint mode) => mode switch
        {
            Lines => Mtl.PrimitiveLine,
            LineStrip => Mtl.PrimitiveLineStrip,
            Points => Mtl.PrimitivePoint,
            TriangleStrip => Mtl.PrimitiveTriangleStrip,
            _ => Mtl.PrimitiveTriangle,
        };

        MetalTexture[] textureScratch;

        /// The textures the draw samples, render textures made ready first (before the pass is
        /// open: a mip rebuild is a blit).
        MetalTexture[] Textures(ProgramInputs r, MetalShaders program)
        {
            int n = r.Program.Samplers.Count;
            var list = textureScratch is { } s && s.Length >= n ? s : textureScratch = new MetalTexture[Math.Max(16, n)];
            for (int i = 0; i < n; i++) list[i] = SampledTexture(r, i);
            return list;
        }

        /// The texture a sampler reads: the unbound default for one with no storage, or one of the
        /// current target (a feedback loop, undefined on OpenGL; as the Direct3D 11 device).
        MetalTexture SampledTexture(ProgramInputs r, int index)
        {
            var sampled = r.Textures[index];
            var t = sampled.Texture?.Mtl;
            if (t != null && t.Texture != 0 && IsTarget(t))
            {
                if (!feedbackReported)
                {
                    feedbackReported = true;
                    EngineLog.Engine("metal: a draw samples the texture it renders into; it reads no texture there (undefined on OpenGL)");
                }
                t = null;
            }
            if (t == null || t.Texture == 0) return DefaultTexture(DefaultTextures.Unbound, r.Program.Samplers[index].Target).Mtl;
            if (sampled.RenderTexture) PrepareForSampling(t, sampled.AutoGenerateMips);
            if (t.DepthOnly) traffic.Read(t.Texture);
            t.UsedIn = encodingSerial;
            return t;
        }

        /// The pipeline, the fixed-function state, constant buffers, textures and samplers of a draw.
        /// A constant block whose bytes differ from its slot's goes into the frame's staging (each
        /// at its own offset, which the command buffer keeps until it has run) and is bound by
        /// offset: one shared buffer for the frame's blocks in place of setVertexBytes and
        /// setFragmentBytes, whose copies cost most of a draw's encoding (macos-metal.md §15).
        /// False when Metal gave no buffer for a constant block (MetalRefusals): the draw is left
        /// out, and the encoder's blocks are set again at the next.
        bool Bind(nint encoder, ProgramInputs r, MetalShaders program, nint pipeline, nint depth, MetalTexture[] textures)
        {
            if (program.Targets > colorCount && (!ReferenceEquals(program.FewerTargetsAt, lastTarget) || program.FewerTargetsCount != colorCount))
            {
                // Once per target the program draws into with fewer: the message's text is made
                // only then, not with each draw.
                program.FewerTargetsAt = lastTarget;
                program.FewerTargetsCount = colorCount;
                if (fewerTargets.Add($"{program.Name} {colorCount} {lastTarget.Label}"))
                    EngineLog.Engine($"metal: shader '{program.Name}' writes {program.Targets} render targets into {colorCount} ({lastTarget.Label})");
            }
            if (boundPipeline != pipeline)
            {
                enc.SetPipeline(encoder, pipeline);
                boundPipeline = pipeline;
            }
            var s = r.State;
            traffic.Draw(depthTexture != 0 && (s.ZTest != 0 && (s.ZTest != 8 || s.ZWrite != 0) || hasStencil && (s.FComp != 0 || s.BComp != 0)));
            if (boundDepthState != depth)
            {
                enc.SetDepthStencil(encoder, depth);
                boundDepthState = depth;
            }
            if (boundStencilRef != s.StencilRef)
            {
                enc.SetStencilRef(encoder, (uint)s.StencilRef);
                boundStencilRef = s.StencilRef;
            }
            nint cull = s.Cull == 1 ? Mtl.CullFront : s.Cull == 2 ? Mtl.CullBack : Mtl.CullNone;
            if (boundCull != cull)
            {
                enc.SetCull(encoder, cull);
                boundCull = cull;
            }
            // Counter-clockwise is front into a render texture (rendered upside down, which turns
            // the winding over), clockwise into the back buffer: Direct3D 11's FrontCounterClockwise.
            nint winding = flipped ? Mtl.WindingCounterClockwise : Mtl.WindingClockwise;
            if (boundWinding != winding)
            {
                enc.SetWinding(encoder, winding);
                boundWinding = winding;
            }
            var bias = (-MathF.Truncate(s.OffsetUnits), -s.OffsetFactor);
            if (boundBias != bias)
            {
                enc.SetDepthBias(encoder, bias.Item1, bias.Item2, 0f);
                boundBias = bias;
            }
            var sizes = r.Program.BlockSizes;
            int blocks = sizes.Length;
            var starts = stackalloc int[Math.Max(1, blocks)];
            for (int b = 0, at = r.BlocksOffset; b < blocks; b++)
            {
                starts[b] = at;
                at += Math.Max(sizes[b], 16);
            }
            fixed (byte* bytes = r.Blocks)
                for (int st = 0; st < 2; st++)
                {
                    var stage = program.Stages[st];
                    bool fragment = st == 1;
                    foreach (var (slot, block, size) in stage.Buffers)
                    {
                        var from = bytes + starts[block];
                        if (!boundBytes.Changed(st, slot, new ReadOnlySpan<byte>(from, size))) continue;
                        var (buffer, offset, into, own) = staging.Take(size, encodingSerial);
                        if (buffer == 0)
                        {
                            boundBytes.Forget();
                            return false;
                        }
                        Buffer.MemoryCopy(from, (void*)into, size, size);
                        StageBuffer(encoder, st, buffer, offset, slot);
                        if (own)
                        {
                            // Only past a quarter of a chunk (no Unity block is): the encoder keeps it.
                            boundBuffers.Forget(st, slot);
                            ObjC.Release(ref buffer);
                        }
                    }
                    foreach (var (slot, index) in stage.Textures)
                    {
                        var tex = textures[index].Texture;
                        if (slot < 32 && boundTextures[st][slot] == tex) continue;
                        enc.SetTexture(encoder, fragment, tex, (nuint)slot);
                        if (slot < 32) boundTextures[st][slot] = tex;
                    }
                    foreach (var (slot, index) in stage.Samplers)
                    {
                        var sampler = textures[index].Sampler != 0 ? textures[index].Sampler : defaultSampler;
                        if (slot < 32 && boundSamplers[st][slot] == sampler) continue;
                        enc.SetSampler(encoder, fragment, sampler, (nuint)slot);
                        if (slot < 32) boundSamplers[st][slot] = sampler;
                    }
                }
            return true;
        }

        // ----- Pipelines and depth-stencil states -----

        /// The program's pipeline for the current target and the draw's blend state (made on
        /// first use and kept; 0 when Metal refuses it with a reason, logged once and kept, or
        /// gives none without one, MetalRefusals: asked again at the next draw).
        nint Pipeline(MetalShaders program, long layoutKey, MeshLayout layout, in ResolvedState s)
        {
            ulong colors = 0;
            for (int i = 0; i < colorCount; i++) colors |= (ulong)(colorFormats[i] & 0xFF) << (8 * i);
            var key = new MetalPipelineKey(layoutKey, colors, (int)depthFormat, hasStencil ? (int)depthFormat : 0, samples, s.Src, s.Dst, s.SrcA, s.DstA, s.Op, s.OpA, s.Mask, s.AlphaToMask);
            if (drawingMapHud && lastTarget.Colors == null)
            {
                if (key.Dst == 10) key = key with { SrcA = 1, DstA = 10, OpA = 0, Mask = key.Mask | 1 };
                else if (key.Dst == 1) key = key with { SrcA = 0, DstA = 1, OpA = 0, Mask = key.Mask | 1 };
            }
            // Most draws repeat the pipeline of the draw before (as VkPipelines.Get).
            if (lastPipelineProgram == program && lastPipelineKey.Equals(key)) return lastPipelineMade;
            if (!program.Pipelines.TryGetValue(key, out var known))
            {
                known = NewPipeline(program, key, layout);
                if (known == 0 && !program.Pipelines.ContainsKey(key)) return 0;
            }
            (lastPipelineProgram, lastPipelineKey, lastPipelineMade) = (program, key, known);
            return known;
        }

        MetalShaders lastPipelineProgram;
        MetalPipelineKey lastPipelineKey;
        nint lastPipelineMade;

        nint NewPipeline(MetalShaders program, in MetalPipelineKey key, MeshLayout layout)
        {
            long started = MetalTimings.Start(), began = System.Diagnostics.Stopwatch.GetTimestamp();
            var made = MakePipeline(program, key, layout, colorFormats, colorCount, out string error);
            MetalTimings.Add(ref MetalTimings.Pipelines, started);
            MetalTimings.PipelineTicksTotal += System.Diagnostics.Stopwatch.GetTimestamp() - began;
            if (error == null)
            {
                made = Created(made, MetalRefusals.Pipeline, true, () => $"newRenderPipelineStateWithDescriptor, shader '{program.Name}' into {lastTarget.Label}");
                if (made == 0) return 0;
            }
            if (made == 0 && pipelineFailures.Add($"{program.Name}\n{error}"))
                EngineLog.Engine($"metal: shader '{program.Name}' ({program.Coverage}): no pipeline for its draws into {lastTarget.Label}: {MetalPrograms.FirstLines(error)}");
            program.Pipelines[key] = made;
            if (made != 0) pipelinesMade++;
            return made;
        }

        /// A render pipeline (+1; 0 with the reason when Metal refuses it, 0 and no reason when
        /// it gives none without one).
        internal nint MakePipeline(MetalShaders program, MetalPipelineKey key, MeshLayout layout, nint[] formats, int count, out string error)
        {
            error = null;
            using var pool = Pool();
            var pd = New("MTLRenderPipelineDescriptor");
            try
            {
                Call(pd, S.setVertexFunction, program.Vertex);
                Call(pd, S.setFragmentFunction, program.Fragment);
                Call(pd, S.setVertexDescriptor, VertexDescriptor(program, key.Layout, layout));
                var attachments = Send(pd, S.colorAttachments);
                bool blend = !(key.Src == 1 && key.Dst == 0 && key.SrcA == 1 && key.DstA == 0 && key.Op == 0 && key.OpA == 0);
                for (int i = 0; i < count; i++)
                {
                    if (formats[i] == 0) continue;
                    var a = Index(attachments, i);
                    Call(a, S.setPixelFormat, formats[i]);
                    Call(a, S.setWriteMask, key.Mask & 15);
                    bool integer = formats[i] is Mtl.RGBA32Uint or Mtl.RGBA32Sint;
                    if (!blend || integer) continue;
                    CallBool(a, S.setBlendingEnabled, true);
                    Call(a, S.setSourceRGBBlendFactor, Factor(key.Src));
                    Call(a, S.setDestinationRGBBlendFactor, Factor(key.Dst));
                    Call(a, S.setRgbBlendOperation, Op(key.Op));
                    Call(a, S.setSourceAlphaBlendFactor, AlphaFactor(key.SrcA));
                    Call(a, S.setDestinationAlphaBlendFactor, AlphaFactor(key.DstA));
                    Call(a, S.setAlphaBlendOperation, Op(key.OpA));
                }
                if (key.Depth != 0) Call(pd, S.setDepthAttachmentPixelFormat, key.Depth);
                if (key.Stencil != 0) Call(pd, S.setStencilAttachmentPixelFormat, key.Stencil);
                Call(pd, S.setRasterSampleCount, Math.Max(1, key.Samples));
                if (key.AlphaToMask != 0) CallBool(pd, S.setAlphaToCoverageEnabled, true);
                if (program.Layered) Call(pd, S.setInputPrimitiveTopology, Mtl.TopologyTriangle);
                nint err = 0;
                var state = Send(Device, S.newRenderPipelineStateWithDescriptor, pd, (nint)(&err));
                if (state == 0 && err != 0) error = Error(err);
                return state;
            }
            finally
            {
                ObjC.Release(ref pd);
            }
        }

        /// The vertex descriptor: each attribute the program declares from its channel's buffer
        /// slot (30 - channel) in the mesh's format (as the Direct3D 11 device's ChannelFormat:
        /// byte colors as UChar4Normalized, floats by their count, UVs stored as Vector4 16 bytes
        /// apart), or, when the mesh lacks the channel (or the input is an integer), from the
        /// constants buffer at slot 18, stepped never: white color, position (0, 0, 0, 1), zero
        /// normal, tangent and texture coordinates, (0, 0, 0, 1) for inputs of no channel (as
        /// integers for an integer input). GL.Begin's interleaved vertices are slot 30's.
        static nint VertexDescriptor(MetalShaders program, long layoutKey, MeshLayout layout)
        {
            var vd = Send(Class("MTLVertexDescriptor"), S.vertexDescriptor);
            var attributes = Send(vd, S.attributes);
            var layouts = Send(vd, S.layouts);
            bool immediate = layoutKey == Vulkan.VkPipelines.ImmediateLayout;
            bool constantUsed = false;
            foreach (var input in program.Inputs)
            {
                var a = Index(attributes, input.Attribute);
                int c = input.Channel;
                bool fed = !input.Integer && c >= 0 && (immediate ? c != (int)Channel.Normal && c != (int)Channel.Tangent : layout.Components[c] != 0);
                if (fed && immediate)
                {
                    Call(a, S.setFormat, c == (int)Channel.Position ? Mtl.VertexFloat3 : Mtl.VertexFloat4);
                    Call(a, S.setOffset, c == (int)Channel.Position ? 0 : c == (int)Channel.Color ? 12 : 28 + (c - (int)Channel.Uv0) * 16);
                    Call(a, S.setBufferIndex, ImmediateSlot);
                    Call(Index(layouts, ImmediateSlot), S.setStride, Vulkan.VkPipelines.ImmediateStride);
                }
                else if (fed)
                {
                    var (format, stride) = ChannelFormat(layout, c);
                    Call(a, S.setFormat, format);
                    Call(a, S.setOffset, 0);
                    Call(a, S.setBufferIndex, ChannelSlotBase - c);
                    Call(Index(layouts, ChannelSlotBase - c), S.setStride, stride);
                }
                else
                {
                    Call(a, S.setFormat, input.Integer ? Mtl.VertexInt4 : Mtl.VertexFloat4);
                    Call(a, S.setOffset, ConstantOffset(c, input.Integer));
                    Call(a, S.setBufferIndex, ConstantSlot);
                    constantUsed = true;
                }
            }
            if (constantUsed)
            {
                var l = Index(layouts, ConstantSlot);
                Call(l, S.setStepFunction, Mtl.StepConstant);
                Call(l, S.setStepRate, 0);
                Call(l, S.setStride, 16);
            }
            return vd;
        }

        static (nint Format, int Stride) ChannelFormat(MeshLayout layout, int c)
        {
            if (c == (int)Channel.Color && layout.ByteColors) return (Mtl.VertexUChar4Normalized, 4);
            int components = layout.Components[c], size = Math.Abs(components);
            var format = size switch { 1 => Mtl.VertexFloat, 2 => Mtl.VertexFloat2, 3 => Mtl.VertexFloat3, _ => Mtl.VertexFloat4 };
            return (format, components < 0 ? 16 : size * 4);
        }

        static int ConstantOffset(int channel, bool integer)
            => integer ? (channel < 0 ? 48 : 0)
            : channel switch
            {
                (int)Channel.Color => 16,
                (int)Channel.Position => 32,
                < 0 => 32,
                _ => 0,
            };

        /// Unity BlendMode → MTLBlendFactor.
        static nint Factor(int m) => m switch
        {
            0 => Mtl.BlendZero,
            1 => Mtl.BlendOne,
            2 => Mtl.BlendDestinationColor,
            3 => Mtl.BlendSourceColor,
            4 => Mtl.BlendOneMinusDestinationColor,
            5 => Mtl.BlendSourceAlpha,
            6 => Mtl.BlendOneMinusSourceColor,
            7 => Mtl.BlendDestinationAlpha,
            8 => Mtl.BlendOneMinusDestinationAlpha,
            9 => Mtl.BlendSourceAlphaSaturated,
            10 => Mtl.BlendOneMinusSourceAlpha,
            _ => Mtl.BlendOne,
        };

        /// Color factors in the alpha slots as their alpha forms (as the Direct3D 11 device's).
        static nint AlphaFactor(int m) => Factor(m) switch
        {
            Mtl.BlendSourceColor => Mtl.BlendSourceAlpha,
            Mtl.BlendOneMinusSourceColor => Mtl.BlendOneMinusSourceAlpha,
            Mtl.BlendDestinationColor => Mtl.BlendDestinationAlpha,
            Mtl.BlendOneMinusDestinationColor => Mtl.BlendOneMinusDestinationAlpha,
            var f => f,
        };

        /// Unity BlendOp (0 Add, 1 Subtract, 2 ReverseSubtract, 3 Min, 4 Max) is Metal's order;
        /// the logical and advanced ops as Add.
        static nint Op(int op) => op is >= 0 and <= 4 ? op : Mtl.BlendOpAdd;

        readonly record struct DepthKey(int ZTest, int ZWrite, int ReadMask, int WriteMask, int FComp, int FPass, int FFail, int FZFail,
            int BComp, int BPass, int BFail, int BZFail, bool Depth, bool Stencil);

        readonly Dictionary<DepthKey, nint> depthStates = new();

        /// The depth-stencil state, as the Direct3D 11 device's: the comparison reversed, no test
        /// without a depth texture or with ZTest Disabled, ZWrite as the write; stencil when a
        /// face's comparison is set and the texture has stencil.
        nint DepthState(in ResolvedState s, bool depth, bool stencil)
        {
            var key = new DepthKey(s.ZTest, s.ZWrite, s.ReadMask, s.WriteMask, s.FComp, s.FPass, s.FFail, s.FZFail, s.BComp, s.BPass, s.BFail, s.BZFail, depth, stencil);
            if (lastDepthState != 0 && lastDepthKey.Equals(key)) return lastDepthState;
            if (!depthStates.TryGetValue(key, out var known)) known = NewDepthState(key, s, depth, stencil);
            // None (MetalRefusals): the draw is left out, and the next asks again.
            if (known == 0) return 0;
            (lastDepthKey, lastDepthState) = (key, known);
            return known;
        }

        DepthKey lastDepthKey;
        nint lastDepthState;

        nint NewDepthState(in DepthKey key, in ResolvedState s, bool depth, bool stencil)
        {
            var d = New("MTLDepthStencilDescriptor");
            nint front = 0, back = 0;
            try
            {
                bool test = depth && s.ZTest != 0;
                Call(d, S.setDepthCompareFunction, test ? Compare(Vulkan.VkPipelines.Reversed(s.ZTest)) : Mtl.CompareAlways);
                CallBool(d, S.setDepthWriteEnabled, test && s.ZWrite != 0);
                if (stencil && (s.FComp != 0 || s.BComp != 0))
                {
                    front = Face(s.FComp, s.FPass, s.FFail, s.FZFail, s.ReadMask, s.WriteMask);
                    back = Face(s.BComp, s.BPass, s.BFail, s.BZFail, s.ReadMask, s.WriteMask);
                    Call(d, S.setFrontFaceStencil, front);
                    Call(d, S.setBackFaceStencil, back);
                }
                var state = Created(Send(Device, S.newDepthStencilStateWithDescriptor, d), MetalRefusals.DepthStencil, true, () => "newDepthStencilStateWithDescriptor");
                if (state != 0) depthStates[key] = state;
                return state;
            }
            finally
            {
                ObjC.Release(ref front);
                ObjC.Release(ref back);
                ObjC.Release(ref d);
            }
        }

        static nint Face(int comp, int pass, int fail, int zFail, int readMask, int writeMask)
        {
            var f = New("MTLStencilDescriptor");
            Call(f, S.setStencilCompareFunction, Compare(comp == 0 ? 8 : comp));
            Call(f, S.setDepthStencilPassOperation, StencilOp(pass));
            Call(f, S.setStencilFailureOperation, StencilOp(fail));
            Call(f, S.setDepthFailureOperation, StencilOp(zFail));
            Call(f, S.setReadMask, readMask & 0xFF);
            Call(f, S.setWriteMask, writeMask & 0xFF);
            return f;
        }

        /// Unity CompareFunction (1 Never … 8 Always) is Metal's numbering plus one; others Always.
        static nint Compare(int c) => c is >= 1 and <= 8 ? c - 1 : Mtl.CompareAlways;

        /// Unity StencilOp (0 Keep … 7 DecrementWrap) is Metal's order.
        static nint StencilOp(int op) => op is >= 0 and <= 7 ? op : Mtl.StencilKeep;

        // ----- Read-back -----

        /// Pixels of a render texture (or the back buffer) as OpenGL's ReadPixels(RGBA, FLOAT)
        /// gives them, rows from the bottom; texels outside the image read 0. A texture's first row
        /// is its top: the back buffer and a ScreenRows render texture are read turned over; a
        /// render texture rendered upside down holds OpenGL's rows as stored. The rectangle is
        /// blitted into a shared buffer, and the command buffer committed and waited for.
        float[] ReadNow(DeviceTexture device, bool autoMips, bool screenRows, int x, int y, int w, int h)
        {
            long started = MetalTimings.Start();
            Breadcrumbs.Device(DeviceCrumbs.MetalReadback);
            try
            {
                return ReadNowTimed(device, autoMips, screenRows, x, y, w, h);
            }
            finally
            {
                MetalTimings.Add(ref MetalTimings.Readbacks, started);
            }
        }

        float[] ReadNowTimed(DeviceTexture device, bool autoMips, bool screenRows, int x, int y, int w, int h)
        {
            var read = new float[w * h * 4];
            if (lost != null) return read;
            nint source, format;
            int width, height;
            bool turned;
            if (device != null)
            {
                var t = device.Mtl;
                if (t == null || t.Texture == 0 || t.DepthOnly) return read;
                if (IsTarget(t)) FlushClear();
                PrepareForSampling(t, autoMips);
                t.UsedIn = encodingSerial;
                (source, format, width, height, turned) = (t.Texture, t.Format, t.Width, t.Height, screenRows);
            }
            else
            {
                var screen = drawingMapHud ? mapHudScreen : CurrentScreen;
                if (lastTarget.Colors == null) FlushClear();
                (source, format, width, height, turned) = (screen.Texture, ScreenFormat, screen.Width, screen.Height, true);
            }
            int x0 = Math.Max(0, x), y0 = Math.Max(0, y), x1 = Math.Min(width, x + w), y1 = Math.Min(height, y + h);
            if (x1 <= x0 || y1 <= y0) return read;
            int rw = x1 - x0, rh = y1 - y0, texel = MetalFormats.TexelBytes(format);
            var buffer = Created(Send(Device, S.newBufferWithLength, (nint)((long)rw * rh * texel), Mtl.ResourceStorageModeShared), MetalRefusals.Buffer, true,
                () => $"newBufferWithLength, {(long)rw * rh * texel} bytes for a read-back");
            MetalTimings.Buffer((long)rw * rh * texel);
            // None: the read gives zeros, as a read outside the texture does.
            if (buffer == 0) return read;
            var blit = BlitEncoder();
            if (blit == 0)
            {
                ObjC.Release(ref buffer);
                return read;
            }
            try
            {
                var top = turned ? height - y1 : y0;
                Mtl.CopyTextureToBuffer(blit, source, 0, 0, new MTLOrigin((nuint)x0, (nuint)top, 0), new MTLSize((nuint)rw, (nuint)rh, 1), buffer, 0, (nuint)(rw * texel), (nuint)(rw * rh * texel));
                Commit(wait: true);
                var p = (byte*)Send(buffer, S.contents);
                for (int row = 0; row < rh; row++)
                    for (int col = 0; col < rw; col++)
                    {
                        var c = MetalFormats.ReadTexel(format, p + ((long)row * rw + col) * texel);
                        int glRow = turned ? y1 - 1 - row : y0 + row;
                        int o = ((glRow - y) * w + (x0 - x + col)) * 4;
                        read[o] = c.r;
                        read[o + 1] = c.g;
                        read[o + 2] = c.b;
                        read[o + 3] = c.a;
                    }
            }
            finally
            {
                ObjC.Release(ref buffer);
            }
            return read;
        }
    }
}
