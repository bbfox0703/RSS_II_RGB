namespace RSS_II_RGB.App.Tests;

public class ControllerConfigTests
{
    // The controller skips a rebuild for an equal configuration, so equality must be by value.
    [Fact]
    public void Configurations_CompareByValue()
    {
        var a = new ControllerConfig { PercentThresholds = new Thresholds(1, 2, 3) };
        var b = new ControllerConfig { PercentThresholds = new Thresholds(1, 2, 3) };

        Assert.Equal(a, b);
        Assert.NotEqual(a, b with { PercentThresholds = new Thresholds(1, 2, 4) });
        Assert.NotEqual(a, b with { Brightness = 0.5 });
    }
}
