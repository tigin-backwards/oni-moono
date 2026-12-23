using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Brutal.StbApi;
using OniMoono.Desktop.Vulkan;
using Brutal.ShaderCApi;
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
            using var image = Stb.LoadFromMemory(Bmp, 4);
            Assert.False(image.IsNull());
            Assert.Equal((2, 1), (image.Width, image.Height));
            Assert.Equal([255, 0, 0, 255, 0, 0, 255, 255], image.AsSpan().ToArray()); // 4 channels, not the file's 3
        }

        [Fact]
        public void Stb_says_a_failed_decode_with_a_null_image()
        {
            // (LoadWithStb disposes it all the same.)
            using var image = Stb.LoadFromMemory(Bmp.AsSpan(0, 20), 4);
            Assert.True(image.IsNull());
            Assert.Equal((0, 0), (image.Width, image.Height));
            Assert.True(image.AsSpan().IsEmpty);
        }

        /// Every image under ONI_IMAGE_CORPUS=DIR, whole and cut short, decoded as the engine does
        /// (ImageConversion.LoadWithStb), the launcher and the window's icon (4 channels), its size
        /// and its texels' SHA-256 into ONI_IMAGE_CORPUS_HASHES=FILE, to compare two builds.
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
                        if (ok) decoded++;
                    }
                    using (var image = Stb.LoadFromMemory(data, 4))
                        line += $" {image.Width}x{image.Height} {(image.IsNull() ? "null" : Convert.ToHexString(SHA256.HashData(image.AsSpan())))}"; // (a failed decode can leave a size)
                    lines.Add(line);
                }
            }
            File.WriteAllLines(file, lines);
            Console.WriteLine($"{lines.Count} inputs, {decoded} decoded");
            Assert.NotEqual(0, decoded);
        }

        [Fact]
        public void Shaderc_takes_the_source_by_its_length_and_names_by_their_terminator()
        {
            using var compiler = new VkShaderCompiler();
            var spirv = compiler.CompileStage("#version 450\nvoid main() { gl_Position = vec4(0.0); }\n", ShaderKind.VertexShader, "planted");
            Assert.Equal(0x07230203u, BitConverter.ToUInt32(spirv)); // SPIR-V's magic number
            Assert.Equal(0, spirv.Length % 4);

            // A part of a longer buffer: the bytes after it would not compile.
            const string source = "#version 450\nvoid main() { }\n";
            var longer = Encoding.UTF8.GetBytes(source + "not GLSL");
            using var direct = ShaderC.CreateCompiler();
            using var options = ShaderC.CreateCompilerOptions();
            using var part = direct.CompileIntoSpv(longer.AsSpan(0, source.Length), ShaderKind.VertexShader, "part.vert\0"u8, "main\0"u8, options);
            Assert.Equal(CompilationStatus.Success, part.GetCompilationStatus());
            using var all = direct.CompileIntoSpv(longer, ShaderKind.VertexShader, "all.vert\0"u8, "main\0"u8, options);
            Assert.Equal(CompilationStatus.CompilationError, all.GetCompilationStatus());

            var error = Assert.Throws<InvalidOperationException>(
                () => compiler.CompileStage("#version 450\nvoid main() { nothing_é; }\n", ShaderKind.FragmentShader, "plänted"));
            Assert.StartsWith("plänted.frag:2: error: ", error.Message);
        }
    }
}
