param(
    [string]$Source = (Join-Path $PSScriptRoot '..\Assets\Expressions\normal.png'),
    [string]$Destination = (Join-Path $PSScriptRoot '..\Assets\HitMaps\character_hit_map.png')
)

Add-Type -AssemblyName System.Drawing
$sourceBitmap = [System.Drawing.Bitmap]::new((Resolve-Path $Source).Path)
$hitMap = [System.Drawing.Bitmap]::new($sourceBitmap.Width, $sourceBitmap.Height,
    [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)

try {
    # Preserve the source alpha silhouette, but mark every ordinary character
    # pixel rigid gray. Authored soft zones are painted over it below.
    $rectangle = [System.Drawing.Rectangle]::new(0, 0, $sourceBitmap.Width, $sourceBitmap.Height)
    $sourceData = $sourceBitmap.LockBits($rectangle, [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
        [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $targetData = $hitMap.LockBits($rectangle, [System.Drawing.Imaging.ImageLockMode]::WriteOnly,
        [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    try {
        $bytes = [byte[]]::new($sourceData.Stride * $sourceData.Height)
        [System.Runtime.InteropServices.Marshal]::Copy($sourceData.Scan0, $bytes, 0, $bytes.Length)
        for ($index = 0; $index -lt $bytes.Length; $index += 4) {
            $bytes[$index] = 128
            $bytes[$index + 1] = 128
            $bytes[$index + 2] = 128
        }
        [System.Runtime.InteropServices.Marshal]::Copy($bytes, 0, $targetData.Scan0, $bytes.Length)
    }
    finally {
        $sourceBitmap.UnlockBits($sourceData)
        $hitMap.UnlockBits($targetData)
    }

    $graphics = [System.Drawing.Graphics]::FromImage($hitMap)
    try {
        $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::None
        $graphics.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
        $cheek = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 0, 255, 0))
        $chest = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 0, 0, 255))
        $leg = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 0, 255, 255))
        try {
            # Two compact cheek patches; eyes, forehead, chin and mouth remain rigid.
            $graphics.FillEllipse($cheek, 250, 415, 80, 48)
            $graphics.FillEllipse($cheek, 365, 340, 90, 55)

            # Breast volume only, excluding shoulders, neck and waist.
            $graphics.FillEllipse($chest, 360, 500, 190, 205)
            $graphics.FillEllipse($chest, 495, 505, 200, 210)

            # Stocking-covered legs down to the ankles. Shoes remain rigid.
            $graphics.FillPolygon($leg, [System.Drawing.Point[]]@(
                [System.Drawing.Point]::new(520, 955), [System.Drawing.Point]::new(615, 950),
                [System.Drawing.Point]::new(650, 1035), [System.Drawing.Point]::new(620, 1165),
                [System.Drawing.Point]::new(575, 1300), [System.Drawing.Point]::new(515, 1290),
                [System.Drawing.Point]::new(535, 1130), [System.Drawing.Point]::new(515, 1010)))
            $graphics.FillPolygon($leg, [System.Drawing.Point[]]@(
                [System.Drawing.Point]::new(660, 940), [System.Drawing.Point]::new(765, 930),
                [System.Drawing.Point]::new(790, 1025), [System.Drawing.Point]::new(745, 1145),
                [System.Drawing.Point]::new(690, 1305), [System.Drawing.Point]::new(625, 1295),
                [System.Drawing.Point]::new(650, 1150), [System.Drawing.Point]::new(620, 1030)))
        }
        finally {
            $cheek.Dispose()
            $chest.Dispose()
            $leg.Dispose()
        }
    }
    finally { $graphics.Dispose() }

    $directory = Split-Path -Parent $Destination
    [System.IO.Directory]::CreateDirectory($directory) | Out-Null
    $hitMap.Save($Destination, [System.Drawing.Imaging.ImageFormat]::Png)
    Write-Output "Generated $Destination ($($hitMap.Width)x$($hitMap.Height))"
}
finally {
    $sourceBitmap.Dispose()
    $hitMap.Dispose()
}
