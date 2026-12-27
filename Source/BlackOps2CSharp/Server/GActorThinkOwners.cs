using System.Numerics;

namespace T6.Game;

// Owners Actor_Think (t6zm 00410d50) reaches each frame around the state Think.
internal sealed partial class T6ServerGame
{
    // ===== t6zm 00492610: Actor_UpdatePathNodes =====
    // With enable_moving_paths 1 (and the static path flag d66028, 1 in the image) a path whose every node belongs to
    // the same moving parent entity is carried along with that mover.
    void Actor_UpdatePathNodes(uint actor)
    {
        if (DvarInt("enable_moving_paths") != 1)
            return;
        uint path = actor + 0x540;
        if (!(mem.I16(path + 0x380) > 0))                                                      // 0049263a 0061a7e0
            return;
        int parent = -1;
        bool mixed = false;
        int length = mem.I16(actor + 0x8c2);
        for (int i = 0; i < length && !mixed; ++i)
        {
            int node = mem.I32(actor + 0x558 + (uint)(i * 0x1c));
            if (node == -1)
                continue;
            int owner = PathNode_ParentEntity(node);                                            // 00492683 005dac40
            if (parent == -1)
                parent = owner;
            else if (parent != owner)
                mixed = true;
        }
        if (mixed || parent == -1 || parent == 0x3fe)
            return;
        if ((uint)parent >= T6GameMemory.MAX_GENTITIES)
            return;
        MoverInfo? mover = SvGetMoverInfo(T6GameMemory.Ent(parent));
        if (mover == null)
            return;
        Span<float> v = stackalloc float[3];
        for (int i = length - 1; i >= 0; --i)
        {
            uint pt = path + (uint)(i * 0x1c);
            v[0] = mem.F32(pt); v[1] = mem.F32(pt + 4); v[2] = mem.F32(pt + 8);
            mover.ApplyRotationTranslation(v);
            mem.F32(pt) = v[0]; mem.F32(pt + 4) = v[1]; mem.F32(pt + 8) = v[2];
            v[0] = mem.F32(pt + 0xc); v[1] = mem.F32(pt + 0x10); v[2] = 0f;
            mover.ApplyRotation(v);
            mem.F32(pt + 0xc) = v[0]; mem.F32(pt + 0x10) = v[1];
        }
        // vFinalGoal (+0x390)
        uint goal = path + 0x390;
        v[0] = mem.F32(goal); v[1] = mem.F32(goal + 4); v[2] = mem.F32(goal + 8);
        mover.ApplyRotationTranslation(v);
        mem.F32(goal) = v[0]; mem.F32(goal + 4) = v[1]; mem.F32(goal + 8) = v[2];
        // lookaheadDir (+0x3a8): retail 00789b50 calls mover_info_apply_rotation then mover_info_apply_rotation_xy
        uint lookDir = path + 0x3a8;
        v[0] = mem.F32(lookDir); v[1] = mem.F32(lookDir + 4); v[2] = mem.F32(lookDir + 8);
        mover.ApplyRotation(v);
        mem.F32(lookDir) = v[0]; mem.F32(lookDir + 4) = v[1]; mem.F32(lookDir + 8) = v[2];
        v[0] = mem.F32(lookDir); v[1] = mem.F32(lookDir + 4); v[2] = 0f;
        mover.ApplyRotation(v);
        mem.F32(lookDir) = v[0]; mem.F32(lookDir + 4) = v[1];
        // vCurrPoint (+0x3e4)
        uint curr = path + 0x3e4;
        v[0] = mem.F32(curr); v[1] = mem.F32(curr + 4); v[2] = mem.F32(curr + 8);
        mover.ApplyRotationTranslation(v);
        mem.F32(curr) = v[0]; mem.F32(curr + 4) = v[1]; mem.F32(curr + 8) = v[2];
    }

    // ===== t6zm 005dac40 -> 00518be0 (server 007b4d20): the moving parent of a path node =====
    // A node without spawnflags 0x100 (or not in pathnodeParentMap_) answers the default world parent (entity 0x3fe).
    int PathNode_ParentEntity(int nodeIndex) => GetPathnodeParent(PathNodeAt(PathNodes, nodeIndex)).EntNum;

