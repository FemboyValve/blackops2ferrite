using System.Numerics;
using T6.Content;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Whole paired ZM004de740. The animation result comes from the actual
    // entity's server DObj and retained tree, including authored delta tracks.
    // The no-tree arm deliberately leaves rotation untouched, as retail does.
    void Actor_GetAnimDeltas(uint actor, Span<float> rotation, Span<float> translation)
    {
        if (rotation.Length < 2 || translation.Length < 3)
            throw new ArgumentException("Actor animation delta buffers are too short");
        uint entity = mem.U32(actor + 4);
        var obj = Com_GetServerDObj(mem.I32(entity + GE.s_number)) ??
            throw Trap(0x004de755, "Actor_GetAnimDeltas: actual server DObj is missing");
        if (obj.ActorAnimationTree is not { } tree)
        {
            translation[..3].Clear();
            return;
        }
        T6XAnimCalc.XAnimCalcDelta(new T6XAnimDObj
        {
            Tree = tree, EntNum = obj.Entity + 1
        }, 0, rotation, translation, mem.U8(actor + 0x524) != 0);
        float scale = mem.F32(actor + 0x530);
        // COMISS/JBE skips zero, negative and unordered translation scales.
        if (scale > 0f)
            for (int i = 0; i < 3; ++i) translation[i] *= scale;
        // ZM004de7cf reads the debug dvar and discards the result. Unlike the
        // dedicated homolog it has no debug printing side effect.
    }

    // Whole paired ZM0040c8e0. level.time/50 uses signed truncation, followed
    // by signed remainder; retail advances the history at multiples of 500ms.
    void Actor_AddStationaryMoveHistory(uint actor)
    {
        Actor_PreflightMoveHistory(actor);
        if ((level_time / 50) % 10 == 0)
        {
            Actor_UpdateMoveHistory(actor);
            uint slot = actor + 0xba4 + (uint)(mem.I32(actor + 0xb9c) * 8);
            mem.F32(slot) = mem.F32(actor + 0x8e8) * 0.1f;
            mem.F32(slot + 4) = mem.F32(actor + 0x8ec) * 0.1f;
        }
        else
        {
            uint slot = actor + 0xba4 + (uint)(mem.I32(actor + 0xb9c) * 8);
            mem.F32(slot) = mem.F32(actor + 0x8e8) * 0.1f + mem.F32(slot);
            mem.F32(slot + 4) = mem.F32(actor + 0x8ec) * 0.1f + mem.F32(slot + 4);
        }
    }

    // ZM004d0620 normalizes pitch and both look/body yaw through00580250.
    void Actor_SetDesiredAngles(uint orientation, float pitch, float yaw)
    {
        mem.F32(orientation + 4) = T6GrenadeMath.AngleNormalize360(pitch);
        mem.F32(orientation + 8) = T6GrenadeMath.AngleNormalize360(yaw);
        mem.F32(orientation + 12) = T6GrenadeMath.AngleNormalize360(yaw);
    }

    // Whole paired ZM00603090. This consumer updates the actor's real look
    // vectors; no client presentation angles or synthetic tree are consumed.
    void Actor_UpdateLookAngles(uint actor)
    {
        uint orientation = actor + (mem.I32(actor + 0x1c4) != 0 ? 0x1c4u : 0x1b4u);
        float pitch = mem.F32(actor + 0x168), yaw = mem.F32(actor + 0x16c);
        float pitchDelta = Actor_MotionAngleDelta(mem.F32(orientation + 4), pitch);
        float yawDelta = Actor_MotionAngleDelta(mem.F32(orientation + 8), yaw);
        // Preserve original COMISS/JBE clamp order: unordered retains input.
        if (pitchDelta > 40f) pitchDelta = 40f;
        else if (-40f > pitchDelta) pitchDelta = -40f;
        if (yawDelta > 40f) yawDelta = 40f;
        else if (-40f > yawDelta) yawDelta = -40f;
        pitch = T6GrenadeMath.AngleNormalize360(pitch + pitchDelta);
        yaw = T6GrenadeMath.AngleNormalize360(yaw + yawDelta);
        mem.F32(actor + 0x168) = pitch;
        mem.F32(actor + 0x16c) = yaw;
        T6View.AngleVectors(new Vector3(pitch, yaw, 0f), out var forward, out var right, out var up);
        WriteVec(actor + 0x170, [forward.X, forward.Y, forward.Z]);
        WriteVec(actor + 0x17c, [right.X, right.Y, right.Z]);
        WriteVec(actor + 0x188, [up.X, up.Y, up.Z]);
    }

    static float Actor_MotionAngleDelta(float desired, float current)
    {
        float turns = (desired - current) * BitConverter.Int32BitsToSingle(0x3b360b61);
        return (turns - MathF.Floor(turns + 0.5f)) * 360f;
    }

    // Whole ZM00540140; unlike the dedicated homolog this takes BOTH pitch
    // and yaw changes. Every caller in0056cc50 passes pitch0.
    void Actor_ChangeAngles(uint actor, float pitchChange, float yawChange)
    {
        foreach (uint orientation in new[] { actor + 0x1b4, actor + 0x1c4 })
            Actor_SetDesiredAngles(orientation, mem.F32(orientation + 4) + pitchChange,
                mem.F32(orientation + 12) + yawChange);
        uint entity = mem.U32(actor + 4);
        mem.F32(entity + GE.r_currentAngles) = 0f;
        mem.F32(entity + GE.r_currentAngles + 4) = T6GrenadeMath.AngleNormalize360(
            mem.F32(entity + GE.r_currentAngles + 4) + yawChange);
        mem.F32(entity + GE.r_currentAngles + 8) = 0f;
        Actor_SetMotionLookAngles(actor, mem.F32(actor + 0x168) + pitchChange,
            mem.F32(actor + 0x16c) + yawChange);
    }

    void Actor_SetMotionLookAngles(uint actor, float pitch, float yaw)
    {
        pitch = T6GrenadeMath.AngleNormalize360(pitch);
        yaw = T6GrenadeMath.AngleNormalize360(yaw);
        mem.F32(actor + 0x168) = pitch;
        mem.F32(actor + 0x16c) = yaw;
        T6View.AngleVectors(new Vector3(pitch, yaw, 0f), out var forward, out var right, out var up);
        WriteVec(actor + 0x170, [forward.X, forward.Y, forward.Z]);
        WriteVec(actor + 0x17c, [right.X, right.Y, right.Z]);
        WriteVec(actor + 0x188, [up.X, up.Y, up.Z]);
    }

    // ===== t6zm 005253f0: Actor_DecideOrientation (ECX) =====
    // The jump table at 00525488: 1 DONT_CHANGE, 2 MOTION, 3 ENEMY (0049c4f0), 4 ENEMY_OR_MOTION (005e6fe0, then
    // 00903b20 on both of its results), 5 ENEMY_OR_MOTION_SIDESTEP (00903cc0), 6 GOAL (004d0620 to a claimed node's angle).
    void Actor_DecideOrientation(uint actor)
    {
        uint orientation = actor + (mem.I32(actor + 0x1c4) != 0 ? 0x1c4u : 0x1b4u);
        switch (mem.I32(orientation))
        {
            case 1: mem.U8(actor + 0x1aa) = 0; return;
            case 2: Actor_FaceMotion(actor, orientation); return;
            case 3: Actor_FaceEnemy(actor, orientation); return;
            case 4:
                _ = Actor_ShouldFaceMotion(actor);                                              // 00525435 005e6fe0
                Actor_FaceMotion(actor, orientation);
                return;
            case 5: Actor_FaceEnemyOrMotionSidestep(actor, orientation); return;
            case 6:
            {
                uint node = mem.U32(mem.U32(actor + 8) + 0x64);
                if (node != 0 && (Database.Memory.U32(node + 4) & 0x8000) != 0)
                    Actor_SetDesiredAngles(orientation, 0f, Database.Memory.F32(node + 0x24));
                return;
            }
        }
    }

    // ZM00903b20. Its EDI argument is the selected ai_orient_t owner, not
    // another actor record. History sums preserve the original slot order.
    void Actor_FaceMotion(uint actor, uint orientation)
    {
        bool angular = false;
        if (Actor_HasPath(actor) && mem.I32(actor + 0x528) == 1)
            angular = Actor_AngularYawEnabled();
        mem.U8(actor + 0x1aa) = 1;
        if (!Actor_HasPath(actor) || mem.I32(actor + 0x528) != 1) return;
        float x = 0f, y = 0f;
        if (angular) { x = mem.F32(actor + 0x1bbc); y = mem.F32(actor + 0x1bc0); }
        else
            for (uint i = 0; i < 10; ++i)
            {
                x = mem.F32(actor + 0xba4 + i * 8) + x;
                y = mem.F32(actor + 0xba8 + i * 8) + y;
            }
        bool retain = x == 0f && y == 0f;
        if (!retain && mem.U8(actor + 0x520) == 0)
        {
            float length = MathF.Sqrt(y * y + x * x);
            float scale = 1f / (length > 0f ? length : 1f);
            x *= scale; y *= scale;
            T6View.AngleVectors(new Vector3(0f, mem.F32(orientation + 12), 0f),
                out var facing, out _, out _);
            retain = y * facing.Y + x * facing.X >= BitConverter.Int32BitsToSingle(0x3f666666);
        }
        if (retain)
        {
            mem.U8(actor + 0x1aa) = 0;
            uint entity = mem.U32(actor + 4);
            Actor_SetDesiredAngles(orientation, mem.F32(entity + GE.r_currentAngles),
                mem.F32(entity + GE.r_currentAngles + 4));
        }
        else
        {
            Vector3 angles = T6Angles.VecToAngles(new Vector3(x, y, 0f));
            Actor_SetDesiredAngles(orientation, angles.X, angles.Y);
        }
    }

    // Named registration owners from the user's working reconstruction,
    // g_main_mp.cpp BG_RegisterServerDvars and BG/bg_misc.cpp BG_RegisterDvars.
    // Paired ZM bytes authenticate getter types, not initialized raw-address
    // bindings. Resolve the live registry each time, retaining its lifetime.
    T6.Content.LuiCod.Dvar Actor_MotionPolicy(string name, uint consumer) =>
        Dvar(name) ?? throw Trap(consumer, $"Actor motion: registered owner {name} is missing");

    bool Actor_AngularYawEnabled() => T6.Content.LuiCod.Dvars.Dvar_GetBool(
        Actor_MotionPolicy("ai_angularYawEnabled", 0x005e4715));
    bool Actor_UseFacingTranslation() => T6.Content.LuiCod.Dvars.Dvar_GetBool(
        Actor_MotionPolicy("ai_useFacingTranslation", 0x0056cd2b));
    float Actor_AngularYawAcceleration() => T6.Content.LuiCod.Dvars.Dvar_GetFloat(
        Actor_MotionPolicy("ai_angularYawAccelRate", 0x00608505));
    float Actor_AngularYawDeceleration() => T6.Content.LuiCod.Dvars.Dvar_GetFloat(
        Actor_MotionPolicy("ai_angularYawDecelFactor", 0x00608521));
    float Actor_TraversalMaximumZ() => T6.Content.LuiCod.Dvars.Dvar_GetFloat(
        Actor_MotionPolicy("tu13_zm_check_traversal_max_z", 0x008f966c));

    // ===== t6zm 00545590: AngleDelta(a, b) on the x87 stack: ((a - b) / 360 rounded to a float, less floor(that + 0.5)) * 360 =====
    static float Actor_AngleDeltaX87(float a, float b)
    {
        double turns = ((double)a - b) * BitConverter.Int32BitsToSingle(0x3b360b61);
        float stored = (float)turns;
        return (float)(((double)stored - Math.Floor(turns + 0.5)) * 360.0);
    }

    // ===== t6zm 006084d0: StepYaw(dt, yaw*, yawVelocity*, targetYaw, targetVelocity) =====
    // A bang-bang turn: accelerate (ai_angularYawAccelRate, signed by the turn's direction) towards the peak velocity that
    // still lets the decelerating phase (accel * -ai_angularYawDecelFactor) end at the target velocity, then decelerate.
    void Actor_StepYaw(float dt, ref float yaw, ref float velocity, float targetYaw, float targetVelocity)
    {
        float delta = Actor_AngleDeltaX87(targetYaw, yaw);                                       // 006084f0 00545590
        float accel = Actor_AngularYawAcceleration();                                           // 0060850a 005ff860
        if (0f > delta) accel = -accel;                                                         // FCOMIP/JBE, FCHS
        float decel = (float)-((double)Actor_AngularYawDeceleration() * accel);                // 0060852d, FMUL, FCHS
        float v = velocity;
        float numerator = targetVelocity * targetVelocity * accel - delta * 2f * accel * decel;
        numerator -= v * v * decel;
        float peak = MathF.Sqrt(numerator / (accel - decel));
        if (0f > delta) peak = -peak;
        float t1 = (peak - v) / accel;
        float accelTime = t1 - dt >= 0f ? dt : t1;                                              // COMISS/JB
        float remaining = dt;
        if (accelTime > 0f)
        {
            float next = accelTime * accel + v;
            yaw = (v + next) * accelTime * 0.5f + yaw;
            velocity = next;
            remaining = dt - accelTime;
        }
        float t2 = (targetVelocity - peak) / decel;
        float decelTime = t2 - remaining >= 0f ? remaining : t2;                                // COMISS/JAE
        if (decelTime > 0f)
        {
            float current = velocity;
            float next = decelTime * decel + current;
            yaw = (current + next) * decelTime * 0.5f + yaw;
            velocity = next;
        }
    }

    // Whole ZM0050d060, including the actual expiration stores.
    bool Actor_MotionIsProne(uint actor)
    {
        uint info = actor + 0x228;
        if (mem.U8(info + 2) == 0 || mem.U8(info) != 0 || mem.U8(info + 1) != 0) return false;
        int transition = mem.I32(info + 8), start = mem.I32(info + 4);
        if (transition < 0 && unchecked(start - transition) < level_time)
        { mem.U8(info + 2) = 0; return false; }
        if (transition > 0 && unchecked(start + transition) < level_time) mem.I32(info + 8) = 0;
        return true;
    }

    // ZM005e45f0 non-angular owner, with genuine server animation-rate input.
    // Angular StepYaw remains unported and is rejected before any store.
    void Actor_UpdateBodyAngle(uint actor)
    {
        uint orientation = actor + (mem.I32(actor + 0x1c4) != 0 ? 0x1c4u : 0x1b4u);
        uint entity = mem.U32(actor + 4);
        float desired = mem.F32(orientation + 12), current = mem.F32(entity + GE.r_currentAngles + 4);
        mem.U32(actor + 0x164) = mem.U32(orientation + 12);
        float delta = Actor_MotionAngleDelta(desired, current);
        if (delta == 0f && mem.I32(actor + 0x1a0) != 0)
        {
            GscVm.Scr_NotifyNum(inst, mem.I32(entity + GE.s_number), 0, scr_const["orientdone"], 0);
            mem.I32(actor + 0x1a0) = 0;
        }
        float yaw, velocity = 0f;
        if (Actor_AngularYawEnabled())                                                          // 005e4723 [0228c6c8]
        {
            // 005e47b4..005e4809: StepYaw over the 50 ms frame (c1df04) from the current yaw and angular velocity (+194).
            yaw = current;
            velocity = mem.F32(actor + 0x194);
            Actor_StepYaw(0.05f, ref yaw, ref velocity, mem.F32(actor + 0x164), 0f);           // 005e4804 006084d0
        }
        else
        {
            float rate = Actor_MotionIsProne(actor) ? 360f : 300f;
            rate = (float)((double)T6EntityAnimRates.For(Database).Server(mem.I32(entity + GE.s_number)) * rate);
            float maximum = rate * 0.05f;
            if (delta > maximum) delta = maximum;
            else if (-maximum > delta) delta = -maximum;
            yaw = current + delta;
        }
        mem.F32(entity + GE.r_currentAngles) = 0f;
        mem.F32(entity + GE.r_currentAngles + 4) = T6GrenadeMath.AngleNormalize360(yaw);
        mem.F32(entity + GE.r_currentAngles + 8) = 0f;
        mem.F32(actor + 0x194) = velocity;
    }

    // Admission must run before the original prefix's timed path retirement or
    // any wish/velocity write. Named owners use reconstruction-source authority;
    // angular StepYaw (006084d0) is ported.
    void Actor_PreflightUpdateAnglesAndDelta(uint actor, Span<float> rotation, Span<float> translation)
    {
        int mode = mem.I32(actor + 0x528);
        if (mode == 9) return; // actual POINT_RELATIVE early return skips the tail
        if (mode == 1 && mem.U8(actor + 0x520) != 0 && Actor_HasPath(actor) && mem.U16(actor + 0x9b0) == 0)
        {
            _ = Actor_UseFacingTranslation();
            if (mem.I32(actor + 0xc) != 2 || mem.F32(actor + 0x94c) > 15f)
                throw Trap(0x006c59e0, "Actor_UpdateAnglesAndDelta: path movement species/large-hull policy is incomplete");
        }
        if (mode == 1 && Actor_HasPath(actor)) Actor_PreflightMoveHistory(actor);
        // This is a read of the selected actual animation owner, not a zero
        // substitute or a second tree traversal. Resolve all consumed delta
        // tracks before timed path retirement, then reuse the result below.
        // Actor_GetAnimDeltas retains the original translation-only no-tree arm.
        if (mode is >= 2 and <= 7 or 10 ||
            mode == 1 && mem.U8(actor + 0x520) != 0 && Actor_HasPath(actor) && mem.U16(actor + 0x9b0) == 0)
            Actor_GetAnimDeltas(actor, rotation, translation);
    }

    // Paired ZM0056cc50 consumer. Normal arms use actual named registry owners
    // and orientation admission; the complete POINT_RELATIVE early return does
    // not require those policies. This is not a handler2/PostThink owner.
    void Actor_UpdateAnglesAndDelta(uint actor)
    {
        Span<float> rotation = stackalloc float[2];
        Span<float> translation = stackalloc float[3];
        Actor_PreflightUpdateAnglesAndDelta(actor, rotation, translation);
        int mode = mem.I32(actor + 0x528);
        if (mode != 1 && mem.I32(actor + 0x930) != 0 && unchecked(mem.I32(actor + 0x930) - level_time) <= 0)
        {
            Actor_ClearPath(actor);
            mem.I32(actor + 0x930) = 0;
        }
        uint entity = mem.U32(actor + 4);
        if (mode == 9)
        {
            mem.I32(actor + 0x1bd0) = 5;
            Actor_SetDesiredAngles(actor + 0x1b4, mem.F32(entity + GE.r_currentAngles),
                mem.F32(entity + GE.r_currentAngles + 4));
            mem.Clear(actor + 0x1b9c, 12);
            mem.Clear(actor + 0x1bbc, 12);
            return;
        }
        float yawChange = 0f;
        if (mode == 1)
        {
            if (mem.U8(actor + 0x520) != 0 && Actor_HasPath(actor) && mem.U16(actor + 0x9b0) == 0)
            {
                float distance = MathF.Sqrt(translation[1] * translation[1] + translation[0] * translation[0]);
                mem.I32(actor + 0x1bd0) = 1;
                Path_UpdateMovementDelta(actor, distance);
                Actor_PathEndActions(actor);
                if (Actor_UseFacingTranslation())
                {
                    T6View.AngleVectors(new Vector3(0f, mem.F32(entity + GE.r_currentAngles + 4), 0f),
                        out var facing, out _, out _);
                    mem.F32(actor + 0x1bbc) = facing.X * distance;
                    mem.F32(actor + 0x1bc0) = facing.Y * distance;
                    mem.F32(actor + 0x1bc4) = facing.Z * distance;
                }
            }
            else
            {
                if (Actor_HasPath(actor))
                {
                    Path_UpdateLookahead(actor + 0x540, new Vector3(mem.F32(entity + GE.r_currentOrigin),
                        mem.F32(entity + GE.r_currentOrigin + 4), mem.F32(entity + GE.r_currentOrigin + 8)),
                        Actor_IsDodgeEntity(actor, mem.I32(actor + 0x1c84)), 0, 1, 1);
                    Actor_AddStationaryMoveHistory(actor);
                }
                mem.I32(actor + 0x1bd0) = 1;
                mem.Clear(actor + 0x1bbc, 12);
            }
        }
        else if (mode is >= 2 and <= 7 or 10)
        {
            int physics = mode switch { 2 or 4 => 2, 3 => 1, 5 => 3, 6 => 4, 7 => 5, 10 => 7, _ => 0 };
            mem.I32(actor + 0x1bd0) = physics;
            mem.F32(actor + 0x1bbc) = mode == 3 ? 0f : translation[0];
            mem.F32(actor + 0x1bc0) = mode == 3 ? 0f : translation[1];
            mem.F32(actor + 0x1bc4) = mode is 5 or 6 or 10 ? translation[2] : 0f;
            if (mode != 2)
            {
                float squareZ = rotation[0] * rotation[0];
                float squareSum = rotation[1] * rotation[1] + squareZ;
                float reciprocalScale = 2f / squareSum;
                yawChange = (float)(Math.Atan2((double)rotation[1] * rotation[0] * reciprocalScale,
                    1d - (double)reciprocalScale * squareZ) * BitConverter.Int32BitsToSingle(0x42652ee0));
            }
        }
        if (yawChange != 0f) Actor_ChangeAngles(actor, 0f, yawChange);
        Actor_DecideOrientation(actor);
        Actor_UpdateBodyAngle(actor);
        Actor_UpdateLookAngles(actor);
    }
}
