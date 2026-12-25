<p align="center">
  <img src="src/pacerX.App/Assets/pacerX_256.png" width="96" alt="pacerX logo" />
</p>

# pacerX

**pacerX** is a high-precision presentation-edge framerate limiter and frame-pacing utility for Windows. It injects a native x64/x86 pacing DLL (`pacerX_hook64.dll` / `pacerX_hook32.dll`) into DirectX, Vulkan, or OpenGL applications to control the exact microsecond each frame is presented, flattening frametime variance and eliminating micro-stutter without modifying game files.

---

## Live Running Example

### 1. Desktop Control Panel & Live Frametime Oscilloscope
Pacing `pacerX_bench.exe` (D3D11 with synthetic `1–5 ms` CPU jitter enabled) at **60.0 FPS** (`16.67 ms` target, `0.067 ms` jitter σ):

![pacerX live pacing](docs/pacerx-live-pacing.png)

Notice the muted **Render Time** wave fluctuating underneath while the cyan **Frame Interval** line stays flat at `16.67 ms`.

### 2. In-Game Overlay (`Shift + P + X`)
Pressing **`Shift + P + X`** while `pacerX_bench.exe` is in focus automatically detects the foreground process, attaches the pacing DLL if not yet hooked, and anchors the translucent HUD overlay to the target window:

![pacerX overlay in-game](docs/pacerx-overlay-ingame.png)

---

## How It Functions (Technical Architecture)

### 1. Presentation-Edge Pacing (`src/pacerX.Hook/pacer_timer.h`)
Typical limiters sleep inside game-loop or render threads, introducing OS scheduler wakeup jitter. **pacerX** intercepts the graphics swapchain presentation call right before it executes on the GPU queue:

1. **Coarse Wait**: Uses Windows 10/11 `CreateWaitableTimerExW(..., CREATE_WAITABLE_TIMER_HIGH_RESOLUTION)` (or `Sleep(1)` in Power-Save Coarse mode) to sleep until `(targetDeadline - spinLeadUs)`.
2. **Microsecond Spin-Wait**: Transitions to a `QueryPerformanceCounter` (`QPC`) + `YieldProcessor()` loop for the final margin (default `650 µs`, tunable `100–2500 µs`; or `100%` QPC spin in Pure Spin mode).
3. **Phase-Locked Deadline**: Advances the target presentation timestamp by `freq / targetFps`, with automatic overrun re-anchoring and instant clamping when FPS limits are raised mid-game.

### 2. Graphics API Hooking (`src/pacerX.Hook/hook_engine.cpp`)
Uses an x86/x64 inline trampoline engine with instruction length decoding and `±2 GB` RIP-relative relocation (zero hard-import dependencies on graphics DLLs):
- **DXGI (D3D10 / D3D11 / D3D12)**: `IDXGISwapChain::Present` (`vtable[8]`) and `IDXGISwapChain1::Present1` (`vtable[22]`)
- **Direct3D 9 / 9Ex**: `IDirect3DDevice9::Present` (`vtable[17]`), `IDirect3DSwapChain9::Present` (`vtable[3]`), `IDirect3DDevice9Ex::PresentEx` (`vtable[121]`)
- **OpenGL**: `opengl32.dll!wglSwapBuffers` and `gdi32.dll!SwapBuffers`
- **Vulkan**: `vulkan-1.dll!vkQueuePresentKHR`, `vkGetDeviceProcAddr`, and `vkGetInstanceProcAddr`

### 3. Live Shared-Memory IPC (`shared_ipc.h` / `IpcClient.cs`)
`pacerX.exe` and the injected DLL communicate over `Local\pacerX_IPC_<pid>`:
- Instant mid-game changes to FPS target, timing mode, spin-wait margin, and bypass state without restarting the game.
- Lock-free 256-frame telemetry ring buffer streaming FPS, `1% low`, average frametime, `σ` jitter, and render/wait split at 60 Hz.
- Clean DLL detach (`unloadRequested`) restores original prologue bytes and exits via `FreeLibraryAndExitThread`.

---

## Controls & Hotkeys

| Shortcut | Action |
|---|---|
| **`Shift + P + X`** | Toggle overlay in-app or in-game (auto-detects & attaches to the focused foreground process) |
| **`Ctrl + Shift + F9`** | Toggle limiter (`Pacer Active` / `Bypassed`) |
| **`Ctrl + Shift + ↑ / ↓`** | Adjust FPS cap by `±5 FPS` mid-game |
| **`Ctrl + Shift + F10`** | Cycle presets (`60 → 120 → 144 → 240 → Bypass`) |

### Overlay Options
- **Position**: `Top-Left`, `Top-Center`, `Top-Right`, `Bottom-Left`, `Bottom-Center`, `Bottom-Right` (DPI-aware anchoring to target window), or `Custom (Drag)` to place anywhere.
- **Transparency**: `1%` (nearly solid) to `100%` (fully transparent), persisted to `%AppData%\pacerX\overlay.json`.
- **Click-through**: `WS_EX_TRANSPARENT | WS_EX_NOACTIVATE` keeps mouse input passing through to the game.

---

## Anti-Cheat Considerations
- **pacerX** does **not** modify any game files on disk.
- It injects a local DLL (`pacerX_hook64.dll` / `pacerX_hook32.dll`) and places inline hooks on graphics presentation APIs, which kernel or user-mode anti-cheat systems may flag or block.
- Use **pacerX** in single-player, offline, or anti-cheat-free games and test targets.

---

## Build from Source

Prerequisites:
- [.NET 10 SDK](https://dotnet.microsoft.com/) (Windows Desktop)
- [Zig](https://ziglang.org/) (`0.17+`, for compiling both x64 and x86 native C++17 hook DLLs and `pacerX_bench.exe`)

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Outputs are written to `dist/`:
- `pacerX.exe`
- `pacerX_hook64.dll`
- `pacerX_hook32.dll`
- `pacerX_bench.exe`
