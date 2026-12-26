using System;
using System.Runtime.InteropServices;

namespace OniMoono.Engine
{
    /// An image decoded by stb_image (the library file is our build of it, on macOS
    /// BRUTAL's), 8 bits a channel, rows from top to bottom. The functions we use of that library
    /// are here, declared from stb_image.h and stb_image_write.h and checked against them by scripts/c-header-check.sh.
    internal readonly unsafe struct StbImage : IDisposable
    {
        readonly byte* data;
        readonly int channels;
        /// What stb wrote: a failed decode can leave a size here too.
        public readonly int Width, Height;

        /// Decodes a PNG, JPEG, GIF (its first frame), BMP, TGA, PSD, PIC, HDR or PNM into
        /// `channels` channels (1 to 4), whatever the file has; IsNull when stb can't.
        public StbImage(ReadOnlySpan<byte> file, int channels)
        {
            this.channels = channels;
            int width = 0, height = 0, inFile;
            fixed (byte* p = file) data = stbi_load_from_memory(p, file.Length, &width, &height, &inFile, channels);
            (Width, Height) = (width, height);
        }

        public bool IsNull => data == null;

        /// Valid until Dispose. Not for a null image.
        public ReadOnlySpan<byte> Pixels => new(data, Width * Height * channels);

        public void Dispose() => stbi_image_free(data);

        [DllImport("stb")]
        static extern byte* stbi_load_from_memory(byte* buffer, int length, int* x, int* y, int* channelsInFile, int desiredChannels);

        [DllImport("stb")]
        static extern void stbi_image_free(void* data);

        /// A JPEG of 8-bit rows (Jpeg), handed to `write` with `context` in pieces; 0 on failure.
        [DllImport("stb")]
        internal static extern int stbi_write_jpg_to_func(delegate* unmanaged<void*, void*, int, void> write, void* context, int width, int height, int channels, void* data, int quality);
    }
}
