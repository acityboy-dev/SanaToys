<#
.SYNOPSIS
    Generate the application icon (Assets/US88Control.ico) and a preview sheet.

.DESCRIPTION
    The icon is drawn here rather than stored as a binary blob so it stays editable:
    the subject is the thing the app drives -- the 8.8" panel, a 1:4 portrait screen,
    inside its RGB ring -- and every number below is a fraction of the canvas, so
    changing the design means changing one line, not repainting nine bitmaps.

    Artwork is size-specific on purpose. At 16-24 px the ring collapses into a smudge
    and the 1:4 screen becomes a hairline, so those sizes drop the ring and widen the
    screen. 32 px and up get the full composition. This is why the file is generated
    per size instead of one 256 px master being downscaled.

    Each size is supersampled 4x and reduced with bicubic interpolation, which is what
    keeps the rounded corners clean at 16 px.

    Container layout follows the conventional one: 32-bit DIB entries up to 64 px,
    PNG for 128 and 256. System.Drawing.Icon -- which the tray icon uses -- is not
    reliable at reading PNG-compressed entries at small sizes, and the small sizes are
    exactly the ones it asks for.

.PARAMETER OutIco
    Where to write the icon. Defaults to the app's Assets folder.

.PARAMETER Preview
    Also write a preview sheet showing every size on light and dark grounds.
#>
param(
    [string]$OutIco = "$PSScriptRoot\..\src\US88Control.App\Assets\US88Control.ico",
    [string]$Preview = "$PSScriptRoot\..\src\US88Control.App\Assets\icon-preview.png"
)

$ErrorActionPreference = 'Stop'

