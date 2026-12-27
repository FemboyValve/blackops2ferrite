using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// G4: objectives -- the objective_* builtins over level.objectives[32] (objective_t 0x30, t6mp level + 0x94) and the
// per-client masks level.objectivesClientMask[32][2] (level + 0x694). Docs/T6HudPort.md.
//
// t6mp level addresses: objectives 02366c14 (state +0, origin +4, entNum +0x10, size +0x14, icon +0x1c, ownerNum +0x20,
// name +0x22, teamMask +0x24, progress +0x26, clientUseMask +0x28, gamemodeFlags +0x2c, teamNum +0x2e), the masks
// 02367214 (two dwords per objective). All identical to GL.objective_t / level_locals_t.
// ============================================================================

internal sealed partial class T6ServerGame
{
    const int MAX_OBJECTIVES = 32;

    /// <summary>objectiveState_t as t6mp's state parser (006ddf50) yields it: empty 0, active 1, invisible 2.</summary>
    const int OBJST_EMPTY = 0, OBJST_ACTIVE = 1, OBJST_INVISIBLE = 2;

    static uint ObjectiveAddress(int index) =>
        T6GameMemory.Level(GL.level_locals_t.objectives) + (uint)index * GL.objective_t.Size;

    /// <summary>A pointer to level.objectivesClientMask[index] (two dwords).</summary>
    static uint ObjectiveMaskAddress(int index) =>
        T6GameMemory.Level(GL.level_locals_t.objectivesClientMask) + (uint)index * 8;

    // ===== t6mp 00443170: Scr_GetEntity(index) (server 007832a0) =====
    // Scr_GetEntityRef (005a59a0); a class other than 0 is the parameter error "not an entity" (0 returned); else
    // g_entities[entnum].
    public uint Scr_GetEntity(uint index)
    {
        scr_entref_t entref = GscVm.Scr_GetEntityRef(inst, index);
        if (entref.classnum != 0)
        {
            GscVm.Scr_ParamError(inst, index, "not an entity");
            return 0;
        }
        return T6GameMemory.Ent(entref.entnum);
    }

    /// <summary>The objective index parameter 0 (every objective builtin's first statement): Scr_GetInt(0), then the
    /// parameter error "index %i is an illegal objective index. Valid indexes are 0 to %i\n" outside 0..31
    /// (t6mp 00c472d0 formatted with 00539660, then Scr_ParamError 00645aa0 (inst 0, index 0)).</summary>
    int ObjectiveIndexParam()
    {
        int index = GscVm.Scr_GetInt(inst, 0);
        if (index < 0 || index >= MAX_OBJECTIVES)
            GscVm.Scr_ParamError(inst, 0,
                $"index {index} is an illegal objective index. Valid indexes are 0 to {MAX_OBJECTIVES - 1}\n");
        return index;
    }

    /// <summary>The shared "release the entity the objective is on" statement of Add / Delete / OnEntity / ClearEntity
    /// (t6mp 0084bf66..0084bf91): entNum != 0x3ff: the entity (when in use) loses svFlags bit 0x10 (SVF_...: the
    /// objective-entity marker); entNum = 0x3ff.</summary>
    void ObjectiveReleaseEntity(uint objective)
    {
        short entNum = mem.I16(objective + GL.objective_t.entNum);
        if (entNum != 0x3ff)
        {
            uint ent = T6GameMemory.Ent(entNum);
            if (mem.U8(ent + GE.r_inuse) != 0)
                mem.U8(ent + GE.r_svFlags) &= 0xef;
            mem.I16(objective + GL.objective_t.entNum) = 0x3ff;
        }
    }

    /// <summary>cvttss2si: truncation toward zero, 0x80000000 ("integer indefinite") for NaN and out of range.</summary>
    static int Cvtt(float f) => float.IsNaN(f) || f >= 2147483648.0f || f < -2147483648.0f ? int.MinValue : (int)f;

    /// <summary>Scr_GetVector(parameter) stored into the objective's origin with each component truncated to an
    /// integral float (cvttss2si, cvtsi2ss: t6mp 0084c27c..0084c2ac).</summary>
    void ObjectiveSetOriginFromParam(uint objective, uint index)
    {
        Span<float> v = stackalloc float[3];
        GscVm.Scr_GetVector(inst, index, v);
        for (int i = 0; i < 3; ++i)
            mem.F32(objective + GL.objective_t.origin + (uint)(i * 4)) = Cvtt(v[i]);
    }

    /// <summary>The objective state strings (t6mp 006ddf50): scr_const.empty -> 0, invisible -> 2, active -> 1;
    /// anything else false with state 0.</summary>
    bool ObjectiveStateFromString(uint stringId, out int state)
    {
        ushort s = (ushort)stringId;
        if (s == scr_const["empty"]) { state = OBJST_EMPTY; return true; }
        if (s == scr_const["invisible"]) { state = OBJST_INVISIBLE; return true; }
        if (s == scr_const["active"]) { state = OBJST_ACTIVE; return true; }
        state = OBJST_EMPTY;
        return false;
    }

