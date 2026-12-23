using System;
using System.Text;
using Brutal.StbApi;
using OniMoono.Desktop.Vulkan;
using Brutal.ShaderCApi;
using Xunit;

namespace OniMoono.Tests
{
    /// What our code relies on in the stb and shaderc bindings beyond the calls they forward
    /// (docs/research/own-bindings-behavior.md).
    public class BindingToolLibraryTests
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
