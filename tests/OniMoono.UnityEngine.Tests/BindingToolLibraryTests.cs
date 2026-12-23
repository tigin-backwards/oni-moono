using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using OniMoono.Desktop.Vulkan;
using OniMoono.Engine;
using static OniMoono.Desktop.Vulkan.Shaderc;
using UnityEngine;
using Xunit;

namespace OniMoono.Tests
{
    /// What our code relies on in the stb and shaderc bindings beyond the calls they forward
    /// (docs/research/own-bindings-behavior.md).
    public class BindingToolLibraryTests : EngineTest
    {
        // 2x1 RGB: red, blue (an uncompressed 24-bit BMP, bottom row first, rows padded to 4).
        static readonly byte[] Bmp =
        [
            0x42, 0x4d, 62, 0, 0, 0, 0, 0, 0, 0, 54, 0, 0, 0,
            40, 0, 0, 0, 2, 0, 0, 0, 1, 0, 0, 0, 1, 0, 24, 0, 0, 0, 0, 0, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            0, 0, 255, 255, 0, 0, 0, 0,
        ];

        [Fact]
        public void Stb_gives_the_pixels_in_the_channels_asked_for()
        {
            using var image = new StbImage(Bmp, 4);
            Assert.False(image.IsNull);
            Assert.Equal((2, 1), (image.Width, image.Height));
            Assert.Equal([255, 0, 0, 255, 0, 0, 255, 255], image.Pixels.ToArray()); // 4 channels, not the file's 3
        }

        [Fact]
        public void Stb_says_a_failed_decode_with_a_null_image()
        {
            // (LoadWithStb disposes it all the same.)
            using var image = new StbImage(Bmp.AsSpan(0, 20), 4);
            Assert.True(image.IsNull);
            Assert.Equal((0, 0), (image.Width, image.Height));
            Assert.True(image.Pixels.IsEmpty);
        }

        /// Every image under ONI_IMAGE_CORPUS=DIR, whole and cut short, decoded as the engine does
        /// (ImageConversion.LoadWithStb), the launcher and the window's icon (4 channels), its size
        /// and the SHA-256 of its texels and of JPEGs encoded from them (3 channels, and 1 of a
        /// gray texture) into ONI_IMAGE_CORPUS_HASHES=FILE, to compare two builds (cut files need the
        /// GLIBC_TUNABLES that docs/research/own-bindings.md gives).
        /// Skipped without them.
        [Fact]
        public void An_image_corpus_decodes()
        {
            var (dir, file) = (Environment.GetEnvironmentVariable("ONI_IMAGE_CORPUS"), Environment.GetEnvironmentVariable("ONI_IMAGE_CORPUS_HASHES"));
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(file)) return;
            var lines = new List<string>();
            int decoded = 0;
            foreach (var path in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var whole = File.ReadAllBytes(path);
                foreach (var (what, data) in new[] { ("whole", whole), ("half", whole[..(whole.Length / 2)]), ("16 bytes", whole[..Math.Min(16, whole.Length)]), ("empty", []) })
                {
                    string line = $"{Path.GetRelativePath(dir, path)} {what}:";
                    foreach (bool png in new[] { true, false })
                    {
                        var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                        bool ok = ImageConversion.LoadWithStb(texture, data, png, markNonReadable: false);
                        line += ok ? $" {texture.width}x{texture.height} {texture.format} {Convert.ToHexString(SHA256.HashData(texture.GetRawTextureData()))}" : " failed";
                        if (!ok) continue;
                        decoded++;
                        foreach (int quality in new[] { 1, 75, 100 }) line += $" jpg{quality} {Convert.ToHexString(SHA256.HashData(texture.EncodeToJPG(quality)))}";
                        var raw = texture.GetRawTextureData(); // (as gray)
                        line += $" gray {Convert.ToHexString(SHA256.HashData(Jpeg.Encode(raw.Length / texture.height, texture.height, 1, raw, 75)))}";
                    }
                    using (var image = new StbImage(data, 4))
                        line += $" {image.Width}x{image.Height} {(image.IsNull ? "null" : Convert.ToHexString(SHA256.HashData(image.Pixels)))}"; // (a failed decode can leave a size)
                    lines.Add(line);
                }
            }
            File.WriteAllLines(file, lines);
            Console.WriteLine($"{lines.Count} inputs, {decoded} decoded");
            Assert.NotEqual(0, decoded);
        }

        [Fact]
        public unsafe void Shaderc_takes_the_source_by_its_length_and_names_by_their_terminator()
        {
            using var compiler = new VkShaderCompiler();
            var spirv = compiler.CompileStage("#version 450\nvoid main() { gl_Position = vec4(0.0); }\n", Kind.VertexShader, "planted");
            Assert.Equal(0x07230203u, BitConverter.ToUInt32(spirv)); // SPIR-V's magic number
            Assert.Equal(0, spirv.Length % 4);

            // A part of a longer buffer: the bytes after it would not compile.
            const string source = "#version 450\nvoid main() { }\n";
            var longer = Encoding.UTF8.GetBytes(source + "not GLSL");
            var direct = shaderc_compiler_initialize();
            var options = shaderc_compile_options_initialize();
            fixed (byte* text = longer)
            fixed (byte* file = "part.vert\0"u8)
            fixed (byte* main = "main\0"u8)
            {
                var part = shaderc_compile_into_spv(direct, text, (nuint)source.Length, Kind.VertexShader, file, main, options);
                Assert.Equal(CompilationStatusSuccess, shaderc_result_get_compilation_status(part));
                var all = shaderc_compile_into_spv(direct, text, (nuint)longer.Length, Kind.VertexShader, file, main, options);
                Assert.Equal(2, shaderc_result_get_compilation_status(all)); // shaderc_compilation_status_compilation_error
                shaderc_result_release(part);
                shaderc_result_release(all);
            }
            shaderc_compile_options_release(options);
            shaderc_compiler_release(direct);

            var error = Assert.Throws<InvalidOperationException>(
                () => compiler.CompileStage("#version 450\nvoid main() { nothing_é; }\n", Kind.FragmentShader, "plänted"));
            Assert.StartsWith("plänted.frag:2: error: ", error.Message);
        }
    }
}
