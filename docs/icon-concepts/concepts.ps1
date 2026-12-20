# Snipium icon concepts in the Levinium element style. Draws each variant with the functions in
# tools/icon/render-icon.ps1 at 16 to 1024 px on light and dark, with 16, 24 and 32 px also
# enlarged 4x (nearest neighbour) to judge their pixels, and writes one sheet per variant plus
# snipium-icon-concepts.png with all of them, snipium-icon-final.png for the chosen one and
# snipium-tray-icons.png for its tray and menu-bar icons, next to this script.
#   pwsh -File docs/icon-concepts/concepts.ps1
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\..\tools\icon\render-icon.ps1') -FunctionsOnly

function C([string]$hex) { [System.Drawing.ColorTranslator]::FromHtml($hex) }

$variants = [ordered]@{
    'A  teal, brackets only'          = @{ Top = '#12939A'; Bottom = '#0A4F66'; Dashes = $false }
    'B  teal, brackets + dashes'      = @{ Top = '#12939A'; Bottom = '#0A4F66'; Dashes = $true }
    'C  indigo-violet, brackets + dashes' = @{ Top = '#6A5AE0'; Bottom = '#3A1F8F'; Dashes = $true }
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256, 1024
$zoomSizes = 16, 24, 32
$gap = 20; $labelW = 250; $bandH = 300
function Get-Shown([int]$s) { [Math]::Min($s, 256) }
$W = $labelW + ($sizes | ForEach-Object { (Get-Shown $_) + $gap } | Measure-Object -Sum).Sum + ($zoomSizes | ForEach-Object { $_ * 4 + $gap } | Measure-Object -Sum).Sum + 20

function New-Sheet($names) {
    $H = 34 + $names.Count * 2 * $bandH
    $sheet = New-Object System.Drawing.Bitmap ([int]$W), ([int]$H), ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $sg = [System.Drawing.Graphics]::FromImage($sheet)
    $sg.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAlias
    $sg.Clear((C '#FFFFFF'))
    $labelFont = New-Object System.Drawing.Font 'Segoe UI', 13
    $small = New-Object System.Drawing.Font 'Segoe UI', 9
    $grey = New-Object System.Drawing.SolidBrush (C '#777777')
    $x = $labelW
    foreach ($s in $sizes) { $sg.DrawString("${s}px", $small, $grey, $x, 10); $x += (Get-Shown $s) + $gap }
    foreach ($s in $zoomSizes) { $sg.DrawString("${s}px x4", $small, $grey, $x, 10); $x += $s * 4 + $gap }
    $y = 34
    foreach ($name in $names) {
        $style = $variants[$name]
        $bitmaps = @{}
        foreach ($s in $sizes) { $bitmaps[$s] = New-IconBitmap $s $style }
        foreach ($bandBg in '#F3F3F5', '#202024') {
            $sg.FillRectangle((New-Object System.Drawing.SolidBrush (C $bandBg)), 0, $y, $W, $bandH)
            $fg = if ($bandBg -eq '#F3F3F5') { '#222222' } else { '#EEEEEE' }
            $sg.DrawString($(if ($bandBg -eq '#F3F3F5') { $name } else { 'on dark' }), $labelFont, (New-Object System.Drawing.SolidBrush (C $fg)), 14, ($y + 10))
            $x = $labelW
            foreach ($s in $sizes) {
                $shown = Get-Shown $s
                $sg.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $sg.DrawImage($bitmaps[$s], [int]$x, [int]($y + ($bandH - $shown) / 2), $shown, $shown)
                $x += $shown + $gap
            }
            $sg.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
            $sg.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half
            foreach ($s in $zoomSizes) {
                $sg.DrawImage($bitmaps[$s], [int]$x, [int]($y + ($bandH - $s * 4) / 2), $s * 4, $s * 4)
                $x += $s * 4 + $gap
            }
            $sg.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Default
            $y += $bandH
        }
        foreach ($b in $bitmaps.Values) { $b.Dispose() }
    }
    $sg.Dispose()
    return $sheet
}

$i = 0
foreach ($name in $variants.Keys) {
    $sheet = New-Sheet @($name)
    $sheet.Save((Join-Path $PSScriptRoot ("snipium-icon-concept-" + 'ABC'[$i] + ".png")), [System.Drawing.Imaging.ImageFormat]::Png)
    $sheet.Dispose(); $i++
}
# B was chosen: it is what tools/icon/render-icon.ps1 draws.
$final = New-Sheet @(@($variants.Keys)[1])
$final.Save((Join-Path $PSScriptRoot 'snipium-icon-final.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$final.Dispose()
$all = New-Sheet @($variants.Keys)
$all.Save((Join-Path $PSScriptRoot 'snipium-icon-concepts.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$all.Dispose()

# The tray and menu-bar icons of the chosen design, at their sizes and enlarged.
$traySizes = 16, 20, 24, 32, 48, 64
$TW = 220 + ($traySizes | ForEach-Object { $_ + $gap } | Measure-Object -Sum).Sum + ($traySizes | Where-Object { $_ -le 32 } | ForEach-Object { $_ * 4 + $gap } | Measure-Object -Sum).Sum
$tray = New-Object System.Drawing.Bitmap ([int]$TW), 640, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
$tg = [System.Drawing.Graphics]::FromImage($tray)
$tg.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAlias
$font = New-Object System.Drawing.Font 'Segoe UI', 12
$rows = @(
    @('Windows tray, light', '#F3F3F5', '#222222', { param($s) New-TrayBitmap $s }),
    @('Windows tray, dark', '#202024', '#EEEEEE', { param($s) New-TrayBitmap $s }),
    @('macOS menu bar, light', '#ECECEC', '#222222', { param($s) New-TemplateBitmap $s }),
    @('macOS template on dark', '#2B2B2E', '#EEEEEE', { param($s) $b = New-TemplateBitmap $s; for ($px = 0; $px -lt $s; $px++) { for ($py = 0; $py -lt $s; $py++) { $c = $b.GetPixel($px, $py); $b.SetPixel($px, $py, [System.Drawing.Color]::FromArgb($c.A, 255, 255, 255)) } }; $b })
)
$y = 0
foreach ($row in $rows) {
    $tg.FillRectangle((New-Object System.Drawing.SolidBrush (C $row[1])), 0, $y, $TW, 160)
    $tg.DrawString($row[0], $font, (New-Object System.Drawing.SolidBrush (C $row[2])), 12, ($y + 10))
    $x = 220
    $tg.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
    $tg.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::Half
    foreach ($s in $traySizes) {
        $b = & $row[3] $s
        $tg.DrawImage($b, [int]$x, [int]($y + (160 - $s) / 2), $s, $s); $x += $s + $gap; $b.Dispose()
    }
    foreach ($s in $traySizes | Where-Object { $_ -le 32 }) {
        $b = & $row[3] $s
        $tg.DrawImage($b, [int]$x, [int]($y + (160 - $s * 4) / 2), $s * 4, $s * 4); $x += $s * 4 + $gap; $b.Dispose()
    }
    $y += 160
}
$tg.Dispose()
$tray.Save((Join-Path $PSScriptRoot 'snipium-tray-icons.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$tray.Dispose()
"ok"
