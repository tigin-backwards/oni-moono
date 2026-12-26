using System.Text;
using System.Text.RegularExpressions;

enum Kind
{
    Constant,
    Type,
    Field,
    Function,
}

/// One static class of ours that binds a C library, and how its names map to the library's.
sealed class Surface
{
    /// The assembly and the class, by name: they are internal.
    public string Assembly, Type;
    /// The headers that declare the C names (scripts/c-header-check.sh puts them on the path).
    public string[] Headers;
    /// The library's name in DllImport, which no other class may import; null: function pointers.
    public string Library;
    /// The C name of one of our names, unless Names has it.
    public Func<Kind, string, string> Rule;
    /// The C name of an enum's member, by the enum's name and its own; null: Rule's for the member.
    public Func<string, string, string> EnumRule;
    /// Our name (Struct.field for a field) to the C one, where the rule does not give it.
    public Dictionary<string, string> Names = [];
    /// Names that are not the library's.
    public HashSet<string> Skip = [];
    /// Structs of which we declare only the start.
    public HashSet<string> Prefixes = [];
    /// Fields where nint stands for a pointer to something other than void, a struct or a function.
    public HashSet<string> Opaque = [];
    /// The namespace of another library's structs that functions take, under their C names: null for
    /// none. Of these only the size is checked.
    public string Foreign;
    /// Fields and functions known to differ in a type, not in its size: each with its reason in a
    /// comment.
    /// The check fails when one stops differing.
    public HashSet<string> Differs = [];
    /// Nested classes that hold function pointers under their C names.
    public HashSet<string> Tables = [];
    /// Constants declared by their type only: nested structs of one number standing for a C type of
    /// the same name (a handle, a boolean), whose size is checked.
    public bool Wrappers;
    /// C++ before the headers: what they expect to have been included.
    public string Prelude;
}

static class Surfaces
{
    /// PascalCase to UPPER_SNAKE; digits stay with the word before them.
    static string Upper(string name) => Split(name).ToUpperInvariant();

    static string Lower(string name) => Split(name).ToLowerInvariant();

