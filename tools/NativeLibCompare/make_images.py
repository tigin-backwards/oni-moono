"""Images for compare.py in the forms stb decodes other than PNG, from one picture: JPEG (baseline
and progressive, each chroma subsampling, gray, CMYK, cut short), BMP, TGA and GIF. Needs Pillow.
python3 tools/NativeLibCompare/make_images.py PICTURE FOLDER"""

import os
import sys

from PIL import Image

picture, folder = sys.argv[1:]
os.makedirs(folder, exist_ok=True)
whole = Image.open(picture).convert('RGB')
for size in ((512, 384), (333, 217), (17, 9), (1, 1)):
    image = whole.resize(size)
    base = os.path.join(folder, f'{size[0]}x{size[1]}')
    for quality in (30, 75, 95):
        for progressive in (False, True):
            for subsampling in (0, 1, 2):
                image.save(
                    f'{base}-q{quality}-{"p" if progressive else "b"}{subsampling}.jpg', quality=quality, progressive=progressive, subsampling=subsampling
                )
    image.convert('L').save(base + '-gray.jpg')
    image.convert('CMYK').save(base + '-cmyk.jpg')
    image.save(base + '-restarts.jpg', restart_marker_blocks=3)
    for mode in ('RGB', 'L', 'P', '1'):
        image.convert(mode).save(f'{base}-{mode}.bmp')
    image.save(base + '.tga')
    image.convert('RGBA').save(base + '-rle.tga', compression='tga_rle')
    image.convert('P').save(base + '.gif')
    with open(f'{base}-q75-b2.jpg', 'rb') as f:
        data = f.read()
    with open(base + '-cut.jpg', 'wb') as f:
        f.write(data[: len(data) * 2 // 3])
