namespace OniMoono.Desktop.Metal
{
    /// How many passes (render and blit encoders) the command buffer being encoded holds, and
    /// when it is full. Each pass's start takes kernel command-buffer storage, which Apple's
    /// driver grows in blocks of memory shared with the kernel; when the kernel refuses a block,
    /// the driver aborts the process inside `renderCommandEncoderWithDescriptor:` (an assertion
    /// in -[IOGPUMetalDeviceShmem initWithDevice:shmemSize:shmemType:], an M4 on macOS 27.2.1,
    /// under AGX's beginRenderPass and IOGPU's GrowKernelCommandBuffer), with no nil to handle.
    /// So a frame's passes go into command buffers of at most Limit each: the device commits the
    /// full one and goes on in the next, in the same queue order (MetalDevice.PassBuffer). A frame
    /// usually has about 40 passes, so only frames with many more (a load's first frames, many
    /// render textures made and cleared at once) are split. Device thread only.
    internal sealed class MetalEncoderBudget(int limit)
    {
        public const int DefaultLimit = 128;

        int inBuffer, inFrame;

        public int Limit { get; } = limit;

        /// The command buffer has taken Limit passes: the next pass starts a new one.
        public bool Full => inBuffer >= Limit;

        /// Since start: the most passes one command buffer took, the most one frame had (over
        /// all its command buffers), and the command buffers committed because they were full.
        public int MostInBuffer { get; private set; }

        public int MostInFrame { get; private set; }

        public long Splits { get; private set; }

        /// A pass started in the command buffer being encoded.
        public void Started()
        {
            inBuffer++;
            inFrame++;
            if (inBuffer > MostInBuffer) MostInBuffer = inBuffer;
            if (inFrame > MostInFrame) MostInFrame = inFrame;
        }

        /// The command buffer was committed (`full`: because of the budget); the next starts
        /// empty.
        public void Committed(bool full = false)
        {
            inBuffer = 0;
            if (full) Splits++;
        }

        /// The frame was presented; the next one's passes are counted from none.
        public void FrameEnded() => inFrame = 0;
    }
}
