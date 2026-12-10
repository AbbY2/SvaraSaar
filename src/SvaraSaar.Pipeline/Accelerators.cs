using Microsoft.Win32;

namespace SvaraSaar.Pipeline;

/// <summary>The graphics chips and neural processors (NPUs) Windows knows on this PC.</summary>
public sealed record AcceleratorInfo(IReadOnlyList<string> Gpus, IReadOnlyList<string> Npus)
{
    public bool HasNpu => Npus.Count > 0;
}

/// <summary>
/// Finds GPUs and NPUs from the driver registry (no WMI, no admin rights). NPUs (Intel AI Boost, Qualcomm Hexagon,
/// AMD Ryzen AI) register in the "compute accelerator" device class. SvaraSaar runs Whisper on the GPU; an NPU is
/// reported so the user knows, but Whisper does not run on it yet.
/// </summary>
public static class Accelerators
{
    private const string Display = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
    private const string Compute = @"SYSTEM\CurrentControlSet\Control\Class\{f01a9d53-3ff6-48d2-9f97-c8a7004be10c}";

    public static AcceleratorInfo Detect() => new(Names(Display), Names(Compute));

    private static List<string> Names(string classKey)
    {
        var names = new List<string>();
        if (!OperatingSystem.IsWindows())
        {
            return names;
        }

        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(classKey);
            foreach (var sub in root?.GetSubKeyNames() ?? [])
            {
                if (sub.Length == 4 && sub.All(char.IsAsciiDigit))
                {
                    using var device = root!.OpenSubKey(sub);
                    if (device?.GetValue("DriverDesc") is string name && name.Length > 0 && !names.Contains(name) &&
                        !name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase) && !name.Contains("Remote Display", StringComparison.OrdinalIgnoreCase))
                    {
                        names.Add(name);
                    }
                }
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // Not readable here: report nothing rather than fail.
        }

        return names;
    }
}
