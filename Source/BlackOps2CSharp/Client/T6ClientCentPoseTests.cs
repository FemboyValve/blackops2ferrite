using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientCentPoseTests
{
    // The cgame pose resolver (T6ClientCompletedEntityPoses, T6ClientScriptWorld.CentPose): every entity type x every
    // pose reader, on the entity's first frame, between two snapshots, hidden, linked, with an owner that poses it,
    // with an owner that cannot, and after the entity left. No reader may fail.
    // No actor (0x10): an actor exists only in Zombies, where CG_ResetActorEntity (t6zm 00497780) gives it a tree over
    // its AI type's animations; this Multiplayer rig has none (retail dereferences the absent tree).
    static readonly int[] Types = [0, 1, 2, 3, 4, 6, 0xb, 0xc, 0xd, 0xe, 0x14];

    [HudSuite("client-cent-pose")]
    static void Resolver(T6HudRig rig)
    {
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {}, () => new(0, 10, false, false), () => 0);
        var instance = rig.Game.clientInst;
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        GscVm.Scr_InitSystem(instance);
        if (instance.canonicalStrings!.gCanonicalStringTableCount == 0) GscObjCompiler.Scr_ResetObjCompile(rig.Inst);
        GscObjCompiler.Scr_ResetObjCompile(instance);
        instance.gScrClassMap[0].id = GscVariable.Scr_AllocArray(instance);
        instance.gScrClassMap[0].entArrayId = GscVariable.Scr_AllocArray(instance);
        world.RegisterFields(runtime);
        world.ClientFields.FinalizeRegistration();
        var oldCg = rig.ClientEngine.cgArray;
        var cg = new LuiCodCgame { clientNum = 5, time = 100 };
        rig.ClientEngine.cgArray = cg;
        var poses = world.CompletedEntityPoses;
        // The owner of players, corpses, items and missiles: poses what the test lets it, counts what it is asked.
        var ownerPoses = new Dictionary<int, T6ClientCompletedEntityPoses.Pose>();
        var asked = new List<int>();
        T6ClientCompletedEntityPoses.Owner owner = (entity, _) => { asked.Add(entity); return ownerPoses.TryGetValue(entity, out var pose) ? pose : null; };
        try
        {
            // Entity 100 + i has type Types[i]; 200 + i is a general entity linked to it with the local offset (10, 0, 0);
            // 300 + i has the same type and is itself linked to general entity 90.
            Vector3 local = new(10, 0, 0);
            Vector3 At(int i, int time) => new(1000 * i, time, 0);
            (int, int, int, uint, Vector3)[] States(int time, bool hidden, Func<int, bool> keep) =>
                Types.SelectMany((type, i) => new[]
                {
                    (100 + i, type, -1, hidden ? 0x20u : 0u, At(i, time)),
                    (200 + i, 0, 100 + i, 0u, local),
                    (300 + i, type, 90, 0u, local),
                }).Where(state => keep(state.Item1)).Append((90, 0, -1, 0u, new Vector3(0, 0, 500))).ToArray();

            // ---- no snapshot, never admitted ----
            rig.Check(Safe(() => world.CentPose(100)) == (Vector3.Zero, Vector3.Zero), "an entity the client never held has a zero centity pose");
            rig.CheckEqual(world.AudioContext.SoundPose(100), Vector3.Zero, "a sound on an entity the client never held plays at the zero pose");

            foreach (bool withOwner in new[] { false, true })
            foreach (bool hidden in new[] { false, true })
            {
                string mode = $"{(withOwner ? "owner" : "no owner")}, {(hidden ? "hidden" : "visible")}";
                world.ClearSnapshot();
                for (int type = 1; type <= 4; ++type)
                    if (withOwner) poses.RegisterOwner(type, owner); else poses.UnregisterOwner(type, owner);
                ownerPoses.Clear();
                // ---- the first frame of every entity: one snapshot ----
                Admit(100, States(100, hidden, _ => true));
                cg.time = 100;
                for (int i = 0; i < Types.Length; ++i)
                {
                    int type = Types[i];
                    string what = $"type {type:x} ({mode})";
                    rig.Check(Safe(() => world.CentPose(100 + i)).Origin == At(i, 100), $"first frame: {what} has the pose of its only state");
                    rig.CheckEqual(world.AudioContext.SoundPose(100 + i), At(i, 100), $"first frame: a sound on {what} plays at it");
                    rig.Check(Vector3.Distance(Safe(() => world.CentPose(300 + i)).Origin, new(10, 0, 500)) < .001f,
                        $"first frame: {what} linked to a general entity is posed under it");
                }
                var children = Capture();
                for (int i = 0; i < Types.Length; ++i)
                    rig.Check(children.TryGetValue(200 + i, out var child) && Vector3.Distance(child.Origin, At(i, 100) + local) < .001f,
                        $"first frame: a general entity linked to type {Types[i]:x} ({mode}) is posed under it");

                // ---- between two snapshots ----
                Admit(200, States(200, hidden, _ => true));
                cg.time = 150;
                for (int i = 0; i < Types.Length; ++i)
                {
                    int type = Types[i];
                    string what = $"type {type:x} ({mode})";
                    rig.Check(Safe(() => world.CentPose(100 + i)).Origin == At(i, 150), $"{what} is interpolated between its two states");
                    rig.CheckEqual(world.AudioContext.SoundPose(100 + i), At(i, 150), $"a sound on {what} plays at the interpolated pose");
                }
                children = Capture();
                for (int i = 0; i < Types.Length; ++i)
                    rig.Check(children.TryGetValue(200 + i, out var child) && Vector3.Distance(child.Origin, At(i, 150) + local) < .001f,
                        $"a general entity linked to type {Types[i]:x} ({mode}) follows the interpolated parent");
                // The pose of an entity that links to no parent needs no pass (EvaluateUnlinkedReceivedPose): it is the pose the
                // pass publishes, bit for bit; a linked entity's pose is the parent's tag, which only the pass evaluates.
                foreach (var (number, description) in children)
                {
                    var direct = world.EvaluateUnlinkedReceivedPose(number, description.Generation);
                    bool linked = number is >= 200 and < 300 || number >= 300;
                    if (linked) rig.Check(direct is null, $"entity {number} ({mode}) links to a parent: only the pass poses it");
                    else rig.Check(direct is { } pose && T6Bits.Equal(pose.Origin, description.Origin) && T6Bits.Equal(pose.Angles, description.Angles),
                        $"entity {number} ({mode}): the unlinked pose is the pass's pose");
                }

                if (withOwner)
                {
                    // ---- the owner poses its types on demand; every other type never reaches it ----
                    asked.Clear();
                    for (int i = 0; i < Types.Length; ++i) ownerPoses[100 + i] = new(new(i, 7, 9), new(0, 90, 0));
                    for (int i = 0; i < Types.Length; ++i)
                    {
                        bool owned = Types[i] is >= 1 and <= 4;
                        Vector3 expected = owned ? new(i, 7, 9) : At(i, 150);
                        rig.Check(Safe(() => world.CentPose(100 + i)).Origin == expected,
                            $"type {Types[i]:x}: {(owned ? "the owner's evaluation" : "no owner, the interpolation")} ({mode})");
                        rig.CheckEqual(world.AudioContext.SoundPose(100 + i), expected, $"type {Types[i]:x}: the sound pose is the resolver's ({mode})");
                    }
                    rig.Check(asked.All(entity => Types[entity % 100] is >= 1 and <= 4) && asked.Count != 0,
                        "an owner is asked for the entities of its types only");
                    children = Capture();
                    for (int i = 0; i < Types.Length; ++i)
                    {
                        if (Types[i] is not (>= 1 and <= 4)) continue;
                        // The parent faces yaw 90: the local +X offset lies along world +Y.
                        rig.Check(children.TryGetValue(200 + i, out var child) && Vector3.Distance(child.Origin, new(i, 17, 9)) < .001f &&
                            MathF.Abs(child.Angles.Y - 90) < .001f, $"a general entity linked to type {Types[i]:x} takes its owner's pose ({mode})");
                    }
                    ownerPoses.Clear();
                    rig.Check(Safe(() => world.CentPose(101)).Origin == At(1, 150), "an owner that cannot pose the entity leaves the interpolation");
                }

                // ---- the entities leave: the centity keeps its last pose, the children lose their parent ----
                var last = Types.Select((_, i) => world.CentPose(100 + i)).ToArray();
                Admit(250, States(250, hidden, entity => entity is >= 200 and < 300));
                cg.time = 250;
                for (int i = 0; i < Types.Length; ++i)
                {
                    rig.Check(Safe(() => world.CentPose(100 + i)) == last[i], $"type {Types[i]:x} that left keeps its centity pose ({mode})");
                    rig.CheckEqual(world.AudioContext.SoundPose(100 + i), last[i].Origin, $"a sound on type {Types[i]:x} that left plays at that pose ({mode})");
                }
                children = Capture();
                rig.Check(Types.Select((_, i) => i).All(i => children.ContainsKey(200 + i)),
                    $"a general entity whose parent left is still posed, unlinked ({mode})");
            }

            // ---- a link cycle ends in the interpolation instead of recursing ----
            world.ClearSnapshot();
            Admit(300, (400, 0xe, 401, 0u, local), (401, 0xe, 400, 0u, local));
            cg.time = 300;
            rig.Check(Safe(() => world.CentPose(400)).Origin.Length() < 100f, "two vehicles linked to each other resolve");

            // ---- CScr_SetOrigin on a packet entity: cent->pose takes the value, the next frame lerps to the new nextState ----
            world.ClearSnapshot();
            Admit(400, (500, 0xe, -1, 0u, new Vector3(0, 0, 0)));
            Admit(500, (500, 0xe, -1, 0u, new Vector3(100, 0, 0)));
            cg.time = 450;
            rig.Check(world.CentPose(500).Origin == new Vector3(50, 0, 0), "before the script write the entity is interpolated");
            byte[] written = world.RequireEntity(500).Image;
            BitConverter.TryWriteBytes(written.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase), 300f);
            poses.ScriptWrote(500, written, new Vector3(300, 0, 0), null);
            rig.Check(world.CentPose(500).Origin == new Vector3(300, 0, 0), "the origin a script set is the centity pose at once");
            cg.time = 475;
            rig.Check(world.CentPose(500).Origin == new Vector3(225, 0, 0), "the next frame lerps prevState to the written nextState");

            // ---- the local player outside the snapshot: cg.predictedPlayerEntity ----
            byte[] ps = new byte[GL.playerState_s.Size];
            BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(GL.playerState_s.clientNum), 5);
            typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!.Invoke(rig.Game, null);
            BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.weapon), rig.Game.G_GetWeaponForFullName("mp7_mp"));
            BitConverter.TryWriteBytes(ps.AsSpan(GL.playerState_s.origin), 321f);
            world.AdmitPrediction(ps);
            rig.Check(Safe(() => world.CentPose(5)).Origin.X == 321f, "the local player has the predicted entity's pose");
            rig.CheckEqual(world.AudioContext.SoundPose(5).X, 321f, "a sound on the local player plays at the predicted entity");
        }
        finally
        {
            for (int type = 1; type <= 4; ++type) poses.UnregisterOwner(type, owner);
            rig.ClientEngine.cgArray = oldCg;
        }

        (Vector3 Origin, Vector3 Angles) Safe(Func<(Vector3, Vector3)> read)
        {
            try { return read(); }
            catch (Exception exception) { rig.Check(false, $"a pose reader failed: {exception.Message}"); return (new(float.NaN), default); }
        }

        Dictionary<int, T6ClientModelScene.Description> Capture()
        {
            var result = new Dictionary<int, T6ClientModelScene.Description>();
            try { world.CaptureOwnedReceivedModels(description => result[description.Entity] = description, _ => default); }
            catch (Exception exception) { rig.Check(false, $"the received model pass failed: {exception.Message}"); }
            return result;
        }

        void Admit(int serverTime, params (int Slot, int Type, int Parent, uint Flags, Vector3 Origin)[] states)
        {
            using var data = new MemoryStream();
            using (var writer = new BinaryWriter(data, Encoding.UTF8, true))
            {
                writer.Write(1); writer.Write(states.Length);
                foreach (var state in states)
                {
                    byte[] image = new byte[GL.entityState_s.Size];
                    BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), state.Slot);
                    BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), (ushort)state.Type);
                    BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags), state.Flags);
                    BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(GL.entityState_s.clientLinkInfo), (ushort)(state.Parent + 1));
                    // A linked entity's trajectory deltas are its local offset (CG_LinkTransformForEntity).
                    int at = GL.entityState_s.lerp + GL.LerpEntityState.pos +
                        (state.Parent >= 0 ? GL.trajectory_t.trDelta : GL.trajectory_t.trBase);
                    BitConverter.TryWriteBytes(image.AsSpan(at), state.Origin.X);
                    BitConverter.TryWriteBytes(image.AsSpan(at + 4), state.Origin.Y);
                    BitConverter.TryWriteBytes(image.AsSpan(at + 8), state.Origin.Z);
                    writer.Write(state.Slot); writer.Write(1); writer.Write(image.Length); writer.Write(image);
                }
            }
            world.AdmitSnapshot(new() { ServerTime = serverTime, PlayerState = new byte[GL.playerState_s.Size],
                MatchState = new byte[GL.MatchState.Size], ClientStates = [],
                Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = data.ToArray() } }, _ => null);
        }
    }
}