    string ObjectiveStateError(uint stringId) =>
        $"Illegal objective state \"{(stringId == 0 ? "" : S(sl.SL_ConvertToString(stringId)))}\". Valid states are \"empty\", \"invisible\", \"current\", \"active\"\n";

    void RegisterObjectives()
    {
        // 0084bf10 objective_add(index, state [, origin [, name [, ownerEntity]]]) (server Scr_Objective_Add 005d5ed0).
        Fn(0x0084bf10, g =>
        {
            uint count = GscVm.Scr_GetNumParam(g.inst);
            int index = g.ObjectiveIndexParam();
            uint obj = ObjectiveAddress(index);
            g.mem.I32(ObjectiveMaskAddress(index)) = 0;
            g.mem.I32(ObjectiveMaskAddress(index) + 4) = 0;
            g.ObjectiveReleaseEntity(obj);
            uint stateString = GscVm.Scr_GetConstString(g.inst, 1) & 0xffff;
            if (!g.ObjectiveStateFromString(stateString, out int state))
                GscVm.Scr_ParamError(g.inst, 1, g.ObjectiveStateError(stateString));
            g.mem.I32(obj + GL.objective_t.state) = state;
            if (count >= 3)
            {
                g.ObjectiveSetOriginFromParam(obj, 2);
                g.mem.I16(obj + GL.objective_t.entNum) = 0x3ff;
                if (count >= 4)
                {
                    string name = S(GscVm.Scr_GetIString(g.inst, 3));
                    g.mem.U16(obj + GL.objective_t.name) =
                        (ushort)g.G_FindConfigstringIndex(name, 0x1e8, 0x200, false, "Scr_Objective_Add:");
                }
                if (count >= 5)
                    g.mem.I16(obj + GL.objective_t.ownerNum) = (short)g.mem.I32(g.Scr_GetEntity(4) + GE.s_number);
            }
            g.mem.U8(obj + GL.objective_t.teamNum) = 0;
        });
        // 0084c070 objective_delete(index) (Scr_Objective_Delete 005d60b0).
        Fn(0x0084c070, g =>
        {
            int index = g.ObjectiveIndexParam();
            uint obj = ObjectiveAddress(index);
            g.ObjectiveReleaseEntity(obj);
            g.mem.I32(obj + GL.objective_t.state) = OBJST_EMPTY;
            g.mem.F32(obj + GL.objective_t.origin) = 0.0f;
            g.mem.F32(obj + GL.objective_t.origin + 4) = 0.0f;
            g.mem.F32(obj + GL.objective_t.origin + 8) = 0.0f;
            g.mem.U8(obj + GL.objective_t.teamNum) = 0;
            g.mem.I32(obj + GL.objective_t.icon) = 0;
            g.mem.I16(obj + GL.objective_t.entNum) = 0x3ff;
            g.mem.U16(obj + GL.objective_t.name) = 0;
            g.mem.I32(ObjectiveMaskAddress(index)) = 0;
            g.mem.I32(ObjectiveMaskAddress(index) + 4) = 0;
        });
        // 0084c120 objective_state(index, state) (Scr_Objective_State 005d6180): the state; empty and invisible release
        // the entity (t6mp 0084c1a1..0084c1dc).
        Fn(0x0084c120, g =>
        {
            int index = g.ObjectiveIndexParam();
            uint obj = ObjectiveAddress(index);
            uint stateString = GscVm.Scr_GetConstString(g.inst, 1) & 0xffff;
            if (!g.ObjectiveStateFromString(stateString, out int state))
                GscVm.Scr_ParamError(g.inst, 1, g.ObjectiveStateError(stateString));
            g.mem.I32(obj + GL.objective_t.state) = state;
            if (state == OBJST_EMPTY || state == OBJST_INVISIBLE)
                g.ObjectiveReleaseEntity(obj);
        });
        // 0084c1e0 objective_icon(index, material) (Scr_Objective_Icon 005d62b0 -> SetObjectiveIcon 0084be90).
        Fn(0x0084c1e0, g =>
        {
            int index = g.ObjectiveIndexParam();
            g.SetObjectiveIcon(ObjectiveAddress(index));
        });
        // 0084c230 objective_position(index, origin) (Scr_Objective_Position 005d6320).
        Fn(0x0084c230, g =>
        {
            int index = g.ObjectiveIndexParam();
            g.ObjectiveSetOriginFromParam(ObjectiveAddress(index), 1);
        });
        // 0084c2c0 objective_onentity(index, entity) (Scr_Objective_OnEntity 005d63c0): the old entity released, the
        // new one gets svFlags |= 0x10 and its number is the objective's entNum.
        Fn(0x0084c2c0, g =>
        {
            int index = g.ObjectiveIndexParam();
            uint obj = ObjectiveAddress(index);
            g.ObjectiveReleaseEntity(obj);
            uint ent = g.Scr_GetEntity(1);
            g.mem.U8(ent + GE.r_svFlags) |= 0x10;
            g.mem.I16(obj + GL.objective_t.entNum) = g.mem.I16(ent + GE.s_number);
        });
        // 0084c350 objective_clearentity(index) (Scr_Objective_ClearEntity 005d6470).
        Fn(0x0084c350, g =>
        {
            int index = g.ObjectiveIndexParam();
            g.ObjectiveReleaseEntity(ObjectiveAddress(index));
        });
        // 0084c3c0 objective_setvisibletoplayer(index, player) (005d6500): a non-client entity is the parameter error
        // "SetVisibleToPlayer called on non player entity\n" (index 0, t6mp 00bd6bbc); the player's bit of the
        // invisible mask is cleared.
        Fn(0x0084c3c0, g =>
        {
            int index = g.ObjectiveIndexParam();
            uint ent = g.Scr_GetEntity(1);
            if (g.mem.U32(ent + GE.client) == 0)
            {
                GscVm.Scr_ParamError(g.inst, 0, "SetVisibleToPlayer called on non player entity\n");
                return;
            }
            int number = g.mem.I32(ent + GE.s_number);
            g.mem.I32(ObjectiveMaskAddress(index) + (uint)((number >> 5) * 4)) &= ~(1 << (number & 0x1f));
        });
        // 0084c440 objective_setinvisibletoplayer(index, player) (005d65a0): no client test; the bit is set.
        Fn(0x0084c440, g =>
        {
            int index = g.ObjectiveIndexParam();
            uint ent = g.Scr_GetEntity(1);
            int number = g.mem.I32(ent + GE.s_number);
            g.mem.I32(ObjectiveMaskAddress(index) + (uint)((number >> 5) * 4)) |= 1 << (number & 0x1f);
        });
        // 0084c4a0 objective_setvisibletoall(index) (005d6620): both mask dwords 0.
        Fn(0x0084c4a0, g =>
        {
            int index = g.ObjectiveIndexParam();
            g.mem.I32(ObjectiveMaskAddress(index)) = 0;
            g.mem.I32(ObjectiveMaskAddress(index) + 4) = 0;
        });
        // 0084c4f0 objective_setinvisibletoall(index) (005d6690): both mask dwords -1.
        Fn(0x0084c4f0, g =>
        {
            int index = g.ObjectiveIndexParam();
            g.mem.I32(ObjectiveMaskAddress(index)) = -1;
            g.mem.I32(ObjectiveMaskAddress(index) + 4) = -1;
        });
        // 0084c780 objective_setsize(index, entity | width, height) (005d6a00): two parameters: the entity's bounds
        // (maxs - mins, x and y); else Scr_GetFloat(1), Scr_GetFloat(2).
        Fn(0x0084c780, g =>
        {
            int index = g.ObjectiveIndexParam();
            uint obj = ObjectiveAddress(index);
            if (GscVm.Scr_GetNumParam(g.inst) == 2)
            {
                uint ent = g.Scr_GetEntity(1);
                if (ent == 0)
                {
                    GscVm.Scr_ParamError(g.inst, 1, "Illegal entity parameter for Objective_SetSize.");
                    return;
                }
                uint mins = ent + (uint)GE.r_mins, maxs = ent + (uint)GE.r_maxs;
                g.mem.F32(obj + GL.objective_t.size) = g.mem.F32(maxs) - g.mem.F32(mins);
                g.mem.F32(obj + GL.objective_t.size + 4) = g.mem.F32(maxs + 4) - g.mem.F32(mins + 4);
                return;
            }
            g.mem.F32(obj + GL.objective_t.size) = (float)GscVm.Scr_GetFloat(g.inst, 1);
            g.mem.F32(obj + GL.objective_t.size + 4) = (float)GscVm.Scr_GetFloat(g.inst, 2);
        });
        // 0084c680 objective_setprogress(index, fraction) (005d6880): progress = clamp(fraction * 255) as a byte
        // (t6mp 0084c6c3..0084c71b: the product in x87 extended precision against 255, the rounded float stored;
        // a product <= 0 or NaN-free-nonpositive gives 0). cvttss2si truncation.
        Fn(0x0084c680, g =>
        {
            int index = g.ObjectiveIndexParam();
            uint obj = ObjectiveAddress(index);
            double extended = GscVm.Scr_GetFloat(g.inst, 1) * 255.0;
            float p = (float)extended;
            // fsubrp / fcompi / jb: the extended product - 255 below zero (or unordered) keeps p, else 255.
            float chosen = (extended - 255.0 < 0.0 || double.IsNaN(extended)) ? p : 255.0f;
            // xorps NegFloat / comiss(-p, 0) / jb: -p < 0 (or unordered) stores the chosen value, else 0.
            float negated = -p;
            g.mem.U8(obj + GL.objective_t.progress) = (negated < 0.0f || float.IsNaN(negated)) ? (byte)Cvtt(chosen) : (byte)0;
        });
        // 0085ac10 objective_setgamemodeflags(index, flags) (005d6920): the low byte at +0x2c.
        Fn(0x0085ac10, g =>
        {
            int index = g.ObjectiveIndexParam();
            g.mem.U8(ObjectiveAddress(index) + GL.objective_t.gamemodeFlags) = (byte)GscVm.Scr_GetInt(g.inst, 1);
        });
        // 0084c730 objective_getgamemodeflags(index) (005d6990): the byte, as an int.
        Fn(0x0084c730, g =>
        {
            int index = g.ObjectiveIndexParam();
            GscVm.Scr_AddInt(g.inst, g.mem.U8(ObjectiveAddress(index) + GL.objective_t.gamemodeFlags));
        });
        // 0084c540 objective_setplayerusing(index, player) (005d66f0): a non-client entity is the same parameter error
        // as setvisibletoplayer; the player's bit of clientUseMask (+0x28 + (n >> 5) * 4) is set.
        Fn(0x0084c540, g =>
        {
            int index = g.ObjectiveIndexParam();
            uint ent = g.Scr_GetEntity(1);
            if (g.mem.U32(ent + GE.client) == 0)
            {
                GscVm.Scr_ParamError(g.inst, 0, "SetVisibleToPlayer called on non player entity\n");
                return;
            }
            int number = g.mem.I32(ent + GE.s_number);
            g.mem.I32(ObjectiveAddress(index) + GL.objective_t.clientUseMask + (uint)((number >> 5) * 4)) |= 1 << (number & 0x1f);
        });
        // 0084c5c0 objective_clearplayerusing(index, player) (005d67a0): no client test; the bit is cleared.
        Fn(0x0084c5c0, g =>
        {
            int index = g.ObjectiveIndexParam();
            uint ent = g.Scr_GetEntity(1);
            int number = g.mem.I32(ent + GE.s_number);
            g.mem.I32(ObjectiveAddress(index) + GL.objective_t.clientUseMask + (uint)((number >> 5) * 4)) &= ~(1 << (number & 0x1f));
        });
        // 0084c630 objective_clearallusing(index) (005d6820): clientUseMask[0] = -1 (as retail writes it).
        Fn(0x0084c630, g =>
        {
            int index = g.ObjectiveIndexParam();
            g.mem.I32(ObjectiveAddress(index) + GL.objective_t.clientUseMask) = -1;
        });
        // 0085ac60 objective_team(index, team) (GScr_Objective_Team 005d6af0): Scr_GetTeam 00617b30 into the byte +0x2e.
        Fn(0x0085ac60, g =>
        {
            int index = g.ObjectiveIndexParam();
            g.mem.U8(ObjectiveAddress(index) + GL.objective_t.teamNum) = (byte)g.Scr_GetTeam(1);
        });
        // 0085acb0 objective_visibleteams(index, mask) (GScr_Objective_VisibleTeams 005d6b60): the low word at +0x24.
        Fn(0x0085acb0, g =>
        {
            int index = g.ObjectiveIndexParam();
            g.mem.U16(ObjectiveAddress(index) + GL.objective_t.teamMask) = (ushort)GscVm.Scr_GetInt(g.inst, 1);
        });
    }

    // ===== t6mp 0084be90: SetObjectiveIcon(objective) (server 005d5dd0) =====
    // The icon name is parameter 1 (Scr_GetString): a character outside 0x20..0x7e is the parameter error "Illegal
    // character '%c'(ascii %i) in objective icon name: %s\n" (index 3); a name of 0x40 or more characters "Objective
    // icon name is too long (> %i): %s\n" (index 3, 0x3f); the icon is G_MaterialIndex (005acf10) of the name.
    void SetObjectiveIcon(uint objective)
    {
        string name = S(GscVm.Scr_GetString(inst, 1));
        int length = 0;
        while (length < name.Length)
        {
            sbyte c = (sbyte)name[length];
            if (c <= 0x1f || c >= 0x7f)
                GscVm.Scr_ParamError(inst, 3,
                    $"Illegal character '{(char)(byte)c}'(ascii {(byte)c}) in objective icon name: {name}\n");
            ++length;
        }
        if (length >= 0x40)
            GscVm.Scr_ParamError(inst, 3, $"Objective icon name is too long (> {0x3f}): {name}\n");
        mem.I32(objective + GL.objective_t.icon) = G_MaterialIndex(name);
    }
}
