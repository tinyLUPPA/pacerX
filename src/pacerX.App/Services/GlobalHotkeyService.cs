// C:\Users\yusuf\.gemini\antigravity\scratch\pacerX\src\pacerX.App\Services\GlobalHotkeyService.cs
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace PacerX.Services;

public sealed class GlobalHotkeyService : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;

    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint VK_F9 = 0x78;
    private const uint VK_F10 = 0x79;
    private const uint VK_UP = 0x26;
    private const uint VK_DOWN = 0x28;
    private const uint VK_SHIFT = 0x10;
    private const uint VK_LSHIFT = 0xA0;
    private const uint VK_RSHIFT = 0xA1;
    private const uint VK_P = 0x50;
    private const uint VK_X = 0x58;

    private const int ID_TOGGLE = 9001;
    private const int ID_STEP_UP = 9002;
    private const int ID_STEP_DOWN = 9003;
    private const int ID_CYCLE_PRESET = 9004;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    private HwndSource? _source;
    private IntPtr _hwnd;
    private Dispatcher? _dispatcher;
    private IntPtr _llHook = IntPtr.Zero;
    private LowLevelKeyboardProc? _llProc;

    private bool _pDown;
    private bool _xDown;
    private bool _chordLatched;

    public event Action? ToggleLimiter;
    public event Action? StepFpsUp;
    public event Action? StepFpsDown;
    public event Action? CyclePreset;
    public event Action? ToggleOverlayChord;

    public void Attach(Window window)
    {
        _dispatcher = window.Dispatcher;
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.Handle;
        if (_hwnd == IntPtr.Zero) return;

        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);

        RegisterHotKey(_hwnd, ID_TOGGLE, MOD_CONTROL | MOD_SHIFT, VK_F9);
        RegisterHotKey(_hwnd, ID_CYCLE_PRESET, MOD_CONTROL | MOD_SHIFT, VK_F10);
        RegisterHotKey(_hwnd, ID_STEP_UP, MOD_CONTROL | MOD_SHIFT, VK_UP);
        RegisterHotKey(_hwnd, ID_STEP_DOWN, MOD_CONTROL | MOD_SHIFT, VK_DOWN);

        // Install lightweight LL keyboard hook to detect Shift + P + X in-app & in-game
        _llProc = KeyboardHookCallback;
        using var curProc = Process.GetCurrentProcess();
        using var curMod = curProc.MainModule;
        IntPtr hMod = curMod != null ? GetModuleHandleW(curMod.ModuleName) : IntPtr.Zero;
        _llHook = SetWindowsHookExW(WH_KEYBOARD_LL, _llProc, hMod, 0);
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            bool isDown = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
            bool isUp = msg == WM_KEYUP || msg == WM_SYSKEYUP;

            if (isDown || isUp)
            {
                var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                uint vk = info.vkCode;

                if (vk == VK_P) _pDown = isDown;
                else if (vk == VK_X) _xDown = isDown;

                bool shiftHeld = (GetAsyncKeyState((int)VK_SHIFT) & 0x8000) != 0 ||
                                 (GetAsyncKeyState((int)VK_LSHIFT) & 0x8000) != 0 ||
                                 (GetAsyncKeyState((int)VK_RSHIFT) & 0x8000) != 0;

                if (shiftHeld && _pDown && _xDown)
                {
                    if (!_chordLatched)
                    {
                        _chordLatched = true;
                        _dispatcher?.BeginInvoke(() => ToggleOverlayChord?.Invoke());
                    }
                }
                else if (!_pDown || !_xDown || !shiftHeld)
                {
                    _chordLatched = false;
                }
            }
        }
        return CallNextHookEx(_llHook, nCode, wParam, lParam);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            switch (id)
            {
                case ID_TOGGLE:
                    ToggleLimiter?.Invoke();
                    handled = true;
                    break;
                case ID_STEP_UP:
                    StepFpsUp?.Invoke();
                    handled = true;
                    break;
                case ID_STEP_DOWN:
                    StepFpsDown?.Invoke();
                    handled = true;
                    break;
                case ID_CYCLE_PRESET:
                    CyclePreset?.Invoke();
                    handled = true;
                    break;
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_llHook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_llHook);
            _llHook = IntPtr.Zero;
        }
        if (_hwnd != IntPtr.Zero)
        {
            UnregisterHotKey(_hwnd, ID_TOGGLE);
            UnregisterHotKey(_hwnd, ID_CYCLE_PRESET);
            UnregisterHotKey(_hwnd, ID_STEP_UP);
            UnregisterHotKey(_hwnd, ID_STEP_DOWN);
            _hwnd = IntPtr.Zero;
        }
        _source?.RemoveHook(WndProc);
        _source = null;
    }
}
