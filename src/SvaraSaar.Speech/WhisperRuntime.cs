using Whisper.net.LibraryLoader;

namespace SvaraSaar.Speech;

/// <summary>
/// Where Whisper runs. "auto" tries the GPU through Vulkan (Intel, AMD and NVIDIA graphics, including the
/// integrated GPU of most laptops) and falls back to the CPU when there is no usable GPU; "gpu" is the same
/// order; "cpu" never uses the GPU. The choice is made once per process, before the first model loads, so a
/// change applies at the next start. SVARASAAR_ACCELERATOR overrides it (benchmarks, support).
/// </summary>
public static class WhisperRuntime
{
    private static readonly Lock Gate = new();
    private static bool _configured;

    public static string Preference { get; private set; } = "auto";

    public static bool UseGpu => Preference != "cpu";

    /// <summary>The runtime whisper.cpp actually loaded, once a model is open.</summary>
    public static RuntimeLibrary? Loaded => RuntimeOptions.LoadedLibrary;

    public static bool OnGpu => Loaded is RuntimeLibrary.Vulkan or RuntimeLibrary.Cuda or RuntimeLibrary.Cuda12;

    /// <summary>"GPU (Vulkan)", "CPU", or "not loaded yet".</summary>
    public static string Describe() => Loaded switch
    {
        null => "not loaded yet",
        RuntimeLibrary.Vulkan => "GPU (Vulkan)",
        RuntimeLibrary.Cuda or RuntimeLibrary.Cuda12 => "GPU (CUDA)",
        RuntimeLibrary.OpenVino => "OpenVINO",
        RuntimeLibrary.CpuNoAvx => "CPU (no AVX)",
        _ => "CPU",
    };

    /// <summary>Set the order of runtimes to try. Only the first call counts (the native library loads once).</summary>
    public static void Configure(string? preference)
    {
        lock (Gate)
        {
            if (_configured)
            {
                return;
            }

            Preference = Choose(Environment.GetEnvironmentVariable("SVARASAAR_ACCELERATOR"), preference);
            RuntimeOptions.RuntimeLibraryOrder = [.. Order(Preference)];
            _configured = true;
        }
    }

    /// <summary>The environment variable wins over the setting; anything unknown means "auto".</summary>
    public static string Choose(string? environment, string? preference)
    {
        var chosen = (string.IsNullOrWhiteSpace(environment) ? preference ?? "auto" : environment).Trim().ToLowerInvariant();
        return chosen is "cpu" or "gpu" ? chosen : "auto";
    }

    /// <summary>The runtimes to try, in order: the GPU first unless "cpu"; the CPU is always the fallback.</summary>
    public static IReadOnlyList<RuntimeLibrary> Order(string preference) => preference == "cpu"
        ? [RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx]
        : [RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx];
}