    // ===== t6zm 005cfb80: the actor's movement sounds (g_pPhys = phys; footsteps when alive; foliage) =====
    void AIPhys_ActorSounds(uint physics)
    {
        if (mem.I32(physics + 0x38) != 0)
            AIPhys_Footsteps(physics);                                                          // 005cfb91 00903ed0
        AIPhys_FoliageSounds(physics);                                                          // 005cfb97 004472d0
    }

    // ===== t6zm 00903ed0: AIPhys_Footsteps (phys @ESI) =====
    // Grounded walking physics (types 1, 2, 5, 6) accumulate iMsec; every 500 ms the entity raises the footstep event
    // (event 2) with its species' footstep parameter.
    void AIPhys_Footsteps(uint physics)
    {
        int timer = mem.I32(physics + 0x1c);
        mem.I32(physics + 0x1c) = 0;
        if (mem.U16(physics + 0x18) == 0x3ff)
            return;
        int type = mem.I32(physics + 0x40);
        if (type is not (1 or 2 or 5 or 6))
            return;
        timer += mem.I32(physics + 0x48);
        mem.I32(physics + 0x1c) = timer;
        if (timer < 500)
            return;
        // 00903f0b: AI_EV_FOOTSTEP from the physics entity at the physics origin to its sentient's enemies, radius 0.
        uint entity = T6GameMemory.Ent(mem.I32(physics + 0x3c));
        int teams = EnemyTeamFlags(mem.I32(mem.U32(entity + GL.gentity_t.sentient) + 4));        // 00903f2f 00409e20
        Actor_BroadcastPointEvent(entity, 2, teams, AIPhys_ReadVector(physics), 0f);            // 00903f3f 00458d60
        mem.I32(physics + 0x1c) %= 500;                                                         // 00903f4d idiv
    }

    // ===== t6zm 004472d0: AIPhys_FoliageSounds =====
    // Moving faster than bg_foliagesnd_minspeed, the actor checks (on the foliage interval scaled between the slow and
    // fast intervals by speed) whether a shrunk hull at its origin is inside foliage (contents 2) and raises event 1.
    void AIPhys_FoliageSounds(uint physics)
    {
        float vx = mem.F32(physics + 0xc), vy = mem.F32(physics + 0x10);
        float speed = MathF.Sqrt(vy * vy + vx * vx);
        float min = DvarFloat("bg_foliagesnd_minspeed");
        if (min > speed)
        {
            if (DvarInt("bg_foliagesnd_resetinterval") + mem.I32(physics + 0x6c) < level_time)
                mem.I32(physics + 0x6c) = 0;
            return;
        }
        // x87: (float)(speed - min) / (max - min), rounded to float; clamped to 1 when above.
        float above = (float)((double)speed - min);
        double ratio = above / ((double)DvarFloat("bg_foliagesnd_maxspeed") - min);
        float frac = ratio > 1.0 ? 1f : (float)ratio;
        int slow = DvarInt("bg_foliagesnd_slowinterval"), fast = DvarInt("bg_foliagesnd_fastinterval");
        int interval = (int)((float)(fast - slow) * frac + (float)slow);
        if (mem.I32(physics + 0x6c) + interval >= level_time)
            return;
        Vector3 mins = AIPhys_ReadVector(physics + 0x4c) * 0.75f;                              // d251cc
        Vector3 maxs = new(mem.F32(physics + 0x58) * 0.75f, mem.F32(physics + 0x5c) * 0.75f,
            mem.F32(physics + 0x60) * BitConverter.Int32BitsToSingle(0x3f666666));              // bccfdc 0.9
        Vector3 origin = AIPhys_ReadVector(physics);
        uint actor = physics - 0x1b90;
        if (activeActorOwners.TryGetValue(actor, out var owner))
            owner.Proximity.UpdateTrace(origin, origin, mins, maxs, 0x2838013);                 // 00447458 00683870
        int number = mem.I32(physics + 0x3c);
        T6Trace trace = GTraceWorld.HandlerTrace(origin, mins, maxs, origin, number, 2);        // 00447496 006f0360
        if (!trace.StartSolid) return;
        G_AddEvent(T6GameMemory.Ent(number), 1, 0);                                             // 004474b8 005970c0
        mem.I32(physics + 0x6c) = level_time;
    }

