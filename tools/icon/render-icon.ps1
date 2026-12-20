# Renders the Snipium icons, a Levinium-style element tile: the symbol "Sn" (also tin's) and the
# name "Snipium" inside a white selection marquee, four corner brackets joined by a dashed
# outline, on a teal tile. Writes
#   src/Snipium.App/Assets/snipium.ico           Windows executable and window icon (16-256 px)
#   src/Snipium.App/Assets/snipium-256.png       window icon on macOS/Linux
#   src/Snipium.App/Assets/snipium-1024.png      master for macOS/Linux packaging
#   src/Snipium.App/Assets/tray.ico              Windows tray icon (16-64 px)
#   src/Snipium.App/Assets/tray-32.png, -64.png  tray icon on Linux
#   src/Snipium.App/Assets/tray-mac-template-32.png, -64.png
#                                                macOS menu-bar template (black on transparent)
#   assets/snipium.png                           128 px, for the README header
# Run with PowerShell 7 on Windows (uses System.Drawing and the Segoe UI font):
#   pwsh -File tools/icon/render-icon.ps1 [-PreviewDir <folder for one PNG per size>]
# docs/icon-concepts/concepts.ps1 dot-sources this file with -FunctionsOnly to draw variants.
param([string]$PreviewDir, [switch]$PreviewOnly, [switch]$FunctionsOnly)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

# The chosen design. The concept sheet passes other styles to the same functions.
$SnipiumStyle = @{ Top = '#12939A'; Bottom = '#0A4F66'; Dashes = $true }

function New-RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = [Math]::Min($r * 2, [Math]::Min($w, $h))
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

# Fills text as outlines, its ink scaled to $inkHeight but no wider than $maxWidth, centred on
# (cx, cy). With -Snap the ink's height and top land on whole pixels, so the cap line and
# baseline of "Sn" are sharp at small sizes instead of smeared across two rows.
function Add-Text($graphics, [string]$text, [System.Drawing.FontStyle]$style, [float]$inkHeight, [float]$maxWidth, [float]$cx, [float]$cy, [System.Drawing.Color]$color, [switch]$Snap) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $family = New-Object System.Drawing.FontFamily 'Segoe UI'
    $path.AddString($text, $family, [int]$style, 100, (New-Object System.Drawing.PointF 0, 0), [System.Drawing.StringFormat]::GenericTypographic)
    $bounds = $path.GetBounds()
    $scale = [Math]::Min($inkHeight / $bounds.Height, $maxWidth / $bounds.Width)
    $top = $cy - $bounds.Height * $scale / 2
    $left = $cx - $bounds.Width * $scale / 2
    if ($Snap) {
        $scale = [Math]::Max(1, [Math]::Round($bounds.Height * $scale)) / $bounds.Height
        $top = [Math]::Round($cy - $bounds.Height * $scale / 2)
        $left = [Math]::Round($cx - $bounds.Width * $scale / 2)
    }
    $matrix = New-Object System.Drawing.Drawing2D.Matrix
    $matrix.Translate($left, $top)
    $matrix.Scale($scale, $scale)
    $matrix.Translate(-$bounds.X, -$bounds.Y)
    $path.Transform($matrix)
    $brush = New-Object System.Drawing.SolidBrush $color
    $graphics.FillPath($brush, $path)
    $brush.Dispose(); $matrix.Dispose(); $family.Dispose(); $path.Dispose()
}

