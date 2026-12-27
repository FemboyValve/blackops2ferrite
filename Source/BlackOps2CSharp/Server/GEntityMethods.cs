using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Entity script methods of g_scr_main_mp / g_scr_entity (the simple ones: identity, origin, contents, owner, per-client
// visibility, velocity, delete). Each is transcribed from its t6mp handler; the address is in the registration.
// ============================================================================

internal sealed partial class T6ServerGame
{
    void RegisterEntityMethods()
    {
        Method(0x0084a5d0, (g, e) => g.ScriptEnt_Delete(e));
        Method(0x0084be40, (g, e) => GscVm.Scr_AddInt(g.inst, g.mem.I32(g.EntityOfEntref(e) + GE.s_number)));        // getentitynumber
        Method(0x0084be60, (g, e) => GscVm.Scr_AddInt(g.inst, g.mem.I16(g.EntityOfEntref(e) + GE.s_eType)));        // getentitytype
        Method(0x00849590, (g, e) => g.ScriptEnt_PushVec(g.EntityOfEntref(e) + GE.r_currentOrigin));                  // getorigin
        Method(0x00849600, (g, e) => g.ScriptEnt_PushVec(g.EntityOfEntref(e) + GE.r_mins));                           // getmins
        Method(0x00849620, (g, e) => g.ScriptEnt_PushVec(g.EntityOfEntref(e) + GE.r_maxs));                           // getmaxs
        Method(0x00849640, (g, e) => g.ScriptEnt_PushVec(g.EntityOfEntref(e) + (uint)(GL.gentity_t.r + GL.entityShared_t.absmin)));   // getabsmins
        Method(0x00849660, (g, e) => g.ScriptEnt_PushVec(g.EntityOfEntref(e) + (uint)(GL.gentity_t.r + GL.entityShared_t.absmax)));   // getabsmaxs
        Method(0x0084ae30, (g, e) => g.ScriptEnt_SetContents(e));
        Method(0x0069f8d0, (g, e) => g.ScriptEnt_SetOwner(e));
        Method(0x0069e4a0, (g, e) => g.ScriptEnt_SetCanDamage(e));
        Method(0x00849280, (g, e) => g.mem.U32(g.EntityOfEntref(e) + (uint)(GL.gentity_t.s + GL.entityState_s.clientMask)) = 0);            // setvisibletoall
        Method(0x008492e0, (g, e) => g.mem.U32(g.EntityOfEntref(e) + (uint)(GL.gentity_t.s + GL.entityState_s.clientMask)) = 0xffffffffu);  // setinvisibletoall
        Method(0x008491c0, (g, e) => g.ScriptEnt_SetClientVisibility(e, visible: true));
        Method(0x00849200, (g, e) => g.ScriptEnt_SetClientVisibility(e, visible: false));
        Method(0x0084ab80, (g, e) => g.ScriptEnt_GetVelocity(e));
        Method(0x00853010, (g, e) => g.ScriptEnt_PlaceSpawnPoint(e));
        Fn(0x0084cb70, g => g.GScr_PositionWouldTelefrag());
        Method(0x0084f930, (g, e) => g.GScr_Detonate(e));
        RegisterMapEntityMethods();                                                      // GMapEntityMethods.cs
        RegisterStreakScriptBuiltins();
        RegisterRankedBuiltinsA();
        RegisterRankedBuiltinsB();
    }

    // ---- ranked missing builtins, second batch ----

    void RegisterRankedBuiltinsB()
    {
        Method(0x00673ac0, (g, e) => g.ScriptEnt_MissileSetTarget(e));
        Method(0x00842ef0, (g, e) => g.ScriptEnt_Launch(e));
        // 0084fb60 sightconetrace / 0084fb40 damageconetrace: one routine (0084fa20) with the content masks 0x3801 / 0x802013.
        Method(0x0084fb60, (g, e) => g.ScriptEnt_ConeTrace(e, 0x3801));
        Method(0x0084fb40, (g, e) => g.ScriptEnt_ConeTrace(e, 0x802013));
    }

    // ===== t6mp 00673ac0: missile_settarget(target [, offset]) =====
    // The entity's classname must be "rocket". The missile's target handle (+0x28c) becomes the entity, or none for
    // undefined; its target offset (+0x268) the vector, or zero without one.
    void ScriptEnt_MissileSetTarget(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 00673acc 0057df30
        uint target = (int)GscVm.Scr_GetType(inst, 0) == 0 ? 0 : SpawnScrGetEntity(0);          // 00673ad7 006d63a0, 00673ae9 00443170
        if (mem.U16(ent + GE.classname) != scr_const["rocket"])
            GscVm.Scr_Error(inst, $"Entity {mem.I32(ent + GE.s_number)} is not a rocket\n", false);   // 00673b18 005bf5e0
        EntHandle_SetEnt(ent + 0x28c, target);                                                  // 00673b27 004b6280
        Span<float> offset = stackalloc float[3];
        if (GscVm.Scr_GetNumParam(inst) > 1)
            GscVm.Scr_GetVector(inst, 1, offset);                                               // 00673b46 006be970
        for (uint i = 0; i < 3; ++i)
            mem.F32(ent + 0x268 + i * 4) = offset[(int)i];                                      // 00673b55..00673b65
    }

    // ===== t6mp 00842ef0: launch(velocity [, angularVelocity]) =====
    // The entity leaves script control on a gravity trajectory: s.pos is trType 6 from level.time with the velocity (the
    // base is kept); an angular velocity makes s.apos trType 3 from level.time. A velocity with an infinite or NaN
    // component is the script error. The byte at +0x16e is set; anything but a missile loses its contents and is relinked.
    void ScriptEnt_Launch(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        Span<float> velocity = stackalloc float[3], angular = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, velocity);                                                 // 00842f2c 006be970
        static bool NotFinite(float f) => (BitConverter.SingleToUInt32Bits(f) & 0x7f800000) == 0x7f800000;
        if (NotFinite(velocity[0]) || NotFinite(velocity[1]) || NotFinite(velocity[2]))
            GscVm.Scr_Error(inst, T6Printf.Format("invalid velocity parameter in launch command: %f %f %f",
                (double)velocity[0], (double)velocity[1], (double)velocity[2]), false);          // 00842fbb 005bf5e0
        mem.U8(ent + GE.s_pos + (uint)GL.trajectory_t.trType) = 6;                              // 00842fda
        mem.I32(ent + GE.s_pos + (uint)GL.trajectory_t.trTime) = level_time;                    // 00842fde
        for (uint i = 0; i < 3; ++i)
            mem.F32(ent + GE.s_pos + (uint)GL.trajectory_t.trDelta + i * 4) = velocity[(int)i]; // 00842fe3..00842fed
        if (GscVm.Scr_GetNumParam(inst) > 1)
        {
            GscVm.Scr_GetVector(inst, 1, angular);                                              // 00843008
            mem.U8(ent + GE.s_apos + (uint)GL.trajectory_t.trType) = 3;                         // 00843019
            mem.I32(ent + GE.s_apos + (uint)GL.trajectory_t.trTime) = level_time;               // 0084301d
            for (uint i = 0; i < 3; ++i)
                mem.F32(ent + GE.s_apos + (uint)GL.trajectory_t.trDelta + i * 4) = angular[(int)i];
        }
        mem.U8(ent + 0x16e) = 1;                                                                // 00843046
        if (mem.U16(ent + GE.s_eType) != 4)
        {
            mem.U32(ent + GE.r_contents) = 0;                                                   // 00843050
            SV_LinkEntity(ent);                                                                 // 0084305a 004090a0
        }
    }

    // ===== t6mp 0084fa20: sightconetrace / damageconetrace(position [, inflictor [, direction [, angle]]]) =====
    // CanDamage (00505330) of the entity from the position: the fraction of it the point can reach. With a direction the
    // test is limited to a cone of `angle` degrees (65 by default; cos through the CRT's cosf 00a74613); without one the
    // cosine is 1 and no cone is passed.
    void ScriptEnt_ConeTrace(scr_entref_t entref, uint contentMask)
    {
        uint ent = EntityOfEntref(entref);                                                      // 0084fa2f 0057df30
        Span<float> position = stackalloc float[3], direction = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, position);                                                 // 0084fa3f 006be970
        uint count = GscVm.Scr_GetNumParam(inst);
        uint inflictor = count > 1 ? SpawnScrGetEntity(1) : 0;                                  // 0084fa55 00443170
        if (count > 2)
            GscVm.Scr_GetVector(inst, 2, direction);                                            // 0084fa7b
        float angle = count > 3 ? (float)GscVm.Scr_GetFloat(inst, 3) : 65.0f;                   // 0084fa96 00581e50 / c554c4
        float cos = count > 2 ? SpawnLibm.cosf(angle * BitConverter.UInt32BitsToSingle(0x3c8efa35)) : 1.0f;   // 0084fac7 (c2a258), 0084facf 00a74613
        float reach = CanDamage(ent, inflictor, position.ToArray(), cos, count > 2 ? direction.ToArray() : null, contentMask);   // 0084fb16 00505330
        GscVm.Scr_AddFloat(inst, reach);                                                        // 0084fb2f 006025a0
    }

    // ---- missing builtins ranked by their call sites in the TDM script closure, first batch ----

    /// <summary>The per-client flag words setspawnclientflag ORs into (t6mp 024499c0, 0x2c bytes per client; flag 4 is
    /// SCDFL_DISABLE_LOGGING). Nothing in the port reads them yet.</summary>
    internal readonly uint[] spawnClientDataFlags_ = new uint[T6GameMemory.MAX_CLIENTS];

    void RegisterRankedBuiltinsA()
    {
        // 0083d260 assert(condition [, message]) / 0083d2c0 assertmsg(message): a TERMINAL script error.
        Fn(0x0083d260, g =>
        {
            if (GscVm.Scr_GetInt(g.inst, 0) != 0)                                               // 0083d264 004e5920
                return;
            if (GscVm.Scr_GetNumParam(g.inst) > 1)
                GscVm.Scr_Error(g.inst, $"assert fail: {g.ParamString(1)}", true);              // 0083d29a 005bf5e0
            else
                GscVm.Scr_Error(g.inst, "assert fail", true);                                   // 0083d2aa
        });
        Fn(0x0083d2c0, g => GscVm.Scr_Error(g.inst, $"assert fail: {g.ParamString(0)}", true)); // 0083d2dc
        // 0083cc60 print / 0083cc80 println: in t6mp these only test a dvar pointer that nothing ever sets (02366acc) and
        // read the parameter count: nothing is printed.
        Fn(0x0083cc60, g => GscVm.Scr_GetNumParam(g.inst));
        Fn(0x0083cc80, g => GscVm.Scr_GetNumParam(g.inst));
        // 0083d310 adddebugcommand(text): Cbuf_AddText(primaryLocalClient, text) (006b40f0, 005bdf70).
        Fn(0x0083d310, g => g.SessionCbuf(g.ParamString(0)));
        // 0083ce80 line(start, end [, color [, alpha [, depthTest [, duration]]]]): with 2..6 parameters they are read and type
        // checked from the last to the first; the draw itself is the empty stub 00909e90 in t6mp.
        Fn(0x0083ce80, g =>
        {
            uint count = GscVm.Scr_GetNumParam(g.inst);
            if (count < 2 || count > 6)
                return;                                                                         // 0083ceb8 ja
            Span<float> v = stackalloc float[3];
            if (count >= 6) GscVm.Scr_GetInt(g.inst, 5);                                        // 0083cec9
            if (count >= 5) GscVm.Scr_GetInt(g.inst, 4);                                        // 0083ced7
            if (count >= 4) GscVm.Scr_GetFloat(g.inst, 3);                                      // 0083cee5
            if (count >= 3) GscVm.Scr_GetVector(g.inst, 2, v);                                  // 0083cefa
            GscVm.Scr_GetVector(g.inst, 1, v);                                                  // 0083cf2f
            GscVm.Scr_GetVector(g.inst, 0, v);                                                  // 0083cf3d
        });
        Fn(0x0084cc10, g => g.GScr_BoundsWouldTelefrag());
        Fn(0x00537f20, g => g.GScr_GetWaterHeight());
        Fn(0x00842280, g => g.GScr_GetMissileOwner());
        Method(0x0084a670, (g, e) => g.ScriptEnt_SetEnemyModel(e));
        Method(0x0084a6b0, (g, e) => g.ScriptEnt_GetNormalHealth(e));
        // 008256a0 isinvehicle(): ps.eFlags bit 14.
        Method(0x008256a0, (g, e) => AddBool(g.inst, (g.mem.U32(g.PlayerClientOfEntref(e) + GL.playerState_s.eFlags) & 0x4000) != 0));
        Method(0x005232e0, (g, e) => g.ScriptEnt_SetSpawnClientFlag(e));
        Method(0x00848970, (g, e) => g.ScriptEnt_SetMissileCoasting(e));
        Method(0x00855b10, (g, e) => g.ScriptEnt_MakeGrenadeDud(e));
        Method(0x0069c6a0, (g, e) => g.ScriptEnt_MissileDroneSetVisible(e));
        Method(0x0084f370, (g, e) => g.ScriptEnt_DepthInWater(e));
        // 0055a490 forceoffhandend(): weapFlags |= 2, weaponstate 0x1c (the offhand's end), weaponTime and weaponDelay 0.
        Method(0x0055a490, (g, e) => g.WithPlayerPs(e, (ent, ps) =>
        {
            ps.WeapFlags |= 2;                                                                  // 0055a4e9
            ps.Weaponstate = 0x1c;                                                              // 0055a4f0
            ps.WeaponTime = 0;                                                                  // 0055a4fa
            ps.WeaponDelay = 0;                                                                 // 0055a501
        }));
        // 00829f50 setriotshieldfailhint(): G_AddEvent(player, 0xd5, 0) (005ce0f0).
        Method(0x00829f50, (g, e) => g.G_AddEvent(g.PlayerOfEntref(e), 0xd5, 0));
        // 0061f640 unlinkfrommissile(): the missile the player's view rides (the word at ps + 0x474; 0x3ff: none, the script
        // error); ps.eFlags2 bit 28 is cleared and the word reset to 0x3ff.
        Method(0x0061f640, (g, e) =>
        {
            uint client = g.PlayerClientOfEntref(e);
            if (g.mem.U16(client + 0x474) == 0x3ff)
                GscVm.Scr_Error(g.inst, "UnlinkFromMissile(): player is not linked to a missile", false);   // 0061f6ad 005bf5e0
            g.mem.U32(client + GL.playerState_s.eFlags2) &= 0xefffffff;                         // 0061f6bb
            g.mem.U16(client + 0x474) = 0x3ff;                                                  // 0061f6d0
        });
    }

    // ===== t6mp 0084cc10: boundswouldtelefrag(mins, maxs) -> 0084cae0 =====
    // The telefrag test of positionwouldtelefrag over the caller's own box.
    void GScr_BoundsWouldTelefrag()
    {
        Span<float> mins = stackalloc float[3], maxs = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, mins);                                                     // 0084cc1c 006be970
        GscVm.Scr_GetVector(inst, 1, maxs);                                                     // 0084cc2a
        GscVm.Scr_AddInt(inst, BoxWouldTelefrag(mins, maxs) ? 1 : 0);                           // 0084cc37 0084cae0
    }

    // ===== t6mp 0084cae0: an entity in the box (SV_AreaEntities 005ea190, mask 0x2800000, at most 0x400) that telefrags =====
    // A client that is alive (pm_type below 10), or an entity of eType 0xe.
    bool BoxWouldTelefrag(ReadOnlySpan<float> mins, ReadOnlySpan<float> maxs)
    {
        foreach (int index in SV_AreaEntities(mins, maxs, 0x2800000))
        {
            uint ent = T6GameMemory.Ent(index);
            uint client = mem.U32(ent + GE.client);
            if ((client != 0 && mem.I32(client + GL.gclient_t.ps + GL.playerState_s.pm_type) < 10) || mem.I16(ent + GE.s_eType) == 0xe)
                return true;
        }
        return false;
    }

    // ===== t6mp 00537f20: getwaterheight(origin): CM_GetWaterHeight(origin, 200, -200) (00886d50) =====
    void GScr_GetWaterHeight()
    {
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, origin);                                                   // 00537f2c 006be970
        GscVm.Scr_AddFloat(inst, CM_GetWaterHeight(new System.Numerics.Vector3(origin[0], origin[1], origin[2]), 200.0f, -200.0f));   // 00537f54, 00537f6d 006025a0
    }

    // ===== t6mp 0084f370: depthinwater(): the water surface above the entity's origin, or 0 when it is below the origin =====
    void ScriptEnt_DepthInWater(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 0084f37c 0057df30
        var origin = new System.Numerics.Vector3(mem.F32(ent + GE.r_currentOrigin), mem.F32(ent + GE.r_currentOrigin + 4), mem.F32(ent + GE.r_currentOrigin + 8));
        float depth = (float)((double)CM_GetWaterHeight(origin, 200.0f, -200.0f) - (double)origin.Z);   // 0084f3a5 00886d50, 0084f3aa fsub, fst
        GscVm.Scr_AddFloat(inst, depth >= 0.0f ? depth : 0.0f);                                 // 0084f3bb fcompi / jae
    }

    // ===== t6mp 00842280: getmissileowner(missile) =====
    // The parameter must be a missile (eType 4), else "entity type '%s' is not a missile" with its classname; its r.ownerNum
    // handle's entity, or undefined without one.
    void GScr_GetMissileOwner()
    {
        uint ent = SpawnScrGetEntity(0);                                                        // 00842283 00443170
        if (mem.U16(ent + GE.s_eType) != 4)
            GscVm.Scr_Error(inst, $"entity type '{ScriptStringForFormat(mem.U16(ent + GE.classname))}' is not a missile", false);   // 008422b7
        ushort owner = mem.U16(ent + GE.r_ownerNum);
        if (owner == 0)
            GscVm.Scr_AddUndefined(inst);                                                       // 008422ce 004099d0
        else
            Scr_AddEntity(T6GameMemory.Ent(owner - 1));                                         // 008422e8 006a4790
    }

    // ===== t6mp 0084a670: setenemymodel(modelname): the word at s + 0xe2 is the model's index (0 for "") =====
    void ScriptEnt_SetEnemyModel(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 0084a67b 0057df30
        string name = ParamString(0);                                                           // 0084a686 0054e990
        mem.U16(ent + 0xe2) = name.Length == 0 ? (ushort)0 : (ushort)G_ModelIndex(name);        // 0084a695 / 0084a69f 0051e6b0
    }

    // ===== t6mp 0084a6b0: getnormalhealth() =====
    // A client: health / sess.maxHealth (0 at no health); anything else: the health as a float.
    void ScriptEnt_GetNormalHealth(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        uint client = mem.U32(ent + GE.client);
        int health = mem.I32(ent + GE.health);
        if (client == 0)
            GscVm.Scr_AddFloat(inst, (float)health);                                            // 0084a710
        else if (health == 0)
            GscVm.Scr_AddFloat(inst, 0.0f);                                                     // 0084a6fd
        else
            GscVm.Scr_AddFloat(inst, (float)health / (float)mem.I32(client + GC.sess_maxHealth));   // 0084a6d7..0084a6e9
    }

    // ===== t6mp 005232e0: setspawnclientflag(name) =====
    // Only "SCDFL_DISABLE_LOGGING" (case-insensitive) does anything: flag 4 of the client's spawn-data flags (005d2160).
    void ScriptEnt_SetSpawnClientFlag(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 005232eb 0057df30
        if (!string.Equals(ParamString(0), "SCDFL_DISABLE_LOGGING", StringComparison.OrdinalIgnoreCase))   // 00523301 005b9a00
            return;
        uint client = mem.U32(ent + GE.client);
        if (client == 0)
            throw Trap(0x0052330d, "setspawnclientflag on an entity without a client (retail reads through a null client)");
        spawnClientDataFlags_[mem.I32(client + GL.playerState_s.clientNum)] |= 4;               // 0052331c 005d2160
    }

    // ===== t6mp 00848970: setmissilecoasting(bool): missile flag 8 (missiles only) =====
    void ScriptEnt_SetMissileCoasting(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        if (mem.U16(ent + GE.s_eType) != 4)
        {
            GscVm.Scr_Error(inst, $"entity type '{ScriptStringForFormat(mem.U16(ent + GE.classname))}' is not a missile", false);   // 008489af
            return;
        }
        if (GscVm.Scr_GetInt(inst, 0) != 0)                                                     // 008489bb 004e5920
            mem.U8(ent + MissileFlags) |= 8;                                                    // 008489c7
        else
            mem.U8(ent + MissileFlags) &= 0xf7;                                                 // 008489d0
    }

    // ===== t6mp 00855b10: makegrenadedud(): the dword at s + 0x60 becomes 1 (missiles only) =====
    void ScriptEnt_MakeGrenadeDud(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        if (mem.U16(ent + GE.s_eType) != 4)
        {
            GscVm.Scr_Error(inst, "MakeGrenadeDud: entity must be a grenade entity", false);    // 00855b35
            return;
        }
        mem.I32(ent + 0x60) = 1;                                                                // 00855b3e
    }

    // ===== t6mp 0069c6a0: missile_dronesetvisible(bool) =====
    // The entity's classname must be "rocket" and its weapon's guidance type 7 (drone); s.eFlags bit 22 shows it.
    void ScriptEnt_MissileDroneSetVisible(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 0069c6ac 0057df30
        int visible = GscVm.Scr_GetInt(inst, 0);                                                // 0069c6b7 004e5920
        if (mem.U16(ent + GE.classname) != scr_const["rocket"])
            GscVm.Scr_Error(inst, $"Entity {mem.I32(ent + GE.s_number)} is not a rocket\n", false);   // 0069c6e6
        if ((int)WeaponDefs.Def(mem.U32(ent + 0xe4)).guidedMissileType != 7)                    // 0069c6f5 005846f0
            GscVm.Scr_Error(inst, $"Entity {mem.I32(ent + GE.s_number)} is not of guidance type Drone\n", false);   // 0069c71b
        if (visible != 0)
            mem.U32(ent + GE.s_eFlags) |= 0x400000;                                             // 0069c727
        else
            mem.U32(ent + GE.s_eFlags) &= 0xffbfffff;                                           // 0069c731
    }

    // ---- the builtins the killstreak and equipment scripts lean on (top-25 item 17, the part without vehicles) ----

    void RegisterStreakScriptBuiltins()
    {
        Method(0x00849300, (g, e) => g.ScriptEnt_SetVisibleToTeam(e));
        Method(0x00517250, (g, e) => g.ScriptEnt_ShowToPlayer(e));
        Method(0x00463d20, (g, e) => g.ScriptEnt_SetMissileOwner(e));
        Method(0x00849fe0, (g, e) => g.ScrCmd_PlaySoundToTeam(e));
        Method(0x0084a1e0, (g, e) => g.ScrCmd_PlaySoundToPlayer(e));                            // the entity-table twin of 00842de0 (GSoundBuiltins.cs)
        Method(0x00855890, (g, e) => g.GScr_MagicGrenade(e));
        Method(0x00829570, (g, e) => g.PlayerCmd_GetPerks(e));
        Fn(0x00852490, g => g.GScr_GetTeamPlayersAlive());
        Fn(0x00406540, g => g.GScr_GetDamageableEntArray());
        Fn(0x005d4900, g => g.GScr_MagicBullet());
    }

    // ===== t6mp 00849300: setvisibletoteam(team) =====
    // clientMask[0] = 0xffffffff, then the bit of every in-use client entity whose team is `team` is cleared (the mirror of
    // setvisibletoallexceptteam 00849390; only the first word is reset, whatever the client number).
    void ScriptEnt_SetVisibleToTeam(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 0084930d 0057df30
        int team = Scr_GetTeam(0);                                                              // 00849318 00617b30
        uint maskBase = ent + (uint)(GL.gentity_t.s + GL.entityState_s.clientMask);
        mem.U32(maskBase) = 0xffffffffu;                                                        // 0084931d
        for (int i = 0; i < level_maxclients; ++i)                                              // 00849335 00441060 of level.maxclients
        {
            uint other = T6GameMemory.Ent(i);
            if (mem.U8(other + GE.r_inuse) == 0)
                continue;
            uint client = mem.U32(other + GE.client);
            if (client == 0)
                throw Trap(0x0084934d, "setvisibletoteam: an in-use entity without a client (retail reads through a null client)");
            if (mem.I32(client + GC.sess_cs + GL.clientState_s.team) != team)
                continue;
            int number = mem.I32(other + GE.s_number);
            mem.U32(maskBase + (uint)((number >> 5) * 4)) &= ~(1u << (number & 0x1f));          // 0084935b..00849375
        }
    }

    // ===== t6mp 00517250: showtoplayer(player) =====
    // The parameter's entity number must be a client's (below 18), else the script error; the entity loses s.eFlags bit 5
    // (hidden) and the player's bit of its clientMask.
    void ScriptEnt_ShowToPlayer(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 0051725b 0057df30
        uint player = SpawnScrGetEntity(0);                                                     // 00517264 00443170
        int number = mem.I32(player + GE.s_number);
        if (number >= 0x12)
        {
            GscVm.Scr_Error(inst, "showToClient error: param must be a client entity\n", false);   // 0051727a 005bf5e0
            return;
        }
        mem.U32(ent + GE.s_eFlags) &= 0xffffffdf;                                               // 00517284
        mem.U32(ent + (uint)(GL.gentity_t.s + GL.entityState_s.clientMask) + (uint)((number >> 5) * 4)) &= ~(1u << (number & 0x1f));
    }

    // ===== t6mp 00463d20: setmissileowner(owner) =====
    // Missiles only (eType 4), else the script error. As setowner (0069f8d0): the owner's client number in the high 12 bits of
    // the word at +0x7a; also the owner's s.clientNum (byte +0xf3) into the entity state's dword at +0x58, and r.ownerNum
    // (the handle at +0x14c) becomes the owner.
    void ScriptEnt_SetMissileOwner(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 00463d2c 0057df30
        if (mem.U16(ent + GE.s_eType) != 4)
            GscVm.Scr_Error(inst, "SetMissileOwner called on non-missile ent", false);          // 00463d49 005bf5e0
        uint owner = SpawnScrGetEntity(0);                                                      // 00463d53 00443170
        int diff = unchecked((int)mem.U32(owner + GE.client) - (int)LevelU32(0));               // 00463d5a: client - level.clients
        int clientNum = diff / T6GameMemory.GCLIENT_SIZE;
        mem.U16(ent + 0x7a) = (ushort)((clientNum << 4) | (mem.U16(ent + 0x7a) & 0xf));         // 00463d87
        mem.U32(ent + 0x58) = mem.U8(owner + 0xf3);                                             // 00463d9c
        EntHandle_SetEnt(ent + GE.r_ownerNum, owner);                                           // 00463d9f 004b6280
    }

    // ===== t6mp 00849fe0: playsoundtoteam(alias, team [, ignoreplayer]) =====
    // The team is read and validated and then NOT used (retail keeps no copy of it): the sound event is hidden from everyone
    // and then shown to every in-use client entity except the optional third parameter, which must be a player.
    void ScrCmd_PlaySoundToTeam(scr_entref_t entref)
    {
        Scr_GetTeam(1);                                                                         // 00849fe6 00617b30
        uint ignore = 0;
        if (GscVm.Scr_GetNumParam(inst) >= 3)
        {
            ignore = SpawnScrGetEntity(2);                                                      // 0084a000 00443170
            if (mem.U32(ignore + GE.client) == 0)
                GscVm.Scr_ObjectError(inst, $"entity {mem.I32(ignore + GE.s_number)} is not a player");   // 0084a023 006303e0
        }
        uint hash = SoundAliasParam(0);                                                         // 0084a033 0054e990, 0084a039 00651f20
        uint ent = EntityOfEntref(entref);                                                      // 0084a04c 0057df30
        uint temp = G_Sound(ent, hash, 0);                                                      // 0084a055 004057e0
        if (temp == 0)
            return;
        EventHideFromAll(temp);                                                                 // 0084a063
        for (int i = 0; i < level_maxclients; ++i)                                              // 0084a079 00441060 of level.maxclients
        {
            uint other = T6GameMemory.Ent(i);
            if (mem.U8(other + GE.r_inuse) == 0 || other == ignore)
                continue;
            EventShowToClient(temp, mem.I32(other + GE.s_number));                              // 0084a09d..0084a0b7
        }
    }

    // ===== t6mp 00855890: magicgrenade(weaponname, origin, velocity) on a player =====
    // "MagicGrenade() can only be called on players"; an unknown weapon and a non-grenade weapon (weapType other than 1) are
    // script errors. G_FireGrenade (005ed5b0) with no model variant, rotation on and the weapon's fuse time; the grenade is
    // the result.
    void GScr_MagicGrenade(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 008558a0 0057df30
        if (mem.U32(ent + GE.client) == 0)
            GscVm.Scr_Error(inst, "MagicGrenade() can only be called on players", false);       // 008558bc 005bf5e0
        string name = ParamString(0);                                                           // 008558c8 0054e990
        uint weapon = G_GetWeaponForFullName(name);                                             // 008558d0 006f80f0
        if (weapon == 0 || (weapon & 0xff) == 0)
            GscVm.Scr_Error(inst, $"MagicGrenade() called with unknown weapon name {name}\n", false);   // 008558f5
        T6WeaponDef def = WeaponDefs.Def(weapon);                                               // 008558fe 005846f0
        if (def.weapType != T6WeapType.WEAPTYPE_GRENADE)
            GscVm.Scr_Error(inst, "MagicGrenade() only works with grenade-type weapons.\n", false);     // 00855917
        Span<float> origin = stackalloc float[3], velocity = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 1, origin);                                                   // 00855928 006be970
        GscVm.Scr_GetVector(inst, 2, velocity);                                                 // 00855936
        uint grenade = G_FireGrenade(ent, origin, velocity, weapon, 0, true, def.fuseTime);     // 00855952 005ed5b0
        Scr_AddEntity(grenade);                                                                 // 0085595a 006a4790
    }

    // ===== t6mp 00829570: getperks() =====
    // An array of the names of the perks the player has: each of the 63 perks whose ps.perks bit is set or that the weapon in
    // hand grants (the hasperk test, 00449d90 over 00625770).
    void PlayerCmd_GetPerks(scr_entref_t entref)
    {
        uint client = PlayerClientOfEntref(entref);
        GscVm.Scr_MakeArray(inst);                                                              // 008295c4 0049e5e0
        for (int perk = 0; perk < 0x3f; ++perk)
        {
            if (!PlayerHasPerk(client, perk))
                continue;
            GscVm.Scr_AddString(inst, T6.Content.LuiCod.BgPerks.bg_perkNames[perk]);            // 00829604 004a1340, 0082960c 0048f350
            GscVm.Scr_AddArray(inst);                                                           // 00829613 00502320
        }
    }

    // ===== t6mp 00852490: getteamplayersalive(team) =====
    // The in-use client entities of that team whose health is above zero.
    void GScr_GetTeamPlayersAlive()
    {
        int team = Scr_GetTeam(0);                                                              // 00852496 00617b30
        int alive = 0;
        for (int i = 0; i < level_maxclients; ++i)                                              // 008524a5 00441060 of level.maxclients
        {
            uint ent = T6GameMemory.Ent(i);
            if (mem.U8(ent + GE.r_inuse) == 0)
                continue;
            uint client = mem.U32(ent + GE.client);
            if (client == 0)
                throw Trap(0x008524bc, "getteamplayersalive: an in-use entity without a client (retail reads through a null client)");
            if (mem.I32(client + GC.sess_cs + GL.clientState_s.team) == team && mem.I32(ent + GE.health) > 0)
                ++alive;
        }
        GscVm.Scr_AddInt(inst, alive);                                                          // 008524d9 00523b50
    }

    // ===== t6mp 00406540: getdamageableentarray([origin, radius]) =====
    // Every in-use entity of level.num_entities that takes damage; with parameters, only those within the radius of the
    // origin measured in the horizontal plane (x / y of r.currentOrigin).
    void GScr_GetDamageableEntArray()
    {
        Span<float> origin = stackalloc float[3];
        float radiusSq = 0.0f;
        if (GscVm.Scr_GetNumParam(inst) != 0)
        {
            GscVm.Scr_GetVector(inst, 0, origin);                                               // 00406563 006be970
            float radius = (float)GscVm.Scr_GetFloat(inst, 1);                                  // 0040656c 00581e50
            radiusSq = radius * radius;
        }
        GscVm.Scr_MakeArray(inst);                                                              // 0040658c 0049e5e0
        for (int i = 0; i < level_num_entities; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (mem.U8(ent + GE.r_inuse) == 0 || mem.U8(ent + GE.takedamage) == 0)
                continue;
            if (radiusSq > 0.0f)                                                                // 004065c9 (0.0 at d2bf28)
            {
                float dx = origin[0] - mem.F32(ent + GE.r_currentOrigin), dy = origin[1] - mem.F32(ent + GE.r_currentOrigin + 4);
                if (dy * dy + dx * dx > radiusSq)
                    continue;                                                                   // 004065fd
            }
            Scr_AddEntity(ent);                                                                 // 00406610 0043c160
            GscVm.Scr_AddArray(inst);                                                           // 00406617 00502320
        }
    }

    // ===== t6mp 005d4900: magicbullet(weaponname, start, end [, attacker [, target [, targetoffset]]]) =====
    // A shot without a shooter's weapon: weaponParms with the muzzle at `start`, forward along start -> end (a zero length
    // divides by 1), right / up zero. A bullet weapon fires Bullet_Fire with no spread at level.time; a projectile weapon of
    // class 5 the grenade launcher, of class 4 / 6 / 7 / 0xd the rocket launcher (no spread, no gun velocity, the optional
    // target and offset); grenades and mines are refused. The attacker is the world entity unless parameter 3 is defined.
    // A temp entity (event 0x1f) at `start`, angled along the shot, carries the weapon and the attacker's number; a spawned
    // projectile is the result.
    void GScr_MagicBullet()
    {
        string name = ParamString(0);                                                           // 005d490e 0054e990
        uint weapon = G_GetWeaponForFullName(name);                                             // 005d4916 006f80f0
        if (weapon == 0 || (weapon & 0xff) == 0)
            GscVm.Scr_Error(inst, $"MagicBullet called with unknown weapon name {name}\n", false);   // 005d493b 005bf5e0
        Span<float> start = stackalloc float[3], end = stackalloc float[3], targetOffset = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 1, start);                                                    // 005d494c 006be970
        GscVm.Scr_GetVector(inst, 2, end);                                                      // 005d497e
        var wp = new T6WeaponParms { Weapon = weapon, Variant = WeaponDefs.Variant(weapon), Def = WeaponDefs.Def(weapon) };   // 005d49ad 006f1130
        float dx = end[0] - start[0], dy = end[1] - start[1], dz = end[2] - start[2];
        float length = MathF.Sqrt((dy * dy + dx * dx) + dz * dz);                               // 005d49fd..005d4a1a
        if (-length >= 0.0f)
            length = 1.0f;                                                                      // 005d4a2e jb / 005d4a3b
        float inv = 1.0f / length;
        var dir = new System.Numerics.Vector3(dx * inv, dy * inv, dz * inv);
        wp.Forward = dir;
        wp.Right = default;
        wp.Up = default;
        wp.MuzzleTrace = new System.Numerics.Vector3(start[0], start[1], start[2]);
        if (wp.Def.weapType is T6WeapType.WEAPTYPE_GRENADE or T6WeapType.WEAPTYPE_MINE)
            GscVm.Scr_Error(inst, "MagicBullet() does not work with grenade-type weapons.\n", false);   // 005d4ac5
        uint attacker = T6GameMemory.Ent(0x3fe);                                                // 005d4acf: g_entities[ENTITYNUM_WORLD]
        if (GscVm.Scr_GetNumParam(inst) >= 4 && (int)GscVm.Scr_GetType(inst, 3) != 0)           // 005d4ae5 006d63a0
            attacker = SpawnScrGetEntity(3);                                                    // 005d4af3 00443170
        uint target = GscVm.Scr_GetNumParam(inst) >= 5 ? SpawnScrGetEntity(4) : 0;              // 005d4b0f
        if (GscVm.Scr_GetNumParam(inst) >= 6)
            GscVm.Scr_GetVector(inst, 5, targetOffset);                                         // 005d4b31
        uint projectile = 0;
        switch (wp.Def.weapType)
        {
            case T6WeapType.WEAPTYPE_BULLET:
                Bullet_Fire(attacker, 0.0f, wp, 0, level_time);                                 // 005d4c0e 00653e00
                break;
            case T6WeapType.WEAPTYPE_PROJECTILE:
                switch ((int)wp.Def.weapClass)
                {
                    case 5:
                        projectile = Weapon_GrenadeLauncher_Fire(attacker, weapon, 0, wp, false);   // 005d4b8b 004d1850
                        break;
                    case 4 or 6 or 7 or 0xd:
                        projectile = Weapon_RocketLauncher_Fire(attacker, weapon, 0.0f, wp, default, target,
                            new System.Numerics.Vector3(targetOffset[0], targetOffset[1], targetOffset[2]), false);   // 005d4bea 00652ce0
                        break;
                    default:
                        GscVm.Scr_Error(inst, "MagicBullet(): Unhandled projectile weapClass.\n", false);   // 005d4bc3
                        break;
                }
                break;
            default:
                GscVm.Scr_Error(inst, $"MagicBullet(): Unhandled weapType \"{WeaponNames.Type[(int)wp.Def.weapType]}\".\n", false);   // 005d4b6b (names at 0104b964)
                break;
        }
        uint temp = G_TempEntity(start, 0x1f);                                                  // 005d4c1d 006e8150
        System.Numerics.Vector3 angles = T6GrenadeMath.VecToAngles(dir);                        // 005d4c31 005cd2a0
        G_SetAngle(temp, [angles.X, angles.Y, angles.Z]);                                       // 005d4c3f 00429a30
        mem.U32(temp + 0xe4) = weapon;                                                          // 005d4c51: s.weapon
        mem.U32(temp + 0xc4 + (uint)(mem.I16(temp + 0xf0) & 3) * 4) = 0;                        // 005d4c57: s.eventParms[eventSequence & 3]
        if (attacker != 0)
            mem.U32(temp + 0xd4) = mem.U16(attacker);                                           // 005d4c69: s.eventParm = the attacker's number
        if (projectile != 0)
            Scr_AddEntity(projectile);                                                          // 005d4c76 006a4790
    }

    // ===== t6mp 0084f930: detonate([attacker]) (server GScr_Detonate 005dc400) =====
    // Only a missile entity (eType 4) whose weapon is a grenade or a projectile (weapType 1 / 2), else the object error. With a
    // parameter the missile's parent handle (+0x1a0) becomes that player ("Entity is not a player" otherwise), or the world
    // entity (0x3fe) for undefined. Then, under tu_deferScriptMissileDetonation, the missile is only flagged (missile flags
    // |= 0x10: G_RunMissile explodes it on its next frame, GMissile.cs); else it explodes now (G_ExplodeMissile 006864a0).
    void GScr_Detonate(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 0084f93b 0057df30
        var def = WeaponDefs.Def(mem.U32(ent + 0xe4));                                          // 0084f949 005846f0: BG_GetWeaponDef(s.weapon)
        if (mem.U16(ent + GE.s_eType) != 4
            || def.weapType is not (T6WeapType.WEAPTYPE_GRENADE or T6WeapType.WEAPTYPE_PROJECTILE))
            GscVm.Scr_ObjectError(inst, "entity is not a grenade or projectile");               // 0084f973 006303e0
        if (GscVm.Scr_GetNumParam(inst) >= 1)
        {
            uint attacker;
            if ((int)GscVm.Scr_GetType(inst, 0) == 0)                                           // 0084f98f 006d63a0: undefined
                attacker = T6GameMemory.Ent(0x3fe);                                             // 0084f99b: g_entities[ENTITYNUM_WORLD]
            else
            {
                attacker = SpawnScrGetEntity(0);                                                // 0084f9a4 00443170
                if (mem.U32(attacker + GE.client) == 0)
                    GscVm.Scr_ParamError(inst, 0, "Entity is not a player");                    // 0084f9c0 00645aa0
            }
            EntHandle_SetEnt(ent + 0x1a0, attacker);                                            // 0084f9cf 004b6280: ent->parent
        }
        if (DvarBoolOrFalse("tu_deferScriptMissileDetonation"))                                 // 0084f9db 00478710
            mem.U8(ent + MissileFlags) |= 0x10;                                                 // 0084f9e7
        else
            G_ExplodeMissile(ent);                                                              // 0084f9f1 006864a0
    }

    const uint PlaceSpawnMask = 0x2818011;                                                      // 00853098
    const float PlaceSpawnUp = 128.0f, PlaceSpawnDown = 262144.0f;                              // c2e308, c3c738

    // ===== t6mp 00853010: placespawnpoint() (server GScr_PlaceSpawnPoint 005e14b0) =====
    // Trace the player hull up 128 from the entity's origin, then down 262144 from where it stopped; the ground entity of
    // that trace (4ac3d0: an entity hit, 0x3fe for a dynent / glass hit, else 0x3ff) is stored and flagged (flags |=
    // 0x100000); then a third hull trace (start = end) whose result is not read; the entity is placed at the point where
    // the downward trace stopped (G_SetOrigin 006c4420). The retail code differs from the recovered source: it writes no
    // "Spawn point entity is in solid" warning and the x / y of the second leg are the first leg's end.
    void ScriptEnt_PlaceSpawnPoint(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 0057df30
        int number = mem.I32(ent + GE.s_number);
        var mins = new System.Numerics.Vector3(-PlayerCollision.HalfWidth, -PlayerCollision.HalfWidth, 0f);
        var maxs = new System.Numerics.Vector3(PlayerCollision.HalfWidth, PlayerCollision.HalfWidth, PlayerCollision.StandingHeight);
        float ox = mem.F32(ent + GE.r_currentOrigin), oy = mem.F32(ent + GE.r_currentOrigin + 4), oz = mem.F32(ent + GE.r_currentOrigin + 8);
        float ez = oz + PlaceSpawnUp;
        T6Trace t1 = GTraceWorld.HandlerTrace(new(ox, oy, oz), mins, maxs, new(ox, oy, ez), number, PlaceSpawnMask);   // 008530bf 0057cc20
        float f = t1.Fraction;
        float x = (ox - ox) * f + ox, y = (oy - oy) * f + oy, z = (ez - oz) * f + oz;          // 008530e5..00853127
        float lowZ = z - PlaceSpawnDown;                                                        // 00853101
        T6Trace t2 = GTraceWorld.HandlerTrace(new(x, y, z), mins, maxs, new(x, y, lowZ), number, PlaceSpawnMask);      // 00853164
        int ground = t2.HitType is 2 or 3 or 4 ? 0x3fe : t2.HitType == 1 ? t2.HitId : 0x3ff;    // 004ac3d0
        mem.U16(ent + (uint)(GL.gentity_t.s + GL.entityState_s.groundEntityNum)) = (ushort)ground;   // 00853179
        mem.U32(T6GameMemory.Ent(ground) + GE.flags) |= 0x100000;                               // 00853187
        float f2 = t2.Fraction;
        x = (x - x) * f2 + x;
        y = (y - y) * f2 + y;
        z = (lowZ - z) * f2 + z;                                                                // 008531a3..008531f5
        GTraceWorld.HandlerTrace(new(x, y, z), mins, maxs, new(x, y, z), number, PlaceSpawnMask);   // 00853215: result unused
        G_SetOrigin(ent, [x, y, z]);                                                            // 00853220
    }

    // ===== t6mp 0084cb70: positionwouldtelefrag(origin) -> 0084cae0 =====
    // The same test as SpawnSystem_SpotWouldTelefrag over the hull at the origin (mask 0x2800000, at most 0x400 entities):
    // a living player (pm_type < 10) or an eType 0xe entity.
    void GScr_PositionWouldTelefrag()
    {
        Span<float> o = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, o);                                                        // 0084cb7b 006be970
        Span<float> mins = [-15.0f + o[0], -15.0f + o[1], 0.0f + o[2]];
        Span<float> maxs = [15.0f + o[0], 15.0f + o[1], 70.0f + o[2]];
        GscVm.Scr_AddInt(inst, BoxWouldTelefrag(mins, maxs) ? 1 : 0);                           // 0084cc00 0084cae0, 00523b50
    }

    void ScriptEnt_PushVec(uint a) => GscVm.Scr_AddVector(inst, [mem.F32(a), mem.F32(a + 4), mem.F32(a + 8)]);

    // ===== t6mp 0084a5d0: delete() =====
    void ScriptEnt_Delete(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 0057df30
        if (mem.U32(ent + GE.client) != 0)
            GscVm.Scr_Error(inst, "Cannot delete a client entity", false);                     // 0084a5f0
        if (LevelI32(GL.level_locals_t.currentEntityThink) == mem.I32(ent + GE.s_number))
            GscVm.Scr_Error(inst, "Cannot delete entity during its think", false);             // 0084a60b
        GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["death"], 0);        // 0084a625 00415b40
        G_FreeEntity(ent);                                                                      // 0084a62b 0069a630
    }

    // ===== t6mp 0084ae30: setcontents(contents): the old contents are returned, the entity relinked =====
    void ScriptEnt_SetContents(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        int contents = GscVm.Scr_GetInt(inst, 0);                                               // 0084ae47 004e5920
        GscVm.Scr_AddInt(inst, mem.I32(ent + GE.r_contents));                                   // 0084ae57 00523b50
        mem.I32(ent + GE.r_contents) = contents;
        SV_LinkEntity(ent);                                                                     // 0084ae63 004090a0
    }

    // ===== t6mp 0069f8d0: setowner(entity) =====
    // Not for players or actors (eType 1 / 0x10). The owner's client number goes into the entity state (word at +0x7a, high
    // 12 bits: (owner client - level.clients) / sizeof(gclient_t), low 4 bits kept).
    void ScriptEnt_SetOwner(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        ushort eType = mem.U16(ent + GE.s_eType);
        if (eType is 1 or 0x10)
            GscVm.Scr_Error(inst, "SetOwner can not be used for players or actors", false);   // 0069f8fa
        uint owner = SpawnScrGetEntity(0);                                                      // 0069f90b 00443170
        int diff = unchecked((int)mem.U32(owner + GE.client) - (int)LevelU32(0));               // client - level.clients
        int clientNum = diff / T6GameMemory.GCLIENT_SIZE;
        mem.U16(ent + 0x7a) = (ushort)((clientNum << 4) | (mem.U16(ent + 0x7a) & 0xf));
    }

    // ===== t6mp 0069e4a0: setcandamage(bool) =====
    void ScriptEnt_SetCanDamage(scr_entref_t entref)
    {
        if (entref.classnum != 0)
        {
            GscVm.Scr_ObjectError(inst, "not an entity");                                       // 0069e4cf 006303e0
            return;
        }
        uint ent = T6GameMemory.Ent(entref.entnum);
        mem.U8(ent + GE.takedamage) = (byte)GscVm.Scr_GetInt(inst, 0);                          // 0069e4c7
    }

    // ===== t6mp 008491c0 / 00849200: setvisibletoplayer(player) / setinvisibletoplayer(player [, hide]) =====
    // clientMask bit of the player's number (entity state clientMask[n >> 5]): cleared to show; set to hide (a second
    // parameter of 0 shows again).
    void ScriptEnt_SetClientVisibility(scr_entref_t entref, bool visible)
    {
        uint ent = EntityOfEntref(entref);
        uint player = SpawnScrGetEntity(0);
        int number = mem.I32(player + GE.s_number);
        uint word = ent + (uint)(GL.gentity_t.s + GL.entityState_s.clientMask) + (uint)((number >> 5) * 4);
        uint bit = 1u << (number & 0x1f);
        bool hide = !visible;
        if (hide && inst.gScrVmPub.outparamcount > 1 && GscVm.Scr_GetInt(inst, 1) == 0)
            hide = false;                                                                       // 00849258
        if (hide)
            mem.U32(word) |= bit;
        else
            mem.U32(word) &= ~bit;
    }

    // ===== t6mp 0084ab80: getvelocity() =====
    // A sentient's (63aec0: its player's ps.velocity; an actor / vehicle have their own), else a vehicle's, a client's
    // ps.velocity, or the entity's position trajectory delta.
    void ScriptEnt_GetVelocity(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        uint sentient = mem.U32(ent + (uint)GL.gentity_t.sentient);
        uint vehicle = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        uint client = mem.U32(ent + GE.client);
        if (sentient != 0)
        {
            uint owner = mem.U32(sentient);                                                     // the sentient's entity
            uint ownerGameObject = mem.U32(owner + (uint)GL.gentity_t.actor);
            uint ownerVehicle = mem.U32(owner + (uint)GL.gentity_t.vehicle);
            if (ownerGameObject != 0)
                ScriptEnt_PushVec(ownerGameObject + 0x1b9c);                                         // 0063aecc Physics.vVelocity
            else if (ownerVehicle != 0)
                ScriptEnt_PushVec(ownerVehicle + 0x20c);
            else
                ScriptEnt_PushVec(mem.U32(owner + GE.client) + 0x34);
        }
        else if (vehicle != 0)
            ScriptEnt_PushVec(vehicle + 0x20c);
        else if (client != 0)
            ScriptEnt_PushVec(client + 0x34);
        else
            ScriptEnt_PushVec(ent + GE.s_pos + (uint)GL.trajectory_t.trDelta);
    }
}
