// C:\Users\yusuf\.gemini\antigravity\scratch\pacerX\src\pacerX.App\Native\Win32Injector.cs
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace PacerX.Native;

public sealed class ProcessEntryInfo
{
    public int Pid { get; init; }
    public string Name { get; init; } = "";
    public string ExePath { get; init; } = "";
    public string WindowTitle { get; init; } = "";
    public bool Is64Bit { get; init; }
    public bool AccessLimited { get; init; }
    public string DetectedApis { get; init; } = "";
    public bool HasGraphicsApi { get; init; }
    public bool IsHooked { get; init; }

    public string ArchLabel => AccessLimited ? "admin?" : (Is64Bit ? "x64" : "x86");
    public string SubLabel
    {
        get
        {
            string folder = "";
            if (!string.IsNullOrEmpty(ExePath))
            {
                string? dir = Path.GetFileName(Path.GetDirectoryName(ExePath));
                if (!string.IsNullOrWhiteSpace(dir)) folder = dir;
            }
            if (!string.IsNullOrWhiteSpace(DetectedApis) && !string.IsNullOrWhiteSpace(folder))
                return $"{DetectedApis} · {folder}";
            if (!string.IsNullOrWhiteSpace(DetectedApis))
                return DetectedApis;
            if (!string.IsNullOrWhiteSpace(WindowTitle))
                return WindowTitle;
            return string.IsNullOrWhiteSpace(folder) ? "Running" : folder;
        }
    }
}

public static class Win32Injector
{
    private const uint PROCESS_CREATE_THREAD = 0x0002;
    private const uint PROCESS_QUERY_INFORMATION = 0x0400;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint PROCESS_VM_OPERATION = 0x0008;
    private const uint PROCESS_VM_WRITE = 0x0020;
    private const uint PROCESS_VM_READ = 0x0010;

    private const uint MEM_COMMIT = 0x1000;
    private const uint MEM_RESERVE = 0x2000;
    private const uint MEM_RELEASE = 0x8000;
    private const uint PAGE_READWRITE = 0x04;

