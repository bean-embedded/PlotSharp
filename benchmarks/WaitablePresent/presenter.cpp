// A fixed-size, decorated desktop window. Only the render thread touches D3D11 or the swap chain.
#include <windows.h>
#include <dxgi1_3.h>
#include <d3d11.h>
#include <wrl/client.h>
#include <memory>
using Microsoft::WRL::ComPtr;
#define API extern "C" __declspec(dllexport)

using PointerSink = void (CALLBACK*)(int, int, int);
static constexpr UINT trial_move = WM_APP + 7;

static LRESULT CALLBACK window_proc(HWND hwnd, UINT msg, WPARAM w, LPARAM l) {
    auto sink = reinterpret_cast<PointerSink>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
    if (sink && (msg == WM_MOUSEMOVE || msg == trial_move)) {
        if (msg == WM_MOUSEMOVE) {
            TRACKMOUSEEVENT tracking{sizeof(TRACKMOUSEEVENT), TME_LEAVE, hwnd, 0};
            TrackMouseEvent(&tracking);
        }
        sink(static_cast<short>(LOWORD(l)), static_cast<short>(HIWORD(l)), msg == trial_move);
        return 1;
    }
    if (sink && msg == WM_MOUSELEAVE) { sink(-1, -1, false); return 0; }
    if (msg == WM_DESTROY && !(GetWindowLongPtrW(hwnd, GWL_STYLE) & WS_CHILD)) { PostQuitMessage(0); return 0; }
    return DefWindowProcW(hwnd, msg, w, l);
}
static bool register_class() {
    WNDCLASSW wc{};
    wc.hInstance = GetModuleHandleW(nullptr); wc.lpfnWndProc = window_proc;
    wc.hCursor = LoadCursor(nullptr, IDC_ARROW); wc.lpszClassName = L"PlotSharpWaitableTrial";
    return RegisterClassW(&wc) || GetLastError() == ERROR_CLASS_ALREADY_EXISTS;
}
API HWND child_open(HWND parent) {
    if (!register_class()) return nullptr;
    return CreateWindowExW(0, L"PlotSharpWaitableTrial", nullptr, WS_CHILD | WS_VISIBLE,
        0, 0, 1, 1, parent, nullptr, GetModuleHandleW(nullptr), nullptr);
}
API void child_close(HWND child) { DestroyWindow(child); }
API int child_geometry(HWND child, POINT* origin, int* width, int* height) {
    RECT bounds{}; *origin = {};
    if (!GetClientRect(child, &bounds) || !ClientToScreen(child, origin)) return 0;
    *width = bounds.right; *height = bounds.bottom;
    return 1;
}
API HWND window_open(int width, int height, POINT* client_origin) {
    SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    if (!register_class()) return nullptr;
    const DWORD style = WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX;
    RECT r{0, 0, width, height}, work{};
    if (!AdjustWindowRectExForDpi(&r, style, FALSE, WS_EX_TOPMOST, GetDpiForSystem()) ||
        !SystemParametersInfoW(SPI_GETWORKAREA, 0, &work, 0)) return nullptr;
    int w = r.right-r.left, h = r.bottom-r.top;
    HWND hwnd = CreateWindowExW(WS_EX_TOPMOST, L"PlotSharpWaitableTrial", L"PlotSharp - windowed frame latency trial", style,
        (work.left+work.right-w)/2, (work.top+work.bottom-h)/2, w, h, nullptr, nullptr, GetModuleHandleW(nullptr), nullptr);
    if (hwnd) {
        ShowWindow(hwnd, SW_SHOWNORMAL);
        *client_origin = {}; ClientToScreen(hwnd, client_origin);
        RECT actual{};
        if (!GetClientRect(hwnd, &actual) || actual.right != width || actual.bottom != height) {
            DestroyWindow(hwnd); return nullptr;
        }
    }
    return hwnd;
}
API void window_set_pointer(HWND hwnd, PointerSink sink) {
    SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(sink));
}
API int window_sweep(HWND hwnd, int x, int y) {
    DWORD_PTR result = 0;
    return SendMessageTimeoutW(hwnd, trial_move, 0, MAKELPARAM(x, y), SMTO_ABORTIFHUNG | SMTO_BLOCK, 500, &result) && result == 1;
}
API void pump_messages() {
    MSG message{};
    while (GetMessageW(&message, nullptr, 0, 0)>0) { TranslateMessage(&message); DispatchMessageW(&message); }
}
API void window_close(HWND hwnd) { PostMessageW(hwnd, WM_CLOSE, 0, 0); }

