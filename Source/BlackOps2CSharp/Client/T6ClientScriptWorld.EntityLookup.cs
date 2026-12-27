using System.Buffers.Binary;
using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ClientScriptWorld
{
    // Retail client006adde0 dispatches to007c1020 after resolving the class0
    // field. Missing fields and unmatched names leave the VM return undefined.
    internal void GetEntity(GscInstance instance)
    {
        RequireGameplayPhase();
        if (!LookupLocalClient(instance)) return;
        byte[] name = GscVm.Scr_GetString(instance, 1).ToArray();
        string field = Encoding.Latin1.GetString(GscVm.Scr_GetString(instance, 2));
        uint canonical = GscObjCompiler.SL_GetCanonicalString(instance, field, true);
        uint variable = GscVariable.FindVariable(instance, instance.gScrClassMap[0].id,
            (canonical + 0xff800000) & 0xffffff);
        if (variable == 0 || unchecked((int)instance.gScrVarGlob.childVariableValue[variable].u) < 0) return;
        // cent_fields index3 (targetname) is the sole direct F_STRING entry.
        if (instance.gScrVarGlob.childVariableValue[variable].u != 3)
        {
            GscVm.Scr_ParamError(instance, 1, "key is not internally a string");
            return;
        }
        uint hash = GscStringList.GetHashCode(name, (uint)name.Length);
        byte[] terminated = new byte[name.Length + 1];
        name.CopyTo(terminated, 0);
        uint stringId = instance.sl.SL_FindStringOfSize(terminated, (uint)terminated.Length);
        Entity? match = null;
        foreach (var item in LookupEntities())
        {
            uint target = BinaryPrimitives.ReadUInt16LittleEndian(item.Value.Image.AsSpan(GL.entityState_s.targetname));
            if (target == 0 || target != (item.Key < 1024 ? hash : stringId)) continue;
            if (match != null)
            {
                GscVm.Scr_Error(instance, "getent used with more than one entity", false);
                return;
            }
            match = item.Value;
        }
        if (match != null) PushLookupEntity(instance, match);
    }

    // Retail006b8c50 reads the active packet centity flag, then nextState.number.
    // Server existence and predicted state cannot make a packet entity active.
    internal void GetEntityByNumber(GscInstance instance)
    {
        RequireGameplayPhase();
        if (!LookupLocalClient(instance)) return;
        int number = GscVm.Scr_GetInt(instance, 1);
        Entity? entity = FakeEntities.FindEntity(number);
        if (entity == null) entities.TryGetValue(number, out entity);
        if (entity == null)
        {
            GscVm.Scr_AddUndefined(instance);
            return;
        }
        PushLookupEntity(instance, entity);
    }

    static bool LookupLocalClient(GscInstance instance)
    {
        int client = GscVm.Scr_GetInt(instance, 0);
        if (client == 0) return true;
        GscVm.Scr_Error(instance, $"Trying to get a local client index for a client '{client}' that is not a local client.", false);
        return false;
    }

    IEnumerable<KeyValuePair<int, Entity>> LookupEntities()
    {
        foreach (var item in entities.OrderBy(pair => pair.Key))
            if (FakeEntities.FindEntity(item.Key) == null) yield return item;
        for (int number = T6ClientFakeEntities.FirstEntity;
            number < T6ClientFakeEntities.FirstEntity + T6ClientFakeEntities.Capacity; ++number)
            if (FakeEntities.FindEntity(number) is { } entity) yield return new(number, entity);
    }

    static void PushLookupEntity(GscInstance instance, Entity entity)
    {
        int number = BinaryPrimitives.ReadInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.number));
        GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, number, 0, 0));
    }
}
