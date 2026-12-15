# Builds Ilha Dinamica with the C# compiler that ships with Windows (.NET Framework 4.8).
# Nothing to install. Output: dist\IlhaDinamica.exe
$ErrorActionPreference = 'Stop'
$raiz = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }

$gac = Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL'
function Fachada($nome) { (Get-ChildItem (Join-Path $gac $nome) -Recurse -Filter "$nome.dll" | Select-Object -First 1).FullName }
$wm = Join-Path $env:WINDIR 'System32\WinMetadata'

New-Item -ItemType Directory -Force (Join-Path $raiz 'dist') | Out-Null
$ico = Join-Path $raiz 'recursos\ilha.ico'

# Icon: the black pill. Generated here so the repository has no binary files.
if (-not (Test-Path $ico)) {
    Add-Type -AssemblyName System.Drawing
    $tamanhos = 16, 24, 32, 48, 64, 256
    $pngs = foreach ($t in $tamanhos) {
        $bmp = New-Object System.Drawing.Bitmap $t, $t
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = 'AntiAlias'
        $w = $t * 0.92; $h = $t * 0.42; $x = ($t - $w) / 2; $y = ($t - $h) / 2; $r = $h
        $p = New-Object System.Drawing.Drawing2D.GraphicsPath
        $p.AddArc($x, $y, $r, $r, 90, 180); $p.AddArc($x + $w - $r, $y, $r, $r, 270, 180); $p.CloseFigure()
        $g.FillPath([System.Drawing.Brushes]::Black, $p)
        $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(90, 255, 255, 255)), ([Math]::Max(1, $t / 64))
        $g.DrawPath($pen, $p)
        $d = $h * 0.28
        $g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 159, 10))), $x + $w - $h / 2 - $d / 2, $y + ($h - $d) / 2, $d, $d)
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $g.Dispose(); $bmp.Dispose()
        , $ms.ToArray()
    }
    $fs = [System.IO.File]::Create($ico); $bw = New-Object System.IO.BinaryWriter $fs
    $bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$tamanhos.Count)
    $off = 6 + 16 * $tamanhos.Count
    for ($i = 0; $i -lt $tamanhos.Count; $i++) {
        $t = $tamanhos[$i]; $b = if ($t -ge 256) { 0 } else { $t }
        $bw.Write([byte]$b); $bw.Write([byte]$b); $bw.Write([byte]0); $bw.Write([byte]0)
        $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$pngs[$i].Length); $bw.Write([uint32]$off)
        $off += $pngs[$i].Length
    }
    foreach ($png in $pngs) { $bw.Write($png) }
    $bw.Close()
}

$fontes = Get-ChildItem (Join-Path $raiz 'src') -Filter *.cs | ForEach-Object FullName
$args_ = @(
    '-nologo', '-target:winexe', '-optimize+', '-platform:anycpu', '-codepage:65001',
    "-out:$(Join-Path $raiz 'dist\IlhaDinamica.exe')",
    "-win32icon:$ico",
    "-win32manifest:$(Join-Path $raiz 'recursos\app.manifest')",
    '-r:System.dll', '-r:System.Core.dll', '-r:System.Drawing.dll', '-r:System.Windows.Forms.dll',
    "-r:$(Fachada 'System.Runtime')",
    "-r:$(Fachada 'System.Threading.Tasks')",
    "-r:$(Fachada 'System.Runtime.InteropServices.WindowsRuntime')",
    "-r:$wm\Windows.Foundation.winmd", "-r:$wm\Windows.Media.winmd", "-r:$wm\Windows.Storage.winmd"
) + $fontes

& $csc @args_
if ($LASTEXITCODE -ne 0) { throw "build failed" }
$exe = Get-Item (Join-Path $raiz 'dist\IlhaDinamica.exe')
"OK: $($exe.FullName) ($([Math]::Round($exe.Length / 1KB)) KB)"
