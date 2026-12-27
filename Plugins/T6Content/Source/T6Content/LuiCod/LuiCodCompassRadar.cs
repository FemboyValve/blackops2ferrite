using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The cgame's compass radar clock and radar pings (t6mp; C# transcription of the disassembly, each routine with its
// banner; the BlackOps2 reconstruction's cg_compassfriendlies_mp.cpp CG_CompassRadarPingEnemy* was a map only).
//
//   CG_DrawActiveFrame's clock        0055ca91..0055cb3b  cg.oldTime / cg.time / cg.frametime
//   CG_CompassUpdateRadar             00483af0  (CG_DrawActiveFrame 0055d568, right before the visibility bits)
//   CG_CompassRadarPingEnemyPlayers   00604da0  (the sweep's wrap plays mpl_minimap_scan instead)
//   CG_CompassRadarPingEnemyTurrets   0047eaa0
//   CG_CompassRadarPingEnemyVehicles  00798f30
//   CG_GetRadarLineMargin             00798320  (the LUI's twin 00878e20, identical code over its own static)
//   CG_CopyPerks                      007b6470,  BG_GetWeaponPerks 0057e110
//
// The tracking arrays the pings test (s_compassActors 0107a620, s_compassTurrets 01079ea0, s_compassVehicles 0107a320)
// are modelled with the words these routines read and write. Their producers (CG_CompassUpdateActors and the cgame's
// entity processing that fills the turret / vehicle entries) are not ported: every entry keeps its zeroed .bss value
// except what the pings write (the enemy bits and the copied perks), so lastUpdate stays 0 and no ping time is ever set
// past cg.time 1500. The LUI passes that draw them (Lui/LuiElementCompass.cs) still read them as zeroed entries.
// ============================================================================

/// <summary>s_compassActors[lcn][i] (t6mp 0107a620 + lcn * 0x5e8, 18 entries of 0x54).</summary>
internal sealed class LuiCodCompassActor
{
    public int lastUpdate;                              // +0x00
    public readonly float[] lastPos = new float[2];     // +0x04
    public readonly float[] lastEnemyPos = new float[2]; // +0x0c
    public float lastYaw;                               // +0x14
    public float sattelitePingYaw;                      // +0x18
    public readonly float[] satelliteEnemyPos = new float[2]; // +0x1c
    public int pingTime;                                // +0x24
    public int beginFadeTime;                           // +0x28
    public int beginVoiceFadeTime;                      // +0x2c
    public int beginRadarFadeTime;                      // +0x30
    public int beginSatelliteFadeTime;                  // +0x34
    public int beginStaticImageFadeTime;                // +0x38
    public int beginShoutCasterFadeTime;                // +0x3c
    public readonly uint[] perks = new uint[2];         // +0x40
    public byte flags;                                  // +0x48 (bit 0 needsRevive, bit 1 gpsJammerActive, bit 2 inVehicle, bit 3 enemy)
    public int sensorGrenadePingTime;                   // +0x4c
    public float currentFadeTimeAmount;                 // +0x50
}

/// <summary>s_compassTurrets[lcn][i] (t6mp 01079ea0 + lcn * 0x480, 32 entries of 0x24; allocated by 00798e20).</summary>
internal sealed class LuiCodCompassTurret
{
    public int entityNum;                               // +0x00
    public int lastUpdate;                              // +0x04
    public int pingTime;                                // +0x08
    public readonly float[] lastPos = new float[2];     // +0x0c
    public int team;                                    // +0x18
    public byte enemy;                                  // +0x20
}

/// <summary>s_compassVehicles[lcn][i] (t6mp 0107a320 + lcn * 0x200, 16 entries of 0x20).</summary>
internal sealed class LuiCodCompassVehicle
{
    public int entityNum;                               // +0x00
    public readonly float[] lastPos = new float[2];     // +0x08
    public int team;                                    // +0x18
}

internal sealed partial class LuiCodPlayerState
{
    public int satelliteTypeEnabled;                    // +0x4ac (radarEnabled, +0x4a8, is the spy plane type)
}

internal sealed partial class LuiCodCgame
{
    public int frametime;                               // +0x48088
    public int oldTime;                                 // +0x48090
    public float radarProgress;                         // +0x698cc
    public int radarType;                               // +0x698d4
    public float localRadarProgress;                    // +0x81e4c
    internal bool backwardsTimeReported_;
    internal int drawActiveFrameTime_;                  // the cg.time of the previous CG_DrawActiveFrame (see CG_SetFrameTime_desc)

    // The cgame's compass tracking arrays of this local client (retail keeps them in .bss per local client).
    public readonly LuiCodCompassActor[] compassActors = Create<LuiCodCompassActor>(18);
    public readonly LuiCodCompassTurret[] compassTurrets = Create<LuiCodCompassTurret>(32);
    public readonly LuiCodCompassVehicle[] compassVehicles = Create<LuiCodCompassVehicle>(16);
}

