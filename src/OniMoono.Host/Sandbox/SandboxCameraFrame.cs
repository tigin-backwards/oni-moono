#nullable enable
using System;
using OniMoono.Desktop.Vulkan;

namespace OniMoono.Host.Sandbox
{
    /// The sandbox's launcher, before its async camera display thread takes a frame the game sent
    /// (SandboxPresentServer, op 7; docs/tweaks/smooth-camera.md, "In the sandbox").
    internal static class SandboxCameraFrame
    {
        /// What would make the game's frame unsafe or meaningless for the display thread: sizes
        /// past the window or the texture, rectangles outside the picture, numbers not finite.
        public static string? Problem(in NativeAsyncCamera.Frame f, int width, int height, int textureWidth, int textureHeight)
        {
            if (width > 0 && (f.Width != width || f.Height != height)) return "another size than the window's";
            if (f.Width < 1 || f.Height < 1) return "an empty picture";
            // The game's render target, which the picture can stretch (the pointer counts its rows).
            if (f.RenderHeight is < 1 or > 16384) return "a render height out of range";
            // The clean history's strip lies below the three rows with sky; without sky the clean
            // picture takes the sky's free slot in the first row (VkPresenter.RecordNativeSnapshot).
            long below = f.HasSky != 0 ? f.CleanHeight : 0;
            if (2L * f.Width > textureWidth || 3L * f.Height + below > textureHeight || f.CleanHeight < 0 || f.CleanHeight > f.Height) return "larger than the texture";
            if (f.Hz is < 1 or > 1000 || f.DragButton is not (0 or 1 or 2 or 4) || f.HasPointer is not (0 or 1) || f.HasSky is < 0 or > 3 ||
                f.KeysWithoutFocus > 1 || f.CameraKeys > 3 || f.NewLead is not (0 or 1) || f.Cache is not (0 or 1)) return "a value out of range";
            // The lead's two references side by side in a row of their own, below the others.
            if (f.NewLead == 1 && (f.LeadRow < 3L * f.Height + below || (long)f.LeadRow + f.Height > textureHeight || !(f.LeadSize > 0)))
                return "the lead outside the texture";
            if (f.HasPointer == 1 && (f.PointerLeft < 0 || f.PointerLeft > f.PointerRight || f.PointerRight > f.Width || f.PointerTop < 0 || f.PointerTop > f.PointerBottom || f.PointerBottom > f.Height))
                return "the pointer outside the picture";
            ReadOnlySpan<float> floats = [f.X, f.Y, f.Size, f.AnchorX, f.AnchorY, f.MapLeft, f.MapBottom, f.MapWidth, f.MapHeight, f.MouseX, f.MouseY,
                f.GuardX, f.GuardY, f.GuardSize, f.BorderLeft, f.BorderBottom, f.BorderRight, f.BorderTop, f.BorderStrength,
                f.LeadX, f.LeadY, f.LeadSize];
            foreach (float v in floats) if (!float.IsFinite(v)) return "a number not finite";
            if (!(f.Size > 0) || !(f.MapWidth > 0) || !(f.MapHeight > 0)) return "an empty view or map";
            var p = f.Path;
            ReadOnlySpan<float> path = [p.From.X, p.From.Y, p.From.Size, p.To.X, p.To.Y, p.To.Size, p.FrameTime, p.SmoothDt, p.ZoomRate, p.Flight,
                p.AnchorX, p.AnchorY, p.PanX, p.PanY, p.DriveX, p.DriveY, p.PanSpeed, p.Easing, p.Limits.Left, p.Limits.Bottom, p.Limits.Width, p.Limits.Height, p.Aspect];
            foreach (float v in path) if (!float.IsFinite(v)) return "a number not finite";
            // Held keys: no end until the next frame (infinity).
            if (!double.IsFinite(p.Start) || double.IsNaN(p.Duration) || p.Duration < 0 || (p.Duration > 600 && !double.IsPositiveInfinity(p.Duration)))
                return "a trajectory out of range";
            if (p.FrameTime != 0 && p.FrameTime is < 1f / 1000 or > 1) return "a frame time out of range";
            if (float.IsNaN(p.DriveFrames) || p.DriveFrames < 0) return "a trajectory out of range";
            return null;
        }
    }
}
