using System;
using System.Threading;
using OniMoono.Engine;
using OniMoono.GameTweaks;
using Xunit;

namespace OniMoono.Tests
{
    /// macOS scheduling classes for our threads (ThreadQos): which role gets which class, the
    /// log's kinds of thread, and nothing done off macOS.
    public class ThreadQosTests
    {
        [Theory]
        [InlineData((int)ThreadRole.Frame, ThreadQos.UserInteractive)]
        [InlineData((int)ThreadRole.FrameHelper, ThreadQos.UserInitiated)]
        [InlineData((int)ThreadRole.Loading, ThreadQos.UserInitiated)]
        [InlineData((int)ThreadRole.Background, ThreadQos.Utility)]
        public void EachRoleHasItsClass(int role, int qos) => Assert.Equal(qos, ThreadQos.ClassOf((ThreadRole)role));

        [Fact]
        public void TheClassesAreMacOsValuesInOrder()
        {
            // sys/qos.h's qos_class_t.
            Assert.Equal(0x21, ThreadQos.UserInteractive);
            Assert.Equal(0x19, ThreadQos.UserInitiated);
            Assert.Equal(0x15, ThreadQos.Default);
            Assert.Equal(0x11, ThreadQos.Utility);
            Assert.Equal(0x09, ThreadQos.Background);
            Assert.Equal("user-interactive", ThreadQos.Describe(ThreadQos.UserInteractive));
            Assert.Equal("utility", ThreadQos.Describe(ThreadQos.Utility));
            Assert.Equal("0x7", ThreadQos.Describe(7));
        }

        [Fact]
        public void GameTweaksRolesAreTheEnginesValues()
        {
            Assert.Equal((int)ThreadRole.FrameHelper, HostThreadQos.FrameHelper);
            Assert.Equal((int)ThreadRole.Loading, HostThreadQos.Loading);
        }

        [Theory]
        [InlineData("KFastWorker12", "KFastWorker")]
        [InlineData("Draw recording 2", "Draw recording")]
        [InlineData("Metal", "Metal")]
        [InlineData("Texel reader", "Texel reader")]
        [InlineData("2", "2")]
        [InlineData(null, "unnamed")]
        [InlineData("", "unnamed")]
        public void ThreadsOfAKindLogOnce(string name, string kind) => Assert.Equal(kind, ThreadQos.Kind(name));

        [Fact]
        public void NothingIsSetOffMacOs()
        {
            Assert.Equal(OperatingSystem.IsMacOS() && Environment.GetEnvironmentVariable("ONI_THREAD_QOS") != "0", ThreadQos.Enabled);
            if (ThreadQos.Enabled) return;
            // No system call (libSystem does not exist here) and nothing to restore.
            var thread = new Thread(() =>
            {
                ThreadQos.Enter(ThreadRole.Frame);
                ThreadQos.PoolFrameWork();
                HostThreadQos.Enter(HostThreadQos.FrameHelper, "test");
                using var lowered = ThreadQos.Lower(ThreadRole.Background);
            });
            thread.Start();
            thread.Join();
            Assert.Equal(ThreadQos.Unspecified, ThreadQos.Self());
        }

        /// Without the native host's redirect (sched_mac.c; the test host has none), .NET's runtime
        /// opts every thread it starts out of QoS (pthread_setschedparam), and macOS then refuses
        /// any class: the thread stays unspecified. This is why the player needs the redirect.
        [Fact]
        public void OnMacOsADotNetThreadRefusesClassesWithoutTheHostsRedirect()
        {
            if (!ThreadQos.Enabled) return;
            int entered = -1, lowered = -1;
            var thread = new Thread(() =>
            {
                ThreadQos.Enter(ThreadRole.FrameHelper);
                entered = ThreadQos.Self();
                using (ThreadQos.Lower(ThreadRole.Background)) lowered = ThreadQos.Self();
            })
            { Name = "QoS test" };
            thread.Start();
            thread.Join();
            Assert.Equal(ThreadQos.Unspecified, entered);
            Assert.Equal(ThreadQos.Unspecified, lowered);
        }
    }
}
