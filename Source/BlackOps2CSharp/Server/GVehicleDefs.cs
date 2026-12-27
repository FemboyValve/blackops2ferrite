using System.Buffers.Binary;
using T6.Content.Loader;
using T6.Content.LuiCod;
using VD = T6.Content.Loader.L.VehicleDef;
using VDS = T6.Content.Loader.L.VehicleDriveBySound;
using VE = T6.Content.Loader.L.VehicleEngine;
using VES = T6.Content.Loader.L.VehicleEngineSound;

namespace T6.Game;

// ============================================================================
// The bgame vehicle definition registry (Docs/T6VehicleDefs.md): bg_vehicleDefs[] (t6mp 0326abe8) and bg_numVehicleDefs
// (0326abe0), VEH_GetDefFromName (t6mp 00491af0, server 00603e90) with its registering half (G_LoadVehicle 00862950),
// VehicleDef_PostLoadFixUp (t6mp 00503650, server 00862600) and SND_HashName (t6mp 00654b90). The registry is the
// bgame's: the game and the cgame (CG_VehicleDefs_Register, cg_vehicle.cpp) share it in t6mp; the game-side seams
// (level.initializing, G_GetWeaponForName, the configstring table) are the host interface below.
//
// A VehicleDef is the zone asset (type 0x32, loaded by Load_VehicleDef, DbLoad.Part04.cs); the fix-up and the weapon
// indices are written into the zone struct, as in retail, so every reader (this registry, the cgame's, the vehicle
// physics) sees them.
// ============================================================================

/// <summary>What the vehicle def registry needs from the game that hosts it (the server game; the cgame has its own).</summary>
internal interface IT6VehicleDefsHost
{
    /// <summary>level.initializing (t6mp 02366bc0): defs may only be registered while the level and gametype scripts load.</summary>
    bool LevelInitializing { get; }

    /// <summary>
    /// BG_GetWeaponForFullName(name, G_GetWeaponForName_Internal) (t6mp 006f80f0): the weapon (its low byte is the weapon
    /// index) a def's weapon name resolves to, registering it while the level initializes; a NULL name is weapon 0.
    /// </summary>
    uint G_GetWeaponForFullName(string? name);

    /// <summary>SV_SetConfigstring (t6mp 00705200).</summary>
    void SV_SetConfigstring(int index, string name);

    /// <summary>A path the port has not transcribed (a loud trap naming the t6mp address).</summary>
    Exception Trap(uint t6mpAddress, string what);

    /// <summary>Com_Error(ERR_DROP, text) (t6mp 004ecfd0).</summary>
    Exception ComError(string text);
}

/// <summary>SND_HashName (t6mp 00654b90): the alias hash a sound name is looked up by.</summary>
internal static class T6SndHash
{
    /// <summary>The djb-style seed of the hash (t6mp 00654bb2).</summary>
    public const uint Seed = 0x1505;

    /// <summary>The multiplier of the hash (t6mp 00654bca, imul edi, edi, 0x1003f).</summary>
    public const uint Multiplier = 0x1003f;

    /// <summary>
    /// NULL or "" is 0; else h = 0x1505, h = h * 0x1003f + tolower((signed char) c) for every character (the "C" locale
    /// folds ASCII only, tolower 00a73d5d); a hash of 0 is 1.
    /// </summary>
    public static uint SND_HashName(ReadOnlySpan<byte> name)
    {
        if (name.IsEmpty)
            return 0;
        uint hash = Seed;
        foreach (byte b in name)
        {
            int c = (sbyte)b;
            if (c is >= 'A' and <= 'Z')
                c += 0x20;
            hash = unchecked(hash * Multiplier + (uint)c);
        }
        return hash == 0 ? 1 : hash;
    }
}

internal sealed class T6VehicleDefs(XAssetDatabase database, IT6VehicleDefsHost host)
{
    /// <summary>bg_vehicleDefs holds 32 defs: the loop bound of the cgame's registration (cg_vehicle.cpp, 0x1f) and the
    /// configstring range 0xa82..0xaa1 (the destructible defs follow at 0xaa2).</summary>
    public const int MaxVehicleDefs = 32;

    /// <summary>The first vehicle configstring (t6mp 00491ba5, add edx, 0xa82).</summary>
    public const int ConfigstringBase = 0xa82;

    /// <summary>The name VEH_GetDefFromName falls back to (t6mp 00c505d0).</summary>
    public const string DefaultVehicleName = "defaultvehicle_mp";

