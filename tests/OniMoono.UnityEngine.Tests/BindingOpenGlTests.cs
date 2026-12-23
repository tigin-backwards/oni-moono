using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Brutal.OpenGlApi;
using Xunit;
using N = Brutal.OpenGlApi.OpenGl.Native;

namespace OniMoono.Tests
{
    /// What GlDevice relies on as the OpenGL entry points are loaded
    /// (docs/research/own-bindings-behavior.md, "OpenGL"), with a driver of the test's: no context
    /// is needed.
    public unsafe class BindingOpenGlTests
    {
        static readonly byte* version = Constant("4.5.0 test"), extension = Constant("GL_TEST_extension");

        static byte* Constant(string text) => (byte*)Marshal.StringToCoTaskMemUTF8(text);

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static byte* GetString(uint name) => version;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static byte* GetStringi(uint name, uint index) => extension;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void GetIntegerv(uint name, int* value) => *value = 1;

        [Fact]
        public void Loading_fails_without_a_context() => Assert.False(Glad.Initialize(_ => 0));

        [Fact]
        public void Each_function_is_what_the_loader_gave_and_null_when_it_gave_none()
        {
            var asked = new HashSet<string>();
            Assert.True(Glad.Initialize(name =>
            {
                var text = Encoding.UTF8.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(name));
                asked.Add(text);
                return text switch
                {
                    "glGetString" => (nint)(delegate* unmanaged[Cdecl]<uint, byte*>)&GetString,
                    "glGetStringi" => (nint)(delegate* unmanaged[Cdecl]<uint, uint, byte*>)&GetStringi,
                    "glGetIntegerv" => (nint)(delegate* unmanaged[Cdecl]<uint, int*, void>)&GetIntegerv,
                    "glClear" => 0x1234,
                    _ => 0,
                };
            }));
            Assert.Contains("glNamedBufferSubData", asked);
            Assert.Equal(0x1234, (nint)N.glClear);
            Assert.True(N.glNamedBufferSubData == null);
            Assert.Equal((nint)version, (nint)N.glGetString(0x1F02));
        }
    }
}
