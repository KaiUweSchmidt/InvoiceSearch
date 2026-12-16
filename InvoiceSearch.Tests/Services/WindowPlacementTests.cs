using System.Windows;
using InvoiceSearch.Services;

namespace InvoiceSearch.Tests.Services;

public class WindowPlacementTests
{
    [Fact]
    public void WhenCreatedWithDefaultsThenAllValuesAreZeroOrFalse()
    {
        var placement = new WindowPlacement();

        Assert.Equal(0, placement.Left);
        Assert.Equal(0, placement.Top);
        Assert.Equal(0, placement.Width);
        Assert.Equal(0, placement.Height);
        Assert.False(placement.IsMaximized);
    }

    [Fact]
    public void WhenCreatedWithValuesThenPropertiesAreSet()
    {
        var placement = new WindowPlacement
        {
            Left = 100,
            Top = 200,
            Width = 800,
            Height = 600,
            IsMaximized = true
        };

        Assert.Equal(100, placement.Left);
        Assert.Equal(200, placement.Top);
        Assert.Equal(800, placement.Width);
        Assert.Equal(600, placement.Height);
        Assert.True(placement.IsMaximized);
    }

    [Fact]
    public void WhenTwoPlacementsHaveSameValuesThenTheyAreEqual()
    {
        var a = new WindowPlacement { Left = 10, Top = 20, Width = 300, Height = 400 };
        var b = new WindowPlacement { Left = 10, Top = 20, Width = 300, Height = 400 };

        Assert.Equal(a, b);
    }

    private static readonly Rect Main = new(0, 0, 2560, 1392);
    private static readonly Rect Left = new(-2560, -120, 2560, 1392);
    private static readonly Rect[] Both = [Main, Left];

    [Fact]
    public void WhenWindowIsOutsideAllMonitorsThenItIsCenteredOnPrimary()
    {
        var saved = new Rect(2874.67, 373.33, 1862.67, 902.67);

        var result = WindowPlacementService.EnsureVisible(saved, Both, Main);

        Assert.Equal(348.665, result.Left, 3);
        Assert.Equal(244.665, result.Top, 3);
        Assert.Equal(1862.67, result.Width, 3);
        Assert.Equal(902.67, result.Height, 3);
    }

    [Fact]
    public void WhenWindowIsOnMonitorWithNegativeCoordinatesThenItIsUnchanged()
    {
        var saved = new Rect(-2000, 100, 1200, 800);

        Assert.Equal(saved, WindowPlacementService.EnsureVisible(saved, Both, Main));
    }

    [Fact]
    public void WhenTitleBarIsPartlyVisibleWithEnoughWidthThenItIsUnchanged()
    {
        var saved = new Rect(2460, 200, 800, 600);

        Assert.Equal(saved, WindowPlacementService.EnsureVisible(saved, [Main], Main));
    }

    [Fact]
    public void WhenOnlyAFewPixelsAreVisibleThenItIsCenteredOnPrimary()
    {
        var saved = new Rect(2530, 200, 800, 600);

        var result = WindowPlacementService.EnsureVisible(saved, [Main], Main);

        Assert.Equal(new Rect(880, 396, 800, 600), result);
    }

    [Fact]
    public void WhenTitleBarIsAboveWorkAreaThenItIsCenteredOnPrimary()
    {
        var saved = new Rect(500, -200, 800, 600);

        var result = WindowPlacementService.EnsureVisible(saved, [Main], Main);

        Assert.Equal(new Rect(880, 396, 800, 600), result);
    }

    [Fact]
    public void WhenTitleBarSpansTwoMonitorsWithoutEnoughOnEitherThenItIsCenteredOnPrimary()
    {
        var saved = new Rect(-60, 100, 120, 600);

        var result = WindowPlacementService.EnsureVisible(saved, Both, Main);

        Assert.Equal(new Rect(1220, 396, 120, 600), result);
    }

    [Fact]
    public void WhenWindowIsLargerThanPrimaryThenItIsShrunkToPrimary()
    {
        var saved = new Rect(5000, 5000, 4000, 3000);

        var result = WindowPlacementService.EnsureVisible(saved, [Main], Main);

        Assert.Equal(Main, result);
    }
}