internal sealed partial class LuiCodEngine
{
    /// <summary>CG_PlaySound(lcn, entityNum, origin NULL, 0, 0, 1.0f, alias) (t6mp 0055ec10) of the compass radar: the host's
    /// client sound system. Null: the sound is not played and that is reported once (PORT-OMITTED, see
    /// LuiCod.CG_CompassRadarSweepSound).</summary>
    public Action<int, int, byte[]>? CgPlayEntitySoundAlias;
    /// <summary>CG_PlaySound(lcn, entityNum, origin NULL, 0, 0, volume, alias): the radar ping's call, whose attenuation is
    /// 1 - distance / cornerDistance (LUIElement_Compass ping, lui_element_compass_items.cpp 1537-1542). Null: the ping
    /// goes through <see cref="CgPlayEntitySoundAlias"/> at the full volume.</summary>
    public Action<int, int, byte[], float>? CgPlayEntitySoundAliasVolume;
    internal bool radarSweepSoundReported_;
}

internal static partial class LuiCod
{
    // The constructor statics 00b4df80 (cgame) / 00b4f1e0 (LUI): (float)sqrt(2.0) (sqrtsd of the double 2.0 at
    // 00c1d790, cvtsd2ss), at 0107b760 / 02530fcc.
    internal static readonly float RadarSqrt2 = (float)Math.Sqrt(2.0);

    // ---------------------------------------------------------------------------------------------------------------
    // CG_DrawActiveFrame's clock (t6mp 0055ca91..0055cb3b): oldTime = time; time = the frame's server time; frametime =
    // time - oldTime. A negative frametime is cleared with oldTime = time; retail first calls 00414990(lcn, time) unless
    // 00510790 (dword 030f4404 == 2) holds. The port's host advances cg.time before the frame (the client view / snapshot
    // admission), so oldTime is the cg.time the previous CG_DrawActiveFrame left (drawActiveFrameTime_; 0 before the
    // first frame, as cg_t starts zeroed).
    // PORT-OMITTED: 00414990 (the backwards-time reset of the local client's 0063a6f0 state) is not transcribed; reaching
    // it is reported once.
    // ---------------------------------------------------------------------------------------------------------------
    internal static void CG_SetFrameTime_desc(LuiCodCgame cg)
    {
        cg.oldTime = cg.drawActiveFrameTime_;
        cg.drawActiveFrameTime_ = cg.time;
        cg.frametime = cg.time - cg.oldTime;
        if (cg.frametime >= 0)
            return;
        if (!cg.backwardsTimeReported_)
        {
            cg.backwardsTimeReported_ = true;
            LuiCodSeam.Print($"T6 cgame: CG_DrawActiveFrame's time went back ({cg.oldTime} -> {cg.time}); PORT-OMITTED: the backwards-time reset 00414990 is not transcribed\n");
        }
        cg.frametime = 0;
        cg.oldTime = cg.time;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The inline fractional part 00483bb7..00483bf4 (and 00483c78..00483cb3): sign = x & -0.0; m = 2^23 (00bcc858) with
    // x's sign when |x| < 2^23, else +-0; r = (x + m) - m (round to nearest); r -= 1.0 when !(r - x <= sign)
    // (cmpnless: not-less-or-equal, also for NaN); x - r (floorf inlined: an integral x gives 0).
    // ---------------------------------------------------------------------------------------------------------------
    internal static float CG_RadarFraction(float x)
    {
        uint xb = BitConverter.SingleToUInt32Bits(x);
        float sign = BitConverter.UInt32BitsToSingle(xb & 0x80000000u);
        float magnitude = BitConverter.UInt32BitsToSingle(xb & 0x7fffffffu);
        float m = magnitude < 8388608.0f ? 8388608.0f : 0.0f;
        m = BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(m) | (xb & 0x80000000u));
        float r = x + m;
        r = r - m;
        float d = r - x;
        if (!(d <= sign))
            r = r - 1.0f;
        return x - r;
    }

    // The clock step 00483b4f..00483bb1: fild frametime -> fstp float; Dvar_GetFloat(time) * 1000.0f (00c163dc) on the
    // x87 (53-bit), fdivr, fadd the float progress, fstp float.
    static float CG_RadarClockStep(LuiCodCgame cg, float seconds, float progress) =>
        (float)((double)(float)cg.frametime / ((double)seconds * 1000.0) + progress);

    static float CompassRadarDvar(ReadOnlySpan<byte> name) =>
        Dvars.Dvar_GetFloat(Dvars.Current.Dvar_FindVar(name)
            ?? throw new HksTrapException(0x0042d410, $"dvar {System.Text.Encoding.Latin1.GetString(name)} is not registered"));

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00798320 (CG) / 00878e20 (LUI): CG_GetRadarLineMargin(cg): partial = sqrt2 * compassMaxRange +
    // (float)(compassRadarLineThickness * compassMaxRange); full = (float)(cg_hudMapRadarLineThickness *
    // compassMapWorldSize[0]) (both products on the x87, exact before the float store); 0.5 * (partial - full >= 0.0 ?
    // partial : full) (an unordered compare takes full).
    // ---------------------------------------------------------------------------------------------------------------
    internal static float CG_GetRadarLineMargin(LuiCodCgame cg)
    {
        float maxRange = CompassRadarDvar("compassMaxRange"u8);
        float thickness = CompassRadarDvar("compassRadarLineThickness"u8) * maxRange;
        float partial = RadarSqrt2 * maxRange;
        partial = partial + thickness;
        float full = CompassRadarDvar("cg_hudMapRadarLineThickness"u8) * cg.compassMapWorldSize[0];
        float extent = partial - full >= 0.0f ? partial : full;
        return extent * 0.5f;
    }

