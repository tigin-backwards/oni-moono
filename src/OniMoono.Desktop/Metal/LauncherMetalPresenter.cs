using System;
using System.Runtime.InteropServices;
using OniMoono.Desktop.Gl;
using static OniMoono.Desktop.Metal.ObjC;

namespace OniMoono.Desktop.Metal
{
    /// PROTOTYPE, macOS, the launcher's side (docs/research/sandbox-overlay.md): the game's
    /// pictures come through memory the launcher shares with it (a file's pages mapped by both,
    /// sent as a descriptor over the launcher's socket, as Steam's ring is), which each side wraps
    /// in a Metal buffer without copying (newBufferWithBytesNoCopy: Apple silicon's memory is the
    /// GPU's). The game draws its picture into a linear BGRA8 texture over that buffer and waits
    /// for it; the launcher copies the buffer into its layer's next drawable, presents and waits
    /// for the copy before it answers. IOSurface and MTLSharedEvent would spare both CPU waits,
    /// but they travel as Mach ports, which the launcher's socket can't carry and the game's
    /// profile gives no service to fetch them from.
    internal sealed unsafe class LauncherMetalPresenter : IDisposable
    {
        nint device, queue, layer, buffer;
        byte* view;
        long length;
        int width, height, bytesPerRow;
        public string Description { get; private set; } = "";

        LauncherMetalPresenter() { }

        /// The device and a CAMetalLayer on the launcher's window (its Cocoa view, set on the
        /// main thread); null, with the reason, when any step fails.
        public static LauncherMetalPresenter Create(LauncherWindow window, out string reason)
        {
            var p = new LauncherMetalPresenter();
            reason = null;
            try
            {
                p.device = Mtl.MTLCreateSystemDefaultDevice();
                if (p.device == 0) reason = "no Metal device";
                else
                {
                    p.queue = Send(p.device, S.newCommandQueue);
                    window.OnWindowThread(() =>
                    {
                        var cocoaView = (nint)Brutal.GlfwApi.Cocoa.CocoaExtensions.GetCocoaView(window.Native);
                        p.layer = Retain(Send(Class("CAMetalLayer"), S.layer));
                        Call(p.layer, S.setDevice, p.device);
                        Call(p.layer, S.setPixelFormat, Mtl.BGRA8Unorm);
                        CallBool(p.layer, S.setFramebufferOnly, false);
                        Call(cocoaView, S.setLayer, p.layer);
                        CallBool(cocoaView, S.setWantsLayer, true);
                    });
                    if (p.layer == 0) reason = "no CAMetalLayer on the launcher's window";
                    p.Description = Marshal.PtrToStringUTF8(Send(Send(p.device, Sel("name")), Sel("UTF8String"))) ?? "?";
                }
            }
            catch (Exception e) when (e is InvalidOperationException or EntryPointNotFoundException or DllNotFoundException)
            {
                reason = e.Message;
            }
            if (reason == null) return p;
            p.Dispose();
            return null;
        }

        /// The shared memory for pictures `w` x `h` (rows of `bytesPerRow`, 256-byte aligned, the
        /// length whole pages), mapped here; `fd` for the game, which the caller sends and closes.
        public string MakeShared(int w, int h, Func<long, (nint Fd, nint View)> share, out int fd, out int rowBytes, out long size)
        {
            fd = -1;
            rowBytes = 0;
            size = 0;
            Release(ref buffer);
            view = null;
            width = w;
            height = h;
            bytesPerRow = (w * 4 + 255) & ~255;
            long page = Environment.SystemPageSize;
            length = ((long)bytesPerRow * h + page - 1) / page * page;
            var (f, v) = share(length);
            if (f < 0 || v == 0) return "the shared memory could not be made";
            view = (byte*)v;
            buffer = Send(device, Sel("newBufferWithBytesNoCopy:length:options:deallocator:"), v, (nint)length, Mtl.ResourceStorageModeShared, 0);
            if (buffer == 0) return "newBufferWithBytesNoCopy refused the shared memory";
            fd = (int)f;
            rowBytes = bytesPerRow;
            size = length;
            return null;
        }

        /// The game's picture (`w` x `h` of the buffer) copied into the next drawable, presented,
        /// and the copy waited for. Null on success, else the reason.
        public string Show(int w, int h, int interval)
        {
            if (buffer == 0) return "no shared memory";
            using var pool = Pool();
            Mtl.SetDrawableSize(layer, w, h);
            CallBool(layer, S.setDisplaySyncEnabled, interval > 0);
            var drawable = Send(layer, S.nextDrawable);
            if (drawable == 0) return null;
            var commands = Send(queue, S.commandBuffer);
            var blit = Send(commands, S.blitCommandEncoder);
            Mtl.CopyBufferToTexture(blit, buffer, 0, (nuint)bytesPerRow, (nuint)(bytesPerRow * h), new MTLSize((nuint)w, (nuint)h, 1),
                Send(drawable, S.texture), 0, 0, new MTLOrigin(0, 0, 0));
            Call(blit, S.endEncoding);
            Call(commands, S.presentDrawable, drawable);
            Call(commands, S.commit);
            Call(commands, S.waitUntilCompleted);
            return null;
        }

        public void Dispose()
        {
            Release(ref buffer);
            Release(ref layer);
            Release(ref queue);
            Release(ref device);
        }
    }
}
