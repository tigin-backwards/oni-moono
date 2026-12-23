using System.Linq;
using OniMoono.Host;
using Xunit;

namespace OniMoono.Tests
{
    /// Which of /proc/self/maps' mappings the large-pages option merges (LargePages).
    public class LargePagesTests
    {
        static readonly string[] Maps =
        [
            "55d0c0000000-55d0c0400000 r-xp 00000000 08:20 123                        /opt/OniMoono",
            "55d0c1000000-55d0c1800000 rw-p 00000000 00:00 0                          [heap]",
            "7e0000000000-7e0000800000 rw-p 00000000 00:00 0 ",
            "7e0000800000-7e0001000000 ---p 00000000 00:00 0 ",
            "7e0001000000-7e0001400000 rw-p 00000000 00:00 0 ",
            "7e0002000000-7e0002001000 ---p 00000000 00:00 0 ",
            "7e0002001000-7e0002801000 rw-p 00000000 00:00 0 ",
            "7e0003000000-7e0003100000 rw-p 00000000 00:00 0 ",
            "7e0004000000-7e0004800000 rw-s 00000000 00:01 99                         /memfd:doublemapper (deleted)",
            "7e0005000000-7e0005800000 rw-p 00000000 00:00 0                          [anon: glibc]",
            "7e0006000000-7e0006800000 rwxp 00000000 00:00 0 ",
            "7ffd00000000-7ffd00800000 rw-p 00000000 00:00 0                          [stack]",
            "ffffffffff600000-ffffffffff601000 --xp 00000000 00:00 0                  [vsyscall]",
        ];

        /// Private writable anonymous memory of 2 MB or more: not files, shared memory, code, the
        /// main stack, or a thread's stack behind its guard page.
        [Fact]
        public void MergesPrivateAnonymousMemoryButNoStacks() =>
            Assert.Equal([0x55d0c1000000, 0x7e0000000000, 0x7e0001000000, 0x7e0005000000], LargePages.Mergeable(Maps).Select(r => r.Start));

        /// The collector's reservation: the adjacent mappings around an address, unused parts included.
        [Fact]
        public void TheReservationIsTheRunOfAdjacentMappings()
        {
            Assert.Equal(new LargePages.Range(0x7e0000000000, 0x7e0001400000), LargePages.RunHolding(Maps, 0x7e0001000040));
            Assert.Null(LargePages.RunHolding(Maps, 0x7e0004000040));
            Assert.Null(LargePages.RunHolding(Maps, 0x7e0001400000));
        }
    }
}
