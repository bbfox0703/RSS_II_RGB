using RSS_II_RGB.Core.Ipc;
using RSS_II_RGB.Core.Sensors;

namespace RSS_II_RGB.Core.Tests;

public class SensorStateTests
{
    private long _now = 1_000_000;
    private readonly double[] _bands = new double[CoreConstants.AudioBandCount];

    private SensorState State() => new(() => _now);

    private static SensorSample Sample(SensorKind kind, params double[] values) => new(kind, values, 0);

    [Fact]
    public void WithoutASample_ThereIsNoData()
    {
        SensorState state = State();

        Assert.All(new[] { state.CpuUtil, state.MemUtil, state.GpuUtil, state.GpuTemp }, v => Assert.True(double.IsNaN(v)));
        Assert.Equal(0, state.CopyAudioBands(_bands));
    }

    [Theory]
    [InlineData(SensorKind.CpuUtil)]
    [InlineData(SensorKind.MemUtil)]
    [InlineData(SensorKind.GpuUtil)]
    [InlineData(SensorKind.GpuTemp)]
    public void AMetric_Expires_AndIsClearedByAnEmptySample(SensorKind kind)
    {
        SensorState state = State();
        double Value() => kind switch
        {
            SensorKind.CpuUtil => state.CpuUtil,
            SensorKind.MemUtil => state.MemUtil,
            SensorKind.GpuUtil => state.GpuUtil,
            _ => state.GpuTemp,
        };

        state.Apply(Sample(kind, 42));
        _now += CoreConstants.MetricLifetimeMs;
        Assert.Equal(42, Value());
        _now++;
        Assert.True(double.IsNaN(Value()));

        state.Apply(Sample(kind, 42));
        state.Apply(Sample(kind));
        Assert.True(double.IsNaN(Value()));
    }

    [Fact]
    public void AudioBands_Expire_AndAreClearedByAnEmptySample()
    {
        SensorState state = State();
        state.Apply(Sample(SensorKind.AudioBands, 0.5, 1));
        _now += CoreConstants.AudioLifetimeMs;
        Assert.Equal(2, state.CopyAudioBands(_bands));
        _now++;
        Assert.Equal(0, state.CopyAudioBands(_bands));

        state.Apply(Sample(SensorKind.AudioBands, 0.5, 1));
        state.Apply(Sample(SensorKind.AudioBands));
        Assert.Equal(0, state.CopyAudioBands(_bands));
    }

    [Fact]
    public void TheStateKeepsItsOwnCopyOfTheBands()
    {
        SensorState state = State();
        double[] values = { 0.5 };
        state.Apply(new SensorSample(SensorKind.AudioBands, values, 0));
        values[0] = 0.9;
        state.CopyAudioBands(_bands);

        Assert.Equal(0.5, _bands[0]);
    }

    [Theory]
    [InlineData(SensorKind.CpuUtil, new[] { double.NaN })]
    [InlineData(SensorKind.CpuUtil, new[] { -1.0 })]
    [InlineData(SensorKind.CpuUtil, new[] { 100.5 })]
    [InlineData(SensorKind.CpuUtil, new[] { 1.0, 2.0 })]
    [InlineData(SensorKind.GpuTemp, new[] { double.PositiveInfinity })]
    [InlineData(SensorKind.AudioBands, new[] { 0.5, 1.5 })]
    [InlineData(SensorKind.AudioBands, new[] { 0.5, double.NaN })]
    [InlineData(SensorKind.AudioBands, null)]
    [InlineData(SensorKind.CpuUtil, null)]
    [InlineData((SensorKind)0, new[] { 1.0 })]
    [InlineData((SensorKind)99, new[] { 1.0 })]
    public void AnInvalidSample_ChangesNothing(SensorKind kind, double[]? values)
    {
        SensorState state = State();
        state.Apply(Sample(SensorKind.CpuUtil, 42));
        state.Apply(Sample(SensorKind.AudioBands, 0.25));
        var bad = new SensorSample(kind, values!, 0);

        Assert.False(bad.IsValid());
        state.Apply(bad);

        Assert.Equal(42, state.CpuUtil);
        Assert.Equal(1, state.CopyAudioBands(_bands));
        Assert.Equal(0.25, _bands[0]);
    }

    [Fact]
    public void TooManyBands_AreInvalid()
    {
        Assert.True(Sample(SensorKind.AudioBands, new double[CoreConstants.MaxAudioBands]).IsValid());
        Assert.False(Sample(SensorKind.AudioBands, new double[CoreConstants.MaxAudioBands + 1]).IsValid());
    }

    // The numbers go over the pipe.
    [Fact]
    public void TheKindsKeepTheirNumbers()
        => Assert.Equal(new[] { "GpuTemp=1", "AudioBands=2", "CpuUtil=3", "MemUtil=4", "GpuUtil=5" },
                        Enum.GetValues<SensorKind>().Select(k => $"{k}={(int)k}"));
}
