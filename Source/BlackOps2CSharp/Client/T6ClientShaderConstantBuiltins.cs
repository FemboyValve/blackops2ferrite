using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// The scriptable shader constants of a centity's pose (centity_t +0xe8 pose.constantSet, 0x78 bytes): value[7] vec4
// (+0x00), constantSource[7] (+0x70), used bits (+0x77). Retail keeps one per cg_entities slot (cg_entitiesArray
// [localClient] 01116708, stride 0x380; the array is never cleared when an entity leaves) and one on the predicted
// player entity (cg +0x4ab9c). Only the script method below writes them on this client; the renderer's copy into the
// scene entity (00735900..00735a8a, one vec4 + source per used bit) is not a game-side owner.
internal sealed class T6ClientShaderConstantSet
{
    internal const int Count = 7;
    internal readonly Vector4[] Value = new Vector4[Count];
    internal readonly byte[] ConstantSource = new byte[Count];
    internal byte Used;

    // ===== t6zm 00735a90: R_ScriptableConstantSet_MapSource(set, index, name) =====
    internal bool MapSource(int index, ReadOnlySpan<byte> name)
    {
        if ((uint)index > 6) return false;                                                       // 00735a95 (unsigned ja)
        if (!T6ScriptableConstantSources.FindByName(name, out byte source)) return false;        // 00735aa3 0073cdb0
        ConstantSource[index] = source;
        Used |= (byte)(1 << index);
        return true;
    }

    // ===== t6zm 00735bc0: R_ScriptableConstantSet_SetValue(set, index, value) =====
    internal bool SetValue(int index, Vector4 value)
    {
        if ((uint)index > 6 || (Used & (1 << index)) == 0) return false;
        Value[index] = value;
        return true;
    }

    // ===== R_AllocShaderConstantSet: returns existing slot for name's source, else allocates the first free slot 0..6 =====
    internal int Alloc(ReadOnlySpan<byte> name)
    {
        if (!T6ScriptableConstantSources.FindByName(name, out byte source)) return -1;
        for (int i = 0; i < Count; ++i)
            if ((Used & (1 << i)) != 0 && ConstantSource[i] == source) return i;
        for (int i = 0; i < Count; ++i)
            if ((Used & (1 << i)) == 0)
            {
                ConstantSource[i] = source;
                Used |= (byte)(1 << i);
                return i;
            }
        return -1;
    }
}

// The scriptable constant sources (t6zm 0103a478, 23 records of { byte source, name, hash }): each name is resolved
// once (0073cd00) from the code-constant name table 00d1d908 (20-byte records, name +0, code +4; the first record
// carrying the source byte), and hashed with 0073cdb0's hash.
internal static class T6ScriptableConstantSources
{
    static readonly (byte Source, string Name)[] Table =
    [
        (0x6a, "_characterCharredAmount"), (0xa4, "_characterDissolveColor"),
        (0xa9, "scriptVector0"), (0xaa, "scriptVector1"), (0xab, "scriptVector2"), (0xac, "scriptVector3"),
        (0xad, "scriptVector4"), (0xae, "scriptVector5"), (0xaf, "scriptVector6"), (0xb0, "scriptVector7"),
        (0x97, "heroLightingR"), (0x98, "heroLightingG"), (0x99, "heroLightingB"),
        (0xb3, "weaponParam0"), (0xb4, "weaponParam1"), (0xb5, "weaponParam2"), (0xb6, "weaponParam3"),
        (0xb7, "weaponParam4"), (0xb8, "weaponParam5"), (0xb9, "weaponParam6"), (0xba, "weaponParam7"),
        (0xbb, "weaponParam8"), (0xbc, "weaponParam9"),
    ];
    static readonly uint[] Hashes = Array.ConvertAll(Table, entry => Hash(entry.Name));

    // 0073cdb0 / 0073cd3a: h = (h * 33) ^ (sign-extended char | 0x20), over the bytes up to the NUL.
    static uint Hash(string name) => Hash(System.Text.Encoding.Latin1.GetBytes(name));

    internal static uint Hash(ReadOnlySpan<byte> name)
    {
        uint hash = 0;
        foreach (byte c in name)
        {
            if (c == 0) break;
            hash = unchecked((uint)((sbyte)c | 0x20) ^ (hash * 33));
        }
        return hash;
    }

