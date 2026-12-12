// Upscaling alone (mode off): the picture without the analysis and the interpolation is, byte for byte, the one
// with them. Runs on WARP, Microsoft's software GPU: the graphics card is not used. No window, small sizes.
//   passthrough_test.exe <shader folder>      exit 0 = identical
// Build: cmake -DSBFG_TESTS=ON (target passthrough_test)
#include "FrameGenGpu.h"
#include <cmath>
#include <cstdio>
#include <vector>

using namespace sbfg;

static ComPtr<ID3D11Texture2D> Make(ID3D11Device* dev, UINT w, UINT h, const std::vector<uint32_t>& px) {
    D3D11_TEXTURE2D_DESC d{};
    d.Width = w; d.Height = h; d.MipLevels = 1; d.ArraySize = 1; d.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    d.SampleDesc.Count = 1; d.Usage = D3D11_USAGE_DEFAULT; d.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    D3D11_SUBRESOURCE_DATA init{px.data(), w * 4, 0};
    ComPtr<ID3D11Texture2D> t;
    Check(dev->CreateTexture2D(&d, &init, &t), "picture");
    return t;
}

// A moving pattern with a still box (a HUD), every value of a channel, and an alpha that is not 255.
static std::vector<uint32_t> Picture(UINT w, UINT h, int shift, uint32_t seed) {
    std::vector<uint32_t> px(size_t(w) * h);
    for (UINT y = 0; y < h; ++y)
        for (UINT x = 0; x < w; ++x) {
            const double u = double(x) + shift, v = double(y) + shift * 0.4;
            const int c = 128 + int(60 * std::sin(u / 9) + 50 * std::cos(v / 13) + 40 * std::sin((u + v) / 3));
            uint32_t g = uint32_t(c < 0 ? 0 : c > 255 ? 255 : c), r = (x * 7 + y * 13 + seed * 31) & 255, b = 255 - g;
            if (seed > 100) { g = (x * x + y * seed) & 255; r = (x ^ y) & 255; b = (seed * x) & 255; }   // another scene: a cut
            if (x > 10 && x < 60 && y > 10 && y < 30) r = g = b = 230;
            px[size_t(y) * w + x] = (uint32_t(x & 255) << 24) | (r << 16) | (g << 8) | b;
        }
    return px;
}

static std::vector<uint32_t> Read(ID3D11Device* dev, ID3D11DeviceContext* ctx, ID3D11Texture2D* tex) {
    D3D11_TEXTURE2D_DESC d{};
    tex->GetDesc(&d);
    const UINT w = d.Width, h = d.Height;
    d.Usage = D3D11_USAGE_STAGING; d.BindFlags = 0; d.CPUAccessFlags = D3D11_CPU_ACCESS_READ; d.MiscFlags = 0;
    ComPtr<ID3D11Texture2D> s;
    Check(dev->CreateTexture2D(&d, nullptr, &s), "staging");
    ctx->CopyResource(s.Get(), tex);
    D3D11_MAPPED_SUBRESOURCE m{};
    Check(ctx->Map(s.Get(), 0, D3D11_MAP_READ, 0, &m), "map");
    std::vector<uint32_t> out(size_t(w) * h);
    for (UINT y = 0; y < h; ++y) memcpy(&out[size_t(y) * w], static_cast<const char*>(m.pData) + size_t(y) * m.RowPitch, w * 4);
    ctx->Unmap(s.Get(), 0);
    return out;
}

static int Main(int argc, wchar_t** argv) {
    if (argc < 2) return 2;
    ComPtr<ID3D11Device> dev;
    ComPtr<ID3D11DeviceContext> ctx;
    Check(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0,
                            D3D11_SDK_VERSION, &dev, nullptr, &ctx), "warp device");
    ComPtr<ID3D11ShaderResourceView> cursor;
    {
        std::vector<uint16_t> px(16 * 16 * 4, 0x3800);   // 0.5 in half
        D3D11_TEXTURE2D_DESC d{};
        d.Width = 16; d.Height = 16; d.MipLevels = 1; d.ArraySize = 1; d.Format = DXGI_FORMAT_R16G16B16A16_FLOAT;
        d.SampleDesc.Count = 1; d.Usage = D3D11_USAGE_DEFAULT; d.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        D3D11_SUBRESOURCE_DATA init{px.data(), 16 * 8, 0};
        ComPtr<ID3D11Texture2D> t;
        Check(dev->CreateTexture2D(&d, &init, &t), "cursor");
        Check(dev->CreateShaderResourceView(t.Get(), nullptr, &cursor), "cursor view");
    }
    struct Size { UINT w, h, ow, oh; };
    int bad = 0;
    for (const Size z : {Size{301, 171, 481, 271}, Size{320, 180, 640, 360}, Size{256, 144, 256, 144}}) {
        FrameGenGpu full(dev.Get(), ctx.Get(), argv[1]), pass(dev.Get(), ctx.Get(), argv[1]);
        Settings s;
        s.upscale = true;
        full.Resize(z.w, z.h, z.ow, z.oh, s);
        pass.Resize(z.w, z.h, z.ow, z.oh, s);
        for (int i = 0; i < 5; ++i) {
            const auto pic = Make(dev.Get(), z.w + 8, z.h + 8, Picture(z.w + 8, z.h + 8, i * 5, i == 3 ? 177u : 1u));
            const D3D11_BOX box{3, 2, 0, 3 + z.w, 2 + z.h, 1};
            full.PushFrame(pic.Get(), box);
            pass.PushFrame(pic.Get(), box, false);
            if (i == 0) continue;
            for (FrameGenGpu* fg : {&full, &pass}) fg->SetCursor(i % 2 ? cursor.Get() : nullptr, 40, 30, 16, 16);
            const auto a = Read(dev.Get(), ctx.Get(), full.Generate(1.f)), b = Read(dev.Get(), ctx.Get(), pass.PassThrough());
            size_t diff = 0;
            for (size_t k = 0; k < a.size(); ++k) diff += a[k] != b[k];
            std::printf("%ux%u -> %ux%u frame %d: %zu of %zu pixels differ %s\n", z.w, z.h, z.ow, z.oh, i, diff, a.size(), diff ? "FAILED" : "ok");
            bad += diff != 0;
        }
        bad += pass.AnalyzeMs() != 0;
    }
    std::printf(bad ? "%d FAILED\n" : "all ok\n", bad);
    return bad ? 1 : 0;
}

int wmain(int argc, wchar_t** argv) {
    try { return Main(argc, argv); }
    catch (const HrError& e) { std::printf("failed: %s (0x%08lX)\n", e.what, static_cast<unsigned long>(e.hr)); return 3; }
}
