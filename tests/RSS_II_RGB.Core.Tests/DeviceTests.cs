using RSS_II_RGB.Core.Device;
using RSS_II_RGB.Core.Layout;
using RSS_II_RGB.Core.Rendering;

namespace RSS_II_RGB.Core.Tests;

public class DeviceTests
{
    // What a Scope II RX answers.
    private static byte[] Report(string hex)
    {
        var report = new byte[CoreConstants.ReportLength];
        Convert.FromHexString(hex).CopyTo(report, 0);
        return report;
    }

    private static readonly byte[] Version = Report("00120000001300010006040600000000");
    private static readonly byte[] Layout = Report("00121200000110000000000000000000");

    [Fact]
    public void TheRepliesOfARealKeyboard_AreRead()
    {
        Assert.True(DeviceQuery.IsReply(CoreConstants.QueryVersion, Version));
        Assert.Equal("01.00.13", DeviceQuery.FirmwareVersion(Version));
        Assert.True(DeviceQuery.IsReply(CoreConstants.QueryLayout, Layout));
        Assert.Equal(116, DeviceQuery.LayoutId(Layout));
    }

    [Fact]
    public void OtherReports_AreNoReplies()
    {
        Assert.False(DeviceQuery.IsReply(CoreConstants.QueryLayout, Version));
        Assert.False(DeviceQuery.IsReply(CoreConstants.QueryVersion, Layout));
        Assert.False(DeviceQuery.IsReply(CoreConstants.QueryVersion, Report("00C08100")));
        Assert.False(DeviceQuery.IsReply(CoreConstants.QueryVersion, Version.AsSpan(0, 20)));
        Assert.False(DeviceQuery.IsReply(CoreConstants.QueryVersion, default));
    }

    [Fact]
    public void AQuery_IsTheCommandAndNothingElse()
    {
        var report = new byte[CoreConstants.ReportLength];
        Array.Fill(report, (byte)0xFF);
        DeviceQuery.Build(0x12, report);

        Assert.Equal(new byte[] { 0, 0x12, 0x12 }, report[..3]);
        Assert.All(report[3..], b => Assert.Equal(0, b));
    }

    [Theory]
    [InlineData(117, false)]
    [InlineData(116, false)] // Traditional Chinese, the keyboard this was tested with
    [InlineData(101, false)]
    [InlineData(204, true)]
    [InlineData(203, true)]
    [InlineData(211, true)]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    public void TheLayoutId_ChoosesTheProfile(int layoutId, bool iso)
        => Assert.Same(iso ? ScopeIILayout.IsoProfile : ScopeIILayout.Profile, ScopeIILayout.ProfileFor(layoutId));

    [Fact]
    public void TheIsoProfile_DiffersByItsThreeKeys()
    {
        byte[] ansi = ScopeIILayout.Profile.Keys.ToArray().Select(k => k.KeyId).ToArray();
        byte[] iso = ScopeIILayout.IsoProfile.Keys.ToArray().Select(k => k.KeyId).ToArray();

        Assert.Equal(108, iso.Length);
        Assert.Equal(new byte[] { 0x7A }, ansi.Except(iso));
        Assert.Equal(new byte[] { 0x0C, 0x6B }, iso.Except(ansi).Order());
    }

    [Fact]
    public void AnIsoFrame_AddressesEveryKeyOnce()
    {
        KeyboardProfile profile = ScopeIILayout.IsoProfile;
        var pixels = new Rgb[profile.LedCount];
        var dest = new byte[profile.FrameBufferSize];
        DirectProtocol.BuildFrame(profile, pixels, dest);

        var ids = new List<byte>();
        for (int p = 0; p < profile.PacketsPerFrame; p++)
        {
            for (int j = 0; j < dest[p * CoreConstants.ReportLength + 3]; j++)
            {
                ids.Add(dest[p * CoreConstants.ReportLength + 5 + j * 4]);
            }
        }
        Assert.Equal(profile.Keys.ToArray().Select(k => k.KeyId), ids);
    }

    public static TheoryData<LedKey[]> BadTables => new()
    {
        Array.Empty<LedKey>(),
        new LedKey[] { new(1, "A", 0, 0, 1) },
        new LedKey[] { new(1, "A", 0, 0, 0), new(1, "B", 0, 1, 1) },
        new LedKey[] { new(1, "A", 6, 0, 0) },
        new LedKey[] { new(1, "A", 0, 24, 0) },
        new LedKey[] { new(1, "A", -1, 0, 0) },
    };

    [Theory]
    [MemberData(nameof(BadTables))]
    public void AnInconsistentTable_IsRefused(LedKey[] keys)
        => Assert.Throws<ArgumentException>(() => new KeyboardProfile("bad", 6, 24, keys));
}