# The selection marquee around (x0, y0)-(x1, y1), outer edges: an L-shaped bracket of $arm by
# $stroke at each corner and, with $dash > 0, a dashed outline between them, $dashStroke thick.
# Drawn as filled rectangles, so whole-pixel coordinates give whole-pixel edges; -Snap rounds
# the dashes' ends too.
function Add-Marquee($graphics, [System.Drawing.Color]$color, [float]$x0, [float]$y0, [float]$x1, [float]$y1, [float]$stroke, [float]$arm, [float]$dash, [float]$dashStroke, [switch]$Snap) {
    $brush = New-Object System.Drawing.SolidBrush $color
    $w = $x1 - $x0; $h = $y1 - $y0
    foreach ($r in @(
            @($x0, $y0, $arm, $stroke), @($x0, $y0, $stroke, $arm),
            @(($x1 - $arm), $y0, $arm, $stroke), @(($x1 - $stroke), $y0, $stroke, $arm),
            @($x0, ($y1 - $stroke), $arm, $stroke), @($x0, ($y1 - $arm), $stroke, $arm),
            @(($x1 - $arm), ($y1 - $stroke), $arm, $stroke), @(($x1 - $stroke), ($y1 - $arm), $stroke, $arm))) {
        $graphics.FillRectangle($brush, [float]$r[0], [float]$r[1], [float]$r[2], [float]$r[3])
    }
    if ($dash -gt 0) {
        # Dashes and gaps of equal length, a gap next to each bracket, centred on the stroke.
        $offset = ($stroke - $dashStroke) / 2
        if ($Snap) { $offset = [Math]::Floor($offset) }
        foreach ($edge in 'top', 'bottom', 'left', 'right') {
            $length = if ($edge -in 'top', 'bottom') { $w } else { $h }
            $span = $length - 2 * $arm
            $count = [Math]::Max(1, [Math]::Floor(($span - $dash) / (2 * $dash)))
            $unit = $span / (2 * $count + 1)
            for ($i = 0; $i -lt $count; $i++) {
                $start = $arm + $unit * (2 * $i + 1); $len = $unit
                if ($Snap) { $end = [Math]::Round($start + $unit); $start = [Math]::Round($start); $len = $end - $start }
                switch ($edge) {
                    'top' { $graphics.FillRectangle($brush, [float]($x0 + $start), [float]($y0 + $offset), [float]$len, [float]$dashStroke) }
                    'bottom' { $graphics.FillRectangle($brush, [float]($x0 + $start), [float]($y1 - $stroke + $offset), [float]$len, [float]$dashStroke) }
                    'left' { $graphics.FillRectangle($brush, [float]($x0 + $offset), [float]($y0 + $start), [float]$dashStroke, [float]$len) }
                    'right' { $graphics.FillRectangle($brush, [float]($x1 - $stroke + $offset), [float]($y0 + $start), [float]$dashStroke, [float]$len) }
                }
            }
        }
    }
    $brush.Dispose()
}

function New-Canvas([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [System.Drawing.Graphics]::FromImage($bmp)
    $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    # Pixel edges on whole coordinates: a rectangle from 2 to 3 fills exactly one pixel.
    $graphics.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half
    $graphics.Clear([System.Drawing.Color]::Transparent)
    return $bmp, $graphics
}

function Add-Tile($graphics, [int]$size, $style) {
    $tile = New-RoundRect 0 0 $size $size ($size * 0.2)
    $top = [System.Drawing.ColorTranslator]::FromHtml($style.Top)
    $bottom = [System.Drawing.ColorTranslator]::FromHtml($style.Bottom)
    $gradient = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF $size, $size), $top, $bottom
    $graphics.FillPath($gradient, $tile)
    $gradient.Dispose(); $tile.Dispose()
}

# The app icon. From 64 px up: the element cell, "Sn" over the name in the marquee. Below 96 px
# every stroke and inset is rounded to whole pixels. At 48 px and less the name (a grey smudge
# there) goes, "Sn" grows to fill the cell and the marquee keeps only its brackets, moved out
# towards the tile's edge.
function New-IconBitmap([int]$size, $style = $SnipiumStyle) {
    $bmp, $graphics = New-Canvas $size
    Add-Tile $graphics $size $style
    $white = [System.Drawing.Color]::White
    $bold = [System.Drawing.FontStyle]::Bold

    if ($size -le 48) {
        Add-Glyph $graphics $size $white
    } else {
        if ($size -ge 96) {
            $stroke = $size * 0.03; $inset = $size * 0.17; $arm = $size * 0.15
            $dashStroke = $size * 0.016
        } else {
            $stroke = [Math]::Max(2, [Math]::Round($size * 0.035)); $inset = [Math]::Round($size * 0.16)
            $arm = [Math]::Round($size * 0.16); $dashStroke = [Math]::Max(1, [Math]::Round($size * 0.018))
        }
        $dash = if ($style.Dashes) { $size * 0.035 } else { 0 }
        Add-Marquee $graphics $white $inset $inset ($size - $inset) ($size - $inset) $stroke $arm $dash $dashStroke -Snap:($size -lt 96)
        Add-Text $graphics 'Sn' $bold ($size * 0.25) ($size * 0.5) ($size / 2) ($size * 0.45) $white -Snap:($size -lt 96)
        Add-Text $graphics 'Snipium' ([System.Drawing.FontStyle]::Regular) ($size * 0.075) ($size * 0.5) ($size / 2) ($size * 0.685) $white
    }
    $graphics.Dispose()
    return $bmp
}

