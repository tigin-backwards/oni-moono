using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using HarmonyLib;

// What a macOS port of Moono would stand on, measured on the machine it runs on
// (.github/workflows/macos-probe.yml, docs/research/macos-metal.md):
//   1. the machine and the process (architecture, Rosetta);
//   2. Metal through objc_msgSend alone: the default device, its GPU families, then an MSL
//      program pair in the form Unity's HLSLcc writes (stage_in, VGlobals/FGlobals constant
//      buffers, the rp_output_remap_mask function constant), a BC3 texture, a clear and a
//      triangle into an offscreen texture, read back and checked pixel by pixel;
//   3. GLFW (BRUTAL's, else Homebrew's): a window with no client API, a CAMetalLayer on its
//      Cocoa view, frames presented, the last one read back;
//   4. Harmony 2.4.2 (the game's version) patching a method before its first call and one after
//      tier-up.
// Exit code 1 when a check fails; a part whose library is missing is skipped, not failed.
namespace MacProbe
{
    internal static class Program
    {
        internal static int Failures;

        internal static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + what);
            if (!ok) Failures++;
        }

        private static int Main()
        {
            Section("machine", Machine.Run);
            IntPtr device = 0;
            Section("metal", () => device = Metal.Run());
            Section("glfw", () => GlfwProbe.Run(device));
            Section("harmony", HarmonyProbe.Run);
            Console.WriteLine(Failures == 0 ? "probe: every check passed" : $"probe: {Failures} check(s) failed");
            return Failures == 0 ? 0 : 1;
        }

        private static void Section(string name, Action body)
        {
            Console.WriteLine($"== {name}");
            try { body(); }
            catch (Exception e)
            {
                Console.WriteLine($"  FAIL  {name}: {e}");
                Failures++;
            }
        }
    }

    internal static unsafe class Machine
    {
        [DllImport("/usr/lib/libSystem.B.dylib")]
        private static extern int sysctlbyname(string name, void* value, nuint* size, void* newValue, nuint newSize);

        internal static string Sysctl(string name)
        {
            nuint size = 0;
            if (sysctlbyname(name, null, &size, null, 0) != 0 || size == 0) return "(none)";
            var buffer = new byte[(int)size];
            fixed (byte* p = buffer)
            {
                if (sysctlbyname(name, p, &size, null, 0) != 0) return "(none)";
                if (size == 4) return (*(int*)p).ToString();
                if (size == 8) return (*(long*)p).ToString();
                return Marshal.PtrToStringUTF8((IntPtr)p) ?? "";
            }
        }

        internal static void Run()
        {
            Console.WriteLine($"  os: {RuntimeInformation.OSDescription}");
            Console.WriteLine($"  .NET: {RuntimeInformation.FrameworkDescription}, {RuntimeInformation.RuntimeIdentifier}");
            Console.WriteLine($"  process {RuntimeInformation.ProcessArchitecture}, OS {RuntimeInformation.OSArchitecture}, {Environment.ProcessorCount} logical CPUs");
            Console.WriteLine($"  translated by Rosetta (sysctl.proc_translated): {Sysctl("sysctl.proc_translated")}");
            Console.WriteLine($"  cpu: {Sysctl("machdep.cpu.brand_string")}, model {Sysctl("hw.model")}, memory {long.Parse(Sysctl("hw.memsize")) / 1_000_000} MB");
            Console.WriteLine($"  GC: server {System.Runtime.GCSettings.IsServerGC}, W^X {Environment.GetEnvironmentVariable("DOTNET_EnableWriteXorExecute") ?? "(default)"}");
        }
    }

    /// Objective-C messaging through objc_msgSend function pointers, as a Metal device in the
    /// player would do it (no bindings package).
    internal static unsafe class Objc
    {
        private const string LibObjc = "/usr/lib/libobjc.A.dylib";

        [DllImport(LibObjc)]
        private static extern IntPtr objc_getClass(string name);

        [DllImport(LibObjc)]
        private static extern IntPtr sel_registerName(string name);

        [DllImport(LibObjc)]
        internal static extern IntPtr objc_autoreleasePoolPush();

        [DllImport(LibObjc)]
        internal static extern void objc_autoreleasePoolPop(IntPtr pool);

        internal static readonly IntPtr Send = NativeLibrary.GetExport(NativeLibrary.Load(LibObjc), "objc_msgSend");
        private static readonly Dictionary<string, IntPtr> selectors = new();

        internal static IntPtr Sel(string name)
        {
            if (!selectors.TryGetValue(name, out var sel)) selectors[name] = sel = sel_registerName(name);
            return sel;
        }

        internal static IntPtr Class(string name) => objc_getClass(name);
        internal static IntPtr Get(IntPtr o, string sel) => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr>)Send)(o, Sel(sel));
        internal static IntPtr Get(IntPtr o, string sel, IntPtr a) => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr>)Send)(o, Sel(sel), a);
        internal static IntPtr Get(IntPtr o, string sel, IntPtr a, IntPtr b) => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr>)Send)(o, Sel(sel), a, b);
        internal static IntPtr Get(IntPtr o, string sel, IntPtr a, IntPtr b, IntPtr c) => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, IntPtr>)Send)(o, Sel(sel), a, b, c);
        internal static nuint U(IntPtr o, string sel) => ((delegate* unmanaged<IntPtr, IntPtr, nuint>)Send)(o, Sel(sel));
        internal static double D(IntPtr o, string sel) => ((delegate* unmanaged<IntPtr, IntPtr, double>)Send)(o, Sel(sel));
        internal static bool B(IntPtr o, string sel) => ((delegate* unmanaged<IntPtr, IntPtr, byte>)Send)(o, Sel(sel)) != 0;
        internal static bool B(IntPtr o, string sel, IntPtr a) => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, byte>)Send)(o, Sel(sel), a) != 0;
        internal static void Set(IntPtr o, string sel, IntPtr a) => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)Send)(o, Sel(sel), a);
        internal static void Set(IntPtr o, string sel, IntPtr a, IntPtr b) => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, void>)Send)(o, Sel(sel), a, b);
        internal static void Set(IntPtr o, string sel, IntPtr a, IntPtr b, IntPtr c) => ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, void>)Send)(o, Sel(sel), a, b, c);
        internal static void SetBool(IntPtr o, string sel, bool value) => ((delegate* unmanaged<IntPtr, IntPtr, byte, void>)Send)(o, Sel(sel), value ? (byte)1 : (byte)0);
        internal static void SetDouble(IntPtr o, string sel, double value) => ((delegate* unmanaged<IntPtr, IntPtr, double, void>)Send)(o, Sel(sel), value);
        internal static bool Responds(IntPtr o, string sel) => B(o, "respondsToSelector:", Sel(sel));
        internal static string Str(IntPtr nsString) => nsString == 0 ? "(nil)" : Marshal.PtrToStringUTF8(Get(nsString, "UTF8String")) ?? "";

        internal static IntPtr NSString(string s)
        {
            var utf8 = Marshal.StringToCoTaskMemUTF8(s);
            try { return Get(Class("NSString"), "stringWithUTF8String:", utf8); }
            finally { Marshal.FreeCoTaskMem(utf8); }
        }

        internal static string Error(IntPtr error) => error == 0 ? "(no NSError)" : Str(Get(error, "localizedDescription"));
        internal static IntPtr New(string cls) => Get(Class(cls), "new");
        internal static IntPtr Index(IntPtr array, int i) => Get(array, "objectAtIndexedSubscript:", i);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MTLOrigin
    {
        public nuint X, Y, Z;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MTLSize
    {
        public nuint Width, Height, Depth;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MTLRegion
    {
        public MTLOrigin Origin;
        public MTLSize Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MTLClearColor
    {
        public double R, G, B, A;
    }

    internal static unsafe class Metal
    {
        private const string MetalFramework = "/System/Library/Frameworks/Metal.framework/Metal";
        private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

        [DllImport(MetalFramework)]
        private static extern IntPtr MTLCreateSystemDefaultDevice();

        [DllImport(MetalFramework)]
        private static extern IntPtr MTLCopyAllDevices();

        // MTLPixelFormat, MTLVertexFormat and friends (Metal's headers).
        internal const int RGBA8Unorm = 70, BGRA8Unorm = 80, BC3RGBA = 134;
        private const int VertexFloat2 = 29, VertexFloat3 = 30;
        internal const int LoadClear = 2, StoreStore = 1, PrimitiveTriangle = 3;
        private const int UsageShaderRead = 1, UsageRenderTarget = 4, StoragePrivate = 2, DataTypeUInt = 33;

        // Unity's HLSLcc shape: the shipped programs are xlatMtlMain in one library each; here
        // both stages share one library under their own names.
        private const string Source = """
            #include <metal_stdlib>
            #include <metal_texture>
            using namespace metal;
            struct VGlobals_Type
            {
                float4 _Offset;
            };
            struct Mtl_VertexIn
            {
                float3 POSITION0 [[ attribute(0) ]] ;
                float2 TEXCOORD0 [[ attribute(1) ]] ;
            };
            struct Mtl_VertexOut
            {
                float4 mtl_Position [[ position, invariant ]];
                float2 TEXCOORD0 [[ user(TEXCOORD0) ]];
            };
            vertex Mtl_VertexOut probeVertex(
                constant VGlobals_Type& VGlobals [[ buffer(0) ]],
                Mtl_VertexIn input [[ stage_in ]])
            {
                Mtl_VertexOut output;
                output.mtl_Position = float4(input.POSITION0.xyz + VGlobals._Offset.xyz, 1.0);
                output.TEXCOORD0.xy = input.TEXCOORD0.xy;
                return output;
            }
            constant uint32_t rp_output_remap_mask [[ function_constant(1) ]];
            constant const uint rp_output_remap_0 = (rp_output_remap_mask >> 0) & 0xF;
            struct FGlobals_Type
            {
                float4 _Color;
            };
            struct Mtl_FragmentIn
            {
                float2 TEXCOORD0 [[ user(TEXCOORD0) ]] ;
            };
            struct Mtl_FragmentOut
            {
                float4 SV_Target0 [[ color(rp_output_remap_0) ]];
            };
            fragment Mtl_FragmentOut probeFragment(
                constant FGlobals_Type& FGlobals [[ buffer(0) ]],
                sampler sampler_MainTex [[ sampler (0) ]],
                texture2d<float, access::sample > _MainTex [[ texture(0) ]] ,
                Mtl_FragmentIn input [[ stage_in ]])
            {
                Mtl_FragmentOut output;
                output.SV_Target0 = _MainTex.sample(sampler_MainTex, input.TEXCOORD0.xy) * FGlobals._Color;
                return output;
            }
            """;

        internal static IntPtr Queue;

        internal static IntPtr Run()
        {
            var all = MTLCopyAllDevices();
            Console.WriteLine($"  MTLCopyAllDevices: {(all == 0 ? 0 : Objc.U(all, "count"))} device(s)");
            var early = MTLCreateSystemDefaultDevice();
            Console.WriteLine($"  MTLCreateSystemDefaultDevice before CoreGraphics is loaded: {(early == 0 ? "nil" : "a device")}");
            NativeLibrary.Load(CoreGraphics);
            var device = early != 0 ? early : MTLCreateSystemDefaultDevice();
            Console.WriteLine($"  MTLCreateSystemDefaultDevice after: {(device == 0 ? "nil" : "a device")}");
            if (device == 0 && all != 0 && Objc.U(all, "count") > 0) device = Objc.Index(all, 0);
            Program.Check(device != 0, "a Metal device");
            if (device == 0) return 0;

            Console.WriteLine($"  name: {Objc.Str(Objc.Get(device, "name"))}");
            Console.WriteLine($"  registryID {Objc.U(device, "registryID")}, lowPower {Objc.B(device, "isLowPower")}, headless {Objc.B(device, "isHeadless")}, removable {Objc.B(device, "isRemovable")}, unified memory {Objc.B(device, "hasUnifiedMemory")}");
            Console.WriteLine($"  recommendedMaxWorkingSetSize {Objc.U(device, "recommendedMaxWorkingSetSize") / 1_000_000} MB, maxBufferLength {Objc.U(device, "maxBufferLength") / 1_000_000} MB, argument buffers tier {Objc.U(device, "argumentBuffersSupport") + 1}");
            bool bc = Objc.Responds(device, "supportsBCTextureCompression") && Objc.B(device, "supportsBCTextureCompression");
            Console.WriteLine($"  supportsBCTextureCompression: {bc}");
            var families = new List<string>();
            foreach (var (name, value) in new (string, int)[]
            {
                ("Apple1", 1001), ("Apple2", 1002), ("Apple3", 1003), ("Apple4", 1004), ("Apple5", 1005), ("Apple6", 1006),
                ("Apple7", 1007), ("Apple8", 1008), ("Apple9", 1009), ("Apple10", 1010), ("Mac1", 2001), ("Mac2", 2002),
                ("Common1", 3001), ("Common2", 3002), ("Common3", 3003), ("MacCatalyst1", 4001), ("MacCatalyst2", 4002),
                ("Metal3", 5001), ("Metal4", 5002),
            })
            {
                if (Objc.B(device, "supportsFamily:", value)) families.Add(name);
            }
            Console.WriteLine($"  GPU families: {string.Join(' ', families)}");

            Queue = Objc.Get(device, "newCommandQueue");
            Program.Check(Queue != 0, "a command queue");
            Draw(device, bc);
            return device;
        }

        private static void Draw(IntPtr device, bool bc)
        {
            var pool = Objc.objc_autoreleasePoolPush();
            try
            {
                // The program pair, compiled from source as the player would compile the shipped MSL.
                var options = Objc.New("MTLCompileOptions");
                if (Objc.Responds(options, "setPreserveInvariance:")) Objc.SetBool(options, "setPreserveInvariance:", true);
                IntPtr error = 0;
                var watch = Stopwatch.StartNew();
                var library = Objc.Get(device, "newLibraryWithSource:options:error:", Objc.NSString(Source), options, (IntPtr)(&error));
                Console.WriteLine($"  newLibraryWithSource: {watch.Elapsed.TotalMilliseconds:F1} ms");
                Program.Check(library != 0, "MSL compiles" + (library == 0 ? ": " + Objc.Error(error) : ""));
                if (library == 0) return;

                var vertex = Objc.Get(library, "newFunctionWithName:", Objc.NSString("probeVertex"));
                // The identity color-attachment remap, as the shipped fragment programs need.
                var constants = Objc.New("MTLFunctionConstantValues");
                uint remap = 0x76543210;
                Objc.Set(constants, "setConstantValue:type:atIndex:", (IntPtr)(&remap), DataTypeUInt, 1);
                error = 0;
                var fragment = Objc.Get(library, "newFunctionWithName:constantValues:error:", Objc.NSString("probeFragment"), constants, (IntPtr)(&error));
                Program.Check(vertex != 0 && fragment != 0, "functions, the fragment specialized by rp_output_remap_mask" + (fragment == 0 ? ": " + Objc.Error(error) : ""));
                if (vertex == 0 || fragment == 0) return;

                // Vertex stream at buffer 1, above the VGlobals constant buffer at 0.
                var vd = Objc.Get(Objc.Class("MTLVertexDescriptor"), "vertexDescriptor");
                var attributes = Objc.Get(vd, "attributes");
                var a0 = Objc.Index(attributes, 0);
                Objc.Set(a0, "setFormat:", VertexFloat3);
                Objc.Set(a0, "setOffset:", 0);
                Objc.Set(a0, "setBufferIndex:", 1);
                var a1 = Objc.Index(attributes, 1);
                Objc.Set(a1, "setFormat:", VertexFloat2);
                Objc.Set(a1, "setOffset:", 12);
                Objc.Set(a1, "setBufferIndex:", 1);
                Objc.Set(Objc.Index(Objc.Get(vd, "layouts"), 1), "setStride:", 20);

                var pd = Objc.New("MTLRenderPipelineDescriptor");
                Objc.Set(pd, "setVertexFunction:", vertex);
                Objc.Set(pd, "setFragmentFunction:", fragment);
                Objc.Set(pd, "setVertexDescriptor:", vd);
                Objc.Set(Objc.Index(Objc.Get(pd, "colorAttachments"), 0), "setPixelFormat:", RGBA8Unorm);
                error = 0;
                watch.Restart();
                var pipeline = Objc.Get(device, "newRenderPipelineStateWithDescriptor:error:", pd, (IntPtr)(&error));
                Console.WriteLine($"  newRenderPipelineState: {watch.Elapsed.TotalMilliseconds:F1} ms");
                Program.Check(pipeline != 0, "a render pipeline" + (pipeline == 0 ? ": " + Objc.Error(error) : ""));
                if (pipeline == 0) return;

                // A triangle in the top half of clip space; the texture's first row is its top.
                float* vertices = stackalloc float[]
                {
                    -0.8f, 0.1f, 0, 0.5f, 0.5f,
                    0.8f, 0.1f, 0, 0.5f, 0.5f,
                    0, 0.9f, 0, 0.5f, 0.5f,
                };
                var vb = Objc.Get(device, "newBufferWithBytes:length:options:", (IntPtr)vertices, 15 * sizeof(float), 0);

                // A 4x4 texture, one BC3 (DXT5) block of opaque yellow, as most of the game's
                // textures are BC3; RGBA8 when the device has no BC formats.
                var td = ((delegate* unmanaged<IntPtr, IntPtr, nuint, nuint, nuint, byte, IntPtr>)Objc.Send)(
                    Objc.Class("MTLTextureDescriptor"), Objc.Sel("texture2DDescriptorWithPixelFormat:width:height:mipmapped:"),
                    (nuint)(bc ? BC3RGBA : RGBA8Unorm), 4, 4, 0);
                var texture = Objc.Get(device, "newTextureWithDescriptor:", td);
                var region = new MTLRegion { Size = new MTLSize { Width = 4, Height = 4, Depth = 1 } };
                byte[] texels = bc
                    ? [0xFF, 0xFF, 0, 0, 0, 0, 0, 0, 0xE0, 0xFF, 0xE0, 0xFF, 0, 0, 0, 0]
                    : RepeatRgba(255, 255, 0, 255, 16);
                fixed (byte* t = texels)
                {
                    ((delegate* unmanaged<IntPtr, IntPtr, MTLRegion, nuint, IntPtr, nuint, void>)Objc.Send)(
                        texture, Objc.Sel("replaceRegion:mipmapLevel:withBytes:bytesPerRow:"), region, 0, (IntPtr)t, 16);
                }
                var sampler = Objc.Get(device, "newSamplerStateWithDescriptor:", Objc.New("MTLSamplerDescriptor"));

                // The target: private storage, read back through a blit into a shared buffer.
                const int Size = 64;
                var rd = ((delegate* unmanaged<IntPtr, IntPtr, nuint, nuint, nuint, byte, IntPtr>)Objc.Send)(
                    Objc.Class("MTLTextureDescriptor"), Objc.Sel("texture2DDescriptorWithPixelFormat:width:height:mipmapped:"),
                    RGBA8Unorm, Size, Size, 0);
                Objc.Set(rd, "setUsage:", UsageRenderTarget | UsageShaderRead);
                Objc.Set(rd, "setStorageMode:", StoragePrivate);
                var target = Objc.Get(device, "newTextureWithDescriptor:", rd);
                var readback = Objc.Get(device, "newBufferWithLength:options:", Size * Size * 4, 0);

                var commands = Objc.Get(Queue, "commandBuffer");
                var rpd = Objc.Get(Objc.Class("MTLRenderPassDescriptor"), "renderPassDescriptor");
                var color = Objc.Index(Objc.Get(rpd, "colorAttachments"), 0);
                Objc.Set(color, "setTexture:", target);
                Objc.Set(color, "setLoadAction:", LoadClear);
                Objc.Set(color, "setStoreAction:", StoreStore);
                ((delegate* unmanaged<IntPtr, IntPtr, MTLClearColor, void>)Objc.Send)(color, Objc.Sel("setClearColor:"), new MTLClearColor { B = 1, A = 1 });
                var encoder = Objc.Get(commands, "renderCommandEncoderWithDescriptor:", rpd);
                Objc.Set(encoder, "setRenderPipelineState:", pipeline);
                Objc.Set(encoder, "setVertexBuffer:offset:atIndex:", vb, 0, 1);
                float* offset = stackalloc float[] { 0, 0, 0, 0 };
                float* tint = stackalloc float[] { 1, 0.5f, 1, 1 };
                Objc.Set(encoder, "setVertexBytes:length:atIndex:", (IntPtr)offset, 16, 0);
                Objc.Set(encoder, "setFragmentBytes:length:atIndex:", (IntPtr)tint, 16, 0);
                Objc.Set(encoder, "setFragmentTexture:atIndex:", texture, 0);
                Objc.Set(encoder, "setFragmentSamplerState:atIndex:", sampler, 0);
                Objc.Set(encoder, "drawPrimitives:vertexStart:vertexCount:", PrimitiveTriangle, 0, 3);
                Objc.Get(encoder, "endEncoding");
                var blit = Objc.Get(commands, "blitCommandEncoder");
                ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, nuint, nuint, MTLOrigin, MTLSize, IntPtr, nuint, nuint, nuint, void>)Objc.Send)(
                    blit, Objc.Sel("copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toBuffer:destinationOffset:destinationBytesPerRow:destinationBytesPerImage:"),
                    target, 0, 0, default, new MTLSize { Width = Size, Height = Size, Depth = 1 }, readback, 0, Size * 4, Size * Size * 4);
                Objc.Get(blit, "endEncoding");
                Objc.Get(commands, "commit");
                Objc.Get(commands, "waitUntilCompleted");
                var status = Objc.U(commands, "status");
                Console.WriteLine($"  GPU time {(Objc.D(commands, "GPUEndTime") - Objc.D(commands, "GPUStartTime")) * 1000:F3} ms");
                Program.Check(status == 4, $"command buffer completed (status {status}{(status == 5 ? ": " + Objc.Error(Objc.Get(commands, "error")) : "")})");
                if (status != 4) return;

                var pixels = (byte*)Objc.Get(readback, "contents");
                Pixel(pixels, Size, 32, 20, 255, 128, 0, "inside the triangle: BC3 yellow x FGlobals (1, 0.5, 1)");
                Pixel(pixels, Size, 32, 48, 0, 0, 255, "below it: the clear color (texture row 0 is clip-space top)");
                Pixel(pixels, Size, 2, 2, 0, 0, 255, "a corner: the clear color");
            }
            finally { Objc.objc_autoreleasePoolPop(pool); }
        }

        private static byte[] RepeatRgba(byte r, byte g, byte b, byte a, int count)
        {
            var bytes = new byte[count * 4];
            for (int i = 0; i < count; i++) (bytes[i * 4], bytes[i * 4 + 1], bytes[i * 4 + 2], bytes[i * 4 + 3]) = (r, g, b, a);
            return bytes;
        }

        private static void Pixel(byte* pixels, int width, int x, int y, int r, int g, int b, string what)
        {
            var p = pixels + (y * width + x) * 4;
            bool ok = Math.Abs(p[0] - r) <= 2 && Math.Abs(p[1] - g) <= 2 && Math.Abs(p[2] - b) <= 2 && p[3] == 255;
            Program.Check(ok, $"pixel ({x}, {y}) = ({p[0]}, {p[1]}, {p[2]}, {p[3]}), expected ({r}, {g}, {b}, 255): {what}");
        }
    }

    internal static unsafe class GlfwProbe
    {
        private const int ClientApi = 0x00022001, NoApi = 0;

        [UnmanagedCallersOnly]
        private static void OnError(int code, byte* description)
            => Console.WriteLine($"  glfw error 0x{code:X}: {Marshal.PtrToStringUTF8((IntPtr)description)}");

        internal static void Run(IntPtr device)
        {
            IntPtr lib = 0;
            foreach (var path in new[]
            {
                System.IO.Path.Combine(AppContext.BaseDirectory, "libglfw.3.5.dylib"),
                "/opt/homebrew/lib/libglfw.3.dylib",
                "/usr/local/lib/libglfw.3.dylib",
            })
            {
                if (!System.IO.File.Exists(path)) continue;
                try
                {
                    lib = NativeLibrary.Load(path);
                    Console.WriteLine($"  loaded {path}");
                    break;
                }
                catch (DllNotFoundException e) { Console.WriteLine($"  cannot load {path}: {e.Message}"); }
            }
            if (lib == 0)
            {
                Console.WriteLine($"  skipped: no GLFW for {RuntimeInformation.ProcessArchitecture} (BRUTAL ships osx-arm64 only)");
                return;
            }
            IntPtr F(string name) => NativeLibrary.GetExport(lib, name);
            var setErrorCallback = F("glfwSetErrorCallback");
            ((delegate* unmanaged<delegate* unmanaged<int, byte*, void>, IntPtr>)setErrorCallback)(&OnError);
            Console.WriteLine($"  version: {Marshal.PtrToStringUTF8(((delegate* unmanaged<IntPtr>)F("glfwGetVersionString"))())}");
            int init = ((delegate* unmanaged<int>)F("glfwInit"))();
            Program.Check(init == 1, "glfwInit");
            if (init != 1) return;
            try
            {
                var monitor = ((delegate* unmanaged<IntPtr>)F("glfwGetPrimaryMonitor"))();
                if (monitor != 0)
                {
                    var mode = ((delegate* unmanaged<IntPtr, int*>)F("glfwGetVideoMode"))(monitor);
                    float msx, msy;
                    ((delegate* unmanaged<IntPtr, float*, float*, void>)F("glfwGetMonitorContentScale"))(monitor, &msx, &msy);
                    Console.WriteLine($"  primary monitor: {Marshal.PtrToStringUTF8(((delegate* unmanaged<IntPtr, IntPtr>)F("glfwGetMonitorName"))(monitor))}, {mode[0]}x{mode[1]} @ {mode[5]} Hz, content scale {msx}");
                }
                else Console.WriteLine("  no monitor");

                ((delegate* unmanaged<int, int, void>)F("glfwWindowHint"))(ClientApi, NoApi);
                var title = Marshal.StringToCoTaskMemUTF8("MacProbe");
                var window = ((delegate* unmanaged<int, int, IntPtr, IntPtr, IntPtr, IntPtr>)F("glfwCreateWindow"))(640, 360, title, 0, 0);
                Marshal.FreeCoTaskMem(title);
                Program.Check(window != 0, "a window with GLFW_NO_API");
                if (window == 0) return;
                int fw, fh, ww, wh;
                float sx, sy;
                ((delegate* unmanaged<IntPtr, int*, int*, void>)F("glfwGetFramebufferSize"))(window, &fw, &fh);
                ((delegate* unmanaged<IntPtr, int*, int*, void>)F("glfwGetWindowSize"))(window, &ww, &wh);
                ((delegate* unmanaged<IntPtr, float*, float*, void>)F("glfwGetWindowContentScale"))(window, &sx, &sy);
                Console.WriteLine($"  window {ww}x{wh}, framebuffer {fw}x{fh}, content scale {sx}x{sy}");
                var view = ((delegate* unmanaged<IntPtr, IntPtr>)F("glfwGetCocoaView"))(window);
                Program.Check(view != 0, "glfwGetCocoaView");
                if (device == 0 || view == 0)
                {
                    Console.WriteLine("  no Metal device: no layer");
                    return;
                }
                Present(device, view, fw, fh, sx, F("glfwPollEvents"));
                ((delegate* unmanaged<IntPtr, void>)F("glfwDestroyWindow"))(window);
            }
            finally { ((delegate* unmanaged<void>)F("glfwTerminate"))(); }
        }

        private static void Present(IntPtr device, IntPtr view, int width, int height, float scale, IntPtr pollEvents)
        {
            var layer = Objc.Get(Objc.Class("CAMetalLayer"), "layer");
            Program.Check(layer != 0, "a CAMetalLayer");
            if (layer == 0) return;
            Objc.Set(layer, "setDevice:", device);
            Objc.Set(layer, "setPixelFormat:", Metal.BGRA8Unorm);
            Objc.SetBool(layer, "setFramebufferOnly:", false);
            Objc.SetDouble(layer, "setContentsScale:", scale);
            ((delegate* unmanaged<IntPtr, IntPtr, double, double, void>)Objc.Send)(layer, Objc.Sel("setDrawableSize:"), width, height);
            Objc.Set(view, "setLayer:", layer);
            Objc.SetBool(view, "setWantsLayer:", true);

            const int Frames = 120;
            int nil = 0;
            var readback = Objc.Get(device, "newBufferWithLength:options:", width * height * 4, 0);
            IntPtr last = 0;
            var watch = Stopwatch.StartNew();
            double longestWait = 0;
            for (int frame = 0; frame < Frames; frame++)
            {
                ((delegate* unmanaged<void>)pollEvents)();
                var pool = Objc.objc_autoreleasePoolPush();
                try
                {
                    var wait = Stopwatch.StartNew();
                    var drawable = Objc.Get(layer, "nextDrawable");
                    longestWait = Math.Max(longestWait, wait.Elapsed.TotalMilliseconds);
                    if (drawable == 0)
                    {
                        nil++;
                        continue;
                    }
                    var texture = Objc.Get(drawable, "texture");
                    var commands = Objc.Get(Metal.Queue, "commandBuffer");
                    var rpd = Objc.Get(Objc.Class("MTLRenderPassDescriptor"), "renderPassDescriptor");
                    var color = Objc.Index(Objc.Get(rpd, "colorAttachments"), 0);
                    Objc.Set(color, "setTexture:", texture);
                    Objc.Set(color, "setLoadAction:", Metal.LoadClear);
                    Objc.Set(color, "setStoreAction:", Metal.StoreStore);
                    ((delegate* unmanaged<IntPtr, IntPtr, MTLClearColor, void>)Objc.Send)(color, Objc.Sel("setClearColor:"), new MTLClearColor { R = 1, G = 0.5, A = 1 });
                    Objc.Get(Objc.Get(commands, "renderCommandEncoderWithDescriptor:", rpd), "endEncoding");
                    if (frame == Frames - 1)
                    {
                        var blit = Objc.Get(commands, "blitCommandEncoder");
                        ((delegate* unmanaged<IntPtr, IntPtr, IntPtr, nuint, nuint, MTLOrigin, MTLSize, IntPtr, nuint, nuint, nuint, void>)Objc.Send)(
                            blit, Objc.Sel("copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toBuffer:destinationOffset:destinationBytesPerRow:destinationBytesPerImage:"),
                            texture, 0, 0, default, new MTLSize { Width = (nuint)width, Height = (nuint)height, Depth = 1 }, readback, 0, (nuint)(width * 4), (nuint)(width * height * 4));
                        Objc.Get(blit, "endEncoding");
                    }
                    Objc.Set(commands, "presentDrawable:", drawable);
                    Objc.Get(commands, "commit");
                    if (frame == Frames - 1)
                    {
                        Objc.Get(commands, "waitUntilCompleted");
                        last = commands;
                    }
                }
                finally { Objc.objc_autoreleasePoolPop(pool); }
            }
            Console.WriteLine($"  {Frames} frames in {watch.Elapsed.TotalMilliseconds:F0} ms, longest nextDrawable wait {longestWait:F1} ms, nil drawables {nil}");
            Program.Check(nil == 0, "every nextDrawable gave a drawable");
            if (last == 0) return;
            var p = (byte*)Objc.Get(readback, "contents") + (height / 2 * width + width / 2) * 4;
            Program.Check(Math.Abs(p[2] - 255) <= 1 && Math.Abs(p[1] - 128) <= 1 && p[0] == 0, $"the last drawable's center (BGRA {p[0]}, {p[1]}, {p[2]}, {p[3]}) is the clear color (0, 128, 255, 255)");
        }
    }

    internal static class HarmonyProbe
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Cold(int x) => x + 1;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Hot(int x) => x + 1;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string Skipped() => "original";

        private static void Postfix(ref int __result) => __result += 100;

        private static bool Prefix(ref string __result)
        {
            __result = "prefix";
            return false;
        }

        private static long Spin(Func<int, int> f)
        {
            long sum = 0;
            for (int round = 0; round < 4; round++)
            {
                for (int i = 0; i < 100_000; i++) sum += f(i);
                Thread.Sleep(150);  // past the tiering delay, so tier-1 code replaces tier-0
            }
            return sum;
        }

        internal static void Run()
        {
            Console.WriteLine($"  Harmony {typeof(Harmony).Assembly.GetName().Version}");
            Spin(Hot);
            var harmony = new Harmony("moono.macprobe");
            var postfix = new HarmonyMethod(typeof(HarmonyProbe).GetMethod(nameof(Postfix), BindingFlags.NonPublic | BindingFlags.Static));
            harmony.Patch(typeof(HarmonyProbe).GetMethod(nameof(Cold)), postfix: postfix);
            harmony.Patch(typeof(HarmonyProbe).GetMethod(nameof(Hot)), postfix: postfix);
            harmony.Patch(typeof(HarmonyProbe).GetMethod(nameof(Skipped)),
                prefix: new HarmonyMethod(typeof(HarmonyProbe).GetMethod(nameof(Prefix), BindingFlags.NonPublic | BindingFlags.Static)));
            Program.Check(Cold(1) == 102, $"postfix on a method patched before its first call: Cold(1) = {Cold(1)}");
            Program.Check(Hot(1) == 102, $"postfix on a method patched after tier-up: Hot(1) = {Hot(1)}");
            Program.Check(Skipped() == "prefix", $"prefix skipping the original: {Skipped()}");
            Spin(Cold);
            Spin(Hot);
            Program.Check(Cold(1) == 102 && Hot(1) == 102, $"both still patched after more calls: {Cold(1)}, {Hot(1)}");
            harmony.UnpatchAll("moono.macprobe");
            Program.Check(Cold(1) == 2 && Hot(1) == 2 && Skipped() == "original", $"unpatched: {Cold(1)}, {Hot(1)}, {Skipped()}");
        }
    }
}
