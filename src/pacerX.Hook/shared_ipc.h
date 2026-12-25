// C:\Users\yusuf\.gemini\antigravity\scratch\pacerX\src\pacerX.Hook\shared_ipc.h
#pragma once

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define PACERX_IPC_MAGIC   0x50435258u /* 'PCRX' */
#define PACERX_IPC_VERSION 1u
#define PACERX_RING_CAP    256u

/* Hooked API bitmask */
#define PACERX_API_NONE    0u
#define PACERX_API_DXGI    (1u << 0) /* D3D10 / D3D11 / D3D12 via IDXGISwapChain */
#define PACERX_API_D3D9    (1u << 1) /* IDirect3DDevice9 / 9Ex / SwapChain9 */
#define PACERX_API_OPENGL  (1u << 2) /* wglSwapBuffers / Gdi32 SwapBuffers */
#define PACERX_API_VULKAN  (1u << 3) /* vkQueuePresentKHR */

/* Pacing modes */
#define PACERX_MODE_HYBRID     0 /* High-res WaitableTimer + QPC spin-wait */
#define PACERX_MODE_PURE_SPIN  1 /* 100% QPC spin-wait for lowest variance */
#define PACERX_MODE_COARSE     2 /* Sleep(1) + QPC spin-wait for lower CPU */

#pragma pack(push, 8)
typedef struct PacerXSharedState {
    uint32_t magic;
    uint32_t version;
    uint32_t pid;
    uint32_t is64Bit;

    /* Live controls (written by pacerX.exe, read by injected hook DLL) */
    volatile int32_t enabled;
    volatile int32_t unloadRequested;
    volatile int32_t pacingMode;
    volatile int32_t spinLeadUs;
    volatile double  targetFps;

    /* Live telemetry (written by injected hook DLL, read by pacerX.exe) */
    volatile uint64_t frameCount;
    volatile uint32_t hookedApisMask;
    volatile uint32_t activeApi;
    volatile uint32_t lastSwapInterval;
    volatile uint32_t reserved0;

    volatile double lastFrametimeUs;
    volatile double lastRenderTimeUs;
    volatile double lastWaitTimeUs;
    volatile double avgFrametimeUs;
    volatile double jitterStdDevUs;

    volatile uint32_t ringWriteIndex;
    uint32_t          ringCapacity;
    float             frametimeRingMs[PACERX_RING_CAP];
    float             renderTimeRingMs[PACERX_RING_CAP];

    char hookLog[512];
} PacerXSharedState;
#pragma pack(pop)

#ifdef __cplusplus
}
#endif
