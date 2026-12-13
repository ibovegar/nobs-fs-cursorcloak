# Builds the app's and the installer's images from the logo's PNGs (installer/assets/logo), each
# the tile edge to edge (no margin):
#   logo-master.png: the logo at full resolution (917 px);
#   logo-16, -24, -32, -48, -256 px: made for their size, used as they are.
# Writes:
#   icon.png     256 px
#   icon.ico     16-256 px, the logo (the exe in Explorer, the shortcuts, the installer). The sizes
#                Windows also asks for (20, 40, 64: display scaling) are scaled from the master.
#   mouse.ico    16-64 px, the mouse alone (cut out of the master, 7/8 tall, centred): the
#                window's title bar and its taskbar button.
#   tray.ico     16-32 px, the same a little bigger (15/16 tall): the tray.
#   header.bmp   150 x 57, sidebar.bmp 164 x 314 (the installer's pages)
# Run: pnpm icons (then commit the images).

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class LogoImages
{
    static string dir;

    public static void SetSource(string logoDir) { dir = logoDir; }

    /// <summary>A logo PNG as a 32-bit ARGB bitmap (it may be stored otherwise).</summary>
    static Bitmap Load(string name)
    {
        using (var src = (Bitmap)Image.FromFile(Path.Combine(dir, name)))
        {
            var bmp = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp)) g.DrawImage(src, 0, 0, src.Width, src.Height);
            return bmp;
        }
    }

    static Bitmap Load(int size)
    {
        var bmp = Load("logo-" + size + ".png");
        if (bmp.Width != size || bmp.Height != size)
            throw new Exception("logo-" + size + ".png is " + bmp.Width + " x " + bmp.Height);
        return bmp;
    }

    /// <summary>Scales down in halving steps, then to the size: sharp, no aliasing.</summary>
    static Bitmap Scale(Bitmap src, int size)
    {
        Bitmap cur = src;
        while (cur.Width / 2 >= size * 2)
        {
            var half = Resize(cur, cur.Width / 2);
            if (cur != src) cur.Dispose();
            cur = half;
        }
        var result = Resize(cur, size);
        if (cur != src) cur.Dispose();
        return result;
    }

    static Bitmap Resize(Bitmap src, int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        using (var attrs = new ImageAttributes())
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            attrs.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(src, new Rectangle(0, 0, size, size), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, attrs);
        }
        return bmp;
    }

    /// <summary>The frame for an icon size: its own PNG if there is one, else scaled from the master.</summary>
    public static Bitmap Frame(int size)
    {
        if (File.Exists(Path.Combine(dir, "logo-" + size + ".png"))) return Load(size);
        using (var master = Load("logo-master.png")) return Scale(master, size);
    }

    public static void WritePng(int size, string outFile)
    {
        using (var bmp = Frame(size)) bmp.Save(outFile, ImageFormat.Png);
    }

    /// <summary>An .ico: classic 32-bit DIB frames up to 64 px (every Windows API reads them), PNG for larger.</summary>
    public static void WriteIco(string outFile, int[] sizes)
    {
        var bitmaps = new List<Bitmap>();
        foreach (int s in sizes) bitmaps.Add(Frame(s));
        WriteIcoFrames(outFile, bitmaps);
        foreach (var b in bitmaps) b.Dispose();
    }

    /// <summary>Square frames, smallest first, into an .ico.</summary>
    static void WriteIcoFrames(string outFile, List<Bitmap> bitmaps)
    {
        var frames = new List<byte[]>();
        foreach (var bmp in bitmaps) frames.Add(bmp.Width > 64 ? Png(bmp) : Dib(bmp));
        using (var fs = File.Create(outFile))
        using (var w = new BinaryWriter(fs))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)bitmaps.Count);
            int offset = 6 + 16 * bitmaps.Count;
            for (int i = 0; i < bitmaps.Count; i++)
            {
                int s = bitmaps[i].Width;
                w.Write((byte)(s >= 256 ? 0 : s)); w.Write((byte)(s >= 256 ? 0 : s));
                w.Write((byte)0); w.Write((byte)0);
                w.Write((short)1); w.Write((short)32);
                w.Write(frames[i].Length); w.Write(offset);
                offset += frames[i].Length;
            }
            foreach (var f in frames) w.Write(f);
        }
    }

    static byte[] Png(Bitmap bmp)
    {
        using (var ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Png); return ms.ToArray(); }
    }

    static byte[] Dib(Bitmap bmp)
    {
        int s = bmp.Width;
        int maskStride = ((s + 31) / 32) * 4;
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(40); w.Write(s); w.Write(s * 2); w.Write((short)1); w.Write((short)32);
            w.Write(0); w.Write(s * s * 4 + maskStride * s); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
            for (int y = s - 1; y >= 0; y--)
                for (int x = 0; x < s; x++)
                {
                    var c = bmp.GetPixel(x, y);
                    w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A);
                }
            // AND mask: all zero (the alpha channel decides).
            w.Write(new byte[maskStride * s]);
            return ms.ToArray();
        }
    }

    /// <summary>
    /// The mouse alone, cut out of the master: its outline row by row (the outermost pixels of
    /// its bright rim), filled between, trimmed a little so no tile colour shows on its edge.
    /// </summary>
    static Bitmap MouseCutout()
    {
        const int Bright = 300;  // R + G + B: the rim; the tile is about 110
        const int Trim = 4;      // master px
        using (var master = Load("logo-master.png"))
        {
            int w = master.Width, h = master.Height;
            var left = new int[h];
            var right = new int[h];
            int top = -1, bottom = -1;
            for (int y = 0; y < h; y++)
            {
                left[y] = -1; right[y] = -1;
                for (int x = 0; x < w; x++)
                {
                    var c = master.GetPixel(x, y);
                    if (c.A < 200 || c.R + c.G + c.B < Bright) continue;
                    if (left[y] < 0) left[y] = x;
                    right[y] = x;
                }
                // A row of the mouse: a wide span (not a stray highlight on the tile).
                if (right[y] - left[y] <= w / 8) { left[y] = -1; right[y] = -1; }
            }
            // The mouse: the longest unbroken run of such rows. (The tile's bright top rim is a
            // wide span too: counted in, it left empty rows above the mouse and pushed it down.)
            for (int y = 0, run = 0; y < h; y++)
            {
                run = left[y] >= 0 ? run + 1 : 0;
                if (run > bottom - top) { top = y - run + 1; bottom = y; }
            }
            if (top < 0) throw new Exception("The mouse was not found in logo-master.png");
            top += Trim; bottom -= Trim;
            int x0 = w, x1 = 0;
            for (int y = top; y <= bottom; y++)
            {
                if (left[y] < 0) continue;
                x0 = Math.Min(x0, left[y] + Trim);
                x1 = Math.Max(x1, right[y] - Trim);
            }
            var cut = new Bitmap(x1 - x0 + 1, bottom - top + 1, PixelFormat.Format32bppArgb);
            for (int y = top; y <= bottom; y++)
            {
                if (left[y] < 0) continue;
                for (int x = left[y] + Trim; x <= right[y] - Trim; x++)
                    cut.SetPixel(x - x0, y - top, master.GetPixel(x, y));
            }
            return cut;
        }
    }

    /// <summary>Scales to width x height in halving steps, then to the size.</summary>
    static Bitmap ScaleTo(Bitmap src, int width, int height)
    {
        Bitmap cur = src;
        while (cur.Width / 2 >= width * 2 && cur.Height / 2 >= height * 2)
        {
            var half = ResizeTo(cur, cur.Width / 2, cur.Height / 2);
            if (cur != src) cur.Dispose();
            cur = half;
        }
        var result = ResizeTo(cur, width, height);
        if (cur != src) cur.Dispose();
        return result;
    }

    static Bitmap ResizeTo(Bitmap src, int width, int height)
    {
        var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        using (var attrs = new ImageAttributes())
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            attrs.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(src, new Rectangle(0, 0, width, height), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, attrs);
        }
        return bmp;
    }

    /// <summary>
    /// The mouse alone on transparent, `fill` of the icon tall and centred: on a dark taskbar the
    /// logo's dark tile vanishes and left the mouse half as big. On whole pixels in its true
    /// proportions, centred (an odd spare row or column below or right).
    /// </summary>
    public static void WriteMouseIco(string outFile, int[] sizes, double fill)
    {
        using (var cut = MouseCutout())
        {
            var frames = new List<Bitmap>();
            foreach (int s in sizes)
            {
                double h = s * fill;
                double w = (double)cut.Width * h / cut.Height;
                var canvas = new Bitmap(s, s, PixelFormat.Format32bppArgb);
                // Whole pixels, true proportions: drawn between pixels the small sizes smeared, and
                // widened to centre exactly the mouse looked stretched. An odd spare row or column
                // goes below or right: half a pixel off centre, not blurred or deformed.
                int hi = (int)Math.Round(h);
                int wi = (int)Math.Round(w);
                using (var mark = ScaleTo(cut, wi, hi))
                using (var g = Graphics.FromImage(canvas))
                {
                    g.DrawImage(mark, (s - wi) / 2, (s - hi) / 2, wi, hi);
                }
                frames.Add(canvas);
            }
            WriteIcoFrames(outFile, frames);
            foreach (var f in frames) f.Dispose();
        }
    }

    /// <summary>The logo centred on a background colour, for the installer's bitmaps (from the master).</summary>
    public static void WriteBanner(string outFile, int width, int height, string bgHex, double logoScale)
    {
        int logo = (int)Math.Floor(Math.Min(width, height) * logoScale);
        var bg = ColorTranslator.FromHtml(bgHex);
        using (var master = Load("logo-master.png"))
        using (var mark = Scale(master, logo))
        using (var canvas = new Bitmap(width, height, PixelFormat.Format24bppRgb))
        using (var g = Graphics.FromImage(canvas))
        {
            g.Clear(bg);
            g.DrawImage(mark, (width - logo) / 2, (height - logo) / 2, logo, logo);
            canvas.Save(outFile, ImageFormat.Bmp);
        }
    }
}
'@

