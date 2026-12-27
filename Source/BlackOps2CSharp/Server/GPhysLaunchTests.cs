using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // physicslaunch (00402870) through the VM, ScriptMover_SetupPhysicsLaunch (006735e0), and the trType 0xa arm of G_MoverTeam
    // (004925c0 -> 004be6c0 -> 00838570 -> 005cfbd0) through the body's creation, pose and destruction, over the level's actual
    // XModels (the creation chain itself is bit-checked by phys-body-oracle).
    [HudSuite("server-physicslaunch")]
    static void CheckPhysicsLaunch(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        XMemory z = g.Database.Memory;
        var models = g.Database.AssetsOfType(XAssetType.XModel).Where(a => !g.Database.IsDefault(XAssetType.XModel, a.Name)).ToArray();
        var withPreset = models.FirstOrDefault(a => z.U32(a.Header + (uint)L.XModel.physPreset) != 0);
        var withoutPreset = models.FirstOrDefault(a => z.U32(a.Header + (uint)L.XModel.physPreset) == 0);
        if (withPreset == null || withoutPreset == null)
            throw new InvalidOperationException("server-physicslaunch needs a level with XModels with and without a PhysPreset");
        g.level_time = 5000;

        // The prologue: a non-entity, a class outside the four mover classes.
        uint ent = g.G_Spawn();
        int number = g.mem.I32(ent + GE.s_number);
        var self = new T6HudRig.EntityArg(number);
        rig.CheckResult(rig.CallMethod(0x00402870, new T6HudRig.EntityArg(number, 1)), "error:not an entity",
            "physicslaunch rejects a non-entity receiver");
        rig.CheckResult(rig.CallMethod(0x00402870, self),
            $"error:entity {number} is not a script_brushmodel, script_model, script_origin, or light", "physicslaunch rejects a non-mover class");

        // A script_model without a server DObj: the script error, nothing launched.
        g.mem.U16(ent + GE.classname) = g.scr_const["script_model"];
        g.mem.I16(ent + GE.s_eType) = 6;
        g.mem.U8(ent + GE.handler) = 8;
        rig.CheckResult(rig.CallMethod(0x00402870, self), "error:Can't put an entity with out a model into physics",
            "physicslaunch without a model is the script error");
        rig.CheckEqual(g.mem.U8(ent + EntityPos), (byte)0, "no launch without a model");

        // With the model: both trajectories become 0xa from the current pose; force / contact land in the deltas.
        int was = g.level_initializing;
        g.level_initializing = 1;
        g.G_SetModel(ent, withPreset.Name);
        g.level_initializing = was;
        g.G_DObjUpdate(ent);
        g.G_SetOrigin(ent, [100.75f, -200.5f, 300.25f]);
        g.G_SetAngle(ent, [10f, 20f, 30f]);
        rig.CheckResult(rig.CallMethod(0x00402870, self, new T6HudRig.VectorArg(1, 2, 3), new T6HudRig.VectorArg(-4, 5, -6)), "none",
            "physicslaunch(contact, force) runs through the VM");
        uint pos = ent + EntityPos, apos = ent + EntityApos;
        rig.Check(g.mem.U8(pos) == TrPhysics && g.mem.U8(apos) == TrPhysics, "both trajectories become TR_PHYSICS (0xa)");
        rig.CheckEqual(g.mem.I32(pos + TrajectoryTime), 5000, "trTime is level.time");
        rig.CheckEqual(g.mem.I32(pos + TrajectoryDuration), 0, "a first launch counts 0");
        rig.Check(g.ReadVec(pos + TrajectoryBase).SequenceEqual([100.75f, -200.5f, 300.25f]), "pos.trBase is the current origin");
        rig.Check(g.ReadVec(apos + TrajectoryBase).SequenceEqual([10f, 20f, 30f]), "apos.trBase is the current angles");
        rig.Check(g.ReadVec(pos + TrajectoryDelta).SequenceEqual([-4f, 5f, -6f]), "pos.trDelta is the initial force (parameter 1)");
        rig.Check(g.ReadVec(apos + TrajectoryDelta).SequenceEqual([1f, 2f, 3f]), "apos.trDelta is the contact point (parameter 0)");
        rig.CheckResult(rig.CallMethod(0x00402870, self), "none", "physicslaunch without parameters");
        rig.CheckEqual(g.mem.I32(pos + TrajectoryDuration), 1, "a launch of a body already under physics counts one more");
        rig.Check(g.ReadVec(pos + TrajectoryDelta).All(v => v == 0f) && g.ReadVec(apos + TrajectoryDelta).All(v => v == 0f),
            "no parameters: zero force and contact");

        // The next frame's G_MoverTeam runs the physics arm: GlassSv_PredictTouch (no body yet, no vehicle, no actor: nothing to
        // predict), then G_CalcEntityPhysicsPositions creates the body (G_CreatePhysicsObject: shapes, Phys_ObjCreateAxis) and
        // reads its pose back; nothing steps the world yet (PHYS-STEP), so the pose is the creation pose.
        T6PhysWorld world = g.PhysWorld;
        int objects = world.ObjectCount;
        g.G_MoverTeam(ent, null);
        int id = g.mem.I32(ent + GL.gentity_t.physObjId);
        rig.Check(id != 0 && id != PhysObjFailed && world.ObjectCount == objects + 1, $"G_MoverTeam's trType 0xa arm creates the body (physObjId {id:x8})");
        uint body = world.U32((uint)id + T6PhysWorld.UdBody);
        rig.Check(body != 0 && world.U32(body + T6PhysWorld.RbUserData) == (uint)id, "the user data's rigid body points back at it");
        rig.CheckEqual(world.U32((uint)id + T6PhysWorld.UdId), (uint)number, "the body's id is the entity number");
        rig.CheckEqual(world.U32((uint)id + T6PhysWorld.UdOwnerType), (uint)T6PhysWorld.PhysOwnerEntity, "PHYS_OWNER_ENTITY");
        rig.Check(world.U32((uint)id + T6PhysWorld.UdGeomList) != 0 && world.U32((uint)id + T6PhysWorld.UdBroadPhase) != 0,
            "the body keeps its shapes and a broad phase info");
        rig.CheckEqual(world.U32((uint)id + T6PhysWorld.UdAppliedLaunch) & 0xffff, 0u, "a new body's applied-launch count is 0 (004be6e2)");
        rig.CheckEqual(g.mem.I32(pos + TrajectoryDuration), 0, "a new body clears pos.trDuration (004be6e9)");
        rig.Check(g.ReadVec(ent + GE.r_currentOrigin).SequenceEqual([100.75f, -200.5f, 300.25f]), "r.currentOrigin is the body's (creation) position");
        rig.Check(g.ReadVec(pos + TrajectoryBase).SequenceEqual([100f, -200f, 300f]), "pos.trBase is the position truncated to whole units");
        float[] angles = g.ReadVec(ent + GE.r_currentAngles);
        rig.Check(MathF.Abs(angles[0] - 10f) < 1e-3f && MathF.Abs(angles[1] - 20f) < 1e-3f && MathF.Abs(angles[2] - 30f) < 1e-3f,
            $"r.currentAngles come back through the quaternion ({angles[0]}, {angles[1]}, {angles[2]})");
        float[] aposBase = g.ReadVec(apos + TrajectoryBase);
        rig.Check(aposBase.Zip(angles).All(p => MathF.Abs(p.First - p.Second) < 1e-3f) && !aposBase.SequenceEqual(angles),
            "apos.trBase = the body's angles (r.currentAngles before SV_LinkEntity snaps them to whole degrees, 004090a0)");
        rig.Check(g.mem.U8(pos) == TrPhysics && g.mem.U8(apos) == TrPhysics, "an awake body stays under physics");
        g.G_CalcEntityPhysicsPositions(ent);
        rig.CheckEqual(g.mem.I32(ent + GL.gentity_t.physObjId), id, "the next frame keeps the body");

        // An asleep body (here: below z -10000, 00513ff0) is destroyed: both types stop at the current pose, groundEntityNum 0x3fe.
        world.W32(body + 0x68, BitConverter.SingleToUInt32Bits(-20000f));
        g.G_CalcEntityPhysicsPositions(ent);
        rig.Check(g.mem.I32(ent + GL.gentity_t.physObjId) == 0 && world.ObjectCount == objects, "an asleep body is destroyed (Phys_ObjDestroy 00543820)");
        rig.Check(g.mem.U8(pos) == 0 && g.mem.U8(apos) == 0 && g.mem.U16(ent + GE.s_groundEntityNum) == 0x3fe,
            "a stopped body: both trajectories stationary, groundEntityNum 0x3fe");
        g.ScriptMover_SetupPhysicsLaunch(pos, apos, [0f, 0f, 0f], [0f, 0f, 0f]);
        g.G_CalcEntityPhysicsPositions(ent);
        id = g.mem.I32(ent + GL.gentity_t.physObjId);
        rig.Check(id != 0 && id != PhysObjFailed, "a new launch creates a new body");
        g.G_FreeEntityPhysics(ent);
        rig.Check(g.mem.I32(ent + GL.gentity_t.physObjId) == 0 && world.ObjectCount == objects, "G_FreeEntity's physics arm destroys the body (0069a756)");

        // The creation inputs of the model with a PhysPreset: the zone preset as is, the pose, no velocity (not a missile).
        var inputs = g.G_PhysicsObjectInputs(ent)!;
        uint zonePreset = z.U32(withPreset.Header + (uint)L.XModel.physPreset);
        rig.CheckEqual(inputs.ZonePreset, zonePreset, "a model's own PhysPreset (XModel +0xd8) is used as is");
        rig.Check(inputs.Preset.ToDwords().SequenceEqual(PhysPreset.Read(z, zonePreset).ToDwords()), "the zone preset's fields");
        rig.Check(inputs.Origin.SequenceEqual(g.ReadVec(pos + TrajectoryBase)) && inputs.Velocity.All(v => v == 0f),
            "the body starts at pos.trBase without velocity");
        Span<float> quat = stackalloc float[4];
        T6PhysMath.AnglesToQuat(g.ReadVec(apos + TrajectoryBase), quat);
        rig.Check(inputs.Quat.AsSpan().SequenceEqual(quat), "the body's quaternion is AnglesToQuat(apos.trBase)");

        // A model without a PhysPreset: Phys_CalcPreset over collSurfs[0]'s surface type, then the body (00838747).
        g.level_initializing = 1;
        g.G_SetModel(ent, withoutPreset.Name);
        g.level_initializing = was;
        g.G_DObjUpdate(ent);
        g.G_CalcEntityPhysicsPositions(ent);
        id = g.mem.I32(ent + GL.gentity_t.physObjId);
        rig.Check(id != 0 && id != PhysObjFailed, "a model without a PhysPreset computes one and gets a body");
        g.G_FreeEntityPhysics(ent);
        inputs = g.G_PhysicsObjectInputs(ent)!;
        uint collSurfs = z.U32(withoutPreset.Header + (uint)L.XModel.collSurfs);
        int surfaceType = ((collSurfs != 0 ? z.I32(collSurfs + (uint)L.XModelCollSurf_s.surfFlags) : 0xd00000) >> 20) & 0x3f;
        rig.CheckEqual(inputs.ZonePreset, 0u, "the computed preset is the stack one");
        rig.Check(inputs.Preset.Flags == 2 && inputs.Preset.BulletForceScale == 1f && inputs.Preset.Bounce == 0.25f
            && inputs.Preset.Friction == 1f && inputs.Preset.CanFloat == (T6PhysPreset.Phys_SurfaceCanFloat(surfaceType) ? 1 : 0)
            && inputs.Preset.Mass >= 0.001f && inputs.Preset.Mass <= 1f, $"Phys_CalcPreset over surface type {surfaceType}");

        // A missile (eType 4) starts with pos.trDelta as its velocity.
        short eType = g.mem.I16(ent + GE.s_eType);
        g.mem.I16(ent + GE.s_eType) = 4;
        g.mem.F32(pos + TrajectoryDelta) = 7.5f;
        rig.CheckEqual(g.G_PhysicsObjectInputs(ent)!.Velocity[0], 7.5f, "a missile's body starts with pos.trDelta");
        g.mem.I16(ent + GE.s_eType) = eType;

        // A script_brushmodel: CM_ModelBounds / CM_ModelSurfaceFlags of its clip model into Phys_CalcPreset, then the body.
        uint clipMap = g.LevelClipMapHeader();
        uint numSubModels = z.U32(clipMap + (uint)L.clipMap_t.numSubModels);
        int brushModel = -1;
        for (uint h = 1; h < numSubModels && h < 0x8000 && brushModel < 0; ++h)
            if (T6PhysPreset.CM_ModelSurfaceFlags(z, clipMap, h) != 0)
                brushModel = (int)h;
        if (brushModel > 0)
        {
            uint brush = g.G_Spawn();
            g.mem.U16(brush + GE.classname) = g.scr_const["script_brushmodel"];
            g.mem.I16(brush + GE.s_eType) = 6;
            g.mem.U8(brush + GE.handler) = 8;
            g.mem.I16(brush + GL.entityState_s.index) = (short)brushModel;
            g.G_SetOrigin(brush, [8f, 16f, 32f]);
            g.ScriptMover_SetupPhysicsLaunch(brush + EntityPos, brush + EntityApos, [0f, 0f, 0f], [0f, 0f, 0f]);
            g.G_CalcEntityPhysicsPositions(brush);
            int brushId = g.mem.I32(brush + GL.gentity_t.physObjId);
            rig.Check(brushId != 0 && brushId != PhysObjFailed, $"a script_brushmodel (*{brushModel}) computes its preset and gets a body");
            inputs = g.G_PhysicsObjectInputs(brush)!;
            uint cmodel = z.U32(clipMap + (uint)L.clipMap_t.cmodels) + (uint)brushModel * (uint)L.cmodel_t.Size;
            float[] dims = new float[3];
            for (uint i = 0; i < 3; ++i)
                dims[i] = z.F32(cmodel + (uint)L.cmodel_t.maxs + i * 4) - z.F32(cmodel + (uint)L.cmodel_t.mins + i * 4);
            var expected = new PhysPreset();
            T6PhysPreset.Phys_CalcPreset(ref expected, dims, (T6PhysPreset.CM_ModelSurfaceFlags(z, clipMap, (uint)brushModel) >> 20) & 0x3f);
            rig.Check(inputs.ZonePreset == 0 && inputs.Preset.ToDwords().SequenceEqual(expected.ToDwords()),
                "the brush model's preset is Phys_CalcPreset over its clip model's dims and first brush's surface type");
            g.G_FreeEntity(brush);
            rig.CheckEqual(world.ObjectCount, objects, "G_FreeEntity of the brush model destroys its body");
        }
        else
            rig.Check(true, "the level has no brush submodel with brushes (script_brushmodel case not exercised)");

        // A launched entity that lost its model: creation fails (-1), both types stop and the base is not truncated.
        uint bare = g.G_Spawn();
        g.mem.U16(bare + GE.classname) = g.scr_const["script_origin"];
        g.mem.I16(bare + GE.s_eType) = 6;
        g.mem.U8(bare + GE.handler) = 8;
        g.G_SetOrigin(bare, [1.5f, 2.5f, 3.5f]);
        g.ScriptMover_SetupPhysicsLaunch(bare + EntityPos, bare + EntityApos, [0f, 0f, 0f], [0f, 0f, 0f]);
        g.G_CalcEntityPhysicsPositions(bare);
        rig.CheckEqual(g.mem.I32(bare + GL.gentity_t.physObjId), PhysObjFailed, "no server DObj: physObjId -1");
        rig.Check(g.mem.U8(bare + EntityPos) == 0 && g.mem.U8(bare + EntityApos) == 0, "a failed body stops both trajectories");
        rig.Check(g.ReadVec(bare + EntityPos + TrajectoryBase).SequenceEqual([1.5f, 2.5f, 3.5f]), "the failed path keeps the untruncated base");

        g.G_FreeEntity(bare);
        g.G_FreeEntity(ent);
        rig.CheckEqual(world.ObjectCount, objects, "no body left in the world");
    }
}
