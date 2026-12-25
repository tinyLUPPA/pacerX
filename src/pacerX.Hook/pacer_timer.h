// C:\Users\yusuf\.gemini\antigravity\scratch\pacerX\src\pacerX.Hook\pacer_timer.h
#pragma once

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <mmsystem.h>
#include <stdint.h>
#include <math.h>
#include "shared_ipc.h"

#ifndef CREATE_WAITABLE_TIMER_HIGH_RESOLUTION
#define CREATE_WAITABLE_TIMER_HIGH_RESOLUTION 0x00000002
#endif

class PacerTimer {
public:
    void Init() {
        LARGE_INTEGER f{};
        QueryPerformanceFrequency(&f);
        freq_ = f.QuadPart;

        /* Prefer Windows 10 1803+ high-resolution waitable timer (~0.5ms wakeups). */
        typedef HANDLE(WINAPI* PFN_CreateWaitableTimerExW)(
            LPSECURITY_ATTRIBUTES, LPCWSTR, DWORD, DWORD);
        HMODULE k32 = GetModuleHandleW(L"kernel32.dll");
        auto pCreateEx = k32
            ? reinterpret_cast<PFN_CreateWaitableTimerExW>(
                  GetProcAddress(k32, "CreateWaitableTimerExW"))
            : nullptr;

        if (pCreateEx) {
            hTimer_ = pCreateEx(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
        }
        if (!hTimer_) {
            hTimer_ = CreateWaitableTimerW(nullptr, FALSE, nullptr);
            if (hTimer_) {
                timeBeginPeriod(1);
                usedTimePeriod_ = true;
            }
        }
        InitializeCriticalSection(&cs_);
        initialized_ = true;
    }

    void Shutdown() {
        if (!initialized_) return;
        if (hTimer_) {
            CloseHandle(hTimer_);
            hTimer_ = nullptr;
        }
        if (usedTimePeriod_) {
            timeEndPeriod(1);
            usedTimePeriod_ = false;
        }
        DeleteCriticalSection(&cs_);
        initialized_ = false;
    }

    /* Called right before the swapchain Present() / SwapBuffers() / vkQueuePresentKHR() executes. */
    void PaceAtPresentationEdge(PacerXSharedState* ipc, uint32_t apiId, uint32_t swapInterval) {
        if (!initialized_ || !ipc) return;

        EnterCriticalSection(&cs_);

        LARGE_INTEGER nowLi{};
        QueryPerformanceCounter(&nowLi);
        const int64_t entryTick = nowLi.QuadPart;

        const double fps = ipc->targetFps;
        const bool active = (ipc->enabled != 0) && (fps > 0.5);
        const int32_t mode = ipc->pacingMode;
        int32_t spinLeadUs = ipc->spinLeadUs;
        if (spinLeadUs < 50) spinLeadUs = 50;
        if (spinLeadUs > 5000) spinLeadUs = 5000;

        /* Render work time from previous presentation edge until now. */
        double renderUs = 0.0;
        if (lastPostTick_ != 0) {
            renderUs = TicksToUs(entryTick - lastPostTick_);
        }

        int64_t postTick = entryTick;

        if (active) {
            const int64_t targetTicks = static_cast<int64_t>((static_cast<double>(freq_) / fps) + 0.5);
            if (targetTicks > 0) {
                if (nextTargetTick_ == 0) {
                    nextTargetTick_ = entryTick + targetTicks;
                } else {
                    const int64_t delta = entryTick - nextTargetTick_;
                    /* If frame overran by more than 1.5 target frames, re-anchor phase cleanly. */
                    if (delta > (targetTicks + targetTicks / 2)) {
                        nextTargetTick_ = entryTick;
                    } else if (nextTargetTick_ - entryTick > targetTicks * 2) {
                        /* If FPS limit was raised mid-game (e.g. 30 -> 144), clamp immediately. */
                        nextTargetTick_ = entryTick + targetTicks;
                    }
                }

                const int64_t remaining = nextTargetTick_ - entryTick;
                if (remaining > 0) {
                    const int64_t spinLeadTicks = UsToTicks(spinLeadUs);

                    if (mode == PACERX_MODE_HYBRID && hTimer_ && remaining > spinLeadTicks) {
                        const int64_t waitTicks = remaining - spinLeadTicks;
                        const int64_t wait100Ns = (waitTicks * 10000000LL) / freq_;
                        if (wait100Ns > 1000) { /* > 0.1 ms */
                            LARGE_INTEGER due{};
                            due.QuadPart = -wait100Ns;
                            SetWaitableTimer(hTimer_, &due, 0, nullptr, nullptr, FALSE);
                            WaitForSingleObject(hTimer_, 200);
                        }
                    } else if (mode == PACERX_MODE_COARSE) {
                        const int64_t coarseMargin = (spinLeadTicks > UsToTicks(1500)) ? spinLeadTicks : UsToTicks(1500);
                        for (;;) {
                            QueryPerformanceCounter(&nowLi);
                            if ((nextTargetTick_ - nowLi.QuadPart) <= coarseMargin) break;
                            Sleep(1);
                        }
                    }

                    /* Precision presentation-edge QPC spin-wait */
                    for (;;) {
                        QueryPerformanceCounter(&nowLi);
                        if (nowLi.QuadPart >= nextTargetTick_) {
                            postTick = nowLi.QuadPart;
                            break;
                        }
                        YieldProcessor();
                    }
                } else {
                    postTick = entryTick;
                }

                /* Advance presentation deadline by exact interval to hold phase lock. */
                nextTargetTick_ += targetTicks;
                if (postTick - nextTargetTick_ > targetTicks) {
                    nextTargetTick_ = postTick + targetTicks;
                }
            }
        } else {
            nextTargetTick_ = 0;
        }

        const double waitUs = TicksToUs(postTick - entryTick);
        double frametimeUs = 0.0;
        if (lastPostTick_ != 0) {
            frametimeUs = TicksToUs(postTick - lastPostTick_);
        } else if (active && fps > 0.5) {
            frametimeUs = 1000000.0 / fps;
        }
        lastPostTick_ = postTick;

        /* Publish telemetry into lock-free ring buffer */
        ipc->activeApi = apiId;
        ipc->lastSwapInterval = swapInterval;
        ipc->lastRenderTimeUs = renderUs;
        ipc->lastWaitTimeUs = waitUs;

        if (frametimeUs > 0.0 && frametimeUs < 5000000.0) {
            ipc->lastFrametimeUs = frametimeUs;

            if (emaAvgUs_ <= 0.0) {
                emaAvgUs_ = frametimeUs;
                emaVarUs2_ = 0.0;
            } else {
                const double alpha = 0.05;
                const double diff = frametimeUs - emaAvgUs_;
                emaAvgUs_ += alpha * diff;
                emaVarUs2_ = (1.0 - alpha) * emaVarUs2_ + alpha * (diff * diff);
            }
            ipc->avgFrametimeUs = emaAvgUs_;
            ipc->jitterStdDevUs = sqrt(emaVarUs2_ > 0.0 ? emaVarUs2_ : 0.0);

            const uint32_t idx = ipc->ringWriteIndex % PACERX_RING_CAP;
            ipc->frametimeRingMs[idx] = static_cast<float>(frametimeUs / 1000.0);
            ipc->renderTimeRingMs[idx] = static_cast<float>(renderUs / 1000.0);
            MemoryBarrier();
            ipc->ringWriteIndex = ipc->ringWriteIndex + 1;
        }

        ipc->frameCount = ipc->frameCount + 1;

        LeaveCriticalSection(&cs_);
    }

private:
    inline double TicksToUs(int64_t ticks) const {
        return (static_cast<double>(ticks) * 1000000.0) / static_cast<double>(freq_);
    }

    inline int64_t UsToTicks(int64_t us) const {
        return (us * freq_) / 1000000LL;
    }

    CRITICAL_SECTION cs_{};
    HANDLE hTimer_ = nullptr;
    int64_t freq_ = 1;
    int64_t nextTargetTick_ = 0;
    int64_t lastPostTick_ = 0;
    double emaAvgUs_ = 0.0;
    double emaVarUs2_ = 0.0;
    bool usedTimePeriod_ = false;
    bool initialized_ = false;
};
