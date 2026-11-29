namespace RSS_II_RGB.Core.Device;

/// <summary>
/// The query command and its replies (no I/O — unit-testable). A report starts with the report id; a reply repeats the
/// command and the query. Ported from vendor/openrgb AsusAuraTUFKeyboardController.cpp, whose buffers hold no report id.
/// </summary>
public static class DeviceQuery
{
    /// <summary>Fill a report with a query.</summary>
    public static void Build(byte query, Span<byte> report)
    {
        report.Clear();
        report[1] = CoreConstants.CmdQuery;
        report[2] = query;
    }

    /// <summary>Whether a report answers the query; the device also sends reports of its own.</summary>
    public static bool IsReply(byte query, ReadOnlySpan<byte> report)
        => report.Length == CoreConstants.ReportLength && report[1] == CoreConstants.CmdQuery && report[2] == query;

    public static string FirmwareVersion(ReadOnlySpan<byte> reply) => $"{reply[7]:X2}.{reply[6]:X2}.{reply[5]:X2}";

    /// <summary>The form (1 ANSI, 2 ISO) times 100 plus the language.</summary>
    public static int LayoutId(ReadOnlySpan<byte> reply) => reply[5] * 100 + reply[6];
}
