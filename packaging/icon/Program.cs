using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

// SvaraSaar mark: voice bars that narrow into one bright dot (voice distilled to its essence), on an
// indigo -> violet -> saffron squircle with a soft glass highlight. Original design.
var dir = args[0];
Directory.CreateDirectory(dir);

Color Indigo = Color.FromArgb(46, 35, 140), Violet = Color.FromArgb(124, 58, 237), Saffron = Color.FromArgb(255, 138, 76);

GraphicsPath Squircle(float x, float y, float s)
{
    // Superellipse (n = 5): smoother than a rounded rectangle, like modern app tiles.
    var p = new GraphicsPath();
    var pts = new List<PointF>();
    for (var i = 0; i < 360; i++)
    {
        var t = i * Math.PI / 180;
        var c = Math.Cos(t); var sn = Math.Sin(t);
        var px = Math.Sign(c) * Math.Pow(Math.Abs(c), 2.0 / 5);
        var py = Math.Sign(sn) * Math.Pow(Math.Abs(sn), 2.0 / 5);
        pts.Add(new PointF(x + s / 2 + (float)px * s / 2, y + s / 2 + (float)py * s / 2));
    }
    p.AddPolygon(pts.ToArray());
    return p;
}

void Capsule(Graphics g, Brush b, float cx, float cy, float w, float h)
{
    using var p = new GraphicsPath();
    var r = w;
    p.AddArc(cx - w / 2, cy - h / 2, r, r, 180, 180);
    p.AddArc(cx - w / 2, cy + h / 2 - r, r, r, 0, 180);
    p.CloseFigure();
    g.FillPath(b, p);
}

Bitmap Mark(int size, Color? statusDot = null, bool tile = true)
{
    var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
    using var g = Graphics.FromImage(bmp);
    g.SmoothingMode = SmoothingMode.AntiAlias;
    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    g.Clear(Color.Transparent);
    var small = size <= 24;
    var pad = small ? size * 0.02f : size * 0.06f;
    var s = size - 2 * pad;
    using var shape = Squircle(pad, pad, s);

    if (tile)
    {
        using var fill = new LinearGradientBrush(new PointF(pad, pad), new PointF(pad + s, pad + s), Indigo, Saffron)
        {
            InterpolationColors = new ColorBlend { Colors = [Indigo, Violet, Saffron], Positions = [0f, 0.55f, 1f] },
        };
        g.FillPath(fill, shape);
        if (!small)
        {
            g.SetClip(shape);
            using var gloss = new LinearGradientBrush(new PointF(0, pad - 1), new PointF(0, pad + s * 0.5f), Color.FromArgb(70, 255, 255, 255), Color.FromArgb(0, 255, 255, 255))
            {
                WrapMode = WrapMode.TileFlipXY,
            };
            g.FillRectangle(gloss, pad, pad, s, s * 0.5f - 1);
            g.ResetClip();
            using var rim = new Pen(Color.FromArgb(110, 255, 255, 255), Math.Max(1f, s * 0.012f));
            g.DrawPath(rim, shape);
        }
    }

    // Bars (left to right) taper into the essence dot.
    float[] heights = small ? [0.56f, 0.40f] : [0.40f, 0.60f, 0.46f, 0.30f];
    var barW = s * (small ? 0.13f : 0.085f);
    var gap = s * (small ? 0.075f : 0.062f);
    var dotD = s * (small ? 0.18f : 0.15f);
    var total = heights.Length * barW + heights.Length * gap + dotD;
    var x0 = pad + (s - total) / 2 + barW / 2;
    var cy = pad + s / 2;
    using var white = new SolidBrush(Color.White);
    using var soft = new SolidBrush(Color.FromArgb(225, 255, 255, 255));
    for (var i = 0; i < heights.Length; i++)
    {
        Capsule(g, i == 0 ? soft : white, x0 + i * (barW + gap), cy, barW, s * heights[i]);
    }

    var dx = x0 + heights.Length * (barW + gap) - barW / 2 + dotD / 2;
    if (!small)
    {
        // Glow around the essence dot.
        using var glowPath = new GraphicsPath();
        glowPath.AddEllipse(dx - dotD * 1.3f, cy - dotD * 1.3f, dotD * 2.6f, dotD * 2.6f);
        using var glow = new PathGradientBrush(glowPath) { CenterColor = Color.FromArgb(150, 255, 236, 200), SurroundColors = [Color.FromArgb(0, 255, 236, 200)] };
        g.FillPath(glow, glowPath);
    }

    using (var dot = new SolidBrush(Color.FromArgb(255, 255, 246, 225)))
    {
        g.FillEllipse(dot, dx - dotD / 2, cy - dotD / 2, dotD, dotD);
    }

    if (statusDot is { } c)
    {
        var d = size * 0.42f;
        var x = size - d; var y = size - d;
        using var ring = new SolidBrush(Color.White);
        g.FillEllipse(ring, x - size * 0.03f, y - size * 0.03f, d + size * 0.03f, d + size * 0.03f);
        using var b = new SolidBrush(c);
        g.FillEllipse(b, x, y, d - size * 0.03f, d - size * 0.03f);
    }

    return bmp;
}

