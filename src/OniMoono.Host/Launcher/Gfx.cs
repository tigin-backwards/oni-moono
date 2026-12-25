#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace OniMoono.Host.Launcher
{
    internal enum Face { Regular, Medium, SemiBold, Mono }

    /// The launcher's drawing (LauncherWindow): SDL's renderer in the window's pixels, called in
    /// logical units times the display's scale. Rounded rectangles are white rounded squares made
    /// at the pixel radius they are drawn at (smooth edges at any scale), drawn as nine-slices and
    /// tinted; lines (a check mark) are antialiased geometry; text is SDL3_ttf's (HarfBuzz, FreeType) in the onimaxxing
    /// fonts embedded in the player (Gabarito, Red Hat Mono), with the system's CJK fonts after
    /// them for names in other scripts.
    internal sealed unsafe class Gfx : IDisposable
    {
        public readonly nint Window, Renderer;
        readonly nint engine;
        public float Scale = 1f;
        public Theme T = Theme.For(true);
        /// Rounded squares (and rings) at the exact pixel radius they are drawn at (Shape): sharp
        /// at any display scale, no texture shrunk from a large one.
        readonly Dictionary<(int Radius, int Ring), nint> shapes = new();
        readonly Dictionary<(Face, int), nint> fonts = new();
        readonly Dictionary<Face, (nint Data, int Length)> faceData = new();
        readonly List<(nint Data, int Length)> fallbacks = new();
        readonly Dictionary<(nint Font, string Text, int Wrap), TextEntry> texts = new();
        readonly Stack<Box> clips = new();
        int frame;

        sealed class TextEntry { public nint Text; public int W, H, Used; }

        public Gfx(nint window, nint renderer)
        {
            Window = window;
            Renderer = renderer;
            engine = Sdl.TtfCreateRendererTextEngine(renderer);
            Sdl.SetRenderDrawBlendMode(renderer, Sdl.BlendModeBlend);
            foreach (var (face, name) in new[] { (Face.Regular, "Gabarito-Regular.ttf"), (Face.Medium, "Gabarito-Medium.ttf"), (Face.SemiBold, "Gabarito-SemiBold.ttf"), (Face.Mono, "RedHatMono-Regular.ttf") })
                faceData[face] = Embedded(name);
            foreach (var path in FallbackFonts())
                try
                {
                    var bytes = File.ReadAllBytes(path);
                    var mem = Marshal.AllocHGlobal(bytes.Length);
                    Marshal.Copy(bytes, 0, mem, bytes.Length);
                    fallbacks.Add((mem, bytes.Length));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        static (nint, int) Embedded(string name)
        {
            using var stream = typeof(Gfx).Assembly.GetManifestResourceStream("launcher/" + name) ?? throw new FileNotFoundException(name);
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            var mem = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, mem, bytes.Length);
            return (mem, bytes.Length);
        }

        /// The system's fonts for the scripts Gabarito lacks (Cyrillic, Vietnamese's letters, and
        /// Chinese, Japanese and Korean for the translations and mod names), the first found of
        /// each group: the system's own UI fonts, as the game ships no font files SDL_ttf could
        /// read (its CJK fonts are TextMeshPro atlases). The launcher's language's CJK font comes
        /// first (LauncherText.Code), so its shared Han characters take that language's shapes
        /// (Japanese kanji from a Japanese font, not a Chinese one).
        static IEnumerable<string> FallbackFonts()
        {
            var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            string[] Win(params string[] names) => names.Select(n => Path.Combine(fonts, n)).ToArray();
            // (latin and cyrillic, zh, ja, ko)
            string[][] candidates = OperatingSystem.IsWindows()
                ? [Win("segoeui.ttf"), Win("msyh.ttc", "simsun.ttc"), Win("YuGothM.ttc", "msgothic.ttc"), Win("malgun.ttf")]
                : OperatingSystem.IsMacOS()
                ? [["/System/Library/Fonts/Supplemental/Arial Unicode.ttf"], ["/System/Library/Fonts/PingFang.ttc", "/System/Library/Fonts/Hiragino Sans GB.ttc"],
                   ["/System/Library/Fonts/ヒラギノ角ゴシック W3.ttc"], ["/System/Library/Fonts/AppleSDGothicNeo.ttc"]]
                : [["/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", "/usr/share/fonts/TTF/DejaVuSans.ttf", "/usr/share/fonts/dejavu/DejaVuSans.ttf", "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans.ttf"],
                   // (Noto Sans CJK's first face is its Japanese one; it covers the three.)
                   ["/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc", "/usr/share/fonts/noto-cjk/NotoSansCJK-Regular.ttc", "/usr/share/fonts/google-noto-cjk/NotoSansCJK-Regular.ttc",
                    "/usr/share/fonts/google-noto-sans-cjk-vf-fonts/NotoSansCJK-VF.ttc", "/usr/share/fonts/truetype/wqy/wqy-microhei.ttc", "/usr/share/fonts/wenquanyi/wqy-microhei/wqy-microhei.ttc",
                    "/usr/share/fonts/truetype/wqy/wqy-zenhei.ttc", "/usr/share/fonts/wenquanyi/wqy-zenhei/wqy-zenhei.ttc"]];
            int first = candidates.Length < 4 ? -1 : LauncherText.Code switch { "zh" => 1, "ja" => 2, "ko" => 3, _ => -1 };
            var order = Enumerable.Range(0, candidates.Length).ToList();
            if (first > 0) { order.Remove(first); order.Insert(1, first); }
            foreach (var group in order.Select(i => candidates[i]))
                foreach (var path in group)
                    if (File.Exists(path)) { yield return path; break; }
        }

        /// A white square with rounded corners and smooth edges: the nine-slice every rounded
        /// rectangle is drawn from.
        nint Shape(int radius, int ring = 0)
        {
            if (!shapes.TryGetValue((radius, ring), out var t)) shapes[(radius, ring)] = t = MakeRounded(radius, ring);
            return t;
        }

        nint MakeRounded(int radius, float ring = 0)
        {
            int size = radius * 2 + 2;
            var pixels = new byte[size * size * 4];
            float r = radius;
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float cx = x + 0.5f, cy = y + 0.5f;
                    float dx = Math.Max(0, Math.Max(r - cx, cx - (size - r))), dy = Math.Max(0, Math.Max(r - cy, cy - (size - r)));
                    float d = MathF.Sqrt(dx * dx + dy * dy);
                    float a = Math.Clamp(r - d + 0.5f, 0f, 1f);
                    // A ring: less the inside, `ring` in from the edge.
                    if (ring > 0) a = Math.Min(a, Math.Clamp(d - (r - ring) + 0.5f, 0f, 1f));
                    int i = (y * size + x) * 4;
                    pixels[i] = pixels[i + 1] = pixels[i + 2] = 255;
                    pixels[i + 3] = (byte)(a * 255);
                }
            return Texture(pixels, size, size);
        }

        /// A texture from RGBA bytes.
        public nint Texture(byte[] rgba, int w, int h)
        {
            var tex = Sdl.CreateTexture(Renderer, Sdl.PixelFormatAbgr8888, Sdl.TextureAccessStatic, w, h);
            if (tex == 0) return 0;
            fixed (byte* p = rgba) Sdl.UpdateTexture(tex, null, p, w * 4);
            Sdl.SetTextureBlendMode(tex, Sdl.BlendModeBlend);
            Sdl.SetTextureScaleMode(tex, Sdl.ScaleModeLinear);
            return tex;
        }

        /// A texture from an image file's bytes (PNG, JPEG, GIF's first frame), or 0.
        public nint Image(byte[] data, out int w, out int h)
        {
            w = h = 0;
            try
            {
                using var image = new OniMoono.Engine.StbImage(data, 4);
                w = image.Width;
                h = image.Height;
                return Texture(image.Pixels.ToArray(), w, h);
            }
            catch (Exception) { return 0; }
        }

        /// A texture from a decoded picture's pixels, or 0.
        public nint Texture(DecodedPicture.Pixels p) => p.Rgba.Length == 0 ? 0 : Texture(p.Rgba, p.W, p.H);

        public void Destroy(nint texture)
        {
            if (texture != 0) Sdl.DestroyTexture(texture);
        }

        // (Halves up, not to even: two edges a whole number of pixels apart stay so, or a border's
        // line vanishes and a circle comes out an oval.)
        Sdl.FRect Px(Box b)
        {
            float x = Snap(b.X), y = Snap(b.Y);
            return new(x, y, Snap(b.Right) - x, Snap(b.Bottom) - y);
        }

        float Snap(float units) => MathF.Floor(units * Scale + 0.5f);

        public void Clear(Rgba c)
        {
            Sdl.SetRenderDrawColorFloat(Renderer, c.R, c.G, c.B, 1f);
            Sdl.RenderClear(Renderer);
            frame++;
        }

        public void Fill(Box b, Rgba c, float radius = 0)
        {
            if (b.W <= 0 || b.H <= 0) return;
            var r = Px(b);
            if (radius <= 0)
            {
                Sdl.SetRenderDrawColorFloat(Renderer, c.R, c.G, c.B, c.A);
                Sdl.RenderFillRect(Renderer, &r);
                return;
            }
            float px = Math.Min(radius * Scale, Math.Min(r.W, r.H) / 2);
            int k = Math.Max(1, (int)MathF.Ceiling(px));
            var tex = Shape(k);
            Sdl.SetTextureColorModFloat(tex, c.R, c.G, c.B);
            Sdl.SetTextureAlphaModFloat(tex, c.A);
            Sdl.RenderTexture9Grid(Renderer, tex, null, k + 1, k + 1, k + 1, k + 1, px / k, &r);
        }

        /// A rounded outline of `width` over `inside` (the color under it).
        public void Frame(Box b, Rgba border, Rgba inside, float radius, float width = 1f)
        {
            Fill(b, border, radius);
            Fill(new Box(b.X + width, b.Y + width, b.W - 2 * width, b.H - 2 * width), inside, Math.Max(0, radius - width));
        }

        /// The keyboard's focus ring: a 2-unit line 2 units outside `b` (the crash window's
        /// cw_focus_ring), its corners following `radius`; a wider one grows outward.
        public void Ring(Box b, Rgba c, float radius, float width = 2) => Outline(b.Inset(-2 - width), c, radius + 2 + width, width);

        /// A rounded outline `width` units wide inside `b`, nothing filled (a circle when the
        /// radius is half the size).
        public void Outline(Box b, Rgba c, float radius, float width)
        {
            // The band's texture at the drawn pixel radius and width.
            var r = Px(b);
            float px = Math.Min(radius * Scale, Math.Min(r.W, r.H) / 2);
            int k = Math.Max(2, (int)MathF.Ceiling(px)), band = Math.Max(1, (int)MathF.Round(width * Scale));
            var tex = Shape(k, band);
            Sdl.SetTextureColorModFloat(tex, c.R, c.G, c.B);
            Sdl.SetTextureAlphaModFloat(tex, c.A);
            Sdl.RenderTexture9Grid(Renderer, tex, null, k + 1, k + 1, k + 1, k + 1, px / k, &r);
        }

        /// An antialiased polyline `width` units wide (a check mark): each segment a quad with a
        /// one-pixel fringe fading to transparent, in the window's pixels.
        public void Stroke(ReadOnlySpan<(float X, float Y)> points, float width, Rgba c)
        {
            if (points.Length < 2) return;
            int segments = points.Length - 1;
            var v = stackalloc Sdl.Vertex[segments * 8];
            var idx = stackalloc int[segments * 18];
            float half = Math.Max(0.5f, width * Scale / 2 - 0.5f);
            int nv = 0, ni = 0;
            for (int i = 0; i < segments; i++)
            {
                float ax = points[i].X * Scale, ay = points[i].Y * Scale, bx = points[i + 1].X * Scale, by = points[i + 1].Y * Scale;
                float dx = bx - ax, dy = by - ay, len = MathF.Sqrt(dx * dx + dy * dy);
                if (len < 1e-3f) continue;
                dx /= len; dy /= len;
                // Square ends reaching half the width past each point, so segments meet without a gap.
                ax -= dx * half; ay -= dy * half; bx += dx * half; by += dy * half;
                float nx = -dy, ny = dx;
                int o = nv;
                // Outer fringe (alpha 0), core edge, core edge, outer fringe: across the line.
                foreach (var (off, alpha) in new[] { (-(half + 1), 0f), (-half, c.A), (half, c.A), (half + 1, 0f) })
                {
                    v[nv++] = new Sdl.Vertex { X = ax + nx * off, Y = ay + ny * off, R = c.R, G = c.G, B = c.B, A = alpha };
                    v[nv++] = new Sdl.Vertex { X = bx + nx * off, Y = by + ny * off, R = c.R, G = c.G, B = c.B, A = alpha };
                }
                for (int s = 0; s < 3; s++)
                {
                    int p0 = o + s * 2;
                    idx[ni++] = p0; idx[ni++] = p0 + 1; idx[ni++] = p0 + 2;
                    idx[ni++] = p0 + 1; idx[ni++] = p0 + 3; idx[ni++] = p0 + 2;
                }
            }
            if (nv > 0) Sdl.RenderGeometry(Renderer, 0, v, nv, idx, ni);
        }

        /// `c` fading in down `b`: clear at its top, whole from `whole` (0..1 of its height) down.
        /// Eased at both ends (a smoothstep in strips), so no edge shows where it starts.
        public void FadeDown(Box b, Rgba c, float whole)
        {
            const int strips = 24;
            if (b.W <= 0 || b.H <= 0) return;
            var r = Px(b);
            var v = stackalloc Sdl.Vertex[(strips + 2) * 2];
            var idx = stackalloc int[(strips + 1) * 6];
            for (int i = 0; i <= strips + 1; i++)
            {
                float at = i > strips ? 1 : whole * i / strips, s = Math.Min(1f, (float)i / strips);
                float a = c.A * s * s * (3 - 2 * s), y = r.Y + r.H * at;
                v[2 * i] = new Sdl.Vertex { X = r.X, Y = y, R = c.R, G = c.G, B = c.B, A = a };
                v[2 * i + 1] = new Sdl.Vertex { X = r.X + r.W, Y = y, R = c.R, G = c.G, B = c.B, A = a };
            }
            for (int i = 0, n = 0; i <= strips; i++)
            {
                int o = 2 * i;
                idx[n++] = o; idx[n++] = o + 1; idx[n++] = o + 2;
                idx[n++] = o + 1; idx[n++] = o + 3; idx[n++] = o + 2;
            }
            Sdl.RenderGeometry(Renderer, 0, v, (strips + 2) * 2, idx, (strips + 1) * 6);
        }

        public void Picture(nint texture, Box b, float alpha = 1)
        {
            if (texture == 0) return;
            var r = Px(b);
            Sdl.SetTextureColorModFloat(texture, 1, 1, 1);
            Sdl.SetTextureAlphaModFloat(texture, alpha);
            Sdl.RenderTexture(Renderer, texture, null, &r);
        }

        /// The accessibility tree this frame builds (Ui.Ax), told of each text and clip.
        public A11yTree? Ax;

        public void PushClip(Box b)
        {
            Ax?.ClipPushed(b);
            if (clips.Count > 0)
            {
                var o = clips.Peek();
                float x = Math.Max(o.X, b.X), y = Math.Max(o.Y, b.Y);
                b = new Box(x, y, Math.Max(0, Math.Min(o.Right, b.Right) - x), Math.Max(0, Math.Min(o.Bottom, b.Bottom) - y));
            }
            clips.Push(b);
            SetClip(b);
        }

        public void PopClip()
        {
            Ax?.ClipPopped();
            clips.Pop();
            if (clips.Count > 0) SetClip(clips.Peek());
            else Sdl.SetRenderClipRect(Renderer, null);
        }

        void SetClip(Box b)
        {
            var f = Px(b);
            var r = new Sdl.Rect { X = (int)f.X, Y = (int)f.Y, W = (int)f.W, H = (int)f.H };
            Sdl.SetRenderClipRect(Renderer, &r);
        }

        public Box? Clip => clips.Count > 0 ? clips.Peek() : null;

        nint Font(Face face, float size)
        {
            int px = (int)MathF.Round(size * Scale);
            if (fonts.TryGetValue((face, px), out var font)) return font;
            var (data, length) = faceData[face];
            font = Sdl.TtfOpenFontIO(Sdl.IOFromConstMem((void*)data, (nuint)length), 1, px);
            if (font != 0)
            {
                foreach (var (fd, fl) in fallbacks)
                {
                    var fb = Sdl.TtfOpenFontIO(Sdl.IOFromConstMem((void*)fd, (nuint)fl), 1, px);
                    if (fb == 0) continue;
                    Sdl.TtfAddFallbackFont(font, fb);
                }
            }
            fonts[(face, px)] = font;
            return font;
        }

        /// Texts made (shaped) so far (ONI_LAUNCHER_TRACE).
        public int TextsMade;

        TextEntry Entry(string text, Face face, float size, float wrap)
        {
            var font = Font(face, size);
            int wrapPx = wrap > 0 ? Math.Max(1, (int)(wrap * Scale)) : 0;
            if (!texts.TryGetValue((font, text, wrapPx), out var e))
            {
                TextsMade++;
                var bytes = Sdl.Utf8(text);
                e = new TextEntry();
                fixed (byte* p = bytes) e.Text = font == 0 ? 0 : Sdl.TtfCreateText(engine, font, p, (nuint)(bytes.Length - 1));
                if (e.Text != 0)
                {
                    if (wrapPx > 0) Sdl.TtfSetTextWrapWidth(e.Text, wrapPx);
                    int w, h;
                    Sdl.TtfGetTextSize(e.Text, &w, &h);
                    e.W = w;
                    e.H = h;
                }
                texts[(font, text, wrapPx)] = e;
            }
            e.Used = frame;
            return e;
        }

        /// The size `text` takes, in logical units (wrapped at `wrap` when it is > 0).
        public (float W, float H) Measure(string text, Face face, float size, float wrap = 0)
        {
            if (text.Length == 0) return (0, LineHeight(face, size));
            var e = Entry(text, face, size, wrap);
            return (e.W / Scale, e.H / Scale);
        }

        public float LineHeight(Face face, float size)
        {
            var font = Font(face, size);
            return font == 0 ? size * 1.25f : Sdl.TtfGetFontHeight(font) / Scale;
        }

        /// Draws `text` with its top left at (x, y); returns its size.
        public (float W, float H) Text(string text, float x, float y, Face face, float size, Rgba color, float wrap = 0)
        {
            if (text.Length == 0) return (0, LineHeight(face, size));
            var e = Entry(text, face, size, wrap);
            if (e.Text != 0)
            {
                Sdl.TtfSetTextColorFloat(e.Text, color.R, color.G, color.B, color.A);
                Sdl.TtfDrawRendererText(e.Text, MathF.Round(x * Scale), MathF.Round(y * Scale));
            }
            Ax?.Text(text, new Box(x, y, e.W / Scale, e.H / Scale), size);
            return (e.W / Scale, e.H / Scale);
        }

        /// Rich text (RichText: a mod's title or description) drawn with its top left at (x, y); its
        /// size. Laid out as its plain text is (the same wrapping, measuring and selection), then
        /// each styled run drawn over its pieces of that layout, a line's piece at a time: its color
        /// (RichText.Readable); bold a word at a time in the semibold face, a little wider, each word
        /// where the layout has it; italic slanted (Slanted). A link is underlined: its color is the
        /// text's.
        public (float W, float H) Text(RichString rich, float x, float y, Face face, float size, Rgba color, float wrap = 0)
        {
            if (!rich.Styled) return Text(rich.Plain, x, y, face, size, color, wrap);
            if (rich.Plain.Length == 0) return (0, LineHeight(face, size));
            var e = Entry(rich.Plain, face, size, wrap);
            if (e.Text != 0)
            {
                var bytes = Sdl.Utf8(rich.Plain);
                float ox = MathF.Round(x * Scale), oy = MathF.Round(y * Scale);
                float bolden = Math.Max(1, MathF.Round(size * Scale / 16));
                foreach (var (start, end, style) in rich.Runs)
                {
                    if (end <= start) continue;
                    int from = System.Text.Encoding.UTF8.GetByteCount(rich.Plain.AsSpan(0, start)), length = System.Text.Encoding.UTF8.GetByteCount(rich.Plain.AsSpan(start, end - start));
                    int count;
                    var subs = Sdl.TtfGetTextSubStringsForRange(e.Text, from, length, &count);
                    if (subs == null) continue;
                    var c = style.Link != null ? T.Link : style.Color is { } given ? RichText.Readable(given, T) with { A = color.A } : color;
                    for (int i = 0; i < count; i++)
                    {
                        var sub = *subs[i];
                        // (A line's piece without its line break or the spaces it ends with.)
                        int n = sub.Length;
                        while (n > 0 && bytes[sub.Offset + n - 1] is (byte)'\n' or (byte)'\r' or (byte)' ') n--;
                        if (n <= 0) continue;
                        var piece = System.Text.Encoding.UTF8.GetString(bytes, sub.Offset, n);
                        float px = ox + sub.Rect.X, py = oy + sub.Rect.Y;
                        if (!style.Bold) Piece(piece, face, size, px, py, c, style.Italic, 0);
                        else
                            for (int at = 0; at < piece.Length;)
                            {
                                int next = piece.IndexOf(' ', at);
                                if (next < 0) next = piece.Length;
                                if (next > at)
                                {
                                    float left = at == 0 ? 0 : Entry(piece[..at], face, size, 0).W;
                                    var word = piece[at..next];
                                    // (Medium where semibold would close the space after it.)
                                    var bold = face == Face.Mono ? face : face != Face.SemiBold && Entry(word, Face.SemiBold, size, 0).W - Entry(word, face, size, 0).W > size * Scale * 0.09f ? Face.Medium : Face.SemiBold;
                                    Piece(word, bold, size, px + left, py, c, style.Italic, face is Face.Regular or Face.Medium ? 0 : bolden);
                                }
                                at = next + 1;
                            }
                        float line = Math.Max(1, MathF.Round(size * Scale / 15)), lineH = LineHeight(face, size) * Scale, wide = Entry(piece, face, size, 0).W;
                        if (style.Underline || style.Link != null) Bar(px, py + MathF.Round(lineH * 0.9f), wide, line, style.Link != null && !T.HighContrast ? c with { A = c.A * 0.45f } : c);
                        if (style.Strike) Bar(px, py + MathF.Round(lineH * 0.54f), wide, line, c);
                    }
                    Sdl.Free(subs);
                }
            }
            Ax?.Text(rich.Plain, new Box(x, y, e.W / Scale, e.H / Scale), size);
            return (e.W / Scale, e.H / Scale);
        }

        /// One styled piece of a line at (x, y) in pixels; `twice`: struck again that far on.
        void Piece(string text, Face face, float size, float x, float y, Rgba c, bool italic, float twice)
        {
            if (italic) { Slanted(text, face, size, x, y, c); return; }
            var e = Entry(text, face, size, 0);
            if (e.Text == 0) return;
            Sdl.TtfSetTextColorFloat(e.Text, c.R, c.G, c.B, c.A);
            Sdl.TtfDrawRendererText(e.Text, MathF.Round(x), y);
            if (twice > 0) Sdl.TtfDrawRendererText(e.Text, MathF.Round(x) + twice, y);
        }

        /// Text leaning right about its baseline: its picture drawn as a slanted quad. (SDL_ttf's
        /// own italic style runs small letters into each other.)
        void Slanted(string text, Face face, float size, float x, float y, Rgba c)
        {
            var font = Font(face, size);
            if (font == 0) return;
            if (!slanted.TryGetValue((font, text), out var p))
            {
                nint surface;
                var bytes = Sdl.Utf8(text);
                fixed (byte* b = bytes) surface = Sdl.TtfRenderTextBlended(font, b, (nuint)(bytes.Length - 1), new Sdl.Color { R = 255, G = 255, B = 255, A = 255 });
                p = new SlantedText();
                if (surface != 0)
                {
                    p.Texture = Sdl.CreateTextureFromSurface(Renderer, surface);
                    Sdl.DestroySurface(surface);
                    var e = Entry(text, face, size, 0);
                    (p.W, p.H) = (e.W, e.H);
                    Sdl.SetTextureBlendMode(p.Texture, Sdl.BlendModeBlend);
                    Sdl.SetTextureScaleMode(p.Texture, Sdl.ScaleModeLinear);
                }
                slanted[(font, text)] = p;
            }
            p.Used = frame;
            if (p.Texture == 0) return;
            const float lean = 0.2f;
            float top = p.H * 0.78f * lean, bottom = -p.H * 0.22f * lean;
            var v = stackalloc Sdl.Vertex[4];
            for (int i = 0; i < 4; i++)
            {
                bool right = i is 1 or 2, low = i >= 2;
                v[i] = new Sdl.Vertex { X = x + (right ? p.W : 0) + (low ? bottom : top), Y = y + (low ? p.H : 0), R = c.R, G = c.G, B = c.B, A = c.A, U = right ? 1 : 0, V = low ? 1 : 0 };
            }
            var idx = stackalloc int[6] { 0, 1, 2, 0, 2, 3 };
            Sdl.RenderGeometry(Renderer, p.Texture, v, 4, idx, 6);
        }

        sealed class SlantedText { public nint Texture; public int W, H, Used; }
        readonly Dictionary<(nint Font, string Text), SlantedText> slanted = new();

        void ForgetSlanted(int unusedFor)
        {
            foreach (var (key, p) in slanted)
                if (frame - p.Used >= unusedFor)
                {
                    if (p.Texture != 0) Sdl.DestroyTexture(p.Texture);
                    slanted.Remove(key);
                }
        }

        /// A filled rectangle in pixels (a line under or through text).
        void Bar(float x, float y, float w, float h, Rgba c)
        {
            var r = new Sdl.FRect(x, y, w, h);
            Sdl.SetRenderDrawColorFloat(Renderer, c.R, c.G, c.B, c.A);
            Sdl.RenderFillRect(Renderer, &r);
        }

        /// Where a byte range of `text`, as drawn with these settings, lies from its top left: a box
        /// for each line it is on.
        public List<Box> RangeBoxes(string text, Face face, float size, float wrap, int from, int to)
        {
            var boxes = new List<Box>();
            var e = Entry(text, face, size, wrap);
            if (to <= from || e.Text == 0) return boxes;
            int count;
            var subs = Sdl.TtfGetTextSubStringsForRange(e.Text, from, to - from, &count);
            if (subs == null) return boxes;
            for (int i = 0; i < count; i++)
                if (subs[i]->Rect is { W: > 0 } r) boxes.Add(new Box(r.X / Scale, r.Y / Scale, r.W / Scale, r.H / Scale));
            Sdl.Free(subs);
            return boxes;
        }

        /// Rich text cut to `width` with an ellipsis (Fit's cut, its styles kept).
        public RichString Fit(RichString rich, Face face, float size, float width)
        {
            var fit = Fit(rich.Plain, face, size, width);
            if (fit == rich.Plain) return rich;
            return rich.Styled ? rich.Cut(fit.Length - 1) : new RichString(fit, [(0, fit.Length, default)]);
        }

        /// The byte offset (UTF-8) in `text`, as drawn with these settings, nearest the point (x, y)
        /// from its top left, in units; the point is clamped into the text first.
        public int OffsetAt(string text, Face face, float size, float wrap, float x, float y)
        {
            var e = Entry(text, face, size, wrap);
            if (e.Text == 0) return 0;
            int px = (int)Math.Clamp(x * Scale, 0, Math.Max(0, e.W - 1)), py = (int)Math.Clamp(y * Scale, 0, Math.Max(0, e.H - 1));
            Sdl.SubString sub;
            if (Sdl.TtfGetTextSubStringForPoint(e.Text, px, py, &sub) == 0) return 0;
            // The cluster's start or end, by the side of its middle the point is on.
            return px > sub.Rect.X + sub.Rect.W / 2 ? sub.Offset + sub.Length : sub.Offset;
        }

        /// The boxes of the bytes [from, to) of `text` as drawn at (x, y), filled with `c`.
        public void FillRange(string text, Face face, float size, float wrap, int from, int to, float x, float y, Rgba c)
        {
            if (to <= from) return;
            var e = Entry(text, face, size, wrap);
            if (e.Text == 0) return;
            int count;
            var subs = Sdl.TtfGetTextSubStringsForRange(e.Text, from, to - from, &count);
            if (subs == null) return;
            Sdl.SetRenderDrawColorFloat(Renderer, c.R, c.G, c.B, c.A);
            for (int i = 0; i < count; i++)
            {
                var r = subs[i]->Rect;
                var f = new Sdl.FRect(MathF.Round(x * Scale) + r.X, MathF.Round(y * Scale) + r.Y, r.W, r.H);
                Sdl.RenderFillRect(Renderer, &f);
            }
            Sdl.Free(subs);
        }

        // Fit's answers (by text, face, size and width in pixels): its search measures a dozen
        // cut strings, each a string made anew, for every cut row of every frame otherwise.
        readonly Dictionary<(string, Face, int, int), string> fits = new();

        /// The text cut to `width` with an ellipsis.
        public string Fit(string text, Face face, float size, float width)
        {
            var key = (text, face, (int)MathF.Round(size * Scale), (int)MathF.Floor(width * Scale));
            if (fits.TryGetValue(key, out var fit)) return fit;
            if (fits.Count >= 4000) fits.Clear();
            return fits[key] = FitUncached(text, face, size, width);
        }

        string FitUncached(string text, Face face, float size, float width)
        {
            if (Measure(text, face, size).W <= width) return text;
            int lo = 0, hi = text.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (Measure(text[..mid] + "…", face, size).W <= width) lo = mid;
                else hi = mid - 1;
            }
            return text[..lo].TrimEnd() + "…";
        }

        readonly Dictionary<(string, Face, int, int), string> middleFits = new();

        /// The text cut in its middle to `width` with an ellipsis, keeping more of its end (a
        /// path's last folders say most).
        public string FitMiddle(string text, Face face, float size, float width)
        {
            var key = (text, face, (int)MathF.Round(size * Scale), (int)MathF.Floor(width * Scale));
            if (middleFits.TryGetValue(key, out var fit)) return fit;
            if (middleFits.Count >= 4000) middleFits.Clear();
            if (Measure(text, face, size).W <= width) return middleFits[key] = text;
            static string Cut(string t, int keep) => t[..(keep / 3)] + "…" + t[^(keep - keep / 3)..];
            int lo = 0, hi = text.Length - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (Measure(Cut(text, mid), face, size).W <= width) lo = mid;
                else hi = mid - 1;
            }
            return middleFits[key] = Cut(text, lo);
        }

        /// The x offset of the caret after `count` characters of `text`.
        public float Advance(string text, int count, Face face, float size)
        {
            if (count <= 0) return 0;
            var font = Font(face, size);
            var bytes = Sdl.Utf8(text[..Math.Min(count, text.Length)]);
            int w = 0, h = 0;
            fixed (byte* p = bytes) Sdl.TtfGetStringSize(font, p, (nuint)(bytes.Length - 1), &w, &h);
            return w / Scale;
        }

        /// After a frame: the texts not drawn or measured for a while are let go.
        public void EndFrame()
        {
            if (slanted.Count > 100) ForgetSlanted(30);
            if (texts.Count < 600) return;
            var old = new List<(nint, string, int)>();
            foreach (var (key, e) in texts)
                if (frame - e.Used > 30) old.Add(key);
            foreach (var key in old)
            {
                if (texts[key].Text != 0) Sdl.TtfDestroyText(texts[key].Text);
                texts.Remove(key);
            }
        }

        /// The fonts and texts at the new scale.
        public void Rescale(float scale)
        {
            if (Math.Abs(scale - Scale) < 0.001f) return;
            Scale = scale;
            fits.Clear();
            foreach (var e in texts.Values) if (e.Text != 0) Sdl.TtfDestroyText(e.Text);
            texts.Clear();
            ForgetSlanted(0);
        }

        public void Dispose()
        {
            foreach (var e in texts.Values) if (e.Text != 0) Sdl.TtfDestroyText(e.Text);
            texts.Clear();
            ForgetSlanted(0);
            foreach (var f in fonts.Values) if (f != 0) Sdl.TtfCloseFont(f);
            fonts.Clear();
            if (engine != 0) Sdl.TtfDestroyRendererTextEngine(engine);
            foreach (var t in shapes.Values) if (t != 0) Sdl.DestroyTexture(t);
            shapes.Clear();
        }
    }

    /// An image file decoded on a worker thread (ModsModel.Picture), so that the launcher's frames
    /// only upload it: the picture, halved while it is wider than 1,536 pixels (the side panel's
    /// picture is at most about 700), and a thumbnail halved down to a short side of 96 to 191
    /// pixels (a mod's row shows it 36 units square). Halving averages 2x2 pixels, so the
    /// thumbnail isn't the aliased minification of a full-size texture.
    internal sealed class DecodedPicture
    {
        public readonly record struct Pixels(byte[] Rgba, int W, int H);

        public required Pixels Full;
        public required Pixels Thumb;
        /// The part of Full that isn't black around the edges (a colony's picture is black where
        /// nothing was discovered), in its pixels.
        public required Box Lit;

        public static DecodedPicture? From(byte[]? data)
        {
            if (data == null) return null;
            try
            {
                using var image = new OniMoono.Engine.StbImage(data, 4);
                var full = new Pixels(image.Pixels.ToArray(), image.Width, image.Height);
                if (full.W <= 0 || full.H <= 0) return null;
                while (full.W > 1536) full = Halve(full);
                var thumb = full;
                while (Math.Min(thumb.W, thumb.H) / 2 >= 96) thumb = Halve(thumb);
                return new DecodedPicture { Full = full, Thumb = thumb, Lit = LitPart(full) };
            }
            catch (Exception) { return null; }
        }

        /// From the first to the last row and column with a tenth of their pixels lit; the whole
        /// picture when there is too little of it.
        static Box LitPart(Pixels p)
        {
            var columns = new int[p.W];
            var rows = new int[p.H];
            for (int y = 0, i = 0; y < p.H; y++)
                for (int x = 0; x < p.W; x++, i += 4)
                    if (Math.Max(p.Rgba[i], Math.Max(p.Rgba[i + 1], p.Rgba[i + 2])) > 24) { columns[x]++; rows[y]++; }
            int x0 = Array.FindIndex(columns, n => n > p.H / 10), x1 = Array.FindLastIndex(columns, n => n > p.H / 10);
            int y0 = Array.FindIndex(rows, n => n > p.W / 10), y1 = Array.FindLastIndex(rows, n => n > p.W / 10);
            if (x0 < 0 || y0 < 0 || x1 - x0 < p.W / 8 || y1 - y0 < p.H / 8) return new Box(0, 0, p.W, p.H);
            return new Box(x0, y0, x1 + 1 - x0, y1 + 1 - y0);
        }

        /// Half the size (an odd last row or column dropped), each pixel the mean of four.
        static Pixels Halve(Pixels p)
        {
            int w = Math.Max(1, p.W / 2), h = Math.Max(1, p.H / 2);
            if (p.W < 2 || p.H < 2) return p;
            var o = new byte[w * h * 4];
            var s = p.Rgba;
            int stride = p.W * 4;
            for (int y = 0; y < h; y++)
            {
                int r0 = 2 * y * stride, r1 = r0 + stride, d = y * w * 4;
                for (int x = 0; x < w; x++, d += 4)
                {
                    int a = r0 + 8 * x, b = r1 + 8 * x;
                    for (int c = 0; c < 4; c++) o[d + c] = (byte)((s[a + c] + s[a + 4 + c] + s[b + c] + s[b + 4 + c] + 2) >> 2);
                }
            }
            return new Pixels(o, w, h);
        }
    }
}
