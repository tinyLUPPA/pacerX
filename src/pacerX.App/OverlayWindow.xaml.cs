// C:\Users\yusuf\.gemini\antigravity\scratch\pacerX\src\pacerX.App\OverlayWindow.xaml.cs
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using PacerX.Native;
using PacerX.Services;

namespace PacerX;

public partial class OverlayWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

    public event Action<double, double>? CustomPositionMoved;

    private OverlaySettings _settings = new();
    private IntPtr _hwnd;

    public OverlayWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            ApplyExtendedStyles();
        };
    }

    public void ApplySettings(OverlaySettings settings, Rect? anchorRect = null)
    {
        _settings = settings;

        // 1% transparent => 0.99 opacity; 100% transparent => 0.00 opacity
        int t = Math.Clamp(settings.TransparencyPercent, 1, 100);
        Opacity = (100 - t) / 100.0;

        TxtDragHint.Visibility = (!settings.ClickThrough || settings.Position == OverlayPosition.Custom)
            ? Visibility.Visible
            : Visibility.Collapsed;

        ApplyExtendedStyles();
        UpdatePosition(anchorRect);
    }

    public void UpdatePosition(Rect? targetWindowRect)
    {
        if (_settings.Position == OverlayPosition.Custom)
        {
            Left = _settings.CustomLeft;
            Top = _settings.CustomTop;
            return;
        }

        // Anchor to target window bounds (converted from physical pixels to WPF DIPs) if available
        Rect area = SystemParameters.WorkArea;
        if (targetWindowRect.HasValue &&
            targetWindowRect.Value.Width >= 360 &&
            targetWindowRect.Value.Height >= 240)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double sx = dpi.DpiScaleX > 0.1 ? dpi.DpiScaleX : 1.0;
            double sy = dpi.DpiScaleY > 0.1 ? dpi.DpiScaleY : 1.0;
            var r = targetWindowRect.Value;
            area = new Rect(r.Left / sx, r.Top / sy, r.Width / sx, r.Height / sy);
        }

        const double margin = 16.0;
        double w = ActualWidth > 10 ? ActualWidth : Width;
        double h = ActualHeight > 10 ? ActualHeight : 112.0;

        Left = _settings.Position switch
        {
            OverlayPosition.TopLeft or OverlayPosition.BottomLeft => area.Left + margin,
            OverlayPosition.TopCenter or OverlayPosition.BottomCenter => area.Left + (area.Width - w) / 2.0,
            OverlayPosition.TopRight or OverlayPosition.BottomRight => area.Right - w - margin,
            _ => area.Left + margin
        };

        Top = _settings.Position switch
        {
            OverlayPosition.TopLeft or OverlayPosition.TopCenter or OverlayPosition.TopRight => area.Top + margin,
            OverlayPosition.BottomLeft or OverlayPosition.BottomCenter or OverlayPosition.BottomRight => area.Bottom - h - margin,
            _ => area.Top + margin
        };
    }

    public void UpdateTelemetry(string targetLabel, double targetFps, bool limiterEnabled, TelemetrySnapshot? snap)
    {
        TxtOvTarget.Text = string.IsNullOrWhiteSpace(targetLabel) ? "Idle" : targetLabel;
        if (limiterEnabled && targetFps > 0.5)
        {
            TxtOvCap.Text = $"{targetFps:0.#} FPS";
            TxtOvCap.Foreground = new SolidColorBrush(Color.FromRgb(14, 165, 233));
        }
        else
        {
            TxtOvCap.Text = "BYPASS";
            TxtOvCap.Foreground = new SolidColorBrush(Color.FromRgb(245, 158, 11));
        }

        if (snap == null || snap.FrameCount == 0)
        {
            TxtOvFps.Text = "--";
            TxtOvOnePct.Text = "--";
            TxtOvFt.Text = "--";
            TxtOvJitter.Text = "--";
            Sparkline.Update(Array.Empty<float>(), targetFps, limiterEnabled);
            return;
        }

        TxtOvFps.Text = snap.CurrentFps > 0.1 ? $"{snap.CurrentFps:0.0}" : "--";
        TxtOvOnePct.Text = snap.OnePercentLowFps > 0.1 ? $"{snap.OnePercentLowFps:0.0}" : "--";
        TxtOvFt.Text = snap.AvgFrametimeMs > 0.01 ? $"{snap.AvgFrametimeMs:0.0}ms" : "--";
        TxtOvJitter.Text = snap.FrameCount > 5 ? $"{snap.JitterStdDevMs:0.00}" : "--";
        Sparkline.Update(snap.FrametimesMs, targetFps, limiterEnabled);
    }

    private void ApplyExtendedStyles()
    {
        if (_hwnd == IntPtr.Zero) return;
        int ex = GetWindowLong(_hwnd, GWL_EXSTYLE);
        ex |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        if (_settings.ClickThrough)
            ex |= WS_EX_TRANSPARENT;
        else
            ex &= ~WS_EX_TRANSPARENT;
        SetWindowLong(_hwnd, GWL_EXSTYLE, ex);
    }

    private void Overlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_settings.ClickThrough) return;
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
            _settings.Position = OverlayPosition.Custom;
            _settings.CustomLeft = Left;
            _settings.CustomTop = Top;
            CustomPositionMoved?.Invoke(Left, Top);
        }
    }
}
