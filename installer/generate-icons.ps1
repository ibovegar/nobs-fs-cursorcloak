# Renders installer/assets/logo.svg (the CursorCloak logo, 28 x 28) into the app's and the
# installer's images:
#   icon.png     256 px (also embedded in the exe: the window's header logo)
#   icon.ico     16-256 px (the exe, the tray, the installer)
#   header.bmp   150 x 57, sidebar.bmp 164 x 314 (the installer's pages)
#
# The logo is a rounded square with a linear gradient and one white path (absolute M / C /
# V / H / Z commands only), drawn here with GDI+, so no SVG tool is needed. Keep logo.svg
# within that. Run: pnpm icons (then commit the images).

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

public static class LogoRenderer
{
    static float F(string s) { return float.Parse(s, CultureInfo.InvariantCulture); }

    static string Attr(string tag, string name)
    {
        var m = Regex.Match(tag, "\\b" + name + "=\"([^\"]*)\"");
        return m.Success ? m.Groups[1].Value : null;
    }

    static Color Hex(string hex)
    {
        hex = hex.TrimStart('#');
        return Color.FromArgb(Convert.ToInt32(hex.Substring(0, 2), 16), Convert.ToInt32(hex.Substring(2, 2), 16),
            Convert.ToInt32(hex.Substring(4, 2), 16));
    }

    /// <summary>An SVG path with absolute M, C, V, H, L, Z commands.</summary>
    static GraphicsPath ParsePath(string d)
    {
        var path = new GraphicsPath(FillMode.Winding);
        var tokens = Regex.Matches(d, "[MCVHLZ]|-?[0-9]*\\.?[0-9]+(?:e-?[0-9]+)?");
        int i = 0;
        char cmd = 'M';
        PointF cur = PointF.Empty, start = PointF.Empty;
        Func<float> next = () => F(tokens[i++].Value);
        while (i < tokens.Count)
        {
            string t = tokens[i].Value;
            if (Regex.IsMatch(t, "^[MCVHLZ]$")) { cmd = t[0]; i++; if (cmd != 'Z') continue; }
            switch (cmd)
            {
                case 'M':
                    path.StartFigure();
                    cur = start = new PointF(next(), next());
                    cmd = 'L';
                    break;
                case 'L':
                {
                    var p = new PointF(next(), next());
                    path.AddLine(cur, p); cur = p;
                    break;
                }
                case 'V':
                {
                    var p = new PointF(cur.X, next());
                    path.AddLine(cur, p); cur = p;
                    break;
                }
                case 'H':
                {
                    var p = new PointF(next(), cur.Y);
                    path.AddLine(cur, p); cur = p;
                    break;
                }
                case 'C':
                {
                    var c1 = new PointF(next(), next());
                    var c2 = new PointF(next(), next());
                    var p = new PointF(next(), next());
                    path.AddBezier(cur, c1, c2, p); cur = p;
                    break;
                }
                case 'Z':
                    path.CloseFigure();
                    cur = start;
                    cmd = 'M';
                    break;
                default:
                    throw new Exception("Unsupported path command " + cmd);
            }
        }
        return path;
    }

    static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.Left, r.Top, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>The logo at size x size px, transparent around the rounded square.</summary>
    public static Bitmap Render(string svgFile, int size)
    {
        string svg = File.ReadAllText(svgFile);
        float view = F(Regex.Match(svg, "viewBox=\"0 0 ([0-9.]+)").Groups[1].Value);
        string rect = Regex.Match(svg, "<rect[^>]*>").Value;
        string pathTag = Regex.Match(svg, "<path[^>]*>").Value;
        string grad = Regex.Match(svg, "<linearGradient[^>]*>").Value;
        var stops = Regex.Matches(svg, "<stop[^>]*stop-color=\"(#[0-9A-Fa-f]{6})\"");

        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.CompositingQuality = CompositingQuality.HighQuality;
            g.Clear(Color.Transparent);
            g.ScaleTransform(size / view, size / view);

            var r = new RectangleF(F(Attr(rect, "x")), F(Attr(rect, "y")), F(Attr(rect, "width")), F(Attr(rect, "height")));
            using (var shape = RoundRect(r, F(Attr(rect, "rx"))))
            using (var brush = new LinearGradientBrush(
                new PointF(F(Attr(grad, "x1")), F(Attr(grad, "y1"))),
                new PointF(F(Attr(grad, "x2")), F(Attr(grad, "y2"))),
                Hex(stops[0].Groups[1].Value), Hex(stops[stops.Count - 1].Groups[1].Value)))
            {
                brush.WrapMode = WrapMode.TileFlipXY;
                g.FillPath(brush, shape);
            }

            using (var mark = ParsePath(Attr(pathTag, "d")))
            using (var white = new SolidBrush(Color.White))
            {
                g.FillPath(white, mark);
                string sw = Attr(pathTag, "stroke-width");
                if (sw != null)
                {
                    using (var pen = new Pen(Color.White, F(sw))) g.DrawPath(pen, mark);
                }
            }
        }
        return bmp;
    }

    /// <summary>An .ico: classic 32-bit DIB frames up to 64 px (every Windows API reads them), PNG for larger.</summary>
    public static void WriteIco(string svgFile, string outFile, int[] sizes)
    {
        var frames = new List<byte[]>();
        foreach (int s in sizes)
        {
            using (var bmp = Render(svgFile, s)) frames.Add(s > 64 ? Png(bmp) : Dib(bmp));
        }
        using (var fs = File.Create(outFile))
        using (var w = new BinaryWriter(fs))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                int s = sizes[i];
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

    /// <summary>The logo centred on a background colour, for the installer's bitmaps.</summary>
    public static void WriteBanner(string svgFile, string outFile, int width, int height, string bgHex, double logoScale)
    {
        int logo = (int)Math.Floor(Math.Min(width, height) * logoScale);
        using (var canvas = new Bitmap(width, height, PixelFormat.Format24bppRgb))
        using (var g = Graphics.FromImage(canvas))
        using (var mark = Render(svgFile, logo))
        {
            g.Clear(Hex(bgHex));
            g.DrawImage(mark, (width - logo) / 2, (height - logo) / 2, logo, logo);
            canvas.Save(outFile, ImageFormat.Bmp);
        }
    }
}
'@

$assets = Join-Path $PSScriptRoot 'assets'
$svg = Join-Path $assets 'logo.svg'
# The installer pages' background: --bg of the Nobs look (plum).
$bg = '#0A090F'

$png = [LogoRenderer]::Render($svg, 256)
$png.Save((Join-Path $assets 'icon.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$png.Dispose()
Write-Host 'Wrote icon.png (256 x 256)'

[LogoRenderer]::WriteIco($svg, (Join-Path $assets 'icon.ico'), [int[]](16, 20, 24, 32, 40, 48, 64, 256))
Write-Host 'Wrote icon.ico (16-256)'

[LogoRenderer]::WriteBanner($svg, (Join-Path $assets 'header.bmp'), 150, 57, $bg, 0.72)
[LogoRenderer]::WriteBanner($svg, (Join-Path $assets 'sidebar.bmp'), 164, 314, $bg, 0.55)
Write-Host 'Wrote header.bmp (150 x 57), sidebar.bmp (164 x 314)'