# Bold "Sn" in the bracket marquee, the whole of a small canvas: the small app icon, the tray
# icon and (black, no tile) the macOS menu-bar template. The small sizes are laid out by hand,
# pixel by pixel: inset, stroke, bracket arm and the cap height of "Sn", chosen so the brackets'
# arms end above and below the letters and every edge falls on a whole pixel.
$GlyphGrid = @{
    16 = 1, 1, 3, 8
    20 = 2, 1, 4, 9
    24 = 2, 2, 4, 11
    32 = 3, 2, 6, 14
    40 = 3, 3, 7, 18
    48 = 4, 3, 9, 21
}
function Add-Glyph($graphics, [int]$size, [System.Drawing.Color]$color, [int]$Grow = 0) {
    if ($GlyphGrid.ContainsKey($size)) { $inset, $stroke, $arm, $cap = $GlyphGrid[$size] }
    else {
        $inset = [Math]::Round($size * 0.09); $stroke = [Math]::Round($size * 0.065)
        $arm = [Math]::Round($size * 0.22); $cap = [Math]::Round($size * 0.44)
    }
    $inset = [Math]::Max(0, $inset - $Grow)
    Add-Marquee $graphics $color $inset $inset ($size - $inset) ($size - $inset) $stroke $arm 0 0
    # The letters may reach past the brackets' inner edge: the arms stop short of their rows.
    $room = $size - 2 * ($inset + $stroke) - [Math]::Max(0, [Math]::Round($size * 0.04))
    Add-Text $graphics 'Sn' ([System.Drawing.FontStyle]::Bold) $cap $room ($size / 2) ($size / 2) $color -Snap
}

function New-TrayBitmap([int]$size, $style = $SnipiumStyle) {
    $bmp, $graphics = New-Canvas $size
    Add-Tile $graphics $size $style
    Add-Glyph $graphics $size ([System.Drawing.Color]::White)
    $graphics.Dispose()
    return $bmp
}

# macOS template image: only the alpha matters; the menu bar tints it for light, dark and selected.
function New-TemplateBitmap([int]$size) {
    $bmp, $graphics = New-Canvas $size
    Add-Glyph $graphics $size ([System.Drawing.Color]::Black) -Grow 1
    $graphics.Dispose()
    return $bmp
}

function Get-PngBytes($bmp) {
    $stream = New-Object System.IO.MemoryStream
    $bmp.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return , $stream.ToArray()
}

# .ico with PNG-compressed entries (supported since Windows Vista), one per size.
function Write-Ico([string]$path, [int[]]$sizes, [scriptblock]$render) {
    $images = foreach ($size in $sizes) { , (Get-PngBytes (& $render $size)) }
    $file = [System.IO.File]::Create($path)
    $writer = New-Object System.IO.BinaryWriter $file
    $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $dimension = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
        $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
        $writer.Write([byte]0); $writer.Write([byte]0)
        $writer.Write([uint16]1); $writer.Write([uint16]32)
        $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
        $offset += $images[$i].Length
    }
    foreach ($image in $images) { $writer.Write([byte[]]$image) }
    $writer.Dispose()
}

function Save-Png($bmp, [string]$path) { [System.IO.File]::WriteAllBytes($path, (Get-PngBytes $bmp)) }

if ($FunctionsOnly) { return }

if ($PreviewDir) {
    New-Item -ItemType Directory -Force $PreviewDir | Out-Null
    foreach ($size in 16, 20, 24, 32, 40, 48, 64, 128, 256) {
        Save-Png (New-IconBitmap $size) (Join-Path $PreviewDir "icon-$size.png")
        Save-Png (New-TrayBitmap $size) (Join-Path $PreviewDir "tray-$size.png")
        Save-Png (New-TemplateBitmap $size) (Join-Path $PreviewDir "template-$size.png")
    }
}
if ($PreviewOnly) { return }

$root = Join-Path $PSScriptRoot '..\..'
$assets = Join-Path $root 'src\Snipium.App\Assets'
$readme = Join-Path $root 'assets'
New-Item -ItemType Directory -Force $assets, $readme | Out-Null

Write-Ico (Join-Path $assets 'snipium.ico') @(16, 20, 24, 32, 40, 48, 64, 256) { param($s) New-IconBitmap $s }
foreach ($size in 256, 1024) { Save-Png (New-IconBitmap $size) (Join-Path $assets "snipium-$size.png") }
Write-Ico (Join-Path $assets 'tray.ico') @(16, 20, 24, 32, 40, 48, 64) { param($s) New-TrayBitmap $s }
foreach ($size in 32, 64) {
    Save-Png (New-TrayBitmap $size) (Join-Path $assets "tray-$size.png")
    Save-Png (New-TemplateBitmap $size) (Join-Path $assets "tray-mac-template-$size.png")
}
Save-Png (New-IconBitmap 128) (Join-Path $readme 'snipium.png')
"wrote icon assets to $((Resolve-Path $assets).Path) and $((Resolve-Path $readme).Path)"
