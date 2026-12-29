using MagiApp.ViewModels;

namespace MagiApp.ViewModels.Tests;

public class UiZoomTest : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "magi-zoom-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    [Theory]
    [InlineData(1920, 1.0, 1.0)]    // 1920×1080、100%
    [InlineData(1536, 1.25, 0.8)]   // 1920×1080、125%
    [InlineData(1280, 1.5, 0.8)]    // 1920×1080、150%
    [InlineData(1280, 1.0, 1.0)]    // もともと 100% の小さい画面は、字の画素を減らさない
    [InlineData(1920, 2.0, 1.0)]
    [InlineData(1745, 1.1, 0.909)]
    public void AutoShrinksOnlyAsFarAsTheSystemScaleAllows(double width, double system, double expected) =>
        Assert.Equal(expected, new UiZoom(_dir).ScaleFor(width, system), 2);

    [Fact]
    public void ChosenSizeIsKeptForTheNextStart()
    {
        var zoom = new UiZoom(_dir);
        var changes = 0;
        zoom.Changed += () => changes++;
        Assert.True(zoom.Set(90));
        Assert.True(zoom.Set(90));
        Assert.Equal(1, changes);
        Assert.Equal(0.9, new UiZoom(_dir).ScaleFor(1536, 1.25));
        Assert.True(zoom.Set(UiZoom.Auto));
        Assert.Equal(UiZoom.Auto, new UiZoom(_dir).Percent);
    }

    [Fact]
    public void UnreadableValueFallsBackToAuto()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "ui_zoom"), "5");
        Assert.Equal(UiZoom.Auto, new UiZoom(_dir).Percent);
    }

    [Theory]
    [InlineData(0.8, true, 90)]
    [InlineData(0.8, false, 70)]
    [InlineData(0.85, false, 80)]
    [InlineData(0.7, false, 70)]
    [InlineData(1.25, true, 125)]
    public void NextMovesOneStepFromWhatIsShown(double scale, bool up, int expected) => Assert.Equal(expected, UiZoom.Next(scale, up));
}
