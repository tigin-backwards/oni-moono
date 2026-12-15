using OniMoono.Desktop.Gl;
using Xunit;

namespace OniMoono.Tests
{
    public class RemoteControlTests
    {
        // Show is the launcher's own, for a restarted game's window (SandboxPresentServer.Window):
        // the game can't send it, so a game hidden by PresentSelf stays hidden.
        [Fact]
        public void TheGameCannotShowTheLaunchersWindow()
        {
            Assert.Equal(-1, new RemoteControl { Kind = RemoteControlKind.Show }.PayloadLength());
            Assert.Equal(0, new RemoteControl { Kind = RemoteControlKind.Hide }.PayloadLength());
            Assert.Equal(0, new RemoteControl { Kind = RemoteControlKind.PresentSelf }.PayloadLength());
            Assert.Equal(0, new RemoteControl { Kind = RemoteControlKind.Geometry, C = 1280, D = 720, E = 1 }.PayloadLength());
        }
    }
}
