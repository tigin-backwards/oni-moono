// A small ONI scene for the Windows async camera. Separate a game frame with one
// sky, replace the sky as a camera pan would and compare the displayed pixels to a fresh frame.
// From the repository root in an x64 Visual Studio developer prompt:
//   cl /nologo /std:c++17 /EHsc /Fo:out\camera-colours.obj /Fe:out\camera-colours.exe tools\D3d11Native\async-camera-colours.cpp
//   out\camera-colours.exe src\OniMoono.NativeHost\async-camera.hlsl
#define NOMINMAX
#include <d3d11.h>
#include <d3dcompiler.h>
#include <wrl/client.h>
#include <algorithm>
#include <array>
#include <cmath>
#include <cstdio>
#include <cstdlib>

#pragma comment(lib, "d3d11.lib")
#pragma comment(lib, "d3dcompiler.lib")
using Microsoft::WRL::ComPtr;

using Pixel = std::array<unsigned char, 4>;
struct Sample
{
    const char* name;
    Pixel cell, originalSky, newSky;
    float transmission;
    Pixel measuredFrame{};
    unsigned char worldOpacity = 255;
};

static constexpr Sample samples[] = {
    {"orbital material leaves a tinted cell", {63,139,112}, {223,223,223,255}, {13,13,13,0}, 1},
    {"orbital material enters a tinted cell", {15,80,143}, {23,4,9,0}, {25,137,223,255}, 1},
    {"opaque building", {171,55,18}, {226,199,251,255}, {81,176,112,0}, 0},
    {"navigation line", {235,249,250}, {16,15,12,0}, {90,90,90,255}, 0},
    {"translucent surface in front of stars", {30,83,98}, {74,23,10,0}, {16,91,36,0}, .5f, {}, 128},
    {"translucent surface in front of orbital material", {10,60,115}, {180,30,44,255}, {134,149,79,255}, .5f},
    {"translucent edge leaving orbital material", {19,86,127}, {209,242,73,255}, {37,41,20,0}, .25f},
    {"opaque map edge", {0,0,0}, {237,205,172,255}, {189,176,110,255}, 0},
    {"independently rounded planet and cell captures", {76,147,139}, {202,202,202,255}, {0,0,0,0}, 1, {201,201,201,255}},
    {"open cell in dim starlight before the planet enters", {72,143,135}, {11,11,11,0}, {230,230,230,255}, 1, {81,151,144,255}, 0},
    {"cell uncovered behind a shaded orbital body", {74,145,137}, {235,235,235,255}, {17,17,17,0}, 1, {224,224,224,255}, 0},
    {"opaque annotation painted after the world camera", {94,119,128}, {11,11,11,0}, {230,230,230,255}, 0, {}, 0},
    {"translucent effect applied after the world camera", {60,80,100}, {100,100,100,0}, {200,200,200,255}, .5f, {}, 0},
};
static constexpr UINT width = ARRAYSIZE(samples);
static constexpr UINT height = 4;

// The game's object material replaces the cell colour under it. A star adds light.
// A world object in front attenuates either by its transmission.
static Pixel expected(const Sample& sample, const Pixel& sky)
{
    Pixel result{0, 0, 0, 255};
    for (int channel = 0; channel < 3; ++channel)
    {
        float cell = sample.cell[channel] * (1 - sample.transmission * sky[3] / 255.f);
        result[channel] = static_cast<unsigned char>(std::clamp(std::lround(cell + sample.transmission * sky[channel]), 0L, 255L));
    }
    return result;
}

static void check(HRESULT hr, const char* operation)
{
    if (SUCCEEDED(hr)) return;
    std::fprintf(stderr, "%s failed (0x%08lx)\n", operation, hr);
    std::exit(2);
}

static ComPtr<ID3DBlob> compile(const wchar_t* file, const char* entry, const char* profile)
{
    ComPtr<ID3DBlob> bytecode, diagnostics;
    HRESULT hr = D3DCompileFromFile(file, nullptr, D3D_COMPILE_STANDARD_FILE_INCLUDE, entry, profile,
                                    D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &bytecode, &diagnostics);
    if (diagnostics) std::fputs(static_cast<const char*>(diagnostics->GetBufferPointer()), stderr);
    check(hr, entry);
    return bytecode;
}