Bitmap Wide(int w, int h)
{
    var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
    using var g = Graphics.FromImage(bmp);
    g.Clear(Color.Transparent);
    var m = (int)(Math.Min(w, h) * 0.8);
    using var mark = Mark(m);
    g.DrawImage(mark, (w - m) / 2, (h - m) / 2, m, m);
    return bmp;
}

void Png(Bitmap b, string name) { using (b) { b.Save(Path.Combine(dir, name), ImageFormat.Png); } }

void Ico(string name, int[] sizes, Color? status = null)
{
    // 256 px as PNG; smaller sizes as 32-bit DIBs, which every Windows icon reader (tray, GDI) understands.
    var images = sizes.Select(sz =>
    {
        using var b = Mark(sz, status);
        using var ms = new MemoryStream();
        if (sz >= 256)
        {
            b.Save(ms, ImageFormat.Png);
            return (sz, data: ms.ToArray());
        }

        using var bw = new BinaryWriter(ms);
        var maskStride = ((sz + 31) / 32) * 4;
        bw.Write(40); bw.Write(sz); bw.Write(sz * 2); bw.Write((short)1); bw.Write((short)32);
        bw.Write(0); bw.Write(sz * sz * 4 + maskStride * sz); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
        for (var y = sz - 1; y >= 0; y--)
        {
            for (var x = 0; x < sz; x++)
            {
                var c = b.GetPixel(x, y);
                bw.Write(c.B); bw.Write(c.G); bw.Write(c.R); bw.Write(c.A);
            }
        }

        bw.Write(new byte[maskStride * sz]);
        bw.Flush();
        return (sz, data: ms.ToArray());
    }).ToList();
    using var f = File.Create(Path.Combine(dir, name));
    using var w = new BinaryWriter(f);
    w.Write((short)0); w.Write((short)1); w.Write((short)images.Count);
    var offset = 6 + 16 * images.Count;
    foreach (var (sz, data) in images)
    {
        w.Write((byte)(sz >= 256 ? 0 : sz)); w.Write((byte)(sz >= 256 ? 0 : sz));
        w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
        w.Write(data.Length); w.Write(offset);
        offset += data.Length;
    }
    foreach (var (_, data) in images) { w.Write(data); }
}

// Package and in-app images.
Png(Mark(44), "Square44x44Logo.png"); Png(Mark(88), "Square44x44Logo.scale-200.png");
Png(Mark(24), "Square44x44Logo.targetsize-24_altform-unplated.png");
Png(Mark(150), "Square150x150Logo.png"); Png(Mark(300), "Square150x150Logo.scale-200.png");
Png(Mark(50), "StoreLogo.png"); Png(Mark(100), "StoreLogo.scale-200.png");
Png(Wide(310, 150), "Wide310x150Logo.png"); Png(Wide(620, 300), "SplashScreen.png");
Png(Mark(256), "AppIcon.png"); Png(Mark(96), "Logo.png");
// Windows icons: the app (exe, window, taskbar) and the tray states.
int[] all = [16, 20, 24, 32, 40, 48, 64, 128, 256];
int[] tray = [16, 20, 24, 32, 48];
Ico("SvaraSaar.ico", all);
Ico("Tray.ico", tray);
Ico("TrayListening.ico", tray, Color.FromArgb(232, 59, 59));
Ico("TrayWaiting.ico", tray, Color.FromArgb(245, 166, 35));
Console.WriteLine("written to " + dir);
