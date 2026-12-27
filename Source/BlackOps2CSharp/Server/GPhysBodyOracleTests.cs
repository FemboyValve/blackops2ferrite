using System.Numerics;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    const int PhysBodyOracleGent = 1012;

    // PHYS-BODY (GPhysBody.cs, GPhysEntity.cs) against GPhysBodyOracle.g.cs (Tests/WeaponOracle/phys_body_oracle.py: t6mp's
    // shape creators, Phys_ObjCreateAxis 005cfbd0 (the whole creation chain), Phys_ObjGetPosition / GetVelocities / IsAsleep,
    // G_UpdatePhysicsPose 00837d40 and Phys_ObjDestroy 00543820 whole in unicorn): per case the id, the world's counts, the
    // unique id, the pool counts and the queries; at the end every word of the used physics buffer and physGlob. The world is a
    // private T6PhysWorld after Phys_Init, its three dvar handles fake dvars with each case's values; the shapes' zone data
    // (synthetic brushes) is the oracle's scratch region in a private zone memory; G_UpdatePhysicsPose writes a spare gentity.
    [HudSuite("phys-body-oracle")]
    static void PhysBodyOracle(T6HudRig rig)
    {
        var g = rig.Game;
        static string Hex(uint v) => v.ToString("x8");
        static float Fl(uint b) => BitConverter.UInt32BitsToSingle(b);
        var zone = new XMemory();
        zone.Map(PhysBodyOracleScratch, (uint)PhysBodyOracleScratchWords.Length * 4, "phys-body-oracle scratch");
        for (int i = 0; i < PhysBodyOracleScratchWords.Length; ++i)
            zone.W32(PhysBodyOracleScratch + (uint)i * 4, PhysBodyOracleScratchWords[i]);
        var world = new T6PhysWorld(null);
        world.Phys_Init();
        var gravity = new Dvar { Name = "phys_gravity"u8.ToArray(), Type = DvarType.Float };
        var gravityDir = new Dvar { Name = "phys_gravity_dir"u8.ToArray(), Type = DvarType.Float3 };
        var disable = new Dvar { Name = "phys_disableEntsAndDynEntsCollision"u8.ToArray(), Type = DvarType.Bool };
        world.phys_gravity = gravity;
        world.phys_gravity_dir = gravityDir;
        world.phys_disableEntsAndDynEntsCollision = disable;
        uint gent = T6GameMemory.Ent(PhysBodyOracleGent);
        byte[] savedGent = g.mem.Bytes(gent, T6GameMemory.GENTITY_SIZE).ToArray();
        try
        {
            uint[] Counts() =>
            [
                (uint)world.ObjectCount, world.U32(world.g_physics_system + 0x198), world.U32(world.G_BPM + 0x40),
                world.U32(world.G_BPM + 0x4c), world.U32(world.G_BPM + 0x74), world.U32(world.g_axis_aligned_sweep_and_prune),
                world.g_gjk_unique_id_database, (uint)world.aabb_pool_count, (uint)world.brush_pool_count,
                (uint)world.partition_pool_count, (uint)world.double_sphere_pool_count, (uint)world.cylinder_pool_count,
                (uint)world.obb_pool_count, (uint)world.polygon_cylinder_pool_count,
            ];
            static T6PhysMat44 Mat(ReadOnlySpan<uint> w) => new()
            {
                X = new(Fl(w[0]), Fl(w[1]), Fl(w[2])), Y = new(Fl(w[3]), Fl(w[4]), Fl(w[5])),
                Z = new(Fl(w[6]), Fl(w[7]), Fl(w[8])), W = new(Fl(w[9]), Fl(w[10]), Fl(w[11])),
            };
            static Vector3 V(ReadOnlySpan<uint> w) => new(Fl(w[0]), Fl(w[1]), Fl(w[2]));
            int cases = PhysBodyOracleCases.Length / PhysBodyOracleCaseWords, bad = 0;
            var ids = new uint[cases];
            for (int c = 0; c < cases; ++c)
            {
                ReadOnlySpan<uint> k = PhysBodyOracleCases.AsSpan(c * PhysBodyOracleCaseWords, PhysBodyOracleCaseWords);
                var row = new List<uint>();
                string? failure = null;
                try
                {
                    switch (k[0])
                    {
                        case 1:
                        {
                            var visitor = new GjkCollisionVisitor(world, zone);
                            for (int s = 0; s < (int)k[2]; ++s)
                            {
                                ReadOnlySpan<uint> w = PhysBodyOracleGeoms.AsSpan(((int)k[1] + s) * PhysBodyOracleGeomWords, PhysBodyOracleGeomWords);
                                int stype = (int)w[1];
                                uint geom = w[0] switch
                                {
                                    1 => visitor.CreateAabb(V(w[2..]), V(w[5..]), stype),
                                    2 => visitor.CreateBrush(w[2], stype),
                                    5 => visitor.CreateCylinder((int)w[2], Fl(w[3]), Fl(w[4]), Mat(w[5..]), stype),
                                    6 => visitor.CreateObb(Mat(w[2..]), V(w[14..]), stype),
                                    _ => visitor.CreatePolygonCylinder(V(w[2..]), V(w[5..]), stype),
                                };
                                visitor.CreateEpilog(geom, 0);
                            }
                            gravity.Current.Value = Fl(k[3]);
                            for (int i = 0; i < 3; ++i)
                                gravityDir.Current.SetVector(i, Fl(k[4 + i]));
                            disable.Current.Enabled = k[7] != 0;
                            world.W32(world.g_physics_system, k[42]);
                            world.W32(world.g_physics_system + 4, k[43]);
                            float[] pos = [Fl(k[8]), Fl(k[9]), Fl(k[10])], quat = [Fl(k[11]), Fl(k[12]), Fl(k[13]), Fl(k[14])],
                                vel = [Fl(k[15]), Fl(k[16]), Fl(k[17])];
                            PhysPreset preset = PhysPreset.FromDwords(k.Slice(18, PhysPreset.Dwords));
                            uint ud = world.Phys_ObjCreateAxis(pos, quat, vel, preset, visitor.List, 1, (int)k[39], (int)k[40], (int)k[41], zone);
                            ids[c] = ud;
                            row.Add(ud);
                            row.AddRange(Counts());
                            if (ud != 0)
                            {
                                Span<float> p = stackalloc float[3], q = stackalloc float[4], t = stackalloc float[3], a = stackalloc float[3];
                                world.Phys_ObjGetPosition(ud, p, q);
                                foreach (float v in p) row.Add(BitConverter.SingleToUInt32Bits(v));
                                foreach (float v in q) row.Add(BitConverter.SingleToUInt32Bits(v));
                                world.Phys_ObjGetVelocities(ud, t, a);
                                foreach (float v in t) row.Add(BitConverter.SingleToUInt32Bits(v));
                                foreach (float v in a) row.Add(BitConverter.SingleToUInt32Bits(v));
                                row.Add(world.Phys_ObjIsAsleep(ud) ? 1u : 0u);
                                g.mem.Clear(gent, T6GameMemory.GENTITY_SIZE);
                                g.mem.I32(gent + GL.gentity_t.physObjId) = (int)ud;
                                g.G_UpdatePhysicsPose(world, gent);
                                foreach (uint o in new uint[] { GE.r_currentOrigin, EntityPos + TrajectoryBase, GE.r_currentAngles })
                                    for (uint i = 0; i < 3; ++i)
                                        row.Add(g.mem.U32(gent + o + i * 4));
                            }
                            world.W32(world.g_physics_system, 0);
                            world.W32(world.g_physics_system + 4, 0);
                            break;
                        }
                        case 2:
                            world.Phys_ObjDestroy(ids[k[1]]);
                            row.Add(ids[k[1]]);
                            row.AddRange(Counts());
                            break;
                        default:
                        {
                            uint ud = ids[k[1]], rb = world.U32(ud);
                            world.W32(rb + T6PhysWorld.RbFlags, k[2]);
                            world.W32(rb + 0x68, k[3]);
                            bool asleep = world.Phys_ObjIsAsleep(ud);
                            row.Add(ud);
                            row.AddRange(Counts());
                            row.Add(asleep ? 1u : 0u);
                            break;
                        }
                    }
                }
                catch (T6GameTrap trap)
                {
                    failure = $"trap {Hex(trap.Address)} {trap.Message}";
                }
                while (row.Count < PhysBodyOracleRowWords)
                    row.Add(0);
                ReadOnlySpan<uint> expected = PhysBodyOracleResults.AsSpan(c * PhysBodyOracleRowWords, PhysBodyOracleRowWords);
                if ((failure != null || !row.ToArray().AsSpan().SequenceEqual(expected)) && ++bad <= 8)
                {
                    int first = 0;
                    while (first < row.Count && row[first] == expected[first]) ++first;
                    Console.WriteLine($"[phys-body-oracle] case {c} ({PhysBodyOracleNames[c]}): {failure ?? $"word {first}: {Hex(row[Math.Min(first, row.Count - 1)])} expected {Hex(expected[Math.Min(first, expected.Length - 1)])}"}");
                    Console.WriteLine($"    got      {string.Join(" ", row.Select(Hex))}");
                    Console.WriteLine($"    expected {string.Join(" ", expected.ToArray().Select(Hex))}");
                }
            }
            rig.CheckEqual(bad, 0, $"{cases} cases: ids, the world's counts, the unique id and pool counts, the queries and G_UpdatePhysicsPose as t6mp's");
            rig.CheckEqual(world.BufferCurrent, T6PhysWorld.BufferBase + (uint)PhysBodyOracleUsedFinal, "the linear buffer ends where t6mp's does");
            var words = new Dictionary<uint, uint>();
            for (int i = 0; i < PhysBodyOracleFinal.Length; i += 2)
                words[PhysBodyOracleFinal[i]] = PhysBodyOracleFinal[i + 1];
            bad = 0;
            for (uint o = 0; o < PhysBodyOracleUsedFinal; o += 4)
            {
                uint a = world.U32(T6PhysWorld.BufferBase + o), e = words.TryGetValue(o, out uint v) ? v : 0;
                if (a != e && ++bad <= 8)
                    Console.WriteLine($"[phys-body-oracle] buffer +{o:x}: {Hex(a)} expected {Hex(e)}");
            }
            rig.CheckEqual(bad, 0, $"the whole used buffer (0x{PhysBodyOracleUsedFinal:x} bytes): bodies, user data, broad phase, sweep and prune, shapes, slot pools");
            bad = 0;
            for (int i = 0; i < PhysBodyOracleGlob.Length; ++i)
                if (world.U32(T6PhysWorld.PhysGlob + (uint)i * 4) != PhysBodyOracleGlob[i] && ++bad <= 4)
                    Console.WriteLine($"[phys-body-oracle] physGlob +{i * 4:x}: {Hex(world.U32(T6PhysWorld.PhysGlob + (uint)i * 4))} expected {Hex(PhysBodyOracleGlob[i])}");
            rig.CheckEqual(bad, 0, "physGlob (the user data list, userRigidBodies, the times)");

            // Outside the oracle: unicorn's fld m32 keeps a signalling NaN, the hardware quiets it (rigid_body::set's x87 copy of
            // the velocity, Phys_ObjGetVelocities' copies).
            var probe = new GjkCollisionVisitor(world, zone);
            probe.CreateEpilog(probe.CreateAabb(new(0f, 0f, 0f), new(1f, 2f, 3f), 0), 0);
            float snan = BitConverter.UInt32BitsToSingle(0x7fa00000);
            var mass = new PhysPreset { Mass = 2f, Friction = 1f, Bounce = 0.25f };
            uint body = world.Phys_ObjCreateAxis([1f, 2f, 3f], [0f, 0f, 0f, 1f], [snan, -0f, 4f], mass, probe.List, 1, 0x7777, 0, 1, zone);
            rig.Check(world.U32(world.U32(body) + 0x90) == 0x7fe00000u && world.U32(world.U32(body) + 0x94) == 0x80000000u,
                "rigid_body::set's x87 copy quiets a signalling NaN velocity and keeps -0");
            world.W32(body + T6PhysWorld.UdVelocity, 0x7fa00001u);
            Span<float> tv = stackalloc float[3], av = stackalloc float[3];
            world.Phys_ObjGetVelocities(body, tv, av);
            rig.CheckEqual(BitConverter.SingleToUInt32Bits(tv[0]), 0x7fe00001u, "Phys_ObjGetVelocities' fld / fstp quiets a signalling NaN");
            world.Phys_ObjDestroy(body);
            rig.CheckEqual(world.ObjectCount, (int)PhysBodyOracleGlob[2], "the probe body is gone again");
        }
        finally
        {
            savedGent.CopyTo(g.mem.Bytes(gent, T6GameMemory.GENTITY_SIZE));
        }
    }
}
