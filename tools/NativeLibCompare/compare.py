"""Two builds of the player's native libraries on the same work: what each draws, decodes, encodes
and compiles, and the drivers its SDL has. Prints each kind as equal or what differs; 1 when
something does. A runs twice: what A doesn't repeat (stb leaves memory it never wrote in a JPEG
cut short) is listed and not compared.
  python3 -I tools/NativeLibCompare/compare.py FOLDER_A FOLDER_B FONTS IMAGES SHADERS
FONTS, IMAGES and SHADERS are searched for *.ttf and *.otf, images, and *.vert, *.frag and *.comp
in GLSL. On Windows and macOS it takes their files, with their Python. Each side runs in a process of its own (compare.py --side ...)."""

import ctypes, glob, hashlib, json, os, re, subprocess, sys, time
from ctypes import POINTER, byref, c_byte, c_char_p, c_int, c_long, c_short, c_size_t, c_ubyte, c_uint, c_ushort, c_void_p

SIZES = (9, 14, 20, 37, 64)


def library(folder, name):
    if os.name == 'nt':
        name = {'libSDL3.so.0': 'SDL3.dll', 'libSDL3_ttf.so.0': 'SDL3_ttf.dll'}.get(name) or name.removeprefix('lib').replace('.so', '.dll')
    elif sys.platform == 'darwin':
        name = {'libSDL3.so.0': 'libSDL3.0.dylib', 'libSDL3_ttf.so.0': 'libSDL3_ttf.0.dylib'}.get(name) or name.replace('.so', '.dylib')
    for path in (os.path.join(folder, name), *glob.glob(os.path.join(glob.escape(folder), '**', name), recursive=True)):
        if os.path.exists(path):
            return ctypes.CDLL(path)
    sys.exit(f'{folder} has no {name}')


def files(folder, *endings):
    return sorted(p for p in glob.glob(os.path.join(glob.escape(folder), '**', '*'), recursive=True) if p.lower().endswith(endings) and os.path.isfile(p))


class Bitmap(ctypes.Structure):
    _fields_ = [
        ('rows', c_uint),
        ('width', c_uint),
        ('pitch', c_int),
        ('buffer', c_void_p),
        ('grays', c_ushort),
        ('mode', c_ubyte),
        ('palette_mode', c_ubyte),
        ('palette', c_void_p),
    ]


class Slot(ctypes.Structure):  # FT_GlyphSlotRec up to bitmap_top
    _fields_ = [
        ('library', c_void_p), ('face', c_void_p), ('next', c_void_p), ('index', c_uint), ('generic', c_void_p * 2), ('metrics', c_long * 8),
        ('linear', c_long * 2), ('advance', c_long * 2), ('format', c_uint), ('bitmap', Bitmap), ('left', c_int), ('top', c_int),
    ]  # fmt: skip


class Face(ctypes.Structure):  # FT_FaceRec up to glyph
    _fields_ = [
        ('num_faces', c_long), ('face_index', c_long), ('face_flags', c_long), ('style_flags', c_long), ('num_glyphs', c_long), ('family', c_char_p), ('style', c_char_p),
        ('num_fixed_sizes', c_int), ('available_sizes', c_void_p), ('num_charmaps', c_int), ('charmaps', c_void_p), ('generic', c_void_p * 2), ('bbox', c_long * 4),
        ('units_per_EM', c_ushort), ('metrics', c_short * 7), ('glyph', POINTER(Slot)),
    ]  # fmt: skip


