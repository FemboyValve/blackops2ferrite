using System.Buffers.Binary;
using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal static partial class T6ClientScriptEntityTests
{
    // A rig world over the map's real client scripts (as csc-entity-lifecycle): the level is loaded and started, so
    // CG_SpawnEntitiesFromString has run, and snapshots can be admitted.
    internal sealed class Fixture : IDisposable
    {
        internal readonly T6HudRig Rig;
        internal readonly T6ClientScriptWorld World;
        internal readonly T6ClientScriptRuntime Runtime;
        internal readonly GscInstance Instance;
        readonly LuiCodCgame? oldCg;
        readonly int oldFlags;
        readonly uint weapon;
        internal int Time = 100;
        int bottom = -1;

        internal Fixture(T6HudRig rig)
        {
            Rig = rig; Instance = rig.Game.clientInst;
            World = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {}, () => new(0, 0, false, false), () => 0);
            oldCg = rig.ClientEngine.cgArray; oldFlags = rig.ClientEngine.clientUIActiveFlags;
            rig.ClientEngine.cgArray = new LuiCodCgame { clientNum = 0 };
            rig.ClientEngine.clientUIActiveFlags = 1;
            Runtime = new T6ClientScriptRuntime(Instance, rig.Game.ClientScriptEnvironment, World, _ => 0);
            World.DObjs.BindExistence(_ => false);
            if (Instance.canonicalStrings!.gCanonicalStringTableCount == 0) GscObjCompiler.Scr_ResetObjCompile(rig.Inst);
            Runtime.Load(rig.Game.Database.LevelZone!.Name, "tdm");
            Runtime.Start();
            typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!.Invoke(rig.Game, null);
            weapon = rig.Game.G_GetWeaponForFullName("mp7_mp");
            World.AdmitPrediction(PlayerState());
        }

        byte[] PlayerState()
        {
            byte[] ps = new byte[GL.playerState_s.Size];
            BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.otherFlags), 2);
            BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.weapon), weapon);
            return ps;
        }

        // An (empty) snapshot 50 ms after the last one: CG_TransitionSnapshot, then CG_SetNextSnap.
        internal void Admit()
        {
            using var data = new MemoryStream();
            using (var writer = new BinaryWriter(data, Encoding.UTF8, true)) { writer.Write(1); writer.Write(0); }
            World.AdmitSnapshot(new ServerSnapshot { ServerTime = Time, PlayerState = PlayerState(),
                MatchState = new byte[GL.MatchState.Size], ClientStates = [],
                Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = data.ToArray() } }, _ => null);
            Rig.ClientEngine.cgArray!.nextSnap ??= new();
            SetClientTime(Time);
            Time += 50;
        }

        internal void SetClientTime(int time) => Rig.ClientEngine.cgArray!.time = time;

        internal void Reset()
        {
            var vm = Instance.gScrVmPub;
            if (vm.outparamcount != 0) GscVm.Scr_ClearOutParams(Instance);
            while (bottom >= 0 && vm.top > bottom)
            {
                var value = Instance.vmValues[vm.top--];
                GscVariable.RemoveRefToValue(Instance, value.type, value.u);
            }
            vm.inparamcount = 0; Instance.gScrVarPub.error_message = null;
        }

        // Runs a builtin and returns its result (default when it returned none); references are released by the next call.
        internal VariableValue Call(uint address, scr_entref_t? reference, params object[] arguments)
        {
            Reset();
            var vm = Instance.gScrVmPub;
            bottom = vm.top;
            for (int index = arguments.Length - 1; index >= 0; --index)
                switch (arguments[index])
                {
                    case string text: GscVm.Scr_AddString(Instance, Encoding.Latin1.GetBytes(text + "\0")); break;
                    case float[] vector: GscVm.Scr_AddVector(Instance, vector); break;
                    case float number: GscVm.Scr_AddFloat(Instance, number); break;
                    case scr_entref_t entity: GscVm.Scr_AddObject(Instance, GscVariable.Scr_GetEntityId(Instance, entity.entnum, 0, 0)); break;
                    default: GscVm.Scr_AddInt(Instance, (int)arguments[index]); break;
                }
            vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
            if (reference is { } self) GscNatives.Method(address)(Instance, self);
            else GscNatives.Function(address)(Instance);
            return vm.inparamcount == 0 ? default : Instance.vmValues[vm.top];
        }

        internal VariableValue Fn(uint address, params object[] arguments) => Call(address, null, arguments);
        internal VariableValue On(uint address, int entity, params object[] arguments) =>
            Call(address, new scr_entref_t((ushort)entity, 0, 0), arguments);

        internal string? Error(Action call)
        {
            Instance.gScrVarPub.error_message = null;
            bool debug = Instance.gScrVmPub.debugCode;
            Instance.gScrVmPub.debugCode = true;
            try { call(); }
            catch (GscScriptErrorException) { string? text = Instance.gScrVarPub.error_message; Reset(); return text; }
            finally { Instance.gScrVmPub.debugCode = debug; }
            return null;
        }

        internal int EntityNumber(VariableValue value)
        {
            Rig.CheckEqual(value.type, VarType.VAR_POINTER, "the builtin returns an entity");
            return Instance.gScrVarGlob.objectVariableValue[value.u].u_f_next;
        }

        internal int Spawn(float x, float y, float z, string? classname = null) => EntityNumber(classname == null
            ? Fn(0x007c0480, 0, new[] { x, y, z }) : Fn(0x007c0480, 0, new[] { x, y, z }, classname));

        public void Dispose()
        {
            Reset();
            World.DObjs.Unbind();
            Runtime.Dispose();
            World.ClearLevel();
            Rig.ClientEngine.cgArray = oldCg;
            Rig.ClientEngine.clientUIActiveFlags = oldFlags;
        }
    }

    // spawn / delete / forcedelete / deletefakeent, CG_Free, CG_TransitionSnapshot's pending free, CG_ProcessFakeEntity's
    // entityspawned tail, and the map's client entities.
    [HudSuite("csc-client-entities")]
    static void Lifetime(T6HudRig rig)
    {
        using var f = new Fixture(rig);
        var world = f.World;
        int fromMap = world.FakeEntities.Count;
        rig.Check(world.FakeEntitiesFromMap <= fromMap, "CG_SpawnEntitiesFromString leaves the map's client entity count");
        Console.WriteLine($"csc-client-entities: {world.FakeEntitiesFromMap} client entities from the map's entity string ({fromMap} in use after startup), " +
            $"{world.OcclusionOverrides.Count} occlusion overrides, {world.ZeroGravityVolumes.Count} gravity volumes, {world.UndertowVolumes.Count} undertow volumes");
        f.Admit();

        int plain = f.Spawn(10, 20, 30);
        rig.CheckEqual(plain, T6ClientFakeEntities.FirstEntity + fromMap, "spawn takes the first free client entity slot");
        var entity = world.FakeEntities.FindEntity(plain)!;
        rig.Check(entity.Origin == new System.Numerics.Vector3(10, 20, 30), "spawn writes the pose origin");
        rig.CheckEqual(Type(entity), 0, "spawn without a classname leaves entity type 0");
        rig.CheckEqual(BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.useCount)), (ushort)1,
            "CG_Spawn sets lerp.useCount 1");
        rig.CheckEqual(world.RequireClientCent(plain).Flags, 2u, "CG_Spawn sets the valid flag only");

        int mover = f.Spawn(1, 2, 3, "script_model"), origin = f.Spawn(4, 5, 6, "SCRIPT_ORIGIN"), other = f.Spawn(7, 8, 9, "trigger_radius");
        foreach (int number in new[] { mover, origin })
        {
            var image = world.FakeEntities.FindEntity(number)!.Image;
            rig.CheckEqual(BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.eType)), (ushort)6, "script_model / script_origin become script movers (case-insensitive)");
            rig.CheckEqual(BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags)) & 0x10, 0x10u, "CG_InitScriptMover sets eFlags 0x10");
            rig.CheckEqual(BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.u + 0x12)), (short)0x3ff, "CG_InitScriptMover: no attached entity");
            rig.CheckEqual(BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.u + 0x14)), -1, "CG_InitScriptMover: attached time -1");
        }
        rig.CheckEqual(BitConverter.ToSingle(world.FakeEntities.FindEntity(mover)!.Image, GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase + 8), 3f,
            "CG_InitScriptMover copies the pose origin into the position trajectory base");
        rig.CheckEqual(Type(world.FakeEntities.FindEntity(other)!), 0, "any other classname stays type 0");

        // The frame: CG_ProcessFakeEntity starts entityspawned on each one.
        f.Runtime.Frame();
        rig.Check(world.EntityHasScriptThread(plain) && world.EntityHasScriptThread(mover), "CG_ProcessFakeEntity starts entityspawned on a client entity");

        // delete: the entity stays in use until the next snapshot transition frees it.
        uint moverObject = GscVariable.Scr_GetEntityId(f.Instance, mover, 0, 0);
        f.On(0x007c28e0, mover);
        rig.Check(world.FakeEntities.FindEntity(mover) != null, "delete leaves the slot in use");
        rig.Check((world.RequireClientCent(mover).Flags1 & 1) != 0, "delete sets the pending-free bit");
        rig.Check(!world.EntityHasScriptThread(mover), "delete clears the script-thread bit");
        rig.Check(moverObject != 0 && GscVariable.FindEntityId(f.Instance, mover, 0, 0) == 0, "delete frees the script entity at once");
        f.Admit();
        rig.Check(world.FakeEntities.FindEntity(mover) == null, "CG_TransitionSnapshot frees a deleted client entity");
        rig.Check(world.FakeEntities.FindEntity(plain) != null && world.FakeEntities.FindEntity(origin) != null, "other client entities survive the transition");

        // forcedelete: CG_Free at once.
        GscVariable.Scr_GetEntityId(f.Instance, origin, 0, 0);
        f.On(0x007c2a10, origin);
        rig.Check(world.FakeEntities.FindEntity(origin) == null, "forcedelete frees the slot at once");
        rig.CheckEqual(GscVariable.FindEntityId(f.Instance, origin, 0, 0), 0u, "forcedelete frees the script entity");
        rig.CheckEqual(f.Spawn(0, 0, 0), mover, "a freed slot is the next one spawn takes (lowest first)");
        rig.CheckEqual(world.FakeEntities.FindEntity(mover)!.Generation, 1, "the reused slot is a new incarnation");

        // deletefakeent goes through CG_Free too.
        int fake = unchecked((int)f.Fn(0x007ca030, 0).u);
        rig.CheckEqual(fake + T6ClientFakeEntities.FirstEntity, origin, "spawnfakeent shares the pool");
        f.Fn(0x007bd130, 0, fake);
        rig.Check(world.FakeEntities.FindEntity(origin) == null, "deletefakeent frees the slot");

        // Exhaustion: CG_Spawn's ERR_DROP.
        string? error = null;
        try { for (int n = 0; n < T6ClientFakeEntities.Capacity + 1; ++n) f.Spawn(0, 0, 0); }
        catch (GscComErrorException e) { error = e.Text; }
        rig.CheckEqual(error, "\u0015CG_Spawn: no free fake entities", "a full pool is CG_Spawn's ERR_DROP");
        rig.CheckEqual(world.FakeEntities.Count, T6ClientFakeEntities.Capacity, "the pool is full");
        world.ShutdownClientEntities();
        rig.CheckEqual(world.FakeEntities.Count, 0, "CG_ShutdownFakeEntities frees every client entity");

        static int Type(T6ClientScriptWorld.Entity entity) => BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType));
    }
}
