using SvaraSaar.Audio;

namespace SvaraSaar.Tests;

public sealed class CallAppTests
{
    /// <summary>A Teams call in Zen Browser went unnoticed: zen.exe was not a known call app (12 Nov 2026).</summary>
    [Theory]
    [InlineData("zen")]
    [InlineData("ms-teams")]
    [InlineData("msedge")]
    [InlineData("vivaldi")]
    [InlineData("opera")]
    public void Browsers_and_call_apps_that_hold_the_mic_for_a_call_are_known(string process) =>
        Assert.Contains(process, AudioCatalog.KnownCallApps);

    [Fact]
    public void Names_are_lower_case_without_exe_and_listed_once()
    {
        Assert.All(AudioCatalog.KnownCallApps, a => Assert.Equal(a.ToLowerInvariant(), a));
        Assert.DoesNotContain(AudioCatalog.KnownCallApps, a => a.EndsWith(".exe", StringComparison.Ordinal));
        Assert.Equal(AudioCatalog.KnownCallApps.Count, AudioCatalog.KnownCallApps.Distinct().Count());
    }
}
