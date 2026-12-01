using System;
using System.Collections.Generic;

namespace OniMoono.Desktop.Vulkan
{
    /// Descriptor pools made ahead of need. AMD's Windows driver (amdvlk) calls abort() inside
    /// vkCreateDescriptorPool when video memory is exhausted instead of returning
    /// VK_ERROR_OUT_OF_DEVICE_MEMORY (oni-moono-crashes#5), and the moment a pool runs out is
    /// often such a moment: many new textures, so many new sets. So the first pools are made
    /// with the device, a pool that fills takes a spare, and spares are made again only at a
    /// frame's end while the device-local heaps have room (TopUp); a pool is made at the moment
    /// of need only when no spare is left. Device thread only.
    internal sealed class PoolReserve<T>
    {
        readonly Func<T> make;
        readonly Func<bool> room;
        readonly Stack<T> spares = new();
        readonly int target;

        /// Pools made at the moment of need, no spare left (diagnostics, tests).
        public int MadeAtNeed { get; private set; }

        /// `make` makes a pool; `room` says whether video memory has room to make spares now;
        /// `target` spares are kept, the first ones made here.
        public PoolReserve(Func<T> make, Func<bool> room, int target)
        {
            this.make = make;
            this.room = room;
            this.target = target;
            while (spares.Count < target) spares.Push(make());
        }

        public int Spares => spares.Count;

        /// A pool to use: a spare, or one made now when none is left.
        public T Take()
        {
            if (spares.Count > 0) return spares.Pop();
            MadeAtNeed++;
            return make();
        }

        /// Makes the spares taken since, when video memory has room (at a frame's end).
        public void TopUp()
        {
            if (spares.Count >= target || !room()) return;
            while (spares.Count < target) spares.Push(make());
        }

        /// The spares, for their owner to destroy.
        public IEnumerable<T> Drain()
        {
            while (spares.Count > 0) yield return spares.Pop();
        }
    }
}