    /// <summary>The weapons a def names that the registry resolves (gunnerWeapon[4]; the indices land in gunnerWeaponIndex[4]).</summary>
    public const int GunnerWeaponCount = 4;

    readonly uint[] defs_ = new uint[MaxVehicleDefs];
    int count_;

    XMemory Z => database.Memory;

    /// <summary>bg_numVehicleDefs.</summary>
    public int Count => count_;

    /// <summary>bg_vehicleDefs[index] (t6mp 0044f950): the def's zone address.</summary>
    public uint Def(int index) => (uint)index < (uint)count_ ? defs_[index] : throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>bg_numVehicleDefs = 0 (t6mp 005949c0, G_InitGame on a fresh start): the table is not cleared, only its count.</summary>
    public void Reset() => count_ = 0;

    string DefName(uint def) => Z.CString(Z.U32(def + VD.name));

    int FindRegistered(string name)
    {
        for (int i = 0; i < count_; ++i)
        {
            if (string.Equals(name, DefName(defs_[i]), StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    // ===== t6mp 00491af0: VEH_GetDefFromName(name) (server 00603e90) =====
    // NULL or "" is -1. An already registered def of that name (I_strnicmp, no length limit) is its index. While the
    // level initializes the def is registered (G_LoadVehicle). Otherwise (t6mp has no "Trying to load vehicle %s inside
    // the game" error the server prints) the fallback def "defaultvehicle_mp" is looked up among the registered ones and
    // registered when none is (only while initializing: G_LoadVehicle returns -1 outside); no default is Com_Error
    // ERR_DROP "Cannot find vehicle info for 'defaultvehicle'. ..." (00c344a8).
    public int VEH_GetDefFromName(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return -1;
        int found = FindRegistered(name);
        if (found >= 0)
            return found;
        if (host.LevelInitializing)
            return Register(name);
        found = FindRegistered(DefaultVehicleName);
        if (found >= 0)
            return found;
        int index = G_LoadVehicle(DefaultVehicleName);
        if (index >= 0)
            return index;
        throw host.ComError("\u0015Cannot find vehicle info for 'defaultvehicle'. This is a default vehicle info that you should have.\n");
    }

    // ===== t6mp 00862950: G_LoadVehicle(name) (server: the inlined half of VEH_GetDefFromName) =====
    // -1 unless the level initializes; else the registration below.
    int G_LoadVehicle(string name) => host.LevelInitializing ? Register(name) : -1;

    // The registration: VehicleDef_Register_FastFile (005b7000 -> DB_FindXAssetHeader(VehicleDef, name, 1, -1), 0094d640;
    // a missing name creates a default stub) stored in bg_vehicleDefs[bg_numVehicleDefs], VehicleDef_PostLoadFixUp, the
    // weapon indices (gunnerWeaponIndex[i] = low byte of BG_GetWeaponForFullName(gunnerWeapon[i])), the configstring
    // 0xa82 + n set to the requested name and bg_numVehicleDefs incremented. The table has 32 entries and retail does
    // not check: a 33rd def would overrun the table into the next global, a loud trap here.
    int Register(string name)
    {
        int index = count_;
        if (index >= MaxVehicleDefs)
            throw host.Trap(0x00862966, $"bg_vehicleDefs overflow registering '{name}': the table has {MaxVehicleDefs} entries and retail does not check");
        uint def = database.FindXAssetHeader(XAssetType.VehicleDef, name);
        defs_[index] = def;
        VehicleDef_PostLoadFixUp(Z, def, LoadGraph);
        for (int i = 0; i < GunnerWeaponCount; ++i)
        {
            uint weaponName = Z.U32(def + VD.gunnerWeapon + (uint)i * 4);
            uint weapon = host.G_GetWeaponForFullName(weaponName == 0 ? null : Z.CString(weaponName));
            WriteU16(Z, def + VD.gunnerWeaponIndex + (uint)i * 2, (ushort)(weapon & 0xff));
        }
        host.SV_SetConfigstring(ConfigstringBase + index, name);
        count_ = index + 1;
        return index;
    }

    // GraphFloat_Load (t6mp 006520f0): the 8-entry graph table, each graph the "vehicle/<name>" graph file parsed from its
    // rawfile (0088a2f0 + GraphFloat_ParseBuffer 0088f260). None of this install's ten vehicle defs names a steer or
    // accel graph (the fix-up never reaches this), so the loader is a loud trap rather than a guess.
    uint LoadGraph(string path) =>
        throw host.Trap(0x006520f0, $"GraphFloat_Load(\"{path}\"): vehicle graph files are not ported (no VehicleDef of this install names one)");

    // ===== t6mp 00503650: VehicleDef_PostLoadFixUp(def) (server 00862600) =====
    // sndNames[i] (2) -> sndIndices[i] = SND_HashName (0 for NULL / ""); the nine button names -> their keynums
    // (Key_StringToKeynum 004b7510: NULL / "" is -1); the steer and accel graph names, when non-empty, ->
    // GraphFloat_Load("vehicle/<name>"); driveBySounds[40].name -> .alias and engine.onload[5] / offload[5] .name ->
    // .alias, all SND_HashName. (t6mp orders the keys gas, reverseBrake, handBrake, attack, attackSecondary, moveUp,
    // moveDown, switchSeat, boost: the writes are independent.)
    public static void VehicleDef_PostLoadFixUp(XMemory z, uint def, Func<string, uint> graphFloatLoad)
    {
        for (uint i = 0; i < 2; ++i)
            z.W32(def + VD.sndIndices + i * 4, Hash(z, z.U32(def + VD.sndNames + i * 4)));

        SetKey(z, def, VD.gasButtonName, VD.gasButton);
        SetKey(z, def, VD.reverseBrakeButtonName, VD.reverseBrakeButton);
        SetKey(z, def, VD.handBrakeButtonName, VD.handBrakeButton);
        SetKey(z, def, VD.attackButtonName, VD.attackButton);
        SetKey(z, def, VD.attackSecondaryButtonName, VD.attackSecondaryButton);
        SetKey(z, def, VD.moveUpButtonName, VD.moveUpButton);
        SetKey(z, def, VD.moveDownButtonName, VD.moveDownButton);
        SetKey(z, def, VD.switchSeatButtonName, VD.switchSeatButton);
        SetKey(z, def, VD.boostButtonName, VD.boostButton);

        SetGraph(z, def, VD.steerGraphName, VD.steerGraph, graphFloatLoad);
        SetGraph(z, def, VD.accelGraphName, VD.accelGraph, graphFloatLoad);

        for (uint i = 0; i < DriveBySoundCount; ++i)
        {
            uint sound = def + VD.driveBySounds + i * VDS.Size;
            z.W32(sound + VDS.alias, Hash(z, z.U32(sound + VDS.name)));
        }
        for (uint i = 0; i < EngineSoundCount; ++i)
        {
            uint onload = def + VD.engine + VE.onload + i * VES.Size;
            z.W32(onload + VES.alias, Hash(z, z.U32(onload + VES.name)));
            uint offload = def + VD.engine + VE.offload + i * VES.Size;
            z.W32(offload + VES.alias, Hash(z, z.U32(offload + VES.name)));
        }
    }

    /// <summary>VehicleDef.driveBySounds[40] (t6mp 005037a7: ebp = 0x28).</summary>
    public const int DriveBySoundCount = 40;

    /// <summary>VehicleEngine.onload[5] and offload[5] (t6mp 005037d7: the loop runs 5 times).</summary>
    public const int EngineSoundCount = 5;

    static uint Hash(XMemory z, uint namePointer) =>
        namePointer == 0 ? 0 : T6SndHash.SND_HashName(CStringBytes(z, namePointer));

    static void SetKey(XMemory z, uint def, int nameField, int keyField)
    {
        uint name = z.U32(def + (uint)nameField);
        int key = name == 0 ? -1 : LuiCodKeys.Key_StringToKeynum(CStringBytes(z, name));
        z.W32(def + (uint)keyField, (uint)key);
    }

    static void SetGraph(XMemory z, uint def, int nameField, int graphField, Func<string, uint> graphFloatLoad)
    {
        uint name = z.U32(def + (uint)nameField);
        if (name == 0 || z.U8(name) == 0)
            return;
        z.W32(def + (uint)graphField, graphFloatLoad($"vehicle/{z.CString(name)}"));
    }

    static ReadOnlySpan<byte> CStringBytes(XMemory z, uint pointer)
    {
        var tail = z.Tail(pointer);
        int n = tail.IndexOf((byte)0);
        return n < 0 ? throw new ZoneMemoryException("unterminated zone string") : tail[..n];
    }

    static void WriteU16(XMemory z, uint address, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(z.Span(address, 2), value);
}