    // The radar line's world offset along the map's x axis (00604e10..00604ede, 0047eadd.., 00798f6e..):
    // (UL[0] * N[1] + UL[1] * -N[0] + (margin * 2.0 + worldSize[0]) * progress) - margin.
    static float CG_RadarLinePosition(LuiCodCgame cg, float progress)
    {
        float margin = CG_GetRadarLineMargin(cg);
        float negNorthX = -cg.compassNorth[0];
        float line = cg.compassMapUpperLeft[0] * cg.compassNorth[1];
        line = line + cg.compassMapUpperLeft[1] * negNorthX;
        float sweep = margin * 2.0f;
        sweep = sweep + cg.compassMapWorldSize[0];
        sweep = sweep * progress;
        line = line + sweep;
        return line - margin;
    }

    // One side of the radar line: x * N[1] + y * -N[0] - line < 0.
    static bool CG_RadarLineSide(LuiCodCgame cg, float x, float y, float line)
    {
        float d = x * cg.compassNorth[1];
        d = d + y * -cg.compassNorth[0];
        d = d - line;
        return 0.0f > d;
    }

    // The local radar ring: radius * old local progress < distance < radius * new local progress (squared; the distance
    // is dy * dy + dx * dx).
    static bool CG_LocalRadarRingPassed(LuiCodCgame cg, float x, float y, float oldRadius, float newRadius)
    {
        float dx = x - cg.localRadarPos[0];
        float dy = y - cg.localRadarPos[1];
        float distance = dy * dy;
        distance = distance + dx * dx;
        return distance > oldRadius * oldRadius && newRadius * newRadius > distance;
    }

