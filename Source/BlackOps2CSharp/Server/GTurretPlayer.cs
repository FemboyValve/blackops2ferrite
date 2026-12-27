using System.Numerics;
using T6.Content.Gsc;
using TI = T6.Game.GL.TurretInfo;

namespace T6.Game;

// ============================================================================
// A player on a turret (Docs/T6VehiclePort.md, group 2): turret_use / G_ClientStopUsingTurret, the per-frame
// turret_think_client -> turret_track -> turret_clientaim chain, G_IsTurretUsable, the remote-control entry points and
// the player's turret script methods. Transcribed from the t6mp bodies; the dedicated server's Misc\turret.cpp and
// source_part128.cpp name them.
//
// t6mp never loads scr_const member 25 (the server's "deployed_turret"; 024e55ba is only read: 004088cc, 006253a3,
// 006d0abc and the three stores' absence in GScr_LoadConsts 00565f30), so the "classname == deployed_turret" arms compare
// against 0 and are not taken by an entity with a classname.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>scr_const member 25 (t6mp 024e55ba): never written by GScr_LoadConsts, so 0.</summary>
    ushort ScrConstDeployedTurret => scr_const.values[25];

    /// <summary>1 / 360 (t6mp 00c673e8, 0x3b360b61).</summary>

    /// <summary>AngleNormalize180 as t6mp inlines it (e.g. 004086fc..0040874a): t = a * (1 / 360); (t - floor(t + 0.5)) * 360,
    /// every step a float, the floor the SSE 2^23 trick.</summary>
    static float TurretAngleNormalize180(float angle)
    {
        float t = angle * TurretInv360;
        return (t - T6Angles.SseFloor(t + 0.5f)) * 360.0f;
    }

    /// <summary>AngleNormalize360 (t6mp 0062c920): t = a * (1 / 360); v = (t - floor(t)) * 360; v - 360 when that is not negative.</summary>
    static float TurretAngleNormalize360(float angle)
    {
        float t = angle * TurretInv360;
        float v = (t - T6Angles.SseFloor(t)) * 360.0f;
        float w = v - 360.0f;
        return w >= 0.0f ? w : v;
    }

    /// <summary>The clamp the bodies repeat (e.g. 00408757..00408784): min when min - v >= 0, else max when v - max >= 0, else v.</summary>
    static float TurretClampAngle(float v, float min, float max)
    {
        float upper = v - max >= 0.0f ? max : v;
        return min - v >= 0.0f ? min : upper;
    }

    // ===== t6mp 00702250: TeleportPlayer(player, origin, angles) (server 005a62e0) =====
    // The entity leaves the sectors while it moves: ps.origin = origin with z + 1, ps.eFlags bit 1 toggles (the teleport
    // bit), SetClientViewAngle (005633f0), an unlinked player's entity pitch is zeroed, the entity state follows
    // (BG_PlayerStateToEntityState 004ea960, snap 1, handler 1), r.currentOrigin = ps.origin; relinked when it was.
    internal void TeleportPlayer(uint player, ReadOnlySpan<float> origin, ReadOnlySpan<float> angles)
    {
        bool linked = mem.U8(player + GE.r_linked) != 0;
        SV_UnlinkEntity(player);                                                                // 0070225e 0062f350
        uint client = mem.U32(player + GE.client);
        mem.F32(client + GL.playerState_s.origin) = origin[0];
        mem.F32(client + GL.playerState_s.origin + 4) = origin[1];
        mem.F32(client + GL.playerState_s.origin + 8) = origin[2];
        mem.F32(client + GL.playerState_s.origin + 8) = mem.F32(client + GL.playerState_s.origin + 8) + 1.0f;
        mem.U32(client + GL.playerState_s.eFlags) ^= 2;
        SetClientViewAngle(player, angles[0], angles[1], angles[2]);                            // 007022a9 005633f0
        if (mem.U32(player + (uint)GL.gentity_t.tagInfo) == 0)
            mem.F32(player + GE.r_currentAngles) = 0.0f;
        BG_PlayerStateToEntityState(client, player, 1, 1);                                      // 007022d1 004ea960
        mem.F32(player + GE.r_currentOrigin) = mem.F32(client + GL.playerState_s.origin);
        mem.F32(player + GE.r_currentOrigin + 4) = mem.F32(client + GL.playerState_s.origin + 4);
        mem.F32(player + GE.r_currentOrigin + 8) = mem.F32(client + GL.playerState_s.origin + 8);
        if (linked)
            SV_LinkEntity(player);                                                              // 007022ff 004090a0
    }

    /// <summary>The turret's user (&amp;g_entities[r.ownerNum.number - 1]; t6mp 006d098e, 00625355: no test for "none", retail
    /// reads the slot before g_entities then: a loud trap here).</summary>
    uint TurretUser(uint self, uint t6mpAddress)
    {
        ushort ownerNum = mem.U16(self + GE.r_ownerNum);
        if (ownerNum == 0)
            throw Trap(t6mpAddress, "a turret without an owner handle is read as g_entities[-1] by retail (the memory before g_entities is not modelled)");
        return T6GameMemory.Ent(ownerNum - 1);
    }

    // ===== t6mp 006d0980: G_ClientStopUsingTurret(self) (server 0063c3c0) =====
    // The fire sound delay and the turret's loop sound stop; the user's stance before the turret comes back as an event
    // (prevStance 2: 0xa prone, 1: 9 crouch, else 8 stand; G_AddEvent 005ce0f0); a user linked to the turret's own parent
    // is unlinked; the user is teleported to where he stood (userOrigin) facing the turret's angles; the turret eFlags,
    // the view lock and both "active" bytes are cleared; "turret_deactivate" (an active turret, while the script system
    // runs), the owner handle released, flag 0x800 cleared, "turretownerchange" on both.
    internal void G_ClientStopUsingTurret(uint self)
    {
        uint info = TurretInfoOf(self);
        uint owner = TurretUser(self, 0x006d098e);
        mem.I32(info + TI.fireSndDelay) = 0;
        mem.I32(self + GL.gentity_t.s + GL.entityState_s.loopSoundId) = 0;
        mem.I16(self + GL.gentity_t.s + GL.entityState_s.loopSoundFade) = 0;
        int prevStance = mem.I32(info + TI.prevStance);
        if (prevStance != -1)
        {
            G_AddEvent(owner, prevStance == 2 ? 0xa : prevStance == 1 ? 9 : 8, 0);              // 006d09d3 005ce0f0
            mem.I32(info + TI.prevStance) = -1;
        }
        // 006d09e2..006d0a01: the turret is linked (tagInfo with a parent) and the user is linked to that parent (00610060).
        uint tagInfo = mem.U32(self + (uint)GL.gentity_t.tagInfo);
        if (tagInfo != 0 && mem.U32(tagInfo + TagParent) != 0)
        {
            uint ownerTag = mem.U32(owner + (uint)GL.gentity_t.tagInfo);
            if (ownerTag != 0 && mem.U32(ownerTag + TagParent) == mem.U32(tagInfo + TagParent))
                EntUnlink_Internal(owner, false);                                               // 006d0a01 004c87d0 -> 0086c290
        }
        Span<float> userOrigin = [mem.F32(info + TI.userOrigin), mem.F32(info + TI.userOrigin + 4), mem.F32(info + TI.userOrigin + 8)];
        Span<float> angles = [mem.F32(self + GE.r_currentAngles), mem.F32(self + GE.r_currentAngles + 4), mem.F32(self + GE.r_currentAngles + 8)];
        TeleportPlayer(owner, userOrigin, angles);                                              // 006d0a15 00702250
        uint client = mem.U32(owner + GE.client);
        mem.U32(client + GL.playerState_s.eFlags) &= 0xfffffcff;
        mem.I32(client + GL.playerState_s.viewlocked) = 0;
        mem.I16(client + GL.playerState_s.viewlocked_entNum) = 0x3ff;
        mem.U8(owner + (uint)GL.gentity_t.active) = 0;
        if (mem.U8(self + (uint)GL.gentity_t.active) == 1 && Scr_IsSystemActive())
            GscVm.Scr_NotifyNum(inst, mem.I32(self + GE.s_number), 0, scr_const["turret_deactivate"], 0);
        mem.U8(self + (uint)GL.gentity_t.active) = 0;
        EntHandle_SetEnt(self + GE.r_ownerNum, 0);                                              // 006d0a88 004b6280
        mem.I32(info + TI.flags) &= ~TURRET_FLAG_PLAYER_USED;
        GscVm.Scr_NotifyNum(inst, mem.I32(self + GE.s_number), 0, scr_const["turretownerchange"], 0);
        GscVm.Scr_NotifyNum(inst, mem.I32(owner + GE.s_number), 0, scr_const["turretownerchange"], 0);
        if (mem.U16(self + GE.classname) == ScrConstDeployedTurret)
            G_FreeEntity(self);                                                                 // 006d0ac6 0069a630
    }

    // ===== t6mp 004085a0: turret_use(self, owner, activator) (entityHandlers[0x11 / 0x12].use; server 006403c0) =====
    // A turret in use is left alone. The user and the turret become active, the turret's owner handle names the user,
    // the user's view locks on the turret (ps.viewlocked 1, viewlocked_entNum), flag 0x800, the yaw arc back to its
    // spawn values; userOrigin = the user's origin less his forward vector (AngleVectors 0056bdc0 of his entity angles);
    // prevStance from pm_flags (bit 0 prone: 2, else bit 1 crouch); the turret eFlags from the turret's stance; the gun
    // angles from the user's view relative to the turret, clamped to the arcs; the view clamp of the player state; then
    // "turretownerchange" on both. (004085a0's call 007090c0 between the two is an image integrity check, not game code.)
    internal void turret_use(uint self, uint owner, uint activator)
    {
        if (mem.U8(self + (uint)GL.gentity_t.active) != 0)
            return;
        uint info = TurretInfoOf(self);
        uint client = mem.U32(owner + GE.client);
        mem.U8(owner + (uint)GL.gentity_t.active) = 1;
        mem.U8(self + (uint)GL.gentity_t.active) = 1;
        EntHandle_SetEnt(self + GE.r_ownerNum, owner);                                          // 004085dd 004b6280
        mem.I32(client + GL.playerState_s.viewlocked) = 1;
        mem.I16(client + GL.playerState_s.viewlocked_entNum) = (short)mem.I32(self + GE.s_number);
        mem.I32(info + TI.flags) |= TURRET_FLAG_PLAYER_USED;
        mem.F32(info + TI.arcmin + 4) = mem.F32(info + TI.initialYawmin);
        mem.F32(info + TI.arcmax + 4) = mem.F32(info + TI.initialYawmax);
        T6View.AngleVectors(new Vector3(mem.F32(owner + GE.r_currentAngles), mem.F32(owner + GE.r_currentAngles + 4), mem.F32(owner + GE.r_currentAngles + 8)),
            out Vector3 forward, out _, out _);                                                 // 0040861a 0056bdc0
        mem.F32(info + TI.userOrigin) = mem.F32(owner + GE.r_currentOrigin) - forward.X;
        mem.F32(info + TI.userOrigin + 4) = mem.F32(owner + GE.r_currentOrigin + 4) - forward.Y;
        mem.F32(info + TI.userOrigin + 8) = mem.F32(owner + GE.r_currentOrigin + 8) - forward.Z;
        uint pmFlags = mem.U32(client + GL.playerState_s.pm_flags);
        mem.I32(info + TI.prevStance) = (pmFlags & 1) != 0 ? 2 : (int)((pmFlags & 2) >> 1);     // 00408666..0040867e
        int stance = mem.I32(info + TI.stance);
        if (stance == 2)
            mem.U32(client + GL.playerState_s.eFlags) = (mem.U32(client + GL.playerState_s.eFlags) & 0xfffffdff) | 0x100;
        else if (stance == 1)
            mem.U32(client + GL.playerState_s.eFlags) = (mem.U32(client + GL.playerState_s.eFlags) & 0xfffffeff) | 0x200;
        else
            mem.U32(client + GL.playerState_s.eFlags) |= 0x300;
        float pitch = TurretAngleNormalize180(mem.F32(client + GL.playerState_s.viewangles) - mem.F32(self + GE.r_currentAngles));
        mem.F32(self + TurretGunAngles) = pitch;
        mem.F32(self + TurretGunAngles) = TurretClampAngle(pitch, mem.F32(info + TI.arcmin), mem.F32(info + TI.arcmax));
        float yaw = TurretAngleNormalize180(mem.F32(client + GL.playerState_s.viewangles + 4) - mem.F32(self + GE.r_currentAngles + 4));
        mem.F32(self + TurretGunAngles + 4) = yaw;
        mem.F32(self + TurretGunAngles + 4) = TurretClampAngle(yaw, mem.F32(info + TI.arcmin + 4), mem.F32(info + TI.arcmax + 4));
        mem.F32(self + TurretGunAngles + 8) = 0.0f;
        // 00408833..004088bc: viewAngleClampRange = half the arc; viewAngleClampBase = AngleNormalize360(the turret's
        // angle + arcmax - the range).
        mem.F32(client + GL.playerState_s.viewAngleClampRange) = (mem.F32(info + TI.arcmax) - mem.F32(info + TI.arcmin)) * 0.5f;
        mem.F32(client + GL.playerState_s.viewAngleClampBase) = mem.F32(info + TI.arcmax) + mem.F32(self + GE.r_currentAngles);
        mem.F32(client + GL.playerState_s.viewAngleClampBase) =
            TurretAngleNormalize360(mem.F32(client + GL.playerState_s.viewAngleClampBase) - mem.F32(client + GL.playerState_s.viewAngleClampRange));
        mem.F32(client + GL.playerState_s.viewAngleClampRange + 4) = (mem.F32(info + TI.arcmax + 4) - mem.F32(info + TI.arcmin + 4)) * 0.5f;
        mem.F32(client + GL.playerState_s.viewAngleClampBase + 4) = mem.F32(self + GE.r_currentAngles + 4) + mem.F32(info + TI.arcmax + 4);
        mem.F32(client + GL.playerState_s.viewAngleClampBase + 4) =
            TurretAngleNormalize360(mem.F32(client + GL.playerState_s.viewAngleClampBase + 4) - mem.F32(client + GL.playerState_s.viewAngleClampRange + 4));
        if (mem.U16(self + GE.classname) == ScrConstDeployedTurret)
            turret_find_max_angles(owner, self);
        GscVm.Scr_NotifyNum(inst, mem.I32(self + GE.s_number), 0, scr_const["turretownerchange"], 0);
        GscVm.Scr_NotifyNum(inst, mem.I32(owner + GE.s_number), 0, scr_const["turretownerchange"], 0);
    }

    // ===== turret.cpp 0063fbf0 (t6mp 00491e60): turret_find_max_angles(pOwner, pTurret) =====
    // Narrows a deployed turret's yaw view-clamp when walls or drop-offs constrain the player's orbit around it.
    void turret_find_max_angles(uint pOwner, uint pTurret)
    {
        uint info = TurretInfoOf(pTurret);
        uint client = mem.U32(pOwner + GE.client);
        int ownerNum = mem.I32(pOwner + GE.s_number);
        uint clipMask = (uint)mem.I32(pOwner + GE.clipmask) & 0xfdff7fffu;

        float arcMin = mem.F32(info + TI.arcmin + 4);
        float arcMax = mem.F32(info + TI.arcmax + 4);
        Vector3 footMins = new(-0.25f, -0.25f, 0.0f);
        Vector3 footMaxs = new(0.25f, 0.25f, 8.0f);
        Vector3 playerMins = new(mem.F32(pOwner + GE.r_mins) - 5.0f, mem.F32(pOwner + GE.r_mins + 4) - 5.0f, mem.F32(pOwner + GE.r_mins + 8));
        Vector3 playerMaxs = new(mem.F32(pOwner + GE.r_maxs) + 5.0f, mem.F32(pOwner + GE.r_maxs + 4) + 5.0f, mem.F32(pOwner + GE.r_maxs + 8));

        float turretX = mem.F32(pTurret + GE.s_pos + TrajectoryBase);
        float turretY = mem.F32(pTurret + GE.s_pos + TrajectoryBase + 4);
        float ownerX = mem.F32(pOwner + GE.s_pos + TrajectoryBase);
        float ownerY = mem.F32(pOwner + GE.s_pos + TrajectoryBase + 4);
        float ownerZ = mem.F32(pOwner + GE.s_pos + TrajectoryBase + 8);
        float dx = ownerX - turretX, dy = ownerY - turretY;
        float dist = MathF.Sqrt(dx * dx + dy * dy);
        float normDiv = dist > 0.0f ? dist : 1.0f;
        float radius = dist + 24.0f;
        Vector3 orbitStart = new(dx * (1.0f / normDiv) * radius + turretX, (1.0f / normDiv) * dy * radius + turretY, ownerZ + 4.0f);

        float degToRad = BitConverter.UInt32BitsToSingle(0x3c8efa35);
        float turretYaw = mem.F32(pTurret + GE.r_currentAngles + 4);
        float minRad = (turretYaw + 180.0f + arcMin) * degToRad;
        float maxRad = (turretYaw + 180.0f + arcMax) * degToRad;
        Vector3 minEnd = new(MathF.Cos(minRad) * radius + turretX, MathF.Sin(minRad) * radius + turretY, orbitStart.Z);
        Vector3 maxEnd = new(MathF.Cos(maxRad) * radius + turretX, MathF.Sin(maxRad) * radius + turretY, orbitStart.Z);

        T6Trace trace = DeployTraceCapsule(orbitStart, playerMins, playerMaxs, minEnd, ownerNum, clipMask);
        if (trace.Fraction < 1.0f)
            arcMin *= trace.Fraction;
        float stepMin = arcMin * BitConverter.UInt32BitsToSingle(0x3eaaaaab) * -1.0f;
        if (arcMin != 0.0f)
        {
            do
            {
                float rad = (turretYaw + 180.0f + arcMin) * degToRad;
                Vector3 footTop = new(MathF.Cos(rad) * radius + turretX, MathF.Sin(rad) * radius + turretY, orbitStart.Z);
                Vector3 footBot = new(footTop.X, footTop.Y, orbitStart.Z - 8.0f);
                trace = DeployTraceCapsule(footTop, footMins, footMaxs, footBot, ownerNum, clipMask);
                if (trace.Fraction < 1.0f)
                    break;
                arcMin += stepMin;
                if ((stepMin < 0.0f && arcMin < 0.0f) || (stepMin > 0.0f && arcMin > 0.0f))
                {
                    arcMin = 0.0f;
                    break;
                }
            } while (arcMin != 0.0f);
        }

        trace = DeployTraceCapsule(orbitStart, playerMins, playerMaxs, maxEnd, ownerNum, clipMask);
        if (trace.Fraction < 1.0f)
            arcMax *= trace.Fraction;
        float stepMax = arcMax * BitConverter.UInt32BitsToSingle(0x3eaaaaab) * -1.0f;
        if (arcMax != 0.0f)
        {
            do
            {
                float rad = (turretYaw + 180.0f + arcMax) * degToRad;
                Vector3 footTop = new(MathF.Cos(rad) * radius + turretX, MathF.Sin(rad) * radius + turretY, orbitStart.Z);
                Vector3 footBot = new(footTop.X, footTop.Y, orbitStart.Z - 8.0f);
                trace = DeployTraceCapsule(footTop, footMins, footMaxs, footBot, ownerNum, clipMask);
                if (trace.Fraction < 1.0f)
                    break;
                arcMax += stepMax;
                if ((stepMax < 0.0f && arcMax < 0.0f) || (stepMax > 0.0f && arcMax > 0.0f))
                {
                    arcMax = 0.0f;
                    break;
                }
            } while (arcMax != 0.0f);
        }

        if (arcMin != mem.F32(info + TI.arcmin + 4) || arcMax != mem.F32(info + TI.arcmax + 4))
        {
            mem.F32(client + GL.playerState_s.viewAngleClampRange + 4) = TurretAngleNormalize180(arcMax - arcMin) * 0.5f;
            mem.F32(client + GL.playerState_s.viewAngleClampBase + 4) += (arcMax + arcMin) * 0.5f;
        }
    }

    // ===== t6mp 0086fe90: turret_behind(self in esi, other in edi) (server 0063f7c0) =====
    // Whether the other stands within the turret's yaw arc seen from its centre line: the centre yaw (the turret's yaw +
    // arcmin[1] + half the arc, normalised to +-180) as a unit vector (YawVectors 00561820, x87 fsincos); the 2D direction
    // from the other to the turret; the angle between them (acos 006aad60, in degrees) not above half the arc.
    internal bool turret_behind(uint self, uint other)
    {
        uint info = TurretInfoOf(self);
        float half = (MathF.Abs(mem.F32(info + TI.arcmax + 4)) + MathF.Abs(mem.F32(info + TI.arcmin + 4))) * 0.5f;
        float centre = TurretAngleNormalize180(mem.F32(self + GE.r_currentAngles + 4) + mem.F32(info + TI.arcmin + 4) + half);
        GscBuiltinsCommon.X87SinCos(centre * 0.017453292f, out float sin, out float cos);       // 0086ff4c 00561820
        float fx = cos, fy = sin, fz = 0.0f;
        float length = MathF.Sqrt(fx * fx + fy * fy + fz * fz);
        float scale = 1.0f / (-length >= 0.0f ? 1.0f : length);
        fz *= scale;
        fx *= scale;
        fy *= scale;
        float dx = mem.F32(self + GE.r_currentOrigin) - mem.F32(other + GE.r_currentOrigin);
        float dy = mem.F32(self + GE.r_currentOrigin + 4) - mem.F32(other + GE.r_currentOrigin + 4);
        float length2 = MathF.Sqrt(dy * dy + dx * dx);
        float scale2 = 1.0f / (-length2 >= 0.0f ? 1.0f : length2);
        dx *= scale2;
        dy *= scale2;
        float dot = dx * fx + dy * fy + scale2 * 0.0f * fz;                                     // 00870020..00870041
        // 0087004a 006aad60: acosf (00a75a0c, the CRT's SSE2 routine; MathF.Acos here) kept within [-pi, pi]; the product
        // with 57.29577637 (a float constant) and the comparison with the half arc are x87's.
        float acos = MathF.Acos(dot);
        if (acos > 3.1415927f || -3.1415927f > acos)
            acos = 3.1415927f;
        return (double)acos * 57.2957763671875 <= half;
    }

    // ===== t6mp 004d0c30: G_IsTurretUsable(self, owner) (server 0063fb50) =====
    // A usable (flags 0x1000) turret nobody uses, the player behind it, not cooking a grenade (ps.grenadeTimeLeft), on the
    // ground, and none of ps.weapFlags 0x1000000 (carrying a turret), 2, 0x40000, 0x100000.
    internal bool G_IsTurretUsable(uint self, uint owner)
    {
        uint info = TurretInfoOf(self);
        if (info == 0 || (mem.I32(info + TI.flags) & TURRET_FLAG_USABLE) == 0 || mem.U8(self + (uint)GL.gentity_t.active) != 0)
            return false;
        if (!turret_behind(self, owner))                                                        // 004d0c64 0086fe90
            return false;
        uint client = mem.U32(owner + GE.client);
        if (mem.I32(client + GL.playerState_s.grenadeTimeLeft) != 0 || mem.I32(client + GL.playerState_s.groundEntityNum) == 0x3ff)
            return false;
        uint weapFlags = mem.U32(client + GL.playerState_s.weapFlags);
        return (weapFlags & 0x1000000) == 0 && (weapFlags & 2) == 0 && (weapFlags & 0x40000) == 0 && (weapFlags & 0x100000) == 0;
    }

    // ===== t6mp 005e1390: Player_IsPlayerUsingTurretNearby(ent) (ClientThink_real 0043ff6e; server 00633740) =====
    // Any connected client (the player himself included) that is on a turret (ps.eFlags 0x300), has ps.weapFlags 0x1000
    // or is in weapon state 0x2c, within 128 units (the squared distance against 00d521b8 = 16384) of the player's origin.
    internal bool Player_IsPlayerUsingTurretNearby(uint ent)
    {
        int maxClients = DvarInt("com_maxclients");                                             // 005e139a: level.maxclients (025e456c)
        uint self = mem.U32(ent + GE.client);
        for (int i = 0; i < maxClients; ++i)
        {
            uint client = mem.U32(T6GameMemory.Ent(i) + GE.client);
            if (client == 0 || mem.I32(client + GC.sess_connected) != 2)
                continue;
            if ((mem.U32(client + GL.playerState_s.eFlags) & 0x300) == 0 && (mem.U32(client + GL.playerState_s.weapFlags) & 0x1000) == 0
                && mem.I32(client + GL.playerState_s.weaponstate) != 0x2c)
                continue;
            float dx = mem.F32(client + GL.playerState_s.origin) - mem.F32(self + GL.playerState_s.origin);
            float dy = mem.F32(client + GL.playerState_s.origin + 4) - mem.F32(self + GL.playerState_s.origin + 4);
            float dz = mem.F32(client + GL.playerState_s.origin + 8) - mem.F32(self + GL.playerState_s.origin + 8);
            if (dy * dy + dx * dx + dz * dz <= 16384.0f)
                return true;
        }
        return false;
    }

    // ===== t6mp 00625350: turret_think_client(self) (ClientEndFrame 00490eb6; server 0063c7e0) =====
    // While the user is active and alive (or controls the turret remotely: ps.eFlags2 0x10000000): turret_track and the
    // sound state. Otherwise the user leaves the turret (the "deployed_turret" arm, never taken in t6mp, would instead
    // put the weapon in state 0x2d and clear the turret eFlags).
    internal void turret_think_client(uint self)
    {
        uint owner = TurretUser(self, 0x00625355);
        uint client = mem.U32(owner + GE.client);
        if (mem.U8(owner + (uint)GL.gentity_t.active) == 1
            && (mem.I32(owner + GE.health) > 0 || (mem.U32(client + GL.playerState_s.eFlags2) & 0x10000000) != 0))
        {
            turret_track(self, owner);                                                          // 0062538d 00870d40
            turret_UpdateSound(self);                                                           // 00625395 0086e240
            return;
        }
        if (mem.U16(self + GE.classname) != ScrConstDeployedTurret)
        {
            G_ClientStopUsingTurret(self);                                                      // 006253ad 006d0980
            return;
        }
        mem.I32(client + GL.playerState_s.weaponstate) = 0x2d;
        mem.U32(client + GL.playerState_s.eFlags) &= 0xfffffcff;
    }

    // ===== t6mp 00870d40: turret_track(self in edi, other) (server 0063c1d0) =====
    // The gun follows the user's view (turret_clientaim); a user at the gun (not remote) is posed on it
    // (G_PlayerTurretPositionAndBlend 00870080). Once the fire time has run out: the trigger (button bit 31 of
    // client->button_bits) of a user who is not mantling (pm_flags 0x800), not in weapon state 0x2c and without otherFlags
    // 0x400 fires the turret (turret_shoot_internal 0086e0e0); a single-shot weapon (BG_GetFireType 00573df0 == 1)
    // needs the trigger released in between (triggerDown).
    internal void turret_track(uint self, uint other)
    {
        uint info = TurretInfoOf(self);
        turret_clientaim(self, other);                                                          // 00870d51 00870a80
        if ((mem.U32(self + GE.s_lerp + GL.LerpEntityState.eFlags2) & 0x10000000) == 0)
            G_PlayerTurretPositionAndBlend(other, self);                                        // 00870d62 00870080
        if (mem.I32(info + TI.fireTime) > 0)
            return;
        uint client = mem.U32(other + GE.client);
        if ((mem.U32(client + GL.playerState_s.pm_flags) & 0x800) == 0
            && mem.I32(client + GL.playerState_s.weaponstate) != 0x2c
            && (mem.U32(client + GL.playerState_s.otherFlags) & 0x400) == 0
            && (mem.U32(client + (uint)GC.AfterSess(GL.gclient_t.button_bits)) >> 31 & 1) != 0)     // 00870d91: [client + 0x568c]
        {
            if (T6BgWeapons.GetFireType(WeaponDefs, mem.U32(self + GL.gentity_t.s + GL.entityState_s.weapon)) == 1
                && mem.I32(info + TI.triggerDown) != 0)
                return;
            mem.I32(info + TI.triggerDown) = 1;
            turret_shoot_internal(self, other);                                                 // 00870dcc 0086e0e0
            return;
        }
        mem.I32(info + TI.triggerDown) = 0;
    }

    // ===== t6mp 00870a80: turret_clientaim(self in esi, other in eax) (server 0063bdc0) =====
    internal void turret_clientaim(uint self, uint other)
    {
        uint client = mem.U32(other + GE.client);
        uint info = TurretInfoOf(self);
        // The weapon-jitter view lock (2) lasts while the turret's fire time is within 200 ms of the weapon's fire time.
        if (mem.I32(client + GL.playerState_s.viewlocked) != 2 || mem.I32(info + TI.fireTime) <= 0
            || mem.I32(info + TI.fireTime) < T6BgWeapons.GetFireTime(WeaponDefs, mem.U32(self + GL.gentity_t.s + GL.entityState_s.weapon)) - 200)
            mem.I32(client + GL.playerState_s.viewlocked) = 1;
        mem.I16(client + GL.playerState_s.viewlocked_entNum) = (short)mem.I32(self + GE.s_number);
        float pitch = TurretAngleNormalize180(mem.F32(client + GL.playerState_s.viewangles) - mem.F32(self + GE.r_currentAngles));
        mem.F32(self + TurretGunAngles) = pitch;
        mem.F32(self + TurretGunAngles) = TurretClampAngle(pitch, mem.F32(info + TI.arcmin), mem.F32(info + TI.arcmax));
        float yaw = TurretAngleNormalize180(mem.F32(client + GL.playerState_s.viewangles + 4) - mem.F32(self + GE.r_currentAngles + 4));
        mem.F32(self + TurretGunAngles + 4) = yaw;
        mem.F32(self + TurretGunAngles + 4) = TurretClampAngle(yaw, mem.F32(info + TI.arcmin + 4), mem.F32(info + TI.arcmax + 4));
        mem.F32(self + TurretGunAngles + 8) = 0.0f;
        // 00870c2f..00870c71: the heat of the turret the view is locked on (g_entities[ps.viewlocked_entNum]) goes to the
        // entity state: heatVal as a fraction, the overheating byte as an int.
        uint lockedInfo = TurretInfoOf(T6GameMemory.Ent(mem.I16(client + GL.playerState_s.viewlocked_entNum)));
        mem.F32(self + TurretLerp + GL.LerpEntityStateTurret.heatVal) = mem.F32(lockedInfo + TI.heatVal) * 0.01f;
        lockedInfo = TurretInfoOf(T6GameMemory.Ent(mem.I16(client + GL.playerState_s.viewlocked_entNum)));
        mem.I32(self + TurretLerp + GL.LerpEntityStateTurret.overheating) = mem.U8(lockedInfo + TI.overheating);
        // The first aim after turret_use: flag 0x800 is consumed and the turret's teleport bit toggles.
        if ((mem.I32(info + TI.flags) & TURRET_FLAG_PLAYER_USED) != 0)
        {
            mem.I32(info + TI.flags) &= ~TURRET_FLAG_PLAYER_USED;
            mem.U32(self + GE.s_eFlags) ^= 2;
        }
        if ((mem.U32(client + GL.playerState_s.otherFlags) & 4) == 0)
            return;
        // 00870c94..00870d34: the rotation state from the change of the gun angles since the last think (AnglesSubtract
        // 00403b30 against previousAngles): under 0.05 degrees on both axes the state winds down 2 -> 1 -> 0 (the
        // entity's turret flag 0x40 is dropped at 0); otherwise it is 2 (moving) with flag 0x40.
        float deltaPitch = TurretAngleNormalize180(mem.F32(self + TurretGunAngles) - mem.F32(info + TI.previousAngles));
        float deltaYaw = TurretAngleNormalize180(mem.F32(self + TurretGunAngles + 4) - mem.F32(info + TI.previousAngles + 4));
        if (0.05f > MathF.Abs(deltaYaw) && 0.05f > MathF.Abs(deltaPitch))
        {
            int state = mem.I32(info + TI.turretRotateState);
            if (state == 2)
            {
                mem.I32(info + TI.turretRotateState) = 1;
                mem.I32(self + TurretLerpFlags) |= 0x40;
            }
            else if (state == 1)
            {
                mem.I32(info + TI.turretRotateState) = 0;
                mem.I32(self + TurretLerpFlags) &= ~0x40;
            }
            else if (state == 0 && (mem.I32(self + TurretLerpFlags) & 0x40) != 0)
                mem.I32(self + TurretLerpFlags) &= ~0x40;
            return;
        }
        mem.I32(info + TI.turretRotateState) = 2;
        mem.I32(self + TurretLerpFlags) |= 0x40;
    }

    // ===== t6mp 00870080: G_PlayerTurretPositionAndBlend(player in esi, turret) (server 0063b3f0) =====
    // The user's body on a manned turret: the turret weapon's player animation pair blended from the gun's tag_weapon
    // matrix over the player's server XAnim tree (XAnimGetNumChildren 0065cd70, XAnimGetChildAt 0042e540, XAnimSetGoalWeight
    // 005e27c0, XAnimCalcDelta 006103d0), then the player moved to the animated spot with a ground trace. It needs the
    // server player animation trees (the animation lane); a remote-controlled turret (the MP sentry / guardian) never
    // comes here (00870d56).
    void G_PlayerTurretPositionAndBlend(uint player, uint turret) =>
        throw Trap(0x00870080, "G_PlayerTurretPositionAndBlend: the body of a player manning a turret is animated over the server player XAnim tree, which is not ported");

    // ===== t6mp 006f4d30: Turret_ScrStartRemoteUse(self, owner) (remotecontrolturret; server Turret_ScrRemoteUse) =====
    // Unless the client has flag 4 (client->flags, t6mp client + 0x5684): turret_use, the remote-control bit
    // (0x10000000) on the player's and the turret's eFlags2, and the gun starts on the player's view pitch and yaw.
    void Turret_ScrStartRemoteUse(uint self, uint owner)
    {
        uint client = mem.U32(owner + GE.client);
        if ((mem.U8(client + (uint)GC.AfterSess(GL.gclient_t.flags)) & 4) != 0)
            return;
        turret_use(self, owner, 0);                                                             // 006f4d4d 004085a0
        mem.U32(client + GL.playerState_s.eFlags2) |= 0x10000000;
        mem.U32(self + GE.s_lerp + GL.LerpEntityState.eFlags2) |= 0x10000000;
        mem.F32(self + TurretGunAngles) = mem.F32(client + GL.playerState_s.viewangles);
        mem.F32(self + TurretGunAngles + 4) = mem.F32(client + GL.playerState_s.viewangles + 4);
    }

    // ===== t6mp 004a7fa0: Turret_ScrStopRemoteUse(self, owner) (server 006411f0) =====
    void Turret_ScrStopRemoteUse(uint self, uint owner)
    {
        uint client = mem.U32(owner + GE.client);
        ushort ownerNum = mem.U16(self + GE.r_ownerNum);
        if (ownerNum == 0 || T6GameMemory.Ent(ownerNum - 1) != owner)
            GscVm.Scr_Error(inst, "Calling StopRemoteUse on a turret that's not owned by that player.", false);
        mem.U32(client + GL.playerState_s.eFlags2) &= 0xefffffff;
        mem.U32(self + GE.s_lerp + GL.LerpEntityState.eFlags2) &= 0xefffffff;
        G_ClientStopUsingTurret(self);                                                          // 004a7fec 006d0980
    }

    // ===== t6mp 006989e0: G_EntLinkToWithOffset(ent, parent, tagName, originOffset, anglesOffset) =====
    // G_EntLinkTo (0086c590); linked: the tag-relative axis is the angles' (AnglesToAxis 004d01f0) with the origin offset.
    bool G_EntLinkToWithOffset(uint ent, uint parent, ushort tagName, ReadOnlySpan<float> originOffset, ReadOnlySpan<float> anglesOffset)
    {
        if (!G_EntLinkTo(ent, parent, tagName))
            return false;
        uint info = mem.U32(ent + (uint)GL.gentity_t.tagInfo);
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(anglesOffset, axis);
        for (int i = 0; i < 9; ++i)
            mem.F32(info + TagAxis + (uint)i * 4) = axis[i];
        for (int i = 0; i < 3; ++i)
            mem.F32(info + TagAxis + 36 + (uint)i * 4) = originOffset[i];
        return true;
    }

    /// <summary>A turret parameter of the remote-control methods (t6mp 0082674d): an entity without turret info is the
    /// script error "entity type '%s' is not a turret" naming its classname.</summary>
    uint TurretParam(uint index)
    {
        uint turret = Scr_GetEntity(index);
        if (mem.U32(turret + (uint)GL.gentity_t.pTurretInfo) == 0)
            GscVm.Scr_Error(inst, $"entity type '{S(sl.SL_ConvertToString(mem.U16(turret + GE.classname)))}' is not a turret", false);
        return turret;
    }

    void RegisterTurretPlayerMethods()
    {
        // 004983e0 carryturret(turret, originOffset, anglesOffset): the turret stops being sent as a model owner
        // (svFlags &= ~4) and loses its contents, the player gets weapFlags 0x1000000, and the turret is linked to the
        // player (no tag) at the offsets (006989e0).
        Method(0x004983e0, (g, e) =>
        {
            uint player = g.PlayerOfEntref(e);
            uint turret = g.Scr_GetEntity(0);
            Span<float> origin = stackalloc float[3], angles = stackalloc float[3];
            GscVm.Scr_GetVector(g.inst, 1, origin);
            GscVm.Scr_GetVector(g.inst, 2, angles);
            g.mem.U8(turret + GE.r_svFlags) &= 0xfb;
            g.mem.I32(turret + GE.r_contents) = 0;
            g.mem.U32(g.mem.U32(player + GE.client) + GL.playerState_s.weapFlags) |= 0x1000000;
            g.G_EntLinkToWithOffset(turret, player, 0, origin, angles);
        });
        // 00445a60 stopcarryturret(turret [, origin [, angles]]): the turret is unlinked (004c87d0), placed at the origin
        // (G_SetOrigin 006c4420, more than one parameter) and angles (G_SetAngle 00429a30, more than two), gets
        // svFlags 4 and contents 0x376c0 back, and the player loses weapFlags 0x1000000.
        Method(0x00445a60, (g, e) =>
        {
            uint player = g.PlayerOfEntref(e);
            uint turret = g.Scr_GetEntity(0);
            if (g.mem.U32(turret + (uint)GL.gentity_t.tagInfo) != 0)
                g.EntUnlink_Internal(turret, false);                                            // 00445abe 004c87d0 -> 0086c290
            Span<float> v = stackalloc float[3];
            if (GscVm.Scr_GetNumParam(g.inst) > 1)
            {
                GscVm.Scr_GetVector(g.inst, 1, v);
                g.G_SetOrigin(turret, v.ToArray());
            }
            if (GscVm.Scr_GetNumParam(g.inst) > 2)
            {
                GscVm.Scr_GetVector(g.inst, 2, v);
                g.G_SetAngle(turret, v.ToArray());
            }
            g.mem.U8(turret + GE.r_svFlags) |= 4;
            g.mem.I32(turret + GE.r_contents) = 0x376c0;
            g.mem.U32(g.mem.U32(player + GE.client) + GL.playerState_s.weapFlags) &= 0xfeffffff;
        });
        // 0061ace0 iscarryingturret() (ps.weapFlags 0x1000000) is registered with the bot path queries (GBotPathQueries.cs).
        // 004b9450 relinktoturret(turret): the view lock names the turret again and the turret eFlags are set.
        Method(0x004b9450, (g, e) =>
        {
            uint player = g.PlayerOfEntref(e);
            uint turret = g.Scr_GetEntity(0);
            uint client = g.mem.U32(player + GE.client);
            g.mem.I16(client + GL.playerState_s.viewlocked_entNum) = (short)g.mem.I32(turret + GE.s_number);
            g.mem.U32(client + GL.playerState_s.eFlags) |= 0x300;
        });
        // 008266f0 remotecontrolturret(turret) / 00826790 remotecontrolturretoff(turret).
        Method(0x008266f0, (g, e) =>
        {
            uint player = g.PlayerOfEntref(e);
            g.Turret_ScrStartRemoteUse(g.TurretParam(0), player);                               // 00826780 006f4d30
        });
        Method(0x00826790, (g, e) =>
        {
            uint player = g.PlayerOfEntref(e);
            g.Turret_ScrStopRemoteUse(g.TurretParam(0), player);                                // 00826820 004a7fa0
        });
        // 00829b30 canplayerplaceturret([turret]): the turret is parameter 0 when it is an entity object, else the world
        // entity (g_entities[0x3fe], 00829b3e); Turret_PlaceTurret_Server (005e4e30); the answer is the struct
        // { result, origin, angles }.
        Method(0x00829b30, (g, e) =>
        {
            uint player = g.PlayerOfEntref(e);
            uint turret = T6GameMemory.Ent(0x3fe);
            if (GscVm.Scr_GetNumParam(g.inst) != 0 && GscVm.Scr_GetType(g.inst, 0) != 0 && GscVm.Scr_GetPointerType(g.inst, 0) == VarEntity)
                turret = g.Scr_GetEntity(0);
            int result = g.Turret_PlaceTurret_Server(g.mem.U32(player + GE.client), out Vector3 origin, out Vector3 angles, turret);
            GscVm.Scr_MakeArray(g.inst);                                                        // 00829bdf 0049e5e0
            GscVm.Scr_AddInt(g.inst, result);
            GscVm.Scr_AddArrayStringIndexed(g.inst, g.scr_const["result"]);                     // 00829bf6 006b3090
            GscVm.Scr_AddVector(g.inst, [origin.X, origin.Y, origin.Z]);
            GscVm.Scr_AddArrayStringIndexed(g.inst, g.scr_const["origin"]);
            GscVm.Scr_AddVector(g.inst, [angles.X, angles.Y, angles.Z]);
            GscVm.Scr_AddArrayStringIndexed(g.inst, g.scr_const["angles"]);
        });
    }
}
