using T6.Content.Hks;
using T6.Content.LuiCod;

namespace T6.Game;

// P-05c: the compass radar against retail. The oracle rows (T6CompassRadarOracle.g.cs) come from
// Tests/ViewOracle/compass_radar_oracle.py, which runs two t6mp routines whole in unicorn:
//   * 0087f920 LUIElement_Compass_RadarEffects (Lui.LUIX_CompassRadarSweep): the rotated / full-map draw's arguments;
//   * 00483af0 CG_CompassUpdateRadar (LuiCod.CG_CompassUpdateRadar) with its pings 00604da0 / 0047eaa0 / 00798f30: the
//     clocks, the radar type, the sweep sounds and the actor / turret words the pings write.
// The replay builds each row's state in the port's model and compares bit for bit.
internal static partial class T6CompassRadarTests
{
    static float F(uint bits) => BitConverter.UInt32BitsToSingle(bits);
    static uint B(float value) => BitConverter.SingleToUInt32Bits(value);

    static Dvar FindDvar(string name) =>
        Dvars.Current.Dvar_FindVar(System.Text.Encoding.Latin1.GetBytes(name))
        ?? throw new InvalidOperationException($"dvar {name} is not registered");

    [HudSuite("compass-radar-oracle")]
    static void CompassRadarOracle(T6HudRig rig)
    {
        var engine = rig.ClientEngine;
        using var scope = engine.Enter();
        // The update rows' dvars, in the oracle's order (sorted by their t6mp pointers 01079d10 .. 01079e1c).
        string[] updateNames = ["compassLocalRadarRadius", "compassRadarUpdateFastTime", "compassRadarUpdateTime",
                                "cg_hudMapRadarLineThickness", "compassMaxRange", "compassRadarLineThickness",
                                "compassLocalRadarUpdateTime"];
        var updateDvars = updateNames.Select(FindDvar).ToArray();
        var range = FindDvar("compassMaxRange");
        var line = FindDvar("compassRadarLineThickness");
        var hud = FindDvar("cg_hudMapRadarLineThickness");
        var maxClients = FindDvar("com_maxclients");
        rig.CheckEqual(Dvars.Dvar_GetInt(FindDvar("dedicated")), 0, "dedicated is 0 (the oracle's)");
        var all = updateDvars.Append(maxClients).Distinct().ToArray();
        var saved = all.Select(d => d.Current).ToArray();
        var savedCg = engine.cgArray;
        var savedSound = engine.CgPlayEntitySoundAlias;
        try
        {
            SweepReplay(rig, engine, range, line, hud);
            UpdateReplay(rig, engine, updateDvars, maxClients);
        }
        finally
        {
            for (int i = 0; i < all.Length; ++i) all[i].Current = saved[i];
            engine.cgArray = savedCg;
            engine.CgPlayEntitySoundAlias = savedSound;
            LuiCod.WeaponPerksOverride = null;
        }
    }

    static void SweepReplay(T6HudRig rig, LuiCodEngine engine, Dvar range, Dvar line, Dvar hud)
    {
        int rotated = 0, flat = 0, none = 0, mismatches = 0;
        for (int row = 0; row < SweepOracle.Length / SweepOracleRow; ++row)
        {
            ReadOnlySpan<uint> c = SweepOracle.AsSpan(row * SweepOracleRow, SweepOracleRow);
            int compassType = (int)c[0];
            var cg = engine.cgArray = new LuiCodCgame { time = 1000, drawHud = 1 };
            cg.nextSnap = new LuiCodSnapshot();
            cg.clientNum = (int)c[1];
            cg.clientinfo[cg.clientNum].team = (int)c[2];
            Span<float> rect = [F(c[3]), F(c[4]), F(c[5]), F(c[6])];
            Span<float> color = [F(c[7]), F(c[8]), F(c[9]), F(c[10])];
            float alpha = F(c[11]);
            cg.scramblerEnemyAlpha = F(c[12]);
            cg.globalScramblerActive = 0;
            cg.inKillCam = (int)c[13];
            cg.predictedPlayerState.radarEnabled = (int)c[14];
            cg.radarProgress = F(c[15]);
            cg.compassNorth[0] = F(c[16]); cg.compassNorth[1] = F(c[17]);
            cg.compassMapUpperLeft[0] = F(c[18]); cg.compassMapUpperLeft[1] = F(c[19]);
            cg.compassMapWorldSize[0] = F(c[20]); cg.compassMapWorldSize[1] = F(c[21]);
            cg.refdefVieworg[0] = F(c[22]); cg.refdefVieworg[1] = F(c[23]);
            cg.refdefViewAngles[1] = F(c[24]);
            cg.compassNorthYaw = F(c[25]);
            range.Current.W0 = c[26];
            line.Current.W0 = c[27];
            hud.Current.W0 = c[28];
            var d = T6.Content.Lui.Lui.LUIX_CompassRadarSweep(0, cg, compassType, rect, color, alpha);
            uint kind = c[29];
            uint[] got = d is { } s
                ? [s.Rotated ? 1u : 2u, B(s.X0), B(s.Y0), B(s.X1), B(s.Y1), B(s.R), B(s.G), B(s.B), B(s.A),
                   s.Rotated ? B(s.PivotX) : 0, s.Rotated ? B(s.PivotY) : 0, s.Rotated ? B(s.Angle) : 0]
                : new uint[12];
            if (kind == 1) ++rotated; else if (kind == 2) ++flat; else ++none;
            if (!got.AsSpan().SequenceEqual(c.Slice(29, 12)))
            {
                ++mismatches;
                Console.WriteLine($"sweep row {row}: port {string.Join(' ', got.Select(v => v.ToString("x8")))}, " +
                    $"retail {string.Join(' ', c.Slice(29, 12).ToArray().Select(v => v.ToString("x8")))}");
            }
        }
        Console.WriteLine($"compass-radar-oracle sweep: {SweepOracle.Length / SweepOracleRow} rows: {rotated} rotated, {flat} full-map, " +
            $"{none} not drawn, {mismatches} mismatches");
        rig.CheckEqual(mismatches, 0, "0087f920 matches t6mp on every sweep row");
        rig.Check(rotated > 50 && flat > 30 && none > 50, "the sweep rows cover the partial map, the full map and no draw");
    }

