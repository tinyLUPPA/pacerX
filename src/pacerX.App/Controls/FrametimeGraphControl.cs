// C:\Users\yusuf\.gemini\antigravity\scratch\pacerX\src\pacerX.App\Controls\FrametimeGraphControl.cs
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace PacerX.Controls;

public sealed class FrametimeGraphControl : FrameworkElement
{
    private float[] _frametimes = Array.Empty<float>();
    private float[] _rendertimes = Array.Empty<float>();
    private double _targetMs = 16.667;
    private bool _limiterEnabled = true;

    private static readonly Brush BgBrush = new SolidColorBrush(Color.FromRgb(16, 18, 22));
    private static readonly Pen BorderPen = CreateFrozenPen(Color.FromRgb(38, 43, 51), 1.0);
    private static readonly Pen GridPen = CreateFrozenPen(Color.FromArgb(45, 156, 163, 175), 1.0);
    private static readonly Pen TargetPen = CreateFrozenPen(Color.FromArgb(165, 34, 197, 94), 1.1, new DashStyle(new[] { 4.0, 4.0 }, 0));
    private static readonly Pen RenderPen = CreateFrozenPen(Color.FromArgb(150, 100, 116, 139), 1.2);
    private static readonly Pen FramePen = CreateFrozenPen(Color.FromRgb(14, 165, 233), 1.8);
    private static readonly Pen SpikePen = CreateFrozenPen(Color.FromRgb(245, 158, 11), 2.0);
    private static readonly Brush LabelBrush = new SolidColorBrush(Color.FromRgb(107, 114, 128));
    private static readonly Typeface MonoFace = new Typeface(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    static FrametimeGraphControl()
    {
        BgBrush.Freeze();
        LabelBrush.Freeze();
    }

    private static Pen CreateFrozenPen(Color color, double thickness, DashStyle? dash = null)
    {
        var p = new Pen(new SolidColorBrush(color), thickness);
        if (dash != null) p.DashStyle = dash;
        p.Freeze();
        return p;
    }

    public void UpdateData(float[] frametimes, float[] rendertimes, double targetFps, bool limiterEnabled)
    {
        _frametimes = frametimes;
        _rendertimes = rendertimes;
        _targetMs = targetFps > 0.5 ? 1000.0 / targetFps : 0.0;
        _limiterEnabled = limiterEnabled;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 10 || h <= 10) return;

        const double padLeft = 48;
        const double padRight = 12;
        const double padTop = 12;
        const double padBottom = 14;
        double gw = Math.Max(10, w - padLeft - padRight);
        double gh = Math.Max(10, h - padTop - padBottom);

        dc.DrawRoundedRectangle(BgBrush, BorderPen, new Rect(0, 0, w, h), 6, 6);

        double maxSample = _targetMs > 0 ? _targetMs * 1.45 : 20.0;
        for (int i = 0; i < _frametimes.Length; i++)
        {
            if (_frametimes[i] > maxSample && _frametimes[i] < 120.0)
                maxSample = _frametimes[i] * 1.15;
        }
        double yMax = maxSample <= 18.0 ? 20.0 : (maxSample <= 35.0 ? 36.0 : (maxSample <= 50.0 ? 50.0 : 80.0));
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        double[] gridLines = yMax <= 20.0
            ? new[] { 4.17, 8.33, 12.5, 16.67 }
            : yMax <= 36.0
                ? new[] { 8.33, 16.67, 25.0, 33.33 }
                : new[] { 16.67, 33.33, 50.0 };

        foreach (double ms in gridLines)
        {
            if (ms > yMax) continue;
            double y = padTop + gh - (ms / yMax) * gh;
            dc.DrawLine(GridPen, new Point(padLeft, y), new Point(padLeft + gw, y));
            var txt = new FormattedText(
                $"{ms:0.#}ms",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                MonoFace,
                10.5,
                LabelBrush,
                dpi);
            dc.DrawText(txt, new Point(8, y - txt.Height / 2));
        }

        if (_limiterEnabled && _targetMs > 0.1 && _targetMs <= yMax)
        {
            double ty = padTop + gh - (_targetMs / yMax) * gh;
            dc.DrawLine(TargetPen, new Point(padLeft, ty), new Point(padLeft + gw, ty));
        }

        int n = _frametimes.Length;
        if (n < 2)
        {
            var emptyTxt = new FormattedText(
                "No active frame stream — attach to a target process to record frametimes.",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                MonoFace,
                11.5,
                LabelBrush,
                dpi);
            dc.DrawText(emptyTxt, new Point(padLeft + (gw - emptyTxt.Width) / 2, padTop + (gh - emptyTxt.Height) / 2));
            return;
        }

        const int slots = 256;
        double stepX = gw / (slots - 1);
        int xOffsetSlots = slots - n;

        // Render work time trace
        if (_rendertimes.Length == n)
        {
            var rGeo = new StreamGeometry();
            using (var gctx = rGeo.Open())
            {
                for (int i = 0; i < n; i++)
                {
                    double x = padLeft + (xOffsetSlots + i) * stepX;
                    double val = Math.Clamp(_rendertimes[i], 0.0, yMax);
                    double y = padTop + gh - (val / yMax) * gh;
                    if (i == 0) gctx.BeginFigure(new Point(x, y), false, false);
                    else gctx.LineTo(new Point(x, y), true, false);
                }
            }
            rGeo.Freeze();
            dc.DrawGeometry(null, RenderPen, rGeo);
        }

        // Crisp frametime trace (amber only on spikes > 15% from target)
        Point prevPt = default;
        for (int i = 0; i < n; i++)
        {
            double x = padLeft + (xOffsetSlots + i) * stepX;
            double ft = _frametimes[i];
            double val = Math.Clamp(ft, 0.0, yMax);
            double y = padTop + gh - (val / yMax) * gh;
            var pt = new Point(x, y);
            if (i > 0)
            {
                bool spike = _limiterEnabled && _targetMs > 0.5 && Math.Abs(ft - _targetMs) > _targetMs * 0.15;
                dc.DrawLine(spike ? SpikePen : FramePen, prevPt, pt);
            }
            prevPt = pt;
        }
    }
}
