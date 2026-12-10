using System.Runtime.InteropServices;

namespace SvaraSaar.Audio;

/// <summary>On mains power or battery, battery level and battery saver.</summary>
public readonly record struct PowerState(bool OnAc, int? BatteryPercent, bool BatterySaver);

/// <summary>Reads GetSystemPowerStatus. Unknown power (desktops, VMs) counts as mains power.</summary>
public static partial class PowerStatus
{
    public static PowerState Read()
    {
        if (!GetSystemPowerStatus(out var s))
        {
            return new PowerState(true, null, false);
        }

        // ACLineStatus: 0 = battery, 1 = mains, 255 = unknown (treated as mains).
        return new PowerState(s.ACLineStatus != 0, s.BatteryLifePercent == 255 ? null : s.BatteryLifePercent, s.SystemStatusFlag == 1);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out SystemPowerStatus status);
}
