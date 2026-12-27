using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.LuiCod.LuiCodDdl;

namespace T6.Content.LuiCod;

// ============================================================================
// The PC hardware profile (t6mp; not in the dedicated server): a 0x1000-byte DDL buffer laid out by
// ddl/profile_hardware.ddl, whose leaf members are named after the dvars they persist (graphics, sound, input
// options). Com_Init loads it (004de8d0 = init 008d8010 + load 008d8240 from players/hardware_mp.chp; a missing file
// takes the dvars' reset values) and applies a loaded file to the dvars (00441d50); the options menus read and write
// it through Engine.GetHardwareProfileValueAsString / SetHardwareProfileValue / SyncHardwareProfileWithDvars /
// ApplyHardwareProfileSettings / SaveHardwareProfile. Transcribed from the decrypted t6mp image.
//
// Globals (t6mp .bss): the buffer 02b68920 (0x1002 bytes cleared by init), loaded 02b69920, dirty 02b69921, the
// definition 02b69924, the root state 02b69928, the buffer size 02b6993c.
//
// The players directory is the engine's file system (FS_FOpenFileRead 005b7f20 / FS_FOpenFileWriteToDir 00451910);
// the host provides it (LuiCodEngine.PlayersFiles; the default is an empty in-memory directory). A loaded file is
// validated with DDL_ValidateBuffer (005a24a0, LuiCodDdl.cs). The file-system
// stream throttling around the read (00712050 / 00712070 / 007120c0: the load-thread pause counters) has nothing to
// pause in the port.
// ============================================================================

/// <summary>The engine's players directory (fs_homepath/players): read / write a whole file by name.</summary>
internal interface ILuiCodPlayersFiles
{
    /// <summary>The file's bytes, or null when it does not exist (FS_FOpenFileRead returns -1).</summary>
    byte[]? Read(string name);

    void Write(string name, byte[] data);
}

/// <summary>A players directory kept in memory (empty at start: no profile file exists).</summary>
internal sealed class LuiCodMemoryPlayersFiles : ILuiCodPlayersFiles
{
    public readonly Dictionary<string, byte[]> Files = new(StringComparer.OrdinalIgnoreCase);
    public byte[]? Read(string name) => Files.TryGetValue(name, out var data) ? (byte[])data.Clone() : null;
    public void Write(string name, byte[] data) => Files[name] = (byte[])data.Clone();
}

/// <summary>A players directory persisted on disk (atomic temp-file replace; missing files return null).</summary>
internal sealed class LuiCodDiskPlayersFiles : ILuiCodPlayersFiles
{
    readonly string directory_;
    readonly object gate_ = new();

    public LuiCodDiskPlayersFiles(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        directory_ = Path.GetFullPath(directory);
    }

    public string DirectoryPath => directory_;

    string ResolvePath(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string safeName = Path.GetFileName(name);
        if (string.IsNullOrEmpty(safeName) || safeName != name || safeName is "." or "..")
            throw new ArgumentException($"Invalid players file name '{name}'.", nameof(name));
        return Path.Combine(directory_, safeName);
    }

