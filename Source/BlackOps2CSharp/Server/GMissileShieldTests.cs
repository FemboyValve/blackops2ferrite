using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // The riot shield against missiles and blasts: G_GetShieldTagMatrix (t6mp 004755a0), the blast protection by facing (0069fc70,
    // 00661330), the splash event (004d6e30), the push of a missile out of a moving shield (006915a0..006916f2) and the shield arms
    // of MissileImpact (00835b39..00835cbd).
    [HudSuite("missile-shield")]
    static void CheckMissileShield(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        g.G_SetupWeaponDef();
        rig.RegisterServerDvars();
        g.CM_ClearWorldSectors([-4096, -4096, -4096], [4096, 4096, 4096]);                     // the rig does not run SV_SpawnServer
        g.level_time = 5000;
        g.LevelI32(GL.level_locals_t.previousTime) = 4950;
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        uint shooter = T6GameMemory.Ent(0), bearer = T6GameMemory.Ent(1), bearerClient = T6GameMemory.Client(1);
        g.mem.U32(shooter + GE.client) = T6GameMemory.Client(0);
        g.mem.U32(bearer + GE.client) = bearerClient;
        Vector3 air = new(1644.5f, 1414.72f, 300f);
        g.SetEntOrigin(bearer, air);
        g.G_SetAngle(bearer, [0, 40, 0]);
        uint body = g.FindModelWithBones("j_head", "j_spineupper");
        rig.Check(body != 0, "the mounted zones hold a player body");
        if (body == 0)
            return;
        g.G_SetModel(bearer, g.ZoneString(g.Database.Memory.U32(body)));
        g.UpdatePlayerModel(bearer);

        // ---- G_GetShieldTagMatrix: the bearer's attached shield tag (here an authored bone stands for the shield's tag) ----
        ushort tag = g.HitPartString("j_spineupper");
        uint tagField = bearerClient + (uint)GC.AfterSess(GL.gclient_t.attachShieldTagName);
        Span<float> m = stackalloc float[12], expected = stackalloc float[12];
        g.mem.U16(tagField) = 0;
        rig.Check(!g.G_GetShieldTagMatrix(bearer, m), "a bearer without an attached shield tag has no shield matrix");
        g.mem.U16(tagField) = tag;
        rig.Check(g.G_GetShieldTagMatrix(bearer, m) && g.G_DObjGetWorldTagMatrix(bearer, tag, expected) && m.SequenceEqual(expected),
            "the shield matrix is the world matrix of the client's attached shield tag");
        Vector3 forward = new(m[0], m[1], m[2]), tagOrigin = new(m[9], m[10], m[11]);

        // ---- 00661330 / 0069fc70: the protection dvar by how squarely the shield faces the blast ----
        Vector3 side = Vector3.Normalize(Vector3.Cross(forward, MathF.Abs(forward.Z) < .9f ? Vector3.UnitZ : Vector3.UnitX));
        float[] Point(float degrees)
        {
            float r = degrees * MathF.PI / 180f;
            Vector3 p = tagOrigin + (forward * MathF.Cos(r) + side * MathF.Sin(r)) * 200f;
            return [p.X, p.Y, p.Z];
        }
        rig.CheckEqual(g.G_GetShieldBlastDamageProtection(bearer, Point(0)), 0f, "a shield that is not deployed (otherFlags 0x80) gives no protection");
        g.mem.U32(bearerClient + GL.playerState_s.otherFlags) |= 0x80;
        rig.Check(Math.Abs(g.ShieldFacingDot(bearer, Point(0)) - 1.0) < 1e-5 && Math.Abs(g.ShieldFacingDot(bearer, Point(90))) < 1e-5
            && Math.Abs(g.ShieldFacingDot(bearer, Point(180)) + 1.0) < 1e-5, "the facing is the tag's forward axis against the direction to the blast");
        foreach (var (degrees, dvar) in new[] { (5f, "shieldBlastDamageProtection_30"), (20f, "shieldBlastDamageProtection_60"),
            (45f, "shieldBlastDamageProtection_120"), (75f, "shieldBlastDamageProtection_180") })
            rig.CheckEqual(g.G_GetShieldBlastDamageProtection(bearer, Point(degrees)), g.DvarFloat(dvar), $"a blast {degrees} degrees off the shield face reads {dvar}");
        rig.CheckEqual(g.G_GetShieldBlastDamageProtection(bearer, Point(120)), 0f, "a blast behind the shield is not protected");
        rig.CheckEqual(g.DvarFloat("shieldBlastDamageProtection_30"), 0.4f, "the image's default protection within 30 degrees is 0.4");
        g.mem.U16(tagField) = 0;
        rig.Check(g.ShieldFacingDot(bearer, Point(0)) == -1.0 && g.G_GetShieldBlastDamageProtection(bearer, Point(0)) == 0f,
            "without the shield tag the facing is -1: no protection");
        g.mem.U16(tagField) = tag;
        rig.CheckEqual(g.G_GetShieldBlastDamageProtection(shooter, Point(0)), 0f, "a player without a deployed shield is not protected");

        // ---- 004d6e30: the splash event ----
        uint prop = g.G_Spawn();
        foreach (var (points, scale, parm) in new[] { (120.75f, 0.5f, 60u), (1e9f, 1f, 0x3ffffffu), (-3f, 1f, 0x3ffffffu), (0.9f, 1f, 0u) })
        {
            g.G_AddShieldSplashDamageEvent(prop, points, scale);
            int sequence = g.mem.U16(prop + (uint)GL.entityState_s.eventSequence);
            rig.Check(g.mem.U8(prop + (uint)GL.entityState_s.events + (uint)((sequence - 1) & 3)) == 0x42
                && g.mem.U32(prop + (uint)GL.entityState_s.eventParms + (uint)((sequence - 1) & 3) * 4) == parm,
                $"shield splash event 0x42 carries trunc({points} * {scale}) clamped to 0x3ffffff as unsigned: {parm}");
        }
        g.G_FreeEntity(prop);

        // ---- 006915a0..006916f2: a missile against a moving shield bearer is pushed a fifth of his velocity ----
        uint shieldWeapon = g.G_GetWeaponForFullName("riotshield_mp");
        rig.CheckEqual(g.WeaponDefs.Def(shieldWeapon).weapType, 8, "the authored riot shield is weapon type 8");
        uint frag = g.G_GetWeaponForFullName("frag_grenade_mp");
        T6WeaponDef fragDef = g.WeaponDefs.Def(frag);
        uint bearerVelocity = bearerClient + (uint)GL.playerState_s.velocity;
        var hitTrace = new T6MissileTrace { HitType = 1, HitId = 1, Normal = new Vector3(-1, 0, 0), Fraction = .5f };
        Vector3 start = air + new Vector3(-40, 0, 20);
        foreach (var (weaponHeld, velocity, flight, pushed, what) in new[]
        {
            (shieldWeapon, new Vector3(100, 50, 0), new Vector3(-500, 0, 0), true, "a missile flying against the bearer's motion is pushed"),
            (shieldWeapon, new Vector3(100, 50, 0), new Vector3(500, 0, 0), false, "a missile flying with the bearer's motion is left"),
            (shieldWeapon, new Vector3(0, 0, 0), new Vector3(-500, 0, 0), false, "a standing bearer does not push"),
            (frag, new Vector3(100, 50, 0), new Vector3(-500, 0, 0), false, "a player without a shield in hand does not push"),
        })
        {
            g.mem.U32(bearerClient + (uint)GL.playerState_s.weapon) = weaponHeld;
            g.WriteVector(bearerVelocity, velocity);
            uint missile = g.SpawnTestMissile(frag, shooter, start, flight, 0xa);
            Vector3 hit = start, end = start;
            g.MissileBounceFlagAdjust(missile, fragDef, hitTrace, 0, frag, ref hit, ref end);
            Vector3 push = pushed ? new Vector3(velocity.X * 0.2f, velocity.Y * 0.2f, velocity.Z * 0.2f) : Vector3.Zero;
            Vector3 trBase = new(g.mem.F32(missile + GE.s_pos + TrajectoryBase), g.mem.F32(missile + GE.s_pos + TrajectoryBase + 4), g.mem.F32(missile + GE.s_pos + TrajectoryBase + 8));
            rig.Check(g.EntOrigin(missile) == start + push && trBase == start + push, what + " (origin and trajectory base alike)");
            g.G_FreeEntity(missile);
        }
        g.WriteVector(bearerVelocity, Vector3.Zero);

        // ---- MissileImpact's shield arms (00835b39..00835cbd) ----
        // The rig loads no gametype script (the damage callback handle is 0), so the bearer's script callback is where these runs end:
        // reaching it, with the bearer unhurt, is the shield arm (the ordinary arm would have gone through G_Damage instead).
        rig.CheckEqual(g.g_scr_data.gametype_playerdamage, 0u, "the rig has no script damage callback");
        g.mem.U8(bearer + GE.takedamage) = 1;
        g.mem.I32(bearer + GE.health) = 100;
        uint crossbow = g.G_GetWeaponForFullName("crossbow_mp");
        var shieldHit = new T6MissileTrace { HitType = 1, HitId = 1, Normal = -forward, Fraction = .5f, PartGroup = 0x14 };
        uint bolt = g.SpawnTestMissile(crossbow, shooter, tagOrigin + forward * 50f, -forward * 4000f, 0xc);
        bool reachedCallback = false;
        try { g.MissileImpact(bolt, shieldHit, -forward, tagOrigin); }
        catch (T6.Content.Loader.ZoneMemoryException) { reachedCallback = true; }
        rig.Check(reachedCallback && g.mem.I32(bearer + GE.health) == 100 && g.mem.U16(bolt + (uint)GL.entityState_s.eventSequence) == 0,
            "an impact on the shield goes to the bearer's damage callback (G_ShieldNotifyAndDamage) before any damage or impact event");
    }
}
