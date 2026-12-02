using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace OniMoono.Desktop.Metal
{
    /// The Objective-C runtime as the Metal device calls it (docs/research/metal-backend-design.md
    /// §4): `objc_msgSend` cast to each call's exact signature through a function pointer, no
    /// marshaling stubs. Apple Silicon only (the M10 scope): arm64 has no `objc_msgSend_stret`,
    /// every call, struct returns included, goes through `objc_msgSend`, and a struct argument
    /// passed by value through an unmanaged function pointer follows the platform's ABI (AAPCS64:
    /// homogeneous float aggregates of up to four in registers, larger ones by reference to a
    /// copy), which the runtime arranges for the declared signature.
    ///
    /// Ownership follows Cocoa's rules: what a `new…`, `alloc`/`init…` or `copy` returns is the
    /// caller's (+1) and released with Release; everything else (class factories such as
    /// `renderPassDescriptor`, `commandBuffer`, encoders, `nextDrawable`) is autoreleased and lives
    /// until the innermost autorelease pool of its thread is popped (PoolPush, PoolPop).
    internal static unsafe class ObjC
    {
        const string LibObjc = "/usr/lib/libobjc.A.dylib";

        static nint lib;

        static nint Lib => lib != 0 ? lib : lib = NativeLibrary.Load(LibObjc);

        /// objc_msgSend, cast per call.
        public static readonly nint MsgSend = OperatingSystem.IsMacOS() ? NativeLibrary.GetExport(Lib, "objc_msgSend") : 0;

        [OniMoono.Desktop.D3d11.NotNative("the Objective-C runtime and Metal (macOS), outside the Windows SDK headers the check compiles against")]

        static readonly delegate* unmanaged<byte*, nint> getClass = OperatingSystem.IsMacOS() ? (delegate* unmanaged<byte*, nint>)NativeLibrary.GetExport(Lib, "objc_getClass") : null;
        [OniMoono.Desktop.D3d11.NotNative("the Objective-C runtime and Metal (macOS), outside the Windows SDK headers the check compiles against")]
        static readonly delegate* unmanaged<byte*, nint> registerName = OperatingSystem.IsMacOS() ? (delegate* unmanaged<byte*, nint>)NativeLibrary.GetExport(Lib, "sel_registerName") : null;
        [OniMoono.Desktop.D3d11.NotNative("the Objective-C runtime and Metal (macOS), outside the Windows SDK headers the check compiles against")]
        static readonly delegate* unmanaged<nint> poolPush = OperatingSystem.IsMacOS() ? (delegate* unmanaged<nint>)NativeLibrary.GetExport(Lib, "objc_autoreleasePoolPush") : null;
        [OniMoono.Desktop.D3d11.NotNative("the Objective-C runtime and Metal (macOS), outside the Windows SDK headers the check compiles against")]
        static readonly delegate* unmanaged<nint, void> poolPop = OperatingSystem.IsMacOS() ? (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(Lib, "objc_autoreleasePoolPop") : null;
        [OniMoono.Desktop.D3d11.NotNative("the Objective-C runtime and Metal (macOS), outside the Windows SDK headers the check compiles against")]
        static readonly delegate* unmanaged<nint, nint> retain = OperatingSystem.IsMacOS() ? (delegate* unmanaged<nint, nint>)NativeLibrary.GetExport(Lib, "objc_retain") : null;
        [OniMoono.Desktop.D3d11.NotNative("the Objective-C runtime and Metal (macOS), outside the Windows SDK headers the check compiles against")]
        static readonly delegate* unmanaged<nint, void> release = OperatingSystem.IsMacOS() ? (delegate* unmanaged<nint, void>)NativeLibrary.GetExport(Lib, "objc_release") : null;

        [OniMoono.Desktop.D3d11.NotNative("the Objective-C runtime and Metal (macOS), outside the Windows SDK headers the check compiles against")]
        static readonly delegate* unmanaged<nint, nint> objectGetClass = OperatingSystem.IsMacOS() ? (delegate* unmanaged<nint, nint>)NativeLibrary.GetExport(Lib, "object_getClass") : null;
        [OniMoono.Desktop.D3d11.NotNative("the Objective-C runtime and Metal (macOS), outside the Windows SDK headers the check compiles against")]
        static readonly delegate* unmanaged<nint, nint, nint> classGetMethodImplementation = OperatingSystem.IsMacOS() ? (delegate* unmanaged<nint, nint, nint>)NativeLibrary.GetExport(Lib, "class_getMethodImplementation") : null;

        /// An object's class (`object_getClass`).
        public static nint ClassOf(nint o) => objectGetClass(o);

        /// The method a class runs for a selector (`class_getMethodImplementation`: the runtime's
        /// forwarder when it has none), called as objc_msgSend would call it, without its lookup.
        public static nint Imp(nint cls, nint sel) => classGetMethodImplementation(cls, sel);

        static readonly ConcurrentDictionary<string, nint> selectors = new(), classes = new();

        /// A selector by name (registered once, then cached).
        public static nint Sel(string name) => selectors.GetOrAdd(name, static n => Named(n, false));

        /// A class by name; 0 when the runtime has none of that name.
        public static nint Class(string name) => classes.GetOrAdd(name, static n => Named(n, true));

        static nint Named(string s, bool cls)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(s + "\0");
            fixed (byte* p = bytes) return cls ? getClass(p) : registerName(p);
        }

        public static nint PoolPush() => poolPush();

        public static void PoolPop(nint pool) => poolPop(pool);

        public static nint Retain(nint o) => o == 0 ? 0 : retain(o);

        /// Releases one reference (nothing for nil), and clears the caller's handle.
        public static void Release(ref nint o)
        {
            if (o != 0) release(o);
            o = 0;
        }

        // ----- Messages, by signature (receiver, selector, arguments) -----

        public static nint Send(nint o, nint sel) => ((delegate* unmanaged<nint, nint, nint>)MsgSend)(o, sel);
        public static nint Send(nint o, nint sel, nint a) => ((delegate* unmanaged<nint, nint, nint, nint>)MsgSend)(o, sel, a);
        public static nint Send(nint o, nint sel, nint a, nint b) => ((delegate* unmanaged<nint, nint, nint, nint, nint>)MsgSend)(o, sel, a, b);
        public static nint Send(nint o, nint sel, nint a, nint b, nint c) => ((delegate* unmanaged<nint, nint, nint, nint, nint, nint>)MsgSend)(o, sel, a, b, c);
        public static nint Send(nint o, nint sel, nint a, nint b, nint c, nint d) => ((delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint>)MsgSend)(o, sel, a, b, c, d);
        public static void Call(nint o, nint sel) => ((delegate* unmanaged<nint, nint, void>)MsgSend)(o, sel);
        public static void Call(nint o, nint sel, nint a) => ((delegate* unmanaged<nint, nint, nint, void>)MsgSend)(o, sel, a);
        public static void Call(nint o, nint sel, nint a, nint b) => ((delegate* unmanaged<nint, nint, nint, nint, void>)MsgSend)(o, sel, a, b);
        public static void Call(nint o, nint sel, nint a, nint b, nint c) => ((delegate* unmanaged<nint, nint, nint, nint, nint, void>)MsgSend)(o, sel, a, b, c);
        public static void Call(nint o, nint sel, nint a, nint b, nint c, nint d) => ((delegate* unmanaged<nint, nint, nint, nint, nint, nint, void>)MsgSend)(o, sel, a, b, c, d);
        public static void Call(nint o, nint sel, nint a, nint b, nint c, nint d, nint e) => ((delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint, void>)MsgSend)(o, sel, a, b, c, d, e);
        public static void CallBool(nint o, nint sel, bool value) => ((delegate* unmanaged<nint, nint, byte, void>)MsgSend)(o, sel, value ? (byte)1 : (byte)0);
        public static void CallFloat(nint o, nint sel, float value) => ((delegate* unmanaged<nint, nint, float, void>)MsgSend)(o, sel, value);
        public static void CallDouble(nint o, nint sel, double value) => ((delegate* unmanaged<nint, nint, double, void>)MsgSend)(o, sel, value);
        public static nuint SendU(nint o, nint sel) => ((delegate* unmanaged<nint, nint, nuint>)MsgSend)(o, sel);
        public static ulong SendU64(nint o, nint sel) => ((delegate* unmanaged<nint, nint, ulong>)MsgSend)(o, sel);
        public static bool SendBool(nint o, nint sel) => ((delegate* unmanaged<nint, nint, byte>)MsgSend)(o, sel) != 0;
        public static bool SendBool(nint o, nint sel, nint a) => ((delegate* unmanaged<nint, nint, nint, byte>)MsgSend)(o, sel, a) != 0;
        public static double SendDouble(nint o, nint sel) => ((delegate* unmanaged<nint, nint, double>)MsgSend)(o, sel);

        /// `respondsToSelector:`.
        public static bool Responds(nint o, string sel) => o != 0 && SendBool(o, S.respondsToSelector, Sel(sel));

        // ----- Foundation -----

        /// An autoreleased NSString of `s`.
        public static nint NSString(string s)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(s + "\0");
            fixed (byte* p = bytes) return Send(Class("NSString"), S.stringWithUTF8String, (nint)p);
        }

        /// A managed copy of an NSString (null for nil).
        public static string String(nint nsString)
        {
            if (nsString == 0) return null;
            var utf8 = Send(nsString, S.UTF8String);
            return utf8 == 0 ? null : Marshal.PtrToStringUTF8(utf8);
        }

        /// An NSError's localizedDescription ("(no error)" for nil).
        public static string Error(nint error) => error == 0 ? "(no error)" : String(Send(error, S.localizedDescription)) ?? "(no description)";

        /// `[[cls alloc] init]`: +1.
        public static nint New(string cls) => Send(Class(cls), S.@new);

        public static nint Index(nint array, int i) => Send(array, S.objectAtIndexedSubscript, i);

        /// An autorelease pool for a scope: `using var pool = ObjC.Pool();`.
        public static PoolScope Pool() => new(PoolPush());

        internal readonly struct PoolScope(nint pool) : IDisposable
        {
            public void Dispose() => PoolPop(pool);
        }

        /// Selectors the device sends, registered once (on first use of the class, which only
        /// the Metal device and its tests touch, on macOS).
        internal static class S
        {
            public static readonly nint
                @new = Sel("new"), alloc = Sel("alloc"), init = Sel("init"), release = Sel("release"), retain = Sel("retain"),
                respondsToSelector = Sel("respondsToSelector:"), stringWithUTF8String = Sel("stringWithUTF8String:"), UTF8String = Sel("UTF8String"),
                localizedDescription = Sel("localizedDescription"), objectAtIndexedSubscript = Sel("objectAtIndexedSubscript:"), count = Sel("count"),
                setLabel = Sel("setLabel:"),
                // MTLDevice
                name = Sel("name"), newCommandQueue = Sel("newCommandQueue"), newLibraryWithSource = Sel("newLibraryWithSource:options:error:"),
                newBufferWithLength = Sel("newBufferWithLength:options:"), newBufferWithBytes = Sel("newBufferWithBytes:length:options:"),
                newTextureWithDescriptor = Sel("newTextureWithDescriptor:"), newSamplerStateWithDescriptor = Sel("newSamplerStateWithDescriptor:"),
                newRenderPipelineStateWithDescriptor = Sel("newRenderPipelineStateWithDescriptor:error:"),
                newDepthStencilStateWithDescriptor = Sel("newDepthStencilStateWithDescriptor:"), supportsTextureSampleCount = Sel("supportsTextureSampleCount:"),
                supportsFamily = Sel("supportsFamily:"), supportsBCTextureCompression = Sel("supportsBCTextureCompression"),
                recommendedMaxWorkingSetSize = Sel("recommendedMaxWorkingSetSize"), hasUnifiedMemory = Sel("hasUnifiedMemory"),
                registryID = Sel("registryID"), isDepth24Stencil8PixelFormatSupported = Sel("isDepth24Stencil8PixelFormatSupported"),
                // MTLLibrary, MTLFunction
                newFunctionWithName = Sel("newFunctionWithName:"), newFunctionWithNameConstantValues = Sel("newFunctionWithName:constantValues:error:"),
                setConstantValueTypeAtIndex = Sel("setConstantValue:type:atIndex:"),
                // MTLCompileOptions
                setPreserveInvariance = Sel("setPreserveInvariance:"), setFastMathEnabled = Sel("setFastMathEnabled:"),
                // MTLBuffer
                contents = Sel("contents"), length = Sel("length"),
                // MTLTextureDescriptor, MTLTexture
                texture2DDescriptorWithPixelFormat = Sel("texture2DDescriptorWithPixelFormat:width:height:mipmapped:"),
                setTextureType = Sel("setTextureType:"), setPixelFormat = Sel("setPixelFormat:"), setWidth = Sel("setWidth:"), setHeight = Sel("setHeight:"),
                setDepth = Sel("setDepth:"), setMipmapLevelCount = Sel("setMipmapLevelCount:"), setArrayLength = Sel("setArrayLength:"),
                setSampleCount = Sel("setSampleCount:"), setUsage = Sel("setUsage:"), setStorageMode = Sel("setStorageMode:"),
                setSwizzle = Sel("setSwizzle:"), pixelFormat = Sel("pixelFormat"), width = Sel("width"), height = Sel("height"),
                // MTLSamplerDescriptor
                setMinFilter = Sel("setMinFilter:"), setMagFilter = Sel("setMagFilter:"), setMipFilter = Sel("setMipFilter:"),
                setMaxAnisotropy = Sel("setMaxAnisotropy:"), setSAddressMode = Sel("setSAddressMode:"), setTAddressMode = Sel("setTAddressMode:"),
                setRAddressMode = Sel("setRAddressMode:"), setLodMinClamp = Sel("setLodMinClamp:"), setLodMaxClamp = Sel("setLodMaxClamp:"),
                setCompareFunction = Sel("setCompareFunction:"), setSupportArgumentBuffers = Sel("setSupportArgumentBuffers:"),
                // MTLRenderPipelineDescriptor, MTLVertexDescriptor
                setVertexFunction = Sel("setVertexFunction:"), setFragmentFunction = Sel("setFragmentFunction:"), setVertexDescriptor = Sel("setVertexDescriptor:"),
                colorAttachments = Sel("colorAttachments"), setDepthAttachmentPixelFormat = Sel("setDepthAttachmentPixelFormat:"),
                setStencilAttachmentPixelFormat = Sel("setStencilAttachmentPixelFormat:"), setRasterSampleCount = Sel("setRasterSampleCount:"),
                setAlphaToCoverageEnabled = Sel("setAlphaToCoverageEnabled:"), setInputPrimitiveTopology = Sel("setInputPrimitiveTopology:"),
                setBlendingEnabled = Sel("setBlendingEnabled:"), setSourceRGBBlendFactor = Sel("setSourceRGBBlendFactor:"),
                setDestinationRGBBlendFactor = Sel("setDestinationRGBBlendFactor:"), setRgbBlendOperation = Sel("setRgbBlendOperation:"),
                setSourceAlphaBlendFactor = Sel("setSourceAlphaBlendFactor:"), setDestinationAlphaBlendFactor = Sel("setDestinationAlphaBlendFactor:"),
                setAlphaBlendOperation = Sel("setAlphaBlendOperation:"), setWriteMask = Sel("setWriteMask:"),
                vertexDescriptor = Sel("vertexDescriptor"), attributes = Sel("attributes"), layouts = Sel("layouts"), setFormat = Sel("setFormat:"),
                setOffset = Sel("setOffset:"), setBufferIndex = Sel("setBufferIndex:"), setStride = Sel("setStride:"), setStepFunction = Sel("setStepFunction:"),
                setStepRate = Sel("setStepRate:"),
                // MTLDepthStencilDescriptor, MTLStencilDescriptor
                setDepthCompareFunction = Sel("setDepthCompareFunction:"), setDepthWriteEnabled = Sel("setDepthWriteEnabled:"),
                setFrontFaceStencil = Sel("setFrontFaceStencil:"), setBackFaceStencil = Sel("setBackFaceStencil:"),
                setStencilCompareFunction = Sel("setStencilCompareFunction:"), setStencilFailureOperation = Sel("setStencilFailureOperation:"),
                setDepthFailureOperation = Sel("setDepthFailureOperation:"), setDepthStencilPassOperation = Sel("setDepthStencilPassOperation:"),
                setReadMask = Sel("setReadMask:"),
                // MTLRenderPassDescriptor and its attachments
                renderPassDescriptor = Sel("renderPassDescriptor"), depthAttachment = Sel("depthAttachment"), stencilAttachment = Sel("stencilAttachment"),
                setTexture = Sel("setTexture:"), setLevel = Sel("setLevel:"), setLoadAction = Sel("setLoadAction:"), setStoreAction = Sel("setStoreAction:"),
                setDepthStoreAction = Sel("setDepthStoreAction:"), setStencilStoreAction = Sel("setStencilStoreAction:"),
                setResolveTexture = Sel("setResolveTexture:"), setResolveLevel = Sel("setResolveLevel:"), setClearColor = Sel("setClearColor:"),
                setClearDepth = Sel("setClearDepth:"), setClearStencil = Sel("setClearStencil:"),
                setRenderTargetWidth = Sel("setRenderTargetWidth:"), setRenderTargetHeight = Sel("setRenderTargetHeight:"),
                // MTLCommandQueue, MTLCommandBuffer
                commandBuffer = Sel("commandBuffer"), commit = Sel("commit"), waitUntilCompleted = Sel("waitUntilCompleted"), status = Sel("status"),
                error = Sel("error"), presentDrawable = Sel("presentDrawable:"), renderCommandEncoderWithDescriptor = Sel("renderCommandEncoderWithDescriptor:"),
                blitCommandEncoder = Sel("blitCommandEncoder"), GPUStartTime = Sel("GPUStartTime"), GPUEndTime = Sel("GPUEndTime"),
                // Encoders
                endEncoding = Sel("endEncoding"), setRenderPipelineState = Sel("setRenderPipelineState:"), setDepthStencilState = Sel("setDepthStencilState:"),
                setStencilReferenceValue = Sel("setStencilReferenceValue:"), setCullMode = Sel("setCullMode:"), setFrontFacingWinding = Sel("setFrontFacingWinding:"),
                setDepthBias = Sel("setDepthBias:slopeScale:clamp:"), setViewport = Sel("setViewport:"), setScissorRect = Sel("setScissorRect:"),
                setVertexBuffer = Sel("setVertexBuffer:offset:atIndex:"), setFragmentBuffer = Sel("setFragmentBuffer:offset:atIndex:"),
                setVertexBufferOffset = Sel("setVertexBufferOffset:atIndex:"), setFragmentBufferOffset = Sel("setFragmentBufferOffset:atIndex:"), setVertexBytes = Sel("setVertexBytes:length:atIndex:"),
                setFragmentBytes = Sel("setFragmentBytes:length:atIndex:"), setVertexTexture = Sel("setVertexTexture:atIndex:"),
                setFragmentTexture = Sel("setFragmentTexture:atIndex:"), setVertexSamplerState = Sel("setVertexSamplerState:atIndex:"),
                setFragmentSamplerState = Sel("setFragmentSamplerState:atIndex:"),
                drawPrimitives = Sel("drawPrimitives:vertexStart:vertexCount:"),
                drawIndexedPrimitives = Sel("drawIndexedPrimitives:indexCount:indexType:indexBuffer:indexBufferOffset:instanceCount:baseVertex:baseInstance:"),
                copyFromBufferToTexture = Sel("copyFromBuffer:sourceOffset:sourceBytesPerRow:sourceBytesPerImage:sourceSize:toTexture:destinationSlice:destinationLevel:destinationOrigin:"),
                copyFromTextureToBuffer = Sel("copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toBuffer:destinationOffset:destinationBytesPerRow:destinationBytesPerImage:"),
                copyFromTextureToTexture = Sel("copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toTexture:destinationSlice:destinationLevel:destinationOrigin:"),
                generateMipmapsForTexture = Sel("generateMipmapsForTexture:"),
                // CAMetalLayer, CAMetalDrawable, NSView
                layer = Sel("layer"), setDevice = Sel("setDevice:"), setFramebufferOnly = Sel("setFramebufferOnly:"), setContentsScale = Sel("setContentsScale:"),
                setDrawableSize = Sel("setDrawableSize:"), setLayer = Sel("setLayer:"), setWantsLayer = Sel("setWantsLayer:"), nextDrawable = Sel("nextDrawable"),
                texture = Sel("texture"), setDisplaySyncEnabled = Sel("setDisplaySyncEnabled:"), setMaximumDrawableCount = Sel("setMaximumDrawableCount:"),
                setAllowsNextDrawableTimeout = Sel("setAllowsNextDrawableTimeout:");
        }
    }
}
