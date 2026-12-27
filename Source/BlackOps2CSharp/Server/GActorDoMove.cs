using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// The actor's physical move: Actor_UpdateOriginAndAngles (t6zm 005ff9a0) and its owners. actor_physics_t is
// actor+1b90 (vOrigin +1b90, vVelocity +1b9c, groundEntNum +1ba8, iFootstepTimer +1bac, bHasGroundPlane +1bb0,
// groundplaneSlope +1bb4, vWishDelta +1bbc, ePhysicsType +1bd0, fGravity +1bd4, iHitEntnum +1c84, vHitOrigin +1c88,
// vHitNormal +1c94, bStuck +1ca0). Every owner is transcribed from the ZM disassembly at the cited address.
internal sealed partial class T6ServerGame
{
    const uint ActorPhys = 0x1b90;

    // PhysicsInputs (the dodge / move-away retry snapshot): velocity, groundEntNum, bHasGroundPlane,
    // groundplaneSlope, iFootstepTimer.
    readonly record struct ActorPhysicsInputs(Vector3 Velocity, ushort Ground, int GroundPlane, uint Slope, int Footstep);

    ActorPhysicsInputs AIPhys_SaveInputs(uint actor) => new(AIPhys_ReadVector(actor + 0x1b9c), mem.U16(actor + 0x1ba8),
        mem.I32(actor + 0x1bb0), mem.U32(actor + 0x1bb4), mem.I32(actor + 0x1bac));

    // ===== t6zm 008f9140: Actor_PhysicsRestoreInputs (actor @ECX, inputs @EAX) =====
    void Actor_PhysicsRestoreInputs(uint actor, ActorPhysicsInputs inputs)
    {
        AIPhys_WriteVector(actor + 0x1b9c, inputs.Velocity);
        mem.U16(actor + 0x1ba8) = inputs.Ground;
        mem.I32(actor + 0x1bb0) = inputs.GroundPlane;
        mem.U32(actor + 0x1bb4) = inputs.Slope;
        mem.I32(actor + 0x1bac) = inputs.Footstep;
    }

    void Actor_PhysicsOriginFromEntity(uint actor) =>
        AIPhys_WriteVector(actor + ActorPhys, AIPhys_ReadVector(mem.U32(actor + 4) + GE.r_currentOrigin));

    void Actor_ClearDodgeFlags(uint actor) => mem.U32(mem.U32(actor + 4) + GE.flags) &= 0xe7ffffff;

    // ===== t6zm 005ff9a0: Actor_UpdateOriginAndAngles (ECX) =====
    void Actor_UpdateOriginAndAngles(uint actor)
    {
        if (mem.I32(actor + 0x528) == 8) return;                                                // AI_ANIM_NOPHYSICS
        uint ent = mem.U32(actor + 4);
        uint tag = mem.U32(ent + GL.gentity_t.tagInfo);
        if (tag != 0)
        {
            Actor_UpdateLinkedOriginAndAngles(actor, ent, tag);
            return;
        }
        using (T6Profile.Scope("actor.think.state.postthink.origin.angles")) Actor_UpdateAnglesAndDelta(actor);   // 005ffb26 0056cc50
        Actor_SimulateChildrenPhysics(actor);                                                   // 005ffb2c 008f9ac0
        using (T6Profile.Scope("actor.think.state.postthink.origin.domove")) Actor_DoMove(actor);   // 005ffb36 005932e0
        using (T6Profile.Scope("actor.think.state.postthink.origin.glass")) GlassSv_PredictTouch(mem.U32(actor + 4));   // 005ffb3f 0061b1c0
        int hit = mem.I32(actor + 0x1c84);
        if (mem.U32(T6GameMemory.Ent(hit) + GL.gentity_t.sentient) != 0 && mem.U8(actor + 0x98c) == 0)
            Actor_StartTeamMoveWait(actor);                                                     // 005ffb6d 00689ff0
    }

