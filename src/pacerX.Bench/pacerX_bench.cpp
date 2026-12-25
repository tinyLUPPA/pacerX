// C:\Users\yusuf\.gemini\antigravity\scratch\pacerX\src\pacerX.Bench\pacerX_bench.cpp
// Lightweight D3D11 rotating-wave benchmark window for testing pacerX presentation-edge pacing.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <d3d11.h>
#include <dxgi.h>
#include <math.h>
#include <stdio.h>

#ifdef _MSC_VER
#pragma comment(lib, "d3d11.lib")
#pragma comment(lib, "dxgi.lib")
#endif

static ID3D11Device* g_device = nullptr;
static ID3D11DeviceContext* g_ctx = nullptr;
static IDXGISwapChain* g_swap = nullptr;
static ID3D11RenderTargetView* g_rtv = nullptr;
static bool g_running = true;
static bool g_simulateJitter = true;

static void CleanupD3D() {
    if (g_rtv) { g_rtv->Release(); g_rtv = nullptr; }
    if (g_swap) { g_swap->Release(); g_swap = nullptr; }
    if (g_ctx) { g_ctx->Release(); g_ctx = nullptr; }
    if (g_device) { g_device->Release(); g_device = nullptr; }
}

static bool InitD3D(HWND hwnd, UINT w, UINT h) {
    DXGI_SWAP_CHAIN_DESC sd{};
    sd.BufferCount = 2;
    sd.BufferDesc.Width = w;
    sd.BufferDesc.Height = h;
    sd.BufferDesc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
    sd.BufferDesc.RefreshRate.Numerator = 0;
    sd.BufferDesc.RefreshRate.Denominator = 1;
    sd.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    sd.OutputWindow = hwnd;
    sd.SampleDesc.Count = 1;
    sd.Windowed = TRUE;
    sd.SwapEffect = DXGI_SWAP_EFFECT_DISCARD;

    const D3D_FEATURE_LEVEL fl = D3D_FEATURE_LEVEL_11_0;
    HRESULT hr = D3D11CreateDeviceAndSwapChain(
        nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, 0,
        &fl, 1, D3D11_SDK_VERSION, &sd, &g_swap, &g_device, nullptr, &g_ctx);
    if (FAILED(hr)) {
        hr = D3D11CreateDeviceAndSwapChain(
            nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0,
            &fl, 1, D3D11_SDK_VERSION, &sd, &g_swap, &g_device, nullptr, &g_ctx);
    }
    if (FAILED(hr) || !g_swap) return false;

    ID3D11Texture2D* backBuf = nullptr;
    if (SUCCEEDED(g_swap->GetBuffer(0, __uuidof(ID3D11Texture2D), reinterpret_cast<void**>(&backBuf))) && backBuf) {
        g_device->CreateRenderTargetView(backBuf, nullptr, &g_rtv);
        backBuf->Release();
    }
    return g_rtv != nullptr;
}

static LRESULT CALLBACK WndProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
    if (msg == WM_DESTROY || msg == WM_CLOSE) {
        g_running = false;
        PostQuitMessage(0);
        return 0;
    }
    if (msg == WM_KEYDOWN && wp == 'J') {
        g_simulateJitter = !g_simulateJitter;
        return 0;
    }
    if (msg == WM_SIZE && g_swap && g_rtv) {
        UINT w = LOWORD(lp);
        UINT h = HIWORD(lp);
        if (w > 0 && h > 0) {
            g_ctx->OMSetRenderTargets(0, nullptr, nullptr);
            g_rtv->Release();
            g_rtv = nullptr;
            g_swap->ResizeBuffers(0, w, h, DXGI_FORMAT_UNKNOWN, 0);
            ID3D11Texture2D* backBuf = nullptr;
            if (SUCCEEDED(g_swap->GetBuffer(0, __uuidof(ID3D11Texture2D), reinterpret_cast<void**>(&backBuf))) && backBuf) {
                g_device->CreateRenderTargetView(backBuf, nullptr, &g_rtv);
                backBuf->Release();
            }
        }
    }
    return DefWindowProcW(hwnd, msg, wp, lp);
}

