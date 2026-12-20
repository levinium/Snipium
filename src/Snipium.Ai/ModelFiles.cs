using Snipium.Core.Ai;

namespace Snipium.Ai;

/// <summary>
/// The model files each feature needs, relative to the models folder. Keep in step with
/// tools/fetch-models.ps1 (which downloads the .onnx files) and docs/models.md.
/// </summary>
internal static class ModelFiles
{
    public const string Face = "face_detection_yunet_2023mar.onnx";
    public const string Eraser = "lama_fp32.onnx";
    public const string Background = "birefnet_lite.onnx";

    /// <summary>PaddleOCR PP-OCRv5, from the RapidOcrNet package; in the order
    /// RapidOcr.InitModels takes them (detector, orientation classifier, recognizer, dictionary).</summary>
    public static readonly string[] Ocr =
    [
        Path.Combine("v5", "ch_PP-OCRv5_mobile_det.onnx"),
        Path.Combine("v5", "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx"),
        Path.Combine("v5", "latin_PP-OCRv5_rec_mobile_infer.onnx"),
        Path.Combine("v5", "ppocrv5_latin_dict.txt"),
    ];

    public static IReadOnlyList<string> For(AiFeature feature) => feature switch
    {
        AiFeature.FaceDetection => [Face],
        AiFeature.TextRecognition => Ocr,
        AiFeature.ObjectEraser => [Eraser],
        AiFeature.BackgroundRemoval => [Background],
        _ => throw new ArgumentOutOfRangeException(nameof(feature), feature, null),
    };

    /// <summary>Plain name of the feature for messages to the user.</summary>
    public static string Describe(AiFeature feature) => feature switch
    {
        AiFeature.FaceDetection => "Face detection",
        AiFeature.TextRecognition => "Text recognition",
        AiFeature.ObjectEraser => "The object eraser",
        AiFeature.BackgroundRemoval => "Background removal",
        _ => feature.ToString(),
    };
}
