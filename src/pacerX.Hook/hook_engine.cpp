// C:\Users\yusuf\.gemini\antigravity\scratch\pacerX\src\pacerX.Hook\hook_engine.cpp
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdint.h>
#include <string.h>
#include <stdio.h>
#include "hook_engine.h"

namespace pacerx {

static PacerXSharedState* g_ipc = nullptr;
static PacerTimer* g_timer = nullptr;
static CRITICAL_SECTION g_hookCs{};
static bool g_hookCsInit = false;

/* Reentrancy guard so nested calls (e.g. Present1 -> Present or wglSwapBuffers -> SwapBuffers) pace once. */
static thread_local int g_tlsDepth = 0;

struct ScopedReentrancy {
    bool isOuter;
    ScopedReentrancy() {
        isOuter = (g_tlsDepth == 0);
        ++g_tlsDepth;
    }
    ~ScopedReentrancy() {
        --g_tlsDepth;
    }
};

static void AppendLog(const char* msg) {
    if (!g_ipc || !msg) return;
    size_t cur = strnlen(g_ipc->hookLog, sizeof(g_ipc->hookLog) - 1);
    size_t add = strlen(msg);
    if (cur + add + 2 < sizeof(g_ipc->hookLog)) {
        if (cur > 0) {
            g_ipc->hookLog[cur++] = ';';
            g_ipc->hookLog[cur++] = ' ';
        }
        memcpy(g_ipc->hookLog + cur, msg, add);
        g_ipc->hookLog[cur + add] = '\0';
    }
}

/* -------------------------------------------------------------------------- */
/* Compact x86/x64 Instruction Length Decoder + Inline Trampoline Engine       */
/* -------------------------------------------------------------------------- */

struct InsnInfo {
    uint8_t len;
    bool isRel32Branch;   /* E8/E9/0F 8x */
    bool isRel8Branch;    /* EB/70..7F/E0..E3 */
    bool isRipMem;        /* x64 ModRM mod==00 && rm==5 */
    uint8_t dispOffset;   /* offset of 32-bit disp/rel inside instruction */
    uint8_t opcodeByte;
};

static bool DecodeInstruction(const uint8_t* p, InsnInfo& out) {
    memset(&out, 0, sizeof(out));
    uint8_t idx = 0;
    bool has66 = false;
    bool has67 = false;
    bool rexW = false;

    /* Legacy prefixes */
    for (int i = 0; i < 4; ++i) {
        uint8_t b = p[idx];
        if (b == 0x66) { has66 = true; ++idx; }
        else if (b == 0x67) { has67 = true; ++idx; }
        else if (b == 0xF0 || b == 0xF2 || b == 0xF3 ||
                 b == 0x26 || b == 0x2E || b == 0x36 ||
                 b == 0x3E || b == 0x64 || b == 0x65) {
            ++idx;
        } else {
            break;
        }
    }

#if defined(_WIN64)
    if ((p[idx] & 0xF0) == 0x40) {
        rexW = (p[idx] & 0x08) != 0;
        ++idx;
    }
#endif

    uint8_t op = p[idx++];
    out.opcodeByte = op;
    bool twoByte = false;
    if (op == 0x0F) {
        twoByte = true;
        op = p[idx++];
        if (op == 0x38 || op == 0x3A) {
            uint8_t op3 = p[idx++];
            (void)op3;
            /* Parse ModRM + optional imm8 for 0F 3A */
            uint8_t modrm = p[idx++];
            uint8_t mod = (modrm >> 6) & 3;
            uint8_t rm = modrm & 7;
            if (mod != 3 && rm == 4) ++idx; /* SIB */
            if (mod == 1) idx += 1;
            else if (mod == 2) idx += 4;
            else if (mod == 0 && rm == 5) {
#if defined(_WIN64)
                out.isRipMem = true;
                out.dispOffset = idx;
#endif
                idx += 4;
            }
            if (op == 0x3A) {
                idx += 1;
            }
            out.len = idx;
            return true;
        }
    }

    auto parseModRm = [&](int immBytes) {
        uint8_t modrm = p[idx++];
        uint8_t mod = (modrm >> 6) & 3;
        uint8_t rm = modrm & 7;
        uint8_t sib = 0;
        if (mod != 3 && rm == 4) {
            sib = p[idx++];
        }
        if (mod == 1) {
            idx += 1;
        } else if (mod == 2) {
            idx += 4;
        } else if (mod == 0 && rm == 5) {
#if defined(_WIN64)
            out.isRipMem = true;
            out.dispOffset = idx;
#endif
            idx += 4;
        } else if (mod == 0 && rm == 4 && (sib & 7) == 5) {
            idx += 4;
        }
        idx += static_cast<uint8_t>(immBytes);
    };

    if (!twoByte) {
        /* 1-byte opcodes */
        if (op == 0x90 || (op >= 0x50 && op <= 0x5F) || op == 0xC3 || op == 0xCB ||
            op == 0xC9 || op == 0xCC || op == 0x9C || op == 0x9D ||
            (op >= 0x91 && op <= 0x99) || op == 0xF8 || op == 0xF9 || op == 0xFC || op == 0xFD) {
            out.len = idx;
            return true;
        }
        if (op == 0x40 && !
#if defined(_WIN64)
            true
#else
            false
#endif
        ) { /* x86 inc/dec */ }
#if !defined(_WIN64)
        if (op >= 0x40 && op <= 0x4F) {
            out.len = idx;
            return true;
        }
#endif
        if ((op >= 0xB0 && op <= 0xB7) || op == 0x6A || op == 0xCD) {
            idx += 1;
            out.len = idx;
            return true;
        }
        if (op >= 0xB8 && op <= 0xBF) {
            idx += rexW ? 8 : (has66 ? 2 : 4);
            out.len = idx;
            return true;
        }
        if (op == 0x68) {
            idx += has66 ? 2 : 4;
            out.len = idx;
            return true;
        }
        if (op == 0xE8 || op == 0xE9) {
            out.isRel32Branch = true;
            out.dispOffset = idx;
            idx += 4;
            out.len = idx;
            return true;
        }
        if (op == 0xEB || (op >= 0x70 && op <= 0x7F) || (op >= 0xE0 && op <= 0xE3)) {
            out.isRel8Branch = true;
            out.dispOffset = idx;
            idx += 1;
            out.len = idx;
            return true;
        }
        if (op == 0xC2 || op == 0xCA) {
            idx += 2;
            out.len = idx;
            return true;
        }
        if (op == 0xA0 || op == 0xA1 || op == 0xA2 || op == 0xA3) {
            idx += has67 ? 4 :
#if defined(_WIN64)
                   8
#else
                   4
#endif
            ;
            out.len = idx;
            return true;
        }
        if (op == 0x04 || op == 0x0C || op == 0x14 || op == 0x1C ||
            op == 0x24 || op == 0x2C || op == 0x34 || op == 0x3C || op == 0xA8) {
            idx += 1;
            out.len = idx;
            return true;
        }
        if (op == 0x05 || op == 0x0D || op == 0x15 || op == 0x1D ||
            op == 0x25 || op == 0x2D || op == 0x35 || op == 0x3D || op == 0xA9) {
            idx += has66 ? 2 : 4;
            out.len = idx;
            return true;
        }
        if (op == 0x80 || op == 0x82 || op == 0x83 || op == 0xC0 || op == 0xC1 || op == 0xC6 || op == 0x6B) {
            parseModRm(1);
            out.len = idx;
            return true;
        }
        if (op == 0x81 || op == 0xC7 || op == 0x69) {
            parseModRm(has66 ? 2 : 4);
            out.len = idx;
            return true;
        }
        if (op == 0xF6) {
            uint8_t reg = (p[idx] >> 3) & 7;
            parseModRm((reg == 0 || reg == 1) ? 1 : 0);
            out.len = idx;
            return true;
        }
        if (op == 0xF7) {
            uint8_t reg = (p[idx] >> 3) & 7;
            parseModRm((reg == 0 || reg == 1) ? (has66 ? 2 : 4) : 0);
            out.len = idx;
            return true;
        }
        /* Standard ModRM instructions without immediate */
        if ((op <= 0x3F && (op & 7) < 4) ||
            op == 0x63 || (op >= 0x84 && op <= 0x8F) ||
            op == 0xD0 || op == 0xD1 || op == 0xD2 || op == 0xD3 ||
            op == 0xFE || op == 0xFF) {
            parseModRm(0);
            out.len = idx;
            return true;
        }
        return false;
    } else {
        /* 2-byte 0F opcodes */
        if (op >= 0x80 && op <= 0x8F) {
            out.isRel32Branch = true;
            out.dispOffset = idx;
            idx += 4;
            out.len = idx;
            return true;
        }
        if (op == 0x1E || op == 0x1F || op == 0x18 || op == 0x10 || op == 0x11 ||
            op == 0x28 || op == 0x29 || op == 0x2E || op == 0x2F ||
            (op >= 0x40 && op <= 0x4F) || (op >= 0x90 && op <= 0x9F) ||
            op == 0xAF || op == 0xB6 || op == 0xB7 || op == 0xBE || op == 0xBF ||
            op == 0xA3 || op == 0xAB || op == 0xB3 || op == 0xBB || op == 0xBC || op == 0xBD) {
            parseModRm(0);
            out.len = idx;
            return true;
        }
        if (op == 0xBA || op == 0xA4 || op == 0xAC) {
            parseModRm(1);
            out.len = idx;
            return true;
        }
        if (op == 0x05 || op == 0x31 || op == 0xA2) {
            out.len = idx;
            return true;
        }
        return false;
    }
}

struct HookEntry {
    bool active;
    void* target;
    void* detour;
    void* trampoline;
    uint8_t origBytes[32];
    uint8_t patchLen;
    char name[48];
};

static HookEntry g_hooks[16]{};
static int g_hookCount = 0;

static uint8_t* AllocExecutableNear(void* target, size_t size) {
#if defined(_WIN64)
    const uintptr_t addr = reinterpret_cast<uintptr_t>(target);
    SYSTEM_INFO si{};
    GetSystemInfo(&si);
    const uintptr_t gran = si.dwAllocationGranularity ? si.dwAllocationGranularity : 0x10000;
    const uintptr_t minAddr = (addr > 0x70000000ULL) ? (addr - 0x70000000ULL) : reinterpret_cast<uintptr_t>(si.lpMinimumApplicationAddress);
    const uintptr_t maxAddr = addr + 0x70000000ULL;

    /* Search outward around target within +/- 1.75GB so 5-byte E9 rel32 always reaches. */
    for (uintptr_t offset = gran; offset < 0x70000000ULL; offset += gran) {
        if (addr + offset < maxAddr) {
            void* p = VirtualAlloc(reinterpret_cast<void*>((addr + offset) & ~(gran - 1)), size, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE);
            if (p) return static_cast<uint8_t*>(p);
        }
        if (addr > offset && (addr - offset) > minAddr) {
            void* p = VirtualAlloc(reinterpret_cast<void*>((addr - offset) & ~(gran - 1)), size, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE);
            if (p) return static_cast<uint8_t*>(p);
        }
    }
#endif
    (void)target;
    return static_cast<uint8_t*>(VirtualAlloc(nullptr, size, MEM_COMMIT | MEM_RESERVE, PAGE_EXECUTE_READWRITE));
}

static bool WriteAbsJump(uint8_t* dst, void* targetAddr) {
#if defined(_WIN64)
    /* FF 25 00 00 00 00 <8-byte addr> (14 bytes) */
    dst[0] = 0xFF;
    dst[1] = 0x25;
    *reinterpret_cast<uint32_t*>(dst + 2) = 0;
    *reinterpret_cast<uint64_t*>(dst + 6) = reinterpret_cast<uint64_t>(targetAddr);
    return true;
#else
    /* E9 rel32 (5 bytes) */
    dst[0] = 0xE9;
    *reinterpret_cast<int32_t*>(dst + 1) = static_cast<int32_t>(
        reinterpret_cast<uintptr_t>(targetAddr) - (reinterpret_cast<uintptr_t>(dst) + 5));
    return true;
#endif
}

static bool CreateInlineHook(void* target, void* detour, void** outOriginal, const char* name) {
    if (!target || !detour || !outOriginal) return false;

    EnterCriticalSection(&g_hookCs);

    for (int i = 0; i < g_hookCount; ++i) {
        if (g_hooks[i].target == target && g_hooks[i].active) {
            *outOriginal = g_hooks[i].trampoline;
            LeaveCriticalSection(&g_hookCs);
            return true;
        }
    }
    if (g_hookCount >= 16) {
        LeaveCriticalSection(&g_hookCs);
        return false;
    }

    uint8_t* code = static_cast<uint8_t*>(target);

    /* Follow unconditional import/hotpatch thunks (FF 25 [rip+disp32] or E9 rel32) up to 3 hops */
    for (int hop = 0; hop < 3; ++hop) {
#if defined(_WIN64)
        if (code[0] == 0xFF && code[1] == 0x25) {
            int32_t disp = *reinterpret_cast<const int32_t*>(code + 2);
            void* nextPtr = *reinterpret_cast<void**>(code + 6 + disp);
            if (nextPtr) { code = static_cast<uint8_t*>(nextPtr); continue; }
        }
#else
        if (code[0] == 0xFF && code[1] == 0x25) {
            void** iat = *reinterpret_cast<void***>(code + 2);
            if (iat && *iat) { code = static_cast<uint8_t*>(*iat); continue; }
        }
#endif
        if (code[0] == 0xE9) {
            int32_t rel = *reinterpret_cast<const int32_t*>(code + 1);
            code = code + 5 + rel;
            continue;
        }
        break;
    }

    uint8_t* trampBlock = AllocExecutableNear(code, 256);
    if (!trampBlock) {
        LeaveCriticalSection(&g_hookCs);
        return false;
    }

    bool useNearRel = true;
#if defined(_WIN64)
    int64_t relayDist = reinterpret_cast<int64_t>(trampBlock) - (reinterpret_cast<int64_t>(code) + 5);
    if (relayDist < -0x7FFF0000LL || relayDist > 0x7FFF0000LL) {
        useNearRel = false;
    }
#endif

    const uint8_t neededBytes = useNearRel ? 5 : 14;

    uint8_t* relayAddr = trampBlock;
    uint8_t* tramp = trampBlock + 32;

    uint8_t copied = 0;
    uint8_t trampOffset = 0;
    while (copied < neededBytes && copied < 24) {
        InsnInfo info{};
        if (!DecodeInstruction(code + copied, info) || info.len == 0) {
            VirtualFree(trampBlock, 0, MEM_RELEASE);
            LeaveCriticalSection(&g_hookCs);
            return false;
        }

        const uint8_t* srcInsn = code + copied;
        uint8_t* dstInsn = tramp + trampOffset;

        if (info.isRel32Branch) {
            int32_t origRel = *reinterpret_cast<const int32_t*>(srcInsn + info.dispOffset);
            uintptr_t branchTarget = reinterpret_cast<uintptr_t>(srcInsn + info.len) + origRel;
            if (info.opcodeByte == 0xE9) {
                /* Convert to abs jump inside trampoline */
                WriteAbsJump(dstInsn, reinterpret_cast<void*>(branchTarget));
                trampOffset +=
#if defined(_WIN64)
                    14;
#else
                    5;
#endif
            } else {
                memcpy(dstInsn, srcInsn, info.len);
                int64_t newRel = static_cast<int64_t>(branchTarget) - static_cast<int64_t>(reinterpret_cast<uintptr_t>(dstInsn + info.len));
                if (newRel < INT32_MIN || newRel > INT32_MAX) {
                    VirtualFree(trampBlock, 0, MEM_RELEASE);
                    LeaveCriticalSection(&g_hookCs);
                    return false;
                }
                *reinterpret_cast<int32_t*>(dstInsn + info.dispOffset) = static_cast<int32_t>(newRel);
                trampOffset += info.len;
            }
        } else if (info.isRipMem) {
            memcpy(dstInsn, srcInsn, info.len);
            int32_t origDisp = *reinterpret_cast<const int32_t*>(srcInsn + info.dispOffset);
            uintptr_t memTarget = reinterpret_cast<uintptr_t>(srcInsn + info.len) + origDisp;
            int64_t newDisp = static_cast<int64_t>(memTarget) - static_cast<int64_t>(reinterpret_cast<uintptr_t>(dstInsn + info.len));
            if (newDisp < INT32_MIN || newDisp > INT32_MAX) {
                VirtualFree(trampBlock, 0, MEM_RELEASE);
                LeaveCriticalSection(&g_hookCs);
                return false;
            }
            *reinterpret_cast<int32_t*>(dstInsn + info.dispOffset) = static_cast<int32_t>(newDisp);
            trampOffset += info.len;
        } else if (info.isRel8Branch) {
            VirtualFree(trampBlock, 0, MEM_RELEASE);
            LeaveCriticalSection(&g_hookCs);
            return false;
        } else {
            memcpy(dstInsn, srcInsn, info.len);
            trampOffset += info.len;
        }

        copied += info.len;
    }

    /* Append jump back to code + copied */
    WriteAbsJump(tramp + trampOffset, code + copied);

    /* Write detour relay at trampBlock[0] */
    WriteAbsJump(relayAddr, detour);

    HookEntry& e = g_hooks[g_hookCount++];
    e.active = true;
    e.target = code;
    e.detour = detour;
    e.trampoline = tramp;
    e.patchLen = copied;
    memcpy(e.origBytes, code, copied);
    snprintf(e.name, sizeof(e.name), "%s", name ? name : "hook");

    DWORD oldProt = 0;
    if (!VirtualProtect(code, copied, PAGE_EXECUTE_READWRITE, &oldProt)) {
        e.active = false;
        --g_hookCount;
        VirtualFree(trampBlock, 0, MEM_RELEASE);
        LeaveCriticalSection(&g_hookCs);
        return false;
    }

    if (useNearRel) {
        code[0] = 0xE9;
        *reinterpret_cast<int32_t*>(code + 1) = static_cast<int32_t>(
            reinterpret_cast<uintptr_t>(relayAddr) - (reinterpret_cast<uintptr_t>(code) + 5));
        for (uint8_t k = 5; k < copied; ++k) code[k] = 0x90;
    } else {
        WriteAbsJump(code, detour);
        for (uint8_t k = 14; k < copied; ++k) code[k] = 0x90;
    }

    VirtualProtect(code, copied, oldProt, &oldProt);
    FlushInstructionCache(GetCurrentProcess(), code, copied);

    *outOriginal = tramp;
    LeaveCriticalSection(&g_hookCs);
    return true;
}

/* -------------------------------------------------------------------------- */
/* Graphics API Detours                                                       */
/* -------------------------------------------------------------------------- */

/* 1. DXGI (D3D10 / D3D11 / D3D12) */
typedef HRESULT(WINAPI* PFN_IDXGISwapChain_Present)(void* This, UINT SyncInterval, UINT Flags);
typedef HRESULT(WINAPI* PFN_IDXGISwapChain1_Present1)(void* This, UINT SyncInterval, UINT PresentFlags, const void* pPresentParameters);

static PFN_IDXGISwapChain_Present g_origDxgiPresent = nullptr;
static PFN_IDXGISwapChain1_Present1 g_origDxgiPresent1 = nullptr;

static HRESULT WINAPI Hook_DxgiPresent(void* This, UINT SyncInterval, UINT Flags) {
    ScopedReentrancy guard;
    if (guard.isOuter && g_timer && g_ipc) {
        g_timer->PaceAtPresentationEdge(g_ipc, PACERX_API_DXGI, SyncInterval);
    }
    return g_origDxgiPresent(This, SyncInterval, Flags);
}

static HRESULT WINAPI Hook_DxgiPresent1(void* This, UINT SyncInterval, UINT PresentFlags, const void* pPresentParameters) {
    ScopedReentrancy guard;
    if (guard.isOuter && g_timer && g_ipc) {
        g_timer->PaceAtPresentationEdge(g_ipc, PACERX_API_DXGI, SyncInterval);
    }
    return g_origDxgiPresent1(This, SyncInterval, PresentFlags, pPresentParameters);
}

/* 2. Direct3D 9 / 9Ex */
typedef HRESULT(WINAPI* PFN_IDirect3DDevice9_Present)(void* This, const RECT* pSrc, const RECT* pDst, HWND hDest, const RGNDATA* pDirty);
typedef HRESULT(WINAPI* PFN_IDirect3DDevice9Ex_PresentEx)(void* This, const RECT* pSrc, const RECT* pDst, HWND hDest, const RGNDATA* pDirty, DWORD Flags);
typedef HRESULT(WINAPI* PFN_IDirect3DSwapChain9_Present)(void* This, const RECT* pSrc, const RECT* pDst, HWND hDest, const RGNDATA* pDirty, DWORD Flags);

static PFN_IDirect3DDevice9_Present g_origD3d9Present = nullptr;
static PFN_IDirect3DDevice9Ex_PresentEx g_origD3d9PresentEx = nullptr;
static PFN_IDirect3DSwapChain9_Present g_origD3d9SwapPresent = nullptr;

static HRESULT WINAPI Hook_D3d9Present(void* This, const RECT* pSrc, const RECT* pDst, HWND hDest, const RGNDATA* pDirty) {
    ScopedReentrancy guard;
    if (guard.isOuter && g_timer && g_ipc) {
        g_timer->PaceAtPresentationEdge(g_ipc, PACERX_API_D3D9, 0);
    }
    return g_origD3d9Present(This, pSrc, pDst, hDest, pDirty);
}

static HRESULT WINAPI Hook_D3d9PresentEx(void* This, const RECT* pSrc, const RECT* pDst, HWND hDest, const RGNDATA* pDirty, DWORD Flags) {
    ScopedReentrancy guard;
    if (guard.isOuter && g_timer && g_ipc) {
        g_timer->PaceAtPresentationEdge(g_ipc, PACERX_API_D3D9, 0);
    }
    return g_origD3d9PresentEx(This, pSrc, pDst, hDest, pDirty, Flags);
}

static HRESULT WINAPI Hook_D3d9SwapPresent(void* This, const RECT* pSrc, const RECT* pDst, HWND hDest, const RGNDATA* pDirty, DWORD Flags) {
    ScopedReentrancy guard;
    if (guard.isOuter && g_timer && g_ipc) {
        g_timer->PaceAtPresentationEdge(g_ipc, PACERX_API_D3D9, 0);
    }
    return g_origD3d9SwapPresent(This, pSrc, pDst, hDest, pDirty, Flags);
}

/* 3. OpenGL (wglSwapBuffers + Gdi32 SwapBuffers) */
typedef BOOL(WINAPI* PFN_wglSwapBuffers)(HDC hdc);
static PFN_wglSwapBuffers g_origWglSwapBuffers = nullptr;
static PFN_wglSwapBuffers g_origGdiSwapBuffers = nullptr;

static BOOL WINAPI Hook_WglSwapBuffers(HDC hdc) {
    ScopedReentrancy guard;
    if (guard.isOuter && g_timer && g_ipc) {
        g_timer->PaceAtPresentationEdge(g_ipc, PACERX_API_OPENGL, 0);
    }
    return g_origWglSwapBuffers(hdc);
}

static BOOL WINAPI Hook_GdiSwapBuffers(HDC hdc) {
    ScopedReentrancy guard;
    if (guard.isOuter && g_timer && g_ipc) {
        g_timer->PaceAtPresentationEdge(g_ipc, PACERX_API_OPENGL, 0);
    }
    return g_origGdiSwapBuffers(hdc);
}

/* 4. Vulkan (vkQueuePresentKHR + vkGetDeviceProcAddr + vkGetInstanceProcAddr) */
typedef int32_t(WINAPI* PFN_vkQueuePresentKHR)(void* queue, const void* pPresentInfo);
typedef void*(WINAPI* PFN_vkGetProcAddr)(void* handle, const char* pName);

static PFN_vkQueuePresentKHR g_origVkQueuePresent = nullptr;
static PFN_vkQueuePresentKHR g_icdVkQueuePresent = nullptr;
static PFN_vkGetProcAddr g_origVkGetDeviceProcAddr = nullptr;
static PFN_vkGetProcAddr g_origVkGetInstanceProcAddr = nullptr;

static int32_t WINAPI Hook_VkQueuePresentKHR(void* queue, const void* pPresentInfo) {
    ScopedReentrancy guard;
    if (guard.isOuter && g_timer && g_ipc) {
        g_timer->PaceAtPresentationEdge(g_ipc, PACERX_API_VULKAN, 0);
    }
    if (g_origVkQueuePresent) {
        return g_origVkQueuePresent(queue, pPresentInfo);
    }
    if (g_icdVkQueuePresent) {
        return g_icdVkQueuePresent(queue, pPresentInfo);
    }
    return 0;
}

static int32_t WINAPI Hook_VkQueuePresentKHR_Icd(void* queue, const void* pPresentInfo) {
    ScopedReentrancy guard;
    if (guard.isOuter && g_timer && g_ipc) {
        g_timer->PaceAtPresentationEdge(g_ipc, PACERX_API_VULKAN, 0);
    }
    return g_icdVkQueuePresent ? g_icdVkQueuePresent(queue, pPresentInfo) : 0;
}

static void* WINAPI Hook_VkGetDeviceProcAddr(void* device, const char* pName) {
    void* res = g_origVkGetDeviceProcAddr(device, pName);
    if (res && pName && strcmp(pName, "vkQueuePresentKHR") == 0) {
        if (res != reinterpret_cast<void*>(&Hook_VkQueuePresentKHR) &&
            res != reinterpret_cast<void*>(&Hook_VkQueuePresentKHR_Icd)) {
            g_icdVkQueuePresent = reinterpret_cast<PFN_vkQueuePresentKHR>(res);
        }
        return reinterpret_cast<void*>(&Hook_VkQueuePresentKHR_Icd);
    }
    return res;
}

static void* WINAPI Hook_VkGetInstanceProcAddr(void* instance, const char* pName) {
    void* res = g_origVkGetInstanceProcAddr(instance, pName);
    if (res && pName && strcmp(pName, "vkQueuePresentKHR") == 0) {
        if (res != reinterpret_cast<void*>(&Hook_VkQueuePresentKHR) &&
            res != reinterpret_cast<void*>(&Hook_VkQueuePresentKHR_Icd)) {
            g_icdVkQueuePresent = reinterpret_cast<PFN_vkQueuePresentKHR>(res);
        }
        return reinterpret_cast<void*>(&Hook_VkQueuePresentKHR_Icd);
    }
    return res;
}

/* -------------------------------------------------------------------------- */
/* API Discovery & Hooking (Zero hard-imports; probes loaded graphics DLLs)   */
/* -------------------------------------------------------------------------- */

static bool g_triedDxgi = false;
static bool g_triedD3d9 = false;
static bool g_triedGl = false;
static bool g_triedVk = false;

static HWND CreateDummyWindow() {
    WNDCLASSEXW wc{};
    wc.cbSize = sizeof(wc);
    wc.lpfnWndProc = DefWindowProcW;
    wc.hInstance = GetModuleHandleW(nullptr);
    wc.lpszClassName = L"pacerX_DummyWnd_Class";
    RegisterClassExW(&wc);
    return CreateWindowExW(
        0, wc.lpszClassName, L"", WS_OVERLAPPEDWINDOW,
        0, 0, 16, 16, nullptr, nullptr, wc.hInstance, nullptr);
}

static void TryHookDxgi() {
    if (g_triedDxgi) return;
    HMODULE hDxgi = GetModuleHandleW(L"dxgi.dll");
    HMODULE hD3d11 = GetModuleHandleW(L"d3d11.dll");
    if (!hDxgi) return;
    if (!hD3d11) {
        /* D3D12/D3D10 apps still have dxgi.dll loaded; load d3d11 transiently to read IDXGISwapChain vtable */
        hD3d11 = LoadLibraryW(L"d3d11.dll");
        if (!hD3d11) return;
    }

    struct DXGI_RATIONAL { UINT Numerator; UINT Denominator; };
    struct DXGI_MODE_DESC { UINT Width; UINT Height; DXGI_RATIONAL RefreshRate; UINT Format; UINT ScanlineOrdering; UINT Scaling; };
    struct DXGI_SAMPLE_DESC { UINT Count; UINT Quality; };
    struct DXGI_SWAP_CHAIN_DESC {
        DXGI_MODE_DESC BufferDesc;
        DXGI_SAMPLE_DESC SampleDesc;
        UINT BufferUsage;
        UINT BufferCount;
        HWND OutputWindow;
        BOOL Windowed;
        UINT SwapEffect;
        UINT Flags;
    };

    typedef HRESULT(WINAPI* PFN_D3D11CreateDeviceAndSwapChain)(
        void* pAdapter, UINT DriverType, HMODULE Software, UINT Flags,
        const UINT* pFeatureLevels, UINT FeatureLevels, UINT SDKVersion,
        const DXGI_SWAP_CHAIN_DESC* pSwapChainDesc, void** ppSwapChain,
        void** ppDevice, UINT* pFeatureLevel, void** ppImmediateContext);

    auto pCreate = reinterpret_cast<PFN_D3D11CreateDeviceAndSwapChain>(
        GetProcAddress(hD3d11, "D3D11CreateDeviceAndSwapChain"));
    if (!pCreate) return;

    HWND hwnd = CreateDummyWindow();
    if (!hwnd) return;

    DXGI_SWAP_CHAIN_DESC sd{};
    sd.BufferCount = 1;
    sd.BufferDesc.Width = 4;
    sd.BufferDesc.Height = 4;
    sd.BufferDesc.Format = 28; /* DXGI_FORMAT_R8G8B8A8_UNORM */
    sd.BufferDesc.RefreshRate.Numerator = 60;
    sd.BufferDesc.RefreshRate.Denominator = 1;
    sd.BufferUsage = 0x20; /* DXGI_USAGE_RENDER_TARGET_OUTPUT */
    sd.OutputWindow = hwnd;
    sd.SampleDesc.Count = 1;
    sd.Windowed = TRUE;
    sd.SwapEffect = 0; /* DXGI_SWAP_EFFECT_DISCARD */

    void* pSwap = nullptr;
    void* pDev = nullptr;
    void* pCtx = nullptr;
    const UINT fl = 0xB000; /* D3D_FEATURE_LEVEL_11_0 */
    HRESULT hr = pCreate(nullptr, 1 /*HARDWARE*/, nullptr, 0, &fl, 1, 7 /*D3D11_SDK_VERSION*/, &sd, &pSwap, &pDev, nullptr, &pCtx);
    if (FAILED(hr) || !pSwap) {
        hr = pCreate(nullptr, 5 /*WARP*/, nullptr, 0, &fl, 1, 7, &sd, &pSwap, &pDev, nullptr, &pCtx);
    }

    if (SUCCEEDED(hr) && pSwap) {
        g_triedDxgi = true;
        void** vtbl = *reinterpret_cast<void***>(pSwap);
        bool ok = CreateInlineHook(vtbl[8], reinterpret_cast<void*>(&Hook_DxgiPresent),
                                   reinterpret_cast<void**>(&g_origDxgiPresent), "DXGI::Present");

        /* Check IDXGISwapChain1::Present1 (vtable index 22) */
        static const GUID IID_IDXGISwapChain1_Local = {
            0x790a45f7, 0x0d42, 0x4876, {0x98, 0x3a, 0x0a, 0x55, 0xcf, 0xe6, 0xf4, 0xaa}
        };
        typedef HRESULT(WINAPI* PFN_QI)(void* This, const GUID* riid, void** ppv);
        auto pQI = reinterpret_cast<PFN_QI>(vtbl[0]);
        void* pSwap1 = nullptr;
        if (SUCCEEDED(pQI(pSwap, &IID_IDXGISwapChain1_Local, &pSwap1)) && pSwap1) {
            void** vtbl1 = *reinterpret_cast<void***>(pSwap1);
            if (vtbl1[22] != vtbl[8]) {
                CreateInlineHook(vtbl1[22], reinterpret_cast<void*>(&Hook_DxgiPresent1),
                                 reinterpret_cast<void**>(&g_origDxgiPresent1), "DXGI::Present1");
            }
            typedef ULONG(WINAPI* PFN_Release)(void*);
            reinterpret_cast<PFN_Release>(vtbl1[2])(pSwap1);
        }

        typedef ULONG(WINAPI* PFN_Release)(void*);
        reinterpret_cast<PFN_Release>(vtbl[2])(pSwap);
        if (pCtx) reinterpret_cast<PFN_Release>((*reinterpret_cast<void***>(pCtx))[2])(pCtx);
        if (pDev) reinterpret_cast<PFN_Release>((*reinterpret_cast<void***>(pDev))[2])(pDev);

        if (ok && g_ipc) {
            g_ipc->hookedApisMask |= PACERX_API_DXGI;
            AppendLog("DXGI Present hooked");
        }
    }

    DestroyWindow(hwnd);
}

static void TryHookD3d9() {
    if (g_triedD3d9) return;
    HMODULE hD3d9 = GetModuleHandleW(L"d3d9.dll");
    if (!hD3d9) return;

    struct D3DPRESENT_PARAMETERS_LOCAL {
        UINT BackBufferWidth;
        UINT BackBufferHeight;
        UINT BackBufferFormat;
        UINT BackBufferCount;
        UINT MultiSampleType;
        DWORD MultiSampleQuality;
        UINT SwapEffect;
        HWND hDeviceWindow;
        BOOL Windowed;
        BOOL EnableAutoDepthStencil;
        UINT AutoDepthStencilFormat;
        DWORD Flags;
        UINT FullScreen_RefreshRateInHz;
        UINT PresentationInterval;
    };

    typedef void*(WINAPI* PFN_Direct3DCreate9)(UINT SDKVersion);
    auto pCreate9 = reinterpret_cast<PFN_Direct3DCreate9>(GetProcAddress(hD3d9, "Direct3DCreate9"));
    if (!pCreate9) return;

    void* pD3d = pCreate9(32 /* D3D_SDK_VERSION */);
    if (!pD3d) return;

    HWND hwnd = CreateDummyWindow();
    if (!hwnd) {
        typedef ULONG(WINAPI* PFN_Release)(void*);
        reinterpret_cast<PFN_Release>((*reinterpret_cast<void***>(pD3d))[2])(pD3d);
        return;
    }

    D3DPRESENT_PARAMETERS_LOCAL pp{};
    pp.Windowed = TRUE;
    pp.SwapEffect = 1; /* D3DSWAPEFFECT_DISCARD */
    pp.hDeviceWindow = hwnd;
    pp.BackBufferWidth = 4;
    pp.BackBufferHeight = 4;
    pp.BackBufferFormat = 21; /* D3DFMT_A8R8G8B8 */

    void** d3dVtbl = *reinterpret_cast<void***>(pD3d);
    typedef HRESULT(WINAPI* PFN_CreateDevice)(void*, UINT, UINT, HWND, DWORD, D3DPRESENT_PARAMETERS_LOCAL*, void**);
    auto pCreateDev = reinterpret_cast<PFN_CreateDevice>(d3dVtbl[16]);

    void* pDev = nullptr;
    HRESULT hr = pCreateDev(pD3d, 0, 1 /*HAL*/, hwnd, 0x20 /*SOFTWARE_VERTEXPROCESSING*/, &pp, &pDev);
    if (FAILED(hr) || !pDev) {
        hr = pCreateDev(pD3d, 0, 4 /*NULLREF*/, hwnd, 0x20, &pp, &pDev);
    }

    if (SUCCEEDED(hr) && pDev) {
        g_triedD3d9 = true;
        void** devVtbl = *reinterpret_cast<void***>(pDev);
        bool ok = CreateInlineHook(devVtbl[17], reinterpret_cast<void*>(&Hook_D3d9Present),
                                   reinterpret_cast<void**>(&g_origD3d9Present), "D3D9::Present");

        /* SwapChain9::Present */
        typedef HRESULT(WINAPI* PFN_GetSwapChain)(void*, UINT, void**);
        void* pSwap9 = nullptr;
        if (SUCCEEDED(reinterpret_cast<PFN_GetSwapChain>(devVtbl[14])(pDev, 0, &pSwap9)) && pSwap9) {
            void** scVtbl = *reinterpret_cast<void***>(pSwap9);
            CreateInlineHook(scVtbl[3], reinterpret_cast<void*>(&Hook_D3d9SwapPresent),
                             reinterpret_cast<void**>(&g_origD3d9SwapPresent), "D3D9Swap::Present");
            typedef ULONG(WINAPI* PFN_Release)(void*);
            reinterpret_cast<PFN_Release>(scVtbl[2])(pSwap9);
        }

        typedef ULONG(WINAPI* PFN_Release)(void*);
        reinterpret_cast<PFN_Release>(devVtbl[2])(pDev);

        if (ok && g_ipc) {
            g_ipc->hookedApisMask |= PACERX_API_D3D9;
            AppendLog("D3D9 Present hooked");
        }
    }

    /* Also check Direct3DCreate9Ex -> IDirect3DDevice9Ex::PresentEx (vtable[121]) */
    typedef HRESULT(WINAPI* PFN_Direct3DCreate9Ex)(UINT SDKVersion, void** ppD3D);
    auto pCreate9Ex = reinterpret_cast<PFN_Direct3DCreate9Ex>(GetProcAddress(hD3d9, "Direct3DCreate9Ex"));
    void* pD3dEx = nullptr;
    if (pCreate9Ex && SUCCEEDED(pCreate9Ex(32, &pD3dEx)) && pD3dEx) {
        void** exVtbl = *reinterpret_cast<void***>(pD3dEx);
        typedef HRESULT(WINAPI* PFN_CreateDeviceEx)(void*, UINT, UINT, HWND, DWORD, D3DPRESENT_PARAMETERS_LOCAL*, void*, void**);
        auto pCreateDevEx = reinterpret_cast<PFN_CreateDeviceEx>(exVtbl[20]);
        void* pDevEx = nullptr;
        HRESULT hrEx = pCreateDevEx(pD3dEx, 0, 1 /*HAL*/, hwnd, 0x20, &pp, nullptr, &pDevEx);
        if (FAILED(hrEx) || !pDevEx) {
            hrEx = pCreateDevEx(pD3dEx, 0, 4 /*NULLREF*/, hwnd, 0x20, &pp, nullptr, &pDevEx);
        }
        if (SUCCEEDED(hrEx) && pDevEx) {
            g_triedD3d9 = true;
            void** devExVtbl = *reinterpret_cast<void***>(pDevEx);
            if (CreateInlineHook(devExVtbl[121], reinterpret_cast<void*>(&Hook_D3d9PresentEx),
                                 reinterpret_cast<void**>(&g_origD3d9PresentEx), "D3D9Ex::PresentEx")) {
                if (g_ipc) {
                    g_ipc->hookedApisMask |= PACERX_API_D3D9;
                    AppendLog("D3D9Ex PresentEx hooked");
                }
            }
            typedef ULONG(WINAPI* PFN_Release)(void*);
            reinterpret_cast<PFN_Release>(devExVtbl[2])(pDevEx);
        }
        typedef ULONG(WINAPI* PFN_Release)(void*);
        reinterpret_cast<PFN_Release>(exVtbl[2])(pD3dEx);
    }

    typedef ULONG(WINAPI* PFN_Release)(void*);
    reinterpret_cast<PFN_Release>(d3dVtbl[2])(pD3d);
    DestroyWindow(hwnd);
}

static void TryHookOpenGL() {
    if (g_triedGl) return;
    HMODULE hGl = GetModuleHandleW(L"opengl32.dll");
    if (!hGl) return;
    g_triedGl = true;

    void* pWglSwap = reinterpret_cast<void*>(GetProcAddress(hGl, "wglSwapBuffers"));
    bool ok = false;
    if (pWglSwap) {
        ok = CreateInlineHook(pWglSwap, reinterpret_cast<void*>(&Hook_WglSwapBuffers),
                              reinterpret_cast<void**>(&g_origWglSwapBuffers), "OpenGL::wglSwapBuffers");
    }

    HMODULE hGdi = GetModuleHandleW(L"gdi32.dll");
    if (hGdi) {
        void* pGdiSwap = reinterpret_cast<void*>(GetProcAddress(hGdi, "SwapBuffers"));
        if (pGdiSwap) {
            if (CreateInlineHook(pGdiSwap, reinterpret_cast<void*>(&Hook_GdiSwapBuffers),
                                 reinterpret_cast<void**>(&g_origGdiSwapBuffers), "GDI32::SwapBuffers")) {
                ok = true;
            }
        }
    }

    if (ok && g_ipc) {
        g_ipc->hookedApisMask |= PACERX_API_OPENGL;
        AppendLog("OpenGL SwapBuffers hooked");
    }
}

static void TryHookVulkan() {
    if (g_triedVk) return;
    HMODULE hVk = GetModuleHandleW(L"vulkan-1.dll");
    if (!hVk) return;
    g_triedVk = true;

    bool ok = false;
    void* pPresent = reinterpret_cast<void*>(GetProcAddress(hVk, "vkQueuePresentKHR"));
    if (pPresent) {
        ok = CreateInlineHook(pPresent, reinterpret_cast<void*>(&Hook_VkQueuePresentKHR),
                              reinterpret_cast<void**>(&g_origVkQueuePresent), "Vulkan::vkQueuePresentKHR");
    }
    void* pGetProc = reinterpret_cast<void*>(GetProcAddress(hVk, "vkGetDeviceProcAddr"));
    if (pGetProc) {
        if (CreateInlineHook(pGetProc, reinterpret_cast<void*>(&Hook_VkGetDeviceProcAddr),
                             reinterpret_cast<void**>(&g_origVkGetDeviceProcAddr), "Vulkan::vkGetDeviceProcAddr")) {
            ok = true;
        }
    }
    void* pGetInstProc = reinterpret_cast<void*>(GetProcAddress(hVk, "vkGetInstanceProcAddr"));
    if (pGetInstProc) {
        if (CreateInlineHook(pGetInstProc, reinterpret_cast<void*>(&Hook_VkGetInstanceProcAddr),
                             reinterpret_cast<void**>(&g_origVkGetInstanceProcAddr), "Vulkan::vkGetInstanceProcAddr")) {
            ok = true;
        }
    }

    if (ok && g_ipc) {
        g_ipc->hookedApisMask |= PACERX_API_VULKAN;
        AppendLog("Vulkan vkQueuePresentKHR hooked");
    }
}

bool InstallHooks(PacerXSharedState* ipc, PacerTimer* timer) {
    if (!g_hookCsInit) {
        InitializeCriticalSection(&g_hookCs);
        g_hookCsInit = true;
    }
    g_ipc = ipc;
    g_timer = timer;

    PollLateLoadedApis(ipc, timer);
    return true;
}

void PollLateLoadedApis(PacerXSharedState* ipc, PacerTimer* timer) {
    g_ipc = ipc;
    g_timer = timer;
    TryHookDxgi();
    TryHookD3d9();
    TryHookOpenGL();
    TryHookVulkan();
}

void RemoveAllHooks() {
    if (!g_hookCsInit) return;
    EnterCriticalSection(&g_hookCs);
    for (int i = g_hookCount - 1; i >= 0; --i) {
        HookEntry& e = g_hooks[i];
        if (!e.active || !e.target) continue;
        DWORD oldProt = 0;
        if (VirtualProtect(e.target, e.patchLen, PAGE_EXECUTE_READWRITE, &oldProt)) {
            memcpy(e.target, e.origBytes, e.patchLen);
            VirtualProtect(e.target, e.patchLen, oldProt, &oldProt);
            FlushInstructionCache(GetCurrentProcess(), e.target, e.patchLen);
        }
        e.active = false;
    }
    g_hookCount = 0;
    LeaveCriticalSection(&g_hookCs);
    DeleteCriticalSection(&g_hookCs);
    g_hookCsInit = false;
}

} // namespace pacerx
