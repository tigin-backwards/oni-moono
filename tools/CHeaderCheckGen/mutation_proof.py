"""The C header check's mutation proof: in a scratch copy of the branch, the unchanged copy first
and last (each must pass), and between them one planted mistake per run, each of which must fail
scripts/c-header-check.sh with a static_assert that names it. The player is built again for each.
  python3 -I tools/CHeaderCheckGen/mutation_proof.py COPY   (COPY: `git archive HEAD` extracted
  elsewhere)"""

import pathlib
import subprocess
import sys

root = pathlib.Path(sys.argv[1])
gl = 'src/OniMoono.Desktop/Gl/Gl.cs'
native = 'src/OniMoono.Desktop/Gl/GlNative.cs'
bindless = 'src/OniMoono.Desktop/Gl/GlBindless.cs'
ft = 'src/OniMoono.UnityEngine/TextCore/Engine/FreeType.cs'
sdl = 'src/OniMoono.Host/Launcher/Sdl.cs'
stb = 'src/OniMoono.UnityEngine/Core/StbImage.cs'
shaderc = 'src/OniMoono.Desktop/Vulkan/Shaderc.cs'
vma = 'src/OniMoono.Desktop/Vulkan/Vma.cs'
glfw = 'src/OniMoono.Desktop/Glfw/Glfw.cs'
# (what, [(file, old, new)], text the failing assertion must have)
MUTATIONS = [
    ('constant: wrong value', [(gl, 'DepthAttachment = 0x8D00', 'DepthAttachment = 0x8D20')], 'GlConst.DepthAttachment = 36128'),
    ('constant: two values swapped', [(gl, 'IncrWrap = 0x8507, DecrWrap = 0x8508', 'IncrWrap = 0x8508, DecrWrap = 0x8507')], 'GlConst.IncrWrap'),
    (
        'nested enum: wrong value',
        [
            (
                gl,
                'public const uint Texture0 = 0x84C0;',
                'public const uint Texture0 = 0x84C0; public enum Planted : uint { TextureMinFilter = 0x2801, TextureMagFilter = 0x2801 }',
            )
        ],
        'GlConst+Planted.TextureMagFilter',
    ),
    (
        'nested class: not read',
        [
            (
                gl,
                'public const uint Texture0 = 0x84C0;',
                'public const uint Texture0 = 0x84C0; public static class Planted { public const uint TextureMagFilter = 0x2801; }',
            )
        ],
        'a nested class, which the check does not read',
    ),
    ('enumerator: wrong value', [(ft, 'PIXEL_MODE_BGRA = 7', 'PIXEL_MODE_BGRA = 6')], 'FT.PIXEL_MODE_BGRA'),
    (
        'field: wrong offset (a field left out)',
        [(ft, '            public CLong linearVertAdvance;\n', '')],
        'GlyphSlotRec.advance: offset',
    ),
    (
        'field: two of one size swapped',
        [(ft, 'public ushort units_per_EM;\n            public short ascender;', 'public short ascender;\n            public ushort units_per_EM;')],
        'FaceRec.ascender: offset',
    ),
    ('field: wrong width', [(ft, 'public CLong linearVertAdvance;', 'public int linearVertAdvance;')], 'GlyphSlotRec.linearVertAdvance'),
    ('field: wrong signedness', [(ft, 'public ushort x_ppem, y_ppem;', 'public short x_ppem; public ushort y_ppem;')], 'SizeMetrics.x_ppem'),
    ('struct: wrong size', [(sdl, 'Size = 128)', 'Size = 120)')], 'the size of SDL_Event'),
    (
        'DllImport: a parameter too many',
        [
            (
                ft,
                'FT_Set_Pixel_Sizes(FaceRec* face, uint pixelWidth, uint pixelHeight);',
                'FT_Set_Pixel_Sizes(FaceRec* face, uint pixelWidth, uint pixelHeight, int more = 0);',
            )
        ],
        'signature of FT_Set_Pixel_Sizes',
    ),
    (
        'function pointer: double for a 64-bit integer',
        [
            (bindless, '<uint, int, ulong, void> programUniformHandle;', '<uint, int, double, void> programUniformHandle;'),
            (bindless, '<uint, int, ulong, void>)Glfw', '<uint, int, double, void>)Glfw'),
        ],
        'signature of glProgramUniformHandleui64ARB',
    ),
    (
        'OpenGL function: double for a float',
        [
            (native, '<uint, uint, float, void> glSamplerParameterf;', '<uint, uint, double, void> glSamplerParameterf;'),
            (native, '<uint, uint, float, void>)lookup("glSamplerParameterf"', '<uint, uint, double, void>)lookup("glSamplerParameterf"'),
        ],
        'signature of glSamplerParameterf',
    ),
    (
        'OpenGL function: a result of another width',
        [
            (native, '<uint, byte> glUnmapBuffer;', '<uint, int> glUnmapBuffer;'),
            (native, '<uint, byte>)lookup("glUnmapBuffer"', '<uint, int>)lookup("glUnmapBuffer"'),
        ],
        'signature of glUnmapBuffer',
    ),
    (
        'stb: a length of another width',
        [
            (
                stb,
                'static extern byte* stbi_load_from_memory(byte* buffer, int length,',
                'static extern byte* stbi_load_from_memory(byte* buffer, long length,',
            ),
            (stb, 'stbi_load_from_memory(p, file.Length,', 'stbi_load_from_memory(p, (long)file.Length,'),
        ],
        'signature of stbi_load_from_memory',
    ),
    (
        'stb: the callback without its context',
        [
            (stb, 'delegate* unmanaged<void*, void*, int, void> write', 'delegate* unmanaged<void*, int, void> write'),
            (
                'src/OniMoono.UnityEngine/Core/ImageConversion.cs',
                'static void Append(void* context, void* data, int size)',
                'static void Append(void* data, int size)',
            ),
            ('src/OniMoono.UnityEngine/Core/ImageConversion.cs', 'FromIntPtr((IntPtr)context)', 'FromIntPtr((IntPtr)data)'),
        ],
        'signature of stbi_write_jpg_to_func',
    ),
    (
        'stb: an import in another class',
        [
            (
                'src/OniMoono.UnityEngine/Core/ImageConversion.cs',
                '        [UnmanagedCallersOnly]\n        static void Append',
                '        [DllImport("stb")] static extern int stbi_is_hdr(byte* file);\n\n        [UnmanagedCallersOnly]\n        static void Append',
            )
        ],
        'imports stb outside',
    ),
    ('shaderc: another SPIR-V version', [(shaderc, 'SpirvVersion13 = 0x10300', 'SpirvVersion13 = 0x10400')], 'Shaderc.SpirvVersion13'),
    ('shaderc: another kind', [(shaderc, 'FragmentShader = 1,', 'FragmentShader = 2,')], 'Shaderc+Kind.FragmentShader'),
    (
        'shaderc: a version of another width',
        [
            (
                shaderc,
                'shaderc_compile_options_set_target_env(nint options, int target, uint version);',
                'shaderc_compile_options_set_target_env(nint options, int target, ulong version);',
            )
        ],
        'signature of shaderc_compile_options_set_target_env',
    ),
    ('VMA: another flag', [(vma, 'AllocationCreateMappedBit = 0x4', 'AllocationCreateMappedBit = 0x2')], 'Vma.AllocationCreateMappedBit'),
    ('VMA: a struct without its last field', [(vma, '            public ulong minAlignment;\n', '')], 'the size of VmaAllocationCreateInfo'),
    (
        'VMA: a function pointer left out',
        [(vma, 'vkCmdCopyBuffer, vkGetBufferMemoryRequirements2KHR,', 'vkGetBufferMemoryRequirements2KHR,')],
        'the size of VmaVulkanFunctions',
    ),
    ('VMA: two fields swapped', [(vma, 'public ulong offset, size;', 'public ulong size, offset;')], 'AllocationInfo.size: offset'),
    (
        "VMA: Vulkan's image for a buffer",
        [
            (vma, 'vmaDestroyImage(nint allocator, VkImage image,', 'vmaDestroyImage(nint allocator, VkBuffer image,'),
            (
                'src/OniMoono.Desktop/Vulkan/VkImages.cs',
                'Vma.vmaDestroyImage(vk.Allocator, r.Image,',
                'Vma.vmaDestroyImage(vk.Allocator, new VkBuffer(r.Image.VkHandle),',
            ),
            (
                'src/OniMoono.Desktop/Vulkan/VkImages.cs',
                'Vma.vmaDestroyImage(vk.Allocator, Image,',
                'Vma.vmaDestroyImage(vk.Allocator, new VkBuffer(Image.VkHandle),',
            ),
        ],
        'signature of vmaDestroyImage',
    ),
    ('glfw constant: another hint', [(glfw, 'GLFW_FOCUS_ON_SHOW = 0x0002000C', 'GLFW_FOCUS_ON_SHOW = 0x0002000B')], 'Glfw.GLFW_FOCUS_ON_SHOW'),
    ('glfw key: two swapped', [(glfw, 'Up = 265, PageUp = 266', 'Up = 266, PageUp = 265')], 'GlfwKey.PageUp'),
    ('glfw modifier: wrong bit', [(glfw, 'Alt = 0x04, Super = 0x08', 'Alt = 0x08, Super = 0x04')], 'GlfwModifier.Super'),
    (
        'glfw struct: a field left out',
        [(glfw, 'RedBits, GreenBits, BlueBits, RefreshRate', 'RedBits, GreenBits, RefreshRate')],
        'GlfwVidMode.RefreshRate: offset',
    ),
    (
        'glfw callback: a parameter short',
        [
            (
                glfw,
                'nint, int, int, int, int, void>, delegate* unmanaged[Cdecl]<nint, int, int, int, int, void>> glfwSetKeyCallback;',
                'nint, int, int, int, int, void>, delegate* unmanaged[Cdecl]<nint, int, int, int, void>> glfwSetKeyCallback;',
            ),
            (
                glfw,
                'nint, int, int, int, int, void>, delegate* unmanaged[Cdecl]<nint, int, int, int, int, void>>)Export("glfwSetKeyCallback")',
                'nint, int, int, int, int, void>, delegate* unmanaged[Cdecl]<nint, int, int, int, void>>)Export("glfwSetKeyCallback")',
            ),
        ],
        'signature of glfwSetKeyCallback',
    ),
    (
        'glfw function: a float for a double',
        [
            (glfw, '<double, void> glfwWaitEventsTimeout;', '<float, void> glfwWaitEventsTimeout;'),
            (glfw, '<double, void>)Export("glfwWaitEventsTimeout")', '<float, void>)Export("glfwWaitEventsTimeout")'),
            ('src/OniMoono.Desktop/Gl/RemotePresent.cs', 'glfwWaitEventsTimeout(0.1);', 'glfwWaitEventsTimeout(0.1f);'),
            ('src/OniMoono.Desktop/Gl/MainDispatcher.cs', 'glfwWaitEventsTimeout(0.05);', 'glfwWaitEventsTimeout(0.05f);'),
        ],
        'signature of glfwWaitEventsTimeout',
    ),
]


