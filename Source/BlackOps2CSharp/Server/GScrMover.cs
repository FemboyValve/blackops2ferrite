using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The script mover methods (g_scr_mover): moveto, movex / movey / movez, rotateto, rotatepitch / rotateyaw / rotateroll. Each
// is transcribed from its t6mp handler (the address is in the registration); they set a trajectory up with ScriptMover_SetupMove
// (GMover.cs) and relink the entity; physicslaunch is GPhysLaunch.cs. The other mover methods of the table (moveslide,
// stopmoveslide, solid, notsolid, setcheapflag, ignorecheapentityflag) are not registered: the VM reports them
// as unported builtins when a script reaches one.
// ============================================================================

internal sealed partial class T6ServerGame
{
    void RegisterScriptMoverMethods()
    {
        Method(0x006792a0, (g, e) => g.ScriptEntCmd_MoveTo(e));
        Method(0x00662eb0, (g, e) => g.ScriptEnt_MoveAxis(e, 0));                               // movex
        Method(0x00703d20, (g, e) => g.ScriptEnt_MoveAxis(e, 1));                               // movey
        Method(0x006dca00, (g, e) => g.ScriptEnt_MoveAxis(e, 2));                               // movez
        Method(0x0054b0e0, (g, e) => g.ScriptEntCmd_RotateTo(e));
        Method(0x00569340, (g, e) => g.ScriptEnt_RotateAxis(e, 0));                             // rotatepitch
        Method(0x0045bee0, (g, e) => g.ScriptEnt_RotateAxis(e, 1));                             // rotateyaw
        Method(0x0055ee90, (g, e) => g.ScriptEnt_RotateAxis(e, 2));                             // rotateroll
        Method(0x005aa7d0, (g, e) => g.ScriptEntCmd_GravityMove(e));
        Method(0x0042f2c0, (g, e) => g.ScriptEntCmd_RotateVelocity(e));
        Method(0x00412b80, (g, e) => g.ScriptEntCmd_Vibrate(e));
        Method(0x00402870, (g, e) => g.ScriptEntCmd_PhysicsLaunch(e));                          // physicslaunch (GPhysLaunch.cs)
        Method(0x00826630, (g, e) => g.PlayerCmd_Spawn(e));                                     // spawn (GPlayerSpawn.cs)
        Method(0x0085aa60, (g, e) => g.ScriptEnt_SetFovForKillcam(e));
        Fn(0x005f4460, g => g.GScr_GetNumConnectedPlayers());
    }

    /// <summary>
    /// The prologue of every script mover method (t6mp e.g. 004665e7..00466658): a class other than 0 is the object error "not an entity"; an
    /// entity that is not a script_brushmodel, script_model, script_origin or light is the object error "entity %i is not a ...".
    /// </summary>
    uint ScriptMoverEntity(scr_entref_t entref)
    {
        if (entref.classnum != 0)
        {
            GscVm.Scr_ObjectError(inst, "not an entity");                                       // 006303e0
            return 0;
        }
        uint ent = T6GameMemory.Ent(entref.entnum);
        ushort classname = mem.U16(ent + GE.classname);
        if (classname != scr_const["script_brushmodel"] && classname != scr_const["script_model"]
            && classname != scr_const["script_origin"] && classname != scr_const["light"])
            GscVm.Scr_ObjectError(inst, $"entity {entref.entnum} is not a script_brushmodel, script_model, script_origin, or light");
        return ent;
    }

