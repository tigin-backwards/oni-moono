using System.Runtime.InteropServices;
using static OniMoono.Desktop.Metal.ObjC;

namespace OniMoono.Desktop.Metal
{
    // Metal's structs passed by value, as Apple's headers declare them (MTLTypes.h,
    // MTLRenderCommandEncoder.h, MTLRenderPass.h).

    [StructLayout(LayoutKind.Sequential)]
    internal struct MTLOrigin(nuint x, nuint y, nuint z)
    {
        public nuint X = x, Y = y, Z = z;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MTLSize(nuint width, nuint height, nuint depth)
    {
        public nuint Width = width, Height = height, Depth = depth;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MTLClearColor(double r, double g, double b, double a)
    {
        public double R = r, G = g, B = b, A = a;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MTLViewport
    {
        public double OriginX, OriginY, Width, Height, ZNear, ZFar;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MTLScissorRect
    {
        public nuint X, Y, Width, Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CGSize(double width, double height)
    {
        public double Width = width, Height = height;
    }

    /// Metal's enumerations as the device uses them (values from Apple's headers: MTLPixelFormat.h,
    /// MTLTexture.h, MTLResource.h, MTLSampler.h, MTLRenderPipeline.h, MTLDepthStencil.h,
    /// MTLRenderPass.h, MTLRenderCommandEncoder.h, MTLVertexDescriptor.h, MTLArgument.h).
    internal static class Mtl
    {
        // MTLPixelFormat
        public const nint Invalid = 0, A8Unorm = 1, R8Unorm = 10, R16Unorm = 20, R16Float = 25, RG8Unorm = 30, R32Float = 55,
            RG16Unorm = 60, RG16Float = 65, RGBA8Unorm = 70, BGRA8Unorm = 80, RGB10A2Unorm = 90, RG11B10Float = 92, RG32Float = 105,
            RGBA16Unorm = 110, RGBA16Float = 115, RGBA32Uint = 123, RGBA32Sint = 124, RGBA32Float = 125,
            BC1 = 130, BC3 = 134, BC4 = 140, BC5 = 142, BC6HUfloat = 151, BC7 = 152,
            Depth16Unorm = 250, Depth32Float = 252, Depth32FloatStencil8 = 260;

        // MTLTextureType
        public const nint Texture2D = 2, TextureCube = 5, Texture2DArray = 3, Texture3D = 7, Texture2DMultisample = 4;

        // MTLTextureUsage
        public const nint UsageShaderRead = 1, UsageRenderTarget = 4, UsagePixelFormatView = 0x10;

        // MTLResourceOptions (storage mode << 4) and MTLStorageMode
        public const nint StorageShared = 0, StoragePrivate = 2, ResourceStorageModePrivate = 2 << 4, ResourceStorageModeShared = 0;

        // MTLSamplerMinMagFilter, MTLSamplerMipFilter, MTLSamplerAddressMode
        public const nint FilterNearest = 0, FilterLinear = 1, MipNotMipmapped = 0, MipNearest = 1, MipLinear = 2;
        public const nint AddressClampToEdge = 0, AddressMirrorClampToEdge = 1, AddressRepeat = 2, AddressMirrorRepeat = 3;

        // MTLCompareFunction (Never … Always as Unity's CompareFunction 1 … 8)
        public const nint CompareNever = 0, CompareLess = 1, CompareEqual = 2, CompareLessEqual = 3, CompareGreater = 4, CompareNotEqual = 5,
            CompareGreaterEqual = 6, CompareAlways = 7;

        // MTLStencilOperation
        public const nint StencilKeep = 0, StencilZero = 1, StencilReplace = 2, StencilIncrementClamp = 3, StencilDecrementClamp = 4, StencilInvert = 5,
            StencilIncrementWrap = 6, StencilDecrementWrap = 7;

        // MTLBlendFactor, MTLBlendOperation, MTLColorWriteMask
        public const nint BlendZero = 0, BlendOne = 1, BlendSourceColor = 2, BlendOneMinusSourceColor = 3, BlendSourceAlpha = 4, BlendOneMinusSourceAlpha = 5,
            BlendDestinationColor = 6, BlendOneMinusDestinationColor = 7, BlendDestinationAlpha = 8, BlendOneMinusDestinationAlpha = 9,
            BlendSourceAlphaSaturated = 10;
        public const nint BlendOpAdd = 0, BlendOpSubtract = 1, BlendOpReverseSubtract = 2, BlendOpMin = 3, BlendOpMax = 4;
        public const nint WriteRed = 8, WriteGreen = 4, WriteBlue = 2, WriteAlpha = 1;

        // MTLLoadAction, MTLStoreAction
        public const nint LoadDontCare = 0, LoadLoad = 1, LoadClear = 2;
        public const nint StoreDontCare = 0, StoreStore = 1, StoreMultisampleResolve = 2, StoreStoreAndMultisampleResolve = 3;

        // MTLPrimitiveType, MTLIndexType, MTLCullMode, MTLWinding, MTLPrimitiveTopologyClass
        public const nint PrimitivePoint = 0, PrimitiveLine = 1, PrimitiveLineStrip = 2, PrimitiveTriangle = 3, PrimitiveTriangleStrip = 4;
        public const nint IndexUInt32 = 1;
        public const nint CullNone = 0, CullFront = 1, CullBack = 2;
        public const nint WindingClockwise = 0, WindingCounterClockwise = 1;
        public const nint TopologyTriangle = 3;

        // MTLVertexFormat, MTLVertexStepFunction
        public const nint VertexUChar4Normalized = 9, VertexFloat = 28, VertexFloat2 = 29, VertexFloat3 = 30, VertexFloat4 = 31, VertexInt4 = 35, VertexUInt4 = 39;
        public const nint StepConstant = 0, StepPerVertex = 1;

        // MTLDataType (function constants)
        public const nint DataTypeUInt = 33, DataTypeBool = 53;

        // MTLCommandBufferStatus
        public const nint StatusCompleted = 4, StatusError = 5;

        // MTLGPUFamily
        public const nint FamilyApple1 = 1001, FamilyMac2 = 2002;

        // MTLTextureSwizzle
        public const byte SwizzleZero = 0, SwizzleOne = 1, SwizzleRed = 2, SwizzleGreen = 3, SwizzleBlue = 4, SwizzleAlpha = 5;

        const string MetalFramework = "/System/Library/Frameworks/Metal.framework/Metal";

        [DllImport(MetalFramework)]
        [OniMoono.Desktop.D3d11.NotNative("the Objective-C runtime and Metal (macOS), outside the Windows SDK headers the check compiles against")]
        public static extern nint MTLCreateSystemDefaultDevice();

        // ----- Calls with struct arguments -----

        public static unsafe void SetViewport(nint encoder, in MTLViewport v)
            => ((delegate* unmanaged<nint, nint, MTLViewport, void>)MsgSend)(encoder, S.setViewport, v);

        public static unsafe void SetScissor(nint encoder, in MTLScissorRect r)
            => ((delegate* unmanaged<nint, nint, MTLScissorRect, void>)MsgSend)(encoder, S.setScissorRect, r);

        public static unsafe void SetClearColor(nint attachment, in MTLClearColor c)
            => ((delegate* unmanaged<nint, nint, MTLClearColor, void>)MsgSend)(attachment, S.setClearColor, c);

        public static unsafe void SetDrawableSize(nint layer, double width, double height)
            => ((delegate* unmanaged<nint, nint, CGSize, void>)MsgSend)(layer, S.setDrawableSize, new CGSize(width, height));

        public static unsafe void SetDepthBias(nint encoder, float bias, float slope, float clamp)
            => ((delegate* unmanaged<nint, nint, float, float, float, void>)MsgSend)(encoder, S.setDepthBias, bias, slope, clamp);

        public static unsafe void SetSwizzle(nint descriptor, byte r, byte g, byte b, byte a)
            => ((delegate* unmanaged<nint, nint, uint, void>)MsgSend)(descriptor, S.setSwizzle, (uint)(r | g << 8 | b << 16 | a << 24));

        public static unsafe void CopyBufferToTexture(nint blit, nint buffer, nuint offset, nuint bytesPerRow, nuint bytesPerImage, MTLSize size, nint texture, nuint slice, nuint level, MTLOrigin origin)
            => ((delegate* unmanaged<nint, nint, nint, nuint, nuint, nuint, MTLSize, nint, nuint, nuint, MTLOrigin, void>)MsgSend)(
                blit, S.copyFromBufferToTexture, buffer, offset, bytesPerRow, bytesPerImage, size, texture, slice, level, origin);

        public static unsafe void CopyTextureToBuffer(nint blit, nint texture, nuint slice, nuint level, MTLOrigin origin, MTLSize size, nint buffer, nuint offset, nuint bytesPerRow, nuint bytesPerImage)
            => ((delegate* unmanaged<nint, nint, nint, nuint, nuint, MTLOrigin, MTLSize, nint, nuint, nuint, nuint, void>)MsgSend)(
                blit, S.copyFromTextureToBuffer, texture, slice, level, origin, size, buffer, offset, bytesPerRow, bytesPerImage);

        public static unsafe void CopyTextureToTexture(nint blit, nint source, nuint sourceSlice, nuint sourceLevel, MTLOrigin sourceOrigin, MTLSize size, nint target, nuint slice, nuint level, MTLOrigin origin)
            => ((delegate* unmanaged<nint, nint, nint, nuint, nuint, MTLOrigin, MTLSize, nint, nuint, nuint, MTLOrigin, void>)MsgSend)(
                blit, S.copyFromTextureToTexture, source, sourceSlice, sourceLevel, sourceOrigin, size, target, slice, level, origin);

        public static unsafe void DrawIndexed(nint encoder, nint primitive, nuint count, nint indexBuffer, nuint indexOffset, nint baseVertex)
            => ((delegate* unmanaged<nint, nint, nint, nuint, nint, nint, nuint, nuint, nint, nuint, void>)MsgSend)(
                encoder, S.drawIndexedPrimitives, primitive, count, IndexUInt32, indexBuffer, indexOffset, 1, baseVertex, 0);

        public static unsafe void Draw(nint encoder, nint primitive, nuint start, nuint count)
            => ((delegate* unmanaged<nint, nint, nint, nuint, nuint, void>)MsgSend)(encoder, S.drawPrimitives, primitive, start, count);

        public static unsafe void SetBytes(nint encoder, bool fragment, void* bytes, nuint length, nuint index)
            => ((delegate* unmanaged<nint, nint, void*, nuint, nuint, void>)MsgSend)(encoder, fragment ? S.setFragmentBytes : S.setVertexBytes, bytes, length, index);

        public static unsafe void SetVertexBuffer(nint encoder, nint buffer, nuint offset, nuint index)
            => ((delegate* unmanaged<nint, nint, nint, nuint, nuint, void>)MsgSend)(encoder, S.setVertexBuffer, buffer, offset, index);
    }
}