    static string Split(string name)
    {
        var s = new StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            if (i > 0 && char.IsUpper(name[i]) && !char.IsUpper(name[i - 1])) s.Append('_');
            s.Append(name[i]);
        }
        return s.ToString();
    }

    static readonly Surface glConst = new()
    {
        Assembly = "OniMoono.Desktop",
        Type = "OniMoono.Desktop.Gl.GlConst",
        Headers = ["GL/glcorearb.h"],
        Rule = (_, name) => "GL_" + Upper(name),
        Names = new()
        {
            ["TexTarget1D"] = "GL_TEXTURE_1D",
            ["TexTarget2D"] = "GL_TEXTURE_2D",
            ["TexTarget3D"] = "GL_TEXTURE_3D",
            ["TexTarget1DArray"] = "GL_TEXTURE_1D_ARRAY",
            ["TexTarget2DArray"] = "GL_TEXTURE_2D_ARRAY",
            ["TexTarget2DMultisample"] = "GL_TEXTURE_2D_MULTISAMPLE",
            ["TexTarget2DMultisampleArray"] = "GL_TEXTURE_2D_MULTISAMPLE_ARRAY",
            ["TexTargetCubeMap"] = "GL_TEXTURE_CUBE_MAP",
            ["TexTargetCubeMapArray"] = "GL_TEXTURE_CUBE_MAP_ARRAY",
            ["TexTargetRectangle"] = "GL_TEXTURE_RECTANGLE",
            ["TexTargetBuffer"] = "GL_TEXTURE_BUFFER",
            ["TexCubeMapPositiveX"] = "GL_TEXTURE_CUBE_MAP_POSITIVE_X",
            ["RedFormat"] = "GL_RED",
            ["UnsignedShort4444"] = "GL_UNSIGNED_SHORT_4_4_4_4",
            ["UnsignedShort4444Rev"] = "GL_UNSIGNED_SHORT_4_4_4_4_REV",
            ["UnsignedShort565"] = "GL_UNSIGNED_SHORT_5_6_5",
            ["UnsignedShort1555Rev"] = "GL_UNSIGNED_SHORT_1_5_5_5_REV",
            ["UnsignedInt248"] = "GL_UNSIGNED_INT_24_8",
            ["Rgb5A1"] = "GL_RGB5_A1",
            ["R16F"] = "GL_R16F",
            ["Rg16F"] = "GL_RG16F",
            ["Rgba16F"] = "GL_RGBA16F",
            ["R32F"] = "GL_R32F",
            ["Rg32F"] = "GL_RG32F",
            ["Rgba32F"] = "GL_RGBA32F",
            ["R11G11B10F"] = "GL_R11F_G11F_B10F",
            ["Rgb9E5"] = "GL_RGB9_E5",
            ["Rgb10A2"] = "GL_RGB10_A2",
            ["R32I"] = "GL_R32I",
            ["Rg32I"] = "GL_RG32I",
            ["Rgba32I"] = "GL_RGBA32I",
            ["Rgba16UI"] = "GL_RGBA16UI",
            ["DepthComponent32F"] = "GL_DEPTH_COMPONENT32F",
            ["Depth32FStencil8"] = "GL_DEPTH32F_STENCIL8",
            ["CompressedRgbS3tcDxt1"] = "GL_COMPRESSED_RGB_S3TC_DXT1_EXT",
            ["CompressedRgbaS3tcDxt5"] = "GL_COMPRESSED_RGBA_S3TC_DXT5_EXT",
            ["NoneBuffer"] = "GL_NONE",
            ["FrontFace"] = "GL_FRONT",
            ["BackFace"] = "GL_BACK",
            ["NotEqual"] = "GL_NOTEQUAL",
            ["FloatType"] = "GL_FLOAT",
            ["IntType"] = "GL_INT",
            ["UnsignedIntType"] = "GL_UNSIGNED_INT",
            ["BoolType"] = "GL_BOOL",
            ["UintVec2"] = "GL_UNSIGNED_INT_VEC2",
            ["UintVec3"] = "GL_UNSIGNED_INT_VEC3",
            ["UintVec4"] = "GL_UNSIGNED_INT_VEC4",
            ["RendererName"] = "GL_RENDERER",
            ["Sampler1D"] = "GL_SAMPLER_1D",
            ["Sampler2D"] = "GL_SAMPLER_2D",
            ["Sampler3D"] = "GL_SAMPLER_3D",
            ["Sampler1DShadow"] = "GL_SAMPLER_1D_SHADOW",
            ["Sampler2DShadow"] = "GL_SAMPLER_2D_SHADOW",
            ["Sampler2DRect"] = "GL_SAMPLER_2D_RECT",
            ["Sampler2DRectShadow"] = "GL_SAMPLER_2D_RECT_SHADOW",
            ["Sampler1DArray"] = "GL_SAMPLER_1D_ARRAY",
            ["Sampler2DArray"] = "GL_SAMPLER_2D_ARRAY",
            ["Sampler1DArrayShadow"] = "GL_SAMPLER_1D_ARRAY_SHADOW",
            ["Sampler2DArrayShadow"] = "GL_SAMPLER_2D_ARRAY_SHADOW",
            ["Sampler2DMultisample"] = "GL_SAMPLER_2D_MULTISAMPLE",
            ["Sampler2DMultisampleArray"] = "GL_SAMPLER_2D_MULTISAMPLE_ARRAY",
            ["IntSampler1D"] = "GL_INT_SAMPLER_1D",
            ["IntSampler2D"] = "GL_INT_SAMPLER_2D",
            ["IntSampler3D"] = "GL_INT_SAMPLER_3D",
            ["IntSampler2DRect"] = "GL_INT_SAMPLER_2D_RECT",
            ["IntSampler1DArray"] = "GL_INT_SAMPLER_1D_ARRAY",
            ["IntSampler2DArray"] = "GL_INT_SAMPLER_2D_ARRAY",
            ["IntSampler2DMultisample"] = "GL_INT_SAMPLER_2D_MULTISAMPLE",
            ["IntSampler2DMultisampleArray"] = "GL_INT_SAMPLER_2D_MULTISAMPLE_ARRAY",
            ["UnsignedIntSampler1D"] = "GL_UNSIGNED_INT_SAMPLER_1D",
            ["UnsignedIntSampler2D"] = "GL_UNSIGNED_INT_SAMPLER_2D",
            ["UnsignedIntSampler3D"] = "GL_UNSIGNED_INT_SAMPLER_3D",
            ["UnsignedIntSampler2DRect"] = "GL_UNSIGNED_INT_SAMPLER_2D_RECT",
            ["UnsignedIntSampler1DArray"] = "GL_UNSIGNED_INT_SAMPLER_1D_ARRAY",
            ["UnsignedIntSampler2DArray"] = "GL_UNSIGNED_INT_SAMPLER_2D_ARRAY",
            ["UnsignedIntSampler2DMultisample"] = "GL_UNSIGNED_INT_SAMPLER_2D_MULTISAMPLE",
            ["UnsignedIntSampler2DMultisampleArray"] = "GL_UNSIGNED_INT_SAMPLER_2D_MULTISAMPLE_ARRAY",
        },
    };

    static readonly Surface glNative = new()
    {
        Assembly = "OniMoono.Desktop",
        Type = "OniMoono.Desktop.Gl.GlNative",
        Headers = ["GL/glcorearb.h"],
        Rule = (_, name) => name,
        Skip = ["Lookup"],
    };

    static readonly Surface glBindless = new()
    {
        Assembly = "OniMoono.Desktop",
        Type = "OniMoono.Desktop.Gl.GlBindless",
        Headers = ["GL/glcorearb.h"],
        Rule = (kind, name) => kind == Kind.Constant ? "GL_" + Upper(name) : "gl" + char.ToUpperInvariant(name[0]) + name[1..],
        Names = new()
        {
            ["getTextureSamplerHandle"] = "glGetTextureSamplerHandleARB",
            ["makeResident"] = "glMakeTextureHandleResidentARB",
            ["makeNonResident"] = "glMakeTextureHandleNonResidentARB",
            ["programUniformHandle"] = "glProgramUniformHandleui64ARB",
            ["isResident"] = "glIsTextureHandleResidentARB",
        },
        Skip = ["GlResidencyCalls"],
    };

    static readonly Surface freeType = new()
    {
        Assembly = "OniMoono.UnityEngine",
        Type = "OniMoono.Engine.Text.FT",
        Library = "freetype",
        Headers = ["ft2build.h", "freetype/freetype.h", "freetype/ftoutln.h", "freetype/ftsynth.h"],
        Rule = (kind, name) => kind is Kind.Constant or Kind.Type ? "FT_" + name : name,
        Names = new()
        {
            ["GlyphMetrics"] = "FT_Glyph_Metrics",
            ["SizeMetrics"] = "FT_Size_Metrics",
        },
        // FreeType keeps an internal pointer after what it documents of these.
        Prefixes = ["GlyphSlotRec", "SizeRec", "FaceRec"],
        // FT_CharMap*, which we never read.
        Opaque = ["FaceRec.charmaps"],
        // Unsigned since FreeType 2.13.3 (the shipped library is 2.14.3).
        Differs = ["Outline.n_contours", "Outline.n_points", "Outline.contours"],
    };

    static readonly Surface stb = new()
    {
        Assembly = "OniMoono.UnityEngine",
        Type = "OniMoono.Engine.StbImage",
        Library = "stb",
        Headers = ["stb_image.h", "stb_image_write.h"],
        Rule = (_, name) => name,
    };

    static readonly Surface shaderc = new()
    {
        Assembly = "OniMoono.Desktop",
        Type = "OniMoono.Desktop.Vulkan.Shaderc",
        Library = "shaderc_shared",
        Headers = ["shaderc/shaderc.h"],
        Rule = (kind, name) => kind == Kind.Constant ? "shaderc_" + Lower(name) : name,
        Names = new()
        {
            ["SpirvVersion13"] = "shaderc_spirv_version_1_3",
            ["EnvVersionVulkan11"] = "shaderc_env_version_vulkan_1_1",
        },
    };

    static readonly Surface vma = new()
    {
        Assembly = "OniMoono.Desktop",
        Type = "OniMoono.Desktop.Vulkan.Vma",
        Library = "vma",
        Headers = ["vk_mem_alloc.h"],
        Rule = (kind, name) => kind switch
        {
            Kind.Constant => "VMA_" + Upper(name),
            Kind.Type => "Vma" + name,
            _ => name,
        },
        // Pointers to Vulkan's and VMA's structs and flags that are always null.
        Opaque = ["AllocatorCreateInfo.pTypeExternalMemoryHandleTypes", "AllocationInfo.pName"],
        // Vulkan's own, whose fields its surface checks: only the size here.
        Foreign = "OniMoono.Desktop.Vulkan.Vk",
    };

    static readonly Surface glfw = new()
    {
        Assembly = "OniMoono.Desktop",
        Type = "OniMoono.Desktop.Glfw",
        Headers = ["GLFW/glfw3.h", "GLFW/glfw3native.h"],
        // Every system's window functions, with the types they name declared here instead of by
        // that system's headers (GLFW_NATIVE_INCLUDE_NONE): their widths are Linux's. HWND is
        // Vulkan's surface's, below.
        Prelude = """
            #define GLFW_INCLUDE_VULKAN
            #define GLFW_EXPOSE_NATIVE_WIN32
            #define GLFW_EXPOSE_NATIVE_COCOA
            #define GLFW_EXPOSE_NATIVE_X11
            #define GLFW_NATIVE_INCLUDE_NONE
            typedef uint32_t CGDirectDisplayID;
            typedef struct objc_object* id;
            typedef struct _XDisplay Display;
            typedef uintptr_t RRCrtc, RROutput, Window; // X's unsigned long, where X is

            """,
        Rule = (kind, name) => kind == Kind.Field ? char.ToLowerInvariant(name[0]) + name[1..] : name,
        EnumRule = (type, name) => type switch
        {
            // Number0 and Kp0 are GLFW_KEY_0 and GLFW_KEY_KP_0; F1 is GLFW_KEY_F1.
            "GlfwKey" => "GLFW_KEY_" + Upper(Regex.Replace(Regex.Replace(name, "(?<=[a-z])([0-9])$", "_$1"), "^Number_", "")),
            "GlfwModifier" => "GLFW_MOD_" + Upper(name),
            _ => "GLFW_" + Upper(name),
        },
        Names = new() { ["GlfwVidMode"] = "GLFWvidmode", ["GlfwImage"] = "GLFWimage" },
        Foreign = "OniMoono.Desktop.Vulkan.Vk",
    };

    static readonly Surface sdl = new()
    {
        Assembly = "OniMoono",
        Type = "OniMoono.Host.Launcher.Sdl",
        Headers = ["SDL3/SDL.h", "SDL3_ttf/SDL_ttf.h"],
        Rule = SdlName,
        Names = new()
        {
            ["EventThemeChanged"] = "SDL_EVENT_SYSTEM_THEME_CHANGED",
            ["KeyKpEnter"] = "SDLK_KP_ENTER",
            ["KeyBack"] = "SDLK_AC_BACK",
            ["KeyForward"] = "SDLK_AC_FORWARD",
            // The key that opens a context menu; SDLK_MENU is another.
            ["KeyMenu"] = "SDLK_APPLICATION",
            ["TouchMouse"] = "SDL_TOUCH_MOUSEID",
            ["TtfRenderTextBlended"] = "TTF_RenderText_Blended",
            ["Free"] = "SDL_free",
            ["SubString"] = "TTF_SubString",
            ["FileFilter"] = "SDL_DialogFileFilter",
            ["Vertex.X"] = "position.x",
            ["Vertex.Y"] = "position.y",
            ["Vertex.R"] = "color.r",
            ["Vertex.G"] = "color.g",
            ["Vertex.B"] = "color.b",
            ["Vertex.A"] = "color.a",
            ["Vertex.U"] = "tex_coord.x",
            ["Vertex.V"] = "tex_coord.y",
        },
        // SDL takes the number of events as an int.
        Differs = ["RegisterEvents"],
    };

    static string SdlName(Kind kind, string name)
    {
        switch (kind)
        {
            case Kind.Function: return name.StartsWith("Ttf", StringComparison.Ordinal) ? "TTF_" + name[3..] : "SDL_" + name;
            case Kind.Type: return "SDL_" + name;
            case Kind.Field: return Lower(name);
        }
        // SDL runs the words of these prefixes, and of a key's name, together.
        foreach (var (ours, c) in new[]
                 {
                     ("Key", "SDLK_"), ("Mod", "SDL_KMOD_"), ("PixelFormat", "SDL_PIXELFORMAT_"), ("TextureAccess", "SDL_TEXTUREACCESS_"),
                     ("BlendMode", "SDL_BLENDMODE_"), ("ScaleMode", "SDL_SCALEMODE_"), ("Theme", "SDL_SYSTEM_THEME_"),
                 })
            if (name.StartsWith(ours, StringComparison.Ordinal)) return c + name[ours.Length..].ToUpperInvariant();
        return "SDL_" + Upper(name);
    }

    static readonly Surface vulkan = new()
    {
        Assembly = "OniMoono.Desktop",
        Type = "OniMoono.Desktop.Vulkan.Vk",
        Headers = ["vulkan/vulkan_core.h", "vulkan/vulkan_win32.h"],
        // Types and functions have their C names; the generator lists the other names.
        Rule = (kind, name) => kind is Kind.Type or Kind.Function ? name : throw new DeclarationException($"Vk's {name} is not in tools/VkBindGen/names.txt"),
        Names = VulkanNames(),
        Tables = ["GlobalFunctions", "InstanceFunctions", "DeviceFunctions"],
        Wrappers = true,
        // vulkan_win32.h wants Windows' types: Windows' own there, their sizes elsewhere.
        Prelude = """
            #ifdef _WIN32
            #define WIN32_LEAN_AND_MEAN
            #define NOMINMAX
            #include <windows.h>
            #include <intrin.h>
            #else
            typedef void* HANDLE;
            typedef void* HINSTANCE;
            typedef void* HWND;
            typedef void* HMONITOR;
            typedef const char16_t* LPCWSTR;
            typedef uint32_t DWORD;
            struct SECURITY_ATTRIBUTES;
            #endif

            """,
    };

    static Dictionary<string, string> VulkanNames()
    {
        using var reader = new StreamReader(typeof(Surfaces).Assembly.GetManifestResourceStream("vulkan-names")!);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(' ')).ToDictionary(p => p[0], p => p[1]);
    }

    public static readonly Surface[] All = [glConst, glNative, glBindless, freeType, stb, shaderc, vulkan, vma, glfw, sdl];
}