def check():
    """(verdict, lines): 'passes', 'fails', or 'broken' when the player does not build."""
    build = subprocess.run(
        ['bash', '-c', 'source scripts/env.sh; dotnet build src/OniMoono.Host -v q -nologo -clp:ErrorsOnly'], cwd=root, capture_output=True, text=True
    )
    if build.returncode != 0:
        return 'broken', [line for line in build.stdout.splitlines() if 'error' in line][:4]
    r = subprocess.run([str(root / 'scripts/c-header-check.sh')], capture_output=True, text=True)
    lines = (r.stdout + r.stderr).strip().splitlines()
    if r.returncode == 0:
        return ('passes' if any('every declaration matches' in line for line in lines) else 'broken'), lines
    return 'fails', [line for line in lines if 'static assertion failed' in line] or lines


wrong = 0


def control(label):
    global wrong
    verdict, lines = check()
    print(f'===== {label}: {verdict}', *lines[-2:], sep='\n  ', flush=True)
    wrong += verdict != 'passes'


control('control (unchanged)')
for name, edits, expected in MUTATIONS:
    saved = {}
    for rel, old, new in edits:
        p = root / rel
        text = p.read_text()
        saved.setdefault(p, text)
        assert text.count(old) == 1, (name, old)
        p.write_text(text.replace(old, new))
    try:
        verdict, lines = check()
    finally:
        for p, text in saved.items():
            p.write_text(text)
    named = [line for line in lines if expected in line]
    good = verdict == 'fails' and named
    print(f'===== {name}: {verdict} ({"names it" if named else "does not name it"})', *(named or lines)[:2], sep='\n  ', flush=True)
    wrong += not good
control('control again (restored)')
print('mutation proof:', 'ok' if wrong == 0 else f'{wrong} wrong verdicts')
sys.exit(1 if wrong else 0)
