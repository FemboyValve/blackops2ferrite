namespace T6.Game;

// ============================================================================
// G_RunFrame's per-client block (t6mp 00647234..006472bf): for each client entity in use, in this order,
//   G_DoTouchTriggers, G_UpdateWeapons (00830ee0), G_UpdateTimedDamage (006d58f0), G_UpdateIKPlayerClipTerrainTimeout (inline),
//   G_UpdateIKDisableTerrainMappingTimeout (00646740), G_UpdateIKCulling (00830c00).
// The reference names (server 005a1460 / 005a4e00 / 005a4d00 / 005a4d60 / 005a4980) are the bodies below.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>eFlags2 bits of the IK timeouts (ent.s.lerp.eFlags2 / ps.eFlags2) and eFlags bit of IK culling (ps.eFlags).</summary>
    const uint EFlags2IkPlayerClipTerrain = 0x10000, EFlags2IkDisableTerrainMapping = 0x100000, EFlagsIkCulling = 0x20000;
    /// <summary>How long after the last IK request the flags stay set (t6mp 00647270: level.time - 1000).</summary>
    const int IkTimeoutMs = 1000;
    /// <summary>G_UpdateIKDisableTerrainMappingTimeout sets its flag above this squared speed (t6mp d4d9ac: 100, squared at 00646779).</summary>
    const float IkDisableTerrainMappingSpeed = 100f;
    /// <summary>G_UpdateIKCulling keeps the flag with these pm_flags set (0x50000c), or sprinting (0x8000) above player_sprintThreshhold.</summary>
    const uint IkCullingPmFlagsMask = 0x50000c, PmFlagSprint = 0x8000;

    void G_RunFrameClient(uint ent)
    {
        G_DoTouchTriggers(ent);                                                                 // 00647245 005a1460 (GTouch.cs)
        G_UpdateWeapons(ent);                                                                   // 0064724a 00830ee0
        G_UpdateTimedDamage(ent);                                                               // 00647250 006d58f0
        G_UpdateIKPlayerClipTerrainTimeout(ent);                                                // 00647255..006472af
        G_UpdateIKDisableTerrainMappingTimeout(ent);                                            // 006472b0 00646740
        G_UpdateIKCulling(ent);                                                                 // 006472ba 00830c00
    }

    // G_UpdateWeapons (t6mp 00830ee0): Server/GWeaponFire.cs.

    // ===== t6mp 006d58f0: G_UpdateTimedDamage(ent) (server 005a4e00) =====
    // Walks g_timed_radius_damage (count at 021ef748): a zone whose time has not run out and that contains the entity hurts it once per
    // interval. Nothing adds a zone (radius damage is G5), so the list is empty and nothing happens.
    void G_UpdateTimedDamage(uint ent) { }

    // The 0x10000 expiry (t6mp 00647255..006472af; server 005a4d00): a client's ps.eFlags2 (an entity's own eFlags2) loses the bit a second
    // after ikPlayerclipTerrainTime.
    void G_UpdateIKPlayerClipTerrainTimeout(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        uint flags = client != 0 ? client + GL.playerState_s.eFlags2 : ent + GE.s_lerp + GL.LerpEntityState.eFlags2;
        if ((mem.U32(flags) & EFlags2IkPlayerClipTerrain) != 0 && mem.I32(ent + (uint)GL.gentity_t.ikPlayerclipTerrainTime) < level_time - IkTimeoutMs)
            mem.U32(flags) &= ~EFlags2IkPlayerClipTerrain;
    }

    // ===== t6mp 00646740: G_UpdateIKDisableTerrainMappingTimeout(ent) (server 005a4d60) =====
    // A client moving faster than 100 units/s sets the bit; otherwise it clears a second after ikDisableTerrainMappingTime. An entity
    // without a client only clears.
    void G_UpdateIKDisableTerrainMappingTimeout(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        if (client == 0)
        {
            uint flags = ent + GE.s_lerp + GL.LerpEntityState.eFlags2;
            if ((mem.U32(flags) & EFlags2IkDisableTerrainMapping) != 0
                && mem.I32(ent + (uint)GL.gentity_t.ikDisableTerrainMappingTime) < level_time - IkTimeoutMs)
                mem.U32(flags) &= ~EFlags2IkDisableTerrainMapping;
            return;
        }
        float vx = mem.F32(client + GL.playerState_s.velocity), vy = mem.F32(client + GL.playerState_s.velocity + 4), vz = mem.F32(client + GL.playerState_s.velocity + 8);
        float limit = IkDisableTerrainMappingSpeed * IkDisableTerrainMappingSpeed;
        if (vy * vy + vx * vx + vz * vz > limit)
        {
            mem.U32(client + GL.playerState_s.eFlags2) |= EFlags2IkDisableTerrainMapping;
            return;
        }
        if ((mem.U32(client + GL.playerState_s.eFlags2) & EFlags2IkDisableTerrainMapping) != 0
            && mem.I32(ent + (uint)GL.gentity_t.ikDisableTerrainMappingTime) < level_time - IkTimeoutMs)
            mem.U32(client + GL.playerState_s.eFlags2) &= ~EFlags2IkDisableTerrainMapping;
    }

    // ===== t6mp 00830c00: G_UpdateIKCulling(ent) (server 005a4980) =====
    // A client entity in use gets eFlags 0x20000; it keeps it only with pm_flags 0x50000c set, or while sprinting faster than
    // player_sprintThreshhold (the pmove's xyspeed).
    void G_UpdateIKCulling(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        if (mem.U8(ent + GE.r_inuse) == 0 || client == 0)
            return;
        mem.U32(client + GL.playerState_s.eFlags) |= EFlagsIkCulling;
        uint pmFlags = mem.U32(client + GL.playerState_s.pm_flags);
        if ((pmFlags & IkCullingPmFlagsMask) != 0)
            return;
        if ((pmFlags & PmFlagSprint) != 0
            && g_pmove[mem.I32(client + GL.playerState_s.clientNum)].Xyspeed > DvarFloat("player_sprintThreshhold"))
            return;
        mem.U32(client + GL.playerState_s.eFlags) &= ~EFlagsIkCulling;
    }
}
