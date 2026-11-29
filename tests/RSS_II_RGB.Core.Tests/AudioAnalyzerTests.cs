using RSS_II_RGB.Core.Audio;

namespace RSS_II_RGB.Core.Tests;

public class AudioAnalyzerTests
{
    private const int Bands = CoreConstants.AudioBandCount;

    private static float[] Tone(int rate, double hz, double seconds, double amplitude = 0.5)
        => Enumerable.Range(0, (int)(rate * seconds)).Select(i => (float)(amplitude * Math.Sin(2 * Math.PI * hz * i / rate))).ToArray();

    private static double Centre(int band)
        => CoreConstants.AudioMinHz * Math.Pow(CoreConstants.AudioMaxHz / CoreConstants.AudioMinHz, (band + 0.5) / Bands);

    private static int Loudest(AudioAnalyzer a)
    {
        double[] levels = a.Levels.ToArray();
        return Array.IndexOf(levels, levels.Max());
    }

    public static TheoryData<int> Rates => new(32000, 44100, 48000, 88200, 96000, 176400, 192000, 384000);

    [Theory]
    [MemberData(nameof(Rates))]
    public void AToneInTheMiddleOfABand_IsLoudestInThatBand(int rate)
    {
        for (int band = 0; band < Bands && Centre(band) < rate * 0.4; band++)
        {
            var a = new AudioAnalyzer(rate);
            a.Add(Tone(rate, Centre(band), 0.5));

            Assert.True(Math.Abs(Loudest(a) - band) <= (band < 3 ? 1 : 0), $"{Centre(band):F0} Hz: band {Loudest(a)}, expected {band}");
        }
    }

    [Theory]
    [MemberData(nameof(Rates))]
    public void LowBands_AreToldApart(int rate)
    {
        var a = new AudioAnalyzer(rate);
        a.Add(Tone(rate, 50, 0.5));
        double[] low = a.Levels[..8].ToArray();

        Assert.True(low.Select(v => Math.Round(v, 3)).Distinct().Count() >= 4, string.Join(" ", low.Select(v => v.ToString("F3"))));
        Assert.True(low[6] < low.Max() / 2);
    }

    [Theory]
    [MemberData(nameof(Rates))]
    public void TheFade_TakesTheSameTime_AtEveryRate(int rate)
    {
        var a = new AudioAnalyzer(rate);
        a.Add(Tone(rate, 1000, 1));
        double start = a.Levels.ToArray().Max();
        a.AddSilence(TimeSpan.FromSeconds(0.45));
        double after = a.Levels.ToArray().Max() / start;

        Assert.InRange(start, 0.9, 1);
        Assert.InRange(after, 0.05, 0.25);
    }

    [Theory]
    [MemberData(nameof(Rates))]
    public void AHop_LastsAboutTwentyMilliseconds(int rate)
        => Assert.InRange(new AudioAnalyzer(rate).HopSize / (double)rate, 0.014, 0.034);

    [Fact]
    public void SilenceAndNoise_BelowTheGate_AreBlack()
    {
        var a = new AudioAnalyzer(48000);
        a.Add(Tone(48000, 1000, 1, amplitude: 0.001));

        Assert.All(a.Levels.ToArray(), v => Assert.Equal(0, v));
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(float.MaxValue)]
    [InlineData(float.Epsilon)]
    public void AnAbnormalSample_NeverMakesALevelAbnormal_AndLeavesNoTrace(float sample)
    {
        var a = new AudioAnalyzer(48000);
        float[] signal = Tone(48000, 1000, 1);
        for (int i = 0; i < signal.Length; i += 100)
        {
            signal[i] = sample;
        }
        a.Add(signal);
        Assert.All(a.Levels.ToArray(), v => Assert.InRange(v, 0, 1));

        a.AddSilence(TimeSpan.FromSeconds(3));
        for (int i = 0; i < 20; i++)
        {
            a.Add(Tone(48000, 1000, 1));
        }
        Assert.InRange(a.Levels.ToArray().Max(), 0.9, 1);
    }

    [Fact]
    public void ALongSilence_IsCheap()
    {
        var a = new AudioAnalyzer(384000);
        a.Add(Tone(384000, 1000, 0.3));
        a.AddSilence(TimeSpan.FromDays(3));

        Assert.True(a.Levels.ToArray().Max() < 0.001);
    }

    [Theory]
    [InlineData(64)]
    [InlineData(1024)]
    [InlineData(16384)]
    public void Fft_ReadsASineAtAQuarter_InItsBin(int size)
    {
        var fft = new Fft(size);
        var power = new double[size / 2];
        fft.Power(Enumerable.Range(0, size).Select(i => (float)Math.Sin(2 * Math.PI * 8 * i / size)).ToArray(), power);

        Assert.Equal(8, Array.IndexOf(power, power.Max()));
        Assert.Equal(0.25, Math.Sqrt(power[8]), 1);
        Assert.True(power[20] < 1e-4);
    }

    [Theory]
    [InlineData(SampleFormat.Float32, new byte[] { 0, 0, 0, 0x3F }, 0.5f)]
    [InlineData(SampleFormat.Pcm16, new byte[] { 0, 0x40 }, 0.5f)]
    [InlineData(SampleFormat.Pcm16, new byte[] { 0, 0x80 }, -1f)]
    [InlineData(SampleFormat.Pcm24, new byte[] { 0, 0, 0x40 }, 0.5f)]
    [InlineData(SampleFormat.Pcm24, new byte[] { 0xFF, 0xFF, 0xFF }, -1f / 8388608)]
    [InlineData(SampleFormat.Pcm32, new byte[] { 0, 0, 0, 0x40 }, 0.5f)]
    [InlineData(SampleFormat.Pcm32, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, -1f / 2147483648)]
    public void EveryFormat_IsRead(SampleFormat format, byte[] one, float expected)
    {
        byte[] stereo = one.Concat(one).Concat(one).Concat(one).Concat(new byte[] { 1 }).ToArray(); // and half a frame
        var mono = new float[4];

        Assert.Equal(2, SampleConverter.ToMono(stereo, format, 2, mono));
        Assert.Equal(expected, mono[0], 0.0000001f);
        Assert.Equal(expected, mono[1], 0.0000001f);
    }

    [Fact]
    public void Channels_AreAveraged_AndNoChannelIsNoData()
    {
        var mono = new float[2];
        Assert.Equal(1, SampleConverter.ToMono(new byte[] { 0, 0x40, 0, 0 }, SampleFormat.Pcm16, 2, mono));
        Assert.Equal(0.25f, mono[0]);
        Assert.Equal(0, SampleConverter.ToMono(new byte[8], SampleFormat.Pcm16, 0, mono));
    }
}
