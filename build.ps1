# Build SPTS Helper v2.0 (Native Compiled x64 C# + DirectX WPF)
# Zero external dependencies - uses built-in Windows .NET Framework 4.8
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src  = Join-Path $root 'src'
$ast  = Join-Path $root 'assets'
$ico  = Join-Path $ast 'spts_icon.ico'
$out  = Join-Path $root 'SPTS_Helper.exe'

if (-not (Test-Path $ast)) { New-Item -ItemType Directory -Path $ast | Out-Null }

# 1. Generate bespoke geometric Octagonal S-Prism .ico (multi-size PNG-in-ICO: 16, 32, 48, 256px)
Add-Type -AssemblyName System.Drawing
function New-SptsIconPng([int]$sz) {
    $bmp = New-Object System.Drawing.Bitmap($sz, $sz, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = $sz / 24.0
    $pt = { param($x, $y) New-Object System.Drawing.PointF(([float]($x * $s)), ([float]($y * $s))) }

    # Outer dark octagonal shield
    $outer = [System.Drawing.PointF[]]@(
        (& $pt 7 1.5), (& $pt 17 1.5), (& $pt 22.5 7), (& $pt 22.5 17),
        (& $pt 17 22.5), (& $pt 7 22.5), (& $pt 1.5 17), (& $pt 1.5 7)
    )
    $brWell = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 11, 12, 15))
    $penOut = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 59, 62, 76), [float]([Math]::Max(1.0, 1.3 * $s)))
    $g.FillPolygon($brWell, $outer)
    $g.DrawPolygon($penOut, $outer)

    # Inner amber octagonal facet
    $inner = [System.Drawing.PointF[]]@(
        (& $pt 8 4), (& $pt 16 4), (& $pt 20 8), (& $pt 20 16),
        (& $pt 16 20), (& $pt 8 20), (& $pt 4 16), (& $pt 4 8)
    )
    $brAmbSoft = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(46, 221, 161, 59))
    $penAmb    = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 221, 161, 59), [float]([Math]::Max(1.0, 1.0 * $s)))
    $g.FillPolygon($brAmbSoft, $inner)
    $g.DrawPolygon($penAmb, $inner)

    # Crisp angular white S-prism path
    $sPts = [System.Drawing.PointF[]]@(
        (& $pt 15.2 8.2), (& $pt 9.8 8.2), (& $pt 8.4 10.6),
        (& $pt 15.6 13.4), (& $pt 14.2 15.8), (& $pt 8.8 15.8)
    )
    $penS = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 243, 244, 246), [float]([Math]::Max(1.4, 2.0 * $s)))
    $penS.StartCap = [System.Drawing.Drawing2D.LineCap]::Square
    $penS.EndCap   = [System.Drawing.Drawing2D.LineCap]::Square
    $penS.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Miter
    $g.DrawLines($penS, $sPts)

    # Amber corner micro-pixels
    $brAmb = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 221, 161, 59))
    $g.FillRectangle($brAmb, [float](15.1 * $s), [float](7.1 * $s), [float](2.1 * $s), [float](2.1 * $s))
    $g.FillRectangle($brAmb, [float](6.8 * $s), [float](14.8 * $s), [float](2.1 * $s), [float](2.1 * $s))

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $ms.ToArray()
    $ms.Dispose(); $penS.Dispose(); $penAmb.Dispose(); $penOut.Dispose()
    $brAmb.Dispose(); $brAmbSoft.Dispose(); $brWell.Dispose(); $g.Dispose(); $bmp.Dispose()
    return ,$bytes
}

$sizes = @(16, 32, 48, 256)
$pngs = @()
foreach ($sz in $sizes) { $pngs += ,(New-SptsIconPng $sz) }

$fs = [System.IO.File]::Create($ico)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([UInt16]0) # Reserved
$bw.Write([UInt16]1) # Icon type
$bw.Write([UInt16]$sizes.Count)
$offset = 6 + (16 * $sizes.Count)
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]
    $data = $pngs[$i]
    $bw.Write([byte]($(if ($sz -eq 256) { 0 } else { $sz })))
    $bw.Write([byte]($(if ($sz -eq 256) { 0 } else { $sz })))
    $bw.Write([byte]0) # Colors
    $bw.Write([byte]0) # Reserved
    $bw.Write([UInt16]1)  # Planes
    $bw.Write([UInt16]32) # BPP
    $bw.Write([UInt32]$data.Length)
    $bw.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($data in $pngs) { $bw.Write($data) }
$bw.Close(); $fs.Close()

# 2. Compile x64 native WPF executable
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpf = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'

$argsList = @(
    '/nologo',
    '/target:winexe',
    '/platform:x64',
    '/optimize+',
    '/utf8output',
    "/win32icon:$ico",
    "/out:$out",
    '/r:System.dll',
    '/r:System.Core.dll',
    '/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll',
    '/r:System.Web.Extensions.dll',
    '/r:System.Xaml.dll',
    "/r:$wpf\WindowsBase.dll",
    "/r:$wpf\PresentationCore.dll",
    "/r:$wpf\PresentationFramework.dll",
    (Join-Path $src 'Config.cs'),
    (Join-Path $src 'Native.cs'),
    (Join-Path $src 'Vision.cs'),
    (Join-Path $src 'MacroEngine.cs'),
    (Join-Path $src 'BathEngine.cs'),
    (Join-Path $src 'Engine.cs'),
    (Join-Path $src 'Strings.cs'),
    (Join-Path $src 'MainWindow.cs'),
    (Join-Path $src 'Program.cs')
)

& $csc @argsList
if ($LASTEXITCODE -ne 0) { throw "Compilation failed with exit code $LASTEXITCODE" }
$fi = Get-Item $out
Write-Output ("BUILD OK: {0} ({1:N0} bytes)" -f $fi.FullName, $fi.Length)
