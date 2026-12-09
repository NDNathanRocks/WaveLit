# Generates the icon for .wavelit setup files (packaging/Images/SetupFile.*.png) from code, so the artwork is original.
# A document card with a folded corner, filled with the Wavelit gradient and waves. The MSIX manifest's
# uap:FileTypeAssociation points at Images\SetupFile.png; Windows picks the targetsize/scale variant it needs.
# Usage: powershell -ExecutionPolicy Bypass -File tools/make-file-icon.ps1
Add-Type -AssemblyName System.Drawing

$outDir = Join-Path $PSScriptRoot '..\packaging\Images'
New-Item -ItemType Directory -Force $outDir | Out-Null

function New-FileIconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)

    # A portrait page (about 0.76 x 0.94 of the square), centred, with a folded top-right corner.
    $w = [single]($size * 0.76); $h = [single]($size * 0.94)
    $x0 = [single](($size - $w) / 2); $y0 = [single](($size - $h) / 2)
    $r = [single]([Math]::Max(1.5, $size * 0.09))
    $fold = [single]($size * 0.24)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($x0, $y0, $r * 2, $r * 2, 180, 90)
    $path.AddLine($x0 + $r, $y0, $x0 + $w - $fold, $y0)
    $path.AddLine($x0 + $w - $fold, $y0, $x0 + $w, $y0 + $fold)
    $path.AddArc($x0 + $w - $r * 2, $y0 + $h - $r * 2, $r * 2, $r * 2, 0, 90)
    $path.AddArc($x0, $y0 + $h - $r * 2, $r * 2, $r * 2, 90, 90)
    $path.CloseFigure()

    $rect = New-Object System.Drawing.RectangleF $x0, $y0, $w, $h
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 76, 41, 210)), ([System.Drawing.Color]::FromArgb(255, 236, 72, 153)), 55.0
    $g.FillPath($bg, $path)

    # The folded corner: a lighter triangle.
    $flap = New-Object System.Drawing.Drawing2D.GraphicsPath
    $flap.AddPolygon([System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF ($x0 + $w - $fold), $y0),
        (New-Object System.Drawing.PointF ($x0 + $w - $fold), ($y0 + $fold)),
        (New-Object System.Drawing.PointF ($x0 + $w), ($y0 + $fold))))
    $flapBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(150, 255, 255, 255))
    $g.FillPath($flapBrush, $flap)

    # Waves across the lower part of the page (two at small sizes, three from 32 px up).
    $colors = @(
        [System.Drawing.Color]::FromArgb(240, 255, 255, 255),
        [System.Drawing.Color]::FromArgb(180, 186, 230, 253),
        [System.Drawing.Color]::FromArgb(130, 253, 224, 71)
    )
    $count = if ($size -lt 32) { 2 } else { 3 }
    for ($k = 0; $k -lt $count; $k++) {
        $pen = New-Object System.Drawing.Pen $colors[$k], ([single]([Math]::Max(1.3, $size * 0.07)))
        $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
        $pts = New-Object 'System.Collections.Generic.List[System.Drawing.PointF]'
        $baseY = $y0 + $h * (0.46 + $k * 0.17)
        for ($i = 0; $i -le 32; $i++) {
            $px = $x0 + $w * (0.18 + 0.64 * $i / 32)
            $py = $baseY + [Math]::Sin(($i / 32) * [Math]::PI * 2 + $k * 0.9) * $h * 0.055
            $pts.Add((New-Object System.Drawing.PointF ([single]$px), ([single]$py)))
        }
        $g.DrawCurve($pen, $pts.ToArray())
        $pen.Dispose()
    }
    $g.Dispose()
    return $bmp
}

function Save-Icon([int]$size, [string]$name) {
    $bmp = New-FileIconBitmap $size
    $file = Join-Path $outDir $name
    $bmp.Save($file, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    Write-Output "Wrote $file"
}

# Explorer asks for target sizes (list, details, tiles); the scale variants back the base name.
foreach ($sz in 16, 24, 32, 48, 256) {
    Save-Icon $sz "SetupFile.targetsize-$sz.png"
    Save-Icon $sz "SetupFile.targetsize-$($sz)_altform-unplated.png"
}
Save-Icon 44 'SetupFile.scale-100.png'
Save-Icon 88 'SetupFile.scale-200.png'