$assets = Join-Path $PSScriptRoot 'assets'
[LogoImages]::SetSource((Join-Path $assets 'logo'))
# The installer pages' background: --bg of the Nobs look (plum).
$bg = '#0A090F'

[LogoImages]::WritePng(256, (Join-Path $assets 'icon.png'))
Write-Host 'Wrote icon.png (256 x 256)'

[LogoImages]::WriteIco((Join-Path $assets 'icon.ico'), [int[]](16, 20, 24, 32, 40, 48, 64, 256))
Write-Host 'Wrote icon.ico (16-256)'

[LogoImages]::WriteMouseIco((Join-Path $assets 'mouse.ico'), [int[]](16, 20, 24, 32, 40, 48, 64), 7 / 8)
Write-Host 'Wrote mouse.ico (16-64, the mouse alone: title bar, taskbar)'
[LogoImages]::WriteMouseIco((Join-Path $assets 'tray.ico'), [int[]](16, 20, 24, 32), 15 / 16)
Write-Host 'Wrote tray.ico (16-32, the mouse alone, a little bigger: the tray)'

[LogoImages]::WriteBanner((Join-Path $assets 'header.bmp'), 150, 57, $bg, 0.72)
[LogoImages]::WriteBanner((Join-Path $assets 'sidebar.bmp'), 164, 314, $bg, 0.54)
Write-Host 'Wrote header.bmp (150 x 57), sidebar.bmp (164 x 314)'
