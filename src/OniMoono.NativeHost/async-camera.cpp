// Windows async camera. The native display thread touches only a private GPU snapshot and
// POD camera data; it neither enters CoreCLR nor calls back into the game.
#define NOMINMAX
#include <windows.h>
#include <avrt.h>
#include <memory>
#include <dxgi1_3.h>
#include <d3d11.h>
#include <wrl/client.h>
#include <algorithm>
#include <atomic>
#include <cmath>
#include <vector>
#include <mutex>
#include <new>
#include <optional>
#include <thread>
#include <cstdio>
#include <cstring>
#include "async-camera-vs.h"
#include "async-camera-separate.h"
#include "async-camera-history.h"
#include "async-camera-guard.h"
#include "async-camera-calibrate.h"
#include "async-camera-ps.h"
#include "async-camera-atlas.h"
#include "async-camera-cache.h"
#include "async_camera_metrics.h"
#include "async_camera_law.h"
#include "async_camera_input.h"
using Microsoft::WRL::ComPtr;
#define ENTRY extern "C" __declspec(dllexport)

using Pose = CameraPose;
// The presenter receives a trajectory expressed in QueryPerformanceCounter seconds: ONI's camera
// rule (async_camera_law.h).
struct Trajectory : CameraTrajectory
{
    Pose at(double now) const { return camera_law_at(this, now); }
    Pose constrained(Pose view) const { return camera_law_constrain(this, view); }
};
struct Frame
{
    int generation, overlay, width, height, dragButton, hz;
    Pose camera;
    float anchorX, anchorY, mapLeft, mapBottom, mapWidth, mapHeight;
    int hasPointer;
    float mouseX, mouseY;
    int pointerLeft, pointerTop, pointerRight, pointerBottom;
    int hasSky, newGuard;
    Pose guard;
    float borderLeft, borderBottom, borderRight, borderTop, borderStrength;
    int releaseSequence, worldAnnotations, historyReady, cleanHeight;
    int gameFrame, guardFrame;
    int newLead, leadRow; // the lead (AsyncCamera.LeadCapture): its two references at leadRow
    Pose lead;
    int cache; // keep a world cache of the frames (storeCache): 0 or 1
    unsigned char keysWithoutFocus, cameraKeys;
    unsigned short inputSequence;
    Trajectory path;
    int renderHeight; // Unity cursor coordinates count rows in the render target.

    // ONI's world projection is the game camera's (the trajectory's aspect): DXGI can stretch its
    // picture to an output of another aspect ratio.
    float aspect() const { return path.aspect > 0 ? path.aspect : float(width) / height; }

    Pose dragged(float u, float v, float size, float aspect) const
    {
        // The pointer is newer than the last game frame. Apply ONI's world limits
        // after resolving the grip, including on display ticks with no new game frame.
        return path.constrained({anchorX - (u - .5f) * 2 * size * aspect,
                                 anchorY - (v - .5f) * 2 * size, size});
    }
};
struct View
{
    int generation;
    float left, bottom, width, height;
    float sourceLeft, sourceBottom, sourceWidth, sourceHeight;
};
static std::mutex viewLock;
#ifndef MOONO_NO_TEST_HOOKS
// While the test source plays (ONI_TEST_CAMERA_INPUT), the game's window counts as the foreground
// one for the display thread, as it is for a person at the keyboard: a test run never takes the
// focus, and the display would otherwise let the keys go at each refresh.
static std::atomic<bool> testFront;
// The test hooks' ONI_TEST_CAMERA_POINTER (camera_test_pointer): the pointer and its buttons as
// the launcher's window took them from its messages, in place of the system's (GetCursorPos,
// GetAsyncKeyState). A test run posts its drags to that window and never moves the real pointer,
// so the display would otherwise follow a posted drag only through the game's frames.
static std::atomic<bool> testPointer;
static std::atomic<float> testPointerU, testPointerV;
static std::atomic<int> testButtons;
#else
static constexpr bool testFront = false, testPointer = false;
#endif
// A pointer button (a virtual key: VK_LBUTTON, VK_RBUTTON, VK_MBUTTON) held now.
static bool buttonHeld(int button)
{
#ifndef MOONO_NO_TEST_HOOKS
    if (testPointer)
        return (testButtons & (button == VK_LBUTTON ? 1 : button == VK_RBUTTON ? 2 : button == VK_MBUTTON ? 4 : 0)) != 0;
#endif
    return (GetAsyncKeyState(button) & 0x8000) != 0;
}
// The pointer in `window`'s client area, and that area's size.
static bool pointerIn(HWND window, POINT *point, RECT *bounds)
{
    if (!GetClientRect(window, bounds) || !bounds->right || !bounds->bottom) return false;
#ifndef MOONO_NO_TEST_HOOKS
    if (testPointer)
    {
        *point = {LONG(std::lround(testPointerU * bounds->right)), LONG(std::lround(testPointerV * bounds->bottom))};
        return true;
    }
#endif
    return GetCursorPos(point) && ScreenToClient(window, point);
}
static View displayed{};
// Pan buttons going down whose grip is being steered (camera_grip): until each is, every picture
// drawn holds the view `displayed` gave them. Under viewLock.
static int gripHolds;
static double qpcFrequency()
{
    static const double frequency = [] {
        LARGE_INTEGER f;
        QueryPerformanceFrequency(&f);
        return double(f.QuadPart);
    }();
    return frequency;
}
static double seconds()
{
    LARGE_INTEGER t;
    QueryPerformanceCounter(&t);
    return t.QuadPart / qpcFrequency();
}
struct Camera
{
    HWND window{};
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<IDXGISwapChain2> chain;
    ComPtr<ID3D11RenderTargetView> target;
    ComPtr<ID3D11Texture2D> texture;
    ComPtr<ID3D11ShaderResourceView> source, warning, sharedView;
    ID3D11Texture2D *sharedTexture{}; // held alive by sharedView
    struct RenderImage {
        ComPtr<ID3D11ShaderResourceView> view;
        ComPtr<ID3D11RenderTargetView> target;
        UINT width{}, height{};
    } terrainAtlas, guardImage, leadImage;
    struct CapturedMap {
        RenderImage image;
        int generation{-1}, overlay{}, sky{};
        bool matches(const Frame &f) const {
            return generation == f.generation && overlay == f.overlay && (!sky || !f.hasSky || sky == f.hasSky);
        }
    } captured[2];
    int currentMap{};
    std::optional<RenderImage> pendingTerrain;

    RenderImage &atlas(const Frame &f) { return !f.overlay && terrainAtlas.view ? terrainAtlas : captured[currentMap].image; }
    using ShaderConstants = float[48];
    ComPtr<ID3D11PixelShader> updateAtlas, separate, calibrate, separateHistory, separateGuard, storeCache;
    // The world cache (storeCache in the shader): a wrap-around image cacheScreens screens wide
    // and high in world space at the game frames' pixel density (cacheDensity pixels a world
    // unit), each texel stamped with the wrap it holds and the epoch; a new epoch empties it.
    // cacheBlocks mirrors the stamps a block at a time for the fill count.
    static constexpr int cacheScreens = 3, cacheBlock = 32;
    RenderImage cacheImage;
    ComPtr<ID3D11Texture2D> cacheStampTexture;
    ComPtr<ID3D11RenderTargetView> cacheStampTarget;
    ComPtr<ID3D11ShaderResourceView> cacheStampView;
    ComPtr<ID3D11RasterizerState> scissored;
    int cacheW{}, cacheH{};
    unsigned cacheEpoch{};
    float cacheDensity{};
    std::vector<uint16_t> cacheBlocks;
    ComPtr<ID3D11Texture2D> foreground;
    ComPtr<ID3D11RenderTargetView> foregroundTarget, keyTarget;
    ComPtr<ID3D11ShaderResourceView> foregroundView, keyView;
    ComPtr<ID3D11Texture2D> cleanForeground;
    ComPtr<ID3D11RenderTargetView> cleanTarget;
    ComPtr<ID3D11ShaderResourceView> cleanView;
    Frame cleanFrame{};
    double lastAtlasUpdate{};
    struct Detail {
        ComPtr<ID3D11Texture2D> texture;
        ComPtr<ID3D11ShaderResourceView> view;
        Pose pose{};
    } detail[2];
    int newest = 0;
    Pose guard{}, lead{}, historyAnchor{};
    // Four photographs, the three youngest bound (the lead is from the frame it came with).
    static constexpr int guardSlot = 2, leadSlot = 3;
    unsigned photoFrames[4]{};
    int photoOrder[4]{0, 1, guardSlot, leadSlot};
    int cachedSky{};
    POINT pointerDelta{};
    ComPtr<ID3D11VertexShader> vs;
    ComPtr<ID3D11PixelShader> ps;
    ComPtr<ID3D11SamplerState> sampler, repeatSampler;
    ComPtr<ID3D11Buffer> constants;
    HANDLE wake{}, stop{}, timer{}, latencyWaitable{};
    bool queued{}; // display thread only
    double lastDisplayTick{};
    UINT oldLatency{};
    int textureW{}, textureH{};
    std::mutex gpu;
    std::thread thread;
    std::atomic<bool> failed{false};
    Frame frame{};
    Pose current{};
    int heldButton{};
    bool dirty{}, first = true;
    CameraWait wait = CAMERA_WAIT_FRAME; // display thread only
    // Handovers so far: camera_steer's frame is the one shown (the sandbox's launcher counts them).
    unsigned handovers{};
    // Diagnostics (camera_stats), under gpu: pictures presented, those whose pose moved, and
    // the longest wait between two handovers with the moved pictures presented during it.
    long long presents{}, moved{}, movedSinceHandover{}, movedInLongestGap{};
    double lastHandover{}, longestGap{};
    // How long handovers held the lock, and the draws that waited for it (more than 1 ms) and
    // the longest wait: a draw held past a vblank shows the last picture again.
    long long heldHandovers{}, blockedDraws{};
    double handoverHeld{}, handoverHeldMax{}, blockedMax{};
    // Raw frame statistics since the last camera_stats: presents and refreshes DXGI counted
    // (all pictures, moved or not), the reads that could not be attributed (gap or reset), and
    // those that failed (DXGI_ERROR_FRAME_STATISTICS_DISJOINT and the like).
    long long dxgiPresents{}, dxgiRefreshes{}, dxgiSkipped{}, dxgiFailed{};
    // The presentation mode (DXGI_FRAME_PRESENTATION_MODE) of each new statistics read: whether
    // the full-screen window flips without DWM's composition (an overlay plane).
    ComPtr<IDXGISwapChainMedia> media;
    bool mediaQueried{};
    // The last statistics read said the picture flipped onto the screen without DWM's
    // composition (an overlay plane, or independent flip): the pictures then go at sync interval
    // 0, where a newer picture replaces one still queued (IDXGISwapChain::Present; without
    // DXGI_PRESENT_ALLOW_TEARING it never tears). At sync interval 1 a picture that missed its
    // refresh stayed queued and each one after it waited behind the one before: 97 % of the
    // pictures of a 60 fps run reached the screen two refreshes after their Present. And a
    // refresh in every 69 (each 1.15 s at 59.87 Hz) got no new picture: a 59 fps beat from
    // outside Moono on the test machine, which the game presenting its own frames at interval 1
    // has as well (camera off, in the sandbox or out of it) and interval 0 does not. Near 60 fps
    // the refreshes that showed a picture again while moving went from 1.6 to 2.0 % to 0.2 to
    // 0.5 %. Composed by DWM, interval 1 as before.
    bool flipped{};
    long long modes[4]{};
    // Moved pictures that came a refresh or more late (CPU interval over 1.5 periods), and of
    // them those presented within 50 ms after a handover (the game's frame on the GPU).
    long long latePictures{}, lateAfterHandover{};
    double lastMovedAt{};
    // Fill while moving: the share of each moved picture the game frame's pixels cover, and the
    // lead's beyond them (the rest comes from older views, the guard or the photograph).
    long long fillPictures{};
    double fillFrame{}, fillLead{}, fillWorst{1}, fillReal{}, fillRealWorst{1};

