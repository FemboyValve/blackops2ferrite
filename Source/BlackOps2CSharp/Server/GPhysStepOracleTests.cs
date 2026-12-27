using System.Numerics;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // PHYS-STEP (GPhysStep.cs) against GPhysStepOracle.g.cs (Tests/WeaponOracle/phys_step_oracle.py: bodies made by t6mp's shape
    // creators and Phys_ObjCreateAxis, then Phys_RunToTime 00551c90 whole in unicorn -- UpdateRigidBody, the frame advance,
    // the time steps, the islands, the solver job, the integrators, the snapshot grab and the impact eligibility --, with the
    // collision callback cleared as the port skips it). Per op: physGlob's times, the XDoll accumulator, the counts and, per
    // live body, its pose, velocities, asleep state and flags; at the end every word of the used physics buffer and physGlob.
    [HudSuite("phys-step-oracle")]
    static void PhysStepOracle(T6HudRig rig)
    {
        static string Hex(uint v) => v.ToString("x8");
        static float Fl(uint b) => BitConverter.UInt32BitsToSingle(b);
        var zone = new XMemory();
        zone.Map(PhysStepOracleScratch, (uint)PhysStepOracleScratchWords.Length * 4, "phys-step-oracle scratch");
        for (int i = 0; i < PhysStepOracleScratchWords.Length; ++i)
            zone.W32(PhysStepOracleScratch + (uint)i * 4, PhysStepOracleScratchWords[i]);
        var world = new T6PhysWorld(null);
        world.Phys_Init();
        var gravity = new Dvar { Name = "phys_gravity"u8.ToArray(), Type = DvarType.Float };
        var gravityDir = new Dvar { Name = "phys_gravity_dir"u8.ToArray(), Type = DvarType.Float3 };
        var disable = new Dvar { Name = "phys_disableEntsAndDynEntsCollision"u8.ToArray(), Type = DvarType.Bool };
        var cutoff = new Dvar { Name = "phys_impact_distance_cutoff"u8.ToArray(), Type = DvarType.Float };
        var dedicated = new Dvar { Name = "dedicated"u8.ToArray(), Type = DvarType.Int };
        world.phys_gravity = gravity;
        world.phys_gravity_dir = gravityDir;
        world.phys_disableEntsAndDynEntsCollision = disable;
        world.phys_impact_distance_cutoff = cutoff;
        world.dedicated = dedicated;
        bool active = false;
        Vector3 view = default;
        world.CL_IsLocalClientActive = lcn => lcn == 0 && active;
        world.CgRefdefVieworg = () => view;
        // The oracle clears physics_system +8 (Phys_CollisionCallback 00480dd0), which time_step skips here (PORT-OMITTED).
        rig.CheckEqual(world.U32(world.g_physics_system + 8), T6PhysWorld.Phys_CollisionCallbackAddress, "Phys_Init set the collision callback");
        world.W32(world.g_physics_system + 8, 0);

        static T6PhysMat44 Mat(ReadOnlySpan<uint> w) => new()
        {
            X = new(Fl(w[0]), Fl(w[1]), Fl(w[2])), Y = new(Fl(w[3]), Fl(w[4]), Fl(w[5])),
            Z = new(Fl(w[6]), Fl(w[7]), Fl(w[8])), W = new(Fl(w[9]), Fl(w[10]), Fl(w[11])),
        };
        static Vector3 V(ReadOnlySpan<uint> w) => new(Fl(w[0]), Fl(w[1]), Fl(w[2]));
        int count = PhysStepOracleOps.Length / PhysStepOracleOpWords, bad = 0;
        var ids = new uint[count];
        var live = new List<int>();
        for (int c = 0; c < count; ++c)
        {
            ReadOnlySpan<uint> k = PhysStepOracleOps.AsSpan(c * PhysStepOracleOpWords, PhysStepOracleOpWords);
            string? failure = null;
            var row = new List<uint>();
            try
            {
                switch (k[0])
                {
                    case 1:
                    {
                        var visitor = new GjkCollisionVisitor(world, zone);
                        for (int s = 0; s < (int)k[2]; ++s)
                        {
                            ReadOnlySpan<uint> w = PhysStepOracleGeoms.AsSpan(((int)k[1] + s) * PhysStepOracleGeomWords, PhysStepOracleGeomWords);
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
                        float[] pos = [Fl(k[8]), Fl(k[9]), Fl(k[10])], quat = [Fl(k[11]), Fl(k[12]), Fl(k[13]), Fl(k[14])],
                            vel = [Fl(k[15]), Fl(k[16]), Fl(k[17])];
                        PhysPreset preset = PhysPreset.FromDwords(k.Slice(18, PhysPreset.Dwords));
                        ids[c] = world.Phys_ObjCreateAxis(pos, quat, vel, preset, visitor.List, 1, (int)k[39], (int)k[40], (int)k[41], zone);
                        live.Add(c);
                        break;
                    }
                    case 2:
                        world.Phys_ObjDestroy(ids[k[1]]);
                        live.Remove((int)k[1]);
                        break;
                    case 3:
                        gravity.Current.Value = Fl(k[2]);
                        for (int i = 0; i < 3; ++i)
                            gravityDir.Current.SetVector(i, Fl(k[3 + i]));
                        world.gravityChange = k[6] != 0;
                        cutoff.Current.Value = Fl(k[7]);
                        dedicated.Current.Integer = (int)k[8];
                        active = k[9] != 0;
                        view = V(k[10..]);
                        world.Phys_RunToTime((int)k[1]);
                        break;
                    default:
                    {
                        uint rb = world.U32(ids[k[1]]);
                        for (uint i = 0; i < k[3]; ++i)
                            world.W32(rb + k[2] + i * 4, k[4 + (int)i]);
                        break;
                    }
                }
                row.AddRange([(uint)c, (uint)world.timeLastSnapshot, (uint)world.timeLastUpdate, (uint)world.xdollTime,
                    (uint)world.ObjectCount, world.U32(world.g_physics_system + 0x198)]);
                foreach (int op in live)
                {
                    uint ud = ids[op];
                    Span<float> p = stackalloc float[3], q = stackalloc float[4], t = stackalloc float[3], a = stackalloc float[3];
                    world.Phys_ObjGetPosition(ud, p, q);
                    foreach (float v in p) row.Add(BitConverter.SingleToUInt32Bits(v));
                    foreach (float v in q) row.Add(BitConverter.SingleToUInt32Bits(v));
                    world.Phys_ObjGetVelocities(ud, t, a);
                    foreach (float v in t) row.Add(BitConverter.SingleToUInt32Bits(v));
                    foreach (float v in a) row.Add(BitConverter.SingleToUInt32Bits(v));
                    row.Add(world.Phys_ObjIsAsleep(ud) ? 1u : 0u);
                    row.Add(world.U32(ud + T6PhysWorld.UdFlags));
                    row.Add(world.U32(world.U32(ud) + T6PhysWorld.RbFlags));
                }
            }
            catch (T6GameTrap trap)
            {
                failure = $"trap {Hex(trap.Address)} {trap.Message}";
            }
            while (row.Count < PhysStepOracleRowWords)
                row.Add(0);
            ReadOnlySpan<uint> expected = PhysStepOracleResults.AsSpan(c * PhysStepOracleRowWords, PhysStepOracleRowWords);
            if ((failure != null || !row.ToArray().AsSpan().SequenceEqual(expected)) && ++bad <= 6)
            {
                int first = 0;
                while (first < row.Count && row[first] == expected[first]) ++first;
                Console.WriteLine($"[phys-step-oracle] op {c} ({PhysStepOracleNames[c]}): {failure ?? $"word {first}: {Hex(row[Math.Min(first, row.Count - 1)])} expected {Hex(expected[Math.Min(first, expected.Length - 1)])}"}");
            }
        }
        rig.CheckEqual(bad, 0, $"{count} ops: physGlob's times, the XDoll accumulator, every live body's pose, velocities, asleep state and flags as t6mp's");
        rig.CheckEqual(world.BufferCurrent, T6PhysWorld.BufferBase + (uint)PhysStepOracleUsedFinal, "the linear buffer ends where t6mp's does");
        var words = new Dictionary<uint, uint>();
        for (int i = 0; i < PhysStepOracleFinal.Length; i += 2)
            words[PhysStepOracleFinal[i]] = PhysStepOracleFinal[i + 1];
        bad = 0;
        for (uint o = 0; o < PhysStepOracleUsedFinal; o += 4)
        {
            uint a = world.U32(T6PhysWorld.BufferBase + o), e = words.TryGetValue(o, out uint v) ? v : 0;
            if (a != e && ++bad <= 8)
                Console.WriteLine($"[phys-step-oracle] buffer +{o:x}: {Hex(a)} expected {Hex(e)}");
        }
        rig.CheckEqual(bad, 0, $"the whole used buffer (0x{PhysStepOracleUsedFinal:x} bytes): bodies, solver nodes, island arrays, job input, slot pools");
        bad = 0;
        for (int i = 0; i < PhysStepOracleGlob.Length; ++i)
            if (world.U32(T6PhysWorld.PhysGlob + (uint)i * 4) != PhysStepOracleGlob[i] && ++bad <= 4)
                Console.WriteLine($"[phys-step-oracle] physGlob +{i * 4:x}: {Hex(world.U32(T6PhysWorld.PhysGlob + (uint)i * 4))} expected {Hex(PhysStepOracleGlob[i])}");
        rig.CheckEqual(bad, 0, "physGlob (the user data list, the times)");
        rig.CheckEqual(world.CollisionCallbacksSkipped, 0, "no collision callback was reached (cleared as in the oracle)");
    }

    // PHYS-STEP's visible result on the real launch path: a care-package-like script_model is launched (physicslaunch), its body
    // made by G_MoverTeam's physics arm, the shared world stepped by the client's clock (Phys_RunToTime) and the entity's pose read
    // back each server frame (G_CalcEntityPhysicsPositions): it falls at phys_gravity (no collision yet, PHYS-BROAD), and with
    // m_largest_vel_sq never raised (the collision callback is PORT-OMITTED) update_stability declares it stable after 1 s of
    // stepping, so the entity stops there ("stationary", the body destroyed).
    [HudSuite("phys-step-crate")]
    static void PhysStepCrate(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        XMemory z = g.Database.Memory;
        var model = g.Database.AssetsOfType(XAssetType.XModel).Where(a => !g.Database.IsDefault(XAssetType.XModel, a.Name))
            .FirstOrDefault(a => z.U32(a.Header + (uint)L.XModel.physPreset) != 0)
            ?? throw new InvalidOperationException("phys-step-crate needs a level XModel with a PhysPreset");
        T6PhysWorld world = g.PhysWorld;
        // The rig's host has no cgame: the impact eligibility sees the local client's view far away (restored below).
        var savedView = world.CgRefdefVieworg;
        world.CgRefdefVieworg = () => new Vector3(1e6f, 0f, 0f);
        try { PhysStepCrateFall(rig, g, world, model.Name); }
        finally { world.CgRefdefVieworg = savedView; }
    }

    static void PhysStepCrateFall(T6HudRig rig, T6ServerGame g, T6PhysWorld world, string modelName)
    {
        g.level_time = 5000;
        uint ent = g.G_Spawn();
        int number = g.mem.I32(ent + GE.s_number);
        g.mem.U16(ent + GE.classname) = g.scr_const["script_model"];
        g.mem.I16(ent + GE.s_eType) = 6;
        g.mem.U8(ent + GE.handler) = 8;
        int was = g.level_initializing;
        g.level_initializing = 1;
        g.G_SetModel(ent, modelName);
        g.level_initializing = was;
        g.G_DObjUpdate(ent);
        g.G_SetOrigin(ent, [100f, -200f, 1500f]);
        g.G_SetAngle(ent, [0f, 0f, 0f]);
        rig.CheckResult(rig.CallMethod(0x00402870, new T6HudRig.EntityArg(number)), "none", "physicslaunch the crate");
        g.G_MoverTeam(ent, null);
        int id = g.mem.I32(ent + GL.gentity_t.physObjId);
        rig.Check(id != 0 && id != PhysObjFailed, "G_MoverTeam's physics arm made the body");
        uint rb = world.U32((uint)id + T6PhysWorld.UdBody);
        float gravity = Dvars.Dvar_GetFloat(world.phys_gravity);
        rig.CheckEqual(world.U32(rb + 0x88), BitConverter.SingleToUInt32Bits(gravity), "the body's gravity is phys_gravity along phys_gravity_dir (0, 0, 1)");

        int clock = world.timeLastUpdate + 1000;
        world.Phys_RunToTime(clock);                                                            // the first step after a long pause: 100 ms
        float lastZ = g.ReadVec(ent + GE.r_currentOrigin)[2];
        float lastVz = 0f;
        int frames = 0;
        bool falling = true, accelerating = true, stopped = false;
        double fell = 0;
        for (; frames < 120 && !stopped; ++frames)
        {
            clock += 16;
            world.Phys_RunToTime(clock);
            g.level_time += 50;
            g.G_MoverTeam(ent, null);
            stopped = g.mem.I32(ent + GL.gentity_t.physObjId) == 0 || g.mem.U8(ent + EntityPos) == 0;
            if (stopped)
                break;
            Span<float> tv = stackalloc float[3], av = stackalloc float[3];
            world.Phys_ObjGetVelocities((uint)id, tv, av);
            float zNow = g.ReadVec(ent + GE.r_currentOrigin)[2];
            falling &= zNow < lastZ;
            accelerating &= tv[2] < lastVz;
            fell = 1500.0 - zNow;
            lastZ = zNow;
            lastVz = tv[2];
        }
        rig.Check(falling && accelerating, $"the crate's origin falls every frame and its downward velocity grows (fell {fell:0.0} units, vz {lastVz:0.0})");
        double seconds = 0.1 + 0.016 * frames;
        double free = -gravity * seconds * seconds / 2;
        rig.Check(fell > 0.8 * free && fell < 1.1 * free, $"the fall follows phys_gravity (semi-implicit Euler under the drags: {fell:0.0} of the continuous drag-free {free:0.0} units after {seconds:0.000} s)");
        rig.Check(stopped && frames < 120, $"the body is declared stable after 1 s of stepping (update_stability without calc_largest_vel_sq, PHYS-BROAD), frame {frames}");
        rig.CheckEqual(g.mem.U8(ent + EntityPos), (byte)0, "the stable crate's trajectory is stationary again (G_CalcEntityPhysicsPositions' asleep arm)");
        rig.CheckEqual(world.CollisionCallbacksSkipped > 0, true, "time_step reached the collision callback and skipped it (PORT-OMITTED)");
    }
}
