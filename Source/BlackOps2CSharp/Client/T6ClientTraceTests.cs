using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientTraceTests
{
    // CG_TracePoint and the client trace builtins (T6ClientTrace.cs): the world and static-model passes against the
    // server's G_LocationalTrace over the same level, the entity pass over admitted client entities.
    [HudSuite("client-trace-builtins")]
    static void Traces(T6HudRig rig)
    {
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {}, () => new(0, 10, false, false), () => 0);
        var instance = rig.Game.clientInst;
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        GscVm.Scr_InitSystem(instance);
        if (instance.canonicalStrings!.gCanonicalStringTableCount == 0) GscObjCompiler.Scr_ResetObjCompile(rig.Inst);
        GscObjCompiler.Scr_ResetObjCompile(instance);
        instance.gScrVmPub.debugCode = true;
        instance.gScrClassMap[0].id = GscVariable.Scr_AllocArray(instance);
        instance.gScrClassMap[0].entArrayId = GscVariable.Scr_AllocArray(instance);
        world.RegisterFields(runtime);
        world.ClientFields.FinalizeRegistration();
        var oldCg = rig.ClientEngine.cgArray;
        var cg = new LuiCodCgame { clientNum = 5, time = 100 };
        rig.ClientEngine.cgArray = cg;
        int bottomOfCall = -1;
        var dobjs = new HashSet<int>();
        world.DObjs.BindExistence(owner => dobjs.Contains(owner.Entity));
        try
        {
            // ---- the level: the client trace is the server's world + static-model trace wherever no server entity is hit ----
            var (mapMins, mapMaxs) = rig.Game.CM_ModelBounds(0);
            int compared = 0, hits = 0;
            for (int ix = 1; ix < 8; ++ix)
                for (int iy = 1; iy < 8; ++iy)
                {
                    float x = mapMins.X + (mapMaxs.X - mapMins.X) * ix / 8f, y = mapMins.Y + (mapMaxs.Y - mapMins.Y) * iy / 8f;
                    Vector3 start = new(x, y, mapMaxs.Z + 64f), end = new(x + 37f, y - 21f, mapMins.Z - 64f);
                    foreach (uint mask in new[] { 0x806833u, 0x280e833u })
                    {
                        T6Trace server = rig.Game.G_LocationalTrace(start, end, 0x3ff, mask);
                        if (server.HitType == T6TraceHitType.Entity && server.HitId != T6CmTrace.WorldEntityNum) continue;
                        T6Trace client = world.CG_TracePoint(start, end, 0x3ff, mask, true, true, false);
                        ++compared;
                        if (client.Fraction < 1f) ++hits;
                        rig.Check(BitConverter.SingleToUInt32Bits(client.Fraction) == BitConverter.SingleToUInt32Bits(server.Fraction) &&
                            client.Normal == server.Normal && client.Sflags == server.Sflags && client.HitType == server.HitType &&
                            client.HitId == server.HitId, $"CG_TracePoint equals the server's locational trace of the level at ({x}, {y}) mask {mask:x}");
                    }
                }
            rig.Check(compared >= 40 && hits >= 20, $"the level comparison covered real hits ({compared} rays, {hits} hits)");

            // ---- the builtins' result arrays over the level ----
            Vector3 top = new((mapMins.X + mapMaxs.X) * 0.5f, (mapMins.Y + mapMaxs.Y) * 0.5f, mapMaxs.Z + 64f);
            Vector3 bottom = new(top.X, top.Y, mapMins.Z - 64f);
            T6Trace down = world.CG_TracePoint(top, bottom, 0x3ff, 0x806833, true, true, false);
            var result = Fn(0x007ca650, V(top), V(bottom), 0, 0);
            rig.CheckEqual(Float(Key(result, "fraction")), down.Fraction, "bullettrace reports the trace fraction");
            Vector3 expected = new((bottom.X - top.X) * down.Fraction + top.X, (bottom.Y - top.Y) * down.Fraction + top.Y,
                (bottom.Z - top.Z) * down.Fraction + top.Z);
            rig.CheckEqual(Vec(Key(result, "position")), expected, "bullettrace position is start + delta * fraction");
            rig.CheckEqual(Key(result, "entity").type, VarType.VAR_UNDEFINED, "a hit on the level reports no entity");
            if (down.Fraction < 1f)
            {
                rig.CheckEqual(Vec(Key(result, "normal")), down.Normal, "bullettrace normal is the hit normal");
                int type = T6SurfaceTypes.SurfaceType(down.Sflags);
                rig.CheckEqual(Text(Key(result, "surfacetype")), (uint)(type - 1) < 0x1f ? T6SurfaceTypes.InfoParms[type - 1].Name : "default",
                    "bullettrace surfacetype is the surface type's name");
            }
            // A trace in open air above the level: fraction 1, the direction as the normal, "none".
            Vector3 airA = new(top.X - 100f, top.Y, mapMaxs.Z + 3000f), airB = new(top.X + 100f, top.Y, mapMaxs.Z + 3000f);
            result = Fn(0x007ca650, V(airA), V(airB), 0, 0);
            rig.CheckEqual(Float(Key(result, "fraction")), 1f, "a trace through open air reaches its end");
            rig.CheckEqual(Vec(Key(result, "normal")), new Vector3(1f, 0f, 0f), "a complete trace reports its direction as the normal");
            rig.CheckEqual(Text(Key(result, "surfacetype")), "none", "a complete trace reports the surface type none");
            result = Fn(0x007c1260, V(airA), V(airB));
            rig.CheckEqual(Float(Key(result, "fraction")), 1f, "tracepoint through open air");
            rig.CheckEqual(Vec(Key(result, "position")), airB, "a complete tracepoint reports the end");
            rig.CheckEqual(Text(Key(result, "surfacetype")), "none", "a complete tracepoint reports none");
            result = Fn(0x007c1260, V(top), V(bottom));
            T6Trace point = T6CmTrace.ToPmoveTrace(T6CmTrace.Clip(rig.Game.LevelCollision.Geometry, top, bottom, Vector3.Zero, Vector3.Zero, 0x280e833));
            rig.CheckEqual(Float(Key(result, "fraction")), point.Fraction, "tracepoint reports CM_TracePointDown's fraction");
            if (point.Fraction < 1f)
            {
                bool typed = (point.Sflags & 0x3f00000) != 0;
                Vector3 at = typed ? new((bottom.X - top.X) * point.Fraction + top.X, (bottom.Y - top.Y) * point.Fraction + top.Y,
                    (bottom.Z - top.Z) * point.Fraction + top.Z) : top;
                rig.CheckEqual(Vec(Key(result, "position")), at, "tracepoint position is the hit point of a typed surface, else the start");
                rig.CheckEqual(Vec(Key(result, "normal")), point.Normal, "tracepoint normal is the hit normal");
            }

            // ---- the entity pass, in open air ----
            // 40: a general entity, box solid (-16 -16 1)..(16 16 31), no DObj. 41: a player. 42: a missile with a DObj.
            Vector3 box = new(top.X, top.Y, mapMaxs.Z + 3000f - 16f);
            uint solid = 17u | 1u << 8 | 0x40u << 16;
            Admit(100, (40, 0, solid, box), (41, 1, 0u, box + new Vector3(0, 400, 0)), (42, 4, 0u, box + new Vector3(0, 800, 0)));
            Admit(150, (40, 0, solid, box), (41, 1, 0u, box + new Vector3(0, 400, 0)), (42, 4, 0u, box + new Vector3(0, 800, 0)));
            cg.time = 150;
            result = Fn(0x007ca650, V(airA), V(airB), 0, 0);
            float fraction = Float(Key(result, "fraction"));
            rig.Check(fraction > 0.40f && fraction < 0.45f, $"the segment stops at the box entity's temp box model (fraction {fraction})");
            rig.CheckEqual(EntityNumber(Key(result, "entity")), 40, "bullettrace reports the client entity it hit");
            rig.CheckEqual(Text(Key(result, "surfacetype")), "default", "a temp box has no surface type");
            result = Fn(0x007ca650, V(airA), V(airB), 0, new Ent(40));
            rig.CheckEqual(Float(Key(result, "fraction")), 1f, "the ignore entity is not traced");
            result = Fn(0x007ca650, V(airA + new Vector3(0, 0, 200)), V(airB + new Vector3(0, 0, 200)), 0, 0);
            rig.CheckEqual(Float(Key(result, "fraction")), 1f, "a segment outside the entity's link bounds passes");
            // Characters: contents 0x8000, outside the mask without hitCharacters.
            dobjs.Add(41);
            world.CompletedEntityPoses.Publish(41, 1, 1, box + new Vector3(0, 400, 0), Vector3.Zero, 150);
            Vector3 pA = airA + new Vector3(0, 400, 0), pB = airB + new Vector3(0, 400, 0);
            result = Fn(0x007ca650, V(pA), V(pB), 0, 0);
            rig.CheckEqual(Float(Key(result, "fraction")), 1f, "a character is not traced without hitCharacters (contents 0x8000 outside the mask)");
            rig.Check(Traps(() => Fn(0x007ca650, V(pA), V(pB), 1, 0), 0x00499ce0), "a segment into a character's hit box needs the client DObj pose owner");
            {
                // DObjTraceline over a bound character DObj: a model with a hit box, its base pose at the entity's origin.
                var hitMemory = rig.Game.Database.Memory;
                var sampler = new T6PlayerPoseSampler(rig.Game.Database, rig.Game.WeaponRegistry);
                Vector3 bodyAt = box + new Vector3(0, 400, 0);
                uint body = 0; int hitBone = -1;
                foreach (var asset in rig.Game.Database.AssetsOfType(T6.Content.Loader.XAssetType.XModel))
                {
                    var skeleton = sampler.Model(asset.Header);
                    hitBone = skeleton.Bones.FindIndex(bone => bone.HitRadiusSquared >= 4f && bone.PartClassification is > 0 and < 19);
                    if (hitBone >= 0) { body = asset.Header; break; }
                }
                rig.Check(body != 0, "fixture: a model with a hit box");
                int boneCount = hitMemory.U8(body + (uint)T6.Content.Loader.L.XModel.numBones);
                var posed = new T6DObjAnimMat[boneCount];
                for (int b = 0; b < boneCount; ++b)
                {
                    var baseMat = T6DObjGeomTrace.BaseMat(hitMemory, body, b);
                    posed[b] = new(baseMat.Rotation, baseMat.Translation + bodyAt, baseMat.TransWeight);
                }
                world.DObjs.BindCharacters(owner => owner.Entity == 41 ? new([body], [0xff], 0, posed) : null);
                uint info = hitMemory.U32(body + (uint)T6.Content.Loader.L.XModel.field17_0xa4) + (uint)hitBone * 0x2c;
                Vector3 centre = T6DObjTraceline.MatrixTransformVectorQuatTrans(new(hitMemory.F32(info + 0x18), hitMemory.F32(info + 0x1c),
                    hitMemory.F32(info + 0x20)), posed[hitBone]);
                T6Trace hitBox = world.CG_TracePoint(centre + new Vector3(0, 0, 200), centre - new Vector3(0, 0, 200), 0x3ff, 0x8000, true, false, false);
                rig.Check(hitBox.HitType == T6TraceHitType.Entity && hitBox.HitId == 41 && hitBox.Fraction < 0.5f && hitBox.Cflags == 0x8000u,
                    $"DObjTraceline hits the character's hit box (fraction {hitBox.Fraction}, hit {hitBox.HitType}:{hitBox.HitId})");
                world.DObjs.BindCharacters(_ => null);
                rig.Check(Traps(() => world.CG_TracePoint(centre + new Vector3(0, 0, 200), centre - new Vector3(0, 0, 200), 0x3ff, 0x8000, true, false, false), 0x00499ce0),
                    "a character DObj without a posed skeleton is an inconsistent pose owner: a trap");
            }
            result = Fn(0x007ca650, V(pA + new Vector3(0, 0, 300)), V(pB + new Vector3(0, 0, 300)), 1, 0);
            rig.CheckEqual(Float(Key(result, "fraction")), 1f, "a segment outside the character's locational box passes");
            result = Fn(0x007ca650, V(pA), V(pB), 1, new Ent(41));
            rig.CheckEqual(Float(Key(result, "fraction")), 1f, "an ignored character is not traced");
            // Any other entity with a DObj needs the DObj's models.
            // Any other entity with a DObj: DObjGetContents (006ab680) of its models against the mask first. A DObj
            // outside the mask is passed; one inside it needs the model collision trace.
            dobjs.Add(42);
            var memory = rig.Game.Database.Memory;
            uint Contents(uint model)
            {
                uint contents = memory.U32(model + (uint)T6.Content.Loader.L.XModel.contents);
                uint collmaps = memory.U32(model + (uint)T6.Content.Loader.L.XModel.collmaps);
                for (uint n = 0, count = memory.U8(model + (uint)T6.Content.Loader.L.XModel.numCollmaps); n < count; ++n)
                    if (memory.U32(collmaps + n * 4) is var list and not 0) contents |= memory.U32(list + (uint)T6.Content.Loader.L.PhysGeomList.contents);
                return contents;
            }
            uint[] xmodels = rig.Game.Database.AssetsOfType(T6.Content.Loader.XAssetType.XModel).Select(asset => asset.Header).ToArray();
            uint open = xmodels.FirstOrDefault(model => (Contents(model) & 0x806833) == 0);
            // A model whose first collision surface is in the bullet mask and sits on the root bone at its base pose (so
            // the surface box is in model space under the entity pose).
            uint SurfaceAt(uint model) => memory.U32(model + (uint)T6.Content.Loader.L.XModel.collSurfs);
            uint solidModel = xmodels.FirstOrDefault(model => (Contents(model) & 0x806833) != 0 &&
                memory.I16(model + (uint)T6.Content.Loader.L.XModel.collLod) >= 0 &&
                memory.I32(model + (uint)T6.Content.Loader.L.XModel.numCollSurfs) > 0 &&
                (memory.U32(SurfaceAt(model) + (uint)T6.Content.Loader.L.XModelCollSurf_s.contents) & 0x806833) != 0 &&
                memory.I32(SurfaceAt(model) + (uint)T6.Content.Loader.L.XModelCollSurf_s.boneIdx) == 0 &&
                memory.I32(SurfaceAt(model) + (uint)T6.Content.Loader.L.XModelCollSurf_s.numCollTris) >= 4);
            rig.Check(open != 0 && solidModel != 0, "fixtures: a model outside the bullet mask and one with collision surfaces inside it");
            uint traced = open;
            world.DObjs.BindModels(owner => owner.Entity == 42 ? [traced] : null);
            Vector3 missileAt = box + new Vector3(0, 800, 0);
            world.CompletedEntityPoses.Publish(42, 1, 4, missileAt, Vector3.Zero, 150);
            result = Fn(0x007ca650, V(airA), V(airB), 0, new Ent(40));
            rig.CheckEqual(Float(Key(result, "fraction")), 1f, "a DObj whose models are outside the trace mask is passed");
            traced = solidModel;
            result = Fn(0x007ca650, V(airA), V(airB), 0, new Ent(40));
            rig.CheckEqual(Float(Key(result, "fraction")), 1f, "a DObj in the trace mask whose link bounds the segment misses is passed");
            // Onto the middle of the surface's first triangle (s = t = 1/3 on its plane), against its normal: DObjGeomTraceline
            // over the client skeleton (the base origin controller's root at the entity pose) hits the model.
            uint triangle = memory.U32(SurfaceAt(solidModel) + (uint)T6.Content.Loader.L.XModelCollSurf_s.collTris);
            Vector4 Row(uint at) => new(memory.F32(at), memory.F32(at + 4), memory.F32(at + 8), memory.F32(at + 12));
            Vector4 plane = Row(triangle), sRow = Row(triangle + 16), tRow = Row(triangle + 32);
            Matrix4x4.Invert(new Matrix4x4(plane.X, plane.Y, plane.Z, 0, sRow.X, sRow.Y, sRow.Z, 0, tRow.X, tRow.Y, tRow.Z, 0, 0, 0, 0, 1),
                out var solve);
            Vector3 normal = new(plane.X, plane.Y, plane.Z);
            Vector3 onTriangle = Vector3.Transform(new Vector3(plane.W, sRow.W + 1f / 3f, tRow.W + 1f / 3f), Matrix4x4.Transpose(solve));
            Vector3 above = missileAt + onTriangle + normal * 300f, below = missileAt + onTriangle - normal * 300f;
            T6Trace modelHit = world.CG_TracePoint(above, below, 0x3ff, 0x806833, true, false, false);
            rig.Check(modelHit.HitType == T6TraceHitType.Entity && modelHit.HitId == 42 && modelHit.Fraction < 0.5f &&
                (modelHit.Cflags ?? 0) == Contents(solidModel),
                $"a segment through the model's collision hits the DObj (fraction {modelHit.Fraction}, hit {modelHit.HitType}:{modelHit.HitId})");
            rig.CheckEqual(modelHit.PartName, memory.U16(memory.U32(solidModel + (uint)T6.Content.Loader.L.XModel.field5_0x8)),
                "the hit reports the bone's name (localBoneNames[0])");
            T6Trace unlocational = world.CG_TracePoint(above, below, 0x3ff, 0x806833, false, false, false);
            rig.CheckEqual(unlocational.Fraction, 1f, "without locational the DObj is not traced (a missile has no solid)");
            Vector3 across = Vector3.Cross(normal, MathF.Abs(normal.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX);
            Vector3 aside = Vector3.Normalize(across) * (2f * memory.F32(solidModel + (uint)T6.Content.Loader.L.XModel.radius) + 64f);
            T6Trace beside = world.CG_TracePoint(above + aside, below + aside, 0x3ff, 0x806833, true, false, false);
            rig.CheckEqual(beside.HitId == 42 ? 0f : 1f, 1f, "a segment beside the model's collision does not hit it");
            dobjs.Remove(42);
            rig.Check(Traps(() => world.CG_TracePoint(airA, airB, 40, 0x806833, true, true, true), 0x007e56a6), "checkRopes traps on the rope and glass traces");

            // ---- every entity type without a DObj is clipped at its cgame pose (the pose resolver): a planted
            // missile, an item, a turret, a vehicle, a player... never a trap ----
            dobjs.Clear();
            foreach (int solidType in new[] { 0, 1, 2, 3, 4, 6, 0xb, 0xc, 0xd, 0xe, 0x10 })
            {
                Vector3 at = box + new Vector3(0, 2000, 0);
                Admit(200, (50, solidType, solid, at));
                Admit(250, (50, solidType, solid, at));
                cg.time = 250;
                Vector3 from = airA + new Vector3(0, 2000, 0), to = airB + new Vector3(0, 2000, 0);
                T6Trace hit = default;
                bool trapped = false;
                try { hit = world.CG_TracePoint(from, to, 0x3ff, 0xffffffff, false, false, false); }
                catch (GscTrapException) { trapped = true; Reset(); }
                rig.Check(!trapped && hit.Fraction > 0.40f && hit.Fraction < 0.45f && hit.HitId == 50,
                    $"a solid entity of type {solidType:x} without a DObj is clipped at its pose (fraction {hit.Fraction}, trapped {trapped})");
                // The same with the locational pass while it holds no DObj.
                trapped = false;
                try { hit = world.CG_TracePoint(from, to, 0x3ff, 0xffffffff, true, false, false); }
                catch (GscTrapException) { trapped = true; Reset(); }
                rig.Check(!trapped && hit.HitId == 50, $"type {solidType:x}: the locational pass without a DObj takes the same box");
            }
        }
        finally
        {
            Reset();
            world.DObjs.Unbind();
            rig.ClientEngine.cgArray = oldCg;
            world.ClearLevel();
            GscVm.Scr_ShutdownSystem(instance, true);
        }

        void Admit(int serverTime, params (int Slot, int Type, uint Solid, Vector3 Origin)[] states)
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
                    BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.solid), state.Solid);
                    int at = GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase;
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

        float[] V(Vector3 v) => [v.X, v.Y, v.Z];
        VariableValue Fn(uint address, params object[] arguments) => Call(address, arguments);

        bool Traps(Action call, uint address)
        {
            try { call(); }
            catch (GscTrapException trap) { Reset(); return trap.Address == address; }
            return false;
        }

        void Reset()
        {
            var vm = instance.gScrVmPub;
            if (vm.outparamcount != 0) GscVm.Scr_ClearOutParams(instance);
            while (bottomOfCall >= 0 && vm.top > bottomOfCall)
            {
                var value = instance.vmValues[vm.top--];
                GscVariable.RemoveRefToValue(instance, value.type, value.u);
            }
            vm.inparamcount = 0; instance.gScrVarPub.error_message = null;
        }

        VariableValue Call(uint address, object[] arguments)
        {
            Reset();
            var vm = instance.gScrVmPub;
            bottomOfCall = vm.top;
            for (int index = arguments.Length - 1; index >= 0; --index)
                switch (arguments[index])
                {
                    case float[] vector: GscVm.Scr_AddVector(instance, vector); break;
                    case Ent entity: GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, entity.Number, 0, 0)); break;
                    default: GscVm.Scr_AddInt(instance, (int)arguments[index]); break;
                }
            vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
            GscNatives.Function(address)(instance);
            return vm.inparamcount == 0 ? default : instance.vmValues[vm.top];
        }

        // The member of a result array under a script-string key.
        VariableValue Key(VariableValue array, string key)
        {
            rig.CheckEqual(array.type, VarType.VAR_POINTER, "the builtin returns an array");
            uint child = GscVariable.FindVariable(instance, array.u, instance.scr_const![key]);
            if (child == 0) return default;
            ref var value = ref instance.gScrVarGlob.childVariableValue[child];
            return new VariableValue { type = value.type, u = value.u };
        }
        float Float(VariableValue value)
        {
            rig.CheckEqual(value.type, VarType.VAR_FLOAT, "the member is a float");
            return BitConverter.UInt32BitsToSingle(value.u);
        }
        string Text(VariableValue value)
        {
            rig.CheckEqual(value.type, VarType.VAR_STRING, "the member is a string");
            return Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(value.u)).TrimEnd('\0');
        }
        Vector3 Vec(VariableValue value)
        {
            rig.CheckEqual(value.type, VarType.VAR_VECTOR, "the member is a vector");
            return new(GscVariable.VectorComponent(instance, value.u, 0), GscVariable.VectorComponent(instance, value.u, 1),
                GscVariable.VectorComponent(instance, value.u, 2));
        }
        int EntityNumber(VariableValue value)
        {
            rig.CheckEqual(value.type, VarType.VAR_POINTER, "the member is an entity");
            return instance.gScrVarGlob.objectVariableValue[value.u].u_f_next;
        }
    }

    sealed record Ent(int Number);
}
