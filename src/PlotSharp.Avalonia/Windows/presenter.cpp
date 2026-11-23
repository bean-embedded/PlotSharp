#include <windows.h>
#include <dxgi1_3.h>
#include <d3d11.h>
#include <wrl/client.h>
#include <memory>
using Microsoft::WRL::ComPtr;
#define API extern "C" __declspec(dllexport)
#define CHECK(call) do { HRESULT hr = (call); if (FAILED(hr)) return hr; } while (false)

// COM 对象在绘图所在的 UI 线程使用。托管端只把可等待句柄交给线程池。
struct Presenter {
    ComPtr<ID3D11Device> device;
    ComPtr<IDXGISwapChain2> chain;
    ComPtr<ID3D11Texture2D> back;
};
API HRESULT plot_open(HWND window, UINT width, UINT height, Presenter** output,
                      ID3D11Device** device, ID3D11Texture2D** texture, HANDLE* slot) {
    std::unique_ptr<Presenter> p(new (std::nothrow) Presenter());
    if (!p) return E_OUTOFMEMORY;
    CHECK(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
        nullptr, 0, D3D11_SDK_VERSION, &p->device, nullptr, nullptr));
    ComPtr<IDXGIDevice> dxgi; ComPtr<IDXGIAdapter> adapter; ComPtr<IDXGIFactory2> factory;
    CHECK(p->device.As(&dxgi)); CHECK(dxgi->GetAdapter(&adapter)); CHECK(adapter->GetParent(IID_PPV_ARGS(&factory)));
    DXGI_SWAP_CHAIN_DESC1 desc{};
    desc.Width=width; desc.Height=height; desc.Format=DXGI_FORMAT_B8G8R8A8_UNORM; desc.SampleDesc.Count=1;
    desc.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT; desc.BufferCount=2; desc.SwapEffect=DXGI_SWAP_EFFECT_FLIP_DISCARD;
    desc.Flags=DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT;
    ComPtr<IDXGISwapChain1> chain;
    CHECK(factory->CreateSwapChainForHwnd(p->device.Get(), window, &desc, nullptr, nullptr, &chain));
    CHECK(factory->MakeWindowAssociation(window, DXGI_MWA_NO_ALT_ENTER));
    CHECK(chain.As(&p->chain)); CHECK(p->chain->SetMaximumFrameLatency(1));
    CHECK(p->chain->GetBuffer(0, IID_PPV_ARGS(&p->back)));
    *slot=p->chain->GetFrameLatencyWaitableObject();
    if (!*slot) return E_FAIL;
    *device=p->device.Get(); *texture=p->back.Get(); *output=p.release();
    return S_OK;
}
API HRESULT plot_submit(Presenter* p) { return p->chain->Present(1, 0); }
API void plot_close(Presenter* p) { delete p; }

// 让 Windows 继续命中同线程下方的 Avalonia 窗口。禁用 HWND 会直接丢掉部分鼠标消息。
#include <commctrl.h>
static LRESULT CALLBACK transparent_input(HWND hwnd, UINT msg, WPARAM w, LPARAM l, UINT_PTR id, DWORD_PTR) {
    if (msg == WM_NCHITTEST) return HTTRANSPARENT;
    if (msg == WM_NCDESTROY) RemoveWindowSubclass(hwnd, transparent_input, id);
    return DefSubclassProc(hwnd, msg, w, l);
}
API BOOL plot_pass_input(HWND child, HWND holder, HWND root) {
    // NativeControlHost 还为每个子窗口创建一个独立容器，两个 HWND 都必须透明。
    if (!holder || holder == root || GetParent(child) != holder) return FALSE;
    return SetWindowSubclass(holder, transparent_input, 1, 0) && SetWindowSubclass(child, transparent_input, 1, 0);
}
