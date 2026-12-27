using System.Numerics;

namespace T6.Game;

// ============================================================================
// hud suite "missile-target-offsets": the missile's lock-on target offset is three FLOATS, copied bit for bit. It
// mirrors the reference decomp's test_missile_target_offsets.py (its commit b3f0f64: the recovered G_FireRocket and
// G_DropBomb had written x and y through integer aliases of the entity union, which converted them numerically).
//   - G_FireRocket (t6mp 0066fbd7..0066fc0e; server 005b4574..005b4588): fld / fstp of the three members into the
//     entity's +0x268 / +0x26c / +0x270, or three zeros without an offset.
//   - missile_settarget (t6mp 00673b55..00673b65): the same three floats.
// G_DropBomb (server 005b4e9d..005b4eb1: the same copy) is not ported.
// ============================================================================

internal sealed partial class T6ServerGame
{
    [HudSuite("missile-target-offsets")]
    static void MissileTargetOffsets(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        g.G_SetupWeaponDef();
        rig.RegisterServerDvars();
        g.RegisterMissileDvars();
        using var isolation = rig.Isolate();
        g.Missile_InitAttractors();
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        uint weapon = g.G_GetWeaponForFullName("smaw_mp");
        rig.Check(weapon != 0, "smaw_mp is registered");
        if (weapon == 0)
            return;
        uint shooter = T6GameMemory.Ent(0);
        g.mem.U32(shooter + GL.entityState_s.weapon) = weapon;
        Vector3 start = new(1644.5f, 1414.72f, 1800);

        // The decomp test's finite bit patterns: values an integer conversion would change (fractions, large and tiny
        // magnitudes, a denormal), and the signed zero.
        uint[][] values =
        [
            [0x3f800000, 0xbf800000, 0x40490fdb],
            [0x3fc00000, 0xc0200000, 0x42f6e979],
            [0x00000000, 0x80000000, 0x00000000],
            [0x477fff80, 0xc7800100, 0x00800000],
            [0x33800000, 0xb3800000, 0x3eaaaaab],
        ];
        uint Fire(Vector3 offset, uint target) => g.G_FireRocket(shooter, weapon, start, Vector3.UnitX, Vector3.Zero, target, offset);

        uint plain = Fire(Vector3.Zero, 0);
        for (uint i = 0; i < 3; ++i)
            rig.CheckEqual(g.mem.U32(plain + RocketTargetOffset + i * 4), 0u, $"no offset: targetOffset[{i}] is zero");
        uint before = g.mem.U32(plain + RocketTargetOffset - 4), after = g.mem.U32(plain + RocketTargetOffset + 12);
        g.G_FreeEntity(plain);

        foreach (uint[] words in values)
        {
            Vector3 offset = new(BitConverter.UInt32BitsToSingle(words[0]), BitConverter.UInt32BitsToSingle(words[1]),
                BitConverter.UInt32BitsToSingle(words[2]));
            uint rocket = Fire(offset, T6GameMemory.Ent(1));
            for (uint i = 0; i < 3; ++i)
                rig.CheckEqual(g.mem.U32(rocket + RocketTargetOffset + i * 4), words[i],
                    $"G_FireRocket: targetOffset[{i}] holds the bits {words[i]:x8}");
            rig.CheckEqual(g.mem.U32(rocket + RocketTargetOffset - 4), before, "the word before the offset is the launch's own");
            rig.CheckEqual(g.mem.U32(rocket + RocketTargetOffset + 12), after, "the word after the offset is the launch's own");

            // missile_settarget(target, offset) and missile_settarget(target): the same floats, then zeros.
            for (uint i = 0; i < 3; ++i)
                g.mem.U32(rocket + RocketTargetOffset + i * 4) = 0xa5a5a5a5;
            var rocketArg = new T6HudRig.EntityArg(g.mem.I32(rocket + GE.s_number));
            var set = rig.CallMethod(0x00673ac0, rocketArg, new T6HudRig.EntityArg(1), new T6HudRig.VectorArg(offset.X, offset.Y, offset.Z));
            rig.Check(set.Error == null, $"missile_settarget with an offset: {set}");
            for (uint i = 0; i < 3; ++i)
                rig.CheckEqual(g.mem.U32(rocket + RocketTargetOffset + i * 4), words[i],
                    $"missile_settarget: targetOffset[{i}] holds the bits {words[i]:x8}");
            var clear = rig.CallMethod(0x00673ac0, rocketArg, new T6HudRig.EntityArg(1));
            rig.Check(clear.Error == null, $"missile_settarget without an offset: {clear}");
            for (uint i = 0; i < 3; ++i)
                rig.CheckEqual(g.mem.U32(rocket + RocketTargetOffset + i * 4), 0u, $"missile_settarget without an offset: targetOffset[{i}] is zero");
            g.G_FreeEntity(rocket);
        }
    }
}
