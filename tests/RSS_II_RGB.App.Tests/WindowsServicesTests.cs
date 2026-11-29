using System.ComponentModel;
using Microsoft.Win32;
using RSS_II_RGB.Core.Layout;
using RSS_II_RGB.Core.Logging;
using RSS_II_RGB.Windows;

namespace RSS_II_RGB.App.Tests;

/// <summary>Auto-start, below a registry key of the test, so the user's own entries are not touched.</summary>
public sealed class StartupManagerTests : IDisposable
{
    private const string Name = "RSS_TEST";
    private const string Exe = @"C:\Program Files\App\app.exe"; // need not exist

    private readonly string _root = $@"SOFTWARE\RSS_II_RGB_Tests_{Guid.NewGuid():N}\";
    private readonly Win32StartupManager _startup;

    public StartupManagerTests()
    {
        Registry.CurrentUser.CreateSubKey(_root + WindowsConstants.RunKey).Dispose();
        Registry.CurrentUser.CreateSubKey(_root + WindowsConstants.RunApprovalKey).Dispose();
        _startup = Manager(Exe);
    }

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_root.TrimEnd('\\'));

    private Win32StartupManager Manager(string exe) => new(Name, "--minimized", _root, exe);

    private object? Value(string key)
    {
        using RegistryKey k = Registry.CurrentUser.OpenSubKey(_root + key)!;
        return k.GetValue(Name);
    }

    private void Set(string key, object value)
    {
        using RegistryKey k = Registry.CurrentUser.OpenSubKey(_root + key, writable: true)!;
        k.SetValue(Name, value);
    }

    [Fact]
    public void Enabling_RegistersThisProgram_AndDisablingRemovesIt()
    {
        Assert.False(_startup.IsEnabled());
        _startup.SetEnabled(true);
        Assert.True(_startup.IsEnabled());
        Assert.Equal($"\"{Exe}\" --minimized", Value(WindowsConstants.RunKey));

        _startup.SetEnabled(false);
        Assert.False(_startup.IsEnabled());
        Assert.Null(Value(WindowsConstants.RunKey));
    }

    [Fact]
    public void AnEntryOfAnotherCopy_IsNotThisOne()
    {
        Manager(@"D:\Other\app.exe").SetEnabled(true);

        Assert.False(_startup.IsEnabled());
        Assert.True(Manager(@"d:\other\APP.exe").IsEnabled());
    }

    [Theory]
    [InlineData(0x02, true)]
    [InlineData(0x06, true)]
    [InlineData(0x03, false)]
    [InlineData(0x07, false)]
    public void AnEntryTheUserTurnedOff_IsNotEnabled_UntilTheyTickItAgain(byte state, bool enabled)
    {
        _startup.SetEnabled(true);
        Set(WindowsConstants.RunApprovalKey, new byte[] { state, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 });
        Assert.Equal(enabled, _startup.IsEnabled());

        _startup.SetEnabled(true);
        Assert.True(_startup.IsEnabled());
    }

    [Fact]
    public void Repair_PointsAMovedEntryHere()
    {
        Set(WindowsConstants.RunKey, @"""C:\No such folder\app.exe"" --minimized");
        _startup.Repair();

        Assert.True(_startup.IsEnabled());
    }

    [Fact]
    public void Repair_LeavesWhatIsNotItsOwn()
    {
        _startup.Repair();
        Assert.Null(Value(WindowsConstants.RunKey));

        string existing = $"\"{Environment.ProcessPath}\" --minimized";
        Set(WindowsConstants.RunKey, existing);
        _startup.Repair();
        Assert.Equal(existing, Value(WindowsConstants.RunKey));

        Set(WindowsConstants.RunKey, "unquoted.exe");
        _startup.Repair();
        Assert.Equal("unquoted.exe", Value(WindowsConstants.RunKey));
    }
}

public sealed class KeyboardHookTests
{
    [Fact]
    public async Task TheHook_CanBeInstalledAndRemoved_Repeatedly()
    {
        for (int i = 0; i < 3; i++)
        {
            await using var hook = new Win32KeyboardHook(ScopeIILayout.Profile, new NullLog());
            try
            {
                await hook.StartAsync(TestContext.Current.CancellationToken);
            }
            catch (Win32Exception ex)
            {
                Assert.Skip($"Windows allows no hook here: {ex.Message}");
            }
            Assert.True(hook.IsInstalled);
            await hook.StopAsync(TestContext.Current.CancellationToken);
            Assert.False(hook.IsInstalled);
        }
    }

    [Fact]
    public void TheConsoleSession_CanBeAsked()
        => _ = new Win32ConsoleSession().IsActive;

    private sealed class NullLog : ILogSink
    {
        public void Log(LogLevel level, string message, Exception? exception = null)
        {
        }
    }
}
