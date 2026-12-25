// C:\Users\yusuf\.gemini\antigravity\scratch\pacerX\src\pacerX.Hook\hook_engine.h
#pragma once

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <stdint.h>
#include "shared_ipc.h"
#include "pacer_timer.h"

namespace pacerx {

bool InstallHooks(PacerXSharedState* ipc, PacerTimer* timer);
void PollLateLoadedApis(PacerXSharedState* ipc, PacerTimer* timer);
void RemoveAllHooks();

} // namespace pacerx