struct Presenter {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<IDXGISwapChain2> chain;
    ComPtr<ID3D11Texture2D> back, columns;
    HANDLE slot = nullptr;
    ~Presenter() { if (slot) CloseHandle(slot); }
};
#define CHECK(call) do { HRESULT hr = (call); if (FAILED(hr)) return hr; } while (false)
API HRESULT presenter_open(HWND hwnd, int width, int height, int maxLatency, int columnTrial, Presenter** output) {
    auto p = std::make_unique<Presenter>();
    CHECK(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
        nullptr, 0, D3D11_SDK_VERSION, &p->device, nullptr, &p->context));
    ComPtr<IDXGIDevice> dxgi; ComPtr<IDXGIAdapter> adapter; ComPtr<IDXGIFactory2> factory;
    CHECK(p->device.As(&dxgi)); CHECK(dxgi->GetAdapter(&adapter)); CHECK(adapter->GetParent(IID_PPV_ARGS(&factory)));
    DXGI_SWAP_CHAIN_DESC1 desc{};
    desc.Width=width; desc.Height=height; desc.Format=DXGI_FORMAT_B8G8R8A8_UNORM; desc.SampleDesc.Count=1;
    desc.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT; desc.BufferCount=2; desc.SwapEffect=columnTrial ? DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL : DXGI_SWAP_EFFECT_FLIP_DISCARD;
    desc.Flags=DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT;
    ComPtr<IDXGISwapChain1> chain;
    CHECK(factory->CreateSwapChainForHwnd(p->device.Get(), hwnd, &desc, nullptr, nullptr, &chain));
    CHECK(factory->MakeWindowAssociation(hwnd, DXGI_MWA_NO_ALT_ENTER));
    CHECK(chain.As(&p->chain)); CHECK(p->chain->SetMaximumFrameLatency(maxLatency));
    p->slot=p->chain->GetFrameLatencyWaitableObject();
    if (!p->slot) return E_FAIL;
    CHECK(p->chain->GetBuffer(0, IID_PPV_ARGS(&p->back)));
    if (columnTrial) {
        D3D11_TEXTURE2D_DESC cache{};
        p->back->GetDesc(&cache);
        cache.BindFlags = 0; cache.MiscFlags = 0;
        CHECK(p->device->CreateTexture2D(&cache, nullptr, &p->columns));
    }
    *output=p.release(); return S_OK;
}
API HRESULT wait_slot(Presenter* p) {
    DWORD result=WaitForSingleObject(p->slot, 2000);
    return result == WAIT_OBJECT_0 ? S_OK : HRESULT_FROM_WIN32(result == WAIT_TIMEOUT ? ERROR_TIMEOUT : GetLastError());
}
API void upload_pixels(Presenter* p, const void* pixels, int pitch) {
    p->context->UpdateSubresource(p->back.Get(), 0, nullptr, pixels, pitch, 0);
}
API HRESULT submit(Presenter* p, int interval) { return p->chain->Present(interval, 0); }
API void presenter_close(Presenter* p) { delete p; }

API ID3D11Device* gpu_device(Presenter* p) { return p->device.Get(); }
API ID3D11Texture2D* gpu_backbuffer(Presenter* p) { return p->back.Get(); }

// 两组更新同一张环形纹理。A 把整个视口复制到后缓冲，B 只复制会标脏的右端。
// 每段的源和目标都不跨环尾；两段拼接由调用方处理。
API void upload_columns(Presenter* p, int slot, int count, int height, const UINT* pixels, int pitch, int offset) {
    D3D11_BOX box{UINT(slot), 0, 0, UINT(slot + count), UINT(height), 1};
    p->context->UpdateSubresource(p->columns.Get(), 0, &box, pixels + offset, pitch, 0);
}
API void copy_columns(Presenter* p, int slot, int count, int height, int x) {
    D3D11_BOX box{UINT(slot), 0, 0, UINT(slot + count), UINT(height), 1};
    p->context->CopySubresourceRegion(p->back.Get(), 0, x, 0, 0, p->columns.Get(), 0, &box);
}
API HRESULT submit_columns(Presenter* p, int interval, int width, int height, int shift, int dirtyColumns) {
    RECT dirty{width - dirtyColumns, 0, width, height};
    // DXGI 要求上一帧内容移动后的目标矩形。负偏移表示向左滚动。
    RECT destination{0, 0, dirty.left, height};
    POINT offset{-shift, 0};
    DXGI_PRESENT_PARAMETERS params{};
    if (dirtyColumns < width) {
        params.DirtyRectsCount = 1; params.pDirtyRects = &dirty;
        if (shift > 0) { params.pScrollRect = &destination; params.pScrollOffset = &offset; }
    }
    return p->chain->Present1(interval, 0, &params);
}