    static double overlap(Pose a, Pose b, float aspect)
    {
        double w = std::min(a.x + a.size * aspect, b.x + b.size * aspect) - std::max(a.x - a.size * aspect, b.x - b.size * aspect);
        double h = std::min(a.y + a.size, b.y + b.size) - std::max(a.y - a.size, b.y - b.size);
        return w > 0 && h > 0 ? w * h / (4. * a.size * a.size * aspect) : 0;
    }
    // Smoothness while moving (camera_motion, async_camera_metrics.h), under gpu. Refreshes
    // come from DXGI's frame statistics when it gives them: which presents moved, by count.
    CameraMotionTracker motion{};
    // A game frame's jump the display eases out (camera_glide_start); the display thread's, as `frame`.
    CameraGlide glide{};
    // The pose of the last picture drawn by the trajectory, and the refresh it was drawn for
    // (camera_glide_steer); 0: none yet.
    Pose drawn{};
    double drawnFor = 0;
    // drawnFor for the launcher's key events (camera_drawn_for), read without the lock.
    std::atomic<double> drawnForShared{0};
    unsigned char movedById[64]{};
    UINT statsPresent{}, statsRefresh{};
    // The display's refresh period from its statistics (camera_clock_sync).
    CameraRefreshClock clock{};
    double refreshPeriod(int hz) const { return camera_clock_period(&clock, 1.0 / std::clamp(hz, 24, 1000)); }

    ~Camera()
    {
        if (stop)
            SetEvent(stop);
        if (thread.joinable())
            thread.join();
        if (oldLatency)
            chain->SetMaximumFrameLatency(oldLatency);
        if (context && !first)
        {
            ID3D11ShaderResourceView *none[8]{};
            context->PSSetShaderResources(0, 8, none);
            context->OMSetRenderTargets(0, nullptr, nullptr);
        }
        if (timer)
            CloseHandle(timer);
        if (wake)
            CloseHandle(wake);
        if (stop)
            CloseHandle(stop);
    }
    bool init(HWND h, ID3D11Device *d, IDXGISwapChain *sc, HANDLE slot)
    {
        window = h;
        latencyWaitable = slot; // borrowed from the swap chain owner until camera_stop joins the thread
        device = d;
        d->GetImmediateContext(&context);
        ComPtr<ID3D11Texture2D> back;
        if (FAILED(sc->QueryInterface(IID_PPV_ARGS(&chain))) ||
            FAILED(sc->GetBuffer(0, IID_PPV_ARGS(&back))) ||
            FAILED(d->CreateRenderTargetView(back.Get(), nullptr, &target)) ||
            FAILED(d->CreateVertexShader(cameraVS, sizeof(cameraVS), nullptr, &vs)) ||
            FAILED(d->CreatePixelShader(cameraPS, sizeof(cameraPS), nullptr, &ps)) ||
            FAILED(d->CreatePixelShader(separatePS, sizeof(separatePS), nullptr, &separate)) ||
            FAILED(d->CreatePixelShader(guardPS, sizeof(guardPS), nullptr, &separateGuard)) ||
            FAILED(d->CreatePixelShader(calibratePS, sizeof(calibratePS), nullptr, &calibrate)) ||
            FAILED(d->CreatePixelShader(atlasPS, sizeof(atlasPS), nullptr, &updateAtlas)) ||
            FAILED(d->CreatePixelShader(cachePS, sizeof(cachePS), nullptr, &storeCache)))
            return false;
        D3D11_RASTERIZER_DESC raster{};
        raster.FillMode = D3D11_FILL_SOLID;
        raster.CullMode = D3D11_CULL_NONE;
        raster.DepthClipEnable = TRUE;
        raster.ScissorEnable = TRUE;
        if (FAILED(d->CreateRasterizerState(&raster, &scissored))) return false;
        D3D11_SAMPLER_DESC samp{};
        samp.Filter = D3D11_FILTER_MIN_MAG_LINEAR_MIP_POINT;
        samp.AddressU = samp.AddressV = samp.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
        samp.MaxLOD = D3D11_FLOAT32_MAX;
        samp.ComparisonFunc = D3D11_COMPARISON_NEVER;
        D3D11_BUFFER_DESC cb{};
        cb.ByteWidth = sizeof(ShaderConstants);
        cb.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
        if (FAILED(d->CreateSamplerState(&samp, &sampler)) ||
            FAILED(d->CreateBuffer(&cb, nullptr, &constants)))
            return false;
        samp.AddressU = samp.AddressV = D3D11_TEXTURE_ADDRESS_WRAP;
        if (FAILED(device->CreateSamplerState(&samp, &repeatSampler))) return false;
        wake = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        stop = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        timer =
            CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
        if (!wake || !stop || !timer || !latencyWaitable || FAILED(chain->GetMaximumFrameLatency(&oldLatency)) ||
            FAILED(chain->SetMaximumFrameLatency(1)))
            return false;
        thread = std::thread([this] { run(); });
        return true;
    }
    // AcquireSync and ReleaseSync can enter the immediate context/driver themselves.
    // Keep the entire ownership transfer mutually exclusive with Draw and Present. The wait for
    // the game's release of key 1 took up to 50 ms at 50 to 60 fps (the trace's K lines), so
    // AcquireSync tries without waiting under the lock, which is let go between tries. A try with
    // a zero timeout still waits, though: timed, the first try took the whole wait every time, 5
    // to 14 ms over 100 times in a 60 fps run, a draw behind it. After an event query on this
    // device had signaled, the try took none, so it waits for this device's own queued work.
    // Waiting outside the lock (the device's ID3D11Multithread lock on) or for the query first
    // changed nothing on the screen: whole-GPU stalls of 50 to 65 ms held the draws inside
    // Direct3D as well, and the runs' jank followed how many refreshes the pictures queued.
    HRESULT handover(ID3D11Texture2D *shared, IDXGIKeyedMutex *key, DWORD timeout, const Frame &next)
    {
        double asked = seconds();
        std::unique_lock lock(gpu);
        HRESULT hr;
        while ((hr = key->AcquireSync(1, 0)) == static_cast<HRESULT>(WAIT_TIMEOUT) && (seconds() - asked) * 1000 < timeout)
        {
            lock.unlock();
            pauseForPicture();
            lock.lock();
        }
        if (hr != S_OK)
            return hr;
        double locked = seconds();
        struct Held
        {
            Camera *c;
            double since;
            ~Held()
            {
                double d = seconds() - since;
                c->heldHandovers++;
                c->handoverHeld += d;
                c->handoverHeldMax = std::max(c->handoverHeldMax, d);
            }
        } held{this, locked};
        handovers++;
        double now = locked;
        if (lastHandover && now - lastHandover > longestGap)
        {
            longestGap = now - lastHandover;
            movedInLongestGap = movedSinceHandover;
        }
        lastHandover = now;
        movedSinceHandover = 0;
        bool copied = publish(shared, next);
        hr = key->ReleaseSync(0);
        CAMERA_TRACE(0, "K %.6f %.3f %.3f\n", asked, (locked - asked) * 1000, (seconds() - locked) * 1000);
        return FAILED(hr) || copied ? hr : E_FAIL;
    }
    // Half a millisecond between handover's tries (a high-resolution timer of the thread's own:
    // Sleep's ticks can be 15.6 ms). The trace's K line: when the handover asked, how long it
    // waited for the game's picture and how long it held the lock after, in ms.
    static void pauseForPicture()
    {
        struct Timer
        {
            HANDLE h = CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
            ~Timer() { if (h) CloseHandle(h); }
        };
        thread_local Timer timer;
        LARGE_INTEGER due;
        due.QuadPart = -5000; // 0.5 ms, relative, in 100 ns units
        if (timer.h && SetWaitableTimer(timer.h, &due, 0, nullptr, nullptr, FALSE))
            WaitForSingleObject(timer.h, 50);
        else
            Sleep(1);
    }
    bool publish(ID3D11Texture2D *shared, const Frame &next)
    {
        if (failed)
            return false;
        if (sharedTexture != shared)
        {
            ComPtr<ID3D11ShaderResourceView> view;
            if (FAILED(device->CreateShaderResourceView(shared, nullptr, &view))) return false;
            sharedView = std::move(view);
            sharedTexture = shared;
        }
        // The private picture holds the original world and sky above the HUD and
        // hover widgets. The shared input also contains transient render references.
        int w = 2 * next.width, h = 2 * next.height;
        if (textureW != w || textureH != h)
        {
            source.Reset();
            texture.Reset();
            D3D11_TEXTURE2D_DESC t{};
            t.Width = w;
            t.Height = h;
            t.ArraySize = t.MipLevels = 1;
            t.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
            t.SampleDesc.Count = 1;
            t.BindFlags = D3D11_BIND_SHADER_RESOURCE;
            if (FAILED(device->CreateTexture2D(&t, nullptr, &texture)) ||
                FAILED(device->CreateShaderResourceView(texture.Get(), nullptr, &source)))
                return false;
            foregroundView.Reset();
            foregroundTarget.Reset();
            foreground.Reset();
            t.Width = next.width;
            t.Height = next.height;
            t.BindFlags |= D3D11_BIND_RENDER_TARGET;
            if (FAILED(device->CreateTexture2D(&t, nullptr, &foreground)) ||
                FAILED(device->CreateRenderTargetView(foreground.Get(), nullptr, &foregroundTarget)) ||
                FAILED(device->CreateShaderResourceView(foreground.Get(), nullptr, &foregroundView))) return false;
            keyView.Reset();
            keyTarget.Reset();
            t.Width = 2; t.Height = 1;
            ComPtr<ID3D11Texture2D> key;
            if (FAILED(device->CreateTexture2D(&t, nullptr, &key)) ||
                FAILED(device->CreateRenderTargetView(key.Get(), nullptr, &keyTarget)) ||
                FAILED(device->CreateShaderResourceView(key.Get(), nullptr, &keyView))) return false;
            guard = {};
            guardImage = {};
            lead = {};
            photoFrames[leadSlot] = 0;
            leadImage = {};
            cachedSky = false;
            textureW = w;
            textureH = h;
            detail[0] = {};
            detail[1] = {};
        }
        ID3D11ShaderResourceView *none = nullptr;
        context->PSSetShaderResources(0, 1, &none);
        bool contentChanged = next.generation != frame.generation || next.overlay != frame.overlay ||
            (cachedSky && next.hasSky && next.hasSky != cachedSky);
        double now = seconds();
        if (contentChanged) { guard = {}; lead = {}; photoFrames[leadSlot] = 0; cachedSky = false; cleanFrame.camera = {}; }
        if (first || contentChanged || frame.width != next.width || frame.height != next.height || frame.hasSky != next.hasSky)
        {
            detail[0].pose = detail[1].pose = {};
            historyAnchor = next.camera;
        }
        else if (pastHistoryAnchor(next.camera, historyAnchor))
        {
            // The outgoing foreground is the last rendered state of the area we are
            // leaving. Its first frame may still have carried the preceding overlay.
            if (frame.historyReady && historyTexture(frame))
            {
                if (!rememberDetail(frame)) return false;
                if (atlas(frame).target) { refreshBackground(frame, historyView(frame)); lastAtlasUpdate = now; }
            }
            historyAnchor = next.camera;
        }
        // Keep the original frame for every aligned view that separates the sky.
        D3D11_BOX box{0, next.hasSky ? 0u : UINT(next.height), 0, UINT(next.width), UINT(2 * next.height), 1};
        context->CopySubresourceRegion(texture.Get(), 0, 0, box.top, 0, shared, 0, &box);
        if (next.hasSky)
        {
            cachedSky = next.hasSky;
            D3D11_BOX plate{UINT(next.width), 0, 0, UINT(next.width*2), UINT(next.height), 1};
            context->CopySubresourceRegion(texture.Get(), 0, plate.left, 0, 0, shared, 0, &plate);
        }
        if (next.hasPointer)
        {
            box.left = next.pointerLeft; box.right = next.pointerRight;
            box.top = 2 * next.height + next.pointerTop;
            box.bottom = 2 * next.height + next.pointerBottom;
            context->CopySubresourceRegion(texture.Get(), 0, next.width + box.left, next.height + next.pointerTop,
                                           0, shared, 0, &box);
        }
        // Only this handover owns the shared image. Resolve its references here;
        // every later display refresh or history update reads private textures.
        context->PSSetShaderResources(0, 1, sharedView.GetAddressOf());
        resolveForeground(next);
        prepareCleanHistory(next);
        context->PSSetShaderResources(0, 1, &none);
        // The cache takes the lead drawn with this frame, then the frame itself over it.
        if (prepareCache(next, contentChanged || first || frame.hasSky != next.hasSky))
        {
            float frameAspect = next.aspect();
            if (next.newLead && lead.size && photoFrames[leadSlot] == unsigned(next.gameFrame))
                storeInCache(leadImage.view.Get(), lead, frameAspect);
            storeInCache(historyView(next), next.camera, frameAspect);
        }
        // A sparse pre-annotation photograph may be our last clean image at this
        // exact pose. Preserve it even if subsequent annotated frames keep moving.
        bool cleanSample = next.historyReady && next.cleanHeight > 0 && historyTexture(next);
        if (cleanSample && !rememberDetail(next)) return false;
        // The outgoing frame can still draw and update its own terrain until this
        // handover. Install the next photograph before updating the incoming frame.
        const bool replaceTerrain = !next.overlay && pendingTerrain.has_value();
        if (replaceTerrain)
        {
            terrainAtlas = std::move(*pendingTerrain);
            pendingTerrain.reset();
        }
        // Without a world photograph, accumulate the same separated, annotation-free
        // views used for overlays. Unseen cells stay transparent to the current sky.
        if (next.overlay || !terrainAtlas.view) selectCapturedMap(next);
        if (next.historyReady && atlas(next).target && (cleanSample || now - lastAtlasUpdate >= 2.0) && historyView(next))
        {
            refreshBackground(next, historyView(next));
            lastAtlasUpdate = now;
        }
        if (first || frame.generation != next.generation || frame.releaseSequence != next.releaseSequence)
            heldButton = 0;
        countSnap(next, now);
        frame = next;
        dirty = true;
        first = false;
        SetEvent(wake);
        return true;
    }
    // The view's jump as a game frame replaces the trajectory, while it moves (camera_motion).
    void countSnap(const Frame &next, double now)
    {
        if (first || next.generation != frame.generation || next.width != frame.width || next.height != frame.height)
        {
            glide.duration = 0;
            drawnFor = 0;
            drawnForShared = 0;
            return;
        }
        camera_motion_limits(&motion, next.path.left, next.path.bottom, next.path.width, next.path.height, next.path.aspect);
        CameraGlide kept = glide;
        int handover = camera_glide_tracks_path(&glide, frame.dragButton, next.dragButton);
        if (handover == CAMERA_HANDOVER_GRIP) camera_glide_grip_zoom(&glide, kept, drawn, drawnFor, next.height, &next.path);
        if (handover == CAMERA_HANDOVER_GRIP || (handover == CAMERA_HANDOVER_FROM_DRAWN && !(drawnFor > 0))) return;
        bool moving = now < frame.path.start + frame.path.duration || now < next.path.start + next.path.duration;
        const Pose *released = handover == CAMERA_HANDOVER_FROM_DRAWN ? &drawn : nullptr;
        double jump;
        int glided = camera_glide_handover(&glide, &frame.path, &next.path, released, drawnFor, next.height, now, &jump);
        if (glided) camera_motion_glide(&motion, jump, moving, next.path.flight != 0);
        else camera_motion_snap(&motion, jump, moving, next.path.flight != 0);
        if (glided) traceHandover(next, handover, now, jump);
    }