    const int UpdateHead = 27, ClientWords = 20, TurretWords = 8, ActorOut = 7;

    static void UpdateReplay(T6HudRig rig, LuiCodEngine engine, Dvar[] dvars, Dvar maxClients)
    {
        int mismatches = 0, sounds = 0, actorPings = 0, turretPings = 0, wraps = 0, integral = 0;
        var weaponPerks = new Dictionary<uint, (uint, uint)>();
        LuiCod.WeaponPerksOverride = (weapon, perks) =>
        {
            var (w0, w1) = weaponPerks[weapon];
            perks[0] |= w0;
            perks[1] |= w1;
        };
        int results = UpdateHead + OraclePicked * (ClientWords + TurretWords);
        for (int row = 0; row < UpdateOracle.Length / UpdateOracleRow; ++row)
        {
            ReadOnlySpan<uint> c = UpdateOracle.AsSpan(row * UpdateOracleRow, UpdateOracleRow);
            var cg = engine.cgArray = new LuiCodCgame();
            var snap = cg.nextSnap = new LuiCodSnapshot();
            cg.clientNum = (int)c[0];
            int localClient = (int)c[1];
            snap.ps.clientNum = localClient;
            cg.clientinfo[localClient].infoValid = true;
            cg.clientinfo[localClient].team = (int)c[2];
            cg.predictedPlayerState.radarEnabled = (int)c[3];
            cg.predictedPlayerState.satelliteTypeEnabled = (int)c[4];
            cg.hasLocalRadar = (int)c[5];
            cg.radarProgress = F(c[6]);
            cg.localRadarProgress = F(c[7]);
            cg.frametime = (int)c[8];
            cg.time = (int)c[9];
            cg.radarType = (int)c[10];
            cg.compassNorth[0] = F(c[11]); cg.compassNorth[1] = F(c[12]);
            cg.compassMapUpperLeft[0] = F(c[13]); cg.compassMapUpperLeft[1] = F(c[14]);
            cg.compassMapWorldSize[0] = F(c[15]); cg.compassMapWorldSize[1] = F(c[16]);
            cg.localRadarPos[0] = F(c[17]); cg.localRadarPos[1] = F(c[18]);
            for (int i = 0; i < dvars.Length; ++i) dvars[i].Current.W0 = c[19 + i];
            maxClients.Current.W0 = c[26];
            weaponPerks.Clear();
            int[] clients = new int[OraclePicked];
            for (int k = 0; k < OraclePicked; ++k)
            {
                ReadOnlySpan<uint> p = c.Slice(UpdateHead + k * ClientWords, ClientWords);
                int client = clients[k] = (int)p[0];
                var info = cg.clientinfo[client];
                info.infoValid = p[1] != 0;
                info.team = (int)p[2];
                info.perks[0] = p[3]; info.perks[1] = p[4];
                var entity = cg.clientEntities[client];
                entity.flags378 = p[5];
                entity.nextStateType = unchecked((short)p[6]);
                entity.nextStateLerpEFlags = p[7];
                entity.nextStateWeapon = p[8];
                weaponPerks[p[8]] = (p[9], p[10]);
                var actor = cg.compassActors[client];
                actor.lastUpdate = (int)p[11];
                actor.lastPos[0] = F(p[12]); actor.lastPos[1] = F(p[13]);
                actor.lastEnemyPos[0] = F(p[14]); actor.lastEnemyPos[1] = F(p[15]);
                actor.beginRadarFadeTime = (int)p[16];
                actor.perks[0] = p[17]; actor.perks[1] = p[18];
                actor.flags = (byte)p[19];
            }
            int[] turrets = new int[OraclePicked];
            for (int k = 0; k < OraclePicked; ++k)
            {
                ReadOnlySpan<uint> p = c.Slice(UpdateHead + OraclePicked * ClientWords + k * TurretWords, TurretWords);
                var turret = cg.compassTurrets[turrets[k] = (int)p[0]];
                turret.entityNum = (int)p[1];
                turret.lastUpdate = (int)p[2];
                turret.pingTime = (int)p[3];
                turret.lastPos[0] = F(p[4]); turret.lastPos[1] = F(p[5]);
                turret.team = (int)p[6];
                turret.enemy = (byte)p[7];
            }
            int soundCount = 0, soundEntity = 0;
            engine.CgPlayEntitySoundAlias = (lcn, entity, alias) =>
            {
                if (lcn != 0 || !alias.AsSpan().SequenceEqual("mpl_minimap_scan"u8))
                    throw new InvalidOperationException("the radar sweep sound's arguments");
                if (soundCount++ == 0) soundEntity = entity;
            };
            float oldProgress = cg.radarProgress;
            LuiCod.CG_CompassUpdateRadar(0, cg);

            var got = new List<uint> { B(cg.radarProgress), (uint)cg.radarType, B(cg.localRadarProgress), (uint)soundCount,
                                       (uint)soundEntity };
            foreach (int client in clients)
            {
                var a = cg.compassActors[client];
                got.AddRange([(uint)a.lastUpdate, B(a.lastEnemyPos[0]), B(a.lastEnemyPos[1]), (uint)a.beginRadarFadeTime,
                              a.perks[0], a.perks[1], a.flags]);
            }
            uint othersChanged = 0;
            for (int i = 0; i < 18; ++i)
            {
                if (clients.Contains(i)) continue;
                var a = cg.compassActors[i];
                if (a.lastUpdate != 0 || a.lastPos.Any(v => v != 0) || a.lastEnemyPos.Any(v => v != 0) ||
                    a.beginRadarFadeTime != 0 || a.perks.Any(v => v != 0) || a.flags != 0)
                    othersChanged |= 1u << i;
            }
            got.Add(othersChanged);
            uint enemyMask = 0, otherPing = 0, otherUpdate = 0;
            for (int i = 0; i < 32; ++i)
            {
                var t = cg.compassTurrets[i];
                if (t.enemy != 0) enemyMask |= 1u << i;
                if (!turrets.Contains(i)) { otherPing |= (uint)t.pingTime; otherUpdate |= (uint)t.lastUpdate; }
            }
            got.AddRange([enemyMask, otherPing, otherUpdate]);
            foreach (int i in turrets)
                got.AddRange([(uint)cg.compassTurrets[i].lastUpdate, (uint)cg.compassTurrets[i].pingTime]);

            ReadOnlySpan<uint> want = c.Slice(results);
            // what the rows cover
            sounds += (int)want[3];
            if (F(c[6]) > F(want[0])) ++wraps;
            if (want[0] == 0 && (c[3] | c[4]) != 0 && F(c[6]) is 0.0f or 1.0f) ++integral;
            for (int k = 0; k < OraclePicked; ++k)
                if (want[5 + k * ActorOut + 3] != c[UpdateHead + k * ClientWords + 16]) ++actorPings;
            for (int k = 0; k < OraclePicked; ++k)
                if (want[5 + OraclePicked * ActorOut + 4 + k * 2 + 1] != c[UpdateHead + OraclePicked * ClientWords + k * TurretWords + 3]) ++turretPings;
            if (!got.ToArray().AsSpan().SequenceEqual(want))
            {
                ++mismatches;
                Console.WriteLine($"update row {row} (progress {oldProgress}): port {string.Join(' ', got.Select(v => v.ToString("x")))}");
                Console.WriteLine($"    retail {string.Join(' ', want.ToArray().Select(v => v.ToString("x")))}");
            }
        }
        Console.WriteLine($"compass-radar-oracle update: {UpdateOracle.Length / UpdateOracleRow} rows: {sounds} sweep sounds, " +
            $"{wraps} wraps, {integral} integral progress (to 0), {actorPings} actor pings, {turretPings} turret pings, " +
            $"{mismatches} mismatches");
        rig.CheckEqual(mismatches, 0, "00483af0 (with 00604da0 / 0047eaa0 / 00798f30) matches t6mp on every update row");
        rig.Check(sounds > 10 && actorPings > 20 && turretPings > 20 && integral > 0,
            "the update rows cover sweep sounds, actor and turret pings and an integral progress");
    }
}
