// From an x64 Visual Studio developer prompt, with the headers from build-camera.cmd
// in the current directory:
//   cl /nologo /std:c++17 /EHsc /I . path\to\async-camera-world-switch.cpp
#include "../../src/OniMoono.NativeHost/async-camera.cpp"
#include <cstdio>
#include <vector>
#pragma comment(lib, "d3d11.lib")
#pragma comment(lib, "avrt.lib")
#pragma comment(lib, "user32.lib")

#define CHECK(expr) do { if (!(expr)) { std::fprintf(stderr, "Line %d: %s\n", __LINE__, #expr); return 1; } } while (false)

int main()
{
    Camera camera;
    CHECK(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0,
        D3D11_SDK_VERSION, &camera.device, nullptr, &camera.context)));
    CHECK(SUCCEEDED(camera.device->CreateVertexShader(cameraVS, sizeof(cameraVS), nullptr, &camera.vs)));
    CHECK(SUCCEEDED(camera.device->CreatePixelShader(separatePS, sizeof(separatePS), nullptr, &camera.separate)));
    CHECK(SUCCEEDED(camera.device->CreatePixelShader(guardPS, sizeof(guardPS), nullptr, &camera.separateGuard)));
    CHECK(SUCCEEDED(camera.device->CreatePixelShader(calibratePS, sizeof(calibratePS), nullptr, &camera.calibrate)));
    CHECK(SUCCEEDED(camera.device->CreatePixelShader(atlasPS, sizeof(atlasPS), nullptr, &camera.updateAtlas)));
    D3D11_SAMPLER_DESC sampler{};
    sampler.Filter = D3D11_FILTER_MIN_MAG_LINEAR_MIP_POINT;
    sampler.AddressU = sampler.AddressV = sampler.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
    sampler.ComparisonFunc = D3D11_COMPARISON_NEVER;
    CHECK(SUCCEEDED(camera.device->CreateSamplerState(&sampler, &camera.sampler)));
    D3D11_BUFFER_DESC cb{};
    cb.ByteWidth = sizeof(Camera::ShaderConstants);
    cb.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
    CHECK(SUCCEEDED(camera.device->CreateBuffer(&cb, nullptr, &camera.constants)));
    camera.wake = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    CHECK(camera.wake);

    Frame frame{};
    frame.width = 16;
    frame.height = 8;
    // Square world projection stretched over a 2:1 output.
    frame.path.aspect = 1;
    frame.renderHeight = 8;
    frame.hz = 60;
    frame.mapWidth = frame.mapHeight = 32;
    frame.camera = {16, 16, 4};
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = 2 * frame.width;
    desc.Height = 4 * frame.height; // includes the optional clean world and its reference
    desc.ArraySize = desc.MipLevels = desc.SampleDesc.Count = 1;
    desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    desc.MiscFlags = D3D11_RESOURCE_MISC_SHARED_NTHANDLE | D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX;
    ComPtr<ID3D11Texture2D> shared;
    ComPtr<IDXGIKeyedMutex> key;
    CHECK(SUCCEEDED(camera.device->CreateTexture2D(&desc, nullptr, &shared)));
    CHECK(SUCCEEDED(shared.As(&key)));
    std::vector<UINT> pixels(desc.Width * desc.Height);
    auto publish = [&] {
        if (key->AcquireSync(0, 1000) != S_OK) return false;
        camera.context->UpdateSubresource(shared.Get(), 0, nullptr, pixels.data(), desc.Width * sizeof(UINT), 0);
        return key->ReleaseSync(1) == S_OK && camera_handover(&camera, shared.Get(), key.Get(), 1000, &frame) == S_OK;
    };
    auto photograph = [&](UINT colour) {
        auto *image = camera_create_background(&camera, reinterpret_cast<const BYTE*>(&colour), 1, 1);
        camera_bind_background(&camera, image);
        bool uploaded = image != nullptr;
        camera_release_background(image);
        return uploaded;
    };

    // A restarted camera borrows the same GPU image. Destroying the old
    // camera and dropping the cache cannot invalidate the new pending handover.
    const UINT seed = 0xffeeddcc;
    auto *cached = camera_create_background(&camera, reinterpret_cast<const BYTE*>(&seed), 1, 1);
    CHECK(cached);
    auto *const cachedView = cached->view.Get();
    {
        Camera previous;
        camera_bind_background(&previous, cached);
        CHECK(previous.pendingTerrain->view.Get() == cachedView);
    }
    camera_bind_background(&camera, cached);
    camera_release_background(cached);
    CHECK(publish() && camera.terrainAtlas.view.Get() == cachedView);

    frame.generation = 1;
    CHECK(photograph(0xff0000ff) && publish() && !camera.guardImage.view);
    auto first = camera.terrainAtlas.view;
    CHECK(first);
    frame.generation = 2;
    CHECK(photograph(0xffff0000));
    CHECK(camera_handover(&camera, shared.Get(), key.Get(), 0, &frame) == WAIT_TIMEOUT);
    CHECK(camera.frame.generation == 1 && camera.terrainAtlas.view.Get() == first.Get());
    CHECK(publish());
    auto second = camera.terrainAtlas.view;
    CHECK(camera.frame.generation == 2 && second && second.Get() != first.Get());

    // Opaque rock fills the left half of ONI's view. The right half is exposed
    // sky, where the black and white captures take the colour of the backdrop.
    constexpr UINT rock = 0xff3859ac;
    for (int y = 0; y < frame.height; ++y)
        for (int x = 0; x < frame.width; ++x)
        {
            pixels[y * desc.Width + x] = x < frame.width / 2 ? rock : 0xff000000;
            pixels[(2 * frame.height + y) * desc.Width + frame.width + x] = x < frame.width / 2 ? rock : 0xffffffff;
        }
    frame.generation = 3;
    frame.hasSky = frame.historyReady = frame.newGuard = 1;
    frame.guard = {16, 16, 7};
    camera_bind_background(&camera, nullptr);
    CHECK(camera.terrainAtlas.view.Get() == second.Get());
    CHECK(publish());
    CHECK(camera.frame.generation == 3 && !camera.terrainAtlas.view);
    frame.newGuard = 0;
    CHECK(publish() && camera.guard.size == frame.guard.size);

    D3D11_TEXTURE2D_DESC pixel = desc;
    pixel.Width = pixel.Height = 1;
    pixel.BindFlags = pixel.MiscFlags = 0;
    pixel.Usage = D3D11_USAGE_STAGING;
    pixel.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ComPtr<ID3D11Texture2D> readback;
    CHECK(SUCCEEDED(camera.device->CreateTexture2D(&pixel, nullptr, &readback)));
    auto pixelIs = [&](ID3D11ShaderResourceView* view, UINT x, UINT y, UINT expected) {
        if (!view) return false;
        ComPtr<ID3D11Resource> source;
        view->GetResource(&source);
        D3D11_BOX area{x, y, 0, x+1, y+1, 1};
        camera.context->CopySubresourceRegion(readback.Get(), 0, 0, 0, 0, source.Get(), 0, &area);
        D3D11_MAPPED_SUBRESOURCE mapped{};
        if (FAILED(camera.context->Map(readback.Get(), 0, D3D11_MAP_READ, 0, &mapped))) return false;
        UINT result = *static_cast<const UINT*>(mapped.pData);
        camera.context->Unmap(readback.Get(), 0);
        return result == expected;
    };
    auto atlasPixel = [&](float u, UINT expected) {
        auto &atlas = camera.atlas(frame);
        return pixelIs(atlas.view.Get(), UINT(u * atlas.width), atlas.height / 2, expected);
    };
    CHECK(atlasPixel(.4f, rock) && atlasPixel(.6f, 0) && atlasPixel(.32f, 0));
    frame.path.aspect = float(frame.width) / frame.height;
    // Nothing from the first world or the previous overlay may survive a change.
    // A frame with a live annotation has no clean pixels to seed the new view.
    frame.worldAnnotations = 1;
    frame.overlay = 1;
    CHECK(publish() && atlasPixel(.4f, 0));
    frame.overlay = 0;
    ++frame.generation;
    CHECK(publish() && !camera.guard.size && atlasPixel(.4f, 0));
    CHECK(photograph(0xffff0000) && publish() && atlasPixel(.4f, 0xffff0000));
    // Returning to a colouring during a long camera flight needs the previously
    // visited cells even when the new game frame hasn't reached them yet.
    frame.hasSky = frame.worldAnnotations = 0;
    frame.overlay = 1;
    CHECK(publish() && atlasPixel(.4f, rock));
    constexpr UINT tint = 0xff956b32;
    std::fill(pixels.begin(), pixels.end(), tint);
    frame.overlay = 2;
    CHECK(publish() && atlasPixel(.4f, tint));
    frame.worldAnnotations = 1; // No clean world input throughout these switches.
    frame.camera.x = 30;
    frame.overlay = 0;
    CHECK(publish() && atlasPixel(.4f, 0xffff0000));
    frame.overlay = 1;
    CHECK(publish() && atlasPixel(.4f, rock));
    frame.overlay = 2;
    CHECK(publish() && atlasPixel(.4f, tint));
    frame.overlay = 3;
    CHECK(publish() && atlasPixel(.4f, 0));
    frame.overlay = 2;
    CHECK(publish() && atlasPixel(.4f, tint));
    ++frame.generation;
    CHECK(publish() && atlasPixel(.4f, 0));

    // At the edge of the live frame a newly removed building used to reappear
    // from a detailed view even though ONI had photographed its empty cell.
    ComPtr<ID3D11PixelShader> display;
    Camera::RenderImage composite;
    CHECK(SUCCEEDED(camera.device->CreatePixelShader(cameraPS, sizeof(cameraPS), nullptr, &display)));
    CHECK(camera.makeImage(composite, frame.width, frame.height, nullptr));
    auto film = [&](UINT live, UINT wide, UINT clean = 0) {
        std::fill(pixels.begin(), pixels.end(), 0);
        for (int y = 0; y < frame.height; ++y)
            for (int x = 0; x < frame.width; ++x)
            {
                pixels[y * desc.Width + x] = live;
                pixels[(2 * frame.height + y) * desc.Width + frame.width + x] = live;
                pixels[(3 * frame.height + y) * desc.Width + x] = clean;
                pixels[(3 * frame.height + y) * desc.Width + frame.width + x] = clean;
                if (y < frame.height / 2)
                    pixels[(frame.height + y) * desc.Width + frame.width + x] = wide;
            }
        return publish();
    };
    auto displayedPixel = [&](float x, UINT expected) {
        Pose next{x, frame.camera.y, frame.camera.size};
        Camera::ShaderConstants constants{(x - frame.camera.x) * frame.height / (2 * next.size), 0, 1, 1,
            float(frame.width), float(frame.height), 0, 0, float(frame.width), float(frame.height)};
        ID3D11ShaderResourceView *photos[3];
        camera.projectPhotographs(next, float(frame.width) / frame.height, constants, photos);
        ID3D11ShaderResourceView *inputs[] = {camera.source.Get(), nullptr, photos[0], photos[1],
            camera.foregroundView.Get(), nullptr, nullptr, photos[2]};
        camera.context->PSSetShaderResources(0, 8, inputs);
        camera.context->UpdateSubresource(camera.constants.Get(), 0, nullptr, constants, 0, 0);
        camera.context->OMSetRenderTargets(1, composite.target.GetAddressOf(), nullptr);
        camera.context->PSSetShader(display.Get(), nullptr, 0);
        camera.context->Draw(3, 0);
        camera.context->OMSetRenderTargets(0, nullptr, nullptr);
        return pixelIs(composite.view.Get(), frame.width / 2, frame.height / 2, expected);
    };
    constexpr UINT cleared = 0xff836410, rebuilt = 0xff3769c3;
    ++frame.generation;
    frame.camera = {10, 16, 2};
    frame.hasSky = 2;
    frame.worldAnnotations = 0;
    frame.gameFrame = 10;
    CHECK(film(rock, 0));
    frame.camera.x = 16;
    frame.guard = {16, 16, 4};
    frame.newGuard = 1;
    frame.gameFrame = frame.guardFrame = 20;
    CHECK(film(rebuilt, cleared));
    CHECK(displayedPixel(10, cleared) && displayedPixel(7, rock) && displayedPixel(16, rebuilt));
    frame.gameFrame = 25;
    frame.guardFrame = 5; // a previously captured guard reaches the display again
    CHECK(film(rebuilt, cleared) && displayedPixel(10, rock) && displayedPixel(22, cleared));
    frame.guardFrame = 10;
    CHECK(film(rebuilt, cleared) && displayedPixel(10, rock)); // same frame, finer detail

    // A cached clean image under an annotation retains its original age when
    // the camera leaves that pose several frames later.
    ++frame.generation;
    frame.camera.x = 10;
    frame.guard.x = 10;
    frame.gameFrame = frame.guardFrame = 40;
    frame.worldAnnotations = 1;
    frame.cleanHeight = frame.height;
    CHECK(film(rebuilt, rock, rock));
    frame.gameFrame = frame.guardFrame = 55;
    frame.cleanHeight = 0;
    CHECK(film(rebuilt, cleared));
    frame.gameFrame = 60;
    frame.camera.x = 16;
    frame.newGuard = 0;
    CHECK(film(rebuilt, 0) && displayedPixel(10, cleared));

    // At an odd window size the cropped hover image can overlap the guard's
    // input coordinates. Their private outputs must remain independent.
    --frame.width;
    --frame.height;
    frame.hasSky = 2;
    frame.hasPointer = frame.newGuard = 1;
    frame.pointerLeft = frame.pointerTop = 1;
    frame.pointerRight = frame.width;
    frame.pointerBottom = frame.height;
    const UINT w = frame.width, h = frame.height;
    constexpr UINT hud = 0xff0a1248, hover = 0xff113dc7;
    for (UINT y = 0; y < h; ++y)
        for (UINT x = 0; x < w; ++x)
        {
            pixels[(h+y) * desc.Width + x] = hud;
            pixels[(2*h+y) * desc.Width + x] = hover;
            pixels[(h+y) * desc.Width + w+x] = rock;
        }
    CHECK(publish());
    D3D11_TEXTURE2D_DESC packed{};
    camera.texture->GetDesc(&packed);
    CHECK(packed.Width == 2*w && packed.Height == 2*h);
    CHECK(camera.guardImage.width == w/2 && camera.guardImage.height == h/2);
    CHECK(pixelIs(camera.guardImage.view.Get(), w/2-1, h/2-1, rock));
    CHECK(pixelIs(camera.source.Get(), 2*w-1, 2*h-1, hover));
    CHECK(pixelIs(camera.source.Get(), w-1, 2*h-1, hud));
    std::puts("The accepted frame owns its terrain, clean fallback colours, open sky and guard.");
    return 0;
}
