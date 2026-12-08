using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace ClassicDeskClock;

/// <summary>Draws the Win7-style analog clock. Static dial is cached; only hands are drawn per frame.</summary>
internal sealed class ClockRenderer : IDisposable
{
    private Bitmap? _face;
    private int _faceSize;
    private string? _faceLabel;

    private static readonly SolidBrush HandBrush = new(Color.FromArgb(255, 34, 36, 42));
    private static readonly SolidBrush ShadowBrush = new(Color.FromArgb(60, 0, 0, 0));
    private static readonly SolidBrush SecondBrush = new(Color.FromArgb(255, 205, 32, 32));
    private static readonly Color SecondColor = Color.FromArgb(255, 205, 32, 32);

    public static float DialRadius(int size) => (size / 2f - 1f) * 0.86f;

    public void Draw(Graphics g, int size, DateTime now, AppSettings s)
    {
        var label = s.ShowDate ? $"{now:MM/dd}\n{TimeService.ZoneLabel()}" : "";
        if (_face == null || _faceSize != size || _faceLabel != label)
        {
            _face?.Dispose();
            _face = DrawFace(size, label);
            _faceSize = size;
            _faceLabel = label;
        }

        g.CompositingMode = CompositingMode.SourceCopy;
        g.DrawImageUnscaled(_face, 0, 0);
        g.CompositingMode = CompositingMode.SourceOver;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        float c = size / 2f, r = DialRadius(size);
        double sec = s.SweepSeconds ? now.Second + now.Millisecond / 1000.0 : now.Second;
        double min = now.Minute + (now.Second + now.Millisecond / 1000.0) / 60.0;
        double hour = now.Hour % 12 + min / 60.0;

        DrawHand(g, c, r, (float)(hour * 30), len: 0.50f, baseW: 0.085f, tipW: 0.040f, tail: 0.13f);
        DrawHand(g, c, r, (float)(min * 6), len: 0.76f, baseW: 0.060f, tipW: 0.026f, tail: 0.15f);
        if (s.ShowSeconds) DrawSecondHand(g, c, r, (float)(sec * 6));

        // Center cap
        float cap = r * 0.055f;
        g.FillEllipse(s.ShowSeconds ? SecondBrush : HandBrush, c - cap, c - cap, cap * 2, cap * 2);
        float dot = r * 0.02f;
        g.FillEllipse(HandBrush, c - dot, c - dot, dot * 2, dot * 2);

        // Glass gloss above the hands
        var gloss = new RectangleF(c - r * 0.80f, c - r * 0.96f, r * 1.60f, r * 1.02f);
        using var lb = new LinearGradientBrush(gloss, Color.FromArgb(110, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f);
        g.FillEllipse(lb, gloss);
    }

    private static void DrawHand(Graphics g, float c, float r, float angle, float len, float baseW, float tipW, float tail)
    {
        PointF[] pts =
        {
            new(-baseW * r / 2, tail * r),
            new(-tipW * r / 2, -len * r),
            new(0, -(len + tipW * 0.6f) * r),
            new(tipW * r / 2, -len * r),
            new(baseW * r / 2, tail * r),
        };
        var st = g.Save();
        g.TranslateTransform(c + r * 0.02f, c + r * 0.03f);
        g.RotateTransform(angle);
        g.FillPolygon(ShadowBrush, pts);
        g.Restore(st);

        st = g.Save();
        g.TranslateTransform(c, c);
        g.RotateTransform(angle);
        g.FillPolygon(HandBrush, pts);
        g.Restore(st);
    }

    private static void DrawSecondHand(Graphics g, float c, float r, float angle)
    {
        float w = Math.Max(1f, r * 0.018f);
        using var shadow = new Pen(Color.FromArgb(55, 0, 0, 0), w);
        using var pen = new Pen(SecondColor, w);
        var st = g.Save();
        g.TranslateTransform(c + r * 0.02f, c + r * 0.03f);
        g.RotateTransform(angle);
        g.DrawLine(shadow, 0, r * 0.22f, 0, -r * 0.86f);
        g.Restore(st);

        st = g.Save();
        g.TranslateTransform(c, c);
        g.RotateTransform(angle);
        g.DrawLine(pen, 0, r * 0.22f, 0, -r * 0.86f);
        g.Restore(st);
    }

    private static RectangleF Circle(float c, float r) => new(c - r, c - r, r * 2, r * 2);

    private static Bitmap DrawFace(int size, string label)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        float c = size / 2f, ro = size / 2f - 1f, r = DialRadius(size);

        // Metallic bezel (outer light->dark, inner dark->light for a bevel)
        var r1 = Circle(c, ro);
        using (var b = new LinearGradientBrush(r1, Color.FromArgb(255, 252, 252, 254), Color.FromArgb(255, 100, 105, 118), 45f))
            g.FillEllipse(b, r1);
        var r2 = Circle(c, ro * 0.93f);
        using (var b = new LinearGradientBrush(r2, Color.FromArgb(255, 92, 97, 110), Color.FromArgb(255, 238, 240, 244), 45f))
            g.FillEllipse(b, r2);

        // Dial
        var r3 = Circle(c, r);
        using (var path = new GraphicsPath())
        {
            path.AddEllipse(r3);
            using var pb = new PathGradientBrush(path)
            {
                CenterColor = Color.White,
                SurroundColors = new[] { Color.FromArgb(255, 212, 217, 227) },
                CenterPoint = new PointF(c, c - r * 0.35f),
            };
            g.FillPath(pb, path);
        }
        using (var p = new Pen(Color.FromArgb(90, 0, 0, 0), Math.Max(1f, r * 0.012f)))
            g.DrawEllipse(p, r3);

        // Ticks
        using var hourPen = new Pen(Color.FromArgb(255, 45, 47, 54), Math.Max(1.6f, r * 0.04f));
        using var minPen = new Pen(Color.FromArgb(255, 125, 128, 138), Math.Max(1f, r * 0.014f));
        for (var i = 0; i < 60; i++)
        {
            bool major = i % 5 == 0;
            double a = i * Math.PI / 30;
            float outer = r * 0.93f, inner = outer - (major ? r * 0.14f : r * 0.05f);
            float sx = (float)Math.Sin(a), cy = (float)Math.Cos(a);
            g.DrawLine(major ? hourPen : minPen, c + sx * inner, c - cy * inner, c + sx * outer, c - cy * outer);
        }

        // Date / timezone label
        if (label.Length > 0)
        {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var lines = label.Split('\n');
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using var f1 = new Font("Segoe UI", Math.Max(7f, r * 0.14f), FontStyle.Regular, GraphicsUnit.Pixel);
            using var f2 = new Font("Segoe UI", Math.Max(6f, r * 0.10f), FontStyle.Regular, GraphicsUnit.Pixel);
            using var b1 = new SolidBrush(Color.FromArgb(255, 70, 72, 82));
            using var b2 = new SolidBrush(Color.FromArgb(255, 125, 128, 138));
            g.DrawString(lines[0], f1, b1, new PointF(c, c + r * 0.38f), sf);
            if (lines.Length > 1) g.DrawString(lines[1], f2, b2, new PointF(c, c + r * 0.54f), sf);
        }
        return bmp;
    }

    public void Dispose() => _face?.Dispose();
}
