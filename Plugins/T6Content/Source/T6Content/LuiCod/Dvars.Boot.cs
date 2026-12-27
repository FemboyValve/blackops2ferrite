using System.Text;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The machine-dependent half of the retail boot dvar catalog (DvarCatalog.g.cs calls these where t6mp runs them):
// registrations whose values, counts or enum lists come from the hardware, the file system or the install, transcribed
// from t6mp with the facts supplied by the host (IT6HardwareFacts), and the boot steps of other subsystems the catalog
// reaches at their retail position (IDvarBootHost). Nothing here invents a value: a fact the host does not know is a
// null / absent fact and takes the retail arm for it (no DXGI factory, no sound device).
// ============================================================================

/// <summary>A display mode of one output of the first adapter with outputs (DXGI_MODE_DESC: Width, Height,
/// RefreshRate.Numerator), in the order IDXGIOutput::GetDisplayModeList(DXGI_FORMAT_R8G8B8A8_UNORM,
/// DXGI_ENUM_MODES_SCALING) lists them.</summary>
internal readonly record struct T6DisplayMode(uint Width, uint Height, uint RefreshNumerator);

/// <summary>An XAudio2 2.7 output device (IXAudio2::GetDeviceDetails): its DisplayName and DeviceID, whether
/// SD_XAudio2CheckDevice accepts it (two or more output channels and a mastering voice can be created on it), and
/// whether its Role is GlobalDefaultDevice.</summary>
internal readonly record struct T6SoundDevice(string DisplayName, string DeviceId, bool Usable, bool GlobalDefault);

/// <summary>The machine facts the retail boot reads (sys_info, the DXGI adapter, the game window, the audio devices,
/// the working directory and the user's documents folder).</summary>
internal interface IT6HardwareFacts
{
    /// <summary>s_cpuCount (t6mp 0287f990): the logical processor count Sys_Init measured.</summary>
    int CpuCount { get; }

    /// <summary>sys_info.cpuGHz / configureGHz (Sys_FindInfo: the measured clock), sysMB (physical memory in MB),
    /// cpuName, gpuDescription.</summary>
    double CpuGHz { get; }
    double ConfigureGHz { get; }
    int SysMB { get; }
    string CpuName { get; }
    string GpuDescription { get; }

    /// <summary>GetSystemMetrics(SM_CXSCREEN / SM_CYSCREEN): the desktop size.</summary>
    int DesktopWidth { get; }
    int DesktopHeight { get; }

    /// <summary>The display modes of each output (up to 8) of the first DXGI adapter that has an output and creates
    /// a feature level 10.0+ device; null when CreateDXGIFactory1 fails (R_EnumAdaptersAndModes then registers
    /// nothing).</summary>
    IReadOnlyList<IReadOnlyList<T6DisplayMode>>? AdapterOutputs { get; }

    /// <summary>That adapter's PCI vendor id (DXGI_ADAPTER_DESC.VendorId).</summary>
    uint GpuVendorId { get; }

    /// <summary>The game window the host created (its client size is vidConfig.displayWidth / displayHeight;
    /// retail sizes it from r_mode) and whether it is fullscreen.</summary>
    int WindowWidth { get; }
    int WindowHeight { get; }
    bool WindowFullscreen { get; }

    /// <summary>The XAudio2 output devices; null when sound does not start (SND_ShouldInit false: -nosnd, a
    /// remote-desktop session; or no SndDriverGlobals asset): SND_InitAfterGlobals then registers nothing.</summary>
    IReadOnlyList<T6SoundDevice>? SoundDevices { get; }

    /// <summary>_getcwd: the process's working directory (the install directory for a retail launch).</summary>
    string CurrentDirectory { get; }

    /// <summary>SHGetFolderPathA(CSIDL_PERSONAL | CSIDL_FLAG_CREATE): the user's documents folder.</summary>
    string PersonalDocumentsPath { get; }
}

/// <summary>The boot steps of other subsystems the retail boot runs between its dvar registrations (called by
/// DvarCatalog.g.cs at their t6mp position), and the install facts the catalog reads.</summary>
internal interface IDvarBootHost
{
    IT6HardwareFacts Hardware { get; }

