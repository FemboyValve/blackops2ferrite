using System.Numerics;

namespace T6.Game;

internal static class GMissileAttractorTests
{
    [HudSuite("missile-attractors")]
    static void Attractors(T6HudRig rig)
    {
        var g = rig.Game;
        using var isolation = rig.Isolate();
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance)!.Invoke(g, null);
        var initialized = typeof(T6ServerGame).GetField("missileAttractorsInitialized",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        bool priorInitialized = (bool)initialized.GetValue(g)!;
        initialized.SetValue(g, false);
        try
        {
            bool refused = false;
            try { g.Missile_ApplyAttractorsRepulsors(0); }
            catch (T6GameTrap) { refused = true; }
            rig.Check(refused, "missing G_InitGame table ownership refuses consumer before entity dereference");
        }
        finally { initialized.SetValue(g, priorInitialized); }
        g.Missile_InitAttractors();
        uint missile = g.G_Spawn(), target = g.G_Spawn();
        uint trajectory = missile + GE.s_lerp + GL.LerpEntityState.pos;
        uint weapon = g.G_GetWeaponForFullName("smaw_mp");
        g.mem.U32(missile + GL.entityState_s.weapon) = weapon;
        try
        {
            ResetVelocity();
            g.Missile_ApplyAttractorsRepulsors(missile);
            rig.Check(Velocity() == new Vector3(1000, 0, 0), "actual initialized empty table preserves trajectory");
            rig.CheckResult(rig.CallFn(0x004fb650, new T6HudRig.VectorArg(100, 100, 0), 1000f, 1000f), "int:0",
                "script origin attractor occupies first free source slot");
            g.Missile_ApplyAttractorsRepulsors(missile);
            var velocity = Velocity();
            rig.Check(velocity.Y > 0 && velocity.X > 0 && MathF.Abs(velocity.Length() - g.WeaponDefs.Def(weapon).iProjectileSpeed) < .01f,
                "real attractor turns forward missile toward target while restoring authored speed");
            rig.Check(g.mem.F32(missile + GE.s_lerp + GL.LerpEntityState.apos + GL.trajectory_t.trBase + 4) > 0,
                "steered trajectory publishes its real yaw");
            rig.CheckResult(rig.CallFn(0x00689d20, 0), "none", "delete clears the actual attractor record");
            rig.CheckResult(rig.CallFn(0x0053e0b0, new T6HudRig.VectorArg(100, 0, 0), 1000f, 1000f), "int:0",
                "repulsor reuses deleted slot");
            ResetVelocity(); g.Missile_ApplyAttractorsRepulsors(missile);
            rig.Check(Velocity().Z > 0, "centerline repulsor follows source negative-axis/negative-strength fallback");
            rig.CallFn(0x00689d20, 0);
            rig.CallFn(0x004fb650, new T6HudRig.VectorArg(-100, 100, 0), 1000f, 1000f);
            ResetVelocity(); g.Missile_ApplyAttractorsRepulsors(missile);
            rig.Check(Velocity() == new Vector3(1000, 0, 0), "behind-missile source cannot attract");
            rig.CallFn(0x00689d20, 0);
            rig.CallFn(0x004fb650, new T6HudRig.VectorArg(100, 100, 0), 1000f, 10f);
            ResetVelocity(); g.Missile_ApplyAttractorsRepulsors(missile);
            rig.Check(Velocity() == new Vector3(1000, 0, 0), "out-of-range source cannot attract");
            rig.CallFn(0x00689d20, 0);
            rig.CheckResult(rig.CallFn(0x004fb650, new T6HudRig.VectorArg(1, 2, 3), 1f, float.NaN),
                "int:0", "paired client unordered max-distance follows its valid branch");
            rig.CallFn(0x00689d20, 0);
            rig.CheckResult(rig.CallFn(0x004fb650, new T6HudRig.VectorArg(1, 2, 3), 1f, 0f),
                "error:maxDist must be greater than zero", "ordered zero max-distance is rejected before activation");
            var targetArg = new T6HudRig.EntityArg(g.mem.I32(target + GE.s_number));
            g.mem.F32(target + GE.r_currentOrigin) = 100;
            g.mem.F32(target + GE.r_currentOrigin + 4) = 100;
            rig.CheckResult(rig.CallFn(0x006a3380, targetArg, 1000f, 1000f), "int:0",
                "entity attractor publishes a real entity reference");
            rig.Check((g.mem.U32(target + GE.flags) & 0x800000) != 0, "entity owner sets source free-reference flag");
            g.mem.F32(target + GE.r_currentOrigin + 4) = -100;
            ResetVelocity(); g.Missile_ApplyAttractorsRepulsors(missile);
            rig.Check(Velocity().Y < 0, "entity-bound attractor reads current owner origin instead of captured script position");
            g.G_FreeEntity(target); target = 0;
            ResetVelocity(); g.Missile_ApplyAttractorsRepulsors(missile);
            rig.Check(Velocity() == new Vector3(1000, 0, 0), "real entity free retires all source references before slot reuse");
            target = g.G_Spawn();
            g.mem.F32(target + GE.r_currentOrigin) = 100;
            g.mem.F32(target + GE.r_currentOrigin + 4) = 100;
            rig.CheckResult(rig.CallFn(0x004316e0, new T6HudRig.EntityArg(g.mem.I32(target + GE.s_number)), 1000f, 1000f),
                "int:0", "script entity repulsor uses the genuine table producer");
            rig.Check((g.mem.U32(target + GE.flags) & 0x800000) == 0,
                "literal source repulsor producer does not invent the attractor flag");
            ResetVelocity(); g.Missile_ApplyAttractorsRepulsors(missile);
            rig.Check(Velocity().Y < 0, "owned entity repulsor steers away before retirement");
            uint retired = target;
            g.G_FreeEntity(target); target = 0;
            ResetVelocity(); g.Missile_ApplyAttractorsRepulsors(missile);
            rig.Check(Velocity() == new Vector3(1000, 0, 0), "flagless repulsor retires through genuine owned-reference cleanup");
            int savedTime = g.LevelI32(GL.level_locals_t.time);
            var reused = new List<uint>();
            try
            {
                g.LevelI32(GL.level_locals_t.time) = savedTime + 500;
                for (int i = 0; i < T6GameMemory.MAX_GENTITIES && g.LevelU32(GL.level_locals_t.firstFreeEnt) != 0; ++i)
                {
                    uint expected = g.LevelU32(GL.level_locals_t.firstFreeEnt);
                    uint next = g.G_Spawn(); reused.Add(next);
                    if (next == retired) break;
                    if (next != expected) break;
                }
                rig.Check(reused.Contains(retired), "ordinary free-list allocator reuses the retired repulsor owner after source delay");
                g.mem.F32(retired + GE.r_currentOrigin) = 100;
                g.mem.F32(retired + GE.r_currentOrigin + 4) = -100;
                ResetVelocity(); g.Missile_ApplyAttractorsRepulsors(missile);
                rig.Check(Velocity() == new Vector3(1000, 0, 0), "recycled entity slot cannot inherit predecessor's repulsion");
            }
            finally
            {
                foreach (uint entity in reused) g.G_FreeEntity(entity);
                g.LevelI32(GL.level_locals_t.time) = savedTime;
            }
            rig.CheckResult(rig.CallFn(0x00689d20, -1), "error:Invalid attractor or repulsor", "unsigned slot bounds reject negative delete");
            // Unchanged client008323b0, real float-atan00a77c8f and all SSE
            // arithmetic execute in the paired probe. Only definition lookup
            // (controlled speed1800) is the sole intercepted call. Source
            // vectoangles005cd2a0 and its angle helpers execute unchanged.
            // Restore the loaded definition after this arithmetic transaction.
            var definition = g.WeaponDefs.Def(weapon);
            int authoredSpeed = definition.iProjectileSpeed;
            try
            {
                definition.iProjectileSpeed = 1800;
                foreach (var sample in new (Vector3 Origin, float Strength, bool Attracts, uint X, uint Y, uint Z, uint Pitch, uint Yaw)[]
                {
                    (new(100,100,0),1000,true,1155592892,1109033529,0,0,1067279537),
                    (new(100,0,0),1000,false,1155581382,0,1117902355,1135785523,0),
                    (new(100,40,10),37,true,1155596287,1060610345,1043833129,1135869765,1018891043),
                    (new(100,40,10),37,false,1155596268,0,1077809466,1135866854,0)
                })
                {
                    g.Missile_InitAttractors();
                    rig.CallFn(sample.Attracts ? 0x004fb650u : 0x0053e0b0u,
                        new T6HudRig.VectorArg(sample.Origin.X, sample.Origin.Y, sample.Origin.Z), sample.Strength, 1000f);
                    ResetVelocity(); g.Missile_ApplyAttractorsRepulsors(missile);
                    Vector3 actual = Velocity();
                    rig.Check(BitConverter.SingleToUInt32Bits(actual.X) == sample.X &&
                        BitConverter.SingleToUInt32Bits(actual.Y) == sample.Y && BitConverter.SingleToUInt32Bits(actual.Z) == sample.Z,
                        $"original client full attractor arithmetic {sample.Origin}/{sample.Strength}/{sample.Attracts}");
                    uint angles = missile + GE.s_lerp + GL.LerpEntityState.apos + GL.trajectory_t.trBase;
                    rig.Check(BitConverter.SingleToUInt32Bits(g.mem.F32(angles)) == sample.Pitch &&
                        BitConverter.SingleToUInt32Bits(g.mem.F32(angles + 4)) == sample.Yaw && g.mem.F32(angles + 8) == 0,
                        $"original client full attractor angle publication {sample.Origin}/{sample.Attracts}");
                }
            }
            finally { definition.iProjectileSpeed = authoredSpeed; g.Missile_InitAttractors(); }
            rig.CallFn(0x004fb650, new T6HudRig.VectorArg(100, 100, 0), 1e9f, 1000f);
            ResetVelocity(); g.Missile_ApplyAttractorsRepulsors(missile);
            var clamped = Velocity();
            rig.Check(MathF.Abs(clamped.Y / clamped.X - authoredSpeed / 1000f) < .0001f,
                "source attraction strength is limited by authored speed/perpendicular distance/ahead ratio");
            g.Missile_InitAttractors();
            for (int i = 0; i < 32; ++i)
                rig.CheckResult(rig.CallFn(0x004fb650, new T6HudRig.VectorArg(100, 100, 0), 1f, 1000f),
                    $"int:{i}", $"persistent source slot {i}");
            rig.CheckResult(rig.CallFn(0x0053e0b0, new T6HudRig.VectorArg(100, 100, 0), 1f, 1000f),
                "error:Ran out of attractor/repulsors.  Max allowed: 32", "source table capacity reports script failure");
            g.Missile_InitAttractors(); ResetVelocity(); g.Missile_ApplyAttractorsRepulsors(missile);
            rig.Check(Velocity() == new Vector3(1000, 0, 0), "map initialization clears previously occupied source table");
        }
        finally
        {
            if (target != 0) g.G_FreeEntity(target);
            g.G_FreeEntity(missile); g.Missile_InitAttractors();
        }
        Vector3 Velocity() => new(g.mem.F32(trajectory + GL.trajectory_t.trDelta),
            g.mem.F32(trajectory + GL.trajectory_t.trDelta + 4), g.mem.F32(trajectory + GL.trajectory_t.trDelta + 8));
        void ResetVelocity()
        {
            g.mem.F32(trajectory + GL.trajectory_t.trDelta) = 1000;
            g.mem.F32(trajectory + GL.trajectory_t.trDelta + 4) = 0;
            g.mem.F32(trajectory + GL.trajectory_t.trDelta + 8) = 0;
        }
    }
}