def fonts(folder, where):
    """Each glyph's metrics and pixels, plain, as a distance field, hinted and in color."""
    ft = library(folder, 'libfreetype.so')
    lib = c_void_p()
    assert ft.FT_Init_FreeType(byref(lib)) == 0
    version = [c_int() for _ in range(3)]
    ft.FT_Library_Version(lib, *map(byref, version))
    out = {'version': '.'.join(str(v.value) for v in version)}
    for path in files(where, '.ttf', '.otf', '.ttc'):
        face = POINTER(Face)()
        error = ft.FT_New_Face(lib, path.encode(), c_long(0), byref(face))
        h, drawn = hashlib.sha256(str(error).encode()), 0
        if not error:
            count = face.contents.num_glyphs
            for size in SIZES:
                h.update(bytes([ft.FT_Set_Pixel_Sizes(face, 0, size) & 255]))
                for glyph in range(0, count, max(1, count // 400)):
                    # default, no hinting, auto-hinter, color; then the slot drawn
                    for flags, mode in ((0, 0), (2, 0), (32, 0), (1 << 20, 0), (0, 5), (0, 2)):
                        if mode == 5 and size > 20:
                            continue
                        e = ft.FT_Load_Glyph(face, glyph, flags)
                        slot = face.contents.glyph
                        if not e and (slot.contents.format != 0x62697473 or mode == 5):
                            e = ft.FT_Render_Glyph(slot, mode)
                        s = slot.contents
                        h.update(repr((e, list(s.metrics), list(s.advance), s.left, s.top, s.bitmap.rows, s.bitmap.width, s.bitmap.mode)).encode())
                        if not e and s.bitmap.buffer and s.bitmap.pitch > 0:
                            h.update(ctypes.string_at(s.bitmap.buffer, s.bitmap.rows * s.bitmap.pitch))
                            drawn += 1
            ft.FT_Done_Face(face)
        out[os.path.basename(path)] = [drawn, h.hexdigest()[:16]]
    return out


def images(folder, where):
    """Each image's pixels in 4 and in its own channels, and a JPEG and PNG of them."""
    stb = library(folder, 'libstb.so')
    stb.stbi_load_from_memory.restype = c_void_p
    write = ctypes.CFUNCTYPE(None, c_void_p, POINTER(c_byte), c_int)
    out = {}
    for path in files(where, '.png', '.jpg', '.jpeg', '.bmp', '.tga', '.gif', '.psd'):
        with open(path, 'rb') as f:
            data = f.read()
        h = hashlib.sha256()
        for channels in (4, 0):
            x, y, n = c_int(), c_int(), c_int()
            pixels = stb.stbi_load_from_memory(data, len(data), byref(x), byref(y), byref(n), channels)
            h.update(repr((bool(pixels), x.value, y.value, n.value)).encode())
            if not pixels:
                continue
            c = channels or n.value
            h.update(ctypes.string_at(pixels, x.value * y.value * c))
            keep = write(lambda _, at, size, h=h: h.update(ctypes.string_at(at, size)))
            stb.stbi_write_jpg_to_func(keep, None, x, y, c, c_void_p(pixels), 75)
            stb.stbi_write_png_to_func(keep, None, x, y, c, c_void_p(pixels), 0)
            stb.stbi_image_free(c_void_p(pixels))
        out[os.path.relpath(path, where)] = h.hexdigest()[:16]
    return out


def shaders(folder, where):
    """Each GLSL shader's SPIR-V or errors, for Vulkan 1.3, plain and optimized."""
    sc = library(folder, 'libshaderc_shared.so')
    for name in ('compiler_initialize', 'compile_options_initialize', 'compile_into_spv', 'result_get_bytes', 'result_get_error_message'):
        getattr(sc, 'shaderc_' + name).restype = c_void_p
    sc.shaderc_result_get_length.restype = c_size_t
    compiler = c_void_p(sc.shaderc_compiler_initialize())
    out = {}
    for path in files(where, '.vert', '.frag', '.comp'):
        with open(path, 'rb') as f:
            text = f.read()
        # glslang reads past the end of this pragma's words (TParseContext::handlePragma asks for the
        # fourth of one), and crashes or not by what lies there: a broken shader of its own tests.
        if re.search(rb'#\s*pragma\s+STDGL\s*$', text, re.M):
            continue
        h, compiled = hashlib.sha256(), 0
        for level in (0, 2):
            options = c_void_p(sc.shaderc_compile_options_initialize())
            sc.shaderc_compile_options_set_target_env(options, 0, (1 << 22) | (3 << 12))
            sc.shaderc_compile_options_set_optimization_level(options, level)
            kind = {'.vert': 0, '.frag': 1, '.comp': 2}[path[-5:]]
            r = c_void_p(sc.shaderc_compile_into_spv(compiler, text, c_size_t(len(text)), kind, b'shader', b'main', options))
            status = sc.shaderc_result_get_compilation_status(r)
            compiled += status == 0
            h.update(repr((status, ctypes.string_at(sc.shaderc_result_get_error_message(r)))).encode())
            h.update(ctypes.string_at(sc.shaderc_result_get_bytes(r), sc.shaderc_result_get_length(r)))
            sc.shaderc_result_release(r)
            sc.shaderc_compile_options_release(options)
        out[os.path.relpath(path, where)] = [compiled, h.hexdigest()[:16]]
    return out


def services(folder):
    """The libraries and D-Bus services the SDL file names (Linux): the systems it can turn to that
    no driver list shows, as input methods and libusb. Without glibc's own parts, which an older
    glibc links on their own."""
    path = os.path.join(folder, 'libSDL3.so.0')
    if not os.path.exists(path):
        return []
    with open(path, 'rb') as f:
        names = set(re.findall(rb'(?<![\w./-])(?:lib[\w+.-]+\.so(?:\.\d+)*|(?:org|com)(?:\.\w+){2,})(?=\0)', f.read()))
    return sorted(n.decode() for n in names if not re.match(rb'lib(c|m|dl|pthread|rt)\.so', n))


def drivers(folder):
    sdl = library(folder, 'libSDL3.so.0')
    out = {'version': sdl.SDL_GetVersion(), 'services': services(folder)}
    for kind in ('Video', 'Audio', 'Render', 'Camera', 'GPU'):
        get = getattr(sdl, f'SDL_Get{kind}Driver')
        get.restype = c_char_p
        out[kind] = [get(i).decode() for i in range(getattr(sdl, f'SDL_GetNum{kind}Drivers')())]
    ttf = library(folder, 'libSDL3_ttf.so.0')
    out['ttf'] = ttf.TTF_Version()
    for name in ('FreeType', 'HarfBuzz'):
        v = [c_int() for _ in range(3)]
        getattr(ttf, f'TTF_Get{name}Version')(*map(byref, v))
        out[name] = [x.value for x in v]
    return out


def side(folder, where_fonts, where_images, where_shaders):
    out, seconds = {}, {}
    answer = os.fdopen(os.dup(1), 'w')
    os.dup2(2, 1)  # (glslang prints)
    for name, work in (('drivers', lambda: drivers(folder)), ('fonts', lambda: fonts(folder, where_fonts)), ('images', lambda: images(folder, where_images)), ('shaders', lambda: shaders(folder, where_shaders))):  # fmt: skip
        start = time.process_time()
        out[name] = work()
        seconds[name] = round(time.process_time() - start, 2)
    json.dump([out, seconds], answer)


def main():
    a, b, *rest = sys.argv[1:]
    results = []
    for folder in (a, b, a):
        r = subprocess.run([sys.executable, '-I', os.path.abspath(__file__), '--side', folder, *rest], capture_output=True, text=True)
        if r.returncode:
            sys.exit(f'{folder}: ended with {r.returncode}\n{r.stderr[-2000:]}')
        results.append(json.loads(r.stdout))
    (one, time_a), (two, time_b), (again, _) = results
    different = 0
    for kind in one:
        keys = sorted({*one[kind], *two[kind]})
        unsteady = [k for k in keys if one[kind].get(k) != again[kind].get(k)]
        off = [k for k in keys if one[kind].get(k) != two[kind].get(k) and k not in unsteady]
        different += len(off)
        print(f'{kind}: {len(keys) - len(unsteady)} compared, {len(off) or "none"} different; {time_a[kind]} s and {time_b[kind]} s of CPU time')
        if unsteady:
            print(f'  not the same in two runs of {a}: {" ".join(unsteady)}')
        for k in off[:12]:
            print(f'  {k}: {one[kind].get(k)} and {two[kind].get(k)}')
    if any(len(one[k]) < 2 for k in one):
        sys.exit('nothing to compare for one kind')
    sys.exit(bool(different))


if sys.argv[1:2] == ['--side']:
    side(*sys.argv[2:])
else:
    main()
