using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Otkat;

/// <summary>Одна шкала под видео: волна того, что сейчас слышно, ручки обрезки и ползунок.</summary>
public sealed class Timeline : FrameworkElement
{
    const double Pad = 12, Bar = 48, H = 70;
    public double Duration = 1, From, To = 1, Position; public float[] Wave = Array.Empty<float>();
    public Func<double, double> Snap = t => t; public event Action<double> Seek; public event Action TrimChanged;
    readonly DrawingVisual _w = new(), _o = new(); int _drag; static readonly Typeface Face = new("Segoe UI");
    public Timeline() { AddVisualChild(_w); AddVisualChild(_o); Cursor = Cursors.Hand; ClipToBounds = true; SizeChanged += (_, _) => { Base(); Over(); }; }
    protected override int VisualChildrenCount => 2;
    protected override Visual GetVisualChild(int i) => i == 0 ? _w : _o;
    protected override Size MeasureOverride(Size a) => new(double.IsInfinity(a.Width) ? 300 : a.Width, H);
    protected override HitTestResult HitTestCore(PointHitTestParameters p) => new PointHitTestResult(this, p.HitPoint);
    double X(double t) => Pad + t / Duration * (ActualWidth - 2 * Pad);
    double T(double x) => Math.Clamp((x - Pad) / Math.Max(1, ActualWidth - 2 * Pad) * Duration, 0, Duration);

    public void Base()
    {
        using var d = _w.RenderOpen(); double w = ActualWidth; if (w < 40) return;
        d.DrawRoundedRectangle(Look.B("Card"), null, new Rect(Pad, 0, w - 2 * Pad, Bar), 8, 8);
        int n = (int)((w - 2 * Pad - 8) / 4); var br = Look.B("Mute");
        for (int i = 0; i < n && Wave.Length > 0; i++)
        {
            int a = (int)((long)i * Wave.Length / n), b = Math.Max(a + 1, (int)((long)(i + 1) * Wave.Length / n)); float m = 0;
            for (int j = a; j < b && j < Wave.Length; j++) m = Math.Max(m, Wave[j]);
            double h = Math.Max(2, Math.Min(1, Math.Sqrt(m)) * (Bar - 12)); d.DrawRoundedRectangle(br, null, new Rect(Pad + 5 + i * 4, (Bar - h) / 2, 2, h), 1, 1);
        }
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip, step = new double[] { 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1200 }.FirstOrDefault(s => s / Duration * w > 90, 3600);
        for (double t = 0; t <= Duration; t += step)
        {
            var f = new FormattedText(Core.Time(t), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 11, br, dpi); double x = X(t) - (t == 0 ? 0 : f.Width / 2);
            if (x + f.Width < w) d.DrawText(f, new Point(x, Bar + 5));
        }
    }

    public void Over()
    {
        using var d = _o.RenderOpen(); double w = ActualWidth; if (w < 40) return;
        double a = X(From), b = X(To); var shade = Look.Solid(Look.C("#0C0C0D"), 0.78); var ac = Look.B("Text");
        if (a > Pad) d.DrawRectangle(shade, null, new Rect(Pad, 0, a - Pad, Bar)); if (b < w - Pad) d.DrawRectangle(shade, null, new Rect(b, 0, w - Pad - b, Bar));
        d.DrawRoundedRectangle(null, new Pen(ac, 2), new Rect(a - 5, 1, Math.Max(2, b - a + 10), Bar - 2), 8, 8);
        d.DrawRoundedRectangle(ac, null, new Rect(a - 11, 0, 11, Bar), 5, 5); d.DrawRoundedRectangle(ac, null, new Rect(b, 0, 11, Bar), 5, 5);
        var dark = Look.B("Bg"); d.DrawRectangle(dark, null, new Rect(a - 6.5, 16, 2, Bar - 32)); d.DrawRectangle(dark, null, new Rect(b + 4.5, 16, 2, Bar - 32));
        double x = Math.Clamp(X(Position), a, b); d.DrawRoundedRectangle(Look.B("Rec"), null, new Rect(x - 1.5, 3, 3, Bar - 6), 1.5, 1.5);
    }

    bool NearA(Point p) => Math.Abs(p.X - X(From) + 5) < 11; bool NearB(Point p) => Math.Abs(p.X - X(To) - 5) < 11;
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { var p = e.GetPosition(this); CaptureMouse(); _drag = NearA(p) ? 1 : NearB(p) ? 2 : 3; Move(p); }
    protected override void OnMouseMove(MouseEventArgs e) { var p = e.GetPosition(this); if (_drag != 0) Move(p); else Cursor = NearA(p) || NearB(p) ? Cursors.SizeWE : Cursors.Hand; }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { _drag = 0; ReleaseMouseCapture(); }
    void Move(Point p)
    {
        double t = T(p.X);
        if (_drag == 1) { From = Math.Max(0, Snap(Math.Min(t, To - 1))); TrimChanged?.Invoke(); t = From; }
        else if (_drag == 2) { To = Math.Min(Duration, Math.Max(t, From + 1)); TrimChanged?.Invoke(); t = Math.Max(From, To - 0.05); }
        else t = Math.Clamp(t, From, To);
        Position = t; Seek?.Invoke(t); Over();
    }
}