    // The trace's X line (async_camera_metrics.h): a handover that glided, with both paths, so a
    // game frame landing away from the view shown can be told apart from where it went on.
    void traceHandover(const Frame &next, int handover, double now, double jump)
    {
#ifndef MOONO_NO_TEST_HOOKS
        if (!camera_trace(0)) return;
        double at = std::max(now, drawnFor);
        auto path = [](const CameraTrajectory &p, char *out, size_t n)
        {
            snprintf(out, n, "%.6f %.4f %.5f %.5f %.5f %.5f %.5f %.4f %.4f %.0f %.0f %.1f %.0f",
                     p.start, p.frameTime, p.smoothDt, p.from.x, p.from.y, p.from.size, p.panX, p.panY,
                     p.duration, p.driveX, p.driveY, p.driveFrames, p.flight);
        };
        char last[256], incoming[256];
        path(frame.path, last, sizeof last);
        path(next.path, incoming, sizeof incoming);
        Pose lastAtStart = frame.path.at(next.path.start), lastAt = frame.path.at(at), nextAt = next.path.at(at);
        CAMERA_TRACE(0, "X %.6f %.6f %d %.3f %d %d | %.5f %.5f %.5f | %.5f %.5f %.5f | %.5f %.5f %.5f | %s | %s\n",
                     now, drawnFor, handover, jump, frame.dragButton, next.dragButton,
                     lastAtStart.x, lastAtStart.y, lastAtStart.size, lastAt.x, lastAt.y, lastAt.size,
                     nextAt.x, nextAt.y, nextAt.size, last, incoming);
#else
        (void)next; (void)handover; (void)now; (void)jump;
#endif
    }

    // DXGI's count of the refreshes the moved pictures took (GetFrameStatistics: the latest
    // present that reached the screen and its refresh). A run of presents that all moved counts.
    void readFrameStatistics()
    {
        DXGI_FRAME_STATISTICS stats{};
        if (!mediaQueried)
        {
            mediaQueried = true;
            chain.As(&media);
        }
        DXGI_FRAME_STATISTICS_MEDIA mediaStats{};
        if (media && SUCCEEDED(media->GetFrameStatisticsMedia(&mediaStats)))
        {
            if (mediaStats.PresentCount > statsPresent && unsigned(mediaStats.CompositionMode) < 4) modes[mediaStats.CompositionMode]++;
            if (mediaStats.PresentCount > statsPresent)
                flipped = mediaStats.CompositionMode == DXGI_FRAME_PRESENTATION_MODE_OVERLAY ||
                          mediaStats.CompositionMode == DXGI_FRAME_PRESENTATION_MODE_NONE;
            stats = {mediaStats.PresentCount, mediaStats.PresentRefreshCount, mediaStats.SyncRefreshCount, mediaStats.SyncQPCTime, mediaStats.SyncGPUTime};
        }
        else if (FAILED(chain->GetFrameStatistics(&stats)))
        {
            dxgiFailed++;
            return;
        }
        if (stats.PresentCount <= statsPresent) return;
        camera_motion_trace_refresh(stats.PresentCount, stats.PresentRefreshCount, stats.SyncRefreshCount, double(stats.SyncQPCTime.QuadPart) / qpcFrequency());
        if (stats.SyncQPCTime.QuadPart > 0)
            camera_clock_sync(&clock, double(stats.SyncQPCTime.QuadPart) / qpcFrequency(), 1.0 / std::clamp(frame.hz, 24, 1000));
        if (statsPresent && stats.PresentCount - statsPresent < 64 && stats.PresentRefreshCount > statsRefresh)
        {
            dxgiPresents += stats.PresentCount - statsPresent;
            dxgiRefreshes += stats.PresentRefreshCount - statsRefresh;
            bool allMoved = true;
            for (UINT id = statsPresent + 1; id <= stats.PresentCount && allMoved; ++id) allMoved = movedById[id % 64] && movedById[(id - 1) % 64];
            if (allMoved) camera_motion_displayed(&motion, stats.PresentCount - statsPresent, stats.PresentRefreshCount - statsRefresh);
        }
        else if (statsPresent)
            dxgiSkipped++;
        statsPresent = stats.PresentCount;
        statsRefresh = stats.PresentRefreshCount;
    }

    static bool pastHistoryAnchor(Pose camera, Pose anchor)
    {
        return !anchor.size || std::abs(camera.x - anchor.x) > .35f * anchor.size ||
            std::abs(camera.y - anchor.y) > .35f * anchor.size ||
            camera.size > 1.3f * anchor.size || anchor.size > 1.3f * camera.size;
    }

    // The guard covers a wider area than the two detailed views. In their overlap
    // use the most recent observation, even when an old guard is sent again.
    // On the same game frame the full-resolution image has the better samples. A photograph
    // never taken counts as taken at frame 0.
    void photographed(int slot, int taken, int now)
    {
        photoFrames[slot] = unsigned(taken);
        photoOrder[0] = newest;
        photoOrder[1] = newest ^ 1;
        photoOrder[2] = guardSlot;
        photoOrder[3] = leadSlot;
        auto age = [&](int i) { return unsigned(now) - photoFrames[i]; };
        for (int i = 1; i < 4; ++i)
            for (int j = i; j > 0 && age(photoOrder[j]) < age(photoOrder[j-1]); --j)
                std::swap(photoOrder[j], photoOrder[j-1]);
    }

    void unbindPhotographs()
    {
        // The display shader may have read this image at t2, t3 or t7, the cache at t8 and t9.
        ID3D11ShaderResourceView *empty[8]{};
        context->PSSetShaderResources(2, 8, empty);
    }

    void projectPhotographs(Pose next, float aspect, ShaderConstants &cb, ID3D11ShaderResourceView *(&views)[3]) const
    {
        struct Photo { Pose pose; ID3D11ShaderResourceView *view; };
        const Photo photos[] = {
            {detail[0].pose, detail[0].view.Get()}, {detail[1].pose, detail[1].view.Get()}, {guard, guardImage.view.Get()},
            {lead, leadImage.view.Get()}
        };
        float *transforms[] = {cb + 24, cb + 28, cb + 36};
        for (int i = 0; i < 3; ++i)
        {
            const auto &photo = photos[photoOrder[i]];
            views[i] = photo.view;
            auto pose = photo.pose;
            auto *uv = transforms[i];
            if (!pose.size) { uv[0] = -2; continue; }
            uv[0] = .5f + (next.x - pose.x - next.size * aspect) / (2 * pose.size * aspect);
            uv[1] = .5f + (pose.y - next.y - next.size) / (2 * pose.size);
            uv[2] = next.size / (pose.size * frame.width);
            uv[3] = next.size / (pose.size * frame.height);
        }
    }

    bool rememberDetail(const Frame &f)
    {
        if (pastHistoryAnchor(f.camera, detail[newest].pose)) newest ^= 1;
        auto &slot = detail[newest];
        auto *photo = historyTexture(f);
        if (!slot.texture)
        {
            D3D11_TEXTURE2D_DESC desc{};
            photo->GetDesc(&desc);
            desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
            if (FAILED(device->CreateTexture2D(&desc, nullptr, &slot.texture)) ||
                FAILED(device->CreateShaderResourceView(slot.texture.Get(), nullptr, &slot.view))) return false;
        }
        unbindPhotographs();
        context->CopyResource(slot.texture.Get(), photo);
        slot.pose = f.camera;
        photographed(newest, f.worldAnnotations ? cleanFrame.gameFrame : f.gameFrame, f.gameFrame);
        return true;
    }

