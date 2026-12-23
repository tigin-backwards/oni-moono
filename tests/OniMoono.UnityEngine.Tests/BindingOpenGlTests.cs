using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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

        static bool current;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static byte* GetString(uint name) => current ? version : null;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static byte* GetStringi(uint name, uint index) => extension;

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        static void GetIntegerv(uint name, int* value) => *value = 1;

        /// Loads with an address for each name asked for, no two alike (null for `missing`), and
        /// returns them by name. What loading itself calls is the driver above.
        static Dictionary<string, nint> Load(bool expected, string missing = null)
        {
            var given = new Dictionary<string, nint>
            {
                ["glGetString"] = (nint)(delegate* unmanaged[Cdecl]<uint, byte*>)&GetString,
                ["glGetStringi"] = (nint)(delegate* unmanaged[Cdecl]<uint, uint, byte*>)&GetStringi,
                ["glGetIntegerv"] = (nint)(delegate* unmanaged[Cdecl]<uint, int*, void>)&GetIntegerv,
            };
            Assert.Equal(expected, Glad.Initialize(name =>
            {
                var text = Encoding.UTF8.GetString(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(name));
                if (!given.TryGetValue(text, out nint address)) given[text] = address = text == missing ? 0 : 0x10000 + 16 * given.Count;
                return address;
            }));
            return given;
        }

        [Fact]
        public void Loading_fails_without_a_driver() => Assert.False(Glad.Initialize(_ => 0));

        [Fact]
        public void Loading_fails_without_a_current_context()
        {
            // The driver gives its functions with no context too, and glGetString then says NULL.
            current = false;
            Load(false);
        }

        [Fact]
        public void Every_function_is_the_one_the_loader_gave_for_its_name()
        {
            current = true;
            var given = Load(true, missing: "glNamedBufferSubData");
            var functions = typeof(N).GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(f => f.FieldType.IsFunctionPointer).ToDictionary(f => f.Name, f => (nint)f.GetValue(null));
            Assert.All(functions, f => Assert.Equal(given[f.Key], f.Value));
            Assert.Equal(0, functions["glNamedBufferSubData"]);
            Assert.True(functions.Count >= 144, $"{functions.Count} functions"); // what our code calls
            Assert.Equal((nint)version, (nint)N.glGetString(0x1F02));
        }
    }
}