    // ScriptEntCmd_Vibrate: the mover's angular sine trajectory, not controller rumble.
    // Paired ZM006ff6d0..006ff903; canonical MP registration00412b80.
    void ScriptEntCmd_Vibrate(scr_entref_t entref)
    {
        uint ent = ScriptMoverEntity(entref);
        float[] direction = new float[3];
        GscVm.Scr_GetVector(inst, 0, direction);
        float magnitude = (float)GscVm.Scr_GetFloat(inst, 1);
        float duration = (float)GscVm.Scr_GetFloat(inst, 2);
        float delay = (float)GscVm.Scr_GetFloat(inst, 3);
        float length = MathF.Sqrt(direction[1] * direction[1] + direction[0] * direction[0] + direction[2] * direction[2]);
        if (0f <= -length) length = 1f;
        float inverse = 1f / length;
        for (int axis = 0; axis < 3; ++axis) direction[axis] = direction[axis] * inverse * magnitude;
        float[] angles = ReadVec(ent + GE.r_currentAngles);
        float[] basis = new float[9];
        GscBuiltinsCommon.AnglesToAxis(angles, basis);
        float forward = basis[1] * direction[1] + basis[0] * direction[0] + basis[2] * direction[2];
        float left = basis[4] * direction[1] + basis[3] * direction[0] + basis[5] * direction[2];
        uint tr = ent + EntityApos;
        WriteVec(ent + MoverPositionsAngles + MpPos3, angles);
        mem.I32(tr + TrajectoryDuration) = (int)((double)duration * 1000.0);
        mem.I32(tr + TrajectoryTime) = unchecked(level_time - (int)(delay * -1000f));
        WriteVec(tr + TrajectoryBase, angles);
        WriteVec(tr + TrajectoryDelta, [forward, 0f, BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(left) ^ unchecked((int)0x80000000))]);
        mem.U8(tr) = 5;
    }

    // ===== t6mp 005350f0: ScriptEntCmdGetCommandTimes(out total, out accel, out decel) (server 005f1480) =====
    // Parameter 1 is the total time (not positive: the parameter error "total time must be positive"; below 1 ms it is 1 ms); parameters
    // 2 and 3 the acceleration and deceleration times (default 0, negative: parameter errors); together they may not exceed the total time
    // by more than the 1.0000005 slack (the total is then that slack's product, else the error "accel time plus decel time is greater than
    // total time").
    void ScriptEntCmdGetCommandTimes(out float total, out float accel, out float decel)
    {
        total = (float)GscVm.Scr_GetFloat(inst, 1);
        if (!(total > 0f) && !float.IsNaN(total))
            GscVm.Scr_ParamError(inst, 1, "total time must be positive");                       // 00535114 00645aa0
        if (MoverMinimumTime > total)
            total = MoverMinimumTime;
        uint count = GscVm.Scr_GetNumParam(inst);
        accel = decel = 0f;
        if (count > 2)
        {
            accel = (float)GscVm.Scr_GetFloat(inst, 2);
            if (accel < 0f)
                GscVm.Scr_ParamError(inst, 2, "accel time must be nonnegative");
            if (count > 3)
            {
                decel = (float)GscVm.Scr_GetFloat(inst, 3);
                if (decel < 0f)
                    GscVm.Scr_ParamError(inst, 3, "decel time must be nonnegative");
            }
        }
        float sum = accel + decel;
        if (sum > total)
        {
            float limit = total * MoverTimeSlack;
            if (sum > limit)
            {
                GscVm.Scr_Error(inst, "accel time plus decel time is greater than total time", false);   // 005351ee 005bf5e0
                return;
            }
            total = limit;
        }
    }

    /// <summary>The shortest total time of a move (t6mp c5693c: 0.001) and the slack accel + decel may exceed it by (c65640: 1.0000005).</summary>
    const float MoverMinimumTime = 0.001f, MoverTimeSlack = 1.0000004768371582f;

    // ===== t6mp 006792a0: moveto(origin, time [, accel, decel]) (server 005f15e0) =====
    void ScriptEntCmd_MoveTo(scr_entref_t entref)
    {
        uint ent = ScriptMoverEntity(entref);
        float[] target = new float[3];
        GscVm.Scr_GetVector(inst, 0, target);                                                   // 00679321 006be970
        ScriptEntCmdGetCommandTimes(out float total, out float accel, out float decel);         // 00679335
        mem.U32(ent + GE.flags) &= 0x7fffffff;                                                  // 0067933a
        float[] current = ReadVec(ent + GE.r_currentOrigin);
        ScriptMover_SetupMove(ent + EntityPos, target, total, accel, decel, current, ent + MoverPositionsPos);   // 006793aa
        SV_LinkEntity(ent);                                                                     // 006793b0
    }

    // ===== t6mp 00514ea0: ScriptEnt_MoveAxis(entref, axis) (server 005f1b40): movex / movey / movez(delta, time [, accel, decel]) =====
    void ScriptEnt_MoveAxis(scr_entref_t entref, int axis)
    {
        uint ent = ScriptMoverEntity(entref);
        float delta = (float)GscVm.Scr_GetFloat(inst, 0);                                       // 00514efc
        ScriptEntCmdGetCommandTimes(out float total, out float accel, out float decel);         // 00514f14
        float[] target = ReadVec(ent + GE.r_currentOrigin);
        mem.U32(ent + GE.flags) &= 0x7fffffff;                                                  // 00514f41
        target[axis] = target[axis] + delta;                                                    // 00514f51..00514f76 (x87 add stored as float)
        float[] current = ReadVec(ent + GE.r_currentOrigin);
        ScriptMover_SetupMove(ent + EntityPos, target, total, accel, decel, current, ent + MoverPositionsPos);   // 00514fc5
        SV_LinkEntity(ent);
    }

    // ===== t6mp 0054b0e0: rotateto(angles, time [, accel, decel]) (server 005f1d20) =====
    // Each axis turns by the shortest way: target = current + (((target - current) / 360) - floor(... + 0.5)) * 360.
    void ScriptEntCmd_RotateTo(scr_entref_t entref)
    {
        uint ent = ScriptMoverEntity(entref);
        float[] wanted = new float[3];
        GscVm.Scr_GetVector(inst, 0, wanted);                                                   // 0054b161
        ScriptEntCmdGetCommandTimes(out float total, out float accel, out float decel);         // 0054b175
        float[] target = new float[3];
        for (int i = 0; i < 3; ++i)
        {
            float current = mem.F32(ent + GE.r_currentAngles + (uint)i * 4);
            target[i] = NormalizeAngleSigned(wanted[i] - current) + current;                    // 0054b190..0054b206
        }
        float[] now = ReadVec(ent + GE.r_currentAngles);
        ScriptMover_SetupMove(ent + EntityApos, target, total, accel, decel, now, ent + MoverPositionsAngles);   // 0054b27e
        SV_LinkEntity(ent);
    }

    // ===== t6mp 004665e0: ScriptEnt_RotateAxis(entref, axis) (server 005f1eb0): rotatepitch / rotateyaw / rotateroll(delta, time [, accel, decel]) =====
    void ScriptEnt_RotateAxis(scr_entref_t entref, int axis)
    {
        uint ent = ScriptMoverEntity(entref);
        float delta = (float)GscVm.Scr_GetFloat(inst, 0);                                       // 0046665c
        ScriptEntCmdGetCommandTimes(out float total, out float accel, out float decel);         // 00466674
        float[] target = ReadVec(ent + GE.r_currentAngles);
        float[] now = [target[0], target[1], target[2]];
        target[axis] = target[axis] + delta;                                                    // 004666ae..004666c7
        ScriptMover_SetupMove(ent + EntityApos, target, total, accel, decel, now, ent + MoverPositionsAngles);   // 004666f1
        SV_LinkEntity(ent);
    }
    // ===== t6mp 0085aa60: setfovforkillcam(fov) =====
    // Only for a script mover (eType 6, "The SetFOVForKillcam command only works on script mover entities."); the fov is 0..120
    // ("The SetFOVForKillcam fov valid range is [0,120]."), stored as the byte at ent + 0x90 (entityState_s.un2).
    void ScriptEnt_SetFovForKillcam(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);                                                      // 0085aa6c 0057df30
        if (mem.I16(ent + GE.s_eType) != 6)
            GscVm.Scr_Error(inst, "The SetFOVForKillcam command only works on script mover entities.\n", false);   // 0085aa87 005bf5e0
        int fov = GscVm.Scr_GetInt(inst, 0);                                                    // 0085aa95
        if (fov < 0 || fov > 0x78)
            GscVm.Scr_Error(inst, "The SetFOVForKillcam fov valid range is [0,120].\n", false);
        mem.U8(ent + (uint)(GL.gentity_t.s + GL.entityState_s.un2)) = (byte)fov;                // 0085aab9
    }

    // ===== t6mp 005f4460: getnumconnectedplayers() (server 005c5b90) =====
    // The clients in the active state (5) among the first com_maxclients, unless a cinematic is playing (none on the server).
    void GScr_GetNumConnectedPlayers()
    {
        int count = 0;
        for (int i = 0; i < DvarInt("com_maxclients"); ++i)
            if (svs_clients[i].state == CS_ACTIVE)
                ++count;
        GscVm.Scr_AddInt(inst, count);                                                          // 005f44a4 00523b50
    }
    // ===== t6mp 005aa7d0: movegravity(velocity, time) (server 005f1720) =====
    // A velocity with a non-finite component is the Scr_Error "invalid velocity parameter in movegravity command: %f %f %f".
    void ScriptEntCmd_GravityMove(scr_entref_t entref)
    {
        uint ent = ScriptMoverEntity(entref);
        float[] velocity = new float[3];
        GscVm.Scr_GetVector(inst, 0, velocity);                                                 // 005aa84f
        if (IsNonFinite(velocity[0]) || IsNonFinite(velocity[2]) || IsNonFinite(velocity[1]))
            GscVm.Scr_Error(inst, GscFormat.va("invalid velocity parameter in movegravity command: %f %f %f", (double)velocity[0], (double)velocity[1], (double)velocity[2]), false);   // 005aa8d3 (%f)
        float time = (float)GscVm.Scr_GetFloat(inst, 1);                                        // 005aa8ea
        ScriptMover_GravityMove(ent, velocity, time);                                           // 005aa900 0085bde0
    }

    static bool IsNonFinite(float v) => (BitConverter.SingleToInt32Bits(v) & 0x7f800000) == 0x7f800000;

    // ===== t6mp 0085bde0: ScriptMover_GravityMove(mover, velocity, time) (server 005f1240) =====
    // A gravity trajectory (type 6) from the current origin with the given velocity for time seconds; currentOrigin follows it.
    void ScriptMover_GravityMove(uint ent, float[] velocity, float time)
    {
        uint tr = ent + EntityPos;
        mem.I32(tr + TrajectoryTime) = level_time;
        mem.I32(tr + TrajectoryDuration) = (int)(time * MillisecondsPerSecond);
        CopyVec(tr + TrajectoryBase, ent + GE.r_currentOrigin);
        WriteVec(tr + TrajectoryDelta, velocity);
        mem.U8(tr) = 6;
        Span<float> now = stackalloc float[3];
        BG_EvaluateTrajectory(tr, level_time, now);
        for (int i = 0; i < 3; ++i)
            mem.F32(ent + GE.r_currentOrigin + (uint)i * 4) = now[i];
        SV_LinkEntity(ent);
    }

    // ===== t6mp 0042f2c0: rotatevelocity(angular velocity, time [, accel, decel]) (server 005f22d0) =====
    void ScriptEntCmd_RotateVelocity(scr_entref_t entref)
    {
        uint ent = ScriptMoverEntity(entref);
        float[] speed = new float[3];
        GscVm.Scr_GetVector(inst, 0, speed);                                                    // 0042f341
        ScriptEntCmdGetCommandTimes(out float total, out float accel, out float decel);         // 0042f355
        float[] angles = ReadVec(ent + GE.r_currentAngles);
        ScriptMover_SetupMoveSpeed(ent + EntityApos, speed, total, accel, decel, angles, ent + MoverPositionsAngles);   // 0042f398
        WriteVec(ent + GE.r_currentAngles, angles);
        SV_LinkEntity(ent);
    }
}