    bool sameCleanSource(const Frame &f) const
    {
        return cleanView && cleanFrame.generation == f.generation && cleanFrame.overlay == f.overlay &&
            cleanFrame.hasSky == f.hasSky && cleanFrame.width == f.width && cleanFrame.height == f.height &&
            cleanFrame.camera.x == f.camera.x && cleanFrame.camera.y == f.camera.y && cleanFrame.camera.size == f.camera.size;
    }
    ID3D11Texture2D *historyTexture(const Frame &f) const
    {
        return !f.worldAnnotations ? foreground.Get() : sameCleanSource(f) ? cleanForeground.Get() : nullptr;
    }
    ID3D11ShaderResourceView *historyView(const Frame &f) const
    {
        return !f.worldAnnotations ? foregroundView.Get() : sameCleanSource(f) ? cleanView.Get() : nullptr;
    }
    void prepareCleanHistory(const Frame &f)
    {
        if (f.cleanHeight <= 0) return;
        if (!separateHistory && FAILED(device->CreatePixelShader(historyPS, sizeof(historyPS), nullptr, &separateHistory))) return;
        if (!cleanForeground || f.width != cleanFrame.width || f.height != cleanFrame.height)
        {
            D3D11_TEXTURE2D_DESC desc{};
            foreground->GetDesc(&desc);
            ComPtr<ID3D11Texture2D> tex;
            ComPtr<ID3D11RenderTargetView> rtv;
            ComPtr<ID3D11ShaderResourceView> srv;
            if (FAILED(device->CreateTexture2D(&desc, nullptr, &tex)) ||
                FAILED(device->CreateRenderTargetView(tex.Get(), nullptr, &rtv)) ||
                FAILED(device->CreateShaderResourceView(tex.Get(), nullptr, &srv))) return;
            cleanForeground = std::move(tex);
            cleanTarget = std::move(rtv);
            cleanView = std::move(srv);
        }
        resolveForeground(f, cleanTarget.Get());
        cleanFrame = f;
    }
    void resolveForeground(const Frame &f, ID3D11RenderTargetView *clean = nullptr)
    {
        ID3D11ShaderResourceView *empty = nullptr;
        bool newGuard = f.newGuard && !clean && f.width >= 2 && f.height >= 2;
        bool newLead = f.newLead && !clean && !f.overlay && f.leadRow >= 3 * f.height && f.width >= 2 && f.height >= 2;
        if (newGuard || newLead) unbindPhotographs();
        else context->PSSetShaderResources(4, 1, &empty);
        context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->VSSetShader(vs.Get(), nullptr, 0);
        ShaderConstants data{};
        data[3] = clean ? float(f.cleanHeight) : 0;
        data[8] = float(f.width);
        data[9] = float(f.height);
        data[19] = float(f.hasSky * 2);
        // The guard's pass: its references from (width, height), the light one half a picture right.
        data[12] = float(f.width);
        data[13] = float(f.height);
        data[14] = float(f.width / 2);
        data[15] = 0;
        context->UpdateSubresource(constants.Get(), 0, nullptr, data, 0, 0);
        context->PSSetConstantBuffers(0, 1, constants.GetAddressOf());
        if (f.hasSky == 1 && !clean)
        {
            // One fragment determines this frame's marker after ONI's lighting.
            context->PSSetShaderResources(5, 1, &empty);
            D3D11_VIEWPORT one{0, 0, 2, 1, 0, 1};
            context->RSSetViewports(1, &one);
            context->OMSetRenderTargets(1, keyTarget.GetAddressOf(), nullptr);
            context->PSSetShader(calibrate.Get(), nullptr, 0);
            context->Draw(3, 0);
            context->OMSetRenderTargets(0, nullptr, nullptr);
            context->PSSetShaderResources(5, 1, keyView.GetAddressOf());
        }
        if (newGuard)
        {
            // Separate at the guard's own pixel centers directly into the image
            // that later display refreshes sample.
            if (guardImage.target || makeImage(guardImage, f.width / 2, f.height / 2, nullptr))
            {
                D3D11_VIEWPORT guardViewport{0, 0, float(guardImage.width), float(guardImage.height), 0, 1};
                context->RSSetViewports(1, &guardViewport);
                context->OMSetRenderTargets(1, guardImage.target.GetAddressOf(), nullptr);
                context->PSSetShader(separateGuard.Get(), nullptr, 0);
                context->Draw(3, 0);
                guard = f.guard;
                photographed(guardSlot, f.guardFrame, f.gameFrame);
            }
        }
        if (newLead &&
            (leadImage.target && leadImage.width == UINT(f.width) && leadImage.height == UINT(f.height) || makeImage(leadImage, f.width, f.height, nullptr)))
        {
            // The guard's pass at the lead's row: its dark reference, the light one a picture to the right.
            ShaderConstants at{};
            std::copy(std::begin(data), std::end(data), at);
            at[12] = 0;
            at[13] = float(f.leadRow);
            at[14] = float(f.width);
            at[15] = 0;
            context->UpdateSubresource(constants.Get(), 0, nullptr, at, 0, 0);
            D3D11_VIEWPORT leadViewport{0, 0, float(f.width), float(f.height), 0, 1};
            context->RSSetViewports(1, &leadViewport);
            context->OMSetRenderTargets(1, leadImage.target.GetAddressOf(), nullptr);
            context->PSSetShader(separateGuard.Get(), nullptr, 0);
            context->Draw(3, 0);
            context->UpdateSubresource(constants.Get(), 0, nullptr, data, 0, 0);
            lead = f.lead;
            photographed(leadSlot, f.gameFrame, f.gameFrame);
        }
        D3D11_VIEWPORT viewport{0, 0, float(f.width), float(f.height), 0, 1};
        context->RSSetViewports(1, &viewport);
        auto *destination = clean ? clean : foregroundTarget.Get();
        context->OMSetRenderTargets(1, &destination, nullptr);
        context->PSSetShader(clean ? separateHistory.Get() : separate.Get(), nullptr, 0);
        context->Draw(3, 0);
        context->OMSetRenderTargets(0, nullptr, nullptr);
        context->PSSetShaderResources(4, 1, foregroundView.GetAddressOf());
    }

    static uint16_t cacheKey(int wrapX, int wrapY, unsigned epoch)
    {
        return uint16_t((wrapX & 15) | (wrapY & 15) << 4 | (epoch & 255) << 8);
    }
    static int floorDiv(float v, int size) { return int(std::floor(v / size)); }
    static float wrapIn(float v, int size) { return v - size * std::floor(v / size); }

    void newCacheEpoch(float density)
    {
        cacheDensity = density;
        cacheEpoch = cacheEpoch % 255 + 1;
        if (cacheEpoch == 1)
        {
            // Every epoch was used: empty the stamps for real.
            const float zero[4]{};
            context->ClearRenderTargetView(cacheStampTarget.Get(), zero);
            std::fill(cacheBlocks.begin(), cacheBlocks.end(), uint16_t(0));
        }
    }

    // The cache for this frame: made or dropped as the frame asks, emptied for a new world,
    // overlay, sky or size, or a zoom by more than a quarter (a pixel then stands for
    // another area than the cache's).
    bool prepareCache(const Frame &f, bool contentChanged)
    {
        if (!f.cache || f.width < 2 || f.height < 2)
        {
            if (cacheW) { unbindPhotographs(); cacheImage = {}; cacheStampTexture.Reset(); cacheStampTarget.Reset(); cacheStampView.Reset(); cacheBlocks.clear(); cacheW = cacheH = 0; }
            return false;
        }
        // Past 1080 lines' pixels the cache keeps their number (112 MB) at a lower density.
        float scale = std::min(1.f, std::sqrt(1920.f * 1080 / (float(f.width) * f.height)));
        int w = (int(cacheScreens * f.width * scale) + cacheBlock - 1) / cacheBlock * cacheBlock;
        int h = (int(cacheScreens * f.height * scale) + cacheBlock - 1) / cacheBlock * cacheBlock;
        float density = f.height * scale / (2 * f.camera.size);
        if (w != cacheW || h != cacheH)
        {
            unbindPhotographs();
            cacheW = cacheH = 0;
            D3D11_TEXTURE2D_DESC desc{};
            desc.Width = UINT(w);
            desc.Height = UINT(h);
            desc.ArraySize = desc.MipLevels = desc.SampleDesc.Count = 1;
            desc.Format = DXGI_FORMAT_R16_UINT;
            desc.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;
            cacheStampTexture.Reset(); cacheStampTarget.Reset(); cacheStampView.Reset();
            if (!makeImage(cacheImage, UINT(w), UINT(h), nullptr) ||
                FAILED(device->CreateTexture2D(&desc, nullptr, &cacheStampTexture)) ||
                FAILED(device->CreateRenderTargetView(cacheStampTexture.Get(), nullptr, &cacheStampTarget)) ||
                FAILED(device->CreateShaderResourceView(cacheStampTexture.Get(), nullptr, &cacheStampView)))
            {
                cacheImage = {};
                return false;
            }
            cacheW = w;
            cacheH = h;
            cacheBlocks.assign(size_t(w / cacheBlock) * (h / cacheBlock), 0);
            cacheEpoch = 0; // the next epoch clears
            newCacheEpoch(density);
        }
        else if (contentChanged || density > 1.25f * cacheDensity || cacheDensity > 1.25f * density)
            newCacheEpoch(density);
        return true;
    }

    // Writes a picture of the world at `pose` (the frame's aspect) into the cache, in the up to
    // four pieces the wrap cuts it into, and stamps the cache's blocks it covers whole.
    void storeInCache(ID3D11ShaderResourceView *picture, Pose pose, float aspect)
    {
        if (!cacheW || !picture || !pose.size) return;
        float u0 = (pose.x - pose.size * aspect) * cacheDensity, v0 = -(pose.y + pose.size) * cacheDensity;
        float uw = 2 * pose.size * aspect * cacheDensity, vh = 2 * pose.size * cacheDensity;
        if (uw >= cacheW || vh >= cacheH) return;
        unbindPhotographs();
        ShaderConstants data{};
        data[40] = u0; data[41] = v0; data[42] = uw; data[43] = vh;
        data[44] = float(cacheW); data[45] = float(cacheH); data[46] = float(cacheEpoch);
        context->UpdateSubresource(constants.Get(), 0, nullptr, data, 0, 0);
        context->PSSetConstantBuffers(0, 1, constants.GetAddressOf());
        context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->VSSetShader(vs.Get(), nullptr, 0);
        context->PSSetShader(storeCache.Get(), nullptr, 0);
        context->PSSetSamplers(0, 1, sampler.GetAddressOf());
        context->PSSetShaderResources(2, 1, &picture);
        D3D11_VIEWPORT viewport{0, 0, float(cacheW), float(cacheH), 0, 1};
        context->RSSetViewports(1, &viewport);
        ID3D11RenderTargetView *targets[] = {cacheImage.target.Get(), cacheStampTarget.Get()};
        context->OMSetRenderTargets(2, targets, nullptr);
        context->RSSetState(scissored.Get());
        float a = wrapIn(u0, cacheW), b = wrapIn(v0, cacheH);
        float xs[2][2] = {{a, std::min(a + uw, float(cacheW))}, {0, a + uw - cacheW}};
        float ys[2][2] = {{b, std::min(b + vh, float(cacheH))}, {0, b + vh - cacheH}};
        for (auto &x : xs)
            for (auto &y : ys)
            {
                if (x[1] <= x[0] || y[1] <= y[0]) continue;
                D3D11_RECT r{LONG(std::floor(x[0])), LONG(std::floor(y[0])), LONG(std::ceil(x[1])), LONG(std::ceil(y[1]))};
                context->RSSetScissorRects(1, &r);
                context->Draw(3, 0);
            }
        context->RSSetState(nullptr);
        context->OMSetRenderTargets(0, nullptr, nullptr);
        ID3D11ShaderResourceView *none = nullptr;
        context->PSSetShaderResources(2, 1, &none);
        int columns = cacheW / cacheBlock;
        for (float v = std::ceil(v0 / cacheBlock) * cacheBlock; v + cacheBlock <= v0 + vh; v += cacheBlock)
            for (float u = std::ceil(u0 / cacheBlock) * cacheBlock; u + cacheBlock <= u0 + uw; u += cacheBlock)
                cacheBlocks[size_t(int(wrapIn(v, cacheH)) / cacheBlock) * columns + int(wrapIn(u, cacheW)) / cacheBlock] =
                    cacheKey(floorDiv(u, cacheW), floorDiv(v, cacheH), cacheEpoch);
    }

