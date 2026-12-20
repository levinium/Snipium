#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Downloads the AI models Snipium bundles into src/Snipium.Ai/models/.

.DESCRIPTION
    Each model comes from its upstream project's own Hugging Face repository, pinned to a commit,
    and is checked against a SHA-256 so a changed or corrupted file can never slip into a build.
    Files already present with the right hash are left alone, so running this again is cheap.

    The OCR models (PaddleOCR PP-OCRv5) are not fetched here: they ship inside the RapidOcrNet
    NuGet package and the build copies them to models/v5.

    Runs on PowerShell 7 on Windows, macOS and Linux (CI uses all three).

.EXAMPLE
    pwsh tools/fetch-models.ps1
#>
[CmdletBinding()]
param(
    # Where to put the models; the default is the folder Snipium.Ai.csproj bundles.
    [string] $Destination = (Join-Path $PSScriptRoot '..' 'src' 'Snipium.Ai' 'models')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Keep in step with docs/models.md and the file names in src/Snipium.Ai/ModelFiles.cs.
$models = @(
    @{
        # YuNet face detector, OpenCV Zoo. MIT.
        File   = 'face_detection_yunet_2023mar.onnx'
        Url    = 'https://huggingface.co/opencv/face_detection_yunet/resolve/3cc26e7f1014a5ee5d74a42acee58bafc9d0a310/face_detection_yunet_2023mar.onnx'
        Sha256 = '8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4'
    },
    @{
        # LaMa (big-lama) inpainting, ONNX export by Carve. Apache-2.0.
        File   = 'lama_fp32.onnx'
        Url    = 'https://huggingface.co/Carve/LaMa-ONNX/resolve/c3c0c9e468934d62e79c329e35d82dd09ff8c444/lama_fp32.onnx'
        Sha256 = '1faef5301d78db7dda502fe59966957ec4b79dd64e16f03ed96913c7a4eb68d6'
    },
    @{
        # BiRefNet_lite salient-object segmentation, ONNX export by onnx-community. MIT.
        File   = 'birefnet_lite.onnx'
        Url    = 'https://huggingface.co/onnx-community/BiRefNet_lite-ONNX/resolve/de15b22ba131738a16dff04aab8bdf8dc32e3ac1/onnx/model.onnx'
        Sha256 = '5600024376f572a557870a5eb0afb1e5961636bef4e1e22132025467d0f03333'
    }
)

function Get-Sha256([string] $Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

New-Item -ItemType Directory -Force -Path $Destination | Out-Null
$Destination = (Resolve-Path -LiteralPath $Destination).Path
$failed = @()

foreach ($model in $models) {
    $target = Join-Path $Destination $model.File
    if ((Test-Path -LiteralPath $target) -and (Get-Sha256 $target) -eq $model.Sha256) {
        Write-Host "ok        $($model.File)"
        continue
    }

    # Download beside the target and move into place only once the hash matches, so an
    # interrupted or bad download never leaves a file that looks finished.
    $partial = "$target.partial"
    Write-Host "download  $($model.File)  <-  $($model.Url)"
    try {
        Invoke-WebRequest -Uri $model.Url -OutFile $partial -MaximumRetryCount 3 -RetryIntervalSec 5 -UseBasicParsing
    }
    catch {
        Remove-Item -LiteralPath $partial -Force -ErrorAction SilentlyContinue
        $failed += "$($model.File): download failed: $($_.Exception.Message)"
        continue
    }

    $actual = Get-Sha256 $partial
    if ($actual -ne $model.Sha256) {
        Remove-Item -LiteralPath $partial -Force
        $failed += "$($model.File): SHA-256 mismatch (expected $($model.Sha256), got $actual). The upstream file changed or the download was corrupted; check the source before updating the pin."
        continue
    }

    Move-Item -LiteralPath $partial -Destination $target -Force
    Write-Host "verified  $($model.File)"
}

if ($failed.Count -gt 0) {
    $failed | ForEach-Object { Write-Error $_ -ErrorAction Continue }
    throw "fetch-models: $($failed.Count) model(s) could not be fetched."
}
