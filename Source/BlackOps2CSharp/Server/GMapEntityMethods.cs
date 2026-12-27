using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Entity script methods the maps' own scripts call at level start (g_scr_main_mp): the bots' target flag, the moving
// platform flag, the path links a DYNAMICPATH mover cuts (disconnectpaths / connectpaths, GPathDisconnect.cs) and the
// entities in a box (gettouchingvolume).
// ============================================================================

internal sealed partial class T6ServerGame
{
    void RegisterMapEntityMethods()
    {
        Method(0x00849520, (g, e) => g.ScriptEnt_AllowBotTargetting(e));
        Method(0x00843070, (g, e) => g.ScriptEnt_SetMovingPlatformEnabled(e));
        Method(0x008430d0, (g, e) => g.ScriptEnt_IsMovingPlatform(e));
        Method(0x0084b6a0, (g, e) => g.ScriptEnt_DisconnectPaths(e));
        Method(0x0084b720, (g, e) => g.ScriptEnt_ConnectPaths(e));
        Method(0x00453120, (g, e) => g.ScriptEnt_SetCheapFlag(e));
        Fn(0x00849ce0, g => g.GScr_GetTouchingVolume());
        Fn(0x0084e170, g => g.GScr_GroundTrace());
    }

    // ===== t6mp 0084e170: groundtrace(start, end, includePlayers, ignoreEntity [, noSolidClip [, noCharacters]]) =====
    // bullettrace (0085ad00) with the masks 0x280ecb3 / 0x806cb3 (without players): the same parameter handling (a set fifth
    // parameter of exactly five clears bit 0x20, a set sixth of exactly six bit 0x10), G_LocationalTrace (004a25f0) and
    // the same result array (fraction, position, entity, normal, surfacetype).
    void GScr_GroundTrace()
    {
        Span<float> start = stackalloc float[3], end = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, start);                                                    // 0084e196 006be970
        GscVm.Scr_GetVector(inst, 1, end);                                                      // 0084e1a4
        uint mask = GscVm.Scr_GetInt(inst, 2) == 0 ? 0x806cb3u : 0x280ecb3u;                    // 0084e1ad..0084e1b9
        int pass = ParamEntityNumberOrNone(3);                                                  // 0084e1be..0084e1e7
        uint count = GscVm.Scr_GetNumParam(inst);
        if (count == 5 && GscVm.Scr_GetInt(inst, 4) != 0)
            mask &= 0xffffffdf;                                                                 // 0084e20b
        if (count == 6 && GscVm.Scr_GetInt(inst, 5) != 0)
            mask &= 0xffffffef;                                                                 // 0084e22d
        T6Trace trace = G_LocationalTrace(V3(start), V3(end), pass, mask);                      // 0084e245 004a25f0
        AddTraceResult(V3(start), V3(end), trace, withEntity: true);                            // 0084e24c..0084e44f
    }

    // ===== t6mp 00849ce0: gettouchingvolume(origin, mins, maxs) =====
    // An array of the entities in use whose sector links meet the box origin + mins .. origin + maxs, made at least as
    // tall as its widest side (00466c90), with the contents mask 0xbfa3fff7 (SV_AreaEntities 005ea190, at most 0x400).
    void GScr_GetTouchingVolume()
    {
        Span<float> origin = stackalloc float[3], mins = stackalloc float[3], maxs = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, origin);                                                   // 00849cf5 006be970
        GscVm.Scr_GetVector(inst, 1, mins);                                                     // 00849d03
        GscVm.Scr_GetVector(inst, 2, maxs);                                                     // 00849d11
        GscVm.Scr_MakeArray(inst);                                                              // 00849d18 0049e5e0
        foreach (int number in TouchingVolume(origin, mins, maxs))
        {
            Scr_AddEntity(T6GameMemory.Ent(number));                                            // 00849ddc 006a4790
            GscVm.Scr_AddArray(inst);                                                           // 00849de3 00502320
        }
    }

    /// <summary>The entity numbers gettouchingvolume returns (00849d1d..00849dd7), in the order of the sector walk.</summary>
    internal List<int> TouchingVolume(ReadOnlySpan<float> origin, Span<float> mins, Span<float> maxs)
    {
        for (int i = 0; i < 3; ++i)
        {
            mins[i] = origin[i] + mins[i];                                                      // 00849d1d..00849d8d
            maxs[i] = maxs[i] + origin[i];
        }
        MakeBoxTallEnough(mins, maxs);                                                          // 00849d93 00466c90
        List<int> list = SV_AreaEntities(mins, maxs, unchecked((int)0xbfa3fff7), 0x400);        // 00849db1 005ea190
        list.RemoveAll(number => mem.U8(T6GameMemory.Ent(number) + GE.r_inuse) == 0);           // 00849dd0
        return list;
    }

    // ===== t6mp 00849520: allowbottargetting(allow) =====
    // flags bit 0x20 is "the bots do not target this entity": cleared by a true parameter, set by a false one.
    void ScriptEnt_AllowBotTargetting(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 0084952b 0057df30
        if (GscVm.Scr_GetInt(inst, 0) != 0)                                                     // 00849536 004e5920
            mem.I32(ent + GE.flags) &= unchecked((int)0xffffffdf);
        else
            mem.I32(ent + GE.flags) |= 0x20;
    }

    // ===== t6mp 00843070: setmovingplatformenabled(enabled) =====
    // s.lerp.eFlags2 bit 31 (a class other than an entity is the object error "not an entity").
    void ScriptEnt_SetMovingPlatformEnabled(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        uint eFlags2 = ent + (uint)(GE.s_lerp + GL.LerpEntityState.eFlags2);
        if (GscVm.Scr_GetInt(inst, 0) != 0)                                                     // 008430a4 004e5920
            mem.U32(eFlags2) |= 0x80000000;
        else
            mem.U32(eFlags2) &= 0x7fffffff;
    }

    // ===== t6mp 00453120: setcheapflag(cheap) =====
    // s.lerp.eFlags bit 0x2000; a class other than an entity is the object error "not an entity" and nothing else.
    void ScriptEnt_SetCheapFlag(scr_entref_t entref)
    {
        if (entref.classnum != 0)
        {
            GscVm.Scr_ObjectError(inst, "not an entity");                                       // 00453164 006303e0
            return;
        }
        uint ent = T6GameMemory.Ent(entref.entnum);
        if (GscVm.Scr_GetInt(inst, 0) != 0)                                                     // 0045313f 004e5920
            mem.I32(ent + GE.s_eFlags) |= 0x2000;
        else
            mem.I32(ent + GE.s_eFlags) &= unchecked((int)0xffffdfff);
    }

    // ===== t6mp 008430d0: ismovingplatform() =====
    // The bit as it stands in the word: 0, or 0x80000000 as an int.
    void ScriptEnt_IsMovingPlatform(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        GscVm.Scr_AddInt(inst, unchecked((int)(mem.U32(ent + (uint)(GE.s_lerp + GL.LerpEntityState.eFlags2)) & 0x80000000)));   // 0084310a 00523b50
    }

    // ===== t6mp 0084b6a0: disconnectpaths() =====
    // An entity without flags 0x800 is a script error (a script_brushmodel: "must have DYNAMICPATH set"); else its
    // links are cut (0056ad90) and the bots' paths checked (00502c10).
    void ScriptEnt_DisconnectPaths(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 0084b6ab 0057df30
        if ((mem.I32(ent + GE.flags) & 0x800) == 0)                                             // 0084b6b3 00585ca0
        {
            ushort classname = mem.U16(ent + GE.classname);
            if (classname == scr_const["script_brushmodel"])
                GscVm.Scr_Error(inst, "script_brushmodel must have DYNAMICPATH set to disconnect paths", false);   // 0084b6d6
            GscVm.Scr_Error(inst, $"entity of type '{S(sl.SL_ConvertToString(classname))}' cannot disconnect paths.\n \n ", false);   // 0084b6fe
        }
        Path_DisconnectPathsForEntity(ent);                                                     // 0084b707 0056ad90
        Bot_CheckPathsAfterDisconnect();                                                        // 0084b710 00502c10
    }

    // ===== t6mp 0084b720: connectpaths() =====
    void ScriptEnt_ConnectPaths(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        if ((mem.I32(ent + GE.flags) & 0x800) == 0)
        {
            ushort classname = mem.U16(ent + GE.classname);
            if (classname == scr_const["script_brushmodel"])
                GscVm.Scr_Error(inst, "script_brushmodel must have DYNAMICPATH set to connect paths", false);      // 0084b756
            GscVm.Scr_Error(inst, $"entity of type '{S(sl.SL_ConvertToString(classname))}' cannot connect paths \n\n", false);   // 0084b77e
        }
        Path_ConnectPathsForEntity(ent);                                                        // 0084b787 006f6f70
    }
}
