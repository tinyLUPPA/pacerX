// C:\Users\yusuf\.gemini\antigravity\scratch\pacerX\src\pacerX.App\Controls\OverlaySparklineControl.cs
using System;
using System.Windows;
using System.Windows.Media;

namespace PacerX.Controls;

public sealed class OverlaySparklineControl : FrameworkElement
{
    private float[] _frametimes = Array.Empty<float>();
    private double _targetMs = 16.667;
    private bool _limiterEnabled = true;

    private static readonly Brush BgBrush = new SolidColorBrush(Color.FromRgb(12, 14, 18));
    private static readonly Pen TargetPen = CreatePen(Color.FromArgb(140, 34, 197, 94), 1.0, new DashStyle(new[] { 3.0, 3.0 }, 0));
    private static readonly Pen LinePen = CreatePen(Color.FromRgb(14, 165, 233), 1.5);
    private static readonly Pen SpikePen = CreatePen(Color.FromRgb(245, 158, 11), 1.7);

    static OverlaySparklineControl()
    {
        BgBrush.Freeze();
    }

    private static Pen CreatePen(Color color, double thickness, DashStyle? dash = null)
    {
        var p = new Pen(new SolidColorBrush(color), thickness);
        if (dash != null) p.DashStyle = dash;
        p.Freeze();
        return p;
    }

    public void Update(float[] frametimes, double targetFps, bool limiterEnabled)
    {
        _frametimes = frametimes;
        _targetMs = targetFps > 0.5 ? 1000.0 / targetFps : 0.0;
        _limiterEnabled = limiterEnabled;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 4 || h <= 4) return;

        dc.DrawRoundedRectangle(BgBrush, null, new Rect(0, 0, w, h), 3, 3);

        double yMax = _targetMs > 0 ? Math.Max(20.0, _targetMs * 1.6) : 33.3;
        for (int i = 0; i < _frametimes.Length; i++)
        {
            if (_frametimes[i] > yMax && _frametimes[i] < 100.0)
                yMax = _frametimes[i] * 1.1;
        }

        if (_limiterEnabled && _targetMs > 0.1 && _targetMs <= yMax)
        {
            double ty = h - 3 - (_targetMs / yMax) * (h - 6);
            dc.DrawLine(TargetPen, new Point(2, ty), new Point(w - 2, ty));
        }

        int n = _frametimes.Length;
        if (n < 2) return;

        const int showCount = 96;
        int start = Math.Max(0, n - showCount);
        int count = n - start;
        double stepX = (w - 4) / (showCount - 1);
        int xOffset = showCount - count;

        Point prev = default;
        for (int i = 0; i < count; i++)
        {
            float ft = _frametimes[start + i];
            double x = 2 + (xOffset + i) * stepX;
            double val = Math.Clamp(ft, 0.0, yMax);
            double y = h - 3 - (val / yMax) * (h - 6);
            var pt = new Point(x, y);
            if (i > 0)
            {
                bool spike = _limiterEnabled && _targetMs > 0.5 && Math.Abs(ft - _targetMs) > _targetMs * 0.15;
                dc.DrawLine(spike ? SpikePen : LinePen, prev, pt);
            }
            prev = pt;
        }
    }
}