    // The share of the view at `next` the game frame or the cache covers, on a grid of points.
    double realShare(Pose next, float aspect) const
    {
        const int step = 32;
        int inside = 0, all = 0;
        float perPixelX = 2 * next.size * aspect / frame.width, perPixelY = 2 * next.size / frame.height;
        float left = next.x - next.size * aspect, top = next.y + next.size;
        float fl = frame.camera.x - frame.camera.size * aspect, fr = 2 * frame.camera.x - fl;
        float fb = frame.camera.y - frame.camera.size, ft = frame.camera.y + frame.camera.size;
        int columns = cacheW / cacheBlock;
        for (int py = step / 2; py < frame.height; py += step)
            for (int px = step / 2; px < frame.width; px += step)
            {
                float x = left + px * perPixelX, y = top - py * perPixelY;
                all++;
                if (x >= fl && x <= fr && y >= fb && y <= ft) { inside++; continue; }
                if (!cacheW) continue;
                float u = x * cacheDensity, v = -y * cacheDensity;
                size_t block = size_t(int(wrapIn(v, cacheH)) / cacheBlock) * columns + int(wrapIn(u, cacheW)) / cacheBlock;
                if (block < cacheBlocks.size() && cacheBlocks[block] == cacheKey(floorDiv(u, cacheW), floorDiv(v, cacheH), cacheEpoch)) inside++;
            }
        return all ? double(inside) / all : 0;
    }

    bool makeImage(RenderImage &out, UINT width, UINT height, const BYTE *pixels)
    {
        RenderImage next;
        D3D11_TEXTURE2D_DESC desc{};
        desc.Width = width;
        desc.Height = height;
        desc.ArraySize = desc.MipLevels = desc.SampleDesc.Count = 1;
        desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        desc.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;
        D3D11_SUBRESOURCE_DATA data{pixels, width * 4, 0};
        ComPtr<ID3D11Texture2D> texture;
        if (FAILED(device->CreateTexture2D(&desc, pixels ? &data : nullptr, &texture)) ||
            FAILED(device->CreateShaderResourceView(texture.Get(), nullptr, &next.view)) ||
            FAILED(device->CreateRenderTargetView(texture.Get(), nullptr, &next.target))) return false;
        next.width = width;
        next.height = height;
        out = std::move(next);
        return true;
    }

    // Keep the last two colorings for this world. Switching to the ordinary
    // full-world photograph uses neither slot. Reuse an old world's allocation.
    void selectCapturedMap(const Frame &f)
    {
        if (!captured[currentMap].matches(f))
        {
            const int other = currentMap ^ 1;
            if (captured[other].matches(f)) currentMap = other;
            else
            {
                int slot = captured[currentMap].generation == f.generation ? other : currentMap;
                if (!captured[slot].image.view && !makeImage(captured[slot].image, 2048, 2048, nullptr) &&
                    captured[currentMap].image.view)
                    slot = currentMap; // Continue with the existing map under memory pressure.
                currentMap = slot;
                auto &map = captured[slot];
                map.generation = f.generation;
                map.overlay = f.overlay;
                map.sky = f.hasSky;
                if (map.image.target)
                {
                    ID3D11ShaderResourceView *empty = nullptr;
                    context->PSSetShaderResources(1, 1, &empty);
                    constexpr float unseen[4]{};
                    context->ClearRenderTargetView(map.image.target.Get(), unseen);
                }
            }
            lastAtlasUpdate = 0;
        }
        if (f.hasSky) captured[currentMap].sky = f.hasSky;
    }

    // Refresh only the part of the stored colony that ONI actually drew.
    // The full-colony texture has Unity's bottom row first, the snapshot its top row.
    void refreshBackground(const Frame &f, ID3D11ShaderResourceView *photo)
    {
        auto &cache = atlas(f);
        UINT backgroundW = cache.width, backgroundH = cache.height;
        float height = 2 * f.camera.size, width = height * f.aspect();
        float x = (f.camera.x - width * .5f - f.mapLeft) * backgroundW / f.mapWidth;
        float y = (f.camera.y - height * .5f - f.mapBottom) * backgroundH / f.mapHeight;
        float w = width * backgroundW / f.mapWidth, h = height * backgroundH / f.mapHeight;
        float l = std::clamp(x, 0.f, float(backgroundW)), t = std::clamp(y, 0.f, float(backgroundH));
        float r = std::clamp(x + w, 0.f, float(backgroundW)), b = std::clamp(y + h, 0.f, float(backgroundH));
        if (r <= l || b <= t) return;
        ShaderConstants data = {x, y, f.width / w, f.height / h, 0, 0, 0, 0, float(f.width), float(f.height)};
        ID3D11ShaderResourceView *empty = nullptr;
        context->PSSetShaderResources(1, 1, &empty);
        D3D11_VIEWPORT viewport{l, t, r-l, b-t, 0, 1};
        context->RSSetViewports(1, &viewport);
        context->OMSetRenderTargets(1, cache.target.GetAddressOf(), nullptr);
        context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->VSSetShader(vs.Get(), nullptr, 0);
        context->PSSetShader(updateAtlas.Get(), nullptr, 0);
        context->PSSetShaderResources(4, 1, &photo);
        context->UpdateSubresource(constants.Get(), 0, nullptr, data, 0, 0);
        context->PSSetConstantBuffers(0, 1, constants.GetAddressOf());
        context->PSSetSamplers(0, 1, sampler.GetAddressOf());
        context->Draw(3, 0);
        context->OMSetRenderTargets(0, nullptr, nullptr);
    }