int wmain(int argc, wchar_t** argv)
{
    if (argc != 2)
    {
        std::fputs("Usage: camera-colours.exe path-to-async-camera.hlsl\n", stderr);
        return 2;
    }
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    check(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0,
                            D3D11_SDK_VERSION, &device, nullptr, &context), "create WARP device");

    auto vertexCode = compile(argv[1], "vertex", "vs_5_0");
    ComPtr<ID3D11VertexShader> vertex;
    check(device->CreateVertexShader(vertexCode->GetBufferPointer(), vertexCode->GetBufferSize(), nullptr, &vertex), "create vertex shader");
    auto pixelShader = [&](const char* entry) {
        auto code = compile(argv[1], entry, "ps_5_0");
        ComPtr<ID3D11PixelShader> shader;
        check(device->CreatePixelShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &shader), entry);
        return shader;
    };
    auto separate = pixelShader("separate");
    auto separateGuard = pixelShader("separateGuard");
    auto display = pixelShader("pixel");

    D3D11_TEXTURE2D_DESC desc{};
    desc.ArraySize = desc.MipLevels = desc.SampleDesc.Count = 1;
    desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    desc.Width = width * 2;
    desc.Height = 4 * height; // includes the optional clean-history strip
    desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    ComPtr<ID3D11Texture2D> snapshot, foreground, output, readback;
    ComPtr<ID3D11ShaderResourceView> source, world;
    ComPtr<ID3D11RenderTargetView> worldTarget, displayTarget;
    check(device->CreateTexture2D(&desc, nullptr, &snapshot), "create snapshot");
    check(device->CreateShaderResourceView(snapshot.Get(), nullptr, &source), "view snapshot");
    desc.Width = width;
    desc.Height = height;
    desc.BindFlags |= D3D11_BIND_RENDER_TARGET;
    check(device->CreateTexture2D(&desc, nullptr, &foreground), "create foreground");
    check(device->CreateShaderResourceView(foreground.Get(), nullptr, &world), "view foreground");
    check(device->CreateRenderTargetView(foreground.Get(), nullptr, &worldTarget), "target foreground");
    check(device->CreateTexture2D(&desc, nullptr, &output), "create output");
    check(device->CreateRenderTargetView(output.Get(), nullptr, &displayTarget), "target output");
    desc.BindFlags = 0;
    desc.Usage = D3D11_USAGE_STAGING;
    desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    check(device->CreateTexture2D(&desc, nullptr, &readback), "create readback");

    // Matches the native presenter's cbuffer and packed live, sky and no-sky rectangles.
    std::array<float, 40> constants = {
        0, 0, 1, 1, width, height, 1.f/(2*width), 1.f/(4*height), width, height, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 6,
    };
    D3D11_BUFFER_DESC bufferDesc{};
    bufferDesc.ByteWidth = sizeof(constants);
    bufferDesc.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
    D3D11_SUBRESOURCE_DATA data{constants.data(), 0, 0};
    ComPtr<ID3D11Buffer> buffer;
    check(device->CreateBuffer(&bufferDesc, &data, &buffer), "create frame constants");
    D3D11_SAMPLER_DESC samplerDesc{};
    samplerDesc.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
    samplerDesc.AddressU = samplerDesc.AddressV = samplerDesc.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
    samplerDesc.ComparisonFunc = D3D11_COMPARISON_ALWAYS;
    ComPtr<ID3D11SamplerState> sampler;
    check(device->CreateSamplerState(&samplerDesc, &sampler), "create sampler");

    std::array<Pixel, 8*width*height> pixels{};
    auto at = [&](UINT x, UINT y) -> Pixel& { return pixels[y*2*width + x]; };
    for (UINT i = 0; i < width; ++i)
    {
        at(i, 0) = samples[i].measuredFrame[3] ? samples[i].measuredFrame : expected(samples[i], samples[i].originalSky);
        at(width + i, 0) = samples[i].originalSky;
        at(width + i, 2*height) = samples[i].cell;
        at(width + i, 2*height)[3] = samples[i].worldOpacity;
    }
    auto upload = [&] { context->UpdateSubresource(snapshot.Get(), 0, nullptr, pixels.data(), 2*width*sizeof(Pixel), 0); };
    auto draw = [&](ID3D11PixelShader* shader, ID3D11RenderTargetView* target) {
        context->OMSetRenderTargets(1, &target, nullptr);
        context->PSSetShader(shader, nullptr, 0);
        context->Draw(3, 0);
        context->OMSetRenderTargets(0, nullptr, nullptr);
    };
    D3D11_VIEWPORT viewport{0, 0, static_cast<float>(width), static_cast<float>(height), 0, 1};
    context->RSSetViewports(1, &viewport);
    context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    context->VSSetShader(vertex.Get(), nullptr, 0);
    context->PSSetConstantBuffers(0, 1, buffer.GetAddressOf());
    context->PSSetSamplers(0, 1, sampler.GetAddressOf());
    context->PSSetShaderResources(0, 1, source.GetAddressOf());
    upload();
    draw(separate.Get(), worldTarget.Get());
    for (UINT i = 0; i < width; ++i) at(width + i, 0) = samples[i].newSky;
    upload();
    context->PSSetShaderResources(4, 1, world.GetAddressOf());
    draw(display.Get(), displayTarget.Get());

    int failures = 0;
    auto read = [&](UINT row = 0) {
        context->CopyResource(readback.Get(), output.Get());
        D3D11_MAPPED_SUBRESOURCE mapped{};
        check(context->Map(readback.Get(), 0, D3D11_MAP_READ, 0, &mapped), "read final pixels");
        return reinterpret_cast<const Pixel*>(static_cast<const unsigned char*>(mapped.pData) + row*mapped.RowPitch);
    };
    auto compare = [&](const char* name, const Pixel& actual, const Pixel& reference) {
        int error = 0;
        for (int c = 0; c < 3; ++c) error = std::max(error, std::abs(int(actual[c]) - reference[c]));
        std::printf("%s: max RGB error %d\n", name, error);
        // Both shaders write an 8-bit target, so allow one rounding step in each pass.
        if (error > 2) ++failures;
    };
    auto actual = read();
    for (UINT i = 0; i < width; ++i)
        compare(samples[i].name, actual[i], expected(samples[i], samples[i].newSky));
    context->Unmap(readback.Get(), 0);

    constants[11] = 1;
    context->UpdateSubresource(buffer.Get(), 0, nullptr, constants.data(), 0, 0);
    draw(display.Get(), displayTarget.Get());
    actual = read();
    for (UINT i = 0; i < width; ++i)
        if (actual[i] != at(i, 0)) { std::fprintf(stderr, "stationary overlay differs at pixel %u\n", i); ++failures; }
    context->Unmap(readback.Get(), 0);
    constants[11] = 0;

    // At a fractional guard coordinate the first texel is open sky, the next an
    // opaque building. With the planet gone their average is the two cell colours.
    constexpr UINT guardWidth = width / 2, guardHeight = height / 2;
    ComPtr<ID3D11Texture2D> guard;
    ComPtr<ID3D11ShaderResourceView> guardView;
    ComPtr<ID3D11RenderTargetView> guardTarget;
    foreground->GetDesc(&desc);
    desc.Width = guardWidth;
    desc.Height = guardHeight;
    check(device->CreateTexture2D(&desc, nullptr, &guard), "create guard");
    check(device->CreateShaderResourceView(guard.Get(), nullptr, &guardView), "view guard");
    check(device->CreateRenderTargetView(guard.Get(), nullptr, &guardTarget), "target guard");
    const Sample* edge[2][2] = {{&samples[0], &samples[2]}, {&samples[3], &samples[6]}};
    for (UINT y = 0; y < 2; ++y)
        for (UINT x = 0; x < 2; ++x)
        {
            const auto& sample = *edge[y][x];
            at(width + x, height + y) = expected(sample, sample.originalSky);
            at(width + guardWidth + x, height + y) = sample.cell;
            at(width + guardWidth + x, height + y)[3] = sample.worldOpacity;
            at(width + x, height + guardHeight + y) = sample.originalSky;
        }
    at(width, 0) = {};
    upload();
    ID3D11ShaderResourceView* empty = nullptr;
    context->PSSetShaderResources(4, 1, &empty);
    D3D11_VIEWPORT guardViewport{0, 0, static_cast<float>(guardWidth), static_cast<float>(guardHeight), 0, 1};
    context->RSSetViewports(1, &guardViewport);
    draw(separateGuard.Get(), guardTarget.Get());
    context->PSSetShaderResources(7, 1, guardView.GetAddressOf());
    context->RSSetViewports(1, &viewport);
    constants[0] = -2;                          // outside the latest view
    constants[24] = constants[28] = -2;         // no detail history
    constants[36] = 1.f / guardWidth;           // halfway between texel centres
    constants[37] = .5f / guardHeight;          // first row centre
    auto verifyEdge = [&](const char* name, Pixel sky, float fx, float fy) {
        D3D11_BOX skyPixel{width, 0, 0, width + 1, 1, 1};
        context->UpdateSubresource(snapshot.Get(), 0, &skyPixel, sky.data(), sizeof(Pixel), 0);
        context->UpdateSubresource(buffer.Get(), 0, nullptr, constants.data(), 0, 0);
        draw(display.Get(), displayTarget.Get());
        Pixel reference{};
        for (int c = 0; c < 3; ++c)
        {
            float value = 0;
            for (int y = 0; y < 2; ++y)
                for (int x = 0; x < 2; ++x)
                    value += expected(*edge[y][x], sky)[c] * (x ? fx : 1-fx) * (y ? fy : 1-fy);
            reference[c] = static_cast<unsigned char>(std::lround(value));
        }
        compare(name, read()[0], reference);
        context->Unmap(readback.Get(), 0);
    };
    verifyEdge("guard at an open-sky/building edge", {}, .5f, 0);
    Pixel planet{90, 90, 90, 255};
    verifyEdge("orbital colour behind a filtered guard edge", planet, .5f, 0);
    constants[36] = constants[37] = 0;
    verifyEdge("outer guard corner under orbital material", planet, 0, 0);
    constants[36] = .75f / guardWidth;
    constants[37] = 1.25f / guardHeight;
    verifyEdge("two-dimensional guard interpolation over orbital material", planet, .25f, .75f);
    // Give the live and detail tests the same four separated texels at their top left.
    context->CopySubresourceRegion(foreground.Get(), 0, 0, 0, 0, guard.Get(), 0, nullptr);
    context->PSSetShaderResources(4, 1, world.GetAddressOf());
    constants[0] = .25f;
    constants[1] = .75f;
    verifyEdge("live view across an orbital material edge", planet, .25f, .75f);
    context->PSSetShaderResources(2, 1, world.GetAddressOf());
    constants[0] = -2;
    constants[24] = .75f / width;
    constants[25] = 1.25f / height;
    verifyEdge("detail view across an orbital material edge", planet, .25f, .75f);

    // History comes from the same incoming image. In space its two inputs occupy
    // the extra strip; underground the clean image uses the empty sky rectangle.
    auto history = pixelShader("separateHistory");
    constexpr UINT rows = height / 2;
    for (UINT y = 0; y < height; ++y)
        for (UINT x = 0; x < width; ++x)
        {
            at(width+x,y) = {static_cast<unsigned char>(x+31),static_cast<unsigned char>(y+52),73,255};
            if (y < rows)
                at(x,3*height+y) = at(width+x,3*height+y) =
                    {static_cast<unsigned char>(x+82),static_cast<unsigned char>(y+93),104,255};
        }
    upload();
    constants[3] = rows;
    for (bool sky : {false,true})
    {
        constants[19] = sky ? 6.f : 0.f;
        context->UpdateSubresource(buffer.Get(), 0, nullptr, constants.data(), 0, 0);
        draw(history.Get(), displayTarget.Get());
        for (UINT y = 0; y < height; ++y)
        {
            const Pixel* row = read(y);
            for (UINT x = 0; x < width; ++x)
                if (row[x] != at(sky ? x : width+x, (sky ? 3*height : 0) + y*rows/height))
                {
                    std::fprintf(stderr, "clean history differs at (%u,%u), sky %d\n", x, y, int(sky));
                    ++failures;
                }
            context->Unmap(readback.Get(), 0);
        }
    }
    // An offset hover rectangle covers only the translated pixels. Its previous
    // position still shows the stationary HUD.
    constexpr Pixel hudColour{17,44,70,255}, hoverColour{76,92,181,255};
    for (UINT x = 0; x < width; ++x)
    {
        at(x, height+1) = hudColour;
        at(width+x, height+1) = hoverColour;
    }
    upload();
    constants[11] = constants[18] = 1;
    constants[16] = 3;
    constants[32] = 1; constants[33] = 1;
    constants[34] = 4; constants[35] = 2;
    context->UpdateSubresource(buffer.Get(), 0, nullptr, constants.data(), 0, 0);
    draw(display.Get(), displayTarget.Get());
    actual = read(1);
    for (UINT x = 0; x < width; ++x)
        if (actual[x] != (x >= 4 && x < 7 ? hoverColour : hudColour)) ++failures;
    context->Unmap(readback.Get(), 0);

    // Pan far enough to expose all four limits with no live or historical photograph.
    // ONI's warning bounds can be absent while the last sky image is still available.
    constexpr Pixel black{0,0,0,255}, sky{48,80,112,255}, liveOverlay{0,255,0,255};
    pixels.fill({});
    for (UINT y = 0; y < height; ++y)
        for (UINT x = 0; x < width; ++x)
        {
            at(x,y) = liveOverlay;
            at(width+x,y) = sky;
        }
    upload();
    constants.fill(0);
    constants[4] = constants[8] = width;
    constants[5] = constants[9] = height;
    constants[0] = constants[24] = constants[28] = constants[36] = -2;
    constants[20] = -1.f/(width-2);
    constants[21] = 1.5f;
    constants[22] = 1.f/(width-2);
    constants[23] = -.5f;
    auto present = [&](int mode) {
        constants[19] = float(mode);
        context->UpdateSubresource(buffer.Get(), 0, nullptr, constants.data(), 0, 0);
        draw(display.Get(), displayTarget.Get());
    };
    for (int mode : {0,2,4,6})
    {
        present(mode);
        int mismatches = 0;
        for (UINT y = 0; y < height; ++y)
        {
            const Pixel* row = read(y);
            for (UINT x = 0; x < width; ++x)
            {
                bool openSky = mode && x > 0 && x < width-1 && y < height-1;
                if (row[x] != (openSky ? sky : black)) ++mismatches;
            }
            context->Unmap(readback.Get(), 0);
        }
        std::printf("unphotographed world limits, sky mode %d: %d mismatched pixels\n", mode, mismatches);
        failures += mismatches;
    }

    // Measured colours take precedence over the empty-space fallback, even at an edge.
    auto fillPhotograph = [&](float red, float opacity) {
        ID3D11ShaderResourceView* unbound[7]{};
        context->PSSetShaderResources(1, 7, unbound);
        const float rgba[] = {red,0,0,opacity};
        context->ClearRenderTargetView(worldTarget.Get(), rgba);
        for (UINT slot : {1U,2U,4U}) context->PSSetShaderResources(slot, 1, world.GetAddressOf());
    };
    auto checkCentre = [&](const char* name, UINT y, Pixel reference) {
        compare(name, read(y)[width/2], reference);
        context->Unmap(readback.Get(), 0);
    };
    constexpr Pixel photographed{255,0,0,255};
    fillPhotograph(1, 1);
    present(7);
    checkCentre("colony photograph inside world", 1, photographed);
    checkCentre("space above colony photograph", 0, sky);
    checkCentre("empty area below colony photograph", height-1, black);
    constants[24] = constants[25] = .5f;
    present(7);
    checkCentre("detail photograph at lower edge", height-1, photographed);
    constants[24] = -2;
    constants[0] = constants[1] = .5f;
    present(7);
    checkCentre("live photograph at lower edge", height-1, photographed);
    constants[11] = 1;
    present(7);
    checkCentre("stationary game overlay at lower edge", height-1, liveOverlay);

    // Both ordinary sky transmission and filtered orbital material can expose the
    // backdrop through a photograph. Its foreground remains visible outside the map.
    constants[11] = 0;
    fillPhotograph(0, 0);
    present(2);
    checkCentre("open photograph above world", 0, sky);
    checkCentre("open photograph below world", height-1, black);
    fillPhotograph(.25f, .5f);
    present(6);
    checkCentre("translucent photograph above world", 0, {56,40,56,255});
    checkCentre("translucent photograph below world", height-1, {64,0,0,255});

    // Measure against the real photographed sky, then move brighter stars behind
    // a closed surface, a partially transmissive edge and open space.
    constexpr Pixel white{245,245,245,255}, oldSky{45,75,105,0}, newSky{175,125,55,0};
    constexpr Sample plain[] = {
        {"opaque pool over rock", {31,80,102}, oldSky, newSky, 0},
        {"transparent pane against space", {10,28,40}, oldSky, newSky, .5f},
        {"unobstructed stars", {}, oldSky, newSky, 1},
        {"dark UI in front of stars", {}, oldSky, newSky, 0},
    };
    Pixel marker = white;
    marker[3] = 0; // the expected() helper treats this as ordinary sky light
    pixels.fill({});
    for (UINT i = 0; i < ARRAYSIZE(plain); ++i)
    {
        at(i,0) = expected(plain[i], oldSky);
        at(width+i,0) = oldSky;
        at(width+i,2*height) = expected(plain[i], marker);
    }
    // A red-only change in the reference cannot reveal stars in a dark blue surface.
    constexpr Pixel liquid{0,40,70,255};
    at(4,0) = liquid;
    at(width+4,0) = oldSky;
    at(width+4,2*height) = {180,40,70,255};
    std::array<Pixel,2> keys = {black,white};
    D3D11_TEXTURE2D_DESC keysDesc{};
    keysDesc.Width = 2; keysDesc.Height = keysDesc.MipLevels = keysDesc.ArraySize = keysDesc.SampleDesc.Count = 1;
    keysDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM; keysDesc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    D3D11_SUBRESOURCE_DATA keyData{keys.data(),sizeof(keys),0};
    ComPtr<ID3D11Texture2D> keyTexture;
    ComPtr<ID3D11ShaderResourceView> keyView;
    check(device->CreateTexture2D(&keysDesc,&keyData,&keyTexture), "reference colours");
    check(device->CreateShaderResourceView(keyTexture.Get(),nullptr,&keyView), "reference view");
    context->PSSetShaderResources(5,1,keyView.GetAddressOf());
    ID3D11ShaderResourceView* clearInputs[4]{};
    context->PSSetShaderResources(1,4,clearInputs);
    constants = {0,0,1,1,width,height,0,0,width,height,0,0};
    constants[19] = 2;
    context->UpdateSubresource(buffer.Get(),0,nullptr,constants.data(),0,0);
    upload();
    draw(separate.Get(),worldTarget.Get());
    for (UINT i = 0; i <= 4; ++i) at(width+i,0) = newSky;
    upload();
    context->PSSetShaderResources(4,1,world.GetAddressOf());
    draw(display.Get(),displayTarget.Get());
    actual = read();
    for (UINT i = 0; i < ARRAYSIZE(plain); ++i)
        compare(plain[i].name,actual[i],expected(plain[i],newSky));
    compare("unmatched coloured effect",actual[4],liquid);
    context->Unmap(readback.Get(),0);
    // The full-colony photograph used (81,81,94) as its white point in this
    // scene. The live white reference was (255,255,255). Use the actual
    // calibration pass, then pan a bright star out of the measured pixel.
    auto calibration = pixelShader("calibrate");
    constexpr Pixel star{188,180,228,255}, night{21,24,43,255};
    for (int measuredWhite : {255,206,0})
    {
        const auto level = static_cast<unsigned char>(measuredWhite);
        const Pixel whiteReference{level,level,level,255};
        pixels.fill({});
        for (UINT y = 0; y < height; ++y)
            for (UINT x = 0; x < width; ++x)
            {
                at(x,y) = at(width+x,y) = (x || y) ? night : star;
                at(width+x,2*height+y) = measuredWhite ? whiteReference : at(x,y);
            }
        upload();
        constants[4] = constants[5] = 81.f/255;
        constants[6] = 94.f/255;
        context->UpdateSubresource(buffer.Get(),0,nullptr,constants.data(),0,0);
        context->PSSetShaderResources(5,1,&empty);
        draw(calibration.Get(),displayTarget.Get());
        D3D11_BOX keyBox{0,0,0,2,1,1};
        context->CopySubresourceRegion(keyTexture.Get(),0,0,0,0,output.Get(),0,&keyBox);
        context->PSSetShaderResources(5,1,keyView.GetAddressOf());
        if (!measuredWhite) at(width,2*height) = {255,255,255,255};
        upload();
        context->PSSetShaderResources(4,1,&empty);
        draw(separate.Get(),worldTarget.Get());
        at(width,0) = night;
        upload();
        context->PSSetShaderResources(4,1,world.GetAddressOf());
        draw(display.Get(),displayTarget.Get());
        compare(measuredWhite ? "bright star leaves the ordinary view" :
            "live white fallback when calibration samples are covered",read()[0],night);
        context->Unmap(readback.Get(),0);
    }
    return failures != 0;
}
