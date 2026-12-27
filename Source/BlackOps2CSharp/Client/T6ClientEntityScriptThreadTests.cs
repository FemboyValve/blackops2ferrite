using System.Buffers.Binary;
using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientEntityScriptThreadTests
{
    // The client entity script lifecycle (T6ClientEntityScriptThreads.cs) over the map's real client scripts:
    // entityspawned / playerspawned from CG_ProcessEntity, the client flag callback, and CG_ShutdownEntity's notify,
    // callback and Scr_FreeEntityNum at the snapshot transition.
    [HudSuite("csc-entity-lifecycle")]
    static void Lifecycle(T6HudRig rig)
    {
        var instance = rig.Game.clientInst;
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {}, () => new(0, 0, false, false), () => 0);
        var oldCg = rig.ClientEngine.cgArray;
        int oldFlags = rig.ClientEngine.clientUIActiveFlags;
        rig.ClientEngine.cgArray = new LuiCodCgame { clientNum = 0 };
        rig.ClientEngine.clientUIActiveFlags = 1;
        var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        uint weapon = 0;
        var asked = new List<T6ClientDObjDispatch.Owner>();
        var dobjs = new HashSet<int>();
        world.DObjs.BindExistence(owner => { asked.Add(owner); return dobjs.Contains(owner.Entity); });
        try
        {
            // Live boot seeds the shared canonical string table through the server script loader; the rig loads none.
            if (instance.canonicalStrings!.gCanonicalStringTableCount == 0) GscObjCompiler.Scr_ResetObjCompile(rig.Inst);
            runtime.Load(rig.Game.Database.LevelZone!.Name, "tdm");
            runtime.Start();
            int time = 100;
            // The local player: a predicted player state (getlocalplayers) whose snapshots carry otherFlags & 6.
            typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)!.Invoke(rig.Game, null);
            weapon = rig.Game.G_GetWeaponForFullName("mp7_mp");
            dobjs.Add(0);
            world.AdmitPrediction(PlayerState());
            // The initial snapshot: a script mover (40) and a hidden player (9).
            Admit(time, (40, 6, 0, 0, 1), (9, 1, 0x20, 0, 1));
            runtime.Frame();
            rig.Check(world.EntityHasScriptThread(40), "CG_ProcessEntity starts entityspawned on a packet entity of the first snapshot");
            rig.Check(world.EntityHasScriptThread(9), "a hidden player takes the common entityspawned tail");
            rig.CheckEqual(asked.Count(owner => owner.Entity == 9), 0, "a hidden player's DObj is not consulted (CG_Player returns at eFlags 0x20)");
            rig.Check(world.PredictedPlayerHasScriptThread && asked.Count == 1 && asked[0] == new T6ClientDObjDispatch.Owner(0, 0, true),
                "the predicted player entity is processed after the packet entities and takes playerspawned");
            rig.Check(!world.EntityHasScriptThread(0), "the local player is not a packet entity");
            // A visible player without a DObj takes entityspawned; one with a DObj takes playerspawned.
            Admit(time += 50, (40, 6, 0, 0, 1), (9, 1, 0x20, 0, 1), (10, 1, 0, 0, 1), (11, 1, 0, 0, 1));
            dobjs.Add(11);
            asked.Clear();
            runtime.Frame();
            rig.Check(world.EntityHasScriptThread(10) && world.EntityHasScriptThread(11), "both visible players have their script thread");
            // (The map has client triggers, so CG_Player's touch pass reads the DObj of every visible player each frame.)
            rig.Check(asked.Count == 3 && asked.Any(owner => owner.Entity == 10) && asked.Any(owner => owner.Entity == 11) &&
                asked.Any(owner => owner == new T6ClientDObjDispatch.Owner(0, 0, true)),
                "CG_Player asks for the DObj of each visible player once");
            asked.Clear();
            runtime.Frame();
            rig.Check(asked.Count == 3 && asked.Distinct().Count() == 3 && asked.All(owner => owner.Entity != 9), "and once a frame from then on");
            // The entity leaves: entityshutdown, the callback, Scr_FreeEntityNum.
            uint moverId = GscVariable.Scr_GetEntityId(instance, 40, 0, 0);
            Admit(time += 50, (9, 1, 0x20, 0, 1), (10, 1, 0, 0, 1), (11, 1, 0, 0, 1));
            rig.Check(!world.EntityHasScriptThread(40), "CG_ShutdownEntity clears the thread bit of an entity that left the snapshot");
            rig.Check(moverId != 0 && GscVariable.FindEntityId(instance, 40, 0, 0) == 0, "Scr_FreeEntityNum retires the script entity");
            runtime.Frame();
            // A new incarnation in the same slot (useCount) is shut down and spawned again.
            Admit(time += 50, (9, 1, 0x20, 0, 2), (10, 1, 0, 0, 1), (11, 1, 0, 0, 1));
            rig.Check(!world.EntityHasScriptThread(9), "a changed useCount shuts the old incarnation down");
            runtime.Frame();
            rig.Check(world.EntityHasScriptThread(9), "the new incarnation gets its own entityspawned");
            // Client flags: bit 3 of eFlags2 set on a known entity, then cleared.
            Admit(time += 50, (9, 1, 0x20, 0, 2), (10, 1, 0, 8, 1), (11, 1, 0, 0, 1));
            rig.Check(world.EntityClientFlags(10) == (8, 8), "CG_UpdateClientFlags records a set flag (index and state)");
            runtime.Frame();
            rig.Check(world.EntityClientFlags(10) == (0, 0), "CG_ProcessEntity runs client_flag_callback and clears the record");
            Admit(time += 50, (9, 1, 0x20, 0, 2), (10, 1, 0, 0, 1), (11, 1, 0, 0, 1));
            rig.Check(world.EntityClientFlags(10) == (8, 0), "a cleared flag is recorded with state 0");
            runtime.Frame();
            // A corpse created from a player (eFlags 0x10) takes its thread bit and CodeCallback_CreatingCorpse in the
            // transition, so CG_ProcessEntity starts no entityspawned on it. (Needs isburning: skipped until ported.)
            if (GscNatives.IsRegistered(0x007cb850, true))
            {
                Admit(time += 50, (9, 1, 0x20, 0, 2), (10, 1, 0, 0, 1), (11, 1, 0, 0, 1), (50, 2, 0x10, 0, 1));
                rig.Check(world.EntityHasScriptThread(50), "ResetEntity_Internal starts CodeCallback_CreatingCorpse on a player's corpse");
                runtime.Frame();
            }
            // A new entity records every set flag.
            Admit(time += 50, (9, 1, 0x20, 0, 2), (10, 1, 0, 0, 1), (11, 1, 0, 0, 1), (41, 6, 0, 0x8005, 1));
            rig.Check(!world.EntityHasScriptThread(50), "a corpse that left the snapshot is shut down");
            rig.Check(world.EntityClientFlags(41) == (0x8005, 0x8005), "a new entity records each set low bit of eFlags2");
            runtime.Frame();
            rig.Check(world.EntityHasScriptThread(41) && world.EntityClientFlags(41) == (0, 0), "the new entity is spawned and its flags delivered");
        }
        finally
        {
            world.DObjs.Unbind();
            runtime.Dispose();
            world.ClearLevel();
            rig.ClientEngine.cgArray = oldCg;
            rig.ClientEngine.clientUIActiveFlags = oldFlags;
        }

        byte[] PlayerState()
        {
            byte[] ps = new byte[GL.playerState_s.Size];
            BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.otherFlags), 2);
            BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.weapon), weapon);
            return ps;
        }

        void Admit(int serverTime, params (int Slot, int Type, uint Flags, uint Flags2, ushort UseCount)[] states)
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
                    BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags2), state.Flags2);
                    BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.useCount), state.UseCount);
                    writer.Write(state.Slot); writer.Write((int)state.UseCount); writer.Write(image.Length); writer.Write(image);
                }
            }
            var snapshot = new ServerSnapshot { ServerTime = serverTime, PlayerState = PlayerState(),
                MatchState = new byte[GL.MatchState.Size], ClientStates = [],
                Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = data.ToArray() } };
            world.AdmitSnapshot(snapshot, _ => null);
            rig.ClientEngine.cgArray!.nextSnap ??= new();
            rig.ClientEngine.cgArray!.time = serverTime;
        }
    }
}

internal sealed partial class T6ClientScriptWorld
{
    internal bool PredictedPlayerHasScriptThread => predictedThread;
    internal bool EntityHasScriptThread(int number) => centScripts.TryGetValue(number, out var cent) && cent.Thread;
    internal (int Index, int State) EntityClientFlags(int number) =>
        centScripts.TryGetValue(number, out var cent) ? (cent.FlagIndex, cent.FlagState) : (0, 0);
}