int WINAPI WinMain(HINSTANCE hInst, HINSTANCE, LPSTR, int nCmdShow) {
    WNDCLASSEXW wc{};
    wc.cbSize = sizeof(wc);
    wc.style = CS_HREDRAW | CS_VREDRAW;
    wc.lpfnWndProc = WndProc;
    wc.hInstance = hInst;
    wc.hCursor = LoadCursor(nullptr, IDC_ARROW);
    wc.lpszClassName = L"pacerX_Bench_Class";
    RegisterClassExW(&wc);

    HWND hwnd = CreateWindowExW(
        0, wc.lpszClassName, L"pacerX Bench — D3D11 Live Target (Press J to toggle synthetic CPU load)",
        WS_OVERLAPPEDWINDOW, CW_USEDEFAULT, CW_USEDEFAULT, 760, 440,
        nullptr, nullptr, hInst, nullptr);
    if (!hwnd) return 1;

    if (!InitD3D(hwnd, 760, 440)) {
        MessageBoxW(hwnd, L"Failed to initialize D3D11 swapchain.", L"pacerX Bench", MB_ICONERROR);
        return 1;
    }

    ShowWindow(hwnd, nCmdShow);
    UpdateWindow(hwnd);

    LARGE_INTEGER freq{}, lastTick{}, fpsTick{};
    QueryPerformanceFrequency(&freq);
    QueryPerformanceCounter(&lastTick);
    fpsTick = lastTick;

    double phase = 0.0;
    int frames = 0;
    MSG msg{};

    while (g_running) {
        while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
            if (msg.message == WM_QUIT) g_running = false;
        }
        if (!g_running) break;

        LARGE_INTEGER now{};
        QueryPerformanceCounter(&now);
        double dt = static_cast<double>(now.QuadPart - lastTick.QuadPart) / static_cast<double>(freq.QuadPart);
        lastTick = now;
        phase += dt * 2.4;

        /* Optional variable CPU frame load (0.4 ms .. 4.5 ms) so uncapped FPS fluctuates visibly */
        if (g_simulateJitter) {
            const double loadMs = 0.5 + 3.2 * (0.5 + 0.5 * sin(phase * 1.7));
            const int64_t waitEnd = now.QuadPart + static_cast<int64_t>((loadMs / 1000.0) * freq.QuadPart);
            LARGE_INTEGER cur{};
            do {
                QueryPerformanceCounter(&cur);
            } while (cur.QuadPart < waitEnd);
        }

        const float r = static_cast<float>(0.05 + 0.08 * (0.5 + 0.5 * sin(phase)));
        const float g = static_cast<float>(0.10 + 0.22 * (0.5 + 0.5 * sin(phase + 2.1)));
        const float b = static_cast<float>(0.18 + 0.30 * (0.5 + 0.5 * cos(phase * 0.8)));
        const float clearColor[4] = { r, g, b, 1.0f };

        if (g_rtv) {
            g_ctx->OMSetRenderTargets(1, &g_rtv, nullptr);
            g_ctx->ClearRenderTargetView(g_rtv, clearColor);
        }

        g_swap->Present(0, 0);

        ++frames;
        double fpsElapsed = static_cast<double>(now.QuadPart - fpsTick.QuadPart) / static_cast<double>(freq.QuadPart);
        if (fpsElapsed >= 0.5) {
            double curFps = frames / fpsElapsed;
            wchar_t title[160]{};
            _snwprintf_s(title, _TRUNCATE,
                         L"pacerX Bench — D3D11 Target | %.1f FPS (%.2f ms) | Synthetic Jitter: %s [J]",
                         curFps, 1000.0 / (curFps > 0.01 ? curFps : 1.0),
                         g_simulateJitter ? L"ON" : L"OFF");
            SetWindowTextW(hwnd, title);
            frames = 0;
            fpsTick = now;
        }
    }

    CleanupD3D();
    return 0;
}
