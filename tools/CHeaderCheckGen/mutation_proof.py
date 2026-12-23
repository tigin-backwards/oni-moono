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
