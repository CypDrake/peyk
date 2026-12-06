# ASCII only: Windows PowerShell 5.1 reads BOM-less UTF-8 scripts in the system code page.
#
# Draws the Peyk logo from one geometry definition and writes every asset from it:
#   peyk.ico (16-256 px, used as the application icon), logo.svg, logo-256.png, logo-512.png
#
# Usage:  powershell -ExecutionPolicy Bypass -File logo\logo-uret.ps1
param([string]$Cikti = $PSScriptRoot)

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
using System.Runtime.InteropServices;
using System.Text;

// All geometry lives in a 100 x 100 design space: a rounded blue tile with a white double chevron.
public static class PeykLogo
{
    const string ColorFrom = "#3FB6FF", ColorTo = "#1D4ED8";
    const float CornerRadius = 23f, StrokeWidth = 12f;

    static readonly PointF[][] Chevrons =
    {
        new[] { new PointF(24, 27), new PointF(47, 50), new PointF(24, 73) },
        new[] { new PointF(53, 27), new PointF(76, 50), new PointF(53, 73) },
    };

    // Small sizes use more of the canvas and heavier strokes so the mark stays readable at 16 px.
    static float Inset(int size) { return size <= 24 ? 1.5f : 4f; }
    static float Boost(int size) { return size <= 20 ? 1.22f : size <= 32 ? 1.1f : 1f; }

    static GraphicsPath Rounded(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath();
        float d = r * 2;
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    static void Draw(Graphics g, int size)
    {
        float inset = Inset(size);
        using (var path = Rounded(inset, inset, 100 - 2 * inset, 100 - 2 * inset, CornerRadius))
        using (var brush = new LinearGradientBrush(new PointF(0, 0), new PointF(100, 100),
                   ColorTranslator.FromHtml(ColorFrom), ColorTranslator.FromHtml(ColorTo)))
            g.FillPath(brush, path);

        using (var pen = new Pen(Color.White, StrokeWidth * Boost(size)))
        {
            pen.StartCap = LineCap.Round;
            pen.EndCap = LineCap.Round;
            pen.LineJoin = LineJoin.Round;
            foreach (var chevron in Chevrons) g.DrawLines(pen, chevron);
        }
    }

    // Drawn several times larger and scaled down: smoother edges than drawing at the target size.
    public static Bitmap Render(int size)
    {
        int factor = size >= 128 ? 3 : 8;
        int big = size * factor;
        using (var hi = new Bitmap(big, big, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(hi))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                g.ScaleTransform(big / 100f, big / 100f);
                Draw(g, size);
            }
            var lo = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(lo))
            using (var attrs = new ImageAttributes())
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingMode = CompositingMode.SourceCopy;
                attrs.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(hi, new Rectangle(0, 0, size, size), 0, 0, big, big, GraphicsUnit.Pixel, attrs);
            }
            return lo;
        }
    }

    static byte[] Png(Bitmap bmp)
    {
        using (var ms = new MemoryStream())
        {
            bmp.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
    }

    // 32-bit BGRA bitmap as stored inside an .ico: header with doubled height, rows bottom-up, then an empty 1-bit mask.
    static byte[] Dib(Bitmap bmp)
    {
        int n = bmp.Width;
        int maskStride = ((n + 31) / 32) * 4;
        using (var ms = new MemoryStream())
        using (var w = new BinaryWriter(ms))
        {
            w.Write(40); w.Write(n); w.Write(n * 2); w.Write((short)1); w.Write((short)32); w.Write(0);
            w.Write(n * n * 4 + maskStride * n); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
            var data = bmp.LockBits(new Rectangle(0, 0, n, n), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var row = new byte[n * 4];
            for (int y = n - 1; y >= 0; y--)
            {
                Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), row, 0, row.Length);
                w.Write(row);
            }
            bmp.UnlockBits(data);
            w.Write(new byte[maskStride * n]);
            w.Flush();
            return ms.ToArray();
        }
    }

    // The 256 px image is stored as PNG (as Windows expects), smaller ones as plain bitmaps.
    public static void WriteIco(string path, int[] sizes)
    {
        var images = new List<byte[]>();
        foreach (int size in sizes)
            using (var bmp = Render(size))
                images.Add(size >= 256 ? Png(bmp) : Dib(bmp));

        using (var fs = File.Create(path))
        using (var w = new BinaryWriter(fs))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                byte dim = (byte)(sizes[i] >= 256 ? 0 : sizes[i]);
                w.Write(dim); w.Write(dim); w.Write((byte)0); w.Write((byte)0);
                w.Write((short)1); w.Write((short)32);
                w.Write(images[i].Length); w.Write(offset);
                offset += images[i].Length;
            }
            foreach (var image in images) w.Write(image);
        }
    }

    public static void WritePng(string path, int size)
    {
        using (var bmp = Render(size)) bmp.Save(path, ImageFormat.Png);
    }

    static string N(float v) { return v.ToString("0.##", CultureInfo.InvariantCulture); }

    public static string Svg()
    {
        float inset = Inset(256);
        var sb = new StringBuilder();
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 100 100\" width=\"256\" height=\"256\" role=\"img\">\n");
        sb.Append("  <title>Peyk</title>\n");
        sb.Append("  <defs>\n    <linearGradient id=\"g\" x1=\"0\" y1=\"0\" x2=\"1\" y2=\"1\">\n");
        sb.Append("      <stop offset=\"0\" stop-color=\"").Append(ColorFrom).Append("\"/>\n");
        sb.Append("      <stop offset=\"1\" stop-color=\"").Append(ColorTo).Append("\"/>\n");
        sb.Append("    </linearGradient>\n  </defs>\n");
        sb.Append("  <rect x=\"").Append(N(inset)).Append("\" y=\"").Append(N(inset)).Append("\" width=\"").Append(N(100 - 2 * inset))
          .Append("\" height=\"").Append(N(100 - 2 * inset)).Append("\" rx=\"").Append(N(CornerRadius)).Append("\" fill=\"url(#g)\"/>\n");
        sb.Append("  <g fill=\"none\" stroke=\"#FFFFFF\" stroke-width=\"").Append(N(StrokeWidth)).Append("\" stroke-linecap=\"round\" stroke-linejoin=\"round\">\n");
        foreach (var chevron in Chevrons)
        {
            sb.Append("    <polyline points=\"");
            for (int i = 0; i < chevron.Length; i++)
                sb.Append(i > 0 ? " " : "").Append(N(chevron[i].X)).Append(",").Append(N(chevron[i].Y));
            sb.Append("\"/>\n");
        }
        sb.Append("  </g>\n</svg>\n");
        return sb.ToString();
    }
}
'@

New-Item -ItemType Directory -Force -Path $Cikti | Out-Null
[PeykLogo]::WriteIco((Join-Path $Cikti 'peyk.ico'), @(16, 20, 24, 32, 40, 48, 64, 128, 256))
[PeykLogo]::WritePng((Join-Path $Cikti 'logo-256.png'), 256)
[PeykLogo]::WritePng((Join-Path $Cikti 'logo-512.png'), 512)
[System.IO.File]::WriteAllText((Join-Path $Cikti 'logo.svg'), [PeykLogo]::Svg(), (New-Object System.Text.UTF8Encoding($false)))
Get-ChildItem $Cikti -File | Select-Object Name, Length | Format-Table -AutoSize | Out-String