$cs = @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class IconGen
{
    static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2f;
        if (d <= 0.01f) { p.AddRectangle(r); return p; }
        d = Math.Min(d, Math.Min(r.Width, r.Height));
        p.AddArc(r.Left, r.Top, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    static Color Lerp(Color a, Color b, float t)
    {
        return Color.FromArgb(255,
            (int)(a.R + (b.R - a.R) * t),
            (int)(a.G + (b.G - a.G) * t),
            (int)(a.B + (b.B - a.B) * t));
    }

    public static Bitmap Render(int size)
    {
        const int ss = 4;
        int n = size * ss;

        // Three tiers, because one composition cannot serve 16 px and 256 px.
        //
        // The dark container that makes the large icon look like a device is exactly
        // what kills it in the taskbar: at 16 px a near-black rounded square on a dark
        // taskbar is invisible, and all that survives is a few blue pixels. So the
        // small tier drops the container and draws the glyph itself, large and
        // saturated, which reads on a light and a dark taskbar alike.
        // Every size draws the same three things -- body, ring, panel -- so the mark is
        // recognisably itself at 16 px and at 256 px. Only the execution changes:
        // `detail` adds the touches that need pixels to exist.
        //
        // Dropping the body below 32 px was tried and rejected: it left a bare capsule
        // that shared nothing with the large icon but its colour.
        bool detail = size >= 32;

        var magenta = Color.FromArgb(255, 255, 62, 188);
        var cyan = Color.FromArgb(255, 26, 226, 255);

        var big = new Bitmap(n, n, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(big))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            float cx = n / 2f, cy = n / 2f;

            // The body, lifted towards slate as the icon gets smaller.
            //
            // The near-black body that makes the large icon look like a device is
            // invisible against a dark taskbar, and the taskbar is what uses 16-24 px.
            // Grading it rather than switching keeps 24 and 32 from looking like two
            // different icons.
            float lift = size < 32 ? 1.0f : (size <= 40 ? 0.5f : 0f);
            float inset = n * 0.030f;
            var ground = new RectangleF(inset, inset, n - 2 * inset, n - 2 * inset);
            using (var path = Rounded(ground, n * 0.205f))
            using (var br = new LinearGradientBrush(
                       new RectangleF(ground.Left, ground.Top, ground.Width + 1, ground.Height + 1),
                       Lerp(Color.FromArgb(255, 46, 55, 70), Color.FromArgb(255, 68, 81, 103), lift),
                       Lerp(Color.FromArgb(255, 13, 16, 22), Color.FromArgb(255, 29, 36, 47), lift),
                       LinearGradientMode.ForwardDiagonal))
                g.FillPath(br, path);

            if (detail)
            {
                var hair = RectangleF.Inflate(ground, -n * 0.009f, -n * 0.009f);
                using (var path = Rounded(hair, n * 0.195f))
                using (var pen = new Pen(Color.FromArgb(30, 255, 255, 255), n * 0.007f))
                    g.DrawPath(pen, path);
            }

            // The ring. Pushed out to 0.335 of the canvas so the panel sits inside it
            // rather than across it, and thickened on the small sizes where a stroke
            // scaled from the large one would land under a pixel.
            float rr = n * 0.335f;
            float rw = n * (detail ? 0.058f : 0.105f);
            var ringRect = new RectangleF(cx - rr, cy - rr, rr * 2f, rr * 2f);

            // Glow goes down before the panel, not after, or it tints the panel's ends.
            if (detail)
                using (var glow = new Pen(Color.FromArgb(44, 26, 226, 255), rw * 2.4f))
                    g.DrawEllipse(glow, ringRect);

            // The panel runs to just short of the ring's centreline, so its ends finish
            // underneath the ring rather than stopping short of it with a visible gap.
            // Everything ring-shaped is drawn after this, so the ring and its inner edge
            // cover those ends and the panel reads as passing behind the ring.
            //
            // An earlier version fitted the panel entirely within the inner circle,
            // solving h * sqrt(1/(4*aspect^2) + 1/4) <= innerRadius so the corners could
            // not cross the ring. That left the panel floating, which is what this
            // replaces -- the corners may now sit under the ring because the ring is
            // painted over them.
            //
            // The real panel is 1:4 and that is what the large sizes use. The small
            // sizes widen it: at 16 px a true 1:4 bar in here is two pixels across,
            // which is not a shape.
            float aspect = detail ? 4.0f : 2.6f;
            float ph = 2f * rr * 0.97f;
            float pw = ph / aspect;
            var panel = new RectangleF(cx - pw / 2f, cy - ph / 2f, pw, ph);

            using (var path = Rounded(panel, pw * 0.30f))
            {
                using (var br = new LinearGradientBrush(
                           new RectangleF(panel.Left, panel.Top, panel.Width + 1, panel.Height + 1),
                           Color.FromArgb(255, 168, 238, 255), Color.FromArgb(255, 30, 95, 255),
                           LinearGradientMode.Vertical))
                    g.FillPath(br, path);

                var hi = new RectangleF(panel.Left, panel.Top, panel.Width, panel.Height * 0.32f);
                using (var hiPath = Rounded(hi, pw * 0.30f))
                using (var hb = new LinearGradientBrush(
                           new RectangleF(hi.Left, hi.Top, hi.Width + 1, hi.Height + 1),
                           Color.FromArgb(80, 255, 255, 255), Color.FromArgb(0, 255, 255, 255),
                           LinearGradientMode.Vertical))
                    g.FillPath(hb, hiPath);
            }

            // Dark edge on the ring's inner boundary, painted over the panel. This is
            // what cuts the panel's ends off: without it the panel would simply run
            // into the coloured ring and the two would appear to be one piece.
            //
            // Centred on the inner boundary, so its outer half is covered by the
            // coloured ring below and only a thin line shows inside.
            float innerR = rr - rw / 2f;
            var innerRect = new RectangleF(cx - innerR, cy - innerR, innerR * 2f, innerR * 2f);
            using (var edge = new Pen(Lerp(Color.FromArgb(255, 9, 11, 15),
                                          Color.FromArgb(255, 23, 29, 38), lift), rw * 0.62f))
                g.DrawEllipse(edge, innerRect);

            using (var lg = new LinearGradientBrush(ringRect, magenta, cyan, 35f))
            using (var pen = new Pen(lg, rw))
                g.DrawEllipse(pen, ringRect);
        }

        var small = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            g.DrawImage(big, new Rectangle(0, 0, size, size), new Rectangle(0, 0, n, n), GraphicsUnit.Pixel);
        }
        big.Dispose();
        return small;
    }

    static byte[] Png(Bitmap b)
    {
        using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); return ms.ToArray(); }
    }

    /// <summary>32-bit bottom-up DIB plus the AND mask an ICO entry still requires.</summary>
    static byte[] Dib(Bitmap b)
    {
        int s = b.Width;
        int maskRow = ((s + 31) / 32) * 4;
        int xorSize = s * s * 4;
        int maskSize = maskRow * s;

        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(40);                     // biSize
        w.Write(s);                      // biWidth
        w.Write(s * 2);                  // biHeight: XOR image plus AND mask
        w.Write((short)1);               // biPlanes
        w.Write((short)32);              // biBitCount
        w.Write(0);                      // biCompression = BI_RGB
        w.Write(xorSize + maskSize);     // biSizeImage
        w.Write(0); w.Write(0); w.Write(0); w.Write(0);

        for (int y = s - 1; y >= 0; y--)
            for (int x = 0; x < s; x++)
            {
                var c = b.GetPixel(x, y);
                w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A);
            }
        w.Write(new byte[maskSize]);     // alpha carries the shape; mask stays clear
        w.Flush();
        return ms.ToArray();
    }

    public static string Write(string path, int[] sizes)
    {
        var blobs = new List<byte[]>();
        foreach (int s in sizes)
            using (var bmp = Render(s))
                blobs.Add(s >= 128 ? Png(bmp) : Dib(bmp));

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        using (var fs = File.Create(path))
        using (var w = new BinaryWriter(fs))
        {
            w.Write((short)0);                 // reserved
            w.Write((short)1);                 // type 1 = icon
            w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                int s = sizes[i];
                w.Write((byte)(s >= 256 ? 0 : s));   // 0 means 256
                w.Write((byte)(s >= 256 ? 0 : s));
                w.Write((byte)0);              // palette count
                w.Write((byte)0);              // reserved
                w.Write((short)1);             // planes
                w.Write((short)32);            // bits per pixel
                w.Write(blobs[i].Length);
                w.Write(offset);
                offset += blobs[i].Length;
            }
            foreach (var b in blobs) w.Write(b);
        }

        long total = new FileInfo(path).Length;
        return string.Format("{0} entries, {1} bytes", sizes.Length, total);
    }

    /// <summary>
    /// Preview sheet: every size on a light and a dark band, because the taskbar is
    /// one or the other depending on the user's theme and an icon that only works on
    /// one of them is not finished.
    /// </summary>
    public static void WritePreview(string path, int[] sizes)
    {
        int pad = 16, band = 300;
        int w = pad;
        foreach (int s in sizes) w += Math.Max(s, 64) + pad;

        var sheet = new Bitmap(w, band * 2, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(sheet))
        using (var font = new Font("Segoe UI", 11f))
        {
            g.Clear(Color.White);
            using (var dark = new SolidBrush(Color.FromArgb(255, 32, 32, 32)))
                g.FillRectangle(dark, 0, band, w, band);

            int x = pad;
            foreach (int s in sizes)
            {
                int cell = Math.Max(s, 64);
                using (var bmp = Render(s))
                {
                    g.DrawImage(bmp, x + (cell - s) / 2, band - pad - s, s, s);
                    g.DrawImage(bmp, x + (cell - s) / 2, band * 2 - pad - s, s, s);
                }
                using (var blackText = new SolidBrush(Color.Black))
                using (var whiteText = new SolidBrush(Color.White))
                {
                    g.DrawString(s.ToString(), font, blackText, x, pad);
                    g.DrawString(s.ToString(), font, whiteText, x, band + pad);
                }
                x += cell + pad;
            }
        }
        sheet.Save(path, ImageFormat.Png);
        sheet.Dispose();
    }
}
'@

if (-not ('IconGen' -as [type])) {
    Add-Type -TypeDefinition $cs -ReferencedAssemblies System.Drawing
}

# The set Windows actually asks for across shell, Alt-Tab, taskbar and Explorer views.
$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)

$OutIco = [System.IO.Path]::GetFullPath($OutIco)
$result = [IconGen]::Write($OutIco, $sizes)
Write-Host "icon    : $OutIco"
Write-Host "          $result"

if ($Preview) {
    $Preview = [System.IO.Path]::GetFullPath($Preview)
    [IconGen]::WritePreview($Preview, $sizes)
    Write-Host "preview : $Preview"
}