    private const uint TH32CS_SNAPMODULE = 0x00000008;
    private const uint TH32CS_SNAPMODULE32 = 0x00000010;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct WIN32_RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out WIN32_RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsWow64Process(IntPtr hProcess, out bool wow64Process);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, nuint dwSize, uint flAllocationType, uint flProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, nuint dwSize, uint dwFreeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, nuint nSize, out nuint lpNumberOfBytesWritten);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, nuint nSize, out nuint lpNumberOfBytesRead);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(string lpModuleName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateRemoteThread(
        IntPtr hProcess, IntPtr lpThreadAttributes, nuint dwStackSize,
        IntPtr lpStartAddress, IntPtr lpParameter, uint dwCreationFlags, out uint lpThreadId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, int th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Module32FirstW(IntPtr hSnapshot, ref MODULEENTRY32W lpme);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Module32NextW(IntPtr hSnapshot, ref MODULEENTRY32W lpme);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MODULEENTRY32W
    {
        public uint dwSize;
        public uint th32ModuleID;
        public uint th32ProcessID;
        public uint GlblcntUsage;
        public uint ProccntUsage;
        public IntPtr modBaseAddr;
        public uint modBaseSize;
        public IntPtr hModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExePath;
    }

    private static Dictionary<int, string> GetVisibleWindowsByPid()
    {
        var map = new Dictionary<int, string>();
        var sb = new StringBuilder(256);
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid <= 4) return true;
            sb.Clear();
            GetWindowTextW(hwnd, sb, sb.Capacity);
            string title = sb.ToString().Trim();
            if (!map.TryGetValue((int)pid, out string? existing) ||
                (string.IsNullOrEmpty(existing) && !string.IsNullOrEmpty(title)))
            {
                map[(int)pid] = title;
            }
            return true;
        }, IntPtr.Zero);
        return map;
    }

    public static (int Pid, System.Windows.Rect? WindowBounds, ProcessEntryInfo? ProcessInfo) GetForegroundTargetInfo()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return (0, null, null);

        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid <= 4) return (0, null, null);

        System.Windows.Rect? bounds = null;
        if (GetWindowRect(hwnd, out var r) && (r.Right - r.Left) > 100 && (r.Bottom - r.Top) > 100)
        {
            bounds = new System.Windows.Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        }

        return ((int)pid, bounds, GetProcessEntryById((int)pid));
    }

    public static System.Windows.Rect? GetProcessWindowBounds(int pid)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out uint wpid);
            if ((int)wpid == pid)
            {
                if (GetWindowRect(hwnd, out var r) && (r.Right - r.Left) >= 200 && (r.Bottom - r.Top) >= 150)
                {
                    found = hwnd;
                    return false;
                }
            }
            return true;
        }, IntPtr.Zero);

        if (found != IntPtr.Zero && GetWindowRect(found, out var wr))
            return new System.Windows.Rect(wr.Left, wr.Top, wr.Right - wr.Left, wr.Bottom - wr.Top);
        return null;
    }

    public static ProcessEntryInfo? GetProcessEntryById(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            var visibleWindows = GetVisibleWindowsByPid();
            return BuildProcessEntry(proc, visibleWindows);
        }
        catch
        {
            return null;
        }
    }

    private static ProcessEntryInfo? BuildProcessEntry(Process proc, Dictionary<int, string> visibleWindows)
    {
        string name = proc.ProcessName;
        bool hasVisibleWin = visibleWindows.TryGetValue(proc.Id, out string? winTitle);
        string title = !string.IsNullOrWhiteSpace(winTitle) ? winTitle : "";
        if (string.IsNullOrEmpty(title))
        {
            try { title = proc.MainWindowTitle; } catch { }
        }

        bool limited = false;
        IntPtr hProc = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, proc.Id);
        if (hProc == IntPtr.Zero)
        {
            hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, proc.Id);
            limited = true;
        }

        bool is64 = true;
        string exePath = "";
        var apis = new List<string>(4);
        bool hooked = false;

        if (hProc != IntPtr.Zero)
        {
            try
            {
                if (Environment.Is64BitOperatingSystem && IsWow64Process(hProc, out bool wow64))
                    is64 = !wow64;
                else
                    is64 = Environment.Is64BitProcess;

                var pathSb = new StringBuilder(512);
                uint pathLen = (uint)pathSb.Capacity;
                if (QueryFullProcessImageNameW(hProc, 0, pathSb, ref pathLen))
                    exePath = pathSb.ToString();

                if (!limited)
                    ScanGraphicsModules(proc.Id, apis, out hooked);
            }
            finally
            {
                CloseHandle(hProc);
            }
        }

        bool hasApi = apis.Count > 0;
        string apiLabel = hasApi
            ? string.Join(" · ", apis)
            : (limited && hProc == IntPtr.Zero ? "Protected (Run as Admin)" :
               (limited ? "Elevated (Run as Admin)" : (hasVisibleWin ? "Windowed" : "Process")));

        return new ProcessEntryInfo
        {
            Pid = proc.Id,
            Name = name + ".exe",
            ExePath = exePath,
            WindowTitle = title,
            Is64Bit = is64,
            AccessLimited = limited && hProc == IntPtr.Zero,
            DetectedApis = apiLabel,
            HasGraphicsApi = hasApi,
            IsHooked = hooked
        };
    }

    public static List<ProcessEntryInfo> EnumerateTargetProcesses(bool appsAndGamesOnly)
    {
        int selfPid = Environment.ProcessId;
        var results = new List<ProcessEntryInfo>();
        var visibleWindows = GetVisibleWindowsByPid();
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.Id <= 4 || proc.Id == selfPid) continue;
                string name = proc.ProcessName;

                if (appsAndGamesOnly && IsSystemNoiseProcess(name))
                    continue;

                bool hasVisibleWin = visibleWindows.TryGetValue(proc.Id, out string? winTitle);
                string title = !string.IsNullOrWhiteSpace(winTitle) ? winTitle : "";
                if (string.IsNullOrEmpty(title))
                {
                    try { title = proc.MainWindowTitle; } catch { }
                }

                bool limited = false;
                IntPtr hProc = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, proc.Id);
                if (hProc == IntPtr.Zero)
                {
                    hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, proc.Id);
                    limited = true;
                }

                bool is64 = true;
                string exePath = "";
                var apis = new List<string>(4);
                bool hooked = false;

                if (hProc != IntPtr.Zero)
                {
                    try
                    {
                        if (Environment.Is64BitOperatingSystem && IsWow64Process(hProc, out bool wow64))
                            is64 = !wow64;
                        else
                            is64 = Environment.Is64BitProcess;

                        var pathSb = new StringBuilder(512);
                        uint pathLen = (uint)pathSb.Capacity;
                        if (QueryFullProcessImageNameW(hProc, 0, pathSb, ref pathLen))
                            exePath = pathSb.ToString();

                        if (!limited)
                            ScanGraphicsModules(proc.Id, apis, out hooked);
                    }
                    finally
                    {
                        CloseHandle(hProc);
                    }
                }

                bool hasApi = apis.Count > 0;
                bool isUserApp = !string.IsNullOrEmpty(exePath) &&
                                 !exePath.StartsWith(winDir, StringComparison.OrdinalIgnoreCase);

                if (appsAndGamesOnly && !hasApi && !hasVisibleWin && !isUserApp)
                    continue;

                string apiLabel = hasApi
                    ? string.Join(" · ", apis)
                    : (limited && hProc == IntPtr.Zero ? "Protected (Run as Admin)" :
                       (limited ? "Elevated (Run as Admin)" : (hasVisibleWin ? "Windowed" : "Process")));

                results.Add(new ProcessEntryInfo
                {
                    Pid = proc.Id,
                    Name = name + ".exe",
                    ExePath = exePath,
                    WindowTitle = title,
                    Is64Bit = is64,
                    AccessLimited = limited && hProc == IntPtr.Zero,
                    DetectedApis = apiLabel,
                    HasGraphicsApi = hasApi,
                    IsHooked = hooked
                });
            }
            catch
            {
                // Skip exited processes
            }
            finally
            {
                proc.Dispose();
            }
        }

        results.Sort((a, b) =>
        {
            int c = b.IsHooked.CompareTo(a.IsHooked);
            if (c != 0) return c;
            c = b.HasGraphicsApi.CompareTo(a.HasGraphicsApi);
            if (c != 0) return c;
            bool aWin = !string.IsNullOrWhiteSpace(a.WindowTitle);
            bool bWin = !string.IsNullOrWhiteSpace(b.WindowTitle);
            c = bWin.CompareTo(aWin);
            if (c != 0) return c;
            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        return results;
    }

    private static bool IsSystemNoiseProcess(string name)
    {
        return string.Equals(name, "svchost", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "conhost", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "csrss", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "lsass", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "services", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "smss", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "wininit", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "winlogon", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "dwm", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "fontdrvhost", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "sihost", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "ctfmon", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "taskhostw", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "RuntimeBroker", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "dllhost", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "TextInputHost", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "ShellExperienceHost", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "SearchHost", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "CrossDeviceResume", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "WmiPrvSE", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "AggregatorHost", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "audiodg", StringComparison.OrdinalIgnoreCase);
    }

    private static void ScanGraphicsModules(int pid, List<string> apis, out bool isHooked)
    {
        isHooked = false;
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return;

        bool hasDxgi = false, hasD3d11 = false, hasD3d12 = false, hasD3d9 = false, hasGl = false, hasVk = false, hasSdl = false;
        try
        {
            var me = new MODULEENTRY32W { dwSize = (uint)Marshal.SizeOf<MODULEENTRY32W>() };
            if (Module32FirstW(snap, ref me))
            {
                do
                {
                    string mod = me.szModule;
                    if (mod.Equals("d3d12.dll", StringComparison.OrdinalIgnoreCase)) hasD3d12 = true;
                    else if (mod.Equals("d3d11.dll", StringComparison.OrdinalIgnoreCase)) hasD3d11 = true;
                    else if (mod.Equals("dxgi.dll", StringComparison.OrdinalIgnoreCase)) hasDxgi = true;
                    else if (mod.Equals("d3d9.dll", StringComparison.OrdinalIgnoreCase)) hasD3d9 = true;
                    else if (mod.Equals("opengl32.dll", StringComparison.OrdinalIgnoreCase)) hasGl = true;
                    else if (mod.Equals("vulkan-1.dll", StringComparison.OrdinalIgnoreCase)) hasVk = true;
                    else if (mod.StartsWith("SDL", StringComparison.OrdinalIgnoreCase)) hasSdl = true;
                    else if (mod.StartsWith("pacerX_hook", StringComparison.OrdinalIgnoreCase)) isHooked = true;
                }
                while (Module32NextW(snap, ref me));
            }
        }
        finally
        {
            CloseHandle(snap);
        }

        if (hasVk) apis.Add("Vulkan");
        if (hasD3d12) apis.Add("D3D12");
        if (hasD3d11) apis.Add("D3D11");
        if (hasDxgi && !hasD3d11 && !hasD3d12) apis.Add("DXGI");
        if (hasD3d9) apis.Add("D3D9");
        if (hasGl) apis.Add("OpenGL");
        if (hasSdl && apis.Count == 0) apis.Add("SDL");
    }

    public static bool IsModuleLoaded(int pid, string moduleName)
    {
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return false;
        try
        {
            var me = new MODULEENTRY32W { dwSize = (uint)Marshal.SizeOf<MODULEENTRY32W>() };
            if (Module32FirstW(snap, ref me))
            {
                do
                {
                    if (me.szModule.Equals(moduleName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                while (Module32NextW(snap, ref me));
            }
        }
        finally
        {
            CloseHandle(snap);
        }
        return false;
    }

    public static (bool Success, string Message) InjectDll(int pid, string dllPath)
    {
        if (!File.Exists(dllPath))
            return (false, $"Hook DLL not found: {dllPath}");

        string dllName = Path.GetFileName(dllPath);
        if (IsModuleLoaded(pid, dllName))
            return (true, $"{dllName} is already loaded in PID {pid}; re-attached IPC.");

        uint access = PROCESS_CREATE_THREAD | PROCESS_QUERY_INFORMATION | PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ;
        IntPtr hProc = OpenProcess(access, false, pid);
        if (hProc == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            return (false, $"OpenProcess failed (Win32 {err}: {new Win32Exception(err).Message}). Try running pacerX as Administrator.");
        }

        try
        {
            bool targetIs64 = true;
            if (Environment.Is64BitOperatingSystem && IsWow64Process(hProc, out bool wow64))
                targetIs64 = !wow64;

            IntPtr loadLibAddr;
            if (targetIs64 == Environment.Is64BitProcess)
            {
                IntPtr hK32 = GetModuleHandleW("kernel32.dll");
                loadLibAddr = GetProcAddress(hK32, "LoadLibraryW");
            }
            else if (!targetIs64 && Environment.Is64BitProcess)
            {
                loadLibAddr = ResolveRemoteExport32(hProc, pid, "kernel32.dll", "LoadLibraryW");
            }
            else
            {
                return (false, "Cannot inject 64-bit process from a 32-bit host.");
            }

            if (loadLibAddr == IntPtr.Zero)
                return (false, "Failed to resolve LoadLibraryW in target process.");

            byte[] pathBytes = Encoding.Unicode.GetBytes(dllPath + "\0");
            IntPtr remoteMem = VirtualAllocEx(hProc, IntPtr.Zero, (nuint)pathBytes.Length, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (remoteMem == IntPtr.Zero)
                return (false, $"VirtualAllocEx failed (Win32 {Marshal.GetLastWin32Error()}).");

            try
            {
                if (!WriteProcessMemory(hProc, remoteMem, pathBytes, (nuint)pathBytes.Length, out _))
                    return (false, $"WriteProcessMemory failed (Win32 {Marshal.GetLastWin32Error()}).");

                IntPtr hThread = CreateRemoteThread(hProc, IntPtr.Zero, 0, loadLibAddr, remoteMem, 0, out _);
                if (hThread == IntPtr.Zero)
                    return (false, $"CreateRemoteThread failed (Win32 {Marshal.GetLastWin32Error()}).");

                try
                {
                    WaitForSingleObject(hThread, 5000);
                }
                finally
                {
                    CloseHandle(hThread);
                }

                return (true, $"Injected {Path.GetFileName(dllPath)} into PID {pid}.");
            }
            finally
            {
                VirtualFreeEx(hProc, remoteMem, 0, MEM_RELEASE);
            }
        }
        finally
        {
            CloseHandle(hProc);
        }
    }

    private static IntPtr ResolveRemoteExport32(IntPtr hProc, int pid, string moduleName, string exportName)
    {
        IntPtr modBase = IntPtr.Zero;
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return IntPtr.Zero;
        try
        {
            var me = new MODULEENTRY32W { dwSize = (uint)Marshal.SizeOf<MODULEENTRY32W>() };
            if (Module32FirstW(snap, ref me))
            {
                do
                {
                    if (me.szModule.Equals(moduleName, StringComparison.OrdinalIgnoreCase) &&
                        me.szExePath.Contains("SysWOW64", StringComparison.OrdinalIgnoreCase))
                    {
                        modBase = me.modBaseAddr;
                        break;
                    }
                }
                while (Module32NextW(snap, ref me));
            }
        }
        finally
        {
            CloseHandle(snap);
        }

        if (modBase == IntPtr.Zero) return IntPtr.Zero;

        byte[] header = new byte[4096];
        if (!ReadProcessMemory(hProc, modBase, header, (nuint)header.Length, out _)) return IntPtr.Zero;
        int e_lfanew = BitConverter.ToInt32(header, 0x3C);
        if (e_lfanew <= 0 || e_lfanew + 0x78 + 8 >= header.Length) return IntPtr.Zero;

        uint exportRva = BitConverter.ToUInt32(header, e_lfanew + 0x78);
        if (exportRva == 0) return IntPtr.Zero;

        byte[] expDir = new byte[40];
        if (!ReadProcessMemory(hProc, IntPtr.Add(modBase, (int)exportRva), expDir, 40, out _)) return IntPtr.Zero;

        uint numNames = BitConverter.ToUInt32(expDir, 24);
        uint addrFuncsRva = BitConverter.ToUInt32(expDir, 28);
        uint addrNamesRva = BitConverter.ToUInt32(expDir, 32);
        uint addrOrdsRva = BitConverter.ToUInt32(expDir, 36);

        byte[] nameRvas = new byte[numNames * 4];
        byte[] ords = new byte[numNames * 2];
        if (!ReadProcessMemory(hProc, IntPtr.Add(modBase, (int)addrNamesRva), nameRvas, (nuint)nameRvas.Length, out _)) return IntPtr.Zero;
        if (!ReadProcessMemory(hProc, IntPtr.Add(modBase, (int)addrOrdsRva), ords, (nuint)ords.Length, out _)) return IntPtr.Zero;

        byte[] nameBuf = new byte[64];
        for (uint i = 0; i < numNames; i++)
        {
            uint rva = BitConverter.ToUInt32(nameRvas, (int)(i * 4));
            if (!ReadProcessMemory(hProc, IntPtr.Add(modBase, (int)rva), nameBuf, (nuint)nameBuf.Length, out _)) continue;
            int nul = Array.IndexOf(nameBuf, (byte)0);
            string fn = Encoding.ASCII.GetString(nameBuf, 0, nul >= 0 ? nul : nameBuf.Length);
            if (fn == exportName)
            {
                ushort ord = BitConverter.ToUInt16(ords, (int)(i * 2));
                byte[] fnRvaBuf = new byte[4];
                if (!ReadProcessMemory(hProc, IntPtr.Add(modBase, (int)(addrFuncsRva + ord * 4)), fnRvaBuf, 4, out _)) return IntPtr.Zero;
                uint fnRva = BitConverter.ToUInt32(fnRvaBuf, 0);
                return IntPtr.Add(modBase, (int)fnRva);
            }
        }
        return IntPtr.Zero;
    }
}
