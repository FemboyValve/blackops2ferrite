using System.Buffers.Binary;
using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientPlayerQueryBuiltins
{
    internal static void Register()
    {
        GscNatives.Register(0x00485090, (GscBuiltinFunction)(instance =>
        {
            var world = World(instance, 0x00485090);
            if (!LocalClient(instance)) return;
            if (!world.LocalClientUiActive) { GscVm.Scr_AddUndefined(instance); return; }
            PushEntity(instance, world.PredictedEntityNumber);
        }));
        GscNatives.Register(0x004c7ae0, (GscBuiltinFunction)(instance =>
        {
            var world = World(instance, 0x004c7ae0);
            if (!LocalClient(instance)) return;
            if (!world.LocalClientUiActive) { GscVm.Scr_AddUndefined(instance); return; }
            // Paired4c7ae0 reads cg.clientNum, packet centity validity378 bit1,
            // then nextState.number. Neither predicted nor server state qualifies.
            var entity = world.FindPacketEntity(world.ClientNum);
            if (entity == null) { GscVm.Scr_AddUndefined(instance); return; }
            PushEntity(instance, BinaryPrimitives.ReadInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.number)));
        }));
        GscNatives.Register(0x0066c470, (GscBuiltinFunction)(instance =>
        {
            var world = World(instance, 0x0066c470);
            if (!LocalClient(instance)) return;
            if (!world.LocalClientUiActive) { GscVm.Scr_AddUndefined(instance); return; }
            var cg = world.Engine.cgArray ?? throw new InvalidOperationException("Local team query has no cgame owner.");
            int team = cg.clientinfo[cg.predictedPlayerState.clientNum].team;
            string? name = team switch { 0 => "free", 1 => "allies", 2 => "axis",
                >= 3 and <= 8 => $"team{team}", 9 => "spectator", _ => null };
            if (name == null) { GscVm.Scr_Error(instance, $"Unhandled team name {team}.\n", false); return; }
            GscVm.Scr_AddString(instance, Encoding.Latin1.GetBytes(name + "\0"));
        }));
        GscNatives.Register(0x007c2fe0, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = World(instance, 0x007c2fe0);
            if (!EntityReference(instance, reference)) return;
            if (reference.entnum == world.ClientNum)
                GscVm.Scr_AddInt(instance, world.PredictedEntityNumber);
            else
                GscVm.Scr_AddInt(instance, BinaryPrimitives.ReadInt32LittleEndian(
                    world.RequireEntity(reference.entnum).Image.AsSpan(GL.entityState_s.number)));
        }));
        GscNatives.Register(0x007cbc70, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = World(instance, 0x007cbc70);
            if (!EntityReference(instance, reference) || !LocalClient(instance)) return;
            GscVm.Scr_AddInt(instance, world.LocalPlayerKillcam);
        }));
        // ===== retail 0048e4f0 (canonical t6mp 0x00697700): playerbeingspectated(localClientNum) =====
        // If predictedPlayerState.otherFlags & 0x1a != 0, returns cg_entities[lcn][ps.clientNum].nextState.number;
        // otherwise returns cg.predictedPlayerEntity.nextState.number.
        GscNatives.Register(0x00697700, (GscBuiltinFunction)(instance =>
        {
            var world = World(instance, 0x00697700);
            if (!LocalClient(instance)) return;
            uint otherFlags = BinaryPrimitives.ReadUInt32LittleEndian(world.PredictedPlayerState.AsSpan(GL.playerState_s.otherFlags));
            if ((otherFlags & 0x1a) != 0)
            {
                int clientNum = BinaryPrimitives.ReadInt32LittleEndian(world.PredictedPlayerState.AsSpan(GL.playerState_s.clientNum));
                var entity = world.FindPacketEntity(clientNum);
                int number = entity != null
                    ? BinaryPrimitives.ReadInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.number))
                    : clientNum;
                PushEntity(instance, number);
                return;
            }
            PushEntity(instance, world.PredictedEntityNumber);
        }));
    }

    static void PushEntity(GscInstance instance, int number) =>
        GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, number, 0, 0));
    static bool EntityReference(GscInstance instance, scr_entref_t reference)
    {
        if (reference.classnum == 0 && reference.client == 0) return true;
        GscVm.Scr_Error(instance, "not an entity", false);
        return false;
    }
    static bool LocalClient(GscInstance instance)
    {
        int index = GscVm.Scr_GetInt(instance, 0);
        if (index == 0) return true;
        GscVm.Scr_Error(instance, $"Trying to get a local client index for a client '{index}' that is not a local client.", false);
        return false;
    }
    static T6ClientScriptWorld World(GscInstance instance, uint address)
    {
        var world = (instance.host as T6ClientScriptHost)?.Runtime.World as T6ClientScriptWorld ??
            throw new GscTrapException(address, "client player query has no admitted cgame owner");
        world.RequireGameplayPhase();
        return world;
    }
}
