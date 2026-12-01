param(
    [string]$OutExe = ''
)
$ErrorActionPreference = 'Stop'

$projDir = $PSScriptRoot
$distDir = Join-Path $projDir 'dist'
$distExe = Join-Path $distDir '中文U盘真伪检测器.exe'
$outExe = if ([string]::IsNullOrWhiteSpace($OutExe)) { $distExe } else { $OutExe }
$icoPath = Join-Path $projDir 'app.ico'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'

New-Item -ItemType Directory -Force -Path $distDir | Out-Null

# 1. Generate crisp multi-resolution Shield + USB + Checkmark .ico using System.Drawing
Add-Type -AssemblyName System.Drawing

function New-IconPngBytes([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = [float]($size * 0.06)
    $w = [float]($size - $pad * 2)
    $h = [float]($size - $pad * 2)

    # Shield polygon path
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $cx = $size * 0.5
    $topY = $pad
    $midY = $size * 0.54
    $botY = $size - $pad
    $leftX = $pad + $w * 0.06
    $rightX = $size - $pad - $w * 0.06

    $pts = [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new([float]$cx, [float]$topY),
        [System.Drawing.PointF]::new([float]$rightX, [float]($topY + $h * 0.14)),
        [System.Drawing.PointF]::new([float]$rightX, [float]$midY),
        [System.Drawing.PointF]::new([float]$cx, [float]$botY),
        [System.Drawing.PointF]::new([float]$leftX, [float]$midY),
        [System.Drawing.PointF]::new([float]$leftX, [float]($topY + $h * 0.14))
    )
    $path.AddPolygon($pts)

    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        [System.Drawing.PointF]::new(0, 0),
        [System.Drawing.PointF]::new([float]$size, [float]$size),
        [System.Drawing.Color]::FromArgb(255, 16, 185, 129),
        [System.Drawing.Color]::FromArgb(255, 37, 99, 235)
    )
    $g.FillPath($grad, $path)

    $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(220, 224, 242, 254), [float][Math]::Max(1.0, $size * 0.04))
    $g.DrawPath($borderPen, $path)

    # USB drive body inside shield
    $uW = [float]($size * 0.30)
    $uH = [float]($size * 0.30)
    $uX = [float]($cx - $uW * 0.5)
    $uY = [float]($size * 0.34)
    $whiteBr = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(245, 241, 245, 249))
    $g.FillRectangle($whiteBr, $uX, $uY, $uW, $uH)
    # USB metal connector top
    $cW = [float]($uW * 0.62)
    $cH = [float]($size * 0.13)
    $g.FillRectangle($whiteBr, [float]($cx - $cW * 0.5), [float]($uY - $cH + 1), $cW, $cH)
    # Connector slots
    $slotBr = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 15, 23, 42))
    $g.FillRectangle($slotBr, [float]($cx - $cW * 0.32), [float]($uY - $cH * 0.68), [float]($cW * 0.22), [float]($cH * 0.42))
    $g.FillRectangle($slotBr, [float]($cx + $cW * 0.10), [float]($uY - $cH * 0.68), [float]($cW * 0.22), [float]($cH * 0.42))

    # Crisp emerald checkmark across lower USB body
    $chkPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 5, 150, 105), [float][Math]::Max(2.0, $size * 0.085))
    $chkPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $chkPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $chkPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $chkPts = [System.Drawing.PointF[]]@(
        [System.Drawing.PointF]::new([float]($cx - $uW * 0.34), [float]($uY + $uH * 0.55)),
        [System.Drawing.PointF]::new([float]($cx - $uW * 0.05), [float]($uY + $uH * 0.82)),
        [System.Drawing.PointF]::new([float]($cx + $uW * 0.38), [float]($uY + $uH * 0.28))
    )
    $g.DrawLines($chkPen, $chkPts)

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $ms.ToArray()

    $chkPen.Dispose(); $slotBr.Dispose(); $whiteBr.Dispose(); $borderPen.Dispose(); $grad.Dispose(); $path.Dispose(); $g.Dispose(); $bmp.Dispose(); $ms.Dispose()
    return ,$bytes
}

$sizes = @(16, 32, 48, 64, 128, 256)
$pngList = @()
foreach ($sz in $sizes) { $pngList += ,(New-IconPngBytes $sz) }

$fs = [System.IO.File]::Open($icoPath, [System.IO.FileMode]::Create)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([uint16]0) # Reserved
$bw.Write([uint16]1) # Icon type
$bw.Write([uint16]$sizes.Count)

$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]
    $data = $pngList[$i]
    $bw.Write([byte]($(if ($sz -eq 256) { 0 } else { $sz })))
    $bw.Write([byte]($(if ($sz -eq 256) { 0 } else { $sz })))
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]$data.Length)
    $bw.Write([uint32]$offset)
    $offset += $data.Length
}
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $bw.Write($pngList[$i])
}
$bw.Flush(); $bw.Close(); $fs.Close()
Write-Output "[OK] Generated icon: $icoPath"

# 2. Compile single-file portable executable via .NET Framework csc.exe (zero external DLLs!)
$sources = @(
    (Join-Path $projDir 'AssemblyInfo.cs'),
    (Join-Path $projDir 'src\NativeWin32.cs'),
    (Join-Path $projDir 'src\ControllerDatabase.cs'),
    (Join-Path $projDir 'src\UsbDeviceEnumerator.cs'),
    (Join-Path $projDir 'src\UnbufferedTester.cs'),
    (Join-Path $projDir 'src\CustomControls.cs'),
    (Join-Path $projDir 'src\ReportExporter.cs'),
    (Join-Path $projDir 'src\MainForm.cs'),
    (Join-Path $projDir 'src\Program.cs')
)

$argsList = @(
    '/nologo',
    '/target:winexe',
    '/platform:x64',
    '/optimize+',
    '/utf8output',
    '/r:System.dll',
    '/r:System.Core.dll',
    '/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll',
    '/r:System.Management.dll',
    "/win32manifest:$(Join-Path $projDir 'app.manifest')",
    "/win32icon:$icoPath",
    "/out:$outExe"
) + $sources

& $csc @argsList
if ($LASTEXITCODE -ne 0) {
    throw "csc.exe compilation failed with exit code $LASTEXITCODE"
}

if ($outExe -ne $distExe) {
    Copy-Item -Force $outExe $distExe
}
$fi = Get-Item $outExe
Write-Output "[OK] Built single-file EXE: $($fi.FullName) ($($fi.Length) bytes, $([Math]::Round($fi.Length / 1024.0, 1)) KB)"
