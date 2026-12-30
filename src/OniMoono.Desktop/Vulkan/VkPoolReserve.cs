using System;
using System.Collections.Generic;

namespace OniMoono.Desktop.Vulkan
{
    /// Descriptor pools made ahead of need. AMD's Windows driver (amdvlk) calls abort() inside
    /// vkCreateDescriptorPool when video memory is exhausted instead of returning
    /// VK_ERROR_OUT_OF_DEVICE_MEMORY (oni-moono-crashes#5, #196), and the moment a pool runs out
    /// is often such a moment: many new textures, so many new sets. So the first pools are made
    /// with the device, a pool that fills takes a spare, and spares are made again only at a
    /// frame's end while the device-local heaps have room (TopUp). With no spare left, a pool is
    /// made at the moment of need while there is room; without room, `relieve` is asked to make
    /// some (evicting idle textures) first, and where `refuseWithoutRoom` (AMD's drivers) the
    /// driver is not called at all while there is still none: TryTake fails and the caller
    /// leaves the draw out, as a draw whose texture could not be made is. Device thread only.
    internal sealed class PoolReserve<T>
    {
        readonly Func<T> make;
        readonly Func<bool> room;
        readonly Stack<T> spares = new();
        readonly int target;
        readonly bool refuseWithoutRoom;
        bool relieved;

        /// Pools made at the moment of need, no spare left (diagnostics, tests).
        public int MadeAtNeed { get; private set; }

        /// Pools not made at the moment of need: no spare, no room (diagnostics, tests).
        public int Refused { get; private set; }

        /// Asked to make room in video memory when a pool is needed, no spare is left and there
        /// is no room (the device's eviction of idle textures), once a frame (between TopUps):
        /// draws that keep needing a pool do not evict each time; null: nothing to ask.
        public Action Relieve;

        /// `make` makes a pool; `room` says whether video memory has room to make one now;
        /// `target` spares are kept, the first ones made here; `refuseWithoutRoom`: no pool is
        /// made without room (a driver that aborts rather than failing).
        public PoolReserve(Func<T> make, Func<bool> room, int target, bool refuseWithoutRoom = false)
        {
            this.make = make;
            this.room = room;
            this.target = target;
            this.refuseWithoutRoom = refuseWithoutRoom;
            while (spares.Count < target) spares.Push(make());
        }

        public int Spares => spares.Count;

        /// A pool to use: a spare, or one made now. False, with no driver call, when none is
        /// left, video memory has no room even after Relieve and the driver aborts without it.
        public bool TryTake(out T pool)
        {
            if (spares.Count > 0)
            {
                pool = spares.Pop();
                return true;
            }
            if (!room())
            {
                if (!relieved && Relieve != null)
                {
                    relieved = true;
                    Relieve();
                }
                if (refuseWithoutRoom && !room())
                {
                    Refused++;
                    pool = default;
                    return false;
                }
            }
            MadeAtNeed++;
            pool = make();
            return true;
        }

        /// Makes the spares taken since, when video memory has room (at a frame's end).
        public void TopUp()
        {
            relieved = false;
            if (spares.Count >= target || !room()) return;
            while (spares.Count < target) spares.Push(make());
        }

        /// The spares, for their owner to destroy.
        public T[] Drain()
        {
            var all = spares.ToArray();
            spares.Clear();
            return all;
        }
    }
}