    // ===== t6zm 00699490 (server 0079a9c0): Actor_UpdateLookAt =====
    void Actor_UpdateLookAt(uint actor)
    {
        if (mem.U8(actor + 0x29f) == 0)                                                         // bLookAtSetup
            return;
        bool active = mem.U8(actor + 0x29e) != 0                                                // bDoLookAt
            && mem.F32(actor + 0x290) != 0f                                                     // fLookAtAnimYawLimit
            && mem.F32(actor + 0x294) != 0f;                                                    // fLookAtYawLimit
        if (!active && mem.F32(actor + 0x284) == 0f)                                            // fLookAtTurnAngle
            return;
        int remain = mem.I32(actor + 0x2a0) - level_time;                                       // iLookAtBlendEndTime
        if (remain < 0) remain = 0;
        float yawLimit = mem.F32(actor + 0x294) - remain * mem.F32(actor + 0x2a8);              // fLookAtLimitBlendRate
        if (yawLimit < 0f) yawLimit = 0f;
        else if (yawLimit > 180f) yawLimit = 180f;
        Actor_UpdateEyeInformation(actor);
        Vector3 delta = new(
            mem.F32(actor + 0x278) - mem.F32(actor + 0x244),
            mem.F32(actor + 0x27c) - mem.F32(actor + 0x248),
            mem.F32(actor + 0x280) - mem.F32(actor + 0x24c));
        Vector3 lookAngles = T6Angles.VecToAngles(delta);
        float targetAngle = 0f;
        if (active)
        {
            uint ent = mem.U32(actor + 4);
            targetAngle = T6Angles.AngleSubtractFloat(mem.F32(ent + GE.r_currentAngles + 4), lookAngles.Y);
            if (targetAngle < -yawLimit) targetAngle = -yawLimit;
            else if (targetAngle > yawLimit) targetAngle = yawLimit;
        }
        float diff = targetAngle - mem.F32(actor + 0x284);
        if (MathF.Abs(diff) < 1f)
        {
            mem.F32(actor + 0x284) = targetAngle;
            mem.F32(actor + 0x288) = 0f;
            return;
        }
        float speed = mem.F32(actor + 0x288);                                                   // fLookAtTurnSpeed
        float accel = mem.F32(actor + 0x28c);                                                   // fLookAtTurnAccel
        bool negated = false;
        if (targetAngle < 0f || (targetAngle == 0f && diff < 0f))
        {
            speed = -speed;
            targetAngle = -targetAngle;
            diff = -diff;
            negated = true;
        }
        float newSpeed;
        if (diff < 0f)
        {
            if (diff < speed * 0.1f * -1f)
                newSpeed = speed - accel * 0.05f;
            else
            {
                speed *= 1.5f;
                if (speed > -10f) newSpeed = -10f;
                else if (diff < speed * 0.1f * -1f) newSpeed = diff * 10f * -1f - 0.1f;
                else newSpeed = speed;
            }
        }
        else
        {
            if (speed * 0.1f < diff)
                newSpeed = accel * 0.05f + speed;
            else
            {
                speed -= speed * 0.5f;
                if (speed < 10f) newSpeed = 10f;
                else if (speed * 0.1f < diff) newSpeed = diff * 10f + 0.1f;
                else newSpeed = speed;
            }
        }
        float maxSpeed = accel * 0.22f;
        if (maxSpeed < newSpeed) newSpeed = maxSpeed;
        if (negated)
        {
            newSpeed = -newSpeed;
            targetAngle = -targetAngle;
        }
        float oldAngle = mem.F32(actor + 0x284);
        mem.F32(actor + 0x288) = newSpeed;
        float nextAngle = newSpeed * 0.05f + oldAngle;
        mem.F32(actor + 0x284) = nextAngle;
        bool between = targetAngle <= oldAngle ? targetAngle < nextAngle : nextAngle < targetAngle;
        if (!between)
        {
            mem.F32(actor + 0x288) = 0f;
            mem.F32(actor + 0x284) = targetAngle;
        }
    }

