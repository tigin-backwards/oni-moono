#nullable disable
using System;
using Brutal.OpenGlApi;
using static OniMoono.Desktop.Gl.GlConst;
using N = Brutal.OpenGlApi.OpenGl.Native;

namespace OniMoono.Desktop.Gl
{
    /// The calls of the GL code that no scene drawn with the game's shaders makes, through the
    /// methods that make them in play (`--call-scenes`, src/OniMoono.Host/CallScenes.cs): the logs
    /// of a shader and a program that fail, uniforms of the integer types, a stencil state that
    /// differs by face, a polygon offset whose two values differ, and sampler objects (used with
    /// ARB_bindless_texture alone, which Mesa's software driver lacks).
    internal static unsafe class GlCallScene
    {
        /// GL thread. Throws when a step does not do what the engine relies on.
        public static void Run()
        {
            if (GlApi.CompileShader(FragmentShader, "#version 330 core\nvoid main() { planted; }\n", out var log) != 0 || !log.Contains("planted", StringComparison.Ordinal))
                throw new InvalidOperationException($"a shader with an error compiled, or its log does not name it: {log}");

            uint vertex = Shader(VertexShader, "#version 330 core\nout vec2 a;\nvoid main() { a = vec2(1.0); gl_Position = vec4(0.0); }\n");
            uint mismatched = Shader(FragmentShader, "#version 330 core\nin vec3 a;\nout vec4 c;\nvoid main() { c = vec4(a, 1.0); }\n");
            if (GlApi.LinkProgram(vertex, mismatched, 0, out log) != 0 || log.Length == 0)
                throw new InvalidOperationException("a program whose stages do not match linked, or gave no log");

            Integers(vertex);
            Floats(vertex);

            var state = new ResolvedState
            {
                Src = 1, SrcA = 1, Mask = 12, ZTest = 4, ZWrite = 1, Cull = 2, ReadMask = 0x7F, WriteMask = 0x3F, StencilRef = 5,
                FComp = 3, FPass = 1, FFail = 2, FZFail = 3, BComp = 8, BPass = 4, BFail = 5, BZFail = 6, OffsetFactor = -1.5f, OffsetUnits = 3f,
            };
            GlStateCache.Apply(state);
            (state.BComp, state.BPass, state.BFail, state.BZFail) = (state.FComp, state.FPass, state.FFail, state.FZFail);
            GlStateCache.Apply(state);
            state.BComp = state.FComp = 0;
            GlStateCache.Apply(state);

            GlSamplers.Get(new GlTextures.SamplerSettings(UnityEngine.FilterMode.Trilinear, UnityEngine.TextureWrapMode.Repeat, UnityEngine.TextureWrapMode.Clamp, UnityEngine.TextureWrapMode.Mirror, 0.5f, 4), true, TexTarget2D);

            N.glDeleteShader(new GlShader(vertex));
            N.glDeleteShader(new GlShader(mismatched));
        }

        static uint Shader(uint type, string source)
            => GlApi.CompileShader(type, source, out var log) is not 0 and var id ? id : throw new InvalidOperationException(log);

        /// The float uniforms of the splash and the loading bar (GlSplash, GlLoadAnimation), which
        /// the clock draws on the presenter's thread, so no two recordings of them are alike.
        static void Floats(uint vertex)
        {
            uint fragment = Shader(FragmentShader, "#version 330 core\nuniform float f1; uniform vec2 f2; uniform vec4 f4;\nout vec4 c;\nvoid main() { c = f4 + vec4(f2, f1, f1); }\n");
            uint id = GlApi.LinkProgram(vertex, fragment, 0, out var log);
            if (id == 0) throw new InvalidOperationException(log);
            N.glDeleteShader(new GlShader(fragment));
            GlBindings.UseProgram(id);
            N.glUniform1f(GlApi.UniformLocation(id, "f1"), 0.5f);
            N.glUniform2f(GlApi.UniformLocation(id, "f2"), 1.5f, 2.5f);
            N.glUniform4f(GlApi.UniformLocation(id, "f4"), 3.5f, 4.5f, 5.5f, 6.5f);
            if ((uint)N.glGetError() is not 0 and var error) throw new InvalidOperationException($"the float uniforms gave GL error 0x{error:X}");
            GlPrograms.Delete(new DeviceProgram { Id = id });
        }

        /// Integer vectors and an array of them, sent as a draw's uniforms are and read back.
        static void Integers(uint vertex)
        {
            const string types = "uniform int i1; uniform ivec2 i2; uniform ivec3 i3[2]; uniform ivec4 i4; uniform uint u1; uniform uvec2 u2; uniform uvec3 u3; uniform uvec4 u4;\n";
            uint fragment = Shader(FragmentShader, "#version 330 core\n" + types
                + "out vec4 c;\nvoid main() { c = vec4(i4) + vec4(i3[0], i1) + vec4(i3[1], u1) + vec4(i2, u2) + vec4(u3, 0u) + vec4(u4); }\n");
            uint id = GlApi.LinkProgram(vertex, fragment, 0, out var log);
            if (id == 0) throw new InvalidOperationException(log);
            N.glDeleteShader(new GlShader(fragment));
            GlBindings.UseProgram(id);
            var program = new DeviceProgram { Id = id };
            var values = new System.Collections.Generic.List<float>();
            for (uint i = 0; i < GlApi.GetProgram(id, ActiveUniforms); i++)
            {
                var (name, type, size) = GlApi.ActiveUniform(id, i);
                var uniform = new UniformBinding { Name = name, Type = type, Size = size, Block = -1, Location = GlApi.UniformLocation(id, name) };
                program.Uniforms.Add(uniform);
                int length = GlUniforms.Length(uniform);
                for (int v = 0; v < length; v++) values.Add(values.Count + 1);
            }
            GlUniforms.Send(program, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(values));
            if ((uint)N.glGetError() is not 0 and var error) throw new InvalidOperationException($"the integer uniforms gave GL error 0x{error:X}");
            GlPrograms.Delete(program);
        }
    }
}