    // Actual current engine session state, including Zombies bit0x10. BG's
    // traversal registration reads this at each genuine registration stage.
    int SessionModeState { get; }

    /// <summary>SEH_GetCurrentLanguage: the install's language index and name (localization_mp.txt).</summary>
    int LanguageIndex { get; }
    byte[] LanguageName { get; }

    void GamerProfile_InitOnce();             // Com_Init 0088d654 (005216b0)
    void LUI_CoD_InitMemory();                // Com_Init 0088d6a4 (004ebb10)
    void ExecStartupConfigs();                // Com_Init 0088d717..0088d7cd
    void InitHardwareProfile();               // Com_Init 0088d7de (004de8d0)
    void Cbuf_AddText(int localClientNum, ReadOnlySpan<byte> text);   // 005bdf70
    void Cbuf_Execute();                      // 0056d1b0
    void Perks_CalculateStringHashes();       // 005ca120, the tail of Perks_RegisterDvars
    void LiveStats_SetupStates();             // LiveStats_Init's first call (0057e1a0)
    void BG_UnlockableItemsInit();            // LiveStats_Init's call
    void Com_GametypeSettings_Init();         // Com_Init 0088da07 (0052c560)
    void Content_InitPacks();                 // Content_Init 005cdf90 (004ccf30): the content-pack registry
    void UI_LoadMaps();                       // 006a1e10: the UI map list and ui_mapCount
    void InitGamerProfiles();                 // Com_Init 0088df3c (006d8e50)
}

internal sealed partial class Dvars
{
    IDvarBootHost? bootHost_;
    IDvarBootHost? lastBootHost_;

    IDvarBootHost BootHost => bootHost_ ?? lastBootHost_ ?? throw new InvalidOperationException("the boot dvar catalog runs inside Dvars.Boot");

    /// <summary>Releases the retained boot host reference on LUI host shutdown.</summary>
    internal void ClearBootHost() => lastBootHost_ = null;

    /// <summary>
    /// Runs <paramref name="stage"/> (a DvarCatalog.g.cs entry: WinMain_RegisterDvars, Com_Init_Try_Block_Function,
    /// CL_Client_InitFrontendXAssets_desc, CL_InitUI, Com_Init_Tail) with <paramref name="host"/> answering its steps.
    /// </summary>
    public void Boot(IDvarBootHost host, Action stage)
    {
        var previous = bootHost_;
        bootHost_ = host;
        lastBootHost_ = host;
        try
        {
            stage();
        }
        finally
        {
            bootHost_ = previous;
        }
    }

