// C:\Users\yusuf\.gemini\antigravity\scratch\pacerX\src\pacerX.App\MainWindow.xaml.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PacerX.Native;
using PacerX.Services;

namespace PacerX;

public partial class MainWindow : Window
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly IpcClient _ipc = new();
    private readonly ProfileService _profiles = new();
    private readonly GlobalHotkeyService _hotkeys = new();
    private readonly OverlaySettings _overlaySettings;
    private OverlayWindow? _overlay;
    private readonly DispatcherTimer _telemetryTimer;
    private readonly DispatcherTimer _processPollTimer;

    private List<ProcessEntryInfo> _allProcesses = new();
    private ProcessEntryInfo? _attachedTarget;
    private bool _suppressControlEvents = true;
    private readonly double[] _cyclePresets = { 60.0, 120.0, 144.0, 240.0, 0.0 };
    private int _cycleIdx = 0;

    public MainWindow()
    {
        InitializeComponent();
        _overlaySettings = OverlaySettings.Load();

        _telemetryTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _telemetryTimer.Tick += TelemetryTimer_Tick;

        _processPollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(2.5)
        };
        _processPollTimer.Tick += ProcessPollTimer_Tick;

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
        }

        _hotkeys.Attach(this);
        _hotkeys.ToggleLimiter += () =>
        {
            TglLimiterEnabled.IsChecked = !(TglLimiterEnabled.IsChecked ?? true);
        };
        _hotkeys.StepFpsUp += () => SetFpsValue(Math.Min(300.0, SldFps.Value + 5.0));
        _hotkeys.StepFpsDown += () => SetFpsValue(Math.Max(20.0, SldFps.Value - 5.0));
        _hotkeys.CyclePreset += () =>
        {
            _cycleIdx = (_cycleIdx + 1) % _cyclePresets.Length;
            double v = _cyclePresets[_cycleIdx];
            if (v <= 0.0)
            {
                TglLimiterEnabled.IsChecked = false;
            }
            else
            {
                TglLimiterEnabled.IsChecked = true;
                SetFpsValue(v);
            }
        };

        _hotkeys.ToggleOverlayChord += HandleOverlayShortcutChord;

        _suppressControlEvents = true;
        CmbOverlayPosition.SelectedIndex = (int)_overlaySettings.Position;
        SldOverlayTransparency.Value = Math.Clamp(_overlaySettings.TransparencyPercent, 1, 100);
        TxtOverlayTransparency.Text = $"{_overlaySettings.TransparencyPercent}%";
        ChkOverlayClickThrough.IsChecked = _overlaySettings.ClickThrough;

        _suppressControlEvents = false;
        UpdateFpsLabels(SldFps.Value);
        _ = RefreshProcessesAsync();
        _telemetryTimer.Start();
        _processPollTimer.Start();
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _telemetryTimer.Stop();
        _processPollTimer.Stop();
        _hotkeys.Dispose();
        _overlay?.Close();
        _overlay = null;
        _ipc.Dispose();
    }

    private async Task RefreshProcessesAsync()
    {
        bool graphicsOnly = ChkGraphicsOnly.IsChecked == true;
        var list = await Task.Run(() => Win32Injector.EnumerateTargetProcesses(graphicsOnly));
        _allProcesses = list;
        ApplyProcessFilter();

        if (ChkAutoAttach.IsChecked == true && _attachedTarget == null)
        {
            foreach (var p in list)
            {
                var prof = _profiles.Get(p.Name);
                if (prof != null && prof.AutoAttach && p.HasGraphicsApi)
                {
                    AttachToProcess(p, prof);
                    break;
                }
            }
        }
    }

    private void ApplyProcessFilter()
    {
        string q = (TxtProcSearch.Text ?? "").Trim();
        int? prevPid = (LstProcesses.SelectedItem as ProcessEntryInfo)?.Pid;

        var filtered = new List<ProcessEntryInfo>();
        foreach (var p in _allProcesses)
        {
            if (string.IsNullOrEmpty(q) ||
                p.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.ExePath.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.WindowTitle.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                p.Pid.ToString().Contains(q, StringComparison.Ordinal))
            {
                filtered.Add(p);
            }
        }

        LstProcesses.ItemsSource = filtered;
        if (prevPid.HasValue)
        {
            foreach (var item in filtered)
            {
                if (item.Pid == prevPid.Value)
                {
                    LstProcesses.SelectedItem = item;
                    break;
                }
            }
        }
    }

    private void AttachToProcess(ProcessEntryInfo target, GameProfile? profileOverride = null)
    {
        var prof = profileOverride ?? _profiles.Get(target.Name);
        if (prof != null)
        {
            _suppressControlEvents = true;
            SldFps.Value = Math.Clamp(prof.TargetFps, 20.0, 300.0);
            TxtFpsInput.Text = prof.TargetFps.ToString("0.##", CultureInfo.InvariantCulture);
            CmbPacingMode.SelectedIndex = (int)prof.Mode;
            SldSpinLead.Value = Math.Clamp(prof.SpinLeadUs, 100, 2500);
            TglLimiterEnabled.IsChecked = prof.Enabled;
            _hotkeys.ToggleOverlayChord += HandleOverlayShortcutChord;

        _suppressControlEvents = true;
        CmbOverlayPosition.SelectedIndex = (int)_overlaySettings.Position;
        SldOverlayTransparency.Value = Math.Clamp(_overlaySettings.TransparencyPercent, 1, 100);
        TxtOverlayTransparency.Text = $"{_overlaySettings.TransparencyPercent}%";
        ChkOverlayClickThrough.IsChecked = _overlaySettings.ClickThrough;

        _suppressControlEvents = false;
            UpdateFpsLabels(SldFps.Value);
        }

        string baseDir = AppContext.BaseDirectory;
        string dllName = target.Is64Bit ? "pacerX_hook64.dll" : "pacerX_hook32.dll";
        string dllPath = Path.Combine(baseDir, dllName);

        _ipc.OpenOrCreate(
            target.Pid,
            target.Is64Bit,
            GetActiveFpsTarget(),
            GetSelectedMode(),
            (int)SldSpinLead.Value,
            TglLimiterEnabled.IsChecked == true);

        if (!target.IsHooked)
        {
            var (ok, msg) = Win32Injector.InjectDll(target.Pid, dllPath);
            TxtHookLog.Text = msg;
            if (!ok)
            {
                _ipc.Close();
                if (msg.Contains("Access is denied", StringComparison.OrdinalIgnoreCase) || msg.Contains("Win32 5", StringComparison.OrdinalIgnoreCase))
                {
                    var ans = MessageBox.Show(
                        this,
                        $"{msg}\n\nRelaunch pacerX as Administrator to attach to elevated processes?",
                        "pacerX Elevation Required",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);
                    if (ans == MessageBoxResult.Yes)
                    {
                        try
                        {
                            string? exe = Environment.ProcessPath;
                            if (!string.IsNullOrEmpty(exe))
                            {
                                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
                                Close();
                            }
                        }
                        catch { }
                    }
                    return;
                }
                MessageBox.Show(this, msg, "pacerX Injection", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }
        else
        {
            TxtHookLog.Text = $"Re-attached live IPC to {target.Name} (PID {target.Pid}).";
        }

        _attachedTarget = target;
        TxtTargetTitle.Text = $"{target.Name} (PID {target.Pid} · {target.ArchLabel})";
        TxtTargetSub.Text = string.IsNullOrWhiteSpace(target.WindowTitle)
            ? "Presentation-edge swapchain monitor active"
            : target.WindowTitle;
        BtnDetach.IsEnabled = true;

        bool active = TglLimiterEnabled.IsChecked == true;
        StatusDot.Fill = new SolidColorBrush(active ? Color.FromRgb(34, 197, 94) : Color.FromRgb(245, 158, 11));
        TxtGlobalStatus.Text = active ? $"Pacing {target.Name}" : $"Bypassed ({target.Name})";
        _ = RefreshProcessesAsync();
    }

    private void TelemetryTimer_Tick(object? sender, EventArgs e)
    {
        if (_attachedTarget == null || !_ipc.IsConnected) return;

        try
        {
            using var proc = Process.GetProcessById(_attachedTarget.Pid);
            if (proc.HasExited)
            {
                HandleTargetDisconnected("Target process exited.");
                return;
            }
        }
        catch
        {
            HandleTargetDisconnected("Target process closed.");
            return;
        }

        var snap = _ipc.ReadTelemetry();
        if (snap == null) return;

        bool active = TglLimiterEnabled.IsChecked == true;
        FrametimeGraph.UpdateData(snap.FrametimesMs, snap.RenderTimesMs, GetActiveFpsTarget(), active);

        KpiFps.Text = snap.CurrentFps > 0.1 ? $"{snap.CurrentFps:0.0}" : "--";
        KpiOnePct.Text = snap.OnePercentLowFps > 0.1 ? $"1% low: {snap.OnePercentLowFps:0.0}" : "1% low: --";
        KpiFrametime.Text = snap.AvgFrametimeMs > 0.01 ? $"{snap.AvgFrametimeMs:0.00} ms" : "-- ms";
        KpiJitter.Text = snap.FrameCount > 5 ? $"{snap.JitterStdDevMs:0.000} ms" : "-- ms";
        KpiRenderWait.Text = snap.FrameCount > 2
            ? $"{snap.LastRenderTimeMs:0.0} / {snap.LastWaitTimeMs:0.0} ms"
            : "-- / -- ms";

        TxtFrameCounter.Text = $"Frames: {snap.FrameCount:N0}";

        string apiLabel = snap.ActiveApi switch
        {
            (uint)HookedApiFlags.Dxgi => "DXGI (D3D10/11/12)",
            (uint)HookedApiFlags.D3d9 => "Direct3D 9",
            (uint)HookedApiFlags.OpenGl => "OpenGL",
            (uint)HookedApiFlags.Vulkan => "Vulkan",
            _ => snap.HookedApis != HookedApiFlags.None ? snap.HookedApis.ToString() : "Waiting for Present()..."
        };
        BadgeApi.Visibility = Visibility.Visible;
        TxtActiveApi.Text = apiLabel;

        if (!string.IsNullOrWhiteSpace(snap.HookLog))
            TxtHookLog.Text = snap.HookLog;

        if (_overlay != null && _overlay.IsVisible)
        {
            Rect? bounds = Win32Injector.GetProcessWindowBounds(_attachedTarget.Pid);
            _overlay.UpdatePosition(bounds);
            _overlay.UpdateTelemetry(_attachedTarget.Name, GetActiveFpsTarget(), active, snap);
        }
    }

    private void HandleTargetDisconnected(string reason)
    {
        _ipc.Close();
        _attachedTarget = null;
        BtnDetach.IsEnabled = false;
        BadgeApi.Visibility = Visibility.Collapsed;
        TxtTargetTitle.Text = "No Process Attached";
        TxtTargetSub.Text = reason;
        StatusDot.Fill = new SolidColorBrush(Color.FromRgb(107, 114, 128));
        TxtGlobalStatus.Text = "Idle";
        KpiFps.Text = "--";
        KpiOnePct.Text = "1% low: --";
        KpiFrametime.Text = "-- ms";
        KpiJitter.Text = "-- ms";
        KpiRenderWait.Text = "-- / -- ms";
        FrametimeGraph.UpdateData(Array.Empty<float>(), Array.Empty<float>(), 60.0, false);
        _overlay?.UpdateTelemetry("Idle", GetActiveFpsTarget(), false, null);
        _ = RefreshProcessesAsync();
    }

    private async void ProcessPollTimer_Tick(object? sender, EventArgs e)
    {
        await RefreshProcessesAsync();
    }

    private double GetActiveFpsTarget()
    {
        if (double.TryParse(TxtFpsInput.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= 10.0 && v <= 500.0)
            return v;
        return SldFps.Value;
    }

    private PacingMode GetSelectedMode() => CmbPacingMode.SelectedIndex switch
    {
        1 => PacingMode.PureSpin,
        2 => PacingMode.Coarse,
        _ => PacingMode.Hybrid
    };

    private void PushLiveControls()
    {
        if (_suppressControlEvents || !_ipc.IsConnected) return;
        _ipc.UpdateControls(
            GetActiveFpsTarget(),
            GetSelectedMode(),
            (int)SldSpinLead.Value,
            TglLimiterEnabled.IsChecked == true);
    }

    private void SetFpsValue(double fps)
    {
        _suppressControlEvents = true;
        SldFps.Value = Math.Clamp(fps, SldFps.Minimum, SldFps.Maximum);
        TxtFpsInput.Text = fps.ToString("0.##", CultureInfo.InvariantCulture);
        _hotkeys.ToggleOverlayChord += HandleOverlayShortcutChord;

        _suppressControlEvents = true;
        CmbOverlayPosition.SelectedIndex = (int)_overlaySettings.Position;
        SldOverlayTransparency.Value = Math.Clamp(_overlaySettings.TransparencyPercent, 1, 100);
        TxtOverlayTransparency.Text = $"{_overlaySettings.TransparencyPercent}%";
        ChkOverlayClickThrough.IsChecked = _overlaySettings.ClickThrough;

        _suppressControlEvents = false;
        UpdateFpsLabels(fps);
        PushLiveControls();
    }

    private void UpdateFpsLabels(double fps)
    {
        if (TxtTargetIntervalMs == null) return;
        double ms = fps > 0.5 ? 1000.0 / fps : 0.0;
        TxtTargetIntervalMs.Text = $"({ms:0.00} ms)";
        if (KpiTargetDelta != null)
            KpiTargetDelta.Text = $"target: {ms:0.00} ms";
    }

    private void BtnRefreshProcs_Click(object sender, RoutedEventArgs e) => _ = RefreshProcessesAsync();

    private void TxtProcSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TxtSearchPlaceholder != null)
            TxtSearchPlaceholder.Visibility = string.IsNullOrEmpty(TxtProcSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
        ApplyProcessFilter();
    }

    private void ChkGraphicsOnly_Changed(object sender, RoutedEventArgs e) => _ = RefreshProcessesAsync();

    private void LstProcesses_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_attachedTarget == null && LstProcesses.SelectedItem is ProcessEntryInfo info)
        {
            var prof = _profiles.Get(info.Name);
            if (prof != null)
            {
                _suppressControlEvents = true;
                SldFps.Value = Math.Clamp(prof.TargetFps, 20.0, 300.0);
                TxtFpsInput.Text = prof.TargetFps.ToString("0.##", CultureInfo.InvariantCulture);
                CmbPacingMode.SelectedIndex = (int)prof.Mode;
                SldSpinLead.Value = Math.Clamp(prof.SpinLeadUs, 100, 2500);
                _hotkeys.ToggleOverlayChord += HandleOverlayShortcutChord;

        _suppressControlEvents = true;
        CmbOverlayPosition.SelectedIndex = (int)_overlaySettings.Position;
        SldOverlayTransparency.Value = Math.Clamp(_overlaySettings.TransparencyPercent, 1, 100);
        TxtOverlayTransparency.Text = $"{_overlaySettings.TransparencyPercent}%";
        ChkOverlayClickThrough.IsChecked = _overlaySettings.ClickThrough;

        _suppressControlEvents = false;
                UpdateFpsLabels(SldFps.Value);
            }
        }
    }

    private void BtnInject_Click(object sender, RoutedEventArgs e)
    {
        if (LstProcesses.SelectedItem is not ProcessEntryInfo target)
        {
            MessageBox.Show(this, "Select a target process from the list first.", "pacerX", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        AttachToProcess(target);
    }

    private void BtnDetach_Click(object sender, RoutedEventArgs e)
    {
        if (_attachedTarget == null) return;
        _ipc.RequestUnload();
        TxtHookLog.Text = $"Requested clean hook detach from {_attachedTarget.Name}...";
        HandleTargetDisconnected("Detached cleanly.");
    }

    private void BtnAntiCheatInfo_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            this,
            "pacerX injects a local pacing DLL (pacerX_hook64.dll / pacerX_hook32.dll) into the selected process and intercepts graphics swapchain Present() calls at the presentation edge.\n\n" +
            "• It does not modify any game files on disk.\n" +
            "• Because it injects a DLL and hooks graphics APIs, kernel or user-mode anti-cheat systems may flag or block attachment.\n" +
            "• Use pacerX in single-player, offline, or anti-cheat-free games and test targets.",
            "pacerX — Anti-Cheat & Injection Notes",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void BtnLaunchBench_Click(object sender, RoutedEventArgs e)
    {
        string benchPath = Path.Combine(AppContext.BaseDirectory, "pacerX_bench.exe");
        if (!File.Exists(benchPath))
        {
            MessageBox.Show(this, $"Demo target not found at:\n{benchPath}", "pacerX", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            var proc = Process.Start(new ProcessStartInfo(benchPath) { UseShellExecute = true });
            if (proc != null)
            {
                TxtHookLog.Text = $"Launched pacerX_bench.exe (PID {proc.Id}). Refreshing list...";
                _ = Task.Delay(700).ContinueWith(_ => Dispatcher.InvokeAsync(async () =>
                {
                    await RefreshProcessesAsync();
                    foreach (var p in _allProcesses)
                    {
                        if (p.Pid == proc.Id)
                        {
                            LstProcesses.SelectedItem = p;
                            break;
                        }
                    }
                }));
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Failed to launch demo target: {ex.Message}", "pacerX", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void SldFps_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressControlEvents) return;
        double val = Math.Round(e.NewValue, 0);
        _suppressControlEvents = true;
        TxtFpsInput.Text = val.ToString("0", CultureInfo.InvariantCulture);
        _hotkeys.ToggleOverlayChord += HandleOverlayShortcutChord;

        _suppressControlEvents = true;
        CmbOverlayPosition.SelectedIndex = (int)_overlaySettings.Position;
        SldOverlayTransparency.Value = Math.Clamp(_overlaySettings.TransparencyPercent, 1, 100);
        TxtOverlayTransparency.Text = $"{_overlaySettings.TransparencyPercent}%";
        ChkOverlayClickThrough.IsChecked = _overlaySettings.ClickThrough;

        _suppressControlEvents = false;
        UpdateFpsLabels(val);
        PushLiveControls();
    }

    private void TxtFpsInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitFpsText();
            Keyboard.ClearFocus();
        }
    }

    private void TxtFpsInput_LostFocus(object sender, RoutedEventArgs e) => CommitFpsText();

    private void CommitFpsText()
    {
        if (double.TryParse(TxtFpsInput.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
        {
            v = Math.Clamp(v, 10.0, 500.0);
            SetFpsValue(v);
        }
    }

    private void BtnPresetFps_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Content is string s &&
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double fps))
        {
            TglLimiterEnabled.IsChecked = true;
            SetFpsValue(fps);
        }
    }

    private void CmbPacingMode_SelectionChanged(object sender, SelectionChangedEventArgs e) => PushLiveControls();

    private void SldSpinLead_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtSpinLead != null)
            TxtSpinLead.Text = $"{(int)e.NewValue} µs";
        PushLiveControls();
    }

    private void TglLimiterEnabled_Changed(object sender, RoutedEventArgs e)
    {
        PushLiveControls();
        if (_attachedTarget != null)
        {
            bool active = TglLimiterEnabled.IsChecked == true;
            TxtGlobalStatus.Text = active ? $"Pacing {_attachedTarget.Name}" : $"Bypassed ({_attachedTarget.Name})";
            StatusDot.Fill = new SolidColorBrush(active ? Color.FromRgb(34, 197, 94) : Color.FromRgb(245, 158, 11));
        }
    }

    private void BtnSaveProfile_Click(object sender, RoutedEventArgs e)
    {
        string? procName = _attachedTarget?.Name ?? (LstProcesses.SelectedItem as ProcessEntryInfo)?.Name;
        if (string.IsNullOrWhiteSpace(procName))
        {
            MessageBox.Show(this, "Select or attach to a process to save its per-game profile.", "pacerX Profiles", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _profiles.SaveProfile(new GameProfile
        {
            ProcessName = procName,
            TargetFps = GetActiveFpsTarget(),
            Mode = GetSelectedMode(),
            SpinLeadUs = (int)SldSpinLead.Value,
            Enabled = TglLimiterEnabled.IsChecked == true,
            AutoAttach = ChkAutoAttach.IsChecked == true
        });
        TxtHookLog.Text = $"Saved profile for {procName} ({GetActiveFpsTarget():0.##} FPS, {GetSelectedMode()}).";
    }

    private void HandleOverlayShortcutChord()
    {
        var (fgPid, fgBounds, fgInfo) = Win32Injector.GetForegroundTargetInfo();
        int selfPid = Environment.ProcessId;

        if (fgPid > 4 && fgPid != selfPid && fgInfo != null)
        {
            // Focused on an external game/app: auto-attach if not yet attached to it
            if (_attachedTarget == null || _attachedTarget.Pid != fgPid)
            {
                AttachToProcess(fgInfo);
                if (_attachedTarget != null && _attachedTarget.Pid == fgPid)
                {
                    ShowOverlay(fgBounds);
                    return;
                }
            }
        }

        // Otherwise toggle overlay on/off (in-app or over the currently attached target)
        bool next = !(TglOverlay.IsChecked ?? false);
        TglOverlay.IsChecked = next;
        if (next && _overlay != null)
        {
            Rect? anchor = fgBounds ?? (_attachedTarget != null ? Win32Injector.GetProcessWindowBounds(_attachedTarget.Pid) : null);
            _overlay.ApplySettings(_overlaySettings, anchor);
        }
    }

    private void EnsureOverlayCreated()
    {
        if (_overlay != null) return;
        _overlay = new OverlayWindow();
        _overlay.CustomPositionMoved += (x, y) =>
        {
            _overlaySettings.Position = OverlayPosition.Custom;
            _overlaySettings.CustomLeft = x;
            _overlaySettings.CustomTop = y;
            _overlaySettings.Save();
            _suppressControlEvents = true;
            CmbOverlayPosition.SelectedIndex = (int)OverlayPosition.Custom;
            _suppressControlEvents = false;
        };
    }

    private void ShowOverlay(Rect? anchorBounds = null)
    {
        EnsureOverlayCreated();
        _suppressControlEvents = true;
        TglOverlay.IsChecked = true;
        _suppressControlEvents = false;

        Rect? anchor = anchorBounds ?? (_attachedTarget != null ? Win32Injector.GetProcessWindowBounds(_attachedTarget.Pid) : null);
        _overlay!.ApplySettings(_overlaySettings, anchor);
        _overlay.UpdateTelemetry(
            _attachedTarget?.Name ?? "Idle",
            GetActiveFpsTarget(),
            TglLimiterEnabled.IsChecked == true,
            _ipc.IsConnected ? _ipc.ReadTelemetry() : null);
        _overlay.Show();
    }

    private void HideOverlay()
    {
        _suppressControlEvents = true;
        TglOverlay.IsChecked = false;
        _suppressControlEvents = false;
        _overlay?.Hide();
    }

    private void TglOverlay_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents) return;
        if (TglOverlay.IsChecked == true)
            ShowOverlay();
        else
            HideOverlay();
    }

    private void CmbOverlayPosition_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressControlEvents) return;
        var pos = (OverlayPosition)Math.Clamp(CmbOverlayPosition.SelectedIndex, 0, 6);
        _overlaySettings.Position = pos;
        if (pos == OverlayPosition.Custom && ChkOverlayClickThrough.IsChecked == true)
        {
            // Unlock click-through automatically when switching to Custom (Drag) so the user can place it
            _suppressControlEvents = true;
            ChkOverlayClickThrough.IsChecked = false;
            _suppressControlEvents = false;
            _overlaySettings.ClickThrough = false;
        }
        _overlaySettings.Save();

        if (_overlay != null && _overlay.IsVisible)
        {
            Rect? anchor = _attachedTarget != null ? Win32Injector.GetProcessWindowBounds(_attachedTarget.Pid) : null;
            _overlay.ApplySettings(_overlaySettings, anchor);
        }
    }

    private void SldOverlayTransparency_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int pct = Math.Clamp((int)Math.Round(e.NewValue), 1, 100);
        if (TxtOverlayTransparency != null)
            TxtOverlayTransparency.Text = $"{pct}%";
        if (_suppressControlEvents) return;

        _overlaySettings.TransparencyPercent = pct;
        _overlaySettings.Save();

        if (_overlay != null)
        {
            Rect? anchor = _attachedTarget != null ? Win32Injector.GetProcessWindowBounds(_attachedTarget.Pid) : null;
            _overlay.ApplySettings(_overlaySettings, anchor);
        }
    }

    private void ChkOverlayClickThrough_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents) return;
        _overlaySettings.ClickThrough = ChkOverlayClickThrough.IsChecked == true;
        _overlaySettings.Save();

        if (_overlay != null)
        {
            Rect? anchor = _attachedTarget != null ? Win32Injector.GetProcessWindowBounds(_attachedTarget.Pid) : null;
            _overlay.ApplySettings(_overlaySettings, anchor);
        }
    }
}
