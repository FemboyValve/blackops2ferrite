using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// g_trigger_mp / g_scr_mover / sv_game: brush-model entities. The entity's brush model index (its "model" spawn var
// "*n") selects a cmodel of the level's clipMap_t; triggers take its bounds and contents. Touch handling
// (G_DoTouchTriggers and the entityHandlers) is implemented in GTouch.cs.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ===== t6mp 0068ca10: SV_SetBrushModel(ent) (server 0068c240) =====
    // cmodels[brushmodel] (cmodels[0], the world model, when out of range): mins / maxs into r, bmodel = 1, contents =
    // the leaf's terrain | brush contents; a server DObj's bounds widen them (svFlags & 4: G6, script_model only); then
    // SV_LinkEntity.
    bool SV_SetBrushModel(uint ent)
    {
        XMemory m = Database.Memory;
        LoadedZone zone = Database.LevelZone ?? throw Trap(0x0068ca10, "SV_SetBrushModel: no level zone");
        XAssetEntry[] clipMaps = [.. zone.OfType(XAssetType.ClipMapPvs), .. zone.OfType(XAssetType.ClipMap)];
        uint clipMap = clipMaps[0].Header;
        uint numSubModels = m.U32(clipMap + L.clipMap_t.numSubModels);
        uint cmodels = m.U32(clipMap + L.clipMap_t.cmodels);
        uint index = (uint)mem.I16(ent + (uint)(GL.gentity_t.s + GL.entityState_s.index)) & 0xffff;
        if (index >= numSubModels)
            index = 0;
        uint cm = cmodels + index * (uint)L.cmodel_t.Size;
        for (uint i = 0; i < 12; i += 4)
        {
            mem.U32(ent + GE.r_mins + i) = m.U32(cm + L.cmodel_t.mins + i);
            mem.U32(ent + GE.r_maxs + i) = m.U32(cm + L.cmodel_t.maxs + i);
        }
        mem.U8(ent + (uint)(GL.gentity_t.r + GL.entityShared_t.bmodel)) = 1;
        mem.I32(ent + GE.r_contents) = m.I32(cm + L.cmodel_t.leaf + L.cLeaf_s.terrainContents)
                                       | m.I32(cm + L.cmodel_t.leaf + L.cLeaf_s.brushContents);
        if ((mem.U8(ent + GE.r_svFlags) & 4) != 0)
            PortOmitted(0x00600f60, "DObj bounds in SV_SetBrushModel", "server DObjs are G6");
        // 0068cb97: the entity is linked here. A spawn function that does not link again (SP_trigger_hurt) relies on it:
        // without it a trigger_hurt is in no sector and never touches anyone.
        SV_LinkEntity(ent);                                                                     // 004090a0
        return true;
    }

    // ===== t6mp ?: InitSentientTrigger(self) (server 005fe3a0) =====
    void InitSentientTrigger(uint self)
    {
        uint flags = (uint)mem.I32(self + GE.spawnflags);
        int contents = 0;
        if ((flags & 8) == 0)
            contents = 0x40000000;
        if ((flags & 1) != 0)
            contents |= 0x40000;
        if ((flags & 2) != 0)
            contents |= 0x80000;
        if ((flags & 4) != 0)
            contents |= 0x100000;
        if ((flags & 0x10) != 0)
            contents |= 8;
        mem.I32(self + GE.r_contents) = contents;
    }

    // ===== t6mp ?: InitTrigger(self) (server 005fe310) =====
    // The brush model (else "Killing trigger at (%f %f %f) because the brush model is invalid.", the entity freed);
    // eFlags |= 1; contents 0x405c0008; svFlags 1; a trigger without a model gets eFlags |= 0x20.
    bool InitTrigger(uint self)
    {
        if (!SV_SetBrushModel(self))
        {
            float[] o = ReadVec(self + GE.s_pos + (uint)GL.trajectory_t.trBase);
            Com_Printf(1, $"Killing trigger at ({o[0]:F6} {o[1]:F6} {o[2]:F6}) because the brush model is invalid.\n");
            G_FreeEntity(self);
            return false;
        }
        mem.I32(self + GE.s_eFlags) |= 1;
        mem.I32(self + GE.r_contents) = 0x405c0008;
        mem.U8(self + GE.r_svFlags) = 1;
        if (mem.U16(self + GE.model) == 0)
            mem.I32(self + GE.s_eFlags) |= 0x20;
        return true;
    }

    // "wait" <= 0 (present) makes the trigger fire once (spawnflags |= 0x40).
    void TriggerWait(uint self)
    {
        if (G_SpawnString("wait", "", out string? wait) && (float)Atof(wait!) <= 0.0f)
            mem.I32(self + GE.spawnflags) |= 0x40;
    }

    // ===== t6mp 0054c7d0: SP_trigger_multiple (server 005fe440) =====
    void SP_trigger_multiple(uint self)
    {
        if ((mem.I32(self + GE.spawnflags) & 0x80) != 0)
        {
            G_FreeEntity(self);
            return;
        }
        mem.U8(self + GE.handler) = 4;
        if (spawnVarsValid)
            TriggerWait(self);
        if (InitTrigger(self))
        {
            InitSentientTrigger(self);
            SV_LinkEntity(self);
        }
    }

    // ===== t6mp 0056ccc0: SP_trigger_once (server 005feeb0) =====
    void SP_trigger_once(uint self)
    {
        if ((sbyte)mem.I32(self + GE.spawnflags) < 0)
        {
            G_FreeEntity(self);
            return;
        }
        mem.I32(self + GE.spawnflags) |= 0x40;
        mem.U8(self + GE.handler) = 4;
        if (InitTrigger(self))
        {
            InitSentientTrigger(self);
            SV_LinkEntity(self);
        }
    }

    // ===== t6mp 0061e500: SP_trigger_hurt (server 005fee60) =====
    void SP_trigger_hurt(uint self)
    {
        if (!InitTrigger(self))
            return;
        if (mem.I32(self + (uint)GL.gentity_t.damage) == 0)
            mem.I32(self + (uint)GL.gentity_t.damage) = 5;
        mem.I32(self + GE.r_contents) = 0x405c0008;
        mem.U8(self + GE.handler) = (byte)(6 - ((mem.I32(self + GE.spawnflags) & 1) != 0 ? 1 : 0));
    }

    // ===== t6mp 00426340: SP_trigger_lookat (server 005ff910) =====
    void SP_trigger_lookat(uint self)
    {
        if (!SV_SetBrushModel(self))
        {
            G_FreeEntity(self);
            return;
        }
        mem.I32(self + GE.s_eFlags) |= 1;
        mem.U8(self + GE.r_svFlags) = 1;
        mem.I32(self + GE.r_contents) = 0x20000000;
        if (mem.U16(self + GE.model) == 0)
            mem.I32(self + GE.s_eFlags) |= 0x20;
        SV_LinkEntity(self);
    }

    // ===== t6mp ?: init_trigger_radius(ent, radius, height) (server 005fe4e0) =====
    // mins (-r, -r, 0), maxs (r, r, height), svFlags 0x21, InitSentientTrigger, contents |= 0x200000, then the
    // trigger's use fields reset (+0x238 = 0x3ff, +0x23c = 0x3f, s.hintString +0xa0 = 0, +0xf6 = 0xff,
    // s.otherEntityNum +0xde = 0x3ff).
    void init_trigger_radius(uint ent, float radius, float height)
    {
        WriteVec(ent + GE.r_mins, [-radius, -radius, 0.0f]);
        WriteVec(ent + GE.r_maxs, [radius, radius, height]);
        mem.U8(ent + GE.r_svFlags) = 0x21;
        InitSentientTrigger(ent);
        mem.I32(ent + GE.r_contents) |= 0x200000;
        mem.I32(ent + 0x238) = 0x3ff;
        mem.U8(ent + 0x23c) = 0x3f;
        mem.I32(ent + 0xa0) = 0;
        mem.U8(ent + 0xf6) = 0xff;
        mem.U16(ent + 0xde) = 0x3ff;
    }

    // ===== t6mp 00666c10: SP_trigger_radius (server 005fe570) =====
    void SP_trigger_radius(uint self)
    {
        float radius, height;
        if (!spawnVarsValid)
        {
            // 00666cef..00666d29: ordinary GSC spawn parameters; no clamp.
            if (GscVm.Scr_GetNumParam(inst) < 5)
                GscVm.Scr_Error(inst,
                    "USAGE: spawn( \"trigger_radius\", <origin>, <spawnflags>, <radius>, <height> )", false);
            radius = (float)GscVm.Scr_GetFloat(inst, 3);
            height = (float)GscVm.Scr_GetFloat(inst, 4);
        }
        else
        {
            bool hasRadius = G_SpawnString("radius", "", out string? r);
            radius = (float)Atof(r!);
            if (!hasRadius)
            {
                float[] o = ReadVec(self + GE.r_currentOrigin);
                throw Com_Error(1, $"radius not specified for trigger_radius at ({o[0]:g} {o[1]:g} {o[2]:g})");
            }
            bool hasHeight = G_SpawnString("height", "", out string? h);
            height = (float)Atof(h!);
            if (!hasHeight)
            {
                float[] o = ReadVec(self + GE.r_currentOrigin);
                throw Com_Error(1, $"height not specified for trigger_radius at ({o[0]:g} {o[1]:g} {o[2]:g})");
            }
        }
        init_trigger_radius(self, radius, height);
        mem.U8(self + GE.handler) = 4;
        if (spawnVarsValid)
            TriggerWait(self);
        SV_LinkEntity(self);
    }

    // ===== t6mp 00664aa0: SP_trigger_disk =====
    // A BSP-only trigger: the "radius" key is required (the error names trigger_radius, as retail's text does); spawnflag
    // 0x80 frees it. A cylinder of radius + 64 that spans -100000..100000 in height, svFlags 0x41, handler 4.
    void SP_trigger_disk(uint self)
    {
        bool hasRadius = G_SpawnString("radius", "", out string? r);                           // 00664ab7 0049f2c0
        float radius = (float)Atof(r!);
        if (!hasRadius)
        {
            float[] o = ReadVec(self + GE.r_currentOrigin);
            throw Com_Error(1, $"radius not specified for trigger_radius at ({o[0]:g} {o[1]:g} {o[2]:g})");   // 00664b03 004ecfd0
        }
        if ((mem.I32(self + GE.spawnflags) & 0x80) != 0)
        {
            G_FreeEntity(self);                                                                 // 00664b15 0069a630
            return;
        }
        radius += 64.0f;                                                                        // 00664b27 (bee5d8)
        mem.U8(self + GE.handler) = 4;                                                          // 00664b32
        WriteVec(self + GE.r_mins, [-radius, -radius, -100000.0f]);                             // c621cc
        WriteVec(self + GE.r_maxs, [radius, radius, 100000.0f]);                                // bf7c64
        mem.U8(self + GE.r_svFlags) = 0x41;                                                     // 00664b86
        if (spawnVarsValid)
            TriggerWait(self);                                                                  // 00664b91..00664bb7
        InitSentientTrigger(self);                                                              // 00664bbf 0044a890
        SV_LinkEntity(self);                                                                    // 00664bc5 004090a0
    }

    // ===== t6mp 0085d630: the box trigger's bounds and use fields (half extents in eax, the entity in edx) =====
    // mins = -half, maxs = half, svFlags 1, InitSentientTrigger, contents |= 0x200000 and the use fields reset as
    // init_trigger_radius does.
    void init_trigger_box(uint ent, float halfWidth, float halfLength, float halfHeight)
    {
        WriteVec(ent + GE.r_maxs, [halfWidth, halfLength, halfHeight]);
        WriteVec(ent + GE.r_mins, [-halfWidth, -halfLength, -halfHeight]);
        mem.U8(ent + GE.r_svFlags) = 1;                                                         // 0085d682
        InitSentientTrigger(ent);                                                               // 0085d689 0044a890
        mem.I32(ent + GE.r_contents) |= 0x200000;
        mem.I32(ent + 0x238) = 0x3ff;
        mem.U8(ent + 0x23c) = 0x3f;
        mem.I32(ent + 0xa0) = 0;
        mem.U8(ent + 0xf6) = 0xff;
        mem.U16(ent + 0xde) = 0x3ff;
    }

    // ===== t6mp 0044e880: SP_trigger_box =====
    // From the map: the "width", "length" and "height" keys are all required. From script: spawn("trigger_box", origin,
    // spawnflags, width, length, height) (the count test is `< 5`, as retail's). The box is half of each around the origin.
    void SP_trigger_box(uint self)
    {
        float width, length, height;
        if (spawnVarsValid)
        {
            float Required(string key)
            {
                bool has = G_SpawnString(key, "", out string? text);                            // 0049f2c0
                float value = (float)Atof(text!);
                if (!has)
                {
                    float[] o = ReadVec(self + GE.r_currentOrigin);
                    throw Com_Error(1, $"{key} not specified for trigger_box at ({o[0]:g} {o[1]:g} {o[2]:g})");   // 004ecfd0
                }
                return value;
            }
            width = Required("width") * 0.5f;                                                   // 0044e8a9, 0044e9c7 (0.5 at bd2234)
            length = Required("length") * 0.5f;                                                 // 0044e909
            height = Required("height") * 0.5f;                                                 // 0044e969
        }
        else
        {
            if (GscVm.Scr_GetNumParam(inst) < 5)
                GscVm.Scr_Error(inst, "USAGE: spawn( \"trigger_box\", <origin>, <spawnflags>, <width>, <length>, <height> )", false);   // 0044ea0b
            width = (float)(GscVm.Scr_GetFloat(inst, 3) * 0.5f);                                // 0044ea17 00581e50
            length = (float)(GscVm.Scr_GetFloat(inst, 4) * 0.5f);
            height = (float)(GscVm.Scr_GetFloat(inst, 5) * 0.5f);
        }
        init_trigger_box(self, width, length, height);                                          // 0044ea55 0085d630
        mem.U8(self + GE.handler) = 4;                                                          // 0044ea5a
        if (spawnVarsValid)
            TriggerWait(self);                                                                  // 0044ea65..0044ea8b
        SV_LinkEntity(self);                                                                    // 0044ea93 004090a0
    }

    // ===== t6mp 0051e100: SP_trigger_box_use =====
    // SP_trigger_box, then the classname becomes scr_const.trigger_box (024e56cc) and the handler 0x16 (the use trigger's).
    void SP_trigger_box_use(uint self)
    {
        SP_trigger_box(self);                                                                   // 0051e10c 0044e880
        sl.Scr_SetString(ref mem.U16(self + GE.classname), scr_const["trigger_box"]);           // 0051e111..0051e162
        mem.U8(self + GE.handler) = 0x16;                                                       // 0051e167
    }

    // ===== t6mp 00544ae0: SP_trigger_ik_playerclip_terrain =====
    // Handler 0x1d (its touch flags the players inside, GTouch.cs); the brush model, else the entity is freed with no message;
    // then as InitTrigger: eFlags |= 1 (| 0x20 without a model), svFlags 1, contents 0x405c0008, linked.
    void SP_trigger_ik_playerclip_terrain(uint self)
    {
        mem.U8(self + GE.handler) = 0x1d;                                                       // 00544ae6
        if (!SV_SetBrushModel(self))                                                            // 00544aed 0068ca10
        {
            G_FreeEntity(self);                                                                 // 00544afa 0069a630
            return;
        }
        mem.I32(self + GE.s_eFlags) |= 1;                                                       // 00544b09
        mem.U8(self + GE.r_svFlags) = 1;                                                        // 00544b14
        mem.I32(self + GE.r_contents) = 0x405c0008;                                             // 00544b1d
        if (mem.U16(self + GE.model) == 0)
            mem.I32(self + GE.s_eFlags) |= 0x20;                                                // 00544b29
        SV_LinkEntity(self);                                                                    // 00544b30 004090a0
    }

    // ===== t6mp 006bd3b0 / t6zm 004d8950: SP_trigger_radius_use =====
    // The multiplayer client routine has fixed 128/96 bounds, including when spawned by script. The Zombies build (t6zm
    // 004d8950, the recovered server 005fe730's Zombies arm) takes the bounds from the map's "radius" / "height" (72 / 96
    // when absent) or from a script spawn's parameters 3 and 4 (72 / 96 when not passed), then raises them to at least 72
    // (00bce780) and 96 (00c296f8). Handler 22 has no touch and an empty use body; script useby and Player_UseEntity send
    // the trigger notification before invoking that body.
    void SP_trigger_radius_use(uint self)
    {
        float radius = 128.0f, height = 96.0f;
        if ((env_.SessionModeState() & 0x10) != 0)
        {
            if (spawnVarsValid)
            {
                if (!G_SpawnFloat("radius", "", out radius))                                    // 004d8988 00692c90
                    radius = 72.0f;
                if (!G_SpawnFloat("height", "", out height))
                    height = 96.0f;
            }
            else
            {
                radius = GscVm.Scr_GetNumParam(inst) < 4 ? 72.0f : (float)GscVm.Scr_GetFloat(inst, 3);   // 004d89d0 004c4ad0
                height = GscVm.Scr_GetNumParam(inst) < 5 ? 96.0f : (float)GscVm.Scr_GetFloat(inst, 4);
            }
            if (!(radius - 72.0f >= 0.0f))                                                      // 004d8a44 comiss; jae
                radius = 72.0f;
            if (!(height - 96.0f >= 0.0f))
                height = 96.0f;
        }
        init_trigger_radius(self, radius, height);
        mem.U8(self + GE.handler) = 0x16;
        SV_LinkEntity(self);
    }

    // ===== t6mp 0051a3e0 -> 00837da0: trigger_use_touch / trigger_use_shared (server 005b6b00) =====
    // The brush model (else the entity freed); contents 0x200000; +0x23c = 0x3f; s.otherEntityNum 0x3ff; linked;
    // +0x238 = 0x3ff; stationary at currentOrigin; eFlags |= 1 (| 0x20 without a model); svFlags 1; handler 0x16;
    // s.hintString 3 or the "cursorhint" (HINT_INHERIT: -1, else the index 1..6 of hintStrings); +0xf6 (s.scale) 0xff
    // or, for a "hintstring", its index among configstrings 0x188..0x1e7 (set into the first empty slot; 96 max).
    static readonly string[] s_hintStrings =
        ["", "HINT_NOICON", "HINT_SEAT", "HINT_ACTIVATE", "HINT_HEALTH", "HINT_SPECTATOR", "HINT_TEAMPOT"];

    void SP_trigger_use(uint self)
    {
        if (!SV_SetBrushModel(self))
        {
            G_FreeEntity(self);
            return;
        }
        mem.I32(self + GE.r_contents) = 0x200000;
        mem.U8(self + 0x23c) = 0x3f;
        mem.U16(self + 0xde) = 0x3ff;
        SV_LinkEntity(self);
        mem.I32(self + 0x238) = 0x3ff;
        mem.U8(self + GE.s_pos) = 0;
        WriteVec(self + GE.s_pos + (uint)GL.trajectory_t.trBase, ReadVec(self + GE.r_currentOrigin));
        mem.I32(self + GE.s_eFlags) |= 1;
        mem.U8(self + GE.r_svFlags) = 1;
        if (mem.U16(self + GE.model) == 0)
            mem.I32(self + GE.s_eFlags) |= 0x20;
        mem.U8(self + GE.handler) = 0x16;
        mem.I32(self + 0xa0) = 3;
        if (G_SpawnString("cursorhint", "", out string? cursor))
        {
            if (string.Equals(cursor, "HINT_INHERIT", StringComparison.OrdinalIgnoreCase))
                mem.I32(self + 0xa0) = -1;
            else
            {
                for (int i = 1; i < 7; ++i)
                {
                    if (string.Equals(cursor, s_hintStrings[i], StringComparison.OrdinalIgnoreCase))
                    {
                        mem.I32(self + 0xa0) = i;
                        break;
                    }
                }
            }
        }
        mem.U8(self + 0xf6) = 0xff;
        if (G_SpawnString("hintstring", "", out string? hint))
        {
            int slot = 0;
            for (; slot < 0x60; ++slot)
            {
                string existing = SV_GetConfigstring(0x188 + slot);
                if (existing.Length == 0)
                {
                    SV_SetConfigstring(0x188 + slot, hint);
                    break;
                }
                if (string.Equals(existing, hint, StringComparison.OrdinalIgnoreCase))
                    break;
            }
            if (slot == 0x60)
                throw Com_Error(1, "Too many different hintstring key values on trigger_use entities. Max allowed is 96 different strings");
            mem.U8(self + 0xf6) = (byte)slot;
        }
    }

    // ===== t6mp 006c3090: SP_script_brushmodel (server 005f1320) =====
    void SP_script_brushmodel(uint self)
    {
        if (!SV_SetBrushModel(self))
        {
            float[] o = ReadVec(self + GE.s_pos + (uint)GL.trajectory_t.trBase);
            Com_Printf(1, $"Killing script_brushmodel at ({o[0]:F6} {o[1]:F6} {o[2]:F6}) because the brush model is invalid.\n");
            G_FreeEntity(self);
            return;
        }
        InitScriptMover(self);
        SV_LinkEntity(self);
        if ((mem.I32(self + GE.spawnflags) & 1) != 0)
            mem.I32(self + GE.flags) |= 0x40000800;
    }
}
