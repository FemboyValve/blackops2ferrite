using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    void RegisterBotGoals()
    {
        Method(0x008232f0, (g, e) =>
        {
            uint record = g.BotRecordOfEntref(e, "AddGoal");
            if (record == 0) return;
            Span<float> position = stackalloc float[3];
            uint node = 0;
            if (GscVm.Scr_GetType(g.inst, 0) == 4)
                GscVm.Scr_GetVector(g.inst, 0, position);
            else
            {
                scr_entref_t reference = GscVm.Scr_GetEntityRef(g.inst, 0);
                if (reference.classnum != 2)
                {
                    GscVm.Scr_ParamError(g.inst, 0, "not a pathnode");
                    return;
                }
                node = PathNodeAt(g.PathNodes, reference.entnum);
                for (int a = 0; a < 3; ++a)
                    position[a] = g.Database.Memory.F32(node + (uint)L.pathnode_constant_t.vOrigin + (uint)(a * 4));
            }
            float radius = (float)GscVm.Scr_GetFloat(g.inst, 1);
            int priority = GscVm.Scr_GetInt(g.inst, 2);
            ushort notify = (ushort)GscVm.Scr_GetConstString(g.inst, 3);
            AddBool(g.inst, T6BotGoals.Add(g.mem.Bytes(record, (int)BotRecordSize), position, node, radius, priority,
                notify, g.level_time, n => g.BotGoalFailureNotify(record, n)));
        });
        Method(0x00823430, (g, e) =>
        {
            uint record = g.BotRecordOfEntref(e, "CancelGoal");
            if (record != 0) g.BotCancelGoal(record, (ushort)GscVm.Scr_GetConstString(g.inst, 0));
        });
        Method(0x008234e0, (g, e) =>
        {
            uint record = g.BotRecordOfEntref(e, "AtGoal");
            if (record == 0) return;
            ushort notify = GscVm.Scr_GetNumParam(g.inst) == 0 ? (ushort)0 : (ushort)GscVm.Scr_GetConstString(g.inst, 0);
            uint ent = g.mem.U32(record);
            Span<float> origin = [g.mem.F32(ent + GE.r_currentOrigin), g.mem.F32(ent + GE.r_currentOrigin + 4),
                g.mem.F32(ent + GE.r_currentOrigin + 8)];
            AddBool(g.inst, T6BotGoals.At(g.mem.Bytes(record, (int)BotRecordSize), notify, origin));
        });
        Method(0x008235b0, (g, e) =>
        {
            uint record = g.BotRecordOfEntref(e, "HasGoal");
            if (record != 0) AddBool(g.inst, T6BotGoals.Find(g.mem.Bytes(record, (int)BotRecordSize),
                (ushort)GscVm.Scr_GetConstString(g.inst, 0)) >= 0);
        });
        Method(0x00823670, (g, e) =>
        {
            uint record = g.BotRecordOfEntref(e, "GetGoal");
            if (record == 0) return;
            int offset = T6BotGoals.Find(g.mem.Bytes(record, (int)BotRecordSize), (ushort)GscVm.Scr_GetConstString(g.inst, 0));
            if (offset < 0) GscVm.Scr_AddUndefined(g.inst);
            else
            {
                uint goal = record + (uint)offset;
                GscVm.Scr_AddVector(g.inst, [g.mem.F32(goal), g.mem.F32(goal + 4), g.mem.F32(goal + 8)]);
            }
        });
    }

    void BotGoalFailureNotify(uint record, ushort notify)
    {
        GscVm.Scr_AddConstString(inst, scr_const["failed"]);
        GscVm.Scr_NotifyNum(inst, mem.I32(mem.U32(record) + GE.s_number), 0, notify, 1);
    }

    // G_BotGoalCancel 0052b060: cancel all matching active goals, including zero notify; only the current goal releases its path.
    void BotCancelGoal(uint record, ushort notify)
    {
        T6BotGoals.Cancel(mem.Bytes(record, (int)BotRecordSize), notify,
            () => BotClearPath(record), n => BotGoalFailureNotify(record, n));
    }

    // ===== t6mp 006b0030: Bot_ClearPath(bot) =====
    // wPathLen > 0 (006b003c -> 00627250): Bot_FreePath 0081e2e0, Path_Clear 00413aa0 on bot+0xb8, then
    // path.iPathClearedTime = level.time.
    void BotClearPath(uint record)
    {
        if (mem.I16(record + 0x438) <= 0) return;
        Bot_FreePath(record);
        Path_Clear(record + 0xb8);
        mem.I32(record + 0x490) = level_time;
    }

    // ===== t6mp 0081e2e0: Bot_FreePath(bot) =====
    // Releases one team nibble of node.userCount (+0x4c) per owned path node (negative node indices are skipped).
    internal void Bot_FreePath(uint record)
    {
        if (mem.I16(record + 0x438) <= 0) return;
        uint entity = mem.U32(record);
        uint client = mem.U32(entity + GE.client);
        int team = mem.I32(client + GC.sess_cs + GL.clientState_s.team);
        XMemory zone = Database.Memory;
        for (int i = 0; i < mem.I16(record + 0x438); ++i)
        {
            int index = mem.I32(record + 0xb8 + (uint)(i * 0x1c) + 0x18);
            if (index < 0 || team < 1 || team > 8) continue;
            uint node = PathNodeAt(PathNodes, index);
            int shift = (team - 1) * 4;
            uint users = zone.U32(node + 0x4c);
            // Retail subtracts without saturating; a path owns one nibble reference per node.
            uint count = unchecked(((users & (0xfu << shift)) >> shift) - 1);
            zone.W32(node + 0x4c, (users & ~(0xfu << shift)) | (count << shift));
        }
    }

    // t6mp 00413aa0: Path_Clear(path) where path = record+0xb8.
    // +0x386 negotiation (record+0x43e), +0x380 wPathLen (record+0x438), +0x3d8 cleared time (record+0x490),
    // +0x3b4 lookahead origin 12 bytes (record+0x46c), +0x38a lookahead next (record+0x442), +0x3f9 flags (record+0x4b1).
    internal void Path_Clear(uint path)
    {
        if (mem.I16(path + 0x386) > 0)
        {
            int index = mem.I32(path + (uint)(mem.I16(path + 0x386) * 0x1c) + 0x18);
            uint node = PathNodeAt(PathNodes, index);
            XMemory zone = Database.Memory;
            BitConverter.TryWriteBytes(zone.Span(node + 0x6e, 2), unchecked((short)(zone.I16(node + 0x6e) - 1)));
            mem.U16(path + 0x386) = 0;
        }
        if (mem.I16(path + 0x380) > 0)
            mem.I32(path + 0x3d8) = level_time;
        mem.Clear(path + 0x3b4, 12);
        mem.I32(path + 0x380) = 0;
        mem.U16(path + 0x38a) = 0xffff;
        mem.Bytes(path + 0x3f9, 1)[0] = 0;
    }
}
