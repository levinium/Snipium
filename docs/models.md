# AI models

Snipium's AI features run entirely on the computer, with models bundled in the installer.
Nothing is downloaded at run time and no image leaves the machine. ONNX Runtime (MIT) runs
every model on the CPU.

| Feature | Model | Licence | File | Size |
|---|---|---|---|---|
| Text recognition (copy text, AI Redact) | PaddleOCR PP-OCRv5 mobile: detector, text-line orientation classifier, Latin recognizer | Apache-2.0 | `models/v5/*` | 13.7 MB |
| Face detection (AI face blur) | YuNet 2023mar (OpenCV Zoo) | MIT | `models/face_detection_yunet_2023mar.onnx` | 0.2 MB |
| Object eraser | LaMa (big-lama), ONNX export by Carve | Apache-2.0 | `models/lama_fp32.onnx` | 208 MB |
| Background removal | BiRefNet_lite, ONNX export by onnx-community | MIT | `models/birefnet_lite.onnx` | 224 MB |

## Where they come from

`tools/fetch-models.ps1` downloads the three ONNX models from their upstream Hugging Face
repositories, pinned to a commit, and checks each against its SHA-256. Run it once before
building (CI does too); it skips files that are already present and correct.

```
pwsh tools/fetch-models.ps1
```

| File | Source | SHA-256 |
|---|---|---|
| `face_detection_yunet_2023mar.onnx` | https://huggingface.co/opencv/face_detection_yunet (commit `3cc26e7f`), mirror of https://github.com/opencv/opencv_zoo/tree/main/models/face_detection_yunet | `8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4` |
| `lama_fp32.onnx` | https://huggingface.co/Carve/LaMa-ONNX (commit `c3c0c9e4`), from https://github.com/advimman/lama | `1faef5301d78db7dda502fe59966957ec4b79dd64e16f03ed96913c7a4eb68d6` |
| `birefnet_lite.onnx` (`onnx/model.onnx` upstream) | https://huggingface.co/onnx-community/BiRefNet_lite-ONNX (commit `de15b22b`), from https://github.com/ZhengPeng7/BiRefNet | `5600024376f572a557870a5eb0afb1e5961636bef4e1e22132025467d0f03333` |

The OCR models are not fetched: they ship inside the RapidOcrNet NuGet package (Apache-2.0),
which took them from RapidOCR's list of PaddleOCR exports
(https://github.com/RapidAI/RapidOCR/blob/main/python/rapidocr/default_models.yaml).
`Snipium.Ai.csproj` copies them to `models/v5/`.

`src/Snipium.Ai/models/` is not in git. `Snipium.Ai.csproj` lists everything in it, plus the
OCR files, as content, so every project referencing Snipium.Ai gets a `models/` folder beside its
program on build and publish. `AiServices.DefaultModelsFolder` points there.

## What each does and how it's used

- **PP-OCRv5** finds text lines (DBNet), turns upside-down ones round and reads them (CRNN).
  The detector works at up to 2560 px on the longest side, enough for small screen text.
  AI Redact then pattern-matches the lines (e-mail, phone, card numbers with Luhn check, IPv4
  and IPv6, API keys and passwords, URLs); a match's box is estimated from its position in
  the line.
- **YuNet** is a tiny anchor-free face detector, good down to faces about 12 px tall. Its export
  takes a fixed 640×640 input, so Snipium looks at the image as a pyramid of overlapping 640 px
  tiles (full size, half, quarter… until it fits), plus double size for images up to 1600 px,
  then merges the results. Boxes are widened (most above, for hair) so a blur covers the head.
- **LaMa** fills a masked area from its surroundings. Its export works at 512×512, so Snipium
  crops about 2.5× the mask's size around it (at least 512 px), grows the mask a few pixels,
  inpaints the crop and pastes the result back inside the mask only, with a feathered edge.
- **BiRefNet_lite** segments the main subject at 1024×1024. Its output becomes the alpha
  channel, resized back smoothly so hair and soft edges stay partly transparent.

### Why these models

- BiRefNet_lite over ISNet / U²-Net: clearly better edges; over BRIA RMBG: RMBG's weights are
  non-commercial. The fp16 export is half the size but ONNX Runtime's CPU provider has no fp16
  kernels for many of its operators: one image took over three minutes instead of 3 s, so
  fp32 is bundled.
- `lama_fp32.onnx` over `lama.onnx` from the same repository: Carve recommends it; the other
  export is slower.
- YuNet over SCRFD / UltraFace: MIT, 230 KB, fast, and strong on small faces.

## Speed (CPU, 32 threads, warm)

Measured by the tests in `tests/Snipium.Tests/Ai`. The first use of each feature also loads
its model (about 0.1 s for YuNet, 1–3 s for LaMa and BiRefNet).

| Feature | Image | Time |
|---|---|---|
| Text recognition | 900×160, 2 lines | 0.4–0.8 s |
| Face detection | 512×512 portrait | ~0.14 s |
| Face detection | 2560×1440 video-call grid | ~0.15 s |
| Object eraser | 1200×800, 128 px blob | ~1.1 s |
| Background removal | 900×700 | ~3 s |

## Tests

The end-to-end tests skip any feature whose model is missing. Some use sample photos that
aren't in git; to run those, put these in a folder and set `SNIPIUM_AI_SAMPLES` to it:

- `astronaut.png`, `coffee.png`, `chelsea.png` from scikit-image
  (`src/_skimage2/data/` on GitHub; the astronaut is a NASA public-domain photo).
- `messi5.jpg` from OpenCV (`samples/data/` on GitHub).

Set `SNIPIUM_AI_OUTPUT` to a folder to get the results as PNGs (face boxes, cut-outs, erased
images, redaction boxes) and a `timings.txt`.
