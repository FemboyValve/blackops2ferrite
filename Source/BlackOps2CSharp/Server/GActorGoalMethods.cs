using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    void RegisterActorGoalMethods()
    {
        // Shared MP builtin keys; actual paired ZM handlers are 009074a0/00907510.
        Method(0x009090c0, (game, self) => game.ActorCmd_SetGoalNode(self));
        Method(0x00909130, (game, self) => game.ActorCmd_SetGoalPos(self));
    }

    uint Actor_ScriptMethodOwner(scr_entref_t self)
    {
        if (self.classnum != 0)
            GscVm.Scr_ObjectError(inst, "not an actor");
        uint entity = EntityOfEntref(self);
        uint actor = mem.U32(entity + GL.gentity_t.actor);
        if (actor == 0)
            GscVm.Scr_ObjectError(inst, "not an actor");
        uint pool = LevelU32(GL.level_locals_t.actors);
        if (pool == 0 || actor < pool || actor >= pool + GameObjectCount * ActorSize ||
            (actor - pool) % ActorSize != 0 || (mem.U8(actor) & 1) == 0 || mem.U32(actor + 4) != entity)
            throw Trap(0x009074a0, "actor script method: entity does not retain its actor pool owner");
        _ = mem.Bytes(actor, ActorSize);
        return actor;
    }

    // Paired ZM004f3440: class-2 entity object, with the actual loaded node stride.
    uint Scr_GetPathnode(uint parameter)
    {
        scr_entref_t nodeRef = GscVm.Scr_GetEntityRef(inst, parameter);
        if (nodeRef.classnum != 2)
            GscVm.Scr_ParamError(inst, parameter, "not a pathnode");
        if (nodeRef.entnum >= PathStaticNodeCount)
            throw Trap(0x004f3440, "Scr_GetPathnode: node lies outside the loaded authored path storage");
        uint node = PathNodeAt(PathNodes, nodeRef.entnum);
        _ = Database.Memory.Span(node, L.pathnode_t.Size);
        return node;
    }

    void ActorCmd_SetGoalNode(scr_entref_t self)
    {
        uint actor = Actor_ScriptMethodOwner(self);
        uint node = Scr_GetPathnode(0);
        Span<float> origin = stackalloc float[3];
        for (uint k = 0; k < 3; ++k) origin[(int)k] = Database.Memory.F32(node + 0x18 + k * 4);
        // The full paired ZM handler has no dedicated-server missing-links warning.
        Actor_SetScriptGoalPos(actor, origin, node, [0f, 0f, 0f]);
    }

    void ActorCmd_SetGoalPos(scr_entref_t self)
    {
        uint actor = Actor_ScriptMethodOwner(self);
        Span<float> origin = stackalloc float[3], angles = stackalloc float[3];
        angles.Clear();
        GscVm.Scr_GetVector(inst, 0, origin);
        if (GscVm.Scr_GetNumParam(inst) == 2)
            GscVm.Scr_GetVector(inst, 1, angles);
        Actor_SetScriptGoalPos(actor, origin, 0, angles);
    }

    // Whole paired ZM00904c40..00904d00. Preflight the real contact owner before
    // clearing a handle so an unavailable collision dependency cannot partly publish.
    void Actor_SetScriptGoalPos(uint actor, ReadOnlySpan<float> position, uint node, ReadOnlySpan<float> angles)
    {
        _ = mem.Bytes(actor, ActorSize);
        if (position.Length != 3 || angles.Length != 3) throw new ArgumentException("script goal needs three components");
        uint volume = mem.U32(actor + 0xb84);
        bool retainVolume = volume == 0 || SV_EntityContact(position, position, volume);
        EntHandle_SetEnt(actor + 0xb88, 0);
        if (node != mem.U32(actor + 0xb80) || position[0] != mem.F32(actor + 0xb60) ||
            position[1] != mem.F32(actor + 0xb64) || position[2] != mem.F32(actor + 0xb68))
        {
            mem.U8(actor + 0x341) = 0;
            for (uint k = 0; k < 3; ++k)
            {
                mem.U32(actor + 0xb60 + k * 4) = Actor_ScriptGoalFloatStore(position[(int)k]);
                mem.U32(actor + 0xb6c + k * 4) = Actor_ScriptGoalFloatStore(angles[(int)k]);
            }
            // Paired004041c0 clears these two dwords, preserving adjacent state.
            mem.U32(actor + 0x2b0) = mem.U32(actor + 0x2ac) = 0;
            mem.U32(actor + 0xb80) = node;
        }
        if (!retainVolume) mem.U32(actor + 0xb84) = 0;
    }

    // Original FLD/FSTP copies quiet signalling NaNs while retaining sign/payload.
    static uint Actor_ScriptGoalFloatStore(float value)
    {
        uint bits = BitConverter.SingleToUInt32Bits(value);
        return (bits & 0x7f800000u) == 0x7f800000u && (bits & 0x007fffffu) != 0 ? bits | 0x00400000u : bits;
    }
}
