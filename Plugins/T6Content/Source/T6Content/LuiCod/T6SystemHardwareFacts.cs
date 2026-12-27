using System.Runtime.InteropServices;

namespace T6.Content.LuiCod;

// ============================================================================
// The machine facts of the computer the port runs on (IT6HardwareFacts). On macOS, sysctl and
// CoreGraphics supply the native facts (see the Mac partial); on Windows, use the calls closest
// to the ones t6mp makes:
//   * CPU count: GetSystemInfo.dwNumberOfProcessors (Sys_Init's s_cpuCount);
//   * CPU name: the CPUID brand string as Windows reports it (HKLM ...\CentralProcessor\0 ProcessorNameString);
//   * CPU GHz: the processor's rated clock (~MHz / 1000). Retail's Sys_FindInfo times rdtsc against the performance
//     counter; the port reads the rate Windows measured at boot (the same clock, not a new measurement);
//   * memory: GlobalMemoryStatusEx.ullTotalPhys in MB;
//   * GPU: the primary display device's DeviceString (EnumDisplayDevicesA, as Sys_DetectVideoCard 00479be0) and the
//     PCI vendor id from its DeviceID ("PCI\VEN_xxxx");
//   * display modes: each attached output's 32-bpp modes (EnumDisplaySettingsA). Retail asks DXGI
//     (IDXGIOutput::GetDisplayModeList R8G8B8A8_UNORM); the catalog only keeps the distinct sizes of 800x600 and above,
//     which both lists report alike;
//   * sound devices: not enumerated (XAudio2 2.7's device list has no plain Win32 counterpart): null, the -nosnd arm;
//   * the working directory: the install directory (the executable's directory, as a retail launch has it);
//   * documents: SHGetFolderPath(CSIDL_PERSONAL).
// The window is the host's (its client size and fullscreen state).
// ============================================================================
internal sealed partial class T6SystemHardwareFacts : IT6HardwareFacts
{
    public T6SystemHardwareFacts(string installDirectory, int windowWidth, int windowHeight, bool windowFullscreen)
    {
        CurrentDirectory = installDirectory;
        WindowWidth = windowWidth;
        WindowHeight = windowHeight;
        WindowFullscreen = windowFullscreen;
        PersonalDocumentsPath = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (OperatingSystem.IsMacOS())
        {
            CpuCount = Environment.ProcessorCount;
            CpuName = ReadMacString("machdep.cpu.brand_string");
            CpuGHz = ReadMacUInt64("hw.cpufrequency") / 1_000_000_000.0;
            ConfigureGHz = CpuGHz;
            SysMB = (int)(ReadMacUInt64("hw.memsize") >> 20);
            // Apple Silicon has no PCI GPU vendor or rated CPU clock. Leave unavailable facts absent.
            GpuDescription = "";
            uint display = CGMainDisplayID();
            DesktopWidth = (int)CGDisplayPixelsWide(display);
            DesktopHeight = (int)CGDisplayPixelsHigh(display);
            AdapterOutputs = ReadMacDisplayModes();
            return;
        }
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("T6 hardware discovery supports Windows and macOS");

        GetSystemInfo(out var info);
        CpuCount = (int)info.dwNumberOfProcessors;
        using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
        {
            CpuName = ((key?.GetValue("ProcessorNameString") as string) ?? "").Trim();
            CpuGHz = ((key?.GetValue("~MHz") as int?) ?? 0) / 1000.0;
        }
        ConfigureGHz = CpuGHz;
        var memory = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        GlobalMemoryStatusEx(ref memory);
        SysMB = (int)(memory.ullTotalPhys >> 20);
        DesktopWidth = GetSystemMetrics(0);
        DesktopHeight = GetSystemMetrics(1);
        var outputs = new List<IReadOnlyList<T6DisplayMode>>();
        GpuDescription = "";
        for (uint i = 0; ; ++i)
        {
            var device = new DISPLAY_DEVICEA { cb = Marshal.SizeOf<DISPLAY_DEVICEA>() };
            if (!EnumDisplayDevicesA(null, i, ref device, 0))
                break;
            if ((device.StateFlags & DISPLAY_DEVICE_PRIMARY_DEVICE) != 0)
            {
                GpuDescription = device.DeviceString;
                GpuVendorId = VendorId(device.DeviceID);
            }
            if ((device.StateFlags & DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) == 0 || outputs.Count == 8)
                continue;
            var modes = new List<T6DisplayMode>();
            for (int m = 0; ; ++m)
            {
                var mode = new DEVMODEA { dmSize = (short)Marshal.SizeOf<DEVMODEA>() };
                if (!EnumDisplaySettingsA(device.DeviceName, m, ref mode))
                    break;
                if (mode.dmBitsPerPel == 32)
                    modes.Add(new T6DisplayMode((uint)mode.dmPelsWidth, (uint)mode.dmPelsHeight, (uint)mode.dmDisplayFrequency));
            }
            outputs.Add(modes);
        }
        AdapterOutputs = outputs.Count == 0 ? null : outputs;
    }

    static uint VendorId(string deviceId)
    {
        int at = deviceId.IndexOf("VEN_", StringComparison.OrdinalIgnoreCase);
        return at >= 0 && deviceId.Length >= at + 8 && uint.TryParse(deviceId.AsSpan(at + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out uint v) ? v : 0;
    }

    public int CpuCount { get; }
    public double CpuGHz { get; }
    public double ConfigureGHz { get; }
    public int SysMB { get; }
    public string CpuName { get; }
    public string GpuDescription { get; }
    public int DesktopWidth { get; }
    public int DesktopHeight { get; }
    public IReadOnlyList<IReadOnlyList<T6DisplayMode>>? AdapterOutputs { get; }
    public uint GpuVendorId { get; }
    public int WindowWidth { get; }
    public int WindowHeight { get; }
    public bool WindowFullscreen { get; }
    public IReadOnlyList<T6SoundDevice>? SoundDevices => null;
    public string CurrentDirectory { get; }
    public string PersonalDocumentsPath { get; }

    const int DISPLAY_DEVICE_ATTACHED_TO_DESKTOP = 0x1;
    const int DISPLAY_DEVICE_PRIMARY_DEVICE = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    struct SYSTEM_INFO
    {
        public ushort wProcessorArchitecture, wReserved;
        public uint dwPageSize;
        public IntPtr lpMinimumApplicationAddress, lpMaximumApplicationAddress, dwActiveProcessorMask;
        public uint dwNumberOfProcessors, dwProcessorType, dwAllocationGranularity;
        public ushort wProcessorLevel, wProcessorRevision;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual,
            ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    struct DISPLAY_DEVICEA
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    struct DEVMODEA
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields;
        public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("kernel32.dll")]
    static extern void GetSystemInfo(out SYSTEM_INFO info);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);

    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool EnumDisplayDevicesA(string? device, uint devNum, ref DISPLAY_DEVICEA displayDevice, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Ansi)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool EnumDisplaySettingsA(string deviceName, int modeNum, ref DEVMODEA devMode);
}
