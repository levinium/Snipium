using System.Text.Json;
using Snipium.Core.Settings;

namespace Snipium.Tests.Core;

public class AppSettingsTests
{
    private static AppSettings Read(string json) =>
        JsonSerializer.Deserialize(json, SettingsJson.Default.AppSettings)!;

    [Fact]
    public void MagnifierDefaultsToARoundLensBesideThePointer()
    {
        var s = new AppSettings();
        Assert.Equal(MagnifierStyle.Beside, s.Magnifier);
        Assert.Equal(MagnifierShape.Round, s.MagnifierShape);
        Assert.Equal(MagnifierSize.Medium, s.MagnifierSize);
        Assert.Equal(OverlayColour.Theme, s.OverlayColour);
        Assert.Equal(CrosshairStyle.Full, s.Crosshair);
        Assert.True(s.ShowPositionTags);
        Assert.True(s.CrosshairInMagnifier);
    }

    [Fact]
    public void OldSwitchesTurnedOffCarryOver()
    {
        var s = Read("""{ "ShowMagnifier": false, "ShowCrosshair": false }""");
        Assert.Equal(MagnifierStyle.Off, s.Magnifier);
        Assert.Equal(CrosshairStyle.Off, s.Crosshair);
    }

    [Fact]
    public void OldSwitchesLeftOnKeepTheNewDefaults()
    {
        var s = Read("""{ "ShowMagnifier": true, "ShowCrosshair": true }""");
        Assert.Equal(MagnifierStyle.Beside, s.Magnifier);
        Assert.Equal(CrosshairStyle.Full, s.Crosshair);
    }

    [Fact]
    public void AMagnifierSavedOnThePointerStaysThere()
    {
        Assert.Equal(MagnifierStyle.Lens, Read("""{ "Magnifier": "Lens" }""").Magnifier);
    }

    [Fact]
    public void OldSwitchesAreNotWrittenAgain()
    {
        var json = new AppSettings { Magnifier = MagnifierStyle.Lens }.ToJson();
        Assert.DoesNotContain("ShowMagnifier", json);
        Assert.DoesNotContain("ShowCrosshair", json);
        Assert.Contains("\"Magnifier\": \"Lens\"", json);
        Assert.Equal(MagnifierStyle.Lens, Read(json).Magnifier);
    }
}
