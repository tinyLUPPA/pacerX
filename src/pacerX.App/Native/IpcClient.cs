// C:\Users\yusuf\.gemini\antigravity\scratch\pacerX\src\pacerX.App\Native\IpcClient.cs
using System;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;

namespace PacerX.Native;

public enum PacingMode : int
{
    Hybrid = 0,
    PureSpin = 1,
    Coarse = 2
}

[Flags]
public enum HookedApiFlags : uint
{
    None = 0,
    Dxgi = 1 << 0,
    D3d9 = 1 << 1,
    OpenGl = 1 << 2,
    Vulkan = 1 << 3
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public unsafe struct PacerXSharedStateNative
{
    public uint Magic;
    public uint Version;
    public uint Pid;
    public uint Is64Bit;

    public int Enabled;
    public int UnloadRequested;
    public int PacingMode;
    public int SpinLeadUs;
    public double TargetFps;

    public ulong FrameCount;
    public uint HookedApisMask;
    public uint ActiveApi;
    public uint LastSwapInterval;
    public uint Reserved0;

    public double LastFrametimeUs;
    public double LastRenderTimeUs;
    public double LastWaitTimeUs;
    public double AvgFrametimeUs;
    public double JitterStdDevUs;

    public uint RingWriteIndex;
    public uint RingCapacity;
    public fixed float FrametimeRingMs[256];
    public fixed float RenderTimeRingMs[256];

    public fixed byte HookLog[512];
}

public sealed class TelemetrySnapshot
{
    public ulong FrameCount { get; init; }
    public HookedApiFlags HookedApis { get; init; }
    public uint ActiveApi { get; init; }
    public uint LastSwapInterval { get; init; }
    public double LastFrametimeMs { get; init; }
    public double LastRenderTimeMs { get; init; }
    public double LastWaitTimeMs { get; init; }
    public double AvgFrametimeMs { get; init; }
    public double JitterStdDevMs { get; init; }
    public double CurrentFps => AvgFrametimeMs > 0.01 ? 1000.0 / AvgFrametimeMs : 0.0;
    public double OnePercentLowFps { get; init; }
    public float[] FrametimesMs { get; init; } = Array.Empty<float>();
    public float[] RenderTimesMs { get; init; } = Array.Empty<float>();
    public string HookLog { get; init; } = "";
}

public sealed class IpcClient : IDisposable
{
    private const uint Magic = 0x50435258u;
    private const uint Version = 1u;

    private MemoryMappedFile? _mmf;
    private MemoryMappedViewAccessor? _accessor;
    private unsafe PacerXSharedStateNative* _ptr;
    private int _pid;

    public bool IsConnected => _mmf != null && _accessor != null;
    public int ConnectedPid => _pid;

    public unsafe void OpenOrCreate(int pid, bool is64Bit, double targetFps, PacingMode mode, int spinLeadUs, bool enabled)
    {
        Close();
        _pid = pid;
        string name = $"Local\\pacerX_IPC_{pid}";
        int size = Marshal.SizeOf<PacerXSharedStateNative>();

        _mmf = MemoryMappedFile.CreateOrOpen(name, size, MemoryMappedFileAccess.ReadWrite);
        _accessor = _mmf.CreateViewAccessor(0, size, MemoryMappedFileAccess.ReadWrite);

        byte* rawPtr = null;
        _accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref rawPtr);
        _ptr = (PacerXSharedStateNative*)rawPtr;

        if (_ptr->Magic != Magic)
        {
            new Span<byte>(_ptr, size).Clear();
            _ptr->Magic = Magic;
            _ptr->Version = Version;
            _ptr->Pid = (uint)pid;
            _ptr->Is64Bit = is64Bit ? 1u : 0u;
            _ptr->RingCapacity = 256;
        }

        _ptr->UnloadRequested = 0;
        _ptr->Enabled = enabled ? 1 : 0;
        _ptr->PacingMode = (int)mode;
        _ptr->SpinLeadUs = spinLeadUs;
        _ptr->TargetFps = targetFps;
    }

    public unsafe void UpdateControls(double targetFps, PacingMode mode, int spinLeadUs, bool enabled)
    {
        if (_ptr == null) return;
        _ptr->TargetFps = targetFps;
        _ptr->PacingMode = (int)mode;
        _ptr->SpinLeadUs = spinLeadUs;
        _ptr->Enabled = enabled ? 1 : 0;
    }

    public unsafe void RequestUnload()
    {
        if (_ptr != null)
        {
            _ptr->UnloadRequested = 1;
        }
    }

    public unsafe TelemetrySnapshot? ReadTelemetry()
    {
        if (_ptr == null) return null;

        uint writeIdx = _ptr->RingWriteIndex;
        const int cap = 256;
        var ft = new float[cap];
        var rt = new float[cap];

        int validCount = (int)Math.Min(writeIdx, (uint)cap);
        int start = (int)(writeIdx >= cap ? writeIdx - cap : 0);
        for (int i = 0; i < validCount; i++)
        {
            int idx = (start + i) % cap;
            ft[i] = _ptr->FrametimeRingMs[idx];
            rt[i] = _ptr->RenderTimeRingMs[idx];
        }

        // Compute 1% low from slowest frames in the 256-sample window
        double onePctLow = 0.0;
        if (validCount >= 10)
        {
            var sorted = new float[validCount];
            Array.Copy(ft, sorted, validCount);
            Array.Sort(sorted);
            int tailCount = Math.Max(1, validCount / 100 + 1);
            double sumSlow = 0;
            for (int i = validCount - tailCount; i < validCount; i++)
                sumSlow += sorted[i];
            double avgSlowMs = sumSlow / tailCount;
            if (avgSlowMs > 0.01) onePctLow = 1000.0 / avgSlowMs;
        }

        int logLen = 0;
        while (logLen < 511 && _ptr->HookLog[logLen] != 0) logLen++;
        string log = logLen > 0 ? Encoding.ASCII.GetString(new ReadOnlySpan<byte>(_ptr->HookLog, logLen)) : "";

        return new TelemetrySnapshot
        {
            FrameCount = _ptr->FrameCount,
            HookedApis = (HookedApiFlags)_ptr->HookedApisMask,
            ActiveApi = _ptr->ActiveApi,
            LastSwapInterval = _ptr->LastSwapInterval,
            LastFrametimeMs = _ptr->LastFrametimeUs / 1000.0,
            LastRenderTimeMs = _ptr->LastRenderTimeUs / 1000.0,
            LastWaitTimeMs = _ptr->LastWaitTimeUs / 1000.0,
            AvgFrametimeMs = _ptr->AvgFrametimeUs / 1000.0,
            JitterStdDevMs = _ptr->JitterStdDevUs / 1000.0,
            OnePercentLowFps = onePctLow,
            FrametimesMs = validCount > 0 ? ft[..validCount] : Array.Empty<float>(),
            RenderTimesMs = validCount > 0 ? rt[..validCount] : Array.Empty<float>(),
            HookLog = log
        };
    }

    public unsafe void Close()
    {
        if (_accessor != null)
        {
            if (_ptr != null)
            {
                _accessor.SafeMemoryMappedViewHandle.ReleasePointer();
                _ptr = null;
            }
            _accessor.Dispose();
            _accessor = null;
        }
        _mmf?.Dispose();
        _mmf = null;
        _pid = 0;
    }

    public void Dispose() => Close();
}