    // ===== t6zm 005ff9c6..005ffb1f: Actor_UpdateOriginAndAngles, the tag-linked arm =====
    void Actor_UpdateLinkedOriginAndAngles(uint actor, uint ent, uint tag)
    {
        bool yawOnly = mem.U8(actor + 0x1b1) != 0;                                              // orientation.fixedLinkYawOnly
        if (mem.U8(tag + 0xa) != 0)                                                             // tagInfo.blendToParent
        {
            Actor_BlendTagToParent(tag);                                                        // 005ff9da 008f99c0
            yawOnly &= mem.U8(tag + 0xb) != 0;                                                  // tagInfo.blendOnlyYaw
        }
        bool set = G_SetFixedLinkNonPlayer(ent, yawOnly, out Vector3 linked);                   // 005ffa02 00690f90
        if (!set && mem.U8(tag + 0xc) != 0)                                                     // tagInfo.collisionPhysics
        {
            Vector3 origin = AIPhys_ReadVector(ent + GE.r_currentOrigin);
            mem.I32(actor + 0x1bd0) = 6;                                                        // AIPHYS_ZONLY_PHYSICS_ABSOLUTE
            mem.F32(actor + 0x1bbc) = linked.X - origin.X;
            mem.F32(actor + 0x1bc0) = linked.Y - origin.Y;
            mem.F32(actor + 0x1bc4) = 0f;
            Actor_DoMove(actor);                                                                // 005ffa5a 005932e0
        }
        if (mem.U16(actor + 0x8c0) != 0) Actor_ClearPath(actor);                                // 005ffa62..005ffa8e
        mem.Clear(actor + 0x1b9c, 12);                                                          // Physics.vVelocity
        mem.Clear(actor + 0x1bbc, 12);                                                          // Physics.vWishDelta
        if (mem.U8(tag + 0xa) == 0) G_CalcTagAxis(ent, true);                                   // 005ffad2 004c3280
        Span<float> axis = stackalloc float[9], angles = stackalloc float[3];
        uint info = mem.U32(ent + GL.gentity_t.tagInfo);
        for (int i = 0; i < 9; ++i) axis[i] = mem.F32(info + 0x14 + (uint)i * 4);
        T6.Content.Gsc.GscBuiltinsCommon.AxisToAngles(axis, angles);                            // 005ffae8 005872d0
        WriteVec(ent + 0x48, angles.ToArray());                                                 // s.lerp.apos.trDelta
        for (uint c = 0; c < 3; ++c) mem.F32(ent + 0x24 + c * 4) = mem.F32(info + 0x38 + c * 4); // s.lerp.pos.trDelta
        byte handle = mem.U8(ent + GL.gentity_t.avoidHandle);
        if (handle != T6Avoidance.Invalid) avoidance.Disable(handle);                           // 005ffb17 00582780
    }

    // ===== t6zm 008f99c0: Actor_BlendTagToParent (tagInfo @ESI) =====
    // The link's local rotation moves halfway toward identity (an unnormalised quaternion lerp, then 0053b670) and its
    // offset a quarter of the way toward the parent's origin.
    void Actor_BlendTagToParent(uint tag)
    {
        Span<float> axis = stackalloc float[9], q = stackalloc float[4];
        for (int i = 0; i < 9; ++i) axis[i] = mem.F32(tag + 0x14 + (uint)i * 4);
        T6.Content.Gsc.GscBuiltinsCommon.AxisToQuat(axis, q);                                  // 008f99cd 004479f0
        for (int i = 0; i < 3; ++i) q[i] = -q[i] * 0.5f + q[i];
        q[3] = (1f - q[3]) * 0.5f + q[3];
        T6ServerDObjMath.QuatToAxis(new Quaternion(q[0], q[1], q[2], q[3]), axis);              // 008f9a51 0053b670
        for (int i = 0; i < 9; ++i) mem.F32(tag + 0x14 + (uint)i * 4) = axis[i];
        for (uint c = 0; c < 3; ++c)
        {
            float v = mem.F32(tag + 0x38 + c * 4);
            mem.F32(tag + 0x38 + c * 4) = (0f - v) * 0.25f + v;
        }
    }

    // ===== t6zm 00690f90: G_SetFixedLinkNonPlayer(ent, yawOnly, mask, outOrigin) =====
    // The entity takes the link's world transform (local tag axis x parent axis, 004a4df0): its origin, and its angles
    // (or only the yaw of the forward axis).
    bool G_SetFixedLinkNonPlayer(uint ent, bool yawOnly, out Vector3 origin)
    {
        uint info = mem.U32(ent + GL.gentity_t.tagInfo);
        Span<float> parent = stackalloc float[12], local = stackalloc float[12], result = stackalloc float[12];
        G_CalcTagParentAxis(ent, parent);                                                       // 00690fa5 006b1240
        for (int i = 0; i < 12; ++i) local[i] = mem.F32(info + 0x14 + (uint)i * 4);
        LinkMultiply43(local, parent, result);
        for (int c = 0; c < 3; ++c) mem.F32(ent + GE.r_currentOrigin + (uint)c * 4) = result[9 + c];
        if (yawOnly)
            mem.F32(ent + GE.r_currentAngles + 4) = Actor_VecToYaw(result[0], result[1]);       // 00690ff6 00579730
        else
        {
            Span<float> angles = stackalloc float[3];
            T6.Content.Gsc.GscBuiltinsCommon.AxisToAngles(result[..9], angles);                // 00691012 005872d0
            WriteVec(ent + GE.r_currentAngles, angles.ToArray());
        }
        origin = new(result[9], result[10], result[11]);
        return true;
    }