    // ===== t6zm 008f8d80: Actor_UpdateActorInfo =====
    // level_bgs.actorinfo[actorIndex] (0232a798, 0x4f4 each; the actor's finish context): indices, the scripted animation,
    // the model and the six attachment model / tag names (copied only when they changed), attachIgnoreCollision; the
    // actor's animation-state record (+d4..+134) mirrors them; the entity state carries the index (+54) and team (+5c).
    bool Actor_UpdateActorInfo(uint ent)
    {
        uint actor = mem.U32(ent + GL.gentity_t.actor);
        int index = (int)((actor - LevelU32(GL.level_locals_t.actors)) / ActorSize);
        byte[] info = actorFinishContexts.TryGetValue(actor, out var context) ? context
            : throw Trap(0x008f8db4, "Actor_UpdateActorInfo: the actor has no level_bgs.actorinfo record");
        bool changed = false;
        void PutInt(int offset, int value) => System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(offset, 4), value);
        void PutName(int offset, string value)
        {
            var field = info.AsSpan(offset, 0x40);
            int length = field.IndexOf((byte)0);
            if (length < 0) length = 0x40;
            if (System.Text.Encoding.Latin1.GetString(field[..length]) == value) return;          // strcmp
            changed = true;
            field.Clear();                                                                      // I_strncpyz 0041c220
            var bytes = System.Text.Encoding.Latin1.GetBytes(value);
            bytes.AsSpan(0, Math.Min(bytes.Length, 0x3f)).CopyTo(field);
        }
        string ConfigName(ushort modelIndex) => S(sl.SL_ConvertToString(sv_configstrings[modelIndex + 0x436]));   // 004ae1c0 / 0047bbf0
        PutInt(8, index);
        PutInt(0xc, mem.I32(ent + GE.s_number));
        mem.I32(actor + 0xd4) = index;
        mem.I32(actor + 0xd8) = mem.I32(ent + GE.s_number);
        PutInt(0x3e4, 0);
        mem.I32(actor + 0x134) = 0;
        uint scripted = mem.U32(ent + 0x230);                                                   // 006a8150 is constant true
        if (scripted != 0)
        {
            int anim = G_ScriptedAnimationBytes(ent).Length >= 0x62
                ? System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(G_ScriptedAnimationBytes(ent).Slice(0x60, 2)) : 0;
            PutInt(0x3e4, anim);
            mem.I32(actor + 0x134) = anim;
        }
        ushort model = mem.U16(ent + 0x16c);
        mem.I32(actor + 0xdc) = model;
        PutName(0x30, ConfigName(model));
        for (int i = 0; i < 6; ++i)
        {
            ushort attach = mem.U16(ent + 0x2ac + (uint)i * 2);
            if (attach == 0)
            {
                info[0x70 + i * 0x40] = 0;
                info[0x1f0 + i * 0x40] = 0;
                mem.I32(actor + 0xe0 + (uint)i * 4) = 0;
                mem.I32(actor + 0xf8 + (uint)i * 4) = 0;
                continue;
            }
            mem.I32(actor + 0xe0 + (uint)i * 4) = attach;
            PutName(0x70 + i * 0x40, ConfigName(attach));
            string tag = S(sl.SL_ConvertToString(mem.U16(ent + 0x2ac + 0x26 + (uint)i * 2)));
            mem.I32(actor + 0xf8 + (uint)i * 4) = G_TagIndex(tag);                               // 0047e890
            PutName(0x1f0 + i * 0x40, tag);
        }
        PutInt(0x3a4, mem.I32(ent + 0x180));                                                    // attachIgnoreCollision
        mem.I32(actor + 0x110) = mem.I32(ent + 0x180);
        mem.I32(ent + 0x54) = index;
        int team = mem.I32(mem.U32(ent + GL.gentity_t.sentient) + 4);
        if (team != 9) mem.I32(ent + 0x5c) = team;
        return changed;
    }


    // ===== t6zm 006273b0: SV_UpdateMoverRecord =====
    // An entity standing on (or tag-linked to) a carrying mover (eFlags2 bit 31) is itself recorded as a mover; any
    // other clears the bit.
    void SV_UpdateMoverRecord(uint ent)
    {
        static bool Carrying(T6ServerGame game, int number) => number >= 0 && number < game.level_num_entities &&
            (game.mem.U32(T6GameMemory.Ent(number) + 8) & 0x80000000) != 0;
        bool onMover = Carrying(this, mem.I16(ent + 0xda));
        uint tag = mem.U32(ent + GL.gentity_t.tagInfo);
        bool linked = tag != 0 && mem.U32(tag) != 0 && Carrying(this, mem.I32(mem.U32(tag)));
        if (!onMover && !linked)
        {
            mem.U32(ent + 8) &= 0x7fffffff;
            return;
        }
        mem.U32(ent + 8) |= 0x80000000;
        if (SvMoversCount < MaxSvMovers)
        {
            SvMoversAdd(ent);
            SvUpdateMoverInfoCurrent(ent, level_time);
        }
    }

    // ===== t6zm 00458560 (server 00795a40): Actor_OrientPitchToGround =====
    void Actor_OrientPitchToGround(uint ent, bool smooth)
    {
        uint actor = mem.U32(ent + GL.gentity_t.actor);
        if (mem.U8(actor + 0x229) == 0)                                                         // ProneInfo.orientPitch
            return;
        uint mask = mem.U32(ent + GE.clipmask) & 0xfdff7fff;
        float yaw = mem.F32(ent + GE.r_currentAngles + 4);
        Vector3 origin = EntOrigin(ent);
        int number = mem.I32(ent + GE.s_number);
        Actor_YawVectors(yaw, out Vector3 forward, out _);
        float plant = Actor_SetBodyPlantAngle(number, mask, origin, origin, forward, out float pitch);
        float height = plant - origin.Z;
        if (0f > height)
        {
            int hitNum = -1;
            bool clear = SV_SightTraceCapsule(ref hitNum, [origin.X, origin.Y, origin.Z], [-15f, -15f, 0f], [15f, 15f, 48f],
                [origin.X, origin.Y, origin.Z - 1f], new SightContext(mask, StaticModels: false, Locational: false));
            height = clear ? 0f : BitConverter.Int32BitsToSingle(hitNum);
        }
        if (smooth)
        {
            pitch = Actor_ApproachPlantAngle(mem.F32(actor + 0x238), pitch);
            float currentHeight = mem.F32(actor + 0x234), delta = height - currentHeight;
            const float maxHeightStep = 0.6f;
            if (MathF.Abs(delta) > maxHeightStep)
                height = (0f <= delta ? 1f : -1f) * maxHeightStep + currentHeight;
        }
        mem.F32(actor + 0x238) = pitch;                                                         // ProneInfo.fTorsoPitch
        mem.F32(actor + 0x234) = height;                                                        // ProneInfo.fBodyHeight
        // s.lerp.u.actor.proneInfo.fBodyPitch (+0x68): (short)floorf(pitch * 182.0389f + 0.5f)
        mem.I16(ent + 0x68) = (short)MathF.Floor(pitch * BitConverter.Int32BitsToSingle(0x433609f5) + 0.5f);
    }

    // ===== t6zm 008fe180 (server 00798a90): Actor_Exposed_Reacquire_Move =====
    void Actor_Exposed_Reacquire_Move(uint actor, int moveMode)
    {
        Actor_SetOrientMode(actor, 4);                                                          // AI_ORIENT_TO_ENEMY_OR_MOTION (syncedMelee -> DONT_CHANGE)
        Actor_MoveAlongPathWithTeam(actor, moveMode, false, true);
    }

    // ===== t6zm 008fe1b0 (server 00798ae0): Actor_ReacquireDoneBehavior =====
    void Actor_ReacquireDoneBehavior(uint actor)
    {
        uint sentient = mem.U32(actor + 8);
        uint target = Actor_GetTargetSentient(actor);
        if (mem.U32(sentient + 0x64) == 0 && target != 0)                                       // pClaimedNode == NULL
        {
            uint targetEnt = mem.U32(target);
            uint ent = mem.U32(actor + 4);
            float dx = mem.F32(targetEnt + GE.r_currentOrigin) - mem.F32(ent + GE.r_currentOrigin);
            float dy = mem.F32(targetEnt + GE.r_currentOrigin + 4) - mem.F32(ent + GE.r_currentOrigin + 4);
            float dz = mem.F32(targetEnt + GE.r_currentOrigin + 8) - mem.F32(ent + GE.r_currentOrigin + 8);
            if (dy * dy + dx * dx + dz * dz < 65536f)                                           // __real_47800000 (256^2)
            {
                Actor_ClearPath(actor);
                mem.I32(actor + 0x338) = level_time + 5000;                                     // nodeSelect.nextFindBestCoverTime
                return;
            }
        }
        Actor_SetOrientMode(actor, 4);                                                          // AI_ORIENT_TO_ENEMY_OR_MOTION (syncedMelee -> DONT_CHANGE)
        Actor_MoveAlongPathWithTeam(actor, 2, false, true);                                     // AI_MOVE_WALK = 2
    }
}