    bool draw()
    {
        double asked = seconds();
        std::lock_guard lock(gpu);
        if (double waited = seconds() - asked; waited > .001)
        {
            blockedDraws++;
            blockedMax = std::max(blockedMax, waited);
        }
        if (first)
            return true;
        double now = seconds();
        const double period = refreshPeriod(frame.hz);
        double tick = now;
        if (lastDisplayTick && now - lastDisplayTick < 4 * period)
        {
            // DXGI tells us when a slot is free. CPU wake-up time within that slot
            // varies with the game frame's GPU work. Advance motion by refreshes;
            // slowly correct phase for fractional-Hz and variable-refresh displays.
            // A picture takes a refresh of its own (camera_tick): one presented less than half
            // a refresh after the last shows after it, not for the same refresh.
            double slots = std::max(1., std::round((now - lastDisplayTick) / period));
            double nominal = lastDisplayTick + slots * period;
            tick = std::max(lastDisplayTick, nominal + std::clamp(now - nominal, -.5 * period, .5 * period) / 32);
        }
        bool foreground = GetForegroundWindow() == window || testFront;
        // A held pan can outlive a managed frame. Losing the focus releases the keys (even if
        // the game thread cannot publish it yet): the game's next frame eases out what they added.
        // Keys from input that does not go through the window keep panning in the game.
        if (!foreground && !frame.keysWithoutFocus) camera_law_release(&frame.path, now, camera_law_epsilon(frame.camera.size, frame.height));
        Pose next = camera_glided(&glide, frame.path.at(tick + period), tick + period);
        const float aspect = frame.aspect();
        // A test run's posted pointer counts as the user's at the window (testPointer).
        bool pointerFront = foreground || testPointer;
        bool drag = pointerFront && frame.dragButton && buttonHeld(frame.dragButton);
        POINT point{};
        RECT bounds{};
        bool cursor = pointerFront && (drag || frame.hasPointer) && pointerIn(window, &point, &bounds);
        POINT delta{};
        if (cursor && frame.hasPointer)
            delta = {(LONG)std::lround(float(point.x) * frame.width / bounds.right - frame.mouseX),
                     (LONG)std::lround(float(point.y) * frame.height / bounds.bottom - frame.mouseY)};
        if (drag && cursor)
        {
            float u = float(point.x) / bounds.right;
            float v = 1.f - float(point.y) / bounds.bottom - 1.f / (frame.renderHeight > 0 ? frame.renderHeight : frame.height);
            next = frame.dragged(u, v, next.size, aspect);
        }
        // A game frame still carrying the old grip may arrive after the physical release.
        if (drag) heldButton = frame.dragButton;
        if (heldButton && !drag)
        {
            if (pointerFront && !buttonHeld(heldButton))
                next = current;
            else
                heldButton = 0;
        }
        {
            // `displayed` is the picture drawn last, even before its present: a pan button's grip
            // read from it (camera_grip) is where the view is held from, and a picture drawn past
            // it would step back once the grip's steer came.
            std::lock_guard view(viewLock);
            next = camera_grip_hold(gripHolds, drawnFor, displayed.generation == frame.generation, drawn, next);
            drawn = next;
            drawnFor = tick + period;
            drawnForShared.store(drawnFor, std::memory_order_relaxed);
            displayed = {frame.generation,   next.x - next.size * aspect,
                         next.y - next.size, 2 * next.size * aspect,
                         2 * next.size,
                         frame.camera.x - frame.camera.size * aspect, frame.camera.y - frame.camera.size,
                         2 * frame.camera.size * aspect, 2 * frame.camera.size};
        }
        wait = camera_wait(&frame.path, &glide, now, drag, pointerFront && frame.hasPointer);
        if (!dirty && delta.x == pointerDelta.x && delta.y == pointerDelta.y &&
            next.x == current.x && next.y == current.y && next.size == current.size)
            return true;
        const float scale = next.size / frame.camera.size;
        const float pixelsX = frame.width / (2 * frame.camera.size * aspect), pixelsY = frame.height / (2 * frame.camera.size);
        ShaderConstants cb = {(next.x - frame.camera.x) * pixelsX + (1 - scale) * frame.width * .5f,
                        -(next.y - frame.camera.y) * pixelsY + (1 - scale) * frame.height * .5f,
                        scale,
                        scale,
                        float(frame.width),
                        float(frame.height),
                        0,
                        0,
                        float(frame.width),
                        float(frame.height)};
        cb[10] = warning && frame.hasSky == 1 ? frame.borderStrength : 0;
        cb[11] = frame.hasSky && next.x == frame.camera.x && next.y == frame.camera.y && next.size == frame.camera.size;
        cb[12] = (frame.borderLeft - next.x + next.size*aspect) * frame.width / (2*next.size*aspect);
        cb[13] = (next.y + next.size - frame.borderTop) * frame.height / (2*next.size);
        cb[14] = (frame.borderRight - next.x + next.size*aspect) * frame.width / (2*next.size*aspect);
        cb[15] = (next.y + next.size - frame.borderBottom) * frame.height / (2*next.size);
        cb[16] = float(delta.x);
        cb[17] = float(delta.y);
        cb[18] = float(frame.hasPointer);
        cb[19] = float((atlas(frame).view ? 1 : 0) | (cachedSky * 2));
        cb[32] = float(frame.pointerLeft); cb[33] = float(frame.pointerTop);
        cb[34] = float(frame.pointerRight); cb[35] = float(frame.pointerBottom);
        cb[20] = (next.x - next.size * aspect - frame.mapLeft) / frame.mapWidth;
        cb[21] = (next.y + next.size - frame.mapBottom) / frame.mapHeight;
        cb[22] = 2 * next.size * aspect / (frame.width * frame.mapWidth);
        cb[23] = -2 * next.size / (frame.height * frame.mapHeight);
        ID3D11ShaderResourceView *photos[3];
        projectPhotographs(next, aspect, cb, photos);
        // The cache's world pixels from the screen's; the seam 45 pixels wide at 1080 lines.
        cb[40] = (next.x - next.size * aspect) * cacheDensity;
        cb[41] = -(next.y + next.size) * cacheDensity;
        cb[42] = 2 * next.size * aspect / frame.width * cacheDensity;
        cb[43] = 2 * next.size / frame.height * cacheDensity;
        cb[44] = float(cacheW);
        cb[45] = float(cacheH);
        cb[46] = float(cacheEpoch);
        cb[47] = 45.f * frame.height / 1080;
        context->UpdateSubresource(constants.Get(), 0, nullptr, cb, 0, 0);
        D3D11_VIEWPORT viewport{0, 0, float(frame.width), float(frame.height), 0, 1};
        context->RSSetViewports(1, &viewport);
        context->OMSetRenderTargets(1, target.GetAddressOf(), nullptr);
        context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->VSSetShader(vs.Get(), nullptr, 0);
        context->PSSetShader(ps.Get(), nullptr, 0);
        context->PSSetConstantBuffers(0, 1, constants.GetAddressOf());
        context->PSSetSamplers(0, 1, sampler.GetAddressOf());
        ID3D11ShaderResourceView *images[] = {source.Get(), atlas(frame).view.Get(), photos[0], photos[1], foregroundView.Get()};
        context->PSSetShaderResources(0, 5, images);
        ID3D11ShaderResourceView *edges[] = {warning.Get(), photos[2], cacheImage.view.Get(), cacheStampView.Get()};
        context->PSSetShaderResources(6, 4, edges);
        context->PSSetSamplers(1, 1, repeatSampler.GetAddressOf());
        context->Draw(3, 0);
        // One camera picture per available refresh, drawn just after a refresh (the latency
        // waitable, afterRefresh). On an overlay plane at sync interval 0 (flipped): see there.
        HRESULT presented = chain->Present(flipped ? 0 : 1, DXGI_PRESENT_DO_NOT_WAIT);
        if (presented == DXGI_ERROR_WAS_STILL_DRAWING)
        {
            dirty = true;
            wait = CAMERA_WAIT_REFRESH;
            return true;
        }
        if (FAILED(presented))
            return false;
        if (presented != S_OK) return true;
        queued = true;
        presents++;
        bool movedPicture = camera_motion_moved(current.x, current.y, current.size, next.x, next.y, next.size, frame.height);
        if (movedPicture)
        {
            moved++;
            movedSinceHandover++;
        }
        double shown = seconds();
        if (movedPicture && next.size > 0)
        {
            double fromFrame = overlap(next, frame.camera, aspect);
            double fromLead = lead.size && photoFrames[leadSlot] == unsigned(frame.gameFrame) ? std::max(0., overlap(next, lead, aspect) - fromFrame) : 0;
            fillPictures++;
            fillFrame += fromFrame;
            fillLead += fromLead;
            fillWorst = std::min(fillWorst, fromFrame + fromLead);
            double real = realShare(next, aspect);
            fillReal += real;
            fillRealWorst = std::min(fillRealWorst, real);
        }
        if (movedPicture)
        {
            if (lastMovedAt && shown - lastMovedAt > 1.5 * period && shown - lastMovedAt < 4 * period)
            {
                latePictures++;
                if (shown - lastHandover < .05) lateAfterHandover++;
            }
            lastMovedAt = shown;
        }
        camera_motion_picture(&motion, shown, movedPicture, period);
        camera_motion_path(&motion, movedPicture, tick + period, next.x, next.y, next.size, frame.height);
        UINT id = 0;
        if (SUCCEEDED(chain->GetLastPresentCount(&id)))
        {
            movedById[id % 64] = movedPicture;
            camera_motion_trace_present(id);
        }
        readFrameStatistics();
        lastDisplayTick = tick;
        pointerDelta = delta;
        dirty = false;
        current = next;
        return true;
    }
    // Just after the display's next refresh after `now` (under gpu), from the measured period and
    // the last refresh DXGI's statistics gave; 0 without them. With no picture queued the latency
    // waitable no longer wakes the thread at a refresh, and pictures timed by the period alone
    // drifted through it, a picture drawn late in a refresh missing the next one. Drawn this soon
    // after a refresh, a picture has the whole refresh to reach the screen.
    double afterRefresh(double now) const
    {
        if (!(clock.period > 0) || !(clock.last > 0) || now - clock.last > 1 || now < clock.last)
            return 0;
        return clock.last + std::ceil((now - clock.last) / clock.period) * clock.period + .0007;
    }
    void run()
    {
        // The Games multimedia class supplies a periodic display deadline even while
        // server GC workers occupy the normal-priority cores. Waiting uses no CPU.
        SetThreadDescription(GetCurrentThread(), L"Moono map presenter");
        DWORD taskIndex = 0;
        HANDLE task = AvSetMmThreadCharacteristicsW(L"Games", &taskIndex);
        if (task)
            AvSetMmThreadPriority(task, AVRT_PRIORITY_HIGH);
        else
            SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_ABOVE_NORMAL);
        struct Revert
        {
            HANDLE handle;
            ~Revert()
            {
                if (handle)
                    AvRevertMmThreadCharacteristics(handle);
            }
        } revert{task};
        HANDLE idle[] = {stop, wake};
        HANDLE paced[] = {stop, timer, wake};
        HANDLE scanout[] = {stop, latencyWaitable};
        double due = 0;
        for (;;)
        {
            if (wait == CAMERA_WAIT_FRAME)
            {
                DWORD result = WaitForMultipleObjects(2, idle, FALSE, INFINITE);
                if (result == WAIT_OBJECT_0) return;
                if (result == WAIT_FAILED) { failed = true; return; }
                due = 0;
            }
            if (queued)
            {
                // An unchanged cursor/pose needs no Present. Wait for a slot only after
                // actually queuing a picture; otherwise use the timer for pointer polling.
                DWORD result = WaitForMultipleObjects(2, scanout, FALSE, 100);
                if (result == WAIT_OBJECT_0) return;
                if (result == WAIT_FAILED) { failed = true; return; }
                queued = false;
                // A free slot can arrive early, in particular on a variable-refresh
                // display. Keep the refresh deadline across handovers while in motion.
            }
            double remaining = due - seconds();
            if (remaining > 0)
            {
                LARGE_INTEGER delay;
                delay.QuadPart = -std::max(1LL, (long long)(remaining * 10000000));
                if (!SetWaitableTimer(timer, &delay, 0, nullptr, nullptr, FALSE))
                {
                    failed = true;
                    return;
                }
                // At rest a handover needn't wait behind the pointer poll: another
                // frame could replace it by then. DXGI has already freed the slot.
                DWORD result = WaitForMultipleObjects(wait == CAMERA_POLL_POINTER ? 3 : 2, paced, FALSE, INFINITE);
                if (result == WAIT_OBJECT_0) return;
                if (result == WAIT_FAILED) { failed = true; return; }
                if (result == WAIT_OBJECT_0 + 2) due = 0;
            }
            else if (WaitForSingleObject(stop, 0) == WAIT_OBJECT_0)
                return;
            if (!draw())
            {
                failed = true;
                return;
            }
            double period, next;
            double now = seconds();
            {
                std::lock_guard lock(gpu);
                period = refreshPeriod(frame.hz);
                next = afterRefresh(now);
            }
            if (next > 0)
            {
                due = next;
                continue;
            }
            if (due == 0 || now - due > period * 4)
                due = now;
            due += period;
            // Present may return just after the next vblank. Consume this ready tick
            // immediately instead of systematically dropping every other refresh.
            if (due < now - period)
                due = now;
        }
    }
};
ENTRY Camera *camera_start(HWND h, ID3D11Device *d, IDXGISwapChain *sc, int frameSize, int viewSize, HANDLE latencyWaitable) noexcept
{
    if (frameSize != sizeof(Frame) || viewSize != sizeof(View))
        return nullptr;
    try
    {
        auto c = std::make_unique<Camera>();
        if (c->init(h, d, sc, latencyWaitable))
            return c.release();
    }
    catch (...)
    {
    }
    return nullptr;
}
// ---- Raw input outside the sandbox (async_camera_input.h; docs/tweaks/smooth-camera.md, "Raw
// input outside the sandbox"). A thread of its own takes the keyboard's and the mouse's raw input
// (WM_INPUT) on a message-only window as it happens, and steers the attached display thread at
// once, never calling into .NET: a collection or a slow frame in the game does not hold it.
// Its window is never the foreground one, so it registers with RIDEV_INPUTSINK (input whatever
// window is in the foreground) and acts only while the game's window is the foreground one
// (GetForegroundWindow, and a foreground hook): input typed in other programs is counted, nothing more. When
// the window loses it, the keys and buttons held go up (GLFW lets the game's go too). Without
// RIDEV_NOLEGACY or RIDEV_NOHOTKEYS the window's own messages and the hotkeys stay as they were. A device another raw input user in
// the process registered first stays theirs (one target per device and process), and one taken
// over later is noticed (camera_input_registrations) and left to them.
ENTRY int camera_steer(Camera *c, unsigned handovers, const Frame *steered, double eventTime);
ENTRY void camera_grip(int hold, View *out);
namespace input
{
std::mutex lock;
CameraInput state;
Camera *attached;
Frame base;
bool baseReady;
unsigned handovers;
HWND game, own;
bool foreground;
int glfwByScan[512], unityByScan[512];
// Registered here (bit 0 the keyboard, bit 1 the mouse), taken by another user first, taken over since.
std::atomic<int> registered, takenFirst, takenOver;
// Raw events that came while the game's window was not in the foreground (another of the game's
// windows, or a key's up after the focus left), for the report: none of them steers.
long long background;
// Raw events that came while the game's window was in the foreground, since the start: whether
// raw input is alive (CameraInput's check against the window's own key presses).
std::atomic<long long> focused;
std::atomic<int> started; // 0 not yet, 1 running, -1 failed
HANDLE ready;
char why[160];

SteerFrame steerFrame(const Frame &f)
{
    SteerFrame s{};
    s.path = f.path;
    s.width = f.width;
    s.height = f.height;
    s.renderHeight = f.renderHeight;
    s.generation = f.generation;
    s.dragButton = f.dragButton;
    s.releaseSequence = f.releaseSequence;
    s.anchorX = f.anchorX;
    s.anchorY = f.anchorY;
    s.keysWithoutFocus = f.keysWithoutFocus;
    s.cameraKeys = f.cameraKeys;
    s.inputSequence = f.inputSequence;
    return s;
}

Frame steered(const Frame &f, bool *changed)
{
    SteerFrame in = steerFrame(f), out;
    *changed = camera_steer_apply(&state.steer, &in, &out) != 0;
    Frame g = f;
    static_cast<CameraTrajectory &>(g.path) = out.path;
    g.keysWithoutFocus = out.keysWithoutFocus;
    g.dragButton = out.dragButton;
    g.anchorX = out.anchorX;
    g.anchorY = out.anchorY;
    g.releaseSequence = out.releaseSequence;
    return g;
}

// The attached thread's trajectory again from its last frame and the events it did not take
// (`time`: the event's, for the latency count; 0 after a handover). Under `lock`.
void steerAttached(double time);

SteerArea shownView()
{
    std::lock_guard view(viewLock);
    return {displayed.left, displayed.bottom, displayed.width, displayed.height, displayed.generation};
}

void pointerAt(bool centered = false)
{
    if (centered)
    {
        // The test source's events: the pointer at the window's center, not the user's.
        if (camera_steer_pointer(&state.steer, .5, .5)) steerAttached(0);
        return;
    }
    POINT p;
    RECT r;
    if (!GetCursorPos(&p) || !ScreenToClient(game, &p) || !GetClientRect(game, &r) || r.right <= 0 || r.bottom <= 0) return;
    if (camera_steer_pointer(&state.steer, double(p.x) / r.right, double(p.y) / r.bottom)) steerAttached(0);
}

void releaseAll(double time)
{
    while (state.heldKeyCount > 0)
    {
        int key = state.heldKeys[state.heldKeyCount - 1];
        if (camera_input_key(&state, key, 0, 0, time)) steerAttached(time);
    }
    for (int b = 0; b < 8; b++)
        if (state.heldButtons & (1 << b) && camera_input_button(&state, b, 0, time, shownView())) steerAttached(time);
}

// The registrations still ours (another user in the process registers the same device later).
void checkRegistrations()
{
    UINT count = 0;
    GetRegisteredRawInputDevices(nullptr, &count, sizeof(RAWINPUTDEVICE));
    std::vector<RAWINPUTDEVICE> list(count);
    if (count && GetRegisteredRawInputDevices(list.data(), &count, sizeof(RAWINPUTDEVICE)) == (UINT)-1) return;
    int ours = 0;
    for (auto &d : list)
        if (d.usUsagePage == 1 && d.hwndTarget == own) ours |= d.usUsage == 6 ? 1 : d.usUsage == 2 ? 2 : 0;
    takenOver |= registered & ~ours;
}

// A raw event (`front`: the game's window in the foreground; `test`: the test source's, its
// pointer at the window's center). Under `lock`.
void rawEvent(const RAWINPUT *in, double time, bool front, bool test)
{
    if (!front) background++;
    else focused++;
    if (in->header.dwType == RIM_TYPEKEYBOARD)
    {
        int scancode, down;
        if (!camera_raw_keyboard(in->data.keyboard.MakeCode, in->data.keyboard.Flags, in->data.keyboard.VKey, &scancode, &down)) return;
        int key = glfwByScan[scancode];
        // Ups always (a key held as the focus left went up then); downs in the foreground.
        if (key > 0 && (front || !down) && camera_input_key(&state, key, unityByScan[scancode], down, time)) steerAttached(time);
    }
    else if (in->header.dwType == RIM_TYPEMOUSE)
    {
        USHORT flags = in->data.mouse.usButtonFlags;
        if (!flags)
        {
            if (front && state.steer.grabButton) pointerAt(test);
            return;
        }
        auto m = camera_raw_mouse(flags, in->data.mouse.usButtonData);
        if (!front && !m.ups) return;
        pointerAt(test);
        for (int b = 0; b < 5; b++)
        {
            if (front && (m.downs & (1 << b)))
            {
                // The view holds where the grip is read until its steer is in (camera_grip).
                View grip{};
                camera_grip(1, &grip);
                if (camera_input_button(&state, b, 1, time, {grip.left, grip.bottom, grip.width, grip.height, grip.generation})) steerAttached(time);
                camera_grip(0, nullptr);
            }
            if ((m.ups & (1 << b)) && camera_input_button(&state, b, 0, time, shownView())) steerAttached(time);
        }
        if (front && m.wheel != 0 && camera_input_scroll(&state, m.wheel, time)) steerAttached(time);
    }
}

void raw(HRAWINPUT handle, double time)
{
    alignas(8) BYTE buffer[sizeof(RAWINPUT) + 16];
    UINT size = sizeof buffer;
    if (GetRawInputData(handle, RID_INPUT, buffer, &size, sizeof(RAWINPUTHEADER)) == (UINT)-1) return;
    bool front = foreground = GetForegroundWindow() == game;
    std::lock_guard l(lock);
    rawEvent(reinterpret_cast<RAWINPUT *>(buffer), time, front, false);
}

LRESULT CALLBACK windowProc(HWND h, UINT message, WPARAM w, LPARAM l)
{
    if (message == WM_INPUT) raw(reinterpret_cast<HRAWINPUT>(l), seconds());
    else if (message == WM_TIMER) checkRegistrations();
    return DefWindowProcW(h, message, w, l);
}

void CALLBACK foregroundChanged(HWINEVENTHOOK, DWORD, HWND, LONG, LONG, DWORD, DWORD)
{
    bool now = GetForegroundWindow() == game;
    if (now && !foreground) checkRegistrations();
    if (foreground && !now)
    {
        std::lock_guard l(lock);
        releaseAll(seconds());
    }
    foreground = now;
}

bool open()
{
    WNDCLASSEXW wc{sizeof wc};
    wc.lpfnWndProc = windowProc;
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.lpszClassName = L"MoonoRawInput";
    if (!RegisterClassExW(&wc)) { snprintf(why, sizeof why, "RegisterClassExW failed (%lu)", GetLastError()); return false; }
    own = CreateWindowExW(0, wc.lpszClassName, nullptr, 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, wc.hInstance, nullptr);
    if (!own) { snprintf(why, sizeof why, "CreateWindowExW failed (%lu)", GetLastError()); return false; }
    UINT count = 0;
    GetRegisteredRawInputDevices(nullptr, &count, sizeof(RAWINPUTDEVICE));
    std::vector<RAWINPUTDEVICE> list(count);
    if (count && GetRegisteredRawInputDevices(list.data(), &count, sizeof(RAWINPUTDEVICE)) == (UINT)-1) list.clear();
    int first = 0;
    for (auto &d : list)
        if (d.usUsagePage == 1) first |= d.usUsage == 6 ? 1 : d.usUsage == 2 ? 2 : 0;
    takenFirst = first;
    RAWINPUTDEVICE devices[2];
    UINT n = 0;
    // INPUTSINK only: the legacy messages and the hotkeys stay.
    if (!(first & 1)) devices[n++] = {1, 6, RIDEV_INPUTSINK, own};
    if (!(first & 2)) devices[n++] = {1, 2, RIDEV_INPUTSINK, own};
    if (!n) { snprintf(why, sizeof why, "the keyboard and the mouse are registered by another raw input user"); return false; }
    if (!RegisterRawInputDevices(devices, n, sizeof(RAWINPUTDEVICE))) { snprintf(why, sizeof why, "RegisterRawInputDevices failed (%lu)", GetLastError()); return false; }
    registered = (first & 1 ? 0 : 1) | (first & 2 ? 0 : 2);
    foreground = GetForegroundWindow() == game;
    if (!SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, nullptr, foregroundChanged, 0, 0, WINEVENT_OUTOFCONTEXT))
    { snprintf(why, sizeof why, "SetWinEventHook failed (%lu)", GetLastError()); return false; }
    // Every 2 s: are the registrations still ours?
    SetTimer(own, 1, 2000, nullptr);
    return true;
}