    // ===== t6zm 008f9ac0: Actor_SimulateChildrenPhysics =====
    // Only a tag-linked child that is itself an actor is simulated; an entity without such a child returns at once.
    void Actor_SimulateChildrenPhysics(uint actor)
    {
        uint child = mem.U32(mem.U32(actor + 4) + GL.gentity_t.tagChildren);
        while (child != 0)
        {
            if (mem.U32(child + GL.gentity_t.actor) != 0)
            {
                if (mem.U8(mem.U32(child + GL.gentity_t.tagInfo) + 0xc) == 0) return;
                throw Trap(0x008f9b1d, "Actor_SimulateChildrenPhysics: a linked child actor with collision physics is not ported");
            }
            child = mem.U32(mem.U32(child + GL.gentity_t.tagInfo) + 4);
        }
    }

    // t6zm 030bc2f4: the server glass count GlassesServer::Init (0062e3d0) takes from GetGlasses_FastFile (0056def0:
    // DB_GetAllXAssetOfType_FastFile(ASSET_TYPE_GLASSES, max 1), the first winning Glasses asset); none counts 0.
    internal int GlassesServer_GlassCount()
    {
        foreach (var asset in Database.AssetsOfType(XAssetType.Glasses))
            return Database.Memory.I32(asset.Header + L.Glasses.numGlasses);
        return 0;
    }

    // ===== t6zm 0044d360: Path_IsGoingDown (path @ECX) =====
    bool Path_IsGoingDown(uint path)
    {
        int length = mem.I16(path + 0x380);
        if (length <= 1) return false;
        float last = mem.F32(path + (uint)(length * 0x1c) - 0x14), previous = mem.F32(path + (uint)(length * 0x1c) - 0x30);
        return last > previous + 4f;                                                            // c62604
    }