    // ===== t6zm 0073cd60: the first record (table order) whose hash matches =====
    internal static bool FindByName(ReadOnlySpan<byte> name, out byte source)
    {
        uint hash = Hash(name);
        for (int i = 0; i < Table.Length; ++i)
            if (Hashes[i] == hash) { source = Table[i].Source; return true; }
        source = 0;
        return false;
    }
}

internal sealed partial class T6ClientScriptWorld
{
    readonly Dictionary<int, T6ClientShaderConstantSet> centityConstantSets = [];
    T6ClientShaderConstantSet? predictedPlayerConstantSet;

    /// <summary>cg_entities[entnum].pose.constantSet of local client 0 (persistent per slot).</summary>
    internal T6ClientShaderConstantSet CentityConstantSet(int entnum)
    {
        if (!centityConstantSets.TryGetValue(entnum, out var set))
            centityConstantSets[entnum] = set = new();
        return set;
    }

    /// <summary>cg.predictedPlayerEntity.pose.constantSet (cg +0x4ab9c).</summary>
    internal T6ClientShaderConstantSet PredictedPlayerConstantSet => predictedPlayerConstantSet ??= new();

    // The publication side (T6ClientShaderConstantPublication) reads without creating a set.
    internal T6ClientShaderConstantSet? FindCentityConstantSet(int entnum) =>
        centityConstantSets.TryGetValue(entnum, out var set) ? set : null;
    internal T6ClientShaderConstantSet? FindPredictedPlayerConstantSet() => predictedPlayerConstantSet;

    internal bool DedicatedHost => game.EntityAnimRateDedicated;
}

internal static class T6ClientShaderConstantBuiltins
{
    internal static void Register()
    {
        GscNatives.Register(0x007c7a50, (GscBuiltinMethod)MapShaderConstant);
        GscNatives.Register(0x007c7c40, (GscBuiltinMethod)SetShaderConstant);   // G-B7b: t6zm 007c71c0, MP body 00489700
    }

