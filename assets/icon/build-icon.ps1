<#
.SYNOPSIS
  Erzeugt src\JnlpLauncher\app.ico aus den XAML-Vorlagen in diesem Ordner.

.DESCRIPTION
  app-icon.xaml       -> 32, 40, 48, 64, 128, 256 px
  app-icon-small.xaml -> 16, 20, 24 px (vereinfachte, schaerfere Variante)

  Die Vorlagen werden mit WPF gerendert. 256 px wird als PNG, alle kleineren
  Groessen als 32-Bit-Bitmap in der ICO-Datei abgelegt (maximal kompatibel mit
  Explorer, Inno Setup und dem .NET-Ressourcencompiler).

.EXAMPLE
  powershell -NoProfile -STA -ExecutionPolicy Bypass -File assets\icon\build-icon.ps1
#>
[CmdletBinding()]
param(
    [string]$OutFile
)
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $OutFile) { $OutFile = Join-Path $here "..\..\src\JnlpLauncher\app.ico" }
Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase

function Render-Icon([string]$xamlFile, [int]$size) {
    $root = [Windows.Markup.XamlReader]::Parse([IO.File]::ReadAllText($xamlFile))
    $box = New-Object Windows.Controls.Viewbox
    $box.Width = $size; $box.Height = $size; $box.Child = $root
    $box.Measure((New-Object Windows.Size $size, $size))
    $box.Arrange((New-Object Windows.Rect 0, 0, $size, $size))
    $box.UpdateLayout()
    $rtb = New-Object Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $rtb.Render($box)
    # ICO-Bitmaps erwarten nicht vormultipliziertes Alpha
    $bgra = New-Object Windows.Media.Imaging.FormatConvertedBitmap $rtb, ([Windows.Media.PixelFormats]::Bgra32), $null, 0
    $pixels = New-Object byte[] ($size * $size * 4)
    $bgra.CopyPixels($pixels, $size * 4, 0)
    return @{ Source = $bgra; Pixels = $pixels }
}

function Get-PngBytes($source) {
    $enc = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $enc.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create([Windows.Media.Imaging.BitmapSource]$source))
    $ms = New-Object IO.MemoryStream
    $enc.Save($ms)
    return $ms.ToArray()
}

function Get-DibBytes([byte[]]$pixels, [int]$size) {
    $ms = New-Object IO.MemoryStream
    $w = New-Object IO.BinaryWriter $ms
    # BITMAPINFOHEADER; Hoehe doppelt (XOR-Bild + AND-Maske)
    $w.Write([int]40); $w.Write([int]$size); $w.Write([int]($size * 2))
    $w.Write([int16]1); $w.Write([int16]32); $w.Write([int]0)
    $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0)
    # Pixelzeilen von unten nach oben
    for ($y = $size - 1; $y -ge 0; $y--) { $w.Write($pixels, $y * $size * 4, $size * 4) }
    # AND-Maske (alles 0 - Transparenz kommt aus dem Alphakanal), Zeilen auf 32 Bit aufgefuellt
    $maskRow = [int]([Math]::Ceiling($size / 32.0) * 4)
    $w.Write((New-Object byte[] ($maskRow * $size)))
    $w.Flush()
    return $ms.ToArray()
}

$large = Join-Path $here "app-icon.xaml"
$small = Join-Path $here "app-icon-small.xaml"
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256

$images = foreach ($s in $sizes) {
    $r = Render-Icon $(if ($s -le 24) { $small } else { $large }) $s
    $data = if ($s -ge 256) { Get-PngBytes $r.Source } else { Get-DibBytes $r.Pixels $s }
    [pscustomobject]@{ Size = $s; Data = $data }
}

$out = New-Object IO.MemoryStream
$w = New-Object IO.BinaryWriter $out
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$images.Count)   # ICONDIR
$offset = 6 + 16 * $images.Count
foreach ($img in $images) {                                               # ICONDIRENTRY
    $dim = [byte]$(if ($img.Size -ge 256) { 0 } else { $img.Size })
    $w.Write($dim); $w.Write($dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int]$img.Data.Length); $w.Write([int]$offset)
    $offset += $img.Data.Length
}
foreach ($img in $images) { $w.Write([byte[]]$img.Data) }
$w.Flush()

$target = [IO.Path]::GetFullPath($OutFile)
[IO.File]::WriteAllBytes($target, $out.ToArray())
Write-Host ("{0} geschrieben ({1} Groessen, {2:N0} Bytes)" -f $target, $images.Count, $out.Length)