    // An x87 fld / fstp of a float: the value, a signalling NaN quieted.
    static float X87Copy(float value) =>
        float.IsNaN(value) ? BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(value) | 0x00400000u) : value;

    static void CompassDedicatedGuard()
    {
        if (Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("dedicated"u8)) != 0)
            Lui.Lui.Com_Error(1, "You can't call this on the dedicated server, there is no local client!\n");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00483af0: CG_CompassUpdateRadar(lcn). With neither the spy plane (ps +0x4a8) nor the satellite (+0x4ac):
    // radarProgress = 0. Otherwise radarType = satellite ? satellite : spy plane; the progress advances by frametime /
    // (compassRadarUpdateFastTime (type 2) or compassRadarUpdateTime * 1000) and keeps its fraction. Without
    // hasLocalRadar: localRadarProgress = 0; with it, it advances by compassLocalRadarUpdateTime the same way and the
    // players are pinged (0x32). Then, with the spy plane, the players (0x1b), turrets and vehicles are pinged; with the
    // local radar, all three again. The old progress values passed are the frame's previous ones (0 when unset).
    // ---------------------------------------------------------------------------------------------------------------
    internal static void CG_CompassUpdateRadar(int localClientNum, LuiCodCgame cg)
    {
        float oldProgress = 0.0f, oldLocal = 0.0f;
        var ps = cg.predictedPlayerState;
        if (ps.radarEnabled == 0 && ps.satelliteTypeEnabled == 0)
        {
            cg.radarProgress = 0.0f;
        }
        else
        {
            oldProgress = cg.radarProgress;
            cg.radarType = ps.satelliteTypeEnabled != 0 ? ps.satelliteTypeEnabled : ps.radarEnabled;
            float seconds = cg.radarType == 2
                ? CompassRadarDvar("compassRadarUpdateFastTime"u8)
                : CompassRadarDvar("compassRadarUpdateTime"u8);
            cg.radarProgress = CG_RadarClockStep(cg, seconds, cg.radarProgress);
            cg.radarProgress = CG_RadarFraction(cg.radarProgress);
        }
        if (cg.hasLocalRadar == 0)
        {
            cg.localRadarProgress = 0.0f;
        }
        else
        {
            oldLocal = cg.localRadarProgress;
            float local = CG_RadarClockStep(cg, CompassRadarDvar("compassLocalRadarUpdateTime"u8), cg.localRadarProgress);
            local = CG_RadarFraction(local);
            cg.localRadarProgress = local;
            CG_CompassRadarPingEnemyPlayers(localClientNum, cg, oldProgress, cg.radarProgress, oldLocal, local);
        }
        if (ps.radarEnabled != 0)
        {
            CG_CompassRadarPingEnemyPlayers(localClientNum, cg, oldProgress, cg.radarProgress, oldLocal, cg.localRadarProgress);
            CG_CompassRadarPingEnemyTurrets(localClientNum, cg, oldProgress, cg.radarProgress, oldLocal, cg.localRadarProgress);
            CG_CompassRadarPingEnemyVehicles(localClientNum, cg, oldProgress, cg.radarProgress, oldLocal, cg.localRadarProgress);
        }
        if (cg.hasLocalRadar != 0)
        {
            CG_CompassRadarPingEnemyPlayers(localClientNum, cg, oldProgress, cg.radarProgress, oldLocal, cg.localRadarProgress);
            CG_CompassRadarPingEnemyTurrets(localClientNum, cg, oldProgress, cg.radarProgress, oldLocal, cg.localRadarProgress);
            CG_CompassRadarPingEnemyVehicles(localClientNum, cg, oldProgress, cg.radarProgress, oldLocal, cg.localRadarProgress);
        }
    }

    // 00604da7..00604de6: the sweep wrapped (old progress > new): CG_PlaySound(lcn, cgArray[lcn].clientNum (00638280),
    // NULL, 0, 0, 1.0f, cgMedia.radarSweepSound (01140674: "mpl_minimap_scan", registered 0061a288)) and nothing else.
    static readonly byte[] RadarSweepSoundAlias = "mpl_minimap_scan"u8.ToArray();

    static void CG_CompassRadarSweepSound(int localClientNum, LuiCodCgame cg)
    {
        var engine = LuiCodEngine.Current;
        if (engine.CgPlayEntitySoundAlias is { } play)
        {
            play(localClientNum, cg.clientNum, RadarSweepSoundAlias);
            return;
        }
        if (engine.radarSweepSoundReported_)
            return;
        engine.radarSweepSoundReported_ = true;
        LuiCodSeam.Print("T6 cgame: PORT-OMITTED: the compass radar sweep sound mpl_minimap_scan (CG_PlaySound 0055ec10 from 00604dda) has no client sound sink\n");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00604da0: CG_CompassRadarPingEnemyPlayers(lcn, oldProgress, progress, oldLocal, local). A wrapped sweep plays
    // the sweep sound and returns. Otherwise the radar line before and after (CG_RadarLinePosition), the local radar
    // radii compassLocalRadarRadius * old / new local progress, and the clients below com_maxclients (Dvar_GetInt
    // 00441060) and 18, except the local (nextSnap) client, with a valid clientinfo: the actor's enemy bit (bit 3 of
    // +0x48) = the local team is TEAM_FREE (0) or differs; CG_CopyPerks; an enemy whose entity (CG_GetEntity 0069d870) is
    // in the snapshot must be a player (eType 1) without eFlags 0x40000. It is pinged (lastEnemyPos = lastPos,
    // beginRadarFadeTime = time) when the sweep crossed it, unless perk 27 (perks[0] bit 27) with the GPS jammer bit 1;
    // and again when the local radar ring passed it, unless perk 41 (perks[1] bit 9). A ping first clears a lastUpdate in
    // the future and needs lastUpdate >= time - 1500.
    // ---------------------------------------------------------------------------------------------------------------
    static void CG_CompassRadarPingEnemyPlayers(int localClientNum, LuiCodCgame cg, float oldProgress, float progress,
                                                float oldLocal, float local)
    {
        if (oldProgress > progress)
        {
            CG_CompassRadarSweepSound(localClientNum, cg);
            return;
        }
        var next = cg.nextSnap ?? throw new HksTrapException(0x00604ded, "CG_CompassRadarPingEnemyPlayers: cgArray->nextSnap is NULL (retail dereferences it)");
        var localInfo = cg.clientinfo[next.ps.clientNum];
        float oldLine = CG_RadarLinePosition(cg, oldProgress);
        float newLine = CG_RadarLinePosition(cg, progress);
        float oldRadius = CompassRadarDvar("compassLocalRadarRadius"u8) * oldLocal;
        float newRadius = CompassRadarDvar("compassLocalRadarRadius"u8) * local;
        int maxClients = Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("com_maxclients"u8));
        for (int client = 0; client < 18; ++client)
        {
            if (client >= maxClients || client == next.ps.clientNum)
                continue;
            var info = cg.clientinfo[client];
            if (!info.infoValid)
                continue;
            var actor = cg.compassActors[client];
            bool enemy = localInfo.team == 0 || info.team != localInfo.team;
            actor.flags = (byte)((actor.flags & ~8) | (enemy ? 8 : 0));
            CG_CopyPerks(cg, client, actor.perks);
            if ((actor.flags & 8) == 0)
                continue;
            CompassDedicatedGuard();
            var entity = cg.clientEntities[client];
            if ((entity.flags378 & 2) != 0 && (entity.nextStateType != 1 || (entity.nextStateLerpEFlags & 0x40000) != 0))
                continue;
            float x = actor.lastPos[0], y = actor.lastPos[1];
            if (CG_RadarLineSide(cg, x, y, oldLine) != CG_RadarLineSide(cg, x, y, newLine))
            {
                int time = cg.time;
                if (actor.lastUpdate > time)
                    actor.lastUpdate = 0;
                if (actor.lastUpdate >= time - 1500 && (((actor.perks[0] >> 27) & 1) == 0 || (actor.flags & 2) == 0))
                    CG_RadarPingActor(actor, time);
            }
            if (CG_LocalRadarRingPassed(cg, x, y, oldRadius, newRadius))
            {
                int time = cg.time;
                if (actor.lastUpdate > time)
                    actor.lastUpdate = 0;
                if (actor.lastUpdate >= time - 1500 && ((actor.perks[1] >> 9) & 1) == 0)
                    CG_RadarPingActor(actor, time);
            }
        }
    }

    static void CG_RadarPingActor(LuiCodCompassActor actor, int time)
    {
        actor.lastEnemyPos[0] = X87Copy(actor.lastPos[0]);
        actor.lastEnemyPos[1] = X87Copy(actor.lastPos[1]);
        actor.beginRadarFadeTime = time;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0047eaa0: CG_CompassRadarPingEnemyTurrets: nothing for a wrapped sweep; the 32 turrets: (the inlined
    // dedicated guard) enemy (+0x20) = team 0 or not the local (nextSnap) client's team; an enemy crossed by the sweep,
    // or else passed by the local radar ring, clears a lastUpdate in the future and, with lastUpdate >= time - 1500,
    // gets pingTime = time.
    // ---------------------------------------------------------------------------------------------------------------
    static void CG_CompassRadarPingEnemyTurrets(int localClientNum, LuiCodCgame cg, float oldProgress, float progress,
                                                float oldLocal, float local)
    {
        if (oldProgress > progress)
            return;
        var next = cg.nextSnap ?? throw new HksTrapException(0x0047eabc, "CG_CompassRadarPingEnemyTurrets: cgArray->nextSnap is NULL (retail dereferences it)");
        var localInfo = cg.clientinfo[next.ps.clientNum];
        float oldLine = CG_RadarLinePosition(cg, oldProgress);
        float newLine = CG_RadarLinePosition(cg, progress);
        float oldRadius = CompassRadarDvar("compassLocalRadarRadius"u8) * oldLocal;
        float newRadius = CompassRadarDvar("compassLocalRadarRadius"u8) * local;
        foreach (var turret in cg.compassTurrets)
        {
            CompassDedicatedGuard();
            bool enemy = turret.team == 0 || turret.team != localInfo.team;
            turret.enemy = (byte)(enemy ? 1 : 0);
            if (!enemy)
                continue;
            float x = turret.lastPos[0], y = turret.lastPos[1];
            if (CG_RadarLineSide(cg, x, y, oldLine) == CG_RadarLineSide(cg, x, y, newLine) &&
                !CG_LocalRadarRingPassed(cg, x, y, oldRadius, newRadius))
                continue;
            int time = cg.time;
            if (turret.lastUpdate > time)
                turret.lastUpdate = 0;
            if (turret.lastUpdate >= time - 1500)
                turret.pingTime = time;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00798f30: CG_CompassRadarPingEnemyVehicles: nothing for a wrapped sweep; the 16 vehicles: (the inlined
    // dedicated guard) the entry's entity must be in the snapshot (+0x378 bit 1), an ET_VEHICLE (14) with vehicle info
    // (centity +0x2fc); an entry of team 0 or another team than the local client's, crossed by the sweep or passed by
    // the local radar ring, sets the vehicle info's +0x28 to time. The model's client entities are the first 18; a
    // vehicle entity (whose info the model does not hold) is a loud trap.
    // ---------------------------------------------------------------------------------------------------------------
    static void CG_CompassRadarPingEnemyVehicles(int localClientNum, LuiCodCgame cg, float oldProgress, float progress,
                                                 float oldLocal, float local)
    {
        if (oldProgress > progress)
            return;
        _ = cg.nextSnap ?? throw new HksTrapException(0x00798f4d, "CG_CompassRadarPingEnemyVehicles: cgArray->nextSnap is NULL (retail dereferences it)");
        _ = CG_RadarLinePosition(cg, oldProgress);
        _ = CG_RadarLinePosition(cg, progress);
        _ = CompassRadarDvar("compassLocalRadarRadius"u8);
        _ = CompassRadarDvar("compassLocalRadarRadius"u8);
        foreach (var vehicle in cg.compassVehicles)
        {
            CompassDedicatedGuard();
            if ((uint)vehicle.entityNum >= (uint)cg.clientEntities.Length)
                throw new HksTrapException(0x007990ab, $"CG_CompassRadarPingEnemyVehicles: entity {vehicle.entityNum} is past the model's client entities");
            var entity = cg.clientEntities[vehicle.entityNum];
            if ((entity.flags378 & 2) == 0 || entity.nextStateType != 14)
                continue;
            throw new HksTrapException(0x007990d3, "CG_CompassRadarPingEnemyVehicles: a vehicle's info (centity +0x2fc) is not modelled");
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007b6470: CG_CopyPerks(lcn, clientNum, perks): perks = 0, then the valid clientinfo's perks (+0x6c / +0x70);
    // (the CG_GetEntity dedicated guard) with the client's entity in the snapshot (+0x378 bit 1), BG_GetWeaponPerks of
    // its nextState.weapon (+0x2c0) ORed in (the 0040b960 call before it is a discarded lookup).
    // ---------------------------------------------------------------------------------------------------------------
    internal static void CG_CopyPerks(LuiCodCgame cg, int clientNum, uint[] perks)
    {
        perks[0] = 0;
        perks[1] = 0;
        var info = cg.clientinfo[clientNum];
        if (info.infoValid)
        {
            perks[0] = info.perks[0];
            perks[1] = info.perks[1];
        }
        CompassDedicatedGuard();
        var entity = cg.clientEntities[clientNum];
        if ((entity.flags378 & 2) != 0)
            (WeaponPerksOverride ?? BG_GetWeaponPerks)(entity.nextStateWeapon, perks);
    }

    /// <summary>Replaces BG_GetWeaponPerks for the radar oracle's replay (its rows carry the weapon perks); null in game.</summary>
    internal static Action<uint, uint[]>? WeaponPerksOverride;

    // t6mp 0057e110: BG_GetWeaponPerks(weapon, perks): the variant's weapon perks (+0x248 / +0x24c) ORed in, then each
    // leading non-NULL attachment's (+0xfc / +0x100) of BG_GetWeaponAttachments (004a80b0), stopping at the first NULL.
    internal static void BG_GetWeaponPerks(uint weapon, uint[] perks)
    {
        var z = VisE.Assets!.Database.Memory;
        uint variant = VisVariant(weapon, 0x0057e126);
        perks[0] |= z.U32(variant + 0x248);
        perks[1] |= z.U32(variant + 0x24c);
        foreach (uint attachment in VisE.Weapons.BG_GetWeaponAttachments_desc(weapon))
        {
            if (attachment == 0)
                break;
            perks[0] |= z.U32(attachment + 0xfc);
            perks[1] |= z.U32(attachment + 0x100);
        }
    }

    // ===============================================================================================================
    // t6mp 00425100: CG_CompassUpdateActors(lcn) and its helpers (00423010, 00422bb0, 00422c80, 00422d40, 00422d90,
    // 00422e00, 00424df0 / 00424d00): populates cg.compassActors[0..17] from snapshot entities and weapon fire pings
    // so the LUI friendly / enemy compass passes draw live teammates, firing dots, UAV pings, and VSAT arrows.
    // ===============================================================================================================
    static readonly byte[] RadarPingSoundAlias = "mpl_minimap_beep"u8.ToArray();

    internal static void CG_CompassRadarPingSound(int localClientNum, LuiCodCgame cg, float volume)
    {
        var engine = LuiCodEngine.Current;
        if (engine.CgPlayEntitySoundAliasVolume is { } playVolume)
            playVolume(localClientNum, cg.clientNum, RadarPingSoundAlias, volume);
        else if (engine.CgPlayEntitySoundAlias is { } play)
            play(localClientNum, cg.clientNum, RadarPingSoundAlias);
    }

    static bool DoesMovementCrossRadar(LuiCodCgame cg, float radarProgress, float x1, float y1, float x2, float y2)
    {
        float line = CG_RadarLinePosition(cg, radarProgress);
        bool side1 = CG_RadarLineSide(cg, x1, y1, line);
        bool side2 = CG_RadarLineSide(cg, x2, y2, line);
        return side1 != side2;
    }

    static bool DoesMovementCrossLocalRadar(LuiCodCgame cg, float localRadarProgress, float x1, float y1, float x2, float y2)
    {
        float r = CompassRadarDvar("compassLocalRadarRadius"u8) * localRadarProgress;
        float rSq = r * r;
        float dx1 = x1 - cg.localRadarPos[0], dy1 = y1 - cg.localRadarPos[1];
        float dx2 = x2 - cg.localRadarPos[0], dy2 = y2 - cg.localRadarPos[1];
        bool in1 = dy1 * dy1 + dx1 * dx1 < rSq;
        bool in2 = dy2 * dy2 + dx2 * dx2 < rSq;
        return in1 != in2;
    }

    static void RadarPingEnemyPlayer(LuiCodCompassActor entry, int time, int perkToIgnore)
    {
        if (time < entry.lastUpdate)
            entry.lastUpdate = 0;
        bool hasPerk = ((entry.perks[perkToIgnore >> 5] >> (perkToIgnore & 0x1f)) & 1) != 0;
        if (time - 1500 <= entry.lastUpdate && (!hasPerk || (perkToIgnore == 0x1b && (entry.flags & 2) == 0)))
        {
            entry.lastEnemyPos[0] = entry.lastPos[0];
            entry.lastEnemyPos[1] = entry.lastPos[1];
            entry.beginRadarFadeTime = time;
        }
    }

    static void SatellitePingEnemyPlayer(LuiCodCompassActor entry, int time, int perkToIgnore)
    {
        if (time < entry.lastUpdate)
            entry.lastUpdate = 0;
        bool hasPerk = perkToIgnore != 0x3f && ((entry.perks[perkToIgnore >> 5] >> (perkToIgnore & 0x1f)) & 1) != 0;
        if (time - 1500 <= entry.lastUpdate && !hasPerk)
        {
            entry.lastEnemyPos[0] = entry.lastPos[0];
            entry.lastEnemyPos[1] = entry.lastPos[1];
            entry.sattelitePingYaw = entry.lastYaw;
            int updateMs = Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("compassStaticImageUpdateTime"u8));
            if (updateMs < time - entry.beginStaticImageFadeTime)
            {
                entry.beginStaticImageFadeTime = time;
                entry.satelliteEnemyPos[0] = entry.lastPos[0];
                entry.satelliteEnemyPos[1] = entry.lastPos[1];
                entry.beginSatelliteFadeTime = time;
            }
        }
    }

    static bool CanLocalPlayerHearFootsteps(LuiCodCgame cg, System.Numerics.Vector3 pos, int clientNum)
    {
        if (!Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar("compassEnemyFootstepEnabled"u8)))
            return false;
        if (cg.predictedPlayerState.pm_type != 0)
            return false;
        if (cg.ClientHasPerk(clientNum, 0x32, VisWeaponHasPerk))
            return false;
        float dx = pos.X - cg.predictedPlayerState.origin[0];
        float dy = pos.Y - cg.predictedPlayerState.origin[1];
        float dz = pos.Z - cg.predictedPlayerState.origin[2];
        float maxRange = CompassRadarDvar("compassEnemyFootstepMaxRange"u8);
        if (dy * dy + dx * dx > maxRange * maxRange)
            return false;
        if (MathF.Abs(dz) > CompassRadarDvar("compassEnemyFootstepMaxZ"u8))
            return false;
        if (cg.snap is null || cg.nextSnap is null)
            return false;
        float dt = (cg.nextSnap.serverTime - cg.snap.serverTime) * 0.001f;
        if (dt <= 0.0f)
            return false;
        var cent = cg.clientEntities[clientNum];
        if (!cent.prevPoseOriginValid)
            return false;
        float invDt = 1.0f / dt;
        float vx = (cent.poseOrigin.X - cent.prevPoseOrigin.X) * invDt;
        float vy = (cent.poseOrigin.Y - cent.prevPoseOrigin.Y) * invDt;
        float minSpeed = CompassRadarDvar("compassEnemyFootstepMinSpeed"u8);
        return vy * vy + vx * vx >= minSpeed * minSpeed;
    }

    static void CompassUpdatePos(LuiCodCgame cg, LuiCodCompassActor entry, System.Numerics.Vector3 pos, int clientNum)
    {
        if ((entry.flags & 8) != 0 && cg.inKillCam == 0)
        {
            if (cg.predictedPlayerState.radarEnabled != 0 && cg.time - 1500 < entry.lastUpdate &&
                DoesMovementCrossRadar(cg, cg.radarProgress, entry.lastPos[0], entry.lastPos[1], pos.X, pos.Y))
                RadarPingEnemyPlayer(entry, cg.time, 0x1b);

            if (cg.predictedPlayerState.satelliteTypeEnabled != 0 && cg.time - 1500 < entry.lastUpdate)
            {
                bool showsJammer = Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar("perk_blackbirdShowsGpsJammer"u8));
                SatellitePingEnemyPlayer(entry, cg.time, showsJammer ? 0x3f : 0x1b);
            }

            if (cg.time < entry.sensorGrenadePingTime)
            {
                bool showsJammer = Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar("perk_blackbirdShowsGpsJammer"u8));
                SatellitePingEnemyPlayer(entry, cg.time, showsJammer ? 0x3f : 0x1b);
            }

            if (CanLocalPlayerHearFootsteps(cg, pos, clientNum))
            {
                if (cg.time < entry.lastUpdate)
                    entry.lastUpdate = 0;
                if (cg.time - 1500 <= entry.lastUpdate && ((entry.perks[1] >> 0x12) & 1) == 0)
                {
                    entry.lastEnemyPos[0] = entry.lastPos[0];
                    entry.lastEnemyPos[1] = entry.lastPos[1];
                    entry.beginRadarFadeTime = cg.time;
                }
            }

            if (cg.hasLocalRadar != 0 &&
                DoesMovementCrossLocalRadar(cg, cg.localRadarProgress, entry.lastPos[0], entry.lastPos[1], pos.X, pos.Y))
            {
                if (cg.time < entry.lastUpdate)
                    entry.lastUpdate = 0;
                if (cg.time - 1500 <= entry.lastUpdate && ((entry.perks[1] >> 9) & 1) == 0)
                {
                    entry.lastEnemyPos[0] = entry.lastPos[0];
                    entry.lastEnemyPos[1] = entry.lastPos[1];
                    entry.beginRadarFadeTime = cg.time;
                }
            }
        }
        entry.lastPos[0] = pos.X;
        entry.lastPos[1] = pos.Y;
    }

    internal static void CG_CompassUpdatePlayers(int localClientNum, LuiCodCgame cg)
    {
        if (cg.nextSnap is not { } next)
            return;
        var localInfo = cg.clientinfo[next.ps.clientNum];
        if (!localInfo.infoValid || localInfo.team == 9)
            return;
        int maxClients = Math.Min(Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("com_maxclients"u8)), LuiCodCgame.MAX_CLIENTS);
        for (int client = 0; client < maxClients; ++client)
        {
            var info = cg.clientinfo[client];
            if (!info.infoValid)
                continue;
            var cent = cg.clientEntities[client];
            if ((cent.flags378 & 2) == 0)
                continue;
            var entry = cg.compassActors[client];
            bool enemy = localInfo.team == 0 || info.team != localInfo.team;
            entry.flags = (byte)((entry.flags & ~0x09) | (enemy ? 8 : 0) | (info.needsRevive ? 1 : 0));
            CG_CopyPerks(cg, client, entry.perks);
            if (cent.nextStateType == 1 && (cent.nextStateLerpEFlags & 0x40000u) == 0 && cent.poseOriginValid)
            {
                CompassUpdatePos(cg, entry, cent.poseOrigin, client);
                entry.lastUpdate = cg.time;
                entry.lastYaw = cent.poseYaw;
                bool inVeh = (cent.nextStateLerpEFlags & 0x4000u) != 0 && (cent.nextStateLerpEFlags2 & 0x10000000u) == 0;
                bool gpsJammer = (cent.nextStateLerpEFlags2 & 0x1000u) != 0;
                entry.flags = (byte)((entry.flags & ~0x06) | (inVeh ? 4 : 0) | (gpsJammer ? 2 : 0));
                if ((cent.nextStateLerpEFlags & 0x400000u) != 0 && entry.pingTime <= cg.time)
                    entry.pingTime = cg.time + 3000;
            }
        }
        int packed = next.ps.iCompassPlayerInfo;
        if (packed != 0)
        {
            int client = packed & 0x3f;
            if ((uint)client < LuiCodCgame.MAX_CLIENTS)
            {
                var info = cg.clientinfo[client];
                var entry = cg.compassActors[client];
                bool enemy = localInfo.team == 0 || info.team != localInfo.team;
                entry.flags = (byte)((entry.flags & ~8) | (enemy ? 8 : 0));
                CG_CopyPerks(cg, client, entry.perks);
                var pos = new System.Numerics.Vector3(
                    cg.refdefVieworg[0] + (((packed >> 6) & 0x1ff) * 4 - 0x3fc),
                    cg.refdefVieworg[1] + (((packed >> 15) & 0x1ff) * 4 - 0x3fc),
                    cg.refdefVieworg[2]);
                CompassUpdatePos(cg, entry, pos, client);
                entry.lastYaw = (sbyte)(packed >> 24) * 1.40625f;
                entry.flags = (byte)(entry.flags & ~4);
                entry.lastUpdate = cg.time;
                if ((next.ps.eFlags & 0x800000u) != 0 && entry.pingTime <= cg.time)
                    entry.pingTime = cg.time + 3000;
            }
        }
    }

    // t6mp 00424df0 -> 00424d00: CG_CompassAddWeaponPingInfo / Internal
    internal static void CG_CompassAddWeaponPingInfo(int localClientNum, LuiCodCgame cg, int entityNum, int entityType,
                                                     System.Numerics.Vector3 origin, int msec, bool isSuppressedFire)
    {
        if (entityType == 2 || (uint)entityNum >= LuiCodCgame.MAX_CLIENTS || cg.nextSnap is not { } next)
            return;
        int shooterTeam = cg.clientinfo[entityNum].team;
        if (shooterTeam == 9)
            return;
        int localTeam = cg.clientinfo[next.ps.clientNum].team;
        bool enemy = localTeam == 0 || shooterTeam != localTeam;
        if (enemy && (cg.matchUIVisibilityFlags & 0x200u) != 0 &&
            cg.predictedPlayerState.radarEnabled == 0 && cg.predictedPlayerState.satelliteTypeEnabled == 0)
            return;
        var entry = cg.compassActors[entityNum];
        if (!isSuppressedFire)
            entry.beginFadeTime = cg.time + msec;
        entry.flags = (byte)((entry.flags & ~8) | (enemy ? 8 : 0));
        entry.beginShoutCasterFadeTime = cg.time + msec;
        CG_CopyPerks(cg, entityNum, entry.perks);
        if (enemy)
        {
            CompassUpdatePos(cg, entry, origin, entityNum);
            if (!isSuppressedFire)
            {
                entry.lastEnemyPos[0] = origin.X;
                entry.lastEnemyPos[1] = origin.Y;
            }
        }
    }
}
