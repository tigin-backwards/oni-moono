#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace OniMoono.Host.Launcher
{
    /// The few SDL 3 and SDL3_ttf functions the launcher's window uses (LauncherWindow), bound by
    /// name from the builds beside the player (the crash window's on Linux and macOS:
    /// libSDL3.so.0 and libSDL3_ttf.so.0, libSDL3.0.dylib and libSDL3_ttf.0.dylib; SDL3.dll and
    /// SDL3_ttf.dll on Windows). Loaded only when the launcher opens, so a start without it loads
    /// neither.
    internal static unsafe class Sdl
    {
        public const uint InitVideo = 0x20;
        public const ulong WindowResizable = 0x20, WindowHidden = 0x8, WindowHighPixelDensity = 0x2000,
            WindowFullscreen = 0x1, WindowMinimized = 0x40, WindowMaximized = 0x80;
        public const uint PixelFormatAbgr8888 = 0x16762004; // bytes R, G, B, A in memory
        public const int TextureAccessStatic = 0;
        public const uint BlendModeBlend = 1;
        public const int ScaleModeLinear = 1;
        public const int SystemCursorDefault = 0, SystemCursorText = 1, SystemCursorPointer = 0xb;
        public const int ThemeLight = 1, ThemeDark = 2;

        public const uint EventQuit = 0x100, EventThemeChanged = 0x108, EventWindowShown = 0x202, EventWindowExposed = 0x204, EventWindowMoved = 0x205,
            EventWindowResized = 0x206, EventWindowPixelSizeChanged = 0x207, EventWindowMouseLeave = 0x20d, EventWindowFocusGained = 0x20e,
            EventWindowFocusLost = 0x20f, EventWindowCloseRequested = 0x210, EventWindowDisplayScaleChanged = 0x214,
            EventKeyDown = 0x300, EventKeyUp = 0x301, EventTextEditing = 0x302, EventTextInput = 0x303,
            EventMouseMotion = 0x400, EventMouseButtonDown = 0x401, EventMouseButtonUp = 0x402, EventMouseWheel = 0x403, EventDropFile = 0x1000, EventDropComplete = 0x1003, EventUser = 0x8000;

        public const uint KeyBack = 0x4000011a, KeyForward = 0x4000011b, KeyLeftBracket = 0x5b, KeyRightBracket = 0x5d;
        public const uint KeyReturn = 0xd, KeyEscape = 0x1b, KeyBackspace = 0x8, KeyTab = 0x9, KeyDelete = 0x7f, KeyLeft = 0x40000050,
            KeyRight = 0x4000004f, KeyUp = 0x40000052, KeyDown = 0x40000051, KeyHome = 0x4000004a, KeyEnd = 0x4000004d, KeyPageUp = 0x4000004b,
            KeyPageDown = 0x4000004e, KeySpace = 0x20, KeyA = 0x61, KeyC = 0x63, KeyF = 0x66, KeyV = 0x76, KeyX = 0x78, KeyKpEnter = 0x40000058,
            KeyZ = 0x7a, KeyMenu = 0x40000065, KeyF10 = 0x40000043;
        public const ushort ModShift = 0x3, ModCtrl = 0xc0, ModAlt = 0x300, ModGui = 0xc00;

        /// TTF_SubString: a cluster's (or a range's piece's) bytes and its box in the text.
        [StructLayout(LayoutKind.Sequential)] public struct SubString { public uint Flags; public int Offset, Length, LineIndex, ClusterIndex; public Rect Rect; }

        /// SDL_Vertex: a position, a color and a texture coordinate.
        [StructLayout(LayoutKind.Sequential)] public struct Vertex { public float X, Y, R, G, B, A, U, V; }
        [StructLayout(LayoutKind.Sequential)] public struct Color { public byte R, G, B, A; }
        [StructLayout(LayoutKind.Sequential)] public struct FRect { public float X, Y, W, H; public FRect(float x, float y, float w, float h) { X = x; Y = y; W = w; H = h; } }
        [StructLayout(LayoutKind.Sequential)] public struct Rect { public int X, Y, W, H; }
        [StructLayout(LayoutKind.Explicit, Size = 128)] public struct Event { [FieldOffset(0)] public uint Type; }

        static nint sdl, ttf;
        public static string? LoadProblem { get; private set; }

        public static delegate* unmanaged<byte*, byte*, byte> SetHint;
        public static delegate* unmanaged<uint, byte> Init;
        public static delegate* unmanaged<void> Quit;
        public static delegate* unmanaged<byte*> GetError;
        public static delegate* unmanaged<byte*, int, int, ulong, nint> CreateWindow;
        public static delegate* unmanaged<nint, void> DestroyWindow;
        public static delegate* unmanaged<nint, byte> ShowWindow;
        public static delegate* unmanaged<nint, byte> RaiseWindow;
        public static delegate* unmanaged<nint, int, int, byte> SetWindowMinimumSize;
        public static delegate* unmanaged<nint, int, int, byte> SetWindowSize;
        public static delegate* unmanaged<nint, nint, byte> SetWindowIcon;
        public static delegate* unmanaged<nint, float> GetWindowDisplayScale;
        public static delegate* unmanaged<nint, int*, int*, byte> GetWindowSizeInPixels;
        public static delegate* unmanaged<nint, int*, int*, byte> GetWindowSize;
        public static delegate* unmanaged<nint, int, int, byte> SetWindowPosition;
        public static delegate* unmanaged<nint, byte*, nint> CreateRenderer;
        public static delegate* unmanaged<nint, void> DestroyRenderer;
        public static delegate* unmanaged<nint, byte*> GetRendererName;
        public static delegate* unmanaged<nint, int, byte> SetRenderVSync;
        public static delegate* unmanaged<nint, float, float, float, float, byte> SetRenderDrawColorFloat;
        public static delegate* unmanaged<nint, uint, byte> SetRenderDrawBlendMode;
        public static delegate* unmanaged<nint, byte> RenderClear;
        public static delegate* unmanaged<nint, byte> RenderPresent;
        public static delegate* unmanaged<nint, FRect*, byte> RenderFillRect;
        public static delegate* unmanaged<nint, nint, FRect*, FRect*, byte> RenderTexture;
        public static delegate* unmanaged<nint, nint, FRect*, float, float, float, float, float, FRect*, byte> RenderTexture9Grid;
        public static delegate* unmanaged<nint, nint, Vertex*, int, int*, int, byte> RenderGeometry;
        public static delegate* unmanaged<nint, Rect*, byte> SetRenderClipRect;
        public static delegate* unmanaged<nint, uint, int, int, int, nint> CreateTexture;
        public static delegate* unmanaged<nint, Rect*, void*, int, byte> UpdateTexture;
        public static delegate* unmanaged<nint, nint, nint> CreateTextureFromSurface;
        public static delegate* unmanaged<nint, uint, byte> SetTextureBlendMode;
        public static delegate* unmanaged<nint, float, float, float, byte> SetTextureColorModFloat;
        public static delegate* unmanaged<nint, float, byte> SetTextureAlphaModFloat;
        public static delegate* unmanaged<nint, int, byte> SetTextureScaleMode;
        public static delegate* unmanaged<nint, void> DestroyTexture;
        public static delegate* unmanaged<int, int, uint, void*, int, nint> CreateSurfaceFrom;
        public static delegate* unmanaged<nint, void> DestroySurface;
        public static delegate* unmanaged<Event*, int, byte> WaitEventTimeout;
        public static delegate* unmanaged<Event*, byte> PollEvent;
        public static delegate* unmanaged<Event*, byte> PushEvent;
        public static delegate* unmanaged<nint, byte> StartTextInput;
        public static delegate* unmanaged<nint, byte> StopTextInput;
        public static delegate* unmanaged<nint, Rect*, int, byte> SetTextInputArea;
        public static delegate* unmanaged<byte*, byte> SetClipboardText;
        public static delegate* unmanaged<byte*> GetClipboardText;
        public static delegate* unmanaged<void*, void> Free;
        public static delegate* unmanaged<byte*, byte> OpenURL;
        public static delegate* unmanaged<int, nint> CreateSystemCursor;
        public static delegate* unmanaged<nint, byte> SetCursor;
        public static delegate* unmanaged<int> GetSystemTheme;
        public static delegate* unmanaged<ushort> GetModState;
        public static delegate* unmanaged<void*, nuint, nint> IOFromConstMem;
        public static delegate* unmanaged<int*, uint*> GetDisplays;
        public static delegate* unmanaged<uint, Rect*, byte> GetDisplayUsableBounds;
        public static delegate* unmanaged<nint, uint> GetDisplayForWindow;
        public static delegate* unmanaged<nint, ulong> GetWindowFlags;
        public static delegate* unmanaged<nint, byte> MaximizeWindow;
        public static delegate* unmanaged<nint, uint> GetWindowProperties;
        public static delegate* unmanaged<uint, byte*, nint, nint> GetPointerProperty;
        public static delegate* unmanaged<uint> CreateProperties;
        public static delegate* unmanaged<uint, void> DestroyProperties;
        public static delegate* unmanaged<uint, byte*, nint, byte> SetPointerProperty;
        public static delegate* unmanaged<uint, byte*, byte, byte> SetBooleanProperty;
        public static delegate* unmanaged<uint, byte*, float, byte> SetFloatProperty;
        public static delegate* unmanaged<uint, byte*, long, byte> SetNumberProperty;
        public static delegate* unmanaged<nint, int*, int*, byte> GetWindowPosition;
        public static delegate* unmanaged<nint, int*, int*, int*, int*, byte> GetWindowBordersSize;
        public static delegate* unmanaged<uint, uint> RegisterEvents;
        [StructLayout(LayoutKind.Sequential)] public struct FileFilter { public byte* Name, Pattern; }
        public static delegate* unmanaged<delegate* unmanaged<nint, byte**, int, void>, nint, nint, FileFilter*, int, byte*, byte, void> ShowOpenFileDialog;
        /// SDL_ShowOpenFolderDialog (the system's folder picker; null in an SDL without it): the
        /// callback gets the chosen folders, an empty list when canceled, or null on an error.
        public static delegate* unmanaged<delegate* unmanaged<nint, byte**, int, void>, nint, nint, byte*, byte, void> ShowOpenFolderDialog;

        public static delegate* unmanaged<byte> TtfInit;
        public static delegate* unmanaged<void> TtfQuit;
        public static delegate* unmanaged<nint, byte, float, nint> TtfOpenFontIO;
        public static delegate* unmanaged<byte*, float, nint> TtfOpenFont;
        public static delegate* unmanaged<uint, nint> TtfOpenFontWithProperties;
        public static delegate* unmanaged<nint, void> TtfCloseFont;
        public static delegate* unmanaged<nint, nint, byte> TtfAddFallbackFont;
        public static delegate* unmanaged<nint, int> TtfGetFontHeight;
        public static delegate* unmanaged<nint, int> TtfGetFontAscent;
        public static delegate* unmanaged<nint, byte*, nuint, int*, int*, byte> TtfGetStringSize;
        public static delegate* unmanaged<nint, int, void> TtfSetFontHinting;
        public static delegate* unmanaged<nint, nint> TtfCreateRendererTextEngine;
        public static delegate* unmanaged<nint, void> TtfDestroyRendererTextEngine;
        /// (Its color is SDL_Color, four bytes by value.)
        public static delegate* unmanaged<nint, byte*, nuint, Color, nint> TtfRenderTextBlended;
        public static delegate* unmanaged<nint, nint, byte*, nuint, nint> TtfCreateText;
        public static delegate* unmanaged<nint, void> TtfDestroyText;
        public static delegate* unmanaged<nint, int, byte> TtfSetTextWrapWidth;
        public static delegate* unmanaged<nint, int, int, SubString*, byte> TtfGetTextSubStringForPoint;
        public static delegate* unmanaged<nint, int, int, int*, SubString**> TtfGetTextSubStringsForRange;
        public static delegate* unmanaged<nint, int*, int*, byte> TtfGetTextSize;
        public static delegate* unmanaged<nint, float, float, float, float, byte> TtfSetTextColorFloat;
        public static delegate* unmanaged<nint, float, float, byte> TtfDrawRendererText;

        /// The two libraries from the player's folder, every function above bound: false (with
        /// LoadProblem) when one is missing.
        public static bool Load()
        {
            if (sdl != 0) return true;
            var dir = AppContext.BaseDirectory;
            string sdlName = OperatingSystem.IsWindows() ? "SDL3.dll" : OperatingSystem.IsMacOS() ? "libSDL3.0.dylib" : "libSDL3.so.0";
            string ttfName = OperatingSystem.IsWindows() ? "SDL3_ttf.dll" : OperatingSystem.IsMacOS() ? "libSDL3_ttf.0.dylib" : "libSDL3_ttf.so.0";
            try
            {
                sdl = NativeLibrary.Load(Path.Combine(dir, sdlName));
                ttf = NativeLibrary.Load(Path.Combine(dir, ttfName));
                nint S(string name) => NativeLibrary.GetExport(sdl, name);
                nint T(string name) => NativeLibrary.GetExport(ttf, name);
                SetHint = (delegate* unmanaged<byte*, byte*, byte>)S("SDL_SetHint");
                Init = (delegate* unmanaged<uint, byte>)S("SDL_Init");
                Quit = (delegate* unmanaged<void>)S("SDL_Quit");
                GetError = (delegate* unmanaged<byte*>)S("SDL_GetError");
                CreateWindow = (delegate* unmanaged<byte*, int, int, ulong, nint>)S("SDL_CreateWindow");
                DestroyWindow = (delegate* unmanaged<nint, void>)S("SDL_DestroyWindow");
                ShowWindow = (delegate* unmanaged<nint, byte>)S("SDL_ShowWindow");
                RaiseWindow = (delegate* unmanaged<nint, byte>)S("SDL_RaiseWindow");
                SetWindowMinimumSize = (delegate* unmanaged<nint, int, int, byte>)S("SDL_SetWindowMinimumSize");
                SetWindowSize = (delegate* unmanaged<nint, int, int, byte>)S("SDL_SetWindowSize");
                SetWindowIcon = (delegate* unmanaged<nint, nint, byte>)S("SDL_SetWindowIcon");
                GetWindowDisplayScale = (delegate* unmanaged<nint, float>)S("SDL_GetWindowDisplayScale");
                GetWindowSizeInPixels = (delegate* unmanaged<nint, int*, int*, byte>)S("SDL_GetWindowSizeInPixels");
                GetWindowSize = (delegate* unmanaged<nint, int*, int*, byte>)S("SDL_GetWindowSize");
                SetWindowPosition = (delegate* unmanaged<nint, int, int, byte>)S("SDL_SetWindowPosition");
                CreateRenderer = (delegate* unmanaged<nint, byte*, nint>)S("SDL_CreateRenderer");
                DestroyRenderer = (delegate* unmanaged<nint, void>)S("SDL_DestroyRenderer");
                GetRendererName = (delegate* unmanaged<nint, byte*>)S("SDL_GetRendererName");
                SetRenderVSync = (delegate* unmanaged<nint, int, byte>)S("SDL_SetRenderVSync");
                SetRenderDrawColorFloat = (delegate* unmanaged<nint, float, float, float, float, byte>)S("SDL_SetRenderDrawColorFloat");
                SetRenderDrawBlendMode = (delegate* unmanaged<nint, uint, byte>)S("SDL_SetRenderDrawBlendMode");
                RenderClear = (delegate* unmanaged<nint, byte>)S("SDL_RenderClear");
                RenderPresent = (delegate* unmanaged<nint, byte>)S("SDL_RenderPresent");
                RenderFillRect = (delegate* unmanaged<nint, FRect*, byte>)S("SDL_RenderFillRect");
                RenderTexture = (delegate* unmanaged<nint, nint, FRect*, FRect*, byte>)S("SDL_RenderTexture");
                RenderTexture9Grid = (delegate* unmanaged<nint, nint, FRect*, float, float, float, float, float, FRect*, byte>)S("SDL_RenderTexture9Grid");
                RenderGeometry = (delegate* unmanaged<nint, nint, Vertex*, int, int*, int, byte>)S("SDL_RenderGeometry");
                SetRenderClipRect = (delegate* unmanaged<nint, Rect*, byte>)S("SDL_SetRenderClipRect");
                CreateTexture = (delegate* unmanaged<nint, uint, int, int, int, nint>)S("SDL_CreateTexture");
                UpdateTexture = (delegate* unmanaged<nint, Rect*, void*, int, byte>)S("SDL_UpdateTexture");
                CreateTextureFromSurface = (delegate* unmanaged<nint, nint, nint>)S("SDL_CreateTextureFromSurface");
                SetTextureBlendMode = (delegate* unmanaged<nint, uint, byte>)S("SDL_SetTextureBlendMode");
                SetTextureColorModFloat = (delegate* unmanaged<nint, float, float, float, byte>)S("SDL_SetTextureColorModFloat");
                SetTextureAlphaModFloat = (delegate* unmanaged<nint, float, byte>)S("SDL_SetTextureAlphaModFloat");
                SetTextureScaleMode = (delegate* unmanaged<nint, int, byte>)S("SDL_SetTextureScaleMode");
                DestroyTexture = (delegate* unmanaged<nint, void>)S("SDL_DestroyTexture");
                CreateSurfaceFrom = (delegate* unmanaged<int, int, uint, void*, int, nint>)S("SDL_CreateSurfaceFrom");
                DestroySurface = (delegate* unmanaged<nint, void>)S("SDL_DestroySurface");
                WaitEventTimeout = (delegate* unmanaged<Event*, int, byte>)S("SDL_WaitEventTimeout");
                PollEvent = (delegate* unmanaged<Event*, byte>)S("SDL_PollEvent");
                PushEvent = (delegate* unmanaged<Event*, byte>)S("SDL_PushEvent");
                StartTextInput = (delegate* unmanaged<nint, byte>)S("SDL_StartTextInput");
                StopTextInput = (delegate* unmanaged<nint, byte>)S("SDL_StopTextInput");
                SetTextInputArea = (delegate* unmanaged<nint, Rect*, int, byte>)S("SDL_SetTextInputArea");
                SetClipboardText = (delegate* unmanaged<byte*, byte>)S("SDL_SetClipboardText");
                GetClipboardText = (delegate* unmanaged<byte*>)S("SDL_GetClipboardText");
                Free = (delegate* unmanaged<void*, void>)S("SDL_free");
                OpenURL = (delegate* unmanaged<byte*, byte>)S("SDL_OpenURL");
                CreateSystemCursor = (delegate* unmanaged<int, nint>)S("SDL_CreateSystemCursor");
                SetCursor = (delegate* unmanaged<nint, byte>)S("SDL_SetCursor");
                GetSystemTheme = (delegate* unmanaged<int>)S("SDL_GetSystemTheme");
                GetModState = (delegate* unmanaged<ushort>)S("SDL_GetModState");
                IOFromConstMem = (delegate* unmanaged<void*, nuint, nint>)S("SDL_IOFromConstMem");
                GetDisplays = (delegate* unmanaged<int*, uint*>)S("SDL_GetDisplays");
                GetDisplayUsableBounds = (delegate* unmanaged<uint, Rect*, byte>)S("SDL_GetDisplayUsableBounds");
                GetDisplayForWindow = (delegate* unmanaged<nint, uint>)S("SDL_GetDisplayForWindow");
                GetWindowFlags = (delegate* unmanaged<nint, ulong>)S("SDL_GetWindowFlags");
                MaximizeWindow = (delegate* unmanaged<nint, byte>)S("SDL_MaximizeWindow");
                GetWindowProperties = (delegate* unmanaged<nint, uint>)S("SDL_GetWindowProperties");
                GetPointerProperty = (delegate* unmanaged<uint, byte*, nint, nint>)S("SDL_GetPointerProperty");
                CreateProperties = (delegate* unmanaged<uint>)S("SDL_CreateProperties");
                DestroyProperties = (delegate* unmanaged<uint, void>)S("SDL_DestroyProperties");
                SetPointerProperty = (delegate* unmanaged<uint, byte*, nint, byte>)S("SDL_SetPointerProperty");
                SetBooleanProperty = (delegate* unmanaged<uint, byte*, byte, byte>)S("SDL_SetBooleanProperty");
                SetFloatProperty = (delegate* unmanaged<uint, byte*, float, byte>)S("SDL_SetFloatProperty");
                SetNumberProperty = (delegate* unmanaged<uint, byte*, long, byte>)S("SDL_SetNumberProperty");
                GetWindowPosition = (delegate* unmanaged<nint, int*, int*, byte>)S("SDL_GetWindowPosition");
                GetWindowBordersSize = (delegate* unmanaged<nint, int*, int*, int*, int*, byte>)S("SDL_GetWindowBordersSize");
                RegisterEvents = (delegate* unmanaged<uint, uint>)S("SDL_RegisterEvents");
                // (Optional: a build without SDL's dialogs has no Choose zip or folder.)
                ShowOpenFileDialog = NativeLibrary.TryGetExport(sdl, "SDL_ShowOpenFileDialog", out var dialog)
                    ? (delegate* unmanaged<delegate* unmanaged<nint, byte**, int, void>, nint, nint, FileFilter*, int, byte*, byte, void>)dialog : null;
                ShowOpenFolderDialog = NativeLibrary.TryGetExport(sdl, "SDL_ShowOpenFolderDialog", out var folderDialog)
                    ? (delegate* unmanaged<delegate* unmanaged<nint, byte**, int, void>, nint, nint, byte*, byte, void>)folderDialog : null;

                TtfInit = (delegate* unmanaged<byte>)T("TTF_Init");
                TtfQuit = (delegate* unmanaged<void>)T("TTF_Quit");
                TtfOpenFontIO = (delegate* unmanaged<nint, byte, float, nint>)T("TTF_OpenFontIO");
                TtfOpenFont = (delegate* unmanaged<byte*, float, nint>)T("TTF_OpenFont");
                TtfOpenFontWithProperties = (delegate* unmanaged<uint, nint>)T("TTF_OpenFontWithProperties");
                TtfCloseFont = (delegate* unmanaged<nint, void>)T("TTF_CloseFont");
                TtfAddFallbackFont = (delegate* unmanaged<nint, nint, byte>)T("TTF_AddFallbackFont");
                TtfGetFontHeight = (delegate* unmanaged<nint, int>)T("TTF_GetFontHeight");
                TtfGetFontAscent = (delegate* unmanaged<nint, int>)T("TTF_GetFontAscent");
                TtfGetStringSize = (delegate* unmanaged<nint, byte*, nuint, int*, int*, byte>)T("TTF_GetStringSize");
                TtfSetFontHinting = (delegate* unmanaged<nint, int, void>)T("TTF_SetFontHinting");
                TtfCreateRendererTextEngine = (delegate* unmanaged<nint, nint>)T("TTF_CreateRendererTextEngine");
                TtfDestroyRendererTextEngine = (delegate* unmanaged<nint, void>)T("TTF_DestroyRendererTextEngine");
                TtfRenderTextBlended = (delegate* unmanaged<nint, byte*, nuint, Color, nint>)T("TTF_RenderText_Blended");
                TtfCreateText = (delegate* unmanaged<nint, nint, byte*, nuint, nint>)T("TTF_CreateText");
                TtfDestroyText = (delegate* unmanaged<nint, void>)T("TTF_DestroyText");
                TtfSetTextWrapWidth = (delegate* unmanaged<nint, int, byte>)T("TTF_SetTextWrapWidth");
                TtfGetTextSize = (delegate* unmanaged<nint, int*, int*, byte>)T("TTF_GetTextSize");
                TtfGetTextSubStringForPoint = (delegate* unmanaged<nint, int, int, SubString*, byte>)T("TTF_GetTextSubStringForPoint");
                TtfGetTextSubStringsForRange = (delegate* unmanaged<nint, int, int, int*, SubString**>)T("TTF_GetTextSubStringsForRange");
                TtfSetTextColorFloat = (delegate* unmanaged<nint, float, float, float, float, byte>)T("TTF_SetTextColorFloat");
                TtfDrawRendererText = (delegate* unmanaged<nint, float, float, byte>)T("TTF_DrawRendererText");
                return true;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                LoadProblem = e.Message;
                sdl = 0;
                return false;
            }
        }

        /// One of the window's native handles by its property's name (SDL.window.win32.hwnd,
        /// SDL.window.cocoa.window), 0 when it has none.
        public static nint WindowPointer(nint window, string property)
        {
            uint props = GetWindowProperties(window);
            if (props == 0) return 0;
            fixed (byte* name = Utf8(property)) return GetPointerProperty(props, name, 0);
        }

        /// Opens a collection's font number `face` from `io` (closed with the font), 0 on failure.
        public static nint OpenFontFace(nint io, float size, int face)
        {
            uint props = CreateProperties();
            if (props == 0) return TtfOpenFontIO(io, 1, size);
            fixed (byte* stream = "SDL_ttf.font.create.iostream"u8, close = "SDL_ttf.font.create.iostream.autoclose"u8, points = "SDL_ttf.font.create.size"u8, number = "SDL_ttf.font.create.face"u8)
            {
                SetPointerProperty(props, stream, io);
                SetBooleanProperty(props, close, 1);
                SetFloatProperty(props, points, size);
                SetNumberProperty(props, number, face);
            }
            nint font = TtfOpenFontWithProperties(props);
            DestroyProperties(props);
            return font;
        }

        public static string Error() => GetError == null ? "" : Marshal.PtrToStringUTF8((nint)GetError()) ?? "";

        /// A NUL-terminated UTF-8 copy of `text`.
        public static byte[] Utf8(string text)
        {
            var bytes = new byte[Encoding.UTF8.GetByteCount(text) + 1];
            Encoding.UTF8.GetBytes(text, bytes);
            return bytes;
        }

        public static bool Hint(string name, string value)
        {
            fixed (byte* n = Utf8(name)) fixed (byte* v = Utf8(value)) return SetHint(n, v) != 0;
        }

        /// A page or folder opened by the system (a browser, the file manager). Never in a test
        /// run (ONI_HOST_NO_DIALOG=1): a script's key that lands on an Open button would put a
        /// window on the desktop of the person using the machine; stderr says what was skipped.
        public static void Open(string url)
        {
            if (Environment.GetEnvironmentVariable("ONI_HOST_NO_DIALOG") == "1")
            {
                Console.Error.WriteLine($"launcher: (test run, ONI_HOST_NO_DIALOG=1: not opened) {url}");
                return;
            }
            fixed (byte* u = Utf8(url)) OpenURL(u);
        }

        public static string? Clipboard()
        {
            var text = GetClipboardText();
            if (text == null) return null;
            try { return Marshal.PtrToStringUTF8((nint)text); }
            finally { Free(text); }
        }

        /// The system's file picker for a mod (SDL_ShowOpenFileDialog): zips, or a mod.yaml
        /// for its folder. `picked` gets the paths, none when it was canceled or failed; it may
        /// run on another thread. False when this SDL has no dialogs.
        public static bool PickModFile(nint window, string filterName, Action<List<string>> picked)
        {
            if (ShowOpenFileDialog == null) return false;
            lock (pickers)
            {
                pickerCallback = picked;
                // (SDL copies the filters before it returns.)
                fixed (byte* name = Utf8(filterName)) fixed (byte* pattern = Utf8("zip;yaml"))
                {
                    var filter = new FileFilter { Name = name, Pattern = pattern };
                    ShowOpenFileDialog(&Picked, 0, window, &filter, 1, null, 1);
                }
            }
            return true;
        }

        static readonly object pickers = new();
        static Action<List<string>>? pickerCallback;

        [UnmanagedCallersOnly]
        static void Picked(nint user, byte** files, int filter)
        {
            var paths = new List<string>();
            for (int i = 0; files != null && files[i] != null; i++) paths.Add(Marshal.PtrToStringUTF8((nint)files[i])!);
            Action<List<string>>? call;
            lock (pickers) (call, pickerCallback) = (pickerCallback, null);
            call?.Invoke(paths);
        }

        /// The system's folder picker (SDL_ShowOpenFolderDialog): `picked` gets the folder (null
        /// when canceled) or, on an error, null and SDL's reason; it may run on another thread.
        /// False when this SDL has no folder picker.
        public static bool PickFolder(nint window, Action<string?, string?> picked)
        {
            if (ShowOpenFolderDialog == null) return false;
            lock (pickers)
            {
                folderCallback = picked;
                ShowOpenFolderDialog(&PickedFolder, 0, window, null, 0);
            }
            return true;
        }

        static Action<string?, string?>? folderCallback;

        [UnmanagedCallersOnly]
        static void PickedFolder(nint user, byte** folders, int filter)
        {
            string? path = folders != null && folders[0] != null ? Marshal.PtrToStringUTF8((nint)folders[0]) : null;
            string? problem = folders == null ? (Error() is { Length: > 0 } e ? e : "unknown error") : null;
            Action<string?, string?>? call;
            lock (pickers) (call, folderCallback) = (folderCallback, null);
            call?.Invoke(path, problem);
        }

        /// `which` in a mouse event a finger made (SDL_TOUCH_MOUSEID).
        public const uint TouchMouse = uint.MaxValue;

        /// A dropped file's or folder's path (SDL_DropEvent's data).
        public static string? DroppedPath(Event* e) => *(nint*)((byte*)e + 40) is var data and not 0 ? Marshal.PtrToStringUTF8(data) : null;

        public static void SetClipboard(string text)
        {
            fixed (byte* t = Utf8(text)) SetClipboardText(t);
        }
    }
}