    // ===== t6zm 005932e0: Actor_DoMove (ECX) =====
    void Actor_DoMove(uint actor)
    {
        uint ent = mem.U32(actor + 4);
        ushort oldGround = mem.U16(actor + 0x1ba8);
        int type = mem.I32(actor + 0x1bd0);
        if (type != 1 && type != 6)
        {
            // 0059332a 006a9af0 YawVectors(fDesiredBodyYaw): forward (cos, sin, 0), right (sin, -cos, 0).
            T6View.SinCos(mem.F32(actor + 0x164) * 0.0174532924f, out float sin, out float cos);
            Vector3 forward = new(cos, sin, 0f), right = new(sin, -cos, 0f);
            float wx = mem.F32(actor + 0x1bbc), wy = mem.F32(actor + 0x1bc0), wz = mem.F32(actor + 0x1bc4);
            float x = forward.X * wx, y = forward.Y * wx, z = forward.Z * wx;
            float ny = -wy;
            x = right.X * ny + x;
            y = right.Y * ny + y;
            z = right.Z * ny + z;
            z = z + wz;
            mem.F32(actor + 0x1bbc) = x;
            mem.F32(actor + 0x1bc0) = y;
            mem.F32(actor + 0x1bc4) = z;
        }
        mem.F32(actor + 0x1bd4) = mem.U16(ent + 0x17c) == scr_const["moon_gravity"]
            ? DvarFloat("bg_moonGravity") : DvarFloat("bg_gravity");                            // 00593403 Dvar_GetFloat
        mem.U8(actor + 0x26a0) = Path_IsGoingDown(actor + 0x540) ? (byte)1 : (byte)0;          // 00593417 0044d360
        bool code = mem.I32(actor + 0x528) == 1 && mem.U8(actor + 0x520) != 0 && Actor_HasPathLength(actor) &&
            mem.U16(actor + 0x9b0) == 0;
        bool fallback;
        if (code)
            fallback = Actor_DoMoveCode(actor);
        else if (mem.U16(actor + 0x9b0) != 0 && type != 3 && ((mem.U32(actor) >> 3) & 1) != 0)
        {
            if (Actor_PhysicsMoveAway(actor) != 0) fallback = false;                            // 00593476 008fa5f0
            else if (mem.I32(actor + 0x528) == 1 && Actor_HasPathLength(actor)) fallback = Actor_DoMoveCode(actor);
            else fallback = true;
        }
        else
        {
            Actor_ClearDodgeFlags(actor);
            Actor_PhysicsOriginFromEntity(actor);
            fallback = Actor_Physics(actor) == 0;                                               // 0059353b 0053ebf0
        }
        if (fallback) Actor_DoMoveSnapToNode(actor);
        // 005937ce: publish the physics origin.
        AIPhys_WriteVector(ent + GE.r_currentOrigin, AIPhys_ReadVector(actor + ActorPhys));
        mem.I32(actor + 0x1bd0) = 0;
        ushort ground = mem.U16(actor + 0x1ba8);
        if ((mem.U32(ent + 8) & 0x80000000) == 0 || ground != 0x3ff || -300f > mem.F32(actor + 0x1ba4))
            mem.U16(ent + 0xda) = ground;
        if (oldGround != ground)
            GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["groundEntChanged"], 0);   // 00593854 0069f070
    }

    // 005934a2: the code-move arm; never falls back to the node snap.
    bool Actor_DoMoveCode(uint actor)
    {
        if (Actor_PhysicsAndDodge(actor) == 0) return false;                                    // 005934a4 008fb580
        if (mem.F32(actor + 0x8f0) > 4f && mem.F32(actor + 0x1bc4) > 0f &&
            mem.F32(mem.U32(actor + 4) + GE.r_currentOrigin + 8) >= mem.F32(actor + 0x1b98))
            return false;
        uint sentient = mem.U32(actor + 8);
        if (mem.U8(sentient + 0x71) != 0)                                                       // bNearestNodeBad
        {
            mem.U8(sentient + 0x70) = 0;                                                        // 005934f8 0069dd80
            Sentient_NearestNode(sentient);                                                     // 00593500 005f87d0
        }
        return false;
    }

    // 0059354b: physics failed: stand on the nearest path node in a 384 x 128 cylinder (the last of equal distances),
    // the step limited to +8 up, -8 down past an 18 drop, none for a shallower drop.
    void Actor_DoMoveSnapToNode(uint actor)
    {
        Vector3 origin = AIPhys_ReadVector(mem.U32(actor + 4) + GE.r_currentOrigin);
        var nodes = new PathSortEntry[64];
        int count = Path_NodesInCylinder([origin.X, origin.Y, origin.Z], default, false, 384f, 128f, nodes, 64,
            0xffffffffu, 0);                                                                    // 005935a4 004088f0
        uint best = 0;
        float bestDist = float.MaxValue;
        for (int i = 0; i < count; ++i)
        {
            Vector3 d = PathNodeOrigin(nodes[i].Node) - origin;
            float dist = d.Y * d.Y + d.X * d.X + d.Z * d.Z;
            if (!(dist > bestDist))
            {
                bestDist = dist;
                best = nodes[i].Node;
            }
        }
        if (best == 0) return;
        float dz = PathNodeOrigin(best).Z - origin.Z;
        if (dz > 8f) dz = 8f;
        else if (0f > dz) dz = -18f > dz ? -8f : 0f;
        AIPhys_WriteVector(actor + ActorPhys, origin);
        mem.F32(actor + 0x1b98) = mem.F32(actor + 0x1b98) + dz;
        mem.F32(actor + 0x1ba4) = 0f;
    }

    // ===== t6zm 005b45e0: Path_IsTrimmed (path @ECX) =====
    bool Path_IsTrimmed(uint path)
    {
        int length = mem.I16(path + 0x380);
        if (length - 1 <= mem.I16(path + 0x386)) return false;
        uint last = path + (uint)((length - 1) * 0x1c);
        if (mem.I32(last + 0x18) < 0 || mem.I32(last - 0x1c + 0x18) < 0) return false;
        if ((mem.U32(path + 0x3d0) & 0x20) != 0) return false;
        if (0.001f >= mem.F32(path + 0x3c4)) return false;                                      // c5afc4 (COMISS/JAE)
        if (length == mem.I16(path + 0x382))
        {
            // 004db400: the final goal is exactly the last point (UCOMISS, ordered equality).
            if (mem.F32(path + 0x3e4) == mem.F32(last) && mem.F32(path + 0x3e8) == mem.F32(last + 4) &&
                mem.F32(path + 0x3ec) == mem.F32(last + 8))
                return false;
        }
        return true;
    }

    // ===== t6zm 00599700: Vec2NormalizeTo(v, out) -> length =====
    static float Vec2NormalizeTo(float x, float y, out float ox, out float oy)
    {
        float length = MathF.Sqrt(x * x + y * y);
        float divisor = -length < 0f ? length : 1f;
        float inverse = 1f / divisor;
        ox = x * inverse;
        oy = inverse * y;
        return length;
    }

    // ===== t6zm 008f8ff0: Actor_Physics_GetLeftOrRightDodge(actor @EAX, dodgeRight, length) =====
    uint Actor_Physics_GetLeftOrRightDodge(uint actor, bool right, float length)
    {
        uint flags = mem.U32(mem.U32(actor + 4) + GE.flags);
        float nx = mem.F32(actor + 0x1c94), ny = mem.F32(actor + 0x1c98);
        if (right)
        {
            if ((flags & 0x8000000) == 0)
            {
                mem.F32(actor + 0x1bbc) = -(ny * length);
                mem.F32(actor + 0x1bc0) = nx * length;
            }
            else
            {
                mem.F32(actor + 0x1bbc) = mem.F32(actor + 0x1bbc) - ny * length * 0.33f;       // c7b8f8
                mem.F32(actor + 0x1bc0) = nx * length * 0.33f + mem.F32(actor + 0x1bc0);
            }
            return 0x10000000;
        }
        if ((flags & 0x10000000) == 0)
        {
            mem.F32(actor + 0x1bbc) = ny * length;
            mem.F32(actor + 0x1bc0) = -(nx * length);
        }
        else
        {
            mem.F32(actor + 0x1bbc) = ny * length * 0.33f + mem.F32(actor + 0x1bbc);
            mem.F32(actor + 0x1bc0) = mem.F32(actor + 0x1bc0) - nx * length * 0.33f;
        }
        return 0x8000000;
    }

    // Vec2Normalize of the physics hit normal (in place).
    void Actor_NormalizeHitNormal(uint actor)
    {
        float nx = mem.F32(actor + 0x1c94), ny = mem.F32(actor + 0x1c98);
        float length = MathF.Sqrt(nx * nx + ny * ny);
        if (!(-length < 0f)) length = 1f;
        float inverse = 1f / length;
        mem.F32(actor + 0x1c94) = nx * inverse;
        mem.F32(actor + 0x1c98) = ny * inverse;
    }

    // ===== t6zm 008fb580: Actor_PhysicsAndDodge (actor @EAX) =====
    int Actor_PhysicsAndDodge(uint actor)
    {
        uint ent = mem.U32(actor + 4);
        var inputs = AIPhys_SaveInputs(actor);
        Actor_PhysicsOriginFromEntity(actor);
        if (Actor_Physics(actor) == 0)
        {
            Actor_ClearDodgeFlags(actor);
            return 0;
        }
        int hit = mem.I32(actor + 0x1c84);
        if (hit == 0x3ff)
        {
            Actor_ClearDodgeFlags(actor);
            return 1;
        }
        uint dodge = 0;
        if (mem.U8(actor + 0x1ca0) == 0 && Actor_IsDodgeEntity(actor, hit) != 0 && Path_IsTrimmed(actor + 0x540))
        {
            float wx = mem.F32(actor + 0x1bbc), wy = mem.F32(actor + 0x1bc0);
            float dx = mem.F32(actor + 0x1b90) - (wx + mem.F32(ent + GE.r_currentOrigin));
            float dy = mem.F32(actor + 0x1b94) - (mem.F32(ent + GE.r_currentOrigin + 4) + wy);
            float moved = MathF.Sqrt(dy * dy + dx * dx);
            float delta = MathF.Sqrt(wx * wx + wy * wy);
            if ((double)(moved / delta) > 0.1)                                                  // c495f8 (COMISD)
            {
                uint pathDir = actor + 0x514 + (uint)(mem.I16(actor + 0x8c0) * 0x1c);           // pts[len - 2].fDir2D
                float length = MathF.Sqrt(wx * wx + wy * wy);
                for (int attempts = 0; ;)
                {
                    float wishX = mem.F32(actor + 0x924) - mem.F32(actor + 0x1c88);
                    float wishY = mem.F32(actor + 0x928) - mem.F32(actor + 0x1c8c);
                    Actor_NormalizeHitNormal(actor);
                    length *= 0.75f;                                                            // c7b918
                    bool right = mem.F32(pathDir + 4) * wishX >= wishY * mem.F32(pathDir);
                    dodge = Actor_Physics_GetLeftOrRightDodge(actor, right, length);
                    Actor_PhysicsRestoreInputs(actor, inputs);
                    Actor_PhysicsOriginFromEntity(actor);
                    if (Actor_Physics(actor) == 0)
                    {
                        Actor_ClearDodgeFlags(actor);
                        return 0;
                    }
                    if (mem.U8(actor + 0x1ca0) != 0 || Actor_IsDodgeEntity(actor, mem.I32(actor + 0x1c84)) == 0) break;
                    if (++attempts >= 2) break;
                }
            }
        }
        uint dodgeFlags = mem.U32(ent + GE.flags) & 0x18000000;
        bool recalc;
        if (dodgeFlags == 0) recalc = false;
        else if (dodge == 0 || dodge == dodgeFlags)
        {
            recalc = false;
            Actor_ClearDodgeFlags(actor);
        }
        else
        {
            Actor_ClearDodgeFlags(actor);
            recalc = true;
        }
        mem.U32(ent + GE.flags) |= dodge;
        int newHit = mem.I32(actor + 0x1c84);
        if (newHit == 0x3ff)
        {
            mem.I32(actor + 0x1c84) = hit;
            return 1;
        }
        if (!recalc)
        {
            recalc = 0.001f >= mem.F32(actor + 0x904);                                          // 008fb8f8 00414d40
            if (!recalc)
            {
                float length = Vec2NormalizeTo(mem.F32(actor + 0x1bbc), mem.F32(actor + 0x1bc0), out float ox, out float oy);
                float progress = oy * (mem.F32(actor + 0x1b94) - mem.F32(ent + GE.r_currentOrigin + 4)) +
                    ox * (mem.F32(actor + 0x1b90) - mem.F32(ent + GE.r_currentOrigin));
                recalc = length * 0.25f > progress;                                             // be4e7c
            }
        }
        int dodgeEntity;
        if (mem.U32(T6GameMemory.Ent(hit) + GL.gentity_t.sentient) != 0) dodgeEntity = hit;
        else if (mem.U32(T6GameMemory.Ent(newHit) + GL.gentity_t.sentient) != 0) dodgeEntity = newHit;
        else
        {
            if (recalc && svs_time - mem.I32(actor + 0x914) >= 1000)
            {
                short length = mem.I16(actor + 0x8c0);
                Actor_RecalcPath(actor);                                                        // 008fb9b8 00577f60
                if (length == mem.I16(actor + 0x8c0)) return 0;
            }
            mem.I32(actor + 0x1c84) = hit;
            return 1;
        }
        mem.U16(actor + 0x8cc) = (ushort)dodgeEntity;                                           // Path.wDodgeEntity
        if (mem.I16(actor + 0x8c4) == 0) mem.I16(actor + 0x8c4) = -1;                           // Path.wDodgeCount
        if (!recalc)
        {
            mem.I32(actor + 0x1c84) = 0x3ff;
            return 1;
        }
        if (mem.U32(T6GameMemory.Ent(hit) + GL.gentity_t.sentient) != 0)
            mem.I32(actor + 0x1c84) = hit;
        return 1;
    }

    // ===== t6zm 00577f60: Actor_RecalcPath (ECX) =====
    void Actor_RecalcPath(uint actor)
    {
        if (!Actor_HasPathLength(actor)) return;
        uint path = actor + 0x540;
        bool allowLinks = ((mem.U32(path + 0x3d0) >> 4) & 1) != 0;                             // 00577fab 004d8fc0
        Actor_ClearPath(actor);
        mem.U32(actor + 0x910) |= 0x80;
        uint sentient = mem.U32(actor + 8);
        mem.U8(sentient + 0x70) = 0;
        uint from = Sentient_NearestNode(sentient);                                             // 00577ff6 005f87d0
        if (from == 0) return;
        var input = Actor_NewPathFindInput(this, actor);                                        // 00578009 005f62e0
        input.StartPosition = mem.U32(actor + 4) + GE.r_currentOrigin;
        input.GoalPosition = actor + 0x8d0;                                                     // Path.vFinalGoal
        input.NodeFrom = from;
        input.AllowNegotiationLinks = allowLinks ? 1 : 0;
        input.UseChokePoints = mem.U8(actor + 0x93a) != 0 ? 1 : 0;
        input.IgnoreBadPlaces = mem.F32(actor + 0x53c) == 0f ? 1 : 0;
        Path_FindPath(ref input);                                                               // 00578060 0061a9c0
        mem.U32(actor + 0x910) |= 0x80;
    }

    // ===== t6zm 005a2b90: crandom on the shared holdrand (d47834): (rand >> 17) * 2^-15 * 2 - 1 =====
    float Actor_CRandom()
    {
        animHoldrand_ = unchecked(animHoldrand_ * 0x343fdu + 0x269ec3u);
        return (float)((double)(int)(animHoldrand_ >> 17) * BitConverter.Int32BitsToSingle(0x38000000) * 2.0 - 1.0);
    }

    // ===== t6zm 00647540: G_GetPlayerViewDirection(ent, forward, right, up) =====
    Vector3 G_GetPlayerViewForward(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        if ((mem.U32(client + 0x100) & 0x10000000) != 0)                                        // 00507290: a vehicle seat's view
            throw Trap(0x00647554, "G_GetPlayerViewDirection: the vehicle-seat view direction is not ported");
        T6View.AngleVectors(AIPhys_ReadVector(client + 0x1f8), out Vector3 forward, out _, out _);   // 0061cd90 -> 004865f0
        return forward;
    }

    // ===== t6zm 008f9190: Actor_CalcultatePlayerPushDelta(actor @EAX, player @ECX, out @ESI) =====
    float Actor_CalcultatePlayerPushDelta(uint actor, uint player, out float outX, out float outY)
    {
        Vector3 self = AIPhys_ReadVector(mem.U32(actor + 4) + GE.r_currentOrigin), other = AIPhys_ReadVector(player + GE.r_currentOrigin);
        float dx = self.X - other.X, dy = self.Y - other.Y;
        uint client = mem.U32(player + GE.client);
        float vx = mem.F32(client + 0x34), vy = mem.F32(client + 0x38);
        float speed = MathF.Sqrt(vx * vx + vy * vy);
        float divisor = -speed < 0f ? speed : 1f;
        float inverse = 1f / divisor;
        float x = vx * inverse, y = vy * inverse;
        if (speed == 0f)
        {
            Vector3 forward = G_GetPlayerViewForward(player);                                   // 008f923c 00647540
            float length = MathF.Sqrt(forward.Y * forward.Y + forward.X * forward.X);
            float d = -length < 0f ? length : 1f;
            float i = 1f / d;
            x = forward.X * i;
            y = forward.Y * i;
        }
        outX = y;
        outY = -x;
        if (0f > outY * dy + y * dx)
        {
            outX = -y;
            outY = x;
        }
        float push = 60f > speed ? 60f : speed;                                                 // c7b934
        return push * 0.05f;                                                                    // c1df04
    }

    // ===== t6zm 00483270: Actor_IsAtNodeOffset (actor @ECX): on the claimed node's offset position =====
    bool Actor_IsAtNodeOffset(uint actor)
    {
        uint node = mem.U32(mem.U32(actor + 8) + 0x64);
        if (node == 0) return false;
        Vector3 origin = AIPhys_ReadVector(mem.U32(actor + 4) + GE.r_currentOrigin);
        float z = origin.Z - Database.Memory.F32(node + 0x20);
        if (z * z > 6400f) return false;
        float x = mem.F32(actor + 0x998) - origin.X, y = mem.F32(actor + 0x99c) - origin.Y;
        return 225f >= y * y + x * x;                                                           // c310cc (COMISS/JB)
    }

    // ===== t6zm 008fa410: Actor_MoveAwayNoWorse(actor) =====
    // No other actor within 30 units of the new position that was not already that close; each blocked actor
    // without a close entity (and not on its node offset) takes this actor as its close entity.
    int Actor_MoveAwayNoWorse(uint actor)
    {
        int result = 1;
        uint actors = LevelU32(GL.level_locals_t.actors), self = mem.U32(actor + 4);
        ushort close = mem.U16(actor + 0x9b0);
        for (uint i = 0; i < GameObjectCount; ++i)
        {
            uint other = actors + i * ActorSize;
            if ((mem.U8(other) & 1) == 0 || other == actor) continue;
            uint otherEnt = mem.U32(other + 4);
            if (close != 0 && otherEnt == T6GameMemory.Ent(close - 1)) continue;
            Vector3 o = AIPhys_ReadVector(otherEnt + GE.r_currentOrigin);
            float x = o.X - mem.F32(actor + 0x1b90), y = o.Y - mem.F32(actor + 0x1b94);
            if (y * y + x * x >= 900f) continue;                                                // c0a248
            Vector3 s = AIPhys_ReadVector(self + GE.r_currentOrigin);
            x = o.X - s.X; y = o.Y - s.Y;
            if (900f > y * y + x * x) continue;
            if (MathF.Abs(s.Z - o.Z) >= 80f) continue;                                          // c5e64c
            if (mem.U16(other + 0x9b0) == 0 && !Actor_IsAtNodeOffset(other))
                EntHandle_SetEnt(other + 0x9b0, self);                                          // 008fa50d 005ab590
            result = 0;
        }
        return result;
    }

    // ===== t6zm 008fa540: Actor_PhysicsCheckMoveAwayNoWorse(actor @ECX, other @EAX, flags, distanceSqrd, lengthSqrd) =====
    bool Actor_PhysicsCheckMoveAwayNoWorse(uint actor, uint other, uint flags, float distanceSqrd, float lengthSqrd)
    {
        float px = mem.F32(actor + 0x1b90), py = mem.F32(actor + 0x1b94);
        float x = mem.F32(other + GE.r_currentOrigin) - px, y = mem.F32(other + GE.r_currentOrigin + 4) - py;
        if (!(y * y + x * x > distanceSqrd)) return false;
        uint self = mem.U32(actor + 4);
        x = mem.F32(self + GE.r_currentOrigin) - px; y = mem.F32(self + GE.r_currentOrigin + 4) - py;
        if (!(y * y + x * x > lengthSqrd)) return false;
        if (Actor_MoveAwayNoWorse(actor) == 0) return false;
        Actor_ClearDodgeFlags(actor);
        mem.U32(self + GE.flags) |= flags;
        return true;
    }

    // ===== t6zm 008fa5f0: Actor_PhysicsMoveAway (actor @EAX) =====
    int Actor_PhysicsMoveAway(uint actor)
    {
        uint self = mem.U32(actor + 4);
        uint other = T6GameMemory.Ent(mem.U16(actor + 0x9b0) - 1);
        var inputs = AIPhys_SaveInputs(actor);
        Actor_PhysicsOriginFromEntity(actor);
        float distanceSqrd, length, lengthSquared, vx, vy;
        if (mem.U32(other + GE.client) == 0)
        {
            float dx = mem.F32(actor + 0x1b90) - mem.F32(other + GE.r_currentOrigin);
            float dy = mem.F32(actor + 0x1b94) - mem.F32(other + GE.r_currentOrigin + 4);
            float distance = MathF.Sqrt(dy * dy + dx * dx);
            float divisor = -distance < 0f ? distance : 1f;
            float inverse = 1f / divisor;
            vx = dx * inverse; vy = dy * inverse;
            if (distance == 0f)
            {
                vx = Actor_CRandom();                                                           // 008fa70e 005a2b90
                vy = Actor_CRandom();
                float l = MathF.Sqrt(vy * vy + vx * vx);
                float d = -l < 0f ? l : 1f;
                float i = 1f / d;
                vx *= i; vy *= i;
            }
            distanceSqrd = distance * distance;
            Span<float> rotation = stackalloc float[2], translation = stackalloc float[3];
            Actor_GetAnimDeltas(actor, rotation, translation);                                  // 008fa7a0 004de740
            lengthSquared = translation[1] * translation[1] + translation[0] * translation[0];
            if (BitConverter.Int32BitsToSingle(0x40100001) > lengthSquared)
                lengthSquared = BitConverter.Int32BitsToSingle(0x40100001);                     // c4ff94
            length = MathF.Sqrt(lengthSquared);
        }
        else
        {
            float x = mem.F32(other + GE.r_currentOrigin) - mem.F32(actor + 0x1b90);
            float y = mem.F32(other + GE.r_currentOrigin + 4) - mem.F32(actor + 0x1b94);
            distanceSqrd = x * x + y * y;
            length = Actor_CalcultatePlayerPushDelta(actor, other, out vx, out vy);              // 008fa807 008f9190
            lengthSquared = length * length;
        }
        float lengthSqrd = lengthSquared * 0.25f;                                               // be4e7c
        mem.F32(actor + 0x1bbc) = vx * length;
        mem.F32(actor + 0x1bc0) = vy * length;
        if (Actor_Physics(actor) == 0)
        {
            Actor_ClearDodgeFlags(actor);
            return 0;
        }
        {
            float px = mem.F32(actor + 0x1b90), py = mem.F32(actor + 0x1b94);
            float x = mem.F32(other + GE.r_currentOrigin) - px, y = mem.F32(other + GE.r_currentOrigin + 4) - py;
            if (y * y + x * x > distanceSqrd)
            {
                float sx = mem.F32(self + GE.r_currentOrigin) - px, sy = mem.F32(self + GE.r_currentOrigin + 4) - py;
                if (sy * sy + sx * sx > lengthSqrd && Actor_MoveAwayNoWorse(actor) != 0)
                {
                    Actor_ClearDodgeFlags(actor);
                    return 1;
                }
            }
        }
        if (mem.U16(actor + 0x1ba8) == 0x3ff) return 1;
        for (int j = 0; j < 2; ++j)
        {
            if (mem.I32(actor + 0x1c84) == 0x3ff) break;
            Actor_NormalizeHitNormal(actor);
            length *= 0.75f;                                                                    // c7b918
            lengthSqrd *= 0.5625f;                                                              // bfd718
            bool right = vy * mem.F32(actor + 0x1c94) >= mem.F32(actor + 0x1c98) * vx;
            uint dodge = Actor_Physics_GetLeftOrRightDodge(actor, right, length);
            Actor_PhysicsRestoreInputs(actor, inputs);
            Actor_PhysicsOriginFromEntity(actor);
            if (Actor_Physics(actor) == 0)
            {
                Actor_ClearDodgeFlags(actor);
                return 0;
            }
            if (Actor_PhysicsCheckMoveAwayNoWorse(actor, other, dodge, distanceSqrd, lengthSqrd)) return 1;
        }
        mem.I32(actor + 0x1c84) = mem.I32(other + GE.s_number);
        uint otherActor = mem.U32(other + GL.gentity_t.actor);
        if (otherActor != 0 && mem.U16(otherActor + 0x9b0) == 0)
            EntHandle_SetEnt(otherActor + 0x9b0, self);                                         // 008faaf1 005ab590
        Actor_ClearDodgeFlags(actor);
        Actor_PhysicsRestoreInputs(actor, inputs);
        Actor_PhysicsOriginFromEntity(actor);
        return 1;
    }
}