    // ===== t6zm 007c6fd0 (t6mp key 007c7a50, MP body 004894b0): CScr_MapShaderConstant(localClient, index, name[, x, y, z, w]) =====
    static void MapShaderConstant(GscInstance instance, scr_entref_t reference)
    {
        var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c7a50);
        if (reference.classnum == 0)
        {
            // 007c6ffe 00580040: cg[client].clientNum; another entity on a dedicated host drops.
            if (reference.client != 0)
                throw new GscTrapException(0x007c6ffe, "mapshaderconstant: the reference names a local client this host does not have");
            if (world.ClientNum != reference.entnum && world.DedicatedHost)
                GscSys.Com_Error(GscSys.ERR_DROP, "You can't call this on the dedicated server, there is no local client!\n");
        }
        else
            GscVm.Scr_Error(instance, "not an entity", false);                                  // 007c703b 006a09c0
        uint parameters = GscVm.Scr_GetNumParam(instance);                                      // 007c7049 004c4ad0
        int localClient = GscVm.Scr_GetInt(instance, 0);                                         // 007c7054 005beef0
        if (localClient < 0 || localClient >= 1)
            GscVm.Scr_Error(instance, $"Trying to get a local client index for a client '{localClient}' that is not a local client.", false);
        int index = GscVm.Scr_GetInt(instance, 1);                                               // 007c708c 005beef0
        byte[] name = instance.sl.SL_ConvertToString(GscVm.Scr_GetConstString(instance, 2)).ToArray();   // 007c7097 0050b160
        var value = Vector4.Zero;
        if (parameters >= 4)
        {
            value.X = (float)GscVm.Scr_GetFloat(instance, 3);
            if (parameters >= 5)
            {
                value.Y = (float)GscVm.Scr_GetFloat(instance, 4);
                if (parameters >= 6)
                {
                    value.Z = (float)GscVm.Scr_GetFloat(instance, 5);
                    if (parameters >= 7) value.W = (float)GscVm.Scr_GetFloat(instance, 6);
                }
            }
        }
        if (world.DedicatedHost)                                                                 // 007c70fe 006a74c0
            GscSys.Com_Error(GscSys.ERR_DROP, "You can't call this on the dedicated server, there is no local client!\n");
        if (localClient != 0)
            throw new GscTrapException(0x007c7124, $"mapshaderconstant: cg_entitiesArray[{localClient}] is past the one local client");
        // 007c7119..007c712b: &cg_entitiesArray[localClient][entnum] is never null for a mapped array.
        var set = world.CentityConstantSet(reference.entnum);
        if (!set.MapSource(index, name))                                                         // 007c713a 00735a90
        {
            GscVm.Scr_AddInt(instance, 0);                                                       // 007c71a2 00441700
            return;
        }
        set.SetValue(index, value);                                                              // 007c714d 00735bc0
        GscVm.Scr_AddInt(instance, 1);                                                           // 007c7156 00441700
        world.NoteCGameModelMutation();   // G-B7a: the received model pass publishes the set as custom primitive data
        // 007c715b..: cgArray[0] (not the indexed client): the predicted player entity, when the next snapshot's
        // player is this entity.
        var cg = world.Engine.cgArray;
        if (cg?.nextSnap is not { } snap || snap.ps.clientNum != reference.entnum) return;
        var predicted = world.PredictedPlayerConstantSet;
        if (predicted.MapSource(index, name))                                                    // 007c717b 00735a90
            predicted.SetValue(index, value);                                                    // 007c718e 00735bc0
    }

    // ===== t6zm 007c71c0 (t6mp key 007c7c40, MP body 00489700): CScr_SetShaderConstant(localClient, index, x, y, z, w) =====
    // The runtime half of mapshaderconstant (zombie eye glow, charring): writes the value of an already mapped slot. All four
    // floats are read unconditionally (no parameter count test, so a short call errors in Scr_GetFloat); nothing is returned.
    static void SetShaderConstant(GscInstance instance, scr_entref_t reference)
    {
        var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c7c40);
        if (reference.classnum == 0)
        {
            // 007c71ce 00580040: cg[client].clientNum; another entity on a dedicated host drops.
            if (reference.client != 0)
                throw new GscTrapException(0x007c71ce, "setshaderconstant: the reference names a local client this host does not have");
            if (world.ClientNum != reference.entnum && world.DedicatedHost)
                GscSys.Com_Error(GscSys.ERR_DROP, "You can't call this on the dedicated server, there is no local client!\n");
        }
        else
            GscVm.Scr_Error(instance, "not an entity", false);                                  // 007c7207 006a09c0
        int localClient = GscVm.Scr_GetInt(instance, 0);                                         // 007c721f 005beef0
        if (localClient < 0 || localClient >= 1)
            GscVm.Scr_Error(instance, $"Trying to get a local client index for a client '{localClient}' that is not a local client.", false);
        int index = GscVm.Scr_GetInt(instance, 1);                                               // 007c7257 005beef0
        var value = new Vector4(
            (float)GscVm.Scr_GetFloat(instance, 2), (float)GscVm.Scr_GetFloat(instance, 3),     // 007c7262 007c726f
            (float)GscVm.Scr_GetFloat(instance, 4), (float)GscVm.Scr_GetFloat(instance, 5));    // 007c727c 007c7289
        if (world.DedicatedHost)                                                                 // 007c7292 006a74c0
            GscSys.Com_Error(GscSys.ERR_DROP, "You can't call this on the dedicated server, there is no local client!\n");
        if (localClient != 0)
            throw new GscTrapException(0x007c72c6, $"setshaderconstant: cg_entitiesArray[{localClient}] is past the one local client");
        // 007c72b4..007c72c6: &cg_entitiesArray[localClient][entnum] is never null for a mapped array.
        bool written = world.CentityConstantSet(reference.entnum).SetValue(index, value);        // 007c72d4 00735bc0
        // 007c72d9..: cgArray[0]'s next snapshot player is this entity: its predicted copy gets the value too.
        var cg = world.Engine.cgArray;
        if (cg?.nextSnap is { } snap && snap.ps.clientNum == reference.entnum &&
            world.PredictedPlayerConstantSet.SetValue(index, value))                             // 007c72fd 00735bc0
            written = true;
        if (written) world.NoteCGameModelMutation();   // G-B7a: the received model pass publishes the set as custom primitive data
    }
}