void run()
{
    // Above the game's threads: an event is steered as it comes.
    SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_HIGHEST);
    bool ok = open();
    started = ok ? 1 : -1;
    SetEvent(ready);
    if (!ok) return;
    MSG msg;
    while (GetMessageW(&msg, nullptr, 0, 0) > 0) DispatchMessageW(&msg);
}
} // namespace input

void input::steerAttached(double time)
{
    if (!attached || !baseReady) return;
    bool changed;
    Frame f = steered(base, &changed);
    if (!changed && time > 0) return;
    camera_steer(attached, handovers, &f, time);
}

// Starts the raw input thread for the game's window `game` (`glfwByScan`, `unityByScan`: GLFW's
// key and Unity's KeyCode for each of the 512 scancodes, as GLFW reads the window's messages).
// 1 when it runs; else camera_input_why says why.
ENTRY int camera_input_start(HWND game, const int *glfwByScan, const int *unityByScan)
{
    if (input::started == 0)
    {
        input::game = game;
        memcpy(input::glfwByScan, glfwByScan, sizeof input::glfwByScan);
        memcpy(input::unityByScan, unityByScan, sizeof input::unityByScan);
        camera_input_init(&input::state);
        input::ready = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        if (!input::ready) return 0;
        std::thread(input::run).detach();
        WaitForSingleObject(input::ready, 5000);
    }
    return input::started == 1;
}
// Unity's KeyCode for each scancode again: the keyboard layout changed (CameraInput).
ENTRY void camera_input_layout(const int *unityByScan)
{
    std::lock_guard l(input::lock);
    memcpy(input::unityByScan, unityByScan, sizeof input::unityByScan);
}
ENTRY const char *camera_input_why() { return input::why; }
// Steer `c` (null: none) from here on; its next frames count the events from now.
ENTRY void camera_input_attach(Camera *c)
{
    std::lock_guard l(input::lock);
    input::attached = c;
    input::baseReady = false;
    camera_input_restart(&input::state);
    if (c)
    {
        std::lock_guard g(c->gpu);
        input::handovers = c->handovers;
    }
}
// The game's camera bindings and zoom limits (CameraSteer.SetBindings' list): 0 when taken.
ENTRY int camera_input_bindings(const int *data, int length)
{
    std::lock_guard l(input::lock);
    return camera_steer_bindings(&input::state.steer, data, length) ? -1 : 0;
}
// The game's poll starts at `now` (CameraInput.PollStarting).
ENTRY void camera_input_poll(double now)
{
    std::lock_guard l(input::lock);
    camera_input_polled(&input::state, now);
}
// The game's window brought an event (`kind`: 0 key, 1 button, 2 scroll; `action` GLFW's, a
// scroll's sign): 1 and the source's time in *time when the source had it, else 0 and `now`.
ENTRY int camera_input_took(int kind, int code, int action, double now, double *time)
{
    std::lock_guard l(input::lock);
    return camera_input_match(&input::state, kind, code, action, now, time);
}
ENTRY int camera_input_took_grab(int button, int action, double now, CameraGrab *grab)
{
    std::lock_guard l(input::lock);
    return camera_input_match_grab(&input::state, button, action, now, grab);
}

// The last event the game took (Frame.inputSequence), mod 65536.
ENTRY int camera_input_taken()
{
    std::lock_guard l(input::lock);
    return input::state.taken;
}
struct InputReport
{
    long long sourced, steered, raced, dropped, background;
    int registered, takenFirst, takenOver;
};
// The counts since the last call, and the registrations.
ENTRY void camera_input_report(InputReport *out)
{
    std::lock_guard l(input::lock);
    *out = {input::state.sourced, input::state.steered, input::state.raced, input::state.dropped, input::background,
            input::registered, input::takenFirst, input::takenOver};
    input::state.sourced = input::state.steered = input::state.raced = input::state.dropped = input::background = 0;
}

// The devices registered here and those another raw input user took over since (bit 0 the
// keyboard, bit 1 the mouse), and the raw events taken in the foreground since the start.
ENTRY void camera_input_registrations(int *registered, int *takenOver, long long *focused)
{
    *registered = input::registered;
    *takenOver = input::takenOver;
    *focused = input::focused;
}

