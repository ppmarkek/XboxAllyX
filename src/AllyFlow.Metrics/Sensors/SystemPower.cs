using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using AllyFlow.Core.Contracts;
using Microsoft.Win32.SafeHandles;

namespace AllyFlow.Metrics.Sensors;

/// <param name="DischargeW">Whole-system power drawn from the battery, in watts. Null on AC or when unknown.</param>
public sealed record SystemPowerReading(PowerSource? Source, double? DischargeW);

/// <summary>Whole-system power from Windows battery reporting. Separate from chip power (ADLX).</summary>
public interface ISystemPowerProvider
{
    bool IsAvailable { get; }
    SystemPowerReading? Read();
}

public sealed class NullSystemPowerProvider : ISystemPowerProvider
{
    public static NullSystemPowerProvider Instance { get; } = new();
    public bool IsAvailable => false;
    public SystemPowerReading? Read() => null;
}

/// <summary>
/// Reads battery discharge rate via IOCTL_BATTERY_QUERY_STATUS (BATTERY_STATUS.Rate, mW, negative while
/// discharging), summed over all batteries, and AC/battery from GetSystemPowerStatus.
/// The firmware updates Rate every few seconds, so average many samples over the same interval
/// and keep screen brightness identical between compared runs.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsBatteryPowerProvider : ISystemPowerProvider
{
    private readonly List<string> _devicePaths;

    public WindowsBatteryPowerProvider() => _devicePaths = EnumerateBatteries();

    public bool IsAvailable => _devicePaths.Count > 0;

    public SystemPowerReading? Read()
    {
        PowerSource? source = GetPowerSource();
        if (_devicePaths.Count == 0) return new SystemPowerReading(source, null);

        double totalMw = 0;
        bool anyDischarging = false;
        foreach (var path in _devicePaths)
        {
            var status = QueryStatus(path);
            if (status is null) continue;
            var s = status.Value;
            if ((s.PowerState & BATTERY_DISCHARGING) != 0 && s.Rate != BATTERY_UNKNOWN_RATE && s.Rate < 0)
            {
                totalMw += -(double)s.Rate;
                anyDischarging = true;
            }
        }

        return new SystemPowerReading(source, anyDischarging && source != PowerSource.AC ? totalMw / 1000.0 : null);
    }

    public static PowerSource? GetPowerSource()
    {
        if (!GetSystemPowerStatus(out var st)) return null;
        return st.ACLineStatus switch { 0 => PowerSource.Battery, 1 => PowerSource.AC, _ => null };
    }

    private static BATTERY_STATUS? QueryStatus(string devicePath)
    {
        using var h = CreateFileW(devicePath, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);
        if (h.IsInvalid) return null;

        uint wait = 0;
        if (!DeviceIoControl(h, IOCTL_BATTERY_QUERY_TAG, ref wait, sizeof(uint), out uint tag, sizeof(uint), out _, IntPtr.Zero)
            || tag == 0)
            return null;

        var bws = new BATTERY_WAIT_STATUS { BatteryTag = tag };
        if (!DeviceIoControl(h, IOCTL_BATTERY_QUERY_STATUS, ref bws, Marshal.SizeOf<BATTERY_WAIT_STATUS>(),
                out BATTERY_STATUS status, Marshal.SizeOf<BATTERY_STATUS>(), out _, IntPtr.Zero))
            return null;
        return status;
    }

    private static List<string> EnumerateBatteries()
    {
        var result = new List<string>();
        var guid = GUID_DEVCLASS_BATTERY;
        IntPtr devs = SetupDiGetClassDevsW(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (devs == INVALID_HANDLE_VALUE) return result;
        try
        {
            for (uint i = 0; i < 16; i++)
            {
                var did = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                if (!SetupDiEnumDeviceInterfaces(devs, IntPtr.Zero, ref guid, i, ref did))
                {
                    if (Marshal.GetLastWin32Error() == ERROR_NO_MORE_ITEMS) break;
                    continue;
                }
                SetupDiGetDeviceInterfaceDetailW(devs, ref did, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                if (size <= 0) continue;
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    // SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize: 8 on x64 (DWORD + WCHAR[1] padded), 6 on x86.
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                    if (SetupDiGetDeviceInterfaceDetailW(devs, ref did, buf, size, out _, IntPtr.Zero))
                    {
                        var path = Marshal.PtrToStringUni(buf + 4);
                        if (!string.IsNullOrEmpty(path)) result.Add(path);
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(devs); }
        return result;
    }

    // --- Win32 interop -----------------------------------------------------------------------------------------

    private static readonly Guid GUID_DEVCLASS_BATTERY = new("72631E54-78A4-11D0-BCF7-00AA00B7B32A");
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);
    private const int DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10, ERROR_NO_MORE_ITEMS = 259;
    private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3, FILE_ATTRIBUTE_NORMAL = 0x80;
    // CTL_CODE(FILE_DEVICE_BATTERY = 0x29, 0x10 / 0x13, METHOD_BUFFERED, FILE_READ_ACCESS)
    private const uint IOCTL_BATTERY_QUERY_TAG = 0x294040, IOCTL_BATTERY_QUERY_STATUS = 0x29404C;
    private const uint BATTERY_DISCHARGING = 0x2;
    private const int BATTERY_UNKNOWN_RATE = unchecked((int)0x80000000);

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BATTERY_WAIT_STATUS { public uint BatteryTag, Timeout, PowerState, LowCapacity, HighCapacity; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BATTERY_STATUS { public uint PowerState, Capacity, Voltage; public int Rate; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, int flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr devs, IntPtr devInfo, ref Guid guid, uint index,
        ref SP_DEVICE_INTERFACE_DATA data);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr devs, ref SP_DEVICE_INTERFACE_DATA data,
        IntPtr detail, int detailSize, out int requiredSize, IntPtr devInfo);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr devs);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref uint inBuf, int inSize,
        out uint outBuf, int outSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref BATTERY_WAIT_STATUS inBuf, int inSize,
        out BATTERY_STATUS outBuf, int outSize, out int returned, IntPtr overlapped);
}

/// <summary>Picks the Windows battery provider on Windows, otherwise the null provider.</summary>
public static class SystemPowerProviders
{
    public static ISystemPowerProvider CreateDefault()
    {
        if (!OperatingSystem.IsWindows()) return NullSystemPowerProvider.Instance;
        try { return new WindowsBatteryPowerProvider(); }
        catch (Exception e) when (e is Win32Exception or DllNotFoundException or EntryPointNotFoundException)
        {
            return NullSystemPowerProvider.Instance;
        }
    }
}
