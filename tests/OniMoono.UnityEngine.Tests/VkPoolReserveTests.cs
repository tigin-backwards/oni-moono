using System.Collections.Generic;
using System.Linq;
using OniMoono.Desktop.Vulkan;
using Xunit;

namespace OniMoono.Tests
{
    /// Descriptor pools made ahead of need (PoolReserve, oni-moono-crashes#5): spares made with
    /// the device, taken when a pool fills, made again only while video memory has room.
    public class VkPoolReserveTests
    {
        [Fact]
        public void SparesAreMadeAheadAndAgainOnlyWithRoom()
        {
            int made = 0;
            bool room = false;
            var reserve = new PoolReserve<int>(() => ++made, () => room, 2);
            Assert.Equal(2, made);
            Assert.Equal(2, reserve.Spares);

            // Taking a spare makes nothing.
            Assert.True(reserve.TryTake(out int first));
            Assert.Equal(2, made);
            Assert.Equal(1, reserve.Spares);

            // No room: the spare is not made again.
            reserve.TopUp();
            Assert.Equal(2, made);
            Assert.True(reserve.TryTake(out _));
            Assert.Equal(0, reserve.Spares);

            // None left: one made at the moment of need (a driver that fails without room).
            Assert.True(reserve.TryTake(out int atNeed));
            Assert.Equal(3, atNeed);
            Assert.Equal(1, reserve.MadeAtNeed);

            // With room, back to the target.
            room = true;
            reserve.TopUp();
            Assert.Equal(2, reserve.Spares);
            Assert.Equal(5, made);
            Assert.Equal(new List<int> { 5, 4 }, reserve.Drain().ToList());
            Assert.Equal(0, reserve.Spares);
            Assert.NotEqual(0, first);
        }

        /// #196: amdvlk aborts in vkCreateDescriptorPool without room. With no spare left, Relieve
        /// is asked for room first (once a frame); a pool is made if it found some, else none is
        /// (no driver call) and TryTake fails.
        [Fact]
        public void WithoutRoomNoPoolIsMadeWhereTheDriverAborts()
        {
            int made = 0, relieved = 0;
            bool room = true, roomAfterRelief = false;
            var reserve = new PoolReserve<int>(() => ++made, () => room, 1, refuseWithoutRoom: true);
            reserve.Relieve = () =>
            {
                relieved++;
                room = roomAfterRelief;
            };
            Assert.True(reserve.TryTake(out _));

            // No spare, room: made at need, nothing relieved.
            Assert.True(reserve.TryTake(out int second));
            Assert.Equal(2, second);
            Assert.Equal(0, relieved);

            // No spare, no room, relief finds none: no pool, the driver not called.
            room = false;
            Assert.False(reserve.TryTake(out _));
            Assert.Equal(1, relieved);
            Assert.Equal(2, made);
            Assert.Equal(1, reserve.Refused);

            // Relief is asked once a frame: the same frame's next need asks nothing.
            Assert.False(reserve.TryTake(out _));
            Assert.Equal(1, relieved);
            Assert.Equal(2, reserve.Refused);

            // The next frame's relief finds room: made.
            reserve.TopUp();
            roomAfterRelief = true;
            Assert.True(reserve.TryTake(out int third));
            Assert.Equal(3, third);
            Assert.Equal(2, relieved);
            Assert.Equal(2, reserve.MadeAtNeed);
        }

        [Fact]
        public void WithoutRoomOtherDriversStillGetAPoolAfterRelief()
        {
            int made = 0, relieved = 0;
            var reserve = new PoolReserve<int>(() => ++made, () => false, 0) { Relieve = () => relieved++ };
            Assert.True(reserve.TryTake(out int pool));
            Assert.Equal(1, pool);
            Assert.Equal(1, relieved);
            Assert.Equal(0, reserve.Refused);
        }

        [Fact]
        public void AFullReserveAsksNothing()
        {
            int asked = 0;
            var reserve = new PoolReserve<int>(() => 1, () => { asked++; return true; }, 1);
            reserve.TopUp();
            Assert.Equal(0, asked);
        }
    }
}
