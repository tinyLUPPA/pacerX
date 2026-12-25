// C:\Users\yusuf\.gemini\antigravity\scratch\pacerX\src\pacerX.Hook\dllmain.cpp
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include "shared_ipc.h"
#include "pacer_timer.h"
#include "hook_engine.h"

static HMODULE g_hModule = nullptr;
static HANDLE g_hMapFile = nullptr;
static PacerXSharedState* g_ipc = nullptr;
static PacerTimer g_timer;
static HANDLE g_workerThread = nullptr;

static bool OpenOrCreateSharedState() {
    wchar_t name[64]{};
    const DWORD pid = GetCurrentProcessId();
    _snwprintf_s(name, _TRUNCATE, L"Local\\pacerX_IPC_%lu", pid);

    g_hMapFile = CreateFileMappingW(
        INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0,
        sizeof(PacerXSharedState), name);
    if (!g_hMapFile) return false;

    const bool existed = (GetLastError() == ERROR_ALREADY_EXISTS);
    g_ipc = static_cast<PacerXSharedState*>(
        MapViewOfFile(g_hMapFile, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(PacerXSharedState)));
    if (!g_ipc) {
        CloseHandle(g_hMapFile);
        g_hMapFile = nullptr;
        return false;
    }

    if (!existed || g_ipc->magic != PACERX_IPC_MAGIC) {
        memset(g_ipc, 0, sizeof(PacerXSharedState));
        g_ipc->magic = PACERX_IPC_MAGIC;
        g_ipc->version = PACERX_IPC_VERSION;
        g_ipc->pid = pid;
#if defined(_WIN64)
        g_ipc->is64Bit = 1;
#else
        g_ipc->is64Bit = 0;
#endif
        g_ipc->enabled = 1;
        g_ipc->pacingMode = PACERX_MODE_HYBRID;
        g_ipc->spinLeadUs = 650;
        g_ipc->targetFps = 60.0;
        g_ipc->ringCapacity = PACERX_RING_CAP;
    } else {
        g_ipc->pid = pid;
#if defined(_WIN64)
        g_ipc->is64Bit = 1;
#else
        g_ipc->is64Bit = 0;
#endif
        g_ipc->unloadRequested = 0;
        g_ipc->ringCapacity = PACERX_RING_CAP;
    }

    return true;
}

static void CloseSharedState() {
    if (g_ipc) {
        g_ipc->hookedApisMask = PACERX_API_NONE;
        g_ipc->activeApi = 0;
        UnmapViewOfFile(g_ipc);
        g_ipc = nullptr;
    }
    if (g_hMapFile) {
        CloseHandle(g_hMapFile);
        g_hMapFile = nullptr;
    }
}

static DWORD WINAPI PacerWorkerThread(LPVOID) {
    if (!OpenOrCreateSharedState()) {
        FreeLibraryAndExitThread(g_hModule, 0);
        return 0;
    }

    g_timer.Init();
    pacerx::InstallHooks(g_ipc, &g_timer);

    while (g_ipc && g_ipc->unloadRequested == 0) {
        pacerx::PollLateLoadedApis(g_ipc, &g_timer);
        Sleep(100);
    }

    pacerx::RemoveAllHooks();
    Sleep(50); /* Allow in-flight Present() wrappers to finish returning */
    g_timer.Shutdown();
    CloseSharedState();

    FreeLibraryAndExitThread(g_hModule, 0);
    return 0;
}

BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID lpReserved) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_hModule = hModule;
        DisableThreadLibraryCalls(hModule);
        g_workerThread = CreateThread(nullptr, 0, PacerWorkerThread, nullptr, 0, nullptr);
        if (g_workerThread) {
            CloseHandle(g_workerThread);
            g_workerThread = nullptr;
        }
    } else if (reason == DLL_PROCESS_DETACH && lpReserved == nullptr) {
        pacerx::RemoveAllHooks();
        g_timer.Shutdown();
        CloseSharedState();
    }
    return TRUE;
}
