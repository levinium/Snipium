using System.Text.Json.Serialization;
using Snipium.Core.Hotkeys;

namespace Snipium.Core.Settings;

public enum ThemeChoice { System, Light, Dark }

public enum ImageFormat { Png, Jpeg, WebP, Bmp }

/// <summary>Where the pixel magnifier sits while selecting.</summary>
public enum MagnifierStyle
{
    /// <summary>A lens centred on the pointer, magnifying exactly what it's on.</summary>
    Lens,
    /// <summary>Beside the pointer, touching it, flipping away from the screen's edges (the default).</summary>
    Beside,
    Off,
}

public enum MagnifierShape { Round, Square }

public enum MagnifierSize { Small, Medium, Large }

/// <summary>The colour of the magnifier's ring, the crosshair and the little labels.</summary>
public enum OverlayColour
{
    /// <summary>Light on dark with the dark theme, dark on light with the light theme.</summary>
    Theme,
    Accent,
    White,
    Black,
}

public enum CrosshairStyle
{
    /// <summary>Lines across the whole screen through the pointer.</summary>
    Full,
    /// <summary>Short arms round the pointer only.</summary>
    Short,
    Off,
}

/// <summary>What happens the moment an area has been captured.</summary>
public enum AfterCapture
{
    /// <summary>A small preview with Save / Copy / Edit / Pin buttons (the default).</summary>
    ShowPreview,
    CopyToClipboard,
    SaveToFolder,
    CopyAndSave,
    OpenEditor,
}

/// <summary>Everything the Settings window edits. Stored as settings.json; unknown or missing
/// fields fall back to these defaults, so old files keep working.</summary>
public sealed class AppSettings
{
    // ---- Capture ----
    public Dictionary<CaptureAction, string> Hotkeys { get; set; } = DefaultHotkeys();
    public bool TakeOverPrintScreen { get; set; } = true;
    public AfterCapture AfterCapture { get; set; } = AfterCapture.ShowPreview;
    /// <summary>Copy to the clipboard as well, whatever AfterCapture says (Greenshot-style).</summary>
    public bool AlwaysCopyToClipboard { get; set; } = true;
    public MagnifierStyle Magnifier { get; set; } = MagnifierStyle.Beside;
    public MagnifierShape MagnifierShape { get; set; } = MagnifierShape.Round;
    public MagnifierSize MagnifierSize { get; set; } = MagnifierSize.Medium;
    /// <summary>Magnifier zoom factor: how many screen pixels each captured pixel becomes.</summary>
    public int MagnifierZoom { get; set; } = 8;
    public OverlayColour OverlayColour { get; set; } = OverlayColour.Theme;
    public CrosshairStyle Crosshair { get; set; } = CrosshairStyle.Full;
    /// <summary>The crosshair carries on through the magnifier, for lining up edges.</summary>
    public bool CrosshairInMagnifier { get; set; } = true;
    /// <summary>The pointer's X and Y in tags at the screen's bottom and left edges.</summary>
    public bool ShowPositionTags { get; set; } = true;

    /// <summary>Settings files from 0.1 had on/off switches; "off" carries over. Never written.</summary>
    [JsonPropertyName("ShowMagnifier"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyShowMagnifier
    {
        get => null;
        set { if (value == false) Magnifier = MagnifierStyle.Off; }
    }

    [JsonPropertyName("ShowCrosshair"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyShowCrosshair
    {
        get => null;
        set { if (value == false) Crosshair = CrosshairStyle.Off; }
    }
    public bool IncludeCursor { get; set; }
    public bool PlaySound { get; set; } = true;
    public int DelaySeconds { get; set; } = 3;
    /// <summary>Hovering a window in the overlay highlights it; a click captures it.</summary>
    public bool DetectWindows { get; set; } = true;
    /// <summary>Seconds before the preview hides itself; 0 keeps it until dismissed.</summary>
    public int PreviewSeconds { get; set; } = 8;

    // ---- Saving ----
    public string SaveFolder { get; set; } = "";
    /// <summary>Tokens: {yyyy} {MM} {dd} {HH} {mm} {ss} {fff} {app} {title} {w} {h} {n}.</summary>
    public string FileNamePattern { get; set; } = "Snipium {yyyy}-{MM}-{dd} {HH}.{mm}.{ss}";
    public ImageFormat Format { get; set; } = ImageFormat.Png;
    public int JpegQuality { get; set; } = 90;
    public bool OpenFolderAfterSave { get; set; }

    // ---- Editor ----
    public string DefaultColor { get; set; } = "#E5243B";
    public double DefaultStroke { get; set; } = 4;
    public string DefaultFont { get; set; } = "Inter";
    public double DefaultFontSize { get; set; } = 24;
    public bool EditorShadows { get; set; } = true;
    public int BlurStrength { get; set; } = 12;

    // ---- AI (all on-device) ----
    public bool AiEnabled { get; set; } = true;
    /// <summary>When a capture is taken, find faces and blur them automatically.</summary>
    public bool AutoBlurFaces { get; set; }
    /// <summary>The kinds of text AI Redact hides: emails, phone numbers, card numbers, IP
    /// addresses, API keys/tokens, URLs.</summary>
    public List<string> RedactKinds { get; set; } = ["Email", "Phone", "CardNumber", "IpAddress", "Secret"];

    // ---- History ----
    public bool KeepHistory { get; set; } = true;
    public int HistoryLimit { get; set; } = 100;

    // ---- General ----
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;
    public string AccentColor { get; set; } = "#3B82F6";
    public bool StartWithOs { get; set; } = true;
    /// <summary>Windows only: run with administrator rights, to work with programs that do.</summary>
    public bool RunAsAdministrator { get; set; }
    public bool CheckForUpdates { get; set; } = true;
    public bool ShowTrayNotifications { get; set; } = true;
    /// <summary>Set once the first-run welcome has been shown.</summary>
    public bool Welcomed { get; set; }

    [JsonIgnore]
    public string EffectiveSaveFolder => string.IsNullOrWhiteSpace(SaveFolder) ? Storage.AppPaths.Downloads : SaveFolder;

    public static Dictionary<CaptureAction, string> DefaultHotkeys() => new()
    {
        [CaptureAction.Region] = "PrintScreen",
        [CaptureAction.Window] = "Alt+PrintScreen",
        [CaptureAction.FullScreen] = "Ctrl+PrintScreen",
        [CaptureAction.ActiveMonitor] = "",
        [CaptureAction.LastRegion] = "Shift+PrintScreen",
        [CaptureAction.DelayedRegion] = "Ctrl+Shift+PrintScreen",
        [CaptureAction.TextRegion] = "Ctrl+Alt+PrintScreen",
        [CaptureAction.EditClipboard] = "",
    };

    public IReadOnlyList<HotkeyBinding> HotkeyBindings() =>
        [.. Hotkeys.Select(p => Hotkey.TryParse(p.Value, out var h) && !h.IsNone ? new HotkeyBinding(p.Key, h) : null)
            .OfType<HotkeyBinding>()];

    /// <summary>The settings as JSON: two copies are the same exactly when this is.</summary>
    public string ToJson() => System.Text.Json.JsonSerializer.Serialize(this, SettingsJson.Default.AppSettings);

    /// <summary>A deep copy, so the Settings window can edit without touching the live one.</summary>
    public AppSettings Clone()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(this, SettingsJson.Default.AppSettings);
        return System.Text.Json.JsonSerializer.Deserialize(json, SettingsJson.Default.AppSettings)!;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJson : JsonSerializerContext;
