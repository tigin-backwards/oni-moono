using System;
using System.Collections.Generic;
using static OniMoono.Desktop.Metal.ObjC;

namespace OniMoono.Desktop.Metal
{
    /// Where the device thread's short-lived bytes go: texture uploads' texels before their blit,
    /// GL.Begin's vertices and indices. Each used to be a new MTLBuffer, and making a buffer is a
    /// call into the GPU driver's kernel side (IOGPUResourceCreate): on the macOS runner most of the
    /// Metal thread's time (macos-metal.md §15). Here they are pieces of shared chunks of
    /// ChunkBytes, taken in order. A full chunk is retired with the command buffer being encoded,
    /// the last that can read it, and used again once that one has finished (Completed); a piece
    /// larger than a quarter of a chunk gets a buffer of its own, released when its command buffer
    /// no longer needs it (command buffers keep what they use). Device thread only.
    internal sealed unsafe class MetalStaging
    {
        public const long ChunkBytes = 4L << 20;
        /// Spare chunks kept beyond those in use.
        const int MaxFree = 4;
        /// Offsets: enough for every format's texel or block, and Metal's buffer offsets.
        const long Alignment = 256;

        readonly Func<long, nint> newBuffer;
        readonly Queue<(long Serial, nint Buffer)> retired = new();
        readonly Stack<nint> free = new();
        nint chunk;
        byte* chunkBytes;
        long used;

        /// Chunks made in all (for the tests and the counts).
        public int ChunksMade { get; private set; }

        /// `newBuffer` makes a shared buffer of a length (+1), or gives 0.
        public MetalStaging(Func<long, nint> newBuffer) => this.newBuffer = newBuffer;

        /// `size` bytes for the command buffer `serial` (the one being encoded): a buffer and an
        /// offset into it, with the bytes' address. Own: a buffer of its own (+1) that the caller
        /// releases once encoded. Buffer 0 when Metal gave no buffer (MetalRefusals): the caller
        /// leaves out what needed the bytes.
        public (nint Buffer, long Offset, IntPtr Pointer, bool Own) Take(long size, long serial)
        {
            size = Math.Max(1, size);
            if (size > ChunkBytes / 4)
            {
                var own = newBuffer(size);
                return own == 0 ? default : (own, 0, (IntPtr)Contents(own), true);
            }
            long at = (used + Alignment - 1) & ~(Alignment - 1);
            if (chunk == 0 || at + size > ChunkBytes)
            {
                // The full chunk is retired before the next is asked for: when none comes, the
                // staging holds no chunk, rather than one retired that it would retire again
                // (and release twice).
                if (chunk != 0) retired.Enqueue((serial, chunk));
                chunk = 0;
                chunkBytes = null;
                var next = free.Count > 0 ? free.Pop() : NewChunk();
                if (next == 0) return default;
                chunk = next;
                chunkBytes = Contents(chunk);
                at = 0;
            }
            used = at + size;
            return (chunk, at, (IntPtr)(chunkBytes + at), false);
        }

        /// Command buffers up to `serial` have finished: the chunks they could read are free.
        public void Completed(long serial)
        {
            while (retired.Count > 0 && retired.Peek().Serial <= serial)
            {
                var (_, buffer) = retired.Dequeue();
                if (free.Count < MaxFree) free.Push(buffer);
                else Release(ref buffer);
            }
        }

        nint NewChunk()
        {
            var b = newBuffer(ChunkBytes);
            if (b != 0) ChunksMade++;
            return b;
        }

        /// The test double's buffers have no contents to ask for.
        internal Func<nint, IntPtr> ContentsOf;

        byte* Contents(nint buffer) => ContentsOf != null ? (byte*)ContentsOf(buffer) : (byte*)Send(buffer, S.contents);

        public void Release()
        {
            Release(ref chunk);
            while (retired.Count > 0)
            {
                var (_, b) = retired.Dequeue();
                Release(ref b);
            }
            while (free.Count > 0)
            {
                var b = free.Pop();
                Release(ref b);
            }
        }

        void Release(ref nint buffer)
        {
            if (ContentsOf == null) ObjC.Release(ref buffer);
            buffer = 0;
        }
    }
}
