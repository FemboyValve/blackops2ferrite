using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // g_targets.cpp: targGlob owns 32 target_t records; offsets retain authored float
    // precision, while the compass/reticle configstring publishes native integer offsets.
    sealed class TargetRecord
    {
        public uint Entity;
        public Vector3 Offset;
        public int Material, OffscreenMaterial, Flags;
    }
    readonly TargetRecord[] targetRegistry = [.. Enumerable.Range(0, 32).Select(_ => new TargetRecord())];

    void RegisterTargetRegistry()
    {
        Fn(0x006097b0, g => g.ScriptTargetSet());
        Fn(0x004511a0, g => AddBool(g.inst, g.TargetIndex(g.Scr_GetEntity(0)) >= 0));
        Fn(0x004d64b0, g =>
        {
            int index = g.TargetIndex(g.Scr_GetEntity(0));
            if (index < 0) { GscVm.Scr_AddUndefined(g.inst); return; }
            Vector3 v = g.targetRegistry[index].Offset;
            GscVm.Scr_AddVector(g.inst, [v.X, v.Y, v.Z]);
        });
        Fn(0x00448f00, g =>
        {
            uint ent = g.Scr_GetEntity(0);
            if (!g.TargetRemove(ent)) GscVm.Scr_Error(g.inst, $"Entity {g.mem.I32(ent + GE.s_number)} is not a target", false);
        });
        Fn(0x005276a0, g =>
        {
            GscVm.Scr_MakeArray(g.inst);
            foreach (TargetRecord target in g.targetRegistry)
                if (target.Entity != 0 && g.mem.U8(target.Entity + GE.r_inuse) != 0)
                { g.Scr_AddEntity(target.Entity); GscVm.Scr_AddArray(g.inst); }
        });
        Fn(0x004d4d30, g =>
        {
            int index = g.RequireTarget(g.Scr_GetEntity(0));
            string? mode = g.ScriptStringText(GscVm.Scr_GetConstString(g.inst, 1));
            if (mode == "top") g.targetRegistry[index].Flags |= 1;
            else if (mode == "direct") g.targetRegistry[index].Flags &= ~1;
            else { GscVm.Scr_Error(g.inst, "Incorrect mode name passed to target_setAttackMode().\n", false); return; }
            g.PublishTarget(index);
        });
        Fn(0x004e2da0, g =>
        {
            int index = g.RequireTarget(g.Scr_GetEntity(0));
            if (GscVm.Scr_GetInt(g.inst, 1) != 0) g.targetRegistry[index].Flags |= 2;
            else g.targetRegistry[index].Flags &= ~2;
            g.PublishTarget(index);
        });
        Fn(0x00597e90, g =>
        {
            int index = g.TargetIndex(g.Scr_GetEntity(0));
            bool acquire = GscVm.Scr_GetNumParam(g.inst) < 2 || GscVm.Scr_GetInt(g.inst, 1) != 0;
            if (index < 0) return;
            if (acquire) g.targetRegistry[index].Flags &= ~4;
            else g.targetRegistry[index].Flags |= 4;
            // Source mutates acquisition flags without publishing this setter's configstring.
        });
        Fn(0x005b40f0, g =>
        {
            uint ent = g.Scr_GetEntity(0);
            int time = T6PmoveMath.Cvttss2si((float)GscVm.Scr_GetFloat(g.inst, 1) * 1000f);
            g.SV_SendServerCommand(null, 1, $"R {g.mem.I32(ent + GE.s_number)} {time}");
        });
        Fn(0x004b93d0, g => g.SV_SendServerCommand(null, 1, "R 1023 0"));
    }

    int TargetIndex(uint ent) => ent == 0 ? -1 : Array.FindIndex(targetRegistry, entry => entry.Entity == ent);

    // G_TargetGetOffset: server005fdfc0 / paired client0040caa0. Preserve
    // authored float offsets; configstring integer projection is a separate consumer.
    internal bool G_TargetGetOffset(uint ent, out Vector3 offset)
    {
        int index = TargetIndex(ent);
        offset = index >= 0 ? targetRegistry[index].Offset : Vector3.Zero;
        return index >= 0;
    }
    // Target_GetTargetIndex: unchanged client 006ac1c0, absent sentinel 32.
    internal int Target_GetTargetIndex(uint ent)
    {
        for (int i = 0; i < targetRegistry.Length; ++i)
            if (targetRegistry[i].Entity == ent) return i;
        return 32;
    }

    internal void TargetRemoveAll()
    {
        foreach (TargetRecord target in targetRegistry)
            if (target.Entity != 0) TargetRemove(target.Entity);
    }

    int RequireTarget(uint ent)
    {
        int index = TargetIndex(ent);
        if (index < 0) GscVm.Scr_Error(inst, $"Entity {mem.I32(ent + GE.s_number)} is not a target", false);
        return index;
    }

    void ResetTargetRegistry()
    {
        foreach (TargetRecord target in targetRegistry) target.Entity = 0;
    }

    bool TargetRemove(uint ent)
    {
        int index = TargetIndex(ent);
        if (index < 0) return false;
        targetRegistry[index].Entity = 0;
        SV_SetConfigstring(index + 0x168, "");
        return true;
    }

    void PublishTarget(int index)
    {
        TargetRecord target = targetRegistry[index];
        int x = T6PmoveMath.Cvttss2si(target.Offset.X), y = T6PmoveMath.Cvttss2si(target.Offset.Y), z = T6PmoveMath.Cvttss2si(target.Offset.Z);
        SV_SetConfigstring(index + 0x168, $"\\ent\\{mem.I32(target.Entity + GE.s_number)}\\offs\\{x} {y} {z}\\mat\\{target.Material}\\offmat\\{target.OffscreenMaterial}\\flags\\{target.Flags}");
    }

    void ScriptTargetSet()
    {
        uint ent = Scr_GetEntity(0);
        int index = TargetIndex(ent);
        if (index < 0)
        {
            index = Array.FindIndex(targetRegistry, target => target.Entity == 0);
            if (index < 0) { GscVm.Scr_Error(inst, "Maximum number of targets exceeded", false); return; }
            TargetRecord fresh = targetRegistry[index];
            fresh.Entity = ent; fresh.Material = fresh.OffscreenMaterial = -1; fresh.Offset = Vector3.Zero;
            mem.U32(ent + GE.flags) |= 0x1000000;
        }
        TargetRecord target = targetRegistry[index];
        if (GscVm.Scr_GetNumParam(inst) > 1)
        {
            Span<float> offset = stackalloc float[3]; GscVm.Scr_GetVector(inst, 1, offset);
            target.Offset = new(offset[0], offset[1], offset[2]);
        }
        else
        {
            float height;
            uint sentient = mem.U32(ent + GL.gentity_t.sentient);
            if (sentient != 0)
            {
                // Paired006098fa uses the actual sentient owner, including its
                // actor/vehicle eye gates; 00609911 subtracts originCorrection5.
                height = Sentient_GetEye(sentient)[2] - mem.F32(ent + GE.r_currentOrigin + 8) - 5f;
            }
            else
            {
                // 00609921 calls005b0280, then subtracts origin. Keeping that
                // addition/subtraction matters at large origins (float rounding).
                height = Entity_GetShootAtPos(ent)[2] - mem.F32(ent + GE.r_currentOrigin + 8);
            }
            target.Offset = new(0, 0, height);
        }
        target.Flags &= ~4;
        PublishTarget(index);
    }
}
