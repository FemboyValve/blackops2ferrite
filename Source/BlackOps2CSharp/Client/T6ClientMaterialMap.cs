using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

// CScr_Map_Material (source 00488700, paired client builtin table 007c6e20).
// Stores the registered Material header, never a guessed name or a substitute image.
internal sealed class T6ClientMaterialMap
{
    internal const int SlotCount = 64;
    readonly uint[] headers = new uint[SlotCount];
    readonly Func<string, uint> registerMaterial;
    internal int LocalClientNum { get; }
    internal int ClientNum { get; set; }

    internal T6ClientMaterialMap(Func<string, uint> registerMaterial, int localClientNum = 0)
    {
        this.registerMaterial = registerMaterial ?? throw new ArgumentNullException(nameof(registerMaterial));
        if (localClientNum != 0) throw new ArgumentOutOfRangeException(nameof(localClientNum));
        LocalClientNum = localClientNum;
    }

    internal uint this[int slot] => headers[slot];
    internal void Clear() => Array.Clear(headers);

    internal static void RegisterBuiltin(Func<GscInstance, T6ClientMaterialMap> owner) =>
        GscNatives.Register(0x007c6e20, (GscBuiltinMethod)((inst, entref) => owner(inst).Map(inst, entref)));

    internal void Map(GscInstance inst, scr_entref_t entref)
    {
        if (entref.classnum != 0)
        {
            GscVm.Scr_Error(inst, "not an entity", false);
            return;
        }
        // The single local-client runtime supplies this owner. The source's
        // nonlocal entnum mismatch has no error in a nondedicated client build.
        if (entref.client != LocalClientNum)
            throw new GscTrapException(0x007c6e20, "map_material has no local client owner");
        int slot = GscVm.Scr_GetInt(inst, 0);
        uint name = GscVm.Scr_GetConstString(inst, 1);
        if ((uint)slot >= SlotCount)
        {
            GscVm.Scr_Error(inst, "USAGE: ent map_material( <material index 0-63 >, <material name>)\n", false);
            return;
        }
        headers[slot] = registerMaterial(Encoding.Latin1.GetString(inst.sl.SL_ConvertToString(name)));
    }
}
