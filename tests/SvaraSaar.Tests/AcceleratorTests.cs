using SvaraSaar.Core.Settings;
using SvaraSaar.Data;
using SvaraSaar.Pipeline;
using SvaraSaar.Speech;
using Whisper.net.LibraryLoader;

namespace SvaraSaar.Tests;

/// <summary>Hardware-accelerated speech-to-text: choosing the runtime, finding GPUs/NPUs, the setting.</summary>
public sealed class AcceleratorTests
{
    [Theory]
    [InlineData(null, "auto", "auto")]
    [InlineData(null, "cpu", "cpu")]
    [InlineData(null, "GPU", "gpu")]
    [InlineData(null, "npu", "auto")]          // not a choice (yet): falls back to auto
    [InlineData(null, null, "auto")]
    [InlineData("cpu", "gpu", "cpu")]          // the environment variable wins (benchmarks)
    [InlineData("  ", "cpu", "cpu")]
    public void Runtime_choice(string? environment, string? setting, string expected) =>
        Assert.Equal(expected, WhisperRuntime.Choose(environment, setting));

    [Fact]
    public void Gpu_first_with_the_cpu_always_as_fallback()
    {
        Assert.Equal([RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx], WhisperRuntime.Order("auto"));
        Assert.Equal(WhisperRuntime.Order("auto"), WhisperRuntime.Order("gpu"));
        Assert.Equal([RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx], WhisperRuntime.Order("cpu"));
    }

    [Fact]
    public void Hardware_is_listed_without_failing()
    {
        var info = Accelerators.Detect();
        Assert.NotNull(info.Gpus);
        Assert.NotNull(info.Npus);
        Assert.DoesNotContain(info.Gpus, g => g.Contains("Basic Display", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(info.Npus.Count > 0, info.HasNpu);
    }

    [Fact]
    public void Accelerator_setting_round_trips_and_defaults_to_auto()
    {
        Assert.Equal("auto", new SpeechSettings().Accelerator);
        var dir = Path.Combine(Path.GetTempPath(), "svarasaar-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "settings.json");
            SettingsFile.Save(path, new SvaraSaarSettings { Speech = new SpeechSettings { Accelerator = "cpu" } });
            Assert.Equal("cpu", SettingsFile.Load(path).Speech.Accelerator);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