    public byte[]? Read(string name)
    {
        string path = ResolvePath(name);
        lock (gate_)
        {
            try
            {
                return File.Exists(path) ? File.ReadAllBytes(path) : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    public void Write(string name, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        string path = ResolvePath(name);
        lock (gate_)
        {
            Directory.CreateDirectory(directory_);
            string temp = path + ".tmp";
            File.WriteAllBytes(temp, data);
            File.Move(temp, path, overwrite: true);
        }
    }
}

internal sealed partial class LuiCodEngine
{
    /// <summary>The players directory the hardware profile reads and writes (see <see cref="ILuiCodPlayersFiles"/>).</summary>
    public ILuiCodPlayersFiles PlayersFiles = new LuiCodMemoryPlayersFiles();

    /// <summary>The hardware profile state (t6mp 02b68920..02b6993c).</summary>
    public readonly LuiCodHardwareProfile HardwareProfile = new();

    /// <summary>Host hooks notified when hardware/video/audio settings are applied or restarted.</summary>
    public Action? OnHardwareSettingsApplied;
    public Action? OnVideoSettingsApplied;
    public Action? OnAudioSettingsApplied;
}

internal sealed class LuiCodHardwareProfile
{
    public readonly byte[] buffer = new byte[0x1002];   // 02b68920
    public bool loaded;                                 // 02b69920
    public bool dirty;                                  // 02b69921
    public uint ddl;                                    // 02b69924
    public LuiCodDdlState rootState;                    // 02b69928
    public int bufferSize;                              // 02b6993c

    const string HardwareDdl = "ddl/profile_hardware.ddl";
    string HardwareFile => LuiCodEngine.Current.ModeProfile.HardwareProfileFile;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008d8010: HardwareProfile_Init: memset(buffer, 0, 0x1002); ddl = DDL_LoadAsset(profile_hardware.ddl);
    // bufferSize = DDL_GetBufferSize(ddl); with a definition, the root state and DDL_ResetBuffer(buffer, 0x1000, ddl);
    // loaded = 1 either way.
    // ---------------------------------------------------------------------------------------------------------------
    public void HardwareProfile_Init()
    {
        Array.Clear(buffer);
        ddl = DDL_LoadAsset(HardwareDdl);
        bufferSize = DDL_GetBufferSize(ddl);
        if (ddl != 0)
        {
            DDL_GetRootState(ref rootState, ddl);
            DDL_ResetBuffer(buffer, 0x1000, ddl);
        }
        loaded = true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008d8240: HardwareProfile_Load: players/hardware_mp.chp. Missing: HardwareProfile_SetDefaults (008d8080),
    // false. Read (FS_Read 0x1000 bytes; a short read counts as failed): a failed read takes the defaults too; a full
    // one is validated (008d81c0: true when valid). Returns whether a valid file was loaded.
    // ---------------------------------------------------------------------------------------------------------------
    public bool HardwareProfile_Load()
    {
        byte[]? file = LuiCodEngine.Current.PlayersFiles.Read(HardwareFile);
        if (file == null)
        {
            HardwareProfile_SetDefaults();
            return false;
        }
        int n = Math.Min(file.Length, 0x1000);
        Array.Copy(file, buffer, n);
        if (n != 0x1000)
        {
            HardwareProfile_SetDefaults();
            return false;
        }
        return HardwareProfile_Validate();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008d81c0: HardwareProfile_Validate (buffer in ECX): DDL_ValidateBuffer(buffer, 0x1000, ddl,
    // "ddl/profile_hardware.ddl", NULL) (005a24a0). Valid: true. Invalid (the buffer is already reset by the
    // validation): with a definition, the root state again and DDL_ResetBuffer(buffer, 0x1000, ddl);
    // HardwareProfile_SetDefaults (008d8080); when that left the profile dirty, 008d7f80 saves it and dirty = 0; false.
    // ---------------------------------------------------------------------------------------------------------------
    bool HardwareProfile_Validate()
    {
        if (DDL_ValidateBuffer(buffer, 0x1000, ddl, "ddl/profile_hardware.ddl"u8, ""u8))
            return true;
        if (ddl != 0)
        {
            DDL_GetRootState(ref rootState, ddl);
            DDL_ResetBuffer(buffer, 0x1000, ddl);
        }
        HardwareProfile_SetDefaults();
        if (dirty)
        {
            LuiCodEngine.Current.PlayersFiles.Write(HardwareFile, buffer.AsSpan(0, 0x1000).ToArray());
            dirty = false;
        }
        return false;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008d8080: HardwareProfile_SetDefaults: for every leaf of the definition: the dvar of that name (none:
    // skipped) is reset (Dvar_SetVariant(dvar, reset, DVAR_SOURCE_EXTERNAL), 006ea280 -> 008c9130); its latched
    // value's text when one is pending (005958c0 / 00625740) else its displayable value (00553ea0); with the profile
    // loaded, written to the same-named root member by type (string / float (atof) / int (atoi)); a successful write
    // sets dirty.
    // ---------------------------------------------------------------------------------------------------------------
    void HardwareProfile_SetDefaults()
    {
        var it = new LuiCodDdlState();
        if (!DDL_IterateLeavesFirst(ref it, ddl))
            return;
        var dvars = Dvars.Current;
        do
        {
            ReadOnlySpan<byte> name = MemberName(it.member);
            var dvar = dvars.Dvar_FindVar(name);
            if (dvar != null)
            {
                dvars.Dvar_SetVariant(dvar, dvar.Reset, DvarSetSource.External);
                byte[] value = Dvars.Dvar_HasLatchedValue(dvar) ? Dvars.Dvar_ValueToString(dvar, dvar.Latched) : Dvars.Dvar_DisplayableValue(dvar);
                WriteMember(name, value);
            }
        } while (DDL_IterateLeavesNext(it, ref it));
    }

    // The by-type write shared by 008d8080 / 004d7800 / 006f8c20: with the profile loaded and the root member found
    // (DDL_MoveToName 004b3940): string -> DDL_SetString (0040c760); float -> DDL_SetFloat((float)atof) (0069e0c0);
    // int and every other type -> DDL_SetInt(atoi) (0043b230). A successful write sets dirty.
    void WriteMember(ReadOnlySpan<byte> name, ReadOnlySpan<byte> value)
    {
        if (!loaded)
            return;
        var st = new LuiCodDdlState();
        if (!DDL_MoveToName(rootState, name, ref st))
            return;
        bool ok = MemberType(st.member) switch
        {
            DDL_STRING_TYPE => DDL_SetString(ref st, value, buffer),
            DDL_FLOAT_TYPE => DDL_SetFloat(ref st, (float)HksCrt.strtod(value, out _), buffer),
            _ => DDL_SetInt(ref st, LuiCodSeam.atoi(LuiCStr.Copy(value)), buffer),
        };
        if (ok)
            dirty = true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004d7800: HardwareProfile_SyncWithDvars: for every leaf: Dvar_DisplayableValue(Dvar_FindVar(name))
    // (00553ea0: "" for no dvar), written like the defaults.
    // ---------------------------------------------------------------------------------------------------------------
    public void HardwareProfile_SyncWithDvars()
    {
        var it = new LuiCodDdlState();
        if (!DDL_IterateLeavesFirst(ref it, ddl))
            return;
        var dvars = Dvars.Current;
        do
        {
            ReadOnlySpan<byte> name = MemberName(it.member);
            var dvar = dvars.Dvar_FindVar(name);
            byte[] value = dvar == null ? [] : Dvars.Dvar_DisplayableValue(dvar);
            WriteMember(name, value);
        } while (DDL_IterateLeavesNext(it, ref it));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006f3ef0: HardwareProfile_GetValueAsString(name): not loaded or no such root member: NULL. String: the
    // DDL string; float: va("%f", (double)DDL_GetFloat); int: va("%i", DDL_GetInt); any other type:
    // va("%i", DDL_GetUInt).
    // ---------------------------------------------------------------------------------------------------------------
    public LuiCStr HardwareProfile_GetValueAsString(ReadOnlySpan<byte> name)
    {
        if (!loaded)
            return LuiCStr.Null;
        var st = new LuiCodDdlState();
        if (!DDL_MoveToName(rootState, name, ref st))
            return LuiCStr.Null;
        return MemberType(st.member) switch
        {
            DDL_STRING_TYPE => DDL_GetString(ref st, buffer),
            DDL_FLOAT_TYPE => LuiCodSeam.va("%f"u8, (double)DDL_GetFloat(ref st, buffer)),
            DDL_INT_TYPE => LuiCodSeam.va("%i"u8, DDL_GetInt(ref st, buffer)),
            _ => LuiCodSeam.va("%i"u8, (int)DDL_GetUInt(ref st, buffer)),
        };
    }

    // t6mp 006f8c20: HardwareProfile_SetValueFromString(name, value): the by-type write (a NULL value is read by
    // strlen / atof / atoi in retail: a loud trap here).
    public void HardwareProfile_SetValueFromString(ReadOnlySpan<byte> name, LuiCStr value)
    {
        if (!loaded)
            return;
        var st = new LuiCodDdlState();
        if (!DDL_MoveToName(rootState, name, ref st))
            return;
        if (value.IsNull)
            throw new HksTrapException(0x006f8c4f, "HardwareProfile_SetValueFromString: a NULL value (strlen / atoi of NULL in retail)");
        WriteMember(name, value.Bytes);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00441d50: HardwareProfile_ApplyToDvars: for every leaf: its value as text (as 006f3ef0, NULL when not loaded
    // or not found) passed to Dvar_SetCommand(name, text) (00462310).
    // ---------------------------------------------------------------------------------------------------------------
    public void HardwareProfile_ApplyToDvars()
    {
        var it = new LuiCodDdlState();
        if (!DDL_IterateLeavesFirst(ref it, ddl))
            return;
        var dvars = Dvars.Current;
        do
        {
            ReadOnlySpan<byte> name = MemberName(it.member);
            LuiCStr value = HardwareProfile_GetValueAsString(name);
            if (value.IsNull)
                throw new HksTrapException(0x00441e26, "HardwareProfile_ApplyToDvars: Dvar_SetCommand with a NULL value is not transcribed");
            dvars.Dvar_SetCommand(name, value.Bytes);
        } while (DDL_IterateLeavesNext(it, ref it));
    }

    /// <summary>The names of the definition's leaves in iteration order (the members Sync / Apply walk).</summary>
    public List<string> LeafNames()
    {
        var names = new List<string>();
        var it = new LuiCodDdlState();
        if (!DDL_IterateLeavesFirst(ref it, ddl))
            return names;
        do
            names.Add(System.Text.Encoding.Latin1.GetString(MemberName(it.member)));
        while (DDL_IterateLeavesNext(it, ref it));
        return names;
    }

    // t6mp 0043a780: HardwareProfile_SaveIfDirty: dirty -> 008d7f80 (players/hardware_mp.chp, the 0x1000 bytes through
    // FS_FOpenFileWriteToDir / FS_Write / FS_FCloseFile; nothing when the open fails), dirty = 0.
    public void HardwareProfile_SaveIfDirty()
    {
        if (!dirty)
            return;
        LuiCodEngine.Current.PlayersFiles.Write(HardwareFile, buffer.AsSpan(0, 0x1000).ToArray());
        dirty = false;
    }
}

internal static partial class LuiCodFunctions
{
    // Paired PC callbacks MP 0097eda0 / ZM 0097b8f0. The current language
    // comes from loc_language; SEH_GetLanguageName uses English for an unsigned
    // index above 15 (including negative indices), not an out-of-range read.
    [LuiCodFunction(0x0097eda0)]
    public static int LUI_CoD_LuaCall_GetLanguage(uint L)
    {
        int language = Dvars.Dvar_GetInt(Dvars.Current.loc_language);
        if ((uint)language > 15)
            language = 0;
        lui_t0_pushstring(L, LuiCStr.Copy(System.Text.Encoding.Latin1.GetBytes(Loader.T6Languages.Name(language))));
        return 1;
    }

    static LuiCodHardwareProfile HardwareProfile => LuiCodEngine.Current.HardwareProfile;

    // t6mp 009817b0: Engine.GetHardwareProfileValueAsString(name): 006f3ef0 of argument 1 (NULL when absent); nil for
    // NULL, else the string. Returns 1.
    [LuiCodFunction(0x009817b0)]
    public static int LUI_CoD_LuaCall_GetHardwareProfileValueAsString(uint L)
    {
        LuiCStr name = lui_t0_tostring(L, 1);
        if (name.IsNull)
            throw new HksTrapException(0x006f3f00, "HardwareProfile_GetValueAsString(NULL): the name is hashed through NULL in retail");
        lui_t0_pushstring(L, HardwareProfile.HardwareProfile_GetValueAsString(name.Bytes));
        return 1;
    }

    // t6mp 0097d4b0: Engine.SetHardwareProfileValue(name, value): 006f8c20 of arguments 1 and 2 (NULL when absent).
    // Returns 0.
    [LuiCodFunction(0x0097d4b0)]
    public static int LUI_CoD_LuaCall_SetHardwareProfileValue(uint L)
    {
        LuiCStr name = lui_t0_tostring(L, 1);
        LuiCStr value = lui_t0_tostring(L, 2);
        if (name.IsNull)
            throw new HksTrapException(0x006f8c30, "HardwareProfile_SetValueFromString(NULL, ...): the name is hashed through NULL in retail");
        HardwareProfile.HardwareProfile_SetValueFromString(name.Bytes, value);
        return 0;
    }

    // t6mp 0097d510: Engine.SaveHardwareProfile: 0043a780. Returns 0.
    [LuiCodFunction(0x0097d510)]
    public static int LUI_CoD_LuaCall_SaveHardwareProfile(uint L)
    {
        HardwareProfile.HardwareProfile_SaveIfDirty();
        return 0;
    }

    // t6mp 0097d520: Engine.ApplyHardwareProfileSettings: 00441d50. Returns 0.
    [LuiCodFunction(0x0097d520)]
    public static int LUI_CoD_LuaCall_ApplyHardwareProfileSettings(uint L)
    {
        HardwareProfile.HardwareProfile_ApplyToDvars();
        LuiCodEngine.Current.OnHardwareSettingsApplied?.Invoke();
        return 0;
    }

    // t6mp 0097d530: Engine.ResetHardwareProfileSettings(controller): Com_SetRecommended(lcn, 1) (00598280),
    // R_PickPicmip (0074eca0), R_SetDefaultResolutionMode(1) (00734e30), HardwareProfile_SyncWithDvars (004d7800). Returns 0.
    [LuiCodFunction(0x0097d530)]
    public static int LUI_CoD_LuaCall_ResetHardwareProfileSettings(uint L)
    {
        int controller = L_base(L) < L_top(L) ? lui_t0_tointeger(L, 1) : 0;
        int lcn = LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(controller);
        if (lcn < 0)
            lcn = 0;
        var dvars = Dvars.Current;
        dvars.Com_SetRecommended(lcn, restartSound: true);
        LuiCodCmdClient.R_PickPicmip();
        dvars.R_SetDefaultResolutionMode(fromExternalSource: true);
        HardwareProfile.HardwareProfile_SyncWithDvars();
        return 0;
    }

    // t6mp 0097d580: Engine.SyncHardwareProfileWithDvars: 004d7800. Returns 0.
    [LuiCodFunction(0x0097d580)]
    public static int LUI_CoD_LuaCall_SyncHardwareProfileWithDvars(uint L)
    {
        HardwareProfile.HardwareProfile_SyncWithDvars();
        return 0;
    }
}