#ifndef MOONO_NO_TEST_HOOKS
// ---- The test source (the test hooks' ONI_TEST_CAMERA_INPUT): a thread of its own plays pan
// keys and wheel turns as WM_INPUT brings them (RAWINPUT records through rawEvent, the system's
// decoding), steering at once, and queues each for the game's window at its next poll
// (camera_input_test_window), as a real event's message.
namespace input
{
struct TestEvent { int kind, code, action; double value; };
std::mutex testLock;
std::vector<TestEvent> testQueue;

// A key (its scan code `scan`, virtual key `vkey`) or a wheel turn of `value` detents, as WM_INPUT
// brings it (RAWINPUT, read by the same rawEvent as the system's), with the game's window in front.
void testEvent(int kind, int glfw, int scan, int vkey, int down, double value)
{
    double time = seconds();
    int action = 0;
    RAWINPUT in{};
    if (kind == INPUT_KEY)
    {
        in.header.dwType = RIM_TYPEKEYBOARD;
        in.data.keyboard.MakeCode = USHORT(scan);
        in.data.keyboard.Flags = down ? RI_KEY_MAKE : RI_KEY_BREAK;
        in.data.keyboard.VKey = USHORT(vkey);
        in.data.keyboard.Message = down ? WM_KEYDOWN : WM_KEYUP;
    }
    else
    {
        in.header.dwType = RIM_TYPEMOUSE;
        in.data.mouse.usButtonFlags = RI_MOUSE_WHEEL;
        in.data.mouse.usButtonData = USHORT(short(std::lround(value * WHEEL_DELTA)));
    }
    {
        std::lock_guard l(lock);
        if (kind == INPUT_KEY)
        {
            bool held = false;
            for (int i = 0; i < state.heldKeyCount; i++) held |= state.heldKeys[i] == glfw;
            action = down ? held ? 2 : 1 : 0;
        }
        rawEvent(&in, time, true, true);
    }
    std::lock_guard t(testLock);
    testQueue.push_back({kind, glfw, action, value});
}

void testPlay(double seconds_)
{
    SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_HIGHEST);
    double start = seconds(), next = start;
    auto until = [&](double s) {
        next += s;
        while (seconds() < next)
            if (next - seconds() > .003) Sleep(1);
    };
    // GLFW's W, A, S, D, their scan codes and virtual keys.
    const int glfw[] = {87, 65, 83, 68}, scan[] = {0x11, 0x1E, 0x1F, 0x20}, vkey[] = {'W', 'A', 'S', 'D'};
    testFront = true;
    while (seconds() - start < seconds_)
        for (int k = 0; k < 4; k++)
        {
            testEvent(INPUT_KEY, glfw[k], scan[k], vkey[k], 1, 0);
            if (k == 1)
            {
                until(.25);
                testEvent(INPUT_SCROLL, 0, 0, 0, 0, 1);
                until(.2);
                testEvent(INPUT_SCROLL, 0, 0, 0, 0, -1);
                until(.05);
            }
            else until(.5);
            for (int i = 0; i < 6; i++)
            {
                until(.033);
                testEvent(INPUT_KEY, glfw[k], scan[k], vkey[k], 1, 0);
            }
            until(.002);
            testEvent(INPUT_KEY, glfw[k], scan[k], vkey[k], 0, 0);
            until(.45);
        }
    testFront = false;
}
} // namespace input

// Plays pan keys W, A, S, D for `seconds` from now: each held 0.7 s, with a keyboard's
// auto-repeat in its last 0.2 s, then 0.45 s up; with A a wheel turn up 0.25 s in and one down
// 0.2 s later, the game's window in front meanwhile. Proves the raw events' decoding, the matching,
// the steering and the frames' landing; not the system's delivery of WM_INPUT, nor pointer drags
// (the display reads the buttons' real state).
ENTRY void camera_input_test_play(double seconds)
{
    std::thread(input::testPlay, seconds).detach();
}
// The pointer the launcher's window took from its messages, at (u, v) of its client area (0 to
// 1 from the top left), with the GLFW buttons in `buttons` held (bit 0 left, 1 right, 2 middle):
// the display reads it in place of the system's pointer from now on (testPointer).
ENTRY void camera_test_pointer(float u, float v, int buttons)
{
    testPointerU = u;
    testPointerV = v;
    testButtons = buttons;
    testPointer = true;
}
// The test source's next event for the game's window: 1 and the event, else 0.
ENTRY int camera_input_test_window(int *kind, int *code, int *action, double *value)
{
    std::lock_guard t(input::testLock);
    if (input::testQueue.empty()) return 0;
    auto e = input::testQueue.front();
    input::testQueue.erase(input::testQueue.begin());
    *kind = e.kind; *code = e.code; *action = e.action; *value = e.value;
    return 1;
}

#endif

ENTRY HRESULT camera_handover(Camera *c, ID3D11Texture2D *tex, IDXGIKeyedMutex *key, DWORD timeout, const Frame *f)
{
    // Raw input's events the frame did not take move it as they moved the view.
    Frame next = *f;
    int version = 0;
    bool steering = false;
    {
        std::lock_guard l(input::lock);
        if (input::attached == c)
        {
            input::base = *f;
            input::baseReady = true;
            input::handovers++;
            bool changed;
            next = input::steered(*f, &changed);
            version = input::state.steer.version;
            steering = true;
        }
    }
    HRESULT hr = c->handover(tex, key, timeout, next);
    if (steering)
    {
        // An event during the handover was steered against the thread's frame before.
        std::lock_guard l(input::lock);
        if (input::state.steer.version != version) input::steerAttached(0);
    }
    return hr;
}
// The sandbox's launcher: `steered`'s trajectory for the frame handed over last (`handovers` of
// them so far, else nothing changes), moved by a pan key or the wheel at `eventTime` (0: not timed).
ENTRY int camera_steer(Camera *c, unsigned handovers, const Frame *steered, double eventTime)
{
    std::lock_guard lock(c->gpu);
    if (c->first || c->handovers != handovers) return 0;
    c->frame.path = steered->path;
    c->frame.keysWithoutFocus = steered->keysWithoutFocus;
    // A pan button the frame did not take: its grip, and a release's end of the hold.
    CameraGlide kept = c->glide;
    int handover = camera_glide_tracks_path(&c->glide, c->frame.dragButton, steered->dragButton);
    bool glide = handover != CAMERA_HANDOVER_GRIP;
    if (!glide) camera_glide_grip_zoom(&c->glide, kept, c->drawn, c->drawnFor, c->frame.height, &c->frame.path);
    c->frame.dragButton = steered->dragButton;
    c->frame.anchorX = steered->anchorX;
    c->frame.anchorY = steered->anchorY;
    if (c->frame.releaseSequence != steered->releaseSequence) c->heldButton = 0;
    c->frame.releaseSequence = steered->releaseSequence;
    // The picture drawn last can be past where the steered trajectory has the view then: ease from it.
    if (glide && c->drawnFor > 0) {
        Pose is = c->frame.path.at(c->drawnFor);
        double pixels = camera_pose_gap(c->drawn, is, c->frame.height);
        camera_glide_steer(&c->glide, c->drawn, c->drawnFor, pixels, &c->frame.path);
        // The trace's Y line: a pan button's steer, from the picture drawn last.
        CAMERA_TRACE(0, "Y %.6f %.6f %.6f %d %.3f | %.5f %.5f %.5f | %.5f %.5f %.5f | %.6f %.4f %.5f %.5f %.0f %.0f\n",
                     camera_trace_now(), eventTime, c->drawnFor, steered->dragButton, pixels, c->drawn.x, c->drawn.y, c->drawn.size,
                     is.x, is.y, is.size, c->frame.path.start, c->frame.path.frameTime, c->frame.path.panX, c->frame.path.panY,
                     c->frame.path.driveX, c->frame.path.driveY);
    }
    camera_motion_steer(&c->motion, eventTime, c->lastHandover);
    c->dirty = true;
    SetEvent(c->wake);
    return 1;
}
// The refresh the last picture was drawn for (0: none yet): a pan key's up in the sandbox's
// launcher keeps its drive through the step that picture showed (CameraSteer.Key).
ENTRY double camera_drawn_for(Camera *c)
{
    return c->drawnForShared.load(std::memory_order_relaxed);
}
ENTRY int camera_warning(Camera *c, const BYTE *pixels, UINT width, UINT height)
{
    std::lock_guard lock(c->gpu);
    if (c->warning) return 1;
    if (!pixels || !width || !height) return 0;
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = width; desc.Height = height;
    desc.ArraySize = desc.MipLevels = desc.SampleDesc.Count = 1;
    desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    desc.Usage = D3D11_USAGE_IMMUTABLE;
    D3D11_SUBRESOURCE_DATA data{pixels,width*4,0};
    ComPtr<ID3D11Texture2D> texture;
    return SUCCEEDED(c->device->CreateTexture2D(&desc,&data,&texture)) &&
        SUCCEEDED(c->device->CreateShaderResourceView(texture.Get(),nullptr,&c->warning));
}
// Owned by the presenter for the lifetime of the photograph on this D3D device.
ENTRY Camera::RenderImage *camera_create_background(Camera *c, const BYTE *pixels, UINT width, UINT height)
{
    std::unique_ptr<Camera::RenderImage> image(new (std::nothrow) Camera::RenderImage);
    return image && pixels && width && height && c->makeImage(*image, width, height, pixels) ? image.release() : nullptr;
}
ENTRY void camera_bind_background(Camera *c, const Camera::RenderImage *image)
{
    // The next accepted handover takes its own references, including when a
    // temporary UI screen has stopped and restarted the display thread.
    c->pendingTerrain.emplace(image ? *image : Camera::RenderImage{});
}
ENTRY void camera_release_background(Camera::RenderImage *image)
{
    delete image;
}
ENTRY void camera_stop(Camera *c)
{
    {
        std::lock_guard l(input::lock);
        if (input::attached == c) input::attached = nullptr, input::baseReady = false;
    }
    delete c;
    std::lock_guard lock(viewLock);
    displayed.generation = -1;
}
struct Stats
{
    long long presents, moved, movedInLongestGap;
    double longestGap;
    long long heldHandovers;
    double handoverHeldMean, handoverHeldMax;
    long long blockedDraws;
    double blockedMax;
    long long dxgiPresents, dxgiRefreshes, dxgiSkipped, dxgiFailed;
    long long latePictures, lateAfterHandover;
    long long fillPictures;
    double fillFrame, fillLead, fillWorst, fillReal, fillRealWorst;
    long long modeComposed, modeOverlay, modeNone, modeFailed;
};
// Since the last call: pictures presented, those that moved, and the longest wait between
// game pictures (handovers) with the moved pictures presented while it lasted.
ENTRY void camera_stats(Camera *c, Stats *out)
{
    std::lock_guard lock(c->gpu);
    *out = {c->presents, c->moved, c->movedInLongestGap, c->longestGap, c->heldHandovers,
            c->heldHandovers ? c->handoverHeld / c->heldHandovers : 0, c->handoverHeldMax, c->blockedDraws, c->blockedMax,
            c->dxgiPresents, c->dxgiRefreshes, c->dxgiSkipped, c->dxgiFailed, c->latePictures, c->lateAfterHandover,
            c->fillPictures, c->fillPictures ? c->fillFrame / c->fillPictures : 0, c->fillPictures ? c->fillLead / c->fillPictures : 0,
            c->fillPictures ? c->fillWorst : 0, c->fillPictures ? c->fillReal / c->fillPictures : 0,
            c->fillPictures ? c->fillRealWorst : 0, c->modes[0], c->modes[1], c->modes[2], c->modes[3]};
    c->modes[0] = c->modes[1] = c->modes[2] = c->modes[3] = 0;
    c->fillPictures = 0;
    c->fillFrame = c->fillLead = c->fillReal = 0;
    c->fillWorst = c->fillRealWorst = 1;
    c->dxgiPresents = c->dxgiRefreshes = c->dxgiSkipped = c->dxgiFailed = c->latePictures = c->lateAfterHandover = 0;
    c->presents = c->moved = c->movedInLongestGap = c->heldHandovers = c->blockedDraws = 0;
    c->longestGap = c->handoverHeld = c->handoverHeldMax = c->blockedMax = 0;
}
// Smoothness while moving since the last call (async_camera_metrics.h).
ENTRY void camera_motion(Camera *c, CameraMotionReport *out)
{
    std::lock_guard lock(c->gpu);
    camera_motion_take(&c->motion, seconds(), out);
}
ENTRY void camera_read(View *out)
{
    std::lock_guard lock(viewLock);
    *out = displayed;
}
// A pan button going down (the sandbox's launcher, raw input): `hold` 1 reads the view shown into
// `out`, which grips there, and holds every picture drawn from then on at it, so none moves past
// the grip before its steer is in (a moving view stepped back up to a refresh's motion, 36 px, when
// a picture was drawn between the read and the steer); `hold` 0, once the steer is in or refused,
// lets the view go on.
ENTRY void camera_grip(int hold, View *out)
{
    std::lock_guard lock(viewLock);
    if (hold)
    {
        gripHolds++;
        if (out) *out = displayed;
    }
    else if (gripHolds > 0)
        gripHolds--;
}
