using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;

// All drawing: the percentage, the flyout card and the program icon.
public static class Art
{
    public static Color Level(int pct)
    {
        if (pct <= 0) return Color.FromArgb(128, 128, 128);
        if (pct <= 20) return Color.FromArgb(255, 92, 92);
        if (pct <= 50) return Color.FromArgb(255, 190, 70);
        return Color.FromArgb(62, 207, 130);
    }

    static GraphicsPath Round(RectangleF r, float rad)
    {
        float d = Math.Max(0.1f, Math.Min(rad * 2, Math.Min(r.Width, r.Height)));
        GraphicsPath p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    static void Setup(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
    }

    // Fills a shape from the bottom of the given bounds up to the charge level.
    static void Fill(Graphics g, GraphicsPath p, RectangleF bounds, int pct, Color level)
    {
        RectangleF b = RectangleF.Inflate(bounds, 1, 1);
        float cut = Math.Max(0.001f, Math.Min(0.998f, (1 + bounds.Height * (1 - pct / 100f)) / b.Height));
        using (LinearGradientBrush br = new LinearGradientBrush(b, level, level, 90f))
        {
            Color none = Color.FromArgb(0, level);
            ColorBlend cb = new ColorBlend();
            cb.Colors = new Color[] { none, none, level, level };
            cb.Positions = new float[] { 0f, cut, cut + 0.001f, 1f };
            br.InterpolationColors = cb;
            g.FillPath(br, p);
        }
    }

    // Headphones: a band and two ear cups that fill with the charge level.
    static void Headphones(Graphics g, RectangleF r, int pct, Color line, Color level, float stroke, float gap)
    {
        float cw = r.Width * 0.3f, ch = r.Height * 0.5f, top = r.Bottom - ch;
        using (Pen pen = new Pen(line, stroke))
        {
            float x = r.X + cw / 2, w = r.Width - cw;
            using (GraphicsPath band = new GraphicsPath())
            {
                band.AddLine(x, top, x, r.Y + stroke / 2 + w / 2);
                band.AddArc(x, r.Y + stroke / 2, w, w, 180, 180);
                band.AddLine(x + w, r.Y + stroke / 2 + w / 2, x + w, top);
                g.DrawPath(pen, band);
            }
            foreach (float cx in new float[] { r.X, r.Right - cw })
            {
                RectangleF cup = new RectangleF(cx, top, cw, ch);
                using (GraphicsPath p = Round(RectangleF.Inflate(cup, -stroke / 2, -stroke / 2), cw * 0.42f)) g.DrawPath(pen, p);
                if (pct <= 0) continue;
                RectangleF n = RectangleF.Inflate(cup, -(stroke + gap), -(stroke + gap));
                using (GraphicsPath p = Round(n, n.Width * 0.42f)) Fill(g, p, n, pct, level);
            }
        }
    }

    // Mouse silhouette whose body fills from the bottom with the charge level.
    static void Mouse(Graphics g, RectangleF r, int pct, Color line, Color level, float stroke, float gap)
    {
        RectangleF o = RectangleF.Inflate(r, -stroke / 2, -stroke / 2);
        using (GraphicsPath p = Round(o, o.Width / 2))
        using (Pen pen = new Pen(line, stroke)) g.DrawPath(pen, p);

        if (pct > 0)
        {
            RectangleF n = RectangleF.Inflate(r, -(stroke + gap), -(stroke + gap));
            using (GraphicsPath p = Round(n, n.Width / 2)) Fill(g, p, n, pct, level);
        }
        float w = Math.Max(stroke * 1.3f, r.Width * 0.12f), cx = r.X + r.Width / 2;
        using (GraphicsPath p = Round(new RectangleF(cx - w / 2, r.Y + r.Height * 0.2f, w, r.Height * 0.22f), w / 2))
        using (Brush br = new SolidBrush(line)) g.FillPath(br, p);
    }

    static GraphicsPath Text(string text)
    {
        GraphicsPath p = new GraphicsPath();
        using (FontFamily ff = new FontFamily("Segoe UI"))
            p.AddString(text, ff, (int)FontStyle.Bold, 100f, PointF.Empty, StringFormat.GenericTypographic);
        return p;
    }

    static void Place(GraphicsPath p, float sx, float sy, float left, float top)
    {
        RectangleF r = p.GetBounds();
        using (Matrix m = new Matrix())
        {
            m.Translate(left, top);
            m.Scale(sx, sy);
            m.Translate(-r.X, -r.Y);
            p.Transform(m);
        }
    }

    static string Label(int pct) { return pct > 0 ? pct + "%" : "\u2013"; }

    // Digit height on a taskbar of the given height; whole pixels keep the edges sharp.
    static float DigitHeight(int barHeight) { return (float)Math.Round(Math.Min(barHeight * 0.44f, 20f)); }

    static float LabelScale(int h)
    {
        using (GraphicsPath zero = Text("0")) return DigitHeight(h) / zero.GetBounds().Height;
    }

    public static int WidgetWidth(int h, int pct)
    {
        using (GraphicsPath p = Text(Label(pct)))
        {
            RectangleF r = p.GetBounds();
            return (int)Math.Ceiling(r.Width * LabelScale(h)) + h / 2;
        }
    }

    // Taskbar widget: just the percentage.
    public static Bitmap TaskbarWidget(Size s, int pct, Color digits, bool light, bool hover)
    {
        Bitmap bmp = new Bitmap(s.Width, s.Height, PixelFormat.Format32bppPArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        using (GraphicsPath p = Text(Label(pct)))
        using (Brush b = new SolidBrush(digits))
        {
            Setup(g);
            g.Clear(Color.FromArgb(1, 0, 0, 0)); // almost invisible, but clickable everywhere
            if (hover)
                using (GraphicsPath h = Round(new RectangleF(0, 2, s.Width, s.Height - 4), 4))
                using (Brush bh = new SolidBrush(light ? Color.FromArgb(28, 0, 0, 0) : Color.FromArgb(28, 255, 255, 255))) g.FillPath(bh, h);
            RectangleF r = p.GetBounds();
            float k = LabelScale(s.Height);
            Place(p, k, k, (float)Math.Round((s.Width - r.Width * k) / 2), (float)Math.Round((s.Height - r.Height * k) / 2));
            g.FillPath(b, p);
        }
        return bmp;
    }

    // Fallback tray icon: the number stretched to the icon width.
    public static Bitmap TrayIcon(Size s, int pct, Color digits)
    {
        Bitmap bmp = new Bitmap(s.Width, s.Height);
        using (Graphics g = Graphics.FromImage(bmp))
        using (GraphicsPath p = Text(pct > 0 ? pct.ToString() : "\u2013"))
        using (Brush b = new SolidBrush(digits))
        {
            Setup(g);
            RectangleF r = p.GetBounds();
            float sx = s.Width / r.Width, sy = Math.Min(s.Height * 0.85f / r.Height, sx * 1.45f);
            sx = Math.Min(sx, sy * 1.1f);
            Place(p, sx, sy, (s.Width - r.Width * sx) / 2, (s.Height - r.Height * sy) / 2);
            g.FillPath(b, p);
        }
        return bmp;
    }

    public static Bitmap Swatch(Color c)
    {
        Bitmap bmp = new Bitmap(16, 16);
        using (Graphics g = Graphics.FromImage(bmp))
        using (GraphicsPath p = Round(new RectangleF(2, 2, 12, 12), 3))
        using (Brush b = new SolidBrush(c))
        using (Pen pen = new Pen(Color.FromArgb(120, 128, 128, 128)))
        {
            Setup(g);
            g.FillPath(b, p);
            g.DrawPath(pen, p);
        }
        return bmp;
    }

    // Flyout card, laid out on a 300x136 grid and scaled by k.
    public static void Card(Graphics g, float k, string name, bool headset, int pct, string status, bool light)
    {
        Setup(g);
        Color back = light ? Color.FromArgb(249, 249, 249) : Color.FromArgb(32, 32, 34);
        Color text = light ? Color.FromArgb(28, 28, 28) : Color.White;
        Color dim = light ? Color.FromArgb(100, 100, 100) : Color.FromArgb(165, 165, 170);
        Color track = light ? Color.FromArgb(225, 225, 228) : Color.FromArgb(58, 58, 62);
        Color level = Level(pct);
        g.Clear(back);
        Color line = pct > 0 ? text : dim;
        if (headset) Headphones(g, new RectangleF(17 * k, 30 * k, 72 * k, 76 * k), pct, line, level, 3 * k, 2.5f * k);
        else Mouse(g, new RectangleF(26 * k, 24 * k, 54 * k, 88 * k), pct, line, level, 3 * k, 3 * k);

        float x = 106 * k, w = 170 * k;
        using (Font title = new Font("Segoe UI Semibold", 13 * k, GraphicsUnit.Pixel))
        using (Font big = new Font("Segoe UI Semibold", 38 * k, GraphicsUnit.Pixel))
        using (Font small = new Font("Segoe UI", 12 * k, GraphicsUnit.Pixel))
        using (Brush bText = new SolidBrush(text))
        using (Brush bDim = new SolidBrush(dim))
        using (Brush bTrack = new SolidBrush(track))
        using (Brush bLevel = new SolidBrush(level))
        using (StringFormat sf = new StringFormat(StringFormat.GenericTypographic))
        {
            sf.FormatFlags |= StringFormatFlags.NoWrap;
            g.DrawString(name, title, bDim, x, 16 * k, sf);
            g.DrawString(pct > 0 ? pct + "%" : "\u2013", big, bText, x - 1 * k, 30 * k, sf);
            using (GraphicsPath p = Round(new RectangleF(x, 86 * k, w, 6 * k), 3 * k)) g.FillPath(bTrack, p);
            if (pct > 0)
                using (GraphicsPath p = Round(new RectangleF(x, 86 * k, Math.Max(6 * k, w * pct / 100f), 6 * k), 3 * k)) g.FillPath(bLevel, p);
            g.DrawString(status, small, bDim, x, 101 * k, sf);
        }
    }

    static Bitmap AppIcon(int n)
    {
        Bitmap bmp = new Bitmap(n, n);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            Setup(g);
            RectangleF r = new RectangleF(0, 0, n, n);
            using (GraphicsPath p = Round(r, n * 0.23f))
            using (LinearGradientBrush b = new LinearGradientBrush(RectangleF.Inflate(r, 1, 1), Color.FromArgb(52, 58, 82), Color.FromArgb(20, 22, 34), 60f))
                g.FillPath(b, p);
            float h = n * 0.76f, w = h * 0.62f, s = Math.Max(1f, n * 0.05f);
            Mouse(g, new RectangleF((n - w) / 2, (n - h) / 2, w, h), 72, Color.White, Level(100), s, s * 0.8f);
        }
        return bmp;
    }

    // Classic 32-bit DIB icon entry: header, bottom-up BGRA pixels, empty mask.
    static byte[] Dib(Bitmap b)
    {
        int n = b.Width;
        using (MemoryStream ms = new MemoryStream())
        using (BinaryWriter w = new BinaryWriter(ms))
        {
            w.Write(40); w.Write(n); w.Write(n * 2); w.Write((short)1); w.Write((short)32);
            for (int i = 0; i < 6; i++) w.Write(0);
            for (int y = n - 1; y >= 0; y--)
                for (int x = 0; x < n; x++) w.Write(b.GetPixel(x, y).ToArgb());
            w.Write(new byte[(n + 31) / 32 * 4 * n]);
            return ms.ToArray();
        }
    }

    // Writes a multi-size .ico: PNG for 256 px, DIB for the rest.
    public static void SaveAppIcon(string file)
    {
        int[] sizes = { 16, 20, 24, 32, 48, 64, 128, 256 };
        List<byte[]> png = new List<byte[]>();
        foreach (int n in sizes)
            using (Bitmap b = AppIcon(n))
            using (MemoryStream ms = new MemoryStream()) 
            {
                if (n < 256) { png.Add(Dib(b)); continue; }
                b.Save(ms, ImageFormat.Png);
                png.Add(ms.ToArray());
            }
        using (BinaryWriter w = new BinaryWriter(File.Create(file)))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int off = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] % 256)); w.Write((byte)(sizes[i] % 256)); w.Write((short)0);
                w.Write((short)1); w.Write((short)32); w.Write(png[i].Length); w.Write(off);
                off += png[i].Length;
            }
            foreach (byte[] b in png) w.Write(b);
        }
    }
}
