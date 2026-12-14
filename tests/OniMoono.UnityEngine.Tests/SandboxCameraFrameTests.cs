#nullable enable
using System;
using System.Runtime.InteropServices;
using OniMoono.Desktop.Vulkan;
using OniMoono.Engine.Rendering;
using OniMoono.Host.Sandbox;
using Xunit;

namespace OniMoono.Tests
{
    /// The sandbox's launcher checks each camera frame the game sends before its display thread
    /// takes it (SandboxCameraFrame.Problem): sizes within the window and the texture,
    /// rectangles inside the picture, numbers finite, the trajectory bounded.
    public class SandboxCameraFrameTests
    {
        const int Width = 1280, Height = 720, TextureWidth = 2 * Width, TextureHeight = 3 * Height + Height;

        static NativeAsyncCamera.Frame Good() => new()
        {
            Generation = 3, Width = Width, Height = Height, RenderHeight = Height, Hz = 60, X = 100, Y = 200, Size = 12,
            MapLeft = 0, MapBottom = 0, MapWidth = 256, MapHeight = 384, HasPointer = 1,
            PointerLeft = 10, PointerTop = 20, PointerRight = 42, PointerBottom = 52, HasSky = 1, CleanHeight = Height,
            Path = new CameraTrajectory(5, 1.5, new(100, 200, 12), new(140, 200, 12), 1f / 30, 1f / 30, 2, 1, 0, 0, 0, 0, 0, 0, .1f, .5f,
                float.PositiveInfinity, new(0, 0, 256, 384), 16f / 9),
        };

        static string? Problem(NativeAsyncCamera.Frame f) => SandboxCameraFrame.Problem(f, Width, Height, TextureWidth, TextureHeight);

        [Fact]
        public void AFrameInRangeIsTaken() => Assert.Null(Problem(Good()));

        [Fact]
        public void AFrameHandingOnAnAdvancedTrajectoryIsTaken()
        {
            // AsyncCamera.ShownPathAt hands on the trajectory shown, advanced past its keys'
            // release and its end: no negative count or length.
            var f = Good();
            f.Path = f.Path with { DriveX = 1, DriveFrames = 3 };
            f.Path = f.Path.Advanced(f.Path.Start + 1.4);
            Assert.Null(Problem(f));
            f.Path = Good().Path.Advanced(Good().Path.Start + 9);
            Assert.Null(Problem(f));
        }

        [Fact]
        public void HeldKeysTrajectoryHasNoEnd() =>
            Assert.Null(Problem(Good() with { CameraKeys = 3, InputSequence = 65535, Path = Good().Path with { DriveX = 1, Duration = double.PositiveInfinity } }));

        [Fact]
        public void AStretchedPictureIsTaken() =>
            // A 1600x900 render target stretched to the 1280x720 picture (DXGI's scaling).
            Assert.Null(Problem(Good() with { RenderHeight = 900, MouseX = 1279.2f, MouseY = 0 }));

        [Fact]
        public void LinuxTakesTheFrameSizeWithinTheTexture()
        {
            var f = Good() with { Width = 1000, Height = 600, CleanHeight = 0, PointerRight = 900, PointerBottom = 500 };
            Assert.Null(SandboxCameraFrame.Problem(f, 0, 0, TextureWidth, TextureHeight));
        }

        // The lead's row below the three others when the frame has no clean history.
        static NativeAsyncCamera.Frame WithLead() => Good() with { CleanHeight = 0, NewLead = 1, LeadRow = 3 * Height, LeadX = 104, LeadY = 200, LeadSize = 14.4f };

        [Fact]
        public void ALeadInItsRowIsTaken() => Assert.Null(Problem(WithLead()));

        [Fact]
        public void ALeadBesideACleanPictureWithoutSkyIsTaken()
        {
            // Underground the clean picture fills the sky's slot in the first row, so the lead's
            // row follows the three rows directly.
            Assert.Null(Problem(WithLead() with { HasSky = 0, CleanHeight = Height }));
            Assert.Null(Problem(Good() with { HasSky = 0, CleanHeight = Height }));
            Assert.Equal("the lead outside the texture", Problem(WithLead() with { HasSky = 1, CleanHeight = Height }));
        }

        static readonly System.Collections.Generic.Dictionary<string, Func<NativeAsyncCamera.Frame, NativeAsyncCamera.Frame>> Changes = new()
        {
            { "lead past the texture", f => WithLead() with { CleanHeight = Height, LeadRow = 4 * Height } },
            { "lead over the history", f => WithLead() with { CleanHeight = Height } },
            { "lead flag", f => f with { NewLead = 2 } },
            { "cache flag", f => f with { Cache = 2 } },
            { "NaN lead", f => WithLead() with { LeadX = float.NaN } },
            { "empty lead", f => WithLead() with { LeadSize = 0 } },
            { "another size", f => f with { Width = Width + 1 } },
            { "no render height", f => f with { RenderHeight = 0 } },
            { "render height past the limit", f => f with { RenderHeight = 16385 } },
            { "past the texture", f => f with { CleanHeight = Height + 1 } },
            { "negative history", f => f with { CleanHeight = -1 } },
            { "refresh rate", f => f with { Hz = 0 } },
            { "drag button", f => f with { DragButton = 3 } },
            { "pointer outside", f => f with { PointerRight = Width + 1 } },
            { "pointer reversed", f => f with { PointerLeft = 50, PointerRight = 40 } },
            { "pointer above", f => f with { PointerTop = -1 } },
            { "sky kind", f => f with { HasSky = 4 } },
            { "NaN pose", f => f with { X = float.NaN } },
            { "infinite map", f => f with { MapWidth = float.PositiveInfinity } },
            { "empty view", f => f with { Size = 0 } },
            { "NaN trajectory", f => f with { Path = f.Path with { SmoothDt = float.NaN } } },
            { "infinite target", f => f with { Path = f.Path with { To = new(float.PositiveInfinity, 0, 1) } } },
            { "endless trajectory", f => f with { Path = f.Path with { Duration = 1e9 } } },
            { "negative trajectory", f => f with { Path = f.Path with { Duration = -1 } } },
            { "NaN start", f => f with { Path = f.Path with { Start = double.NaN } } },
            { "tiny frame time", f => f with { Path = f.Path with { FrameTime = 1e-6f } } },
            { "NaN drive", f => f with { Path = f.Path with { DriveFrames = float.NaN } } },
            { "negative drive", f => f with { Path = f.Path with { DriveFrames = -1 } } },
            { "focus flag", f => f with { KeysWithoutFocus = 2 } },
            { "camera keys", f => f with { CameraKeys = 4 } },
            { "NaN length", f => f with { Path = f.Path with { Duration = double.NaN } } },
        };

        public static TheoryData<string> Bad => new(Changes.Keys);

        [Theory, MemberData(nameof(Bad))]
        public void AFrameOutOfRangeIsRefused(string what) => Assert.NotNull(Problem(Changes[what](Good())));

        [Fact]
        public void RandomBytesNeverPassUnchecked()
        {
            // Whatever the game sends, a frame passes only with every checked field in range.
            var random = new Random(1234);
            var bytes = new byte[Marshal.SizeOf<NativeAsyncCamera.Frame>()];
            for (int i = 0; i < 20000; i++)
            {
                random.NextBytes(bytes);
                var f = MemoryMarshal.Read<NativeAsyncCamera.Frame>(bytes);
                if (Problem(f) != null) continue;
                Assert.True(f.Width == Width && f.Height == Height && float.IsFinite(f.Size) && f.Size > 0);
            }
        }
    }
}
