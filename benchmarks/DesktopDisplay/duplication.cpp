// Windows desktop duplication observer. Only two pixels are copied to CPU memory.
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <wrl/client.h>
#include <cmath>
#include <cstdio>
#include <fstream>
#include <stdexcept>
#include <string>
using Microsoft::WRL::ComPtr;

static void check(HRESULT hr, const char* op) {
    if (FAILED(hr)) { std::fprintf(stderr, "%s: 0x%08lx\n", op, hr); throw std::runtime_error(op); }
}
static long long now() { LARGE_INTEGER t; QueryPerformanceCounter(&t); return t.QuadPart; }

static int observe(int x, int y0, int y1, const std::string& dir, int seconds, bool calibrateOnly) {
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    ComPtr<IDXGIFactory1> factory;
    check(CreateDXGIFactory1(IID_PPV_ARGS(&factory)), "DXGI factory");
    ComPtr<IDXGIOutput1> output;
    ComPtr<IDXGIAdapter1> adapter;
    for (UINT i = 0; !output; ++i) {
        HRESULT hr = factory->EnumAdapters1(i, adapter.ReleaseAndGetAddressOf());
        if (hr == DXGI_ERROR_NOT_FOUND) throw std::runtime_error("Probe outside active outputs");
        check(hr, "EnumAdapters1");
        for (UINT j = 0; ; ++j) {
            ComPtr<IDXGIOutput> candidate;
            hr = adapter->EnumOutputs(j, &candidate);
            if (hr == DXGI_ERROR_NOT_FOUND) break;
            check(hr, "EnumOutputs");
            DXGI_OUTPUT_DESC desc{};
            check(candidate->GetDesc(&desc), "Output description");
            RECT r = desc.DesktopCoordinates;
            if (!desc.AttachedToDesktop || !PtInRect(&r, {x, y0}) || !PtInRect(&r, {x, y1})) continue;
            if (desc.Rotation != DXGI_MODE_ROTATION_IDENTITY) throw std::runtime_error("Rotated capture output");
            check(candidate.As(&output), "IDXGIOutput1");
            x -= r.left; y0 -= r.top; y1 -= r.top;
            break;
        }
    }
    ComPtr<ID3D11Device> dev;
    ComPtr<ID3D11DeviceContext> ctx;
    check(D3D11CreateDevice(adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
        nullptr, 0, D3D11_SDK_VERSION, &dev, nullptr, &ctx), "Capture device");
    ComPtr<IDXGIOutputDuplication> dup;
    check(output->DuplicateOutput(dev.Get(), &dup), "DuplicateOutput");
    D3D11_TEXTURE2D_DESC td{};
    td.Width = 2; td.Height = td.ArraySize = td.MipLevels = td.SampleDesc.Count = 1;
    td.Format = DXGI_FORMAT_B8G8R8A8_UNORM; td.Usage = D3D11_USAGE_STAGING; td.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ComPtr<ID3D11Texture2D> staging;
    check(dev->CreateTexture2D(&td, nullptr, &staging), "Readback texture");
    LARGE_INTEGER frequency; QueryPerformanceFrequency(&frequency);
    auto deadline = now() + seconds * frequency.QuadPart;
    std::ofstream csv(dir + "/desktop.csv"); csv << "qpc,id,desktopQpc,accumulated\n";
    bool calibrated = false;
    while (now() < deadline) {
        if (calibrated && GetFileAttributesA((dir + "/batches.json").c_str()) != INVALID_FILE_ATTRIBUTES) break;
        ComPtr<IDXGIResource> resource;
        DXGI_OUTDUPL_FRAME_INFO info{};
        HRESULT hr = dup->AcquireNextFrame(100, &info, &resource);
        if (hr == DXGI_ERROR_WAIT_TIMEOUT) continue;
        check(hr, "AcquireNextFrame");
        if (info.LastPresentTime.QuadPart) {
            ComPtr<ID3D11Texture2D> source;
            check(resource.As(&source), "Desktop texture");
            for (UINT i = 0; i < 2; ++i) {
                UINT yy = i ? y1 : y0, xx = x;
                D3D11_BOX box{xx, yy, 0, xx+1, yy+1, 1};
                ctx->CopySubresourceRegion(staging.Get(), 0, i, 0, 0, source.Get(), 0, &box);
            }
            D3D11_MAPPED_SUBRESOURCE mapped{};
            check(ctx->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &mapped), "Map readback");
            const BYTE* pixels = static_cast<const BYTE*>(mapped.pData);
            int id = 0;
            for (int c = 2; c >= 0; --c) {
                int value = pixels[c], digit = value / 16;
                if (std::abs(value - (8 + 16 * digit)) > 2 || std::abs(value + pixels[c+4] - 255) > 3) { id = -1; break; }
                id = id * 16 + digit;
            }
            ctx->Unmap(staging.Get(), 0);
            // 验收使用读取完成时间。桌面图像的源时间与累计刷新数另外保存作诊断。
            csv << now() << ',' << id << ',' << info.LastPresentTime.QuadPart << ',' << info.AccumulatedFrames << '\n';
            if (!calibrated && id == 0) { calibrated = true; std::ofstream(dir + "/observer.ready") << "calibrated\n"; }
        }
        check(dup->ReleaseFrame(), "ReleaseFrame");
        if (calibrateOnly && calibrated) break;
    }
    return calibrated ? 0 : 2;
}

int main(int argc, char** argv) {
    bool calibrateOnly = argc == 7 && std::string(argv[6]) == "--calibration-only";
    if (argc != 6 && !calibrateOnly) return 2;
    try { return observe(std::stoi(argv[1]), std::stoi(argv[2]), std::stoi(argv[3]), argv[4], std::stoi(argv[5]), calibrateOnly); }
    catch (const std::exception& e) { std::fprintf(stderr, "%s\n", e.what()); return 1; }
}
