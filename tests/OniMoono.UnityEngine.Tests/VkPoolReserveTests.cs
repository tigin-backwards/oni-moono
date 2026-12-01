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
            int first = reserve.Take();
            Assert.Equal(2, made);
            Assert.Equal(1, reserve.Spares);

            // No room: the spare is not made again.
            reserve.TopUp();
            Assert.Equal(2, made);
            reserve.Take();
            Assert.Equal(0, reserve.Spares);

            // None left: one made at the moment of need.
            Assert.Equal(3, reserve.Take());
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