    IT6HardwareFacts Hardware => BootHost.Hardware;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0041b190: the worker thread count R_RegisterDvars and Com_Init give r_smp_worker_threads: s_cpuCount (unsigned)
    // <= 2 -> 1, <= 4 -> 2, <= 10 -> s_cpuCount - 2, else 8.
    // ---------------------------------------------------------------------------------------------------------------
    int R_GetWorkerThreadCount()
    {
        uint cpu = (uint)Hardware.CpuCount;
        if (cpu <= 2)
            return 1;
        if (cpu <= 4)
            return 2;
        if (cpu <= 10)
            return (int)cpu - 2;
        return 8;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // R_RegisterDvars' worker loop (t6mp 00717f40, after r_smp_worker_threads; server 00896170 source ~1085): for i below
    // Dvar_GetInt(r_smp_worker_threads): "r_smp_worker_thread%d" BOOL (i < the worker thread count), flags 0x4000 for an
    // enabled worker, 0x40 for one the hardware cannot run.
    // ---------------------------------------------------------------------------------------------------------------
    void R_RegisterDvars_WorkerThreads()
    {
        int threads = Dvar_GetInt(Dvar_FindVar("r_smp_worker_threads"u8));
        for (int i = 0; i < threads; ++i)
        {
            bool enabled = (uint)i < (uint)R_GetWorkerThreadCount();
            Dvar_RegisterBool(Encoding.ASCII.GetBytes($"r_smp_worker_thread{i}"), enabled, enabled ? 0x4000u : 0x40u, "");
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008c6830: FS_RegisterDvars. fs_cdpath is Sys_DefaultCDPath (006e28c0: ""); fs_basepath Sys_Cwd (006d8280:
    // _getcwd into a 0xff-byte buffer, NUL at 0xff); fs_homepath Sys_DefaultHomePath (00968300: NULL), which falls back
    // to fs_basepath's reset string (0065dc70); fs_userDocuments SHGetFolderPathA(CSIDL_PERSONAL | CSIDL_FLAG_CREATE)
    // copied into 0x100 bytes (I_strncpyz 0049b6a0) and "\Activision\CoD" appended (I_strncat 005bbeb0).
    // ---------------------------------------------------------------------------------------------------------------
    internal void FS_RegisterDvars()
    {
        Dvar_RegisterInt("fs_debug"u8, 0, 0, 2, 0x0, "");
        Dvar_RegisterBool("fs_copyfiles"u8, false, 0x10, "");
        Dvar_RegisterString("fs_cdpath"u8, ""u8, 0x10, "");
        byte[] cwd = Truncate(Encoding.Latin1.GetBytes(Hardware.CurrentDirectory), 0xff);
        var basepath = Dvar_RegisterString("fs_basepath"u8, cwd, 0x210, "");
        Dvar_RegisterString("fs_basegame"u8, ""u8, 0x10, "");
        Dvar_RegisterString("fs_game"u8, ""u8, 0x14, "");
        Dvar_RegisterString("fs_usermapdir"u8, ""u8, 0x44, "");
        Dvar_RegisterBool("fs_ignoreLocalized"u8, false, 0xa0, "");
        Dvar_RegisterString("fs_homepath"u8, basepath.Reset.Str ?? [], 0x210, "");
        byte[] documents = Truncate(Encoding.Latin1.GetBytes(Hardware.PersonalDocumentsPath), 0xff);
        documents = Truncate([.. documents, .. "\\Activision\\CoD"u8], 0xff);
        Dvar_RegisterString("fs_userDocuments"u8, documents, 0x10, "");
        Dvar_RegisterBool("fs_restrict"u8, false, 0x10, "");
        Dvar_RegisterBool("fs_usedevdir"u8, false, 0x10, "");
    }

    static byte[] Truncate(byte[] text, int max) => text.Length <= max ? text : text[..max];

    // ---------------------------------------------------------------------------------------------------------------
    // SEH_UpdateLanguageInfo (t6mp 006f0030, from FS_InitFilesystem): "language" is cleared (00897550), then for the
    // language table entry that matches the install's language loc_language takes its index and "language" its name.
    // ---------------------------------------------------------------------------------------------------------------
    void SEH_UpdateLanguageInfo_Dvars()
    {
        Dvar_SetStringFromSource(Dvar_FindVar("language"u8), ""u8);
        Dvar_SetIntFromSource(loc_language, BootHost.LanguageIndex, DvarSetSource.Internal);
        Dvar_SetStringFromSource(Dvar_FindVar("language"u8), BootHost.LanguageName);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00598280: Com_SetRecommended(lc, 0) (the first-run arm of Com_Init's com_recommendedSet block): Sys_GetInfo
    // (sys_info), the configure.csv sections, Sys_ArchiveInfo (004755f0). The dvar half: Sys_RegisterInfoDvars
    // (008d86b0) with the machine's sys_info, the configure.csv evaluation (Dvars.Recommended.cs: 0088b510 /
    // 0088b740 / 0088b850: exec configure.cfg and the matching rows' dvar values), and Sys_ArchiveInfo's
    // sys_configureGHz / sys_sysMB / sys_gpu / sys_configSum (the configure.csv checksum). restartSound is 0 here:
    // the tail's `snd_restart` (00598402) is not reached.
    // ---------------------------------------------------------------------------------------------------------------
    void Com_SetRecommended_Dvars() => Com_SetRecommended(0, restartSound: false);

    // t6mp 00598280: Com_SetRecommended(lc, restartSound): Sys_RegisterInfoDvars, configure.csv evaluation,
    // Sys_ArchiveInfo, and (when restartSound is set, e.g. Engine.ResetHardwareProfileSettings 0097d530) `snd_restart`.
    internal void Com_SetRecommended(int localClientNum, bool restartSound)
    {
        Sys_RegisterInfoDvars();
        int checksum = ConfigureChecksum();
        Com_SetRecommended_Configure_desc(localClientNum, ConfigureCsv!.Invoke()!);
        Sys_RegisterInfoDvars();   // Sys_ArchiveInfo (004755f0) re-registers them first
        Dvar_SetFloatFromSource(Dvar_FindVar("sys_configureGHz"u8), (float)Hardware.ConfigureGHz, DvarSetSource.Internal);
        Dvar_SetIntFromSource(Dvar_FindVar("sys_sysMB"u8), Hardware.SysMB, DvarSetSource.Internal);
        Dvar_SetStringFromSource(Dvar_FindVar("sys_gpu"u8), Encoding.Latin1.GetBytes(Hardware.GpuDescription));
        Dvar_SetIntFromSource(Dvar_FindVar("sys_configSum"u8), checksum, DvarSetSource.Internal);
        if (restartSound)
            BootHost.Cbuf_AddText(localClientNum, "snd_restart\n"u8);
    }

    /// <summary>The configure.csv checksum (inlined at t6mp 0088b168 / 005982e7): sum = sum * 31337 + (signed char)byte,
    /// then (sum &amp; 0x0fffffff) + 1. Set by the host (the RawFile's bytes); 0 until then.</summary>
    public Func<byte[]?>? ConfigureCsv;

    int ConfigureChecksum()
    {
        byte[] file = ConfigureCsv?.Invoke() ?? throw new HksTrapException(0x0088b168, "configure.csv: the RawFile is not loaded (EXE_ERR_NOT_FOUND)");
        uint sum = 0;
        foreach (byte b in file)
            sum = unchecked(sum * 0x7a69u + (uint)(sbyte)b);
        return (int)(sum & 0x0fffffffu) + 1;
    }

    // t6mp 008d86b0: Sys_RegisterInfoDvars: the archived configuration values (flags 0x11) and the measured ones (0x40),
    // FLOAT domains [-FLT_MAX, FLT_MAX], INT domains [INT_MIN, INT_MAX], empty descriptions.
    void Sys_RegisterInfoDvars()
    {
        Dvar_RegisterFloat("sys_configureGHz"u8, 0.0f, -float.MaxValue, float.MaxValue, 0x11, "");
        Dvar_RegisterInt("sys_sysMB"u8, 0, int.MinValue, int.MaxValue, 0x11, "");
        Dvar_RegisterString("sys_gpu"u8, ""u8, 0x11, "");
        Dvar_RegisterInt("sys_configSum"u8, 0, int.MinValue, int.MaxValue, 0x11, "");
        Dvar_RegisterFloat("sys_cpuGHz"u8, (float)Hardware.CpuGHz, -float.MaxValue, float.MaxValue, 0x40, "");
        Dvar_RegisterString("sys_cpuName"u8, Encoding.Latin1.GetBytes(Hardware.CpuName), 0x40, "");
    }

    // t6mp 00420230: Sys_CheckHardwareChanged (the com_recommendedSet arm taken when configure.csv is unchanged).
    void Sys_CheckHardwareChanged_Dvars()
    {
        Sys_RegisterInfoDvars();
        if (Dvar_GetString(Dvar_FindVar("sys_cpuName"u8)).SequenceEqual(Encoding.Latin1.GetBytes(Hardware.CpuName)) &&
            Dvar_GetString(Dvar_FindVar("sys_gpu"u8)).SequenceEqual(Encoding.Latin1.GetBytes(Hardware.GpuDescription)))
            return;
        Sys_RegisterInfoDvars();
        Dvar_SetFloatFromSource(Dvar_FindVar("sys_configureGHz"u8), (float)Hardware.ConfigureGHz, DvarSetSource.Internal);
        Dvar_SetIntFromSource(Dvar_FindVar("sys_sysMB"u8), Hardware.SysMB, DvarSetSource.Internal);
        Dvar_SetStringFromSource(Dvar_FindVar("sys_gpu"u8), Encoding.Latin1.GetBytes(Hardware.GpuDescription));
        Dvar_SetIntFromSource(Dvar_FindVar("sys_configSum"u8), 0, DvarSetSource.Internal);
    }

    // ===============================================================================================================
    // The renderer's window and device (R_Init 007369e0 on the Backend thread, while CL_InitRenderer 0048b220 waits)
    // ===============================================================================================================

    /// <summary>vidConfig.isHiDef / isWideScreen (t6mp 035ca340 / 035ca33c), written by R_StoreWindowSettings.</summary>
    bool vidIsHiDef_, vidIsWideScreen_;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007366c0: R_BringUpGameWindow's dvar effects (r_init_pc: win_main_pc/source.cpp, r_device.cpp,
    // r_init.cpp, r_image_init.cpp): R_EnumAdaptersAndModes (00734f90: r_mode, r_mode1..n, r_monitorCount), the game
    // window (its WM_CREATE re-registers r_autopriority), R_InitGfxDevice (00735b20: R_CreateDevice's r_shaderWarming,
    // r_resolution, r_fontResolution, R_StoreWindowSettings' r_aspectRatioWindow / wideScreen, r_brightness). The
    // window is the host's (IT6HardwareFacts.Window*): retail creates it from r_mode; the host's stands for it.
    // ---------------------------------------------------------------------------------------------------------------
    void R_BringUpGameWindow_Dvars()
    {
        R_EnumAdaptersAndModes();
        // Commit latched video dvars loaded from players/hardware_*.chp (as R_InitGfxDevice does when creating the device).
        Dvar_MakeLatchedValueCurrent(Dvar_FindVar("r_mode"u8));
        Dvar_MakeLatchedValueCurrent(Dvar_FindVar("r_fullscreen"u8));
        Dvar_MakeLatchedValueCurrent(Dvar_FindVar("r_aaSamples"u8));
        Dvar_MakeLatchedValueCurrent(Dvar_FindVar("r_monitor"u8));
        Dvar_MakeLatchedValueCurrent(Dvar_FindVar("r_texFilterQuality"u8));
        // Win_CreateGameWindow -> WM_CREATE (t6mp 006df58f): r_autopriority BOOL false, flags 1.
        Dvar_RegisterBool("r_autopriority"u8, false, 0x1, "");
        // R_InitGfxDevice -> R_CreateDevice (007356e0): r_shaderWarming = (vendor == AMD 0x1002).
        Dvar_RegisterBool("r_shaderWarming"u8, Hardware.GpuVendorId == 0x1002, 0x0, "");
        Dvar_SetIntFromSource(Dvar_FindVar("r_resolution"u8), Hardware.WindowHeight, DvarSetSource.Internal);
        Dvar_SetIntFromSource(r_fontResolution, 720, DvarSetSource.Internal);
        R_StoreWindowSettings();
        // rg.gamma is .bss (0) until the first time: 00735c1b sets r_brightness 0.9 (00c134ac) when rg.gamma != 0.9.
        Dvar_SetFloatFromSource(Dvar_FindVar("r_brightness"u8), 0.9f, DvarSetSource.Internal);
    }

    // t6mp 00734f90: R_EnumAdaptersAndModes, the dvar half (r_device.cpp 438-509).
    void R_EnumAdaptersAndModes()
    {
        var outputs = Hardware.AdapterOutputs;
        if (outputs == null)
            return;   // CreateDXGIFactory1 failed: return at once
        int monitorCount = Math.Min(outputs.Count, 8);
        var union = new List<(int W, int H)>();
        for (int monitor = 0; monitor < monitorCount; ++monitor)
        {
            foreach (var mode in SortedModes(outputs[monitor]))
                AddUniqueResolution(union, (int)mode.Width, (int)mode.Height);
        }
        if (union.Count == 0)
            throw new HksTrapException(0x0048e4e0, "R_EnumAdaptersAndModes: no valid resolutions of 800 x 600 or above (R_FatalInitError)");
        byte[][] names = ResolutionNames(union, out int bestIndex);
        var existing = Dvar_FindVar("r_mode"u8);
        Dvar_RegisterEnum("r_mode"u8, names, bestIndex, 0x21, "");
        if (existing == null)
            R_SetDefaultResolutionMode(names);
        for (int monitor = 0; monitor < monitorCount; ++monitor)
        {
            var list = new List<(int W, int H)>();
            foreach (var mode in SortedModes(outputs[monitor]))   // sorted in place by the union pass
                AddUniqueResolution(list, (int)mode.Width, (int)mode.Height);
            if (list.Count == 0)
                throw new HksTrapException(0x0048e4e0, "R_EnumAdaptersAndModes: an output without a valid resolution (R_FatalInitError)");
            byte[][] monitorNames = ResolutionNames(list, out int monitorBest);
            Dvar_RegisterEnum(Encoding.ASCII.GetBytes($"r_mode{monitor + 1}"), monitorNames, monitorBest, 0x4000, "");
        }
        Dvar_SetIntFromSource(Dvar_FindVar("r_monitorCount"u8), monitorCount, DvarSetSource.Internal);
    }

    // The per-output mode list as retail keeps it (at most 0x200 modes), sorted by R_CompareDisplayModes (00734f70:
    // Width, then Height, then RefreshRate.Numerator, each a wrapping subtraction) with the CRT qsort.
    static List<T6DisplayMode> SortedModes(IReadOnlyList<T6DisplayMode> modes)
    {
        var list = modes.Take(0x200).ToList();
        list.Sort((a, b) =>
        {
            int d = unchecked((int)(a.Width - b.Width));
            if (d != 0)
                return d;
            d = unchecked((int)(a.Height - b.Height));
            return d != 0 ? d : unchecked((int)(a.RefreshNumerator - b.RefreshNumerator));
        });
        return list;
    }

    // The unique-resolution add retail inlines twice: a size already listed is skipped, then the 800x600 floor.
    static void AddUniqueResolution(List<(int W, int H)> list, int width, int height)
    {
        foreach (var r in list)
        {
            if (r.W == width && r.H == height)
                return;
        }
        if (width >= 800 && height >= 600)
            list.Add((width, height));
    }

    // "%ix%i" per entry; the default index: an entry replaces the best when the PREVIOUS best is below 640x480 (a
    // retail quirk, r_device.cpp 461-467).
    static byte[][] ResolutionNames(List<(int W, int H)> list, out int bestIndex)
    {
        var names = new byte[list.Count][];
        bestIndex = 0;
        int bestSlot = 0;
        for (int i = 0; i < list.Count; ++i)
        {
            names[i] = Encoding.ASCII.GetBytes($"{list[i].W}x{list[i].H}");
            if (list[bestSlot].W < 640 || list[bestSlot].H < 480)
            {
                bestIndex = i;
                bestSlot = i;
            }
        }
        return names;
    }

    // t6mp 00734e30: R_SetDefaultResolutionMode(fromExternalSource): r_defaultMode's text if it names a mode, else the desktop size.
    void R_SetDefaultResolutionMode(byte[][] names, bool fromExternalSource = false)
    {
        if (SetModeByName(names, Dvar_GetString(Dvar_FindVar("r_defaultMode"u8)), fromExternalSource))
            return;
        SetModeByName(names, Encoding.ASCII.GetBytes($"{Hardware.DesktopWidth}x{Hardware.DesktopHeight}"), fromExternalSource);
    }

    internal void R_SetDefaultResolutionMode(bool fromExternalSource)
    {
        var modeDvar = Dvar_FindVar("r_mode"u8);
        if (modeDvar?.Domain.EnumStrings is { Length: > 0 } names)
            R_SetDefaultResolutionMode(names, fromExternalSource);
    }

    bool SetModeByName(byte[][] names, ReadOnlySpan<byte> name, bool fromExternalSource)
    {
        for (int i = 0; i < names.Length; ++i)
        {
            if (name.SequenceEqual(names[i]))
            {
                Dvar_SetIntFromSource(Dvar_FindVar("r_mode"u8), i, fromExternalSource ? DvarSetSource.External : DvarSetSource.Internal);
                return true;
            }
        }
        return false;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00734520: R_StoreWindowSettings' dvar half (r_image_init.cpp 403-490): the window aspect from r_aspectRatio
    // (0 auto: h * 16 / w rounded, 10 -> 16:10, above -> 4:3, below -> 16:9; 1 4:3; 2 16:10; 3 16:9), isHiDef
    // (w * h >= 0x75300), isWideScreen (aspect != 4:3), r_aspectRatioWindow and wideScreen.
    // ---------------------------------------------------------------------------------------------------------------
    void R_StoreWindowSettings() =>
        RefreshWindowSettings(Hardware.WindowWidth, Hardware.WindowHeight, Hardware.WindowFullscreen);

    internal void RefreshWindowSettings(int windowWidth, int windowHeight, bool windowFullscreen)
    {
        const float aspect4x3 = 4.0f / 3.0f;     // 00c115f8
        const float aspect16x10 = 1.6f;          // 00c5cddc
        const float aspect16x9 = 16.0f / 9.0f;   // 00d33ac4
        uint width = (uint)Math.Max(1, windowWidth);
        uint height = (uint)Math.Max(1, windowHeight);
        float aspect;
        switch (Dvar_GetInt(Dvar_FindVar("r_aspectRatio"u8)))
        {
            case 0:
            {
                // Fullscreen uses the desktop native aspect when available (dx.adapterNativeWidth/Height).
                uint aspectW = windowFullscreen && Hardware.DesktopWidth > 0 ? (uint)Hardware.DesktopWidth : width;
                uint aspectH = windowFullscreen && Hardware.DesktopHeight > 0 ? (uint)Hardware.DesktopHeight : height;
                float ratio = (float)aspectH * 16.0f / (float)aspectW;
                int rounded = (int)Math.Round((double)ratio + 9.313225746154785e-10, MidpointRounding.ToEven);
                aspect = rounded == 10 ? aspect16x10 : rounded > 10 ? aspect4x3 : aspect16x9;
                break;
            }
            case 1:
                aspect = aspect4x3;
                break;
            case 2:
                aspect = aspect16x10;
                break;
            case 3:
                aspect = aspect16x9;
                break;
            default:
                throw new HksTrapException(0x00734748, "R_StoreWindowSettings: r_aspectRatio outside the jump table keeps the previous aspect");
        }
        vidIsHiDef_ = width * height >= 0x75300;
        vidIsWideScreen_ = aspect != aspect4x3;
        if (Dvar_FindVar("r_resolution"u8) is { } res)
            Dvar_SetIntFromSource(res, (int)height, DvarSetSource.Internal);
        if (Dvar_FindVar("r_aspectRatioWindow"u8) is { } aspectDvar)
            Dvar_SetFloatFromSource(aspectDvar, aspect, DvarSetSource.Internal);
        if (Dvar_FindVar("wideScreen"u8) is { } wideDvar)
            Dvar_SetBoolFromSource(wideDvar, aspect != aspect4x3, DvarSetSource.Internal);
        if (Dvar_FindVar("hiDef"u8) is { } hiDefDvar)
            Dvar_SetBoolFromSource(hiDefDvar, vidIsHiDef_, DvarSetSource.Internal);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Com_Init 0088d967..0088d9cb (after CL_InitRenderer and Expression_Init): hiDef = vidConfig.isHiDef (00734760),
    // "exec default_720p.cfg" or "exec default_480p.cfg" for the primary local client (006b40f0: LOCAL_CLIENT_0 by then;
    // PC keeps one command buffer), wideScreen =
    // vidConfig.isWideScreen (00734770).
    // ---------------------------------------------------------------------------------------------------------------
    void Com_Init_DisplayDvars()
    {
        Dvar_SetBoolFromSource(Dvar_FindVar("hiDef"u8), vidIsHiDef_, DvarSetSource.Internal);
        BootHost.Cbuf_AddText(0, vidIsHiDef_ ? "exec default_720p.cfg\n"u8 : "exec default_480p.cfg\n"u8);
        Dvar_SetBoolFromSource(Dvar_FindVar("wideScreen"u8), vidIsWideScreen_, DvarSetSource.Internal);
    }

    // ===============================================================================================================
    // Sound (SND_InitAfterGlobals 004fed70 -> SD_Init 006e9a80 -> SD_OutputInit -> SD_XAudio2InitPC 00914c70)
    // ===============================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // SND_InitAfterGlobals' dvar effects: with sound (IT6HardwareFacts.SoundDevices): SD_Init's
    // Dvar_SetString(snd_speakerConfiguration, "5.1 No Center 3D"), then SD_XAudio2InitPC: sd_xa2_num_devices INT 0
    // [0, 16], SD_XAudio2EnumerateDevices (00914a50), sd_can_switch_device BOOL (count != 0), flags 0x40.
    // ---------------------------------------------------------------------------------------------------------------
    void SND_InitAfterGlobals_Dvars()
    {
        var devices = Hardware.SoundDevices;
        if (devices == null)
            return;
        Dvar_SetStringFromSource(Dvar_FindVar("snd_speakerConfiguration"u8), "5.1 No Center 3D"u8);
        var numDevices = Dvar_RegisterInt("sd_xa2_num_devices"u8, 0, 0, 16, 0x0, "");
        SD_XAudio2EnumerateDevices(numDevices, devices);
        int count = Dvar_GetInt(numDevices);
        Dvar_RegisterBool("sd_can_switch_device"u8, count != 0, 0x40, "");
    }

    // t6mp 00914a50: SD_XAudio2EnumerateDevices: nothing when devices were enumerated before; up to 16 devices, each
    // usable one counted into sd_xa2_num_devices with its UTF-8 display name and the GUID part of its DeviceID
    // (SD_XAudio2GetDeviceGUID 009148f0: from the first position CLSIDFromString accepts); the default one (Role ==
    // GlobalDefaultDevice) is the default of sd_xa2_device_guid (flags 1); sd_xa2_device_name follows it (flags 0).
    void SD_XAudio2EnumerateDevices(Dvar numDevices, IReadOnlyList<T6SoundDevice> devices)
    {
        if (Dvar_GetInt(numDevices) != 0)
            return;
        var names = new List<byte[]>();
        var guids = new List<byte[]>();
        int defaultIndex = 0;
        int deviceCount = Math.Min(devices.Count, 0x10);
        for (int i = 0; i < deviceCount; ++i)
        {
            var device = devices[i];
            if (!device.Usable)
                continue;
            int slot = Dvar_GetInt(numDevices);
            Dvar_SetIntFromSource(numDevices, slot + 1, DvarSetSource.Internal);
            names.Add(Utf8Truncated(device.DisplayName));
            guids.Add(Utf8Truncated(DeviceGuidText(device.DeviceId)));
            if (device.GlobalDefault)
                defaultIndex = slot;
        }
        Dvar_RegisterEnum("sd_xa2_device_guid"u8, [.. guids], defaultIndex, 0x1, "");
        int selected = Dvar_GetInt(Dvar_FindVar("sd_xa2_device_guid"u8));
        Dvar_RegisterEnum("sd_xa2_device_name"u8, [.. names], selected, 0x0, "");
    }

    // WideCharToMultiByte(CP_UTF8, ..., 0x100): at most 255 bytes and the terminator.
    static byte[] Utf8Truncated(string text)
    {
        byte[] b = Encoding.UTF8.GetBytes(text);
        return b.Length <= 0xff ? b : b[..0xff];
    }

    // SD_XAudio2GetDeviceGUID: CLSIDFromString is tried on each suffix of the DeviceID; the first suffix that is a
    // braced GUID ("{8-4-4-4-12}") is the text. None: an empty text.
    static string DeviceGuidText(string deviceId)
    {
        for (int i = 0; i < deviceId.Length; ++i)
        {
            string rest = deviceId[i..];
            if (rest.Length == 38 && Guid.TryParseExact(rest, "B", out _))
                return rest;
        }
        return "";
    }
}
