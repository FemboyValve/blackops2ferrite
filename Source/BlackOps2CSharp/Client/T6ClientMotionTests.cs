using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("client-motion")]
    static void Motion(T6HudRig rig)
    {
        string? fixture = null;
        for (string? directory = AppContext.BaseDirectory; directory != null; directory = Path.GetDirectoryName(directory))
        {
            string candidate = Path.Combine(directory, "Tests", "ViewOracle", "Data", "client_motion.json");
            if (File.Exists(candidate)) { fixture = candidate; break; }
        }
        if (fixture == null) throw new FileNotFoundException("Missing authenticated client motion fixture.");
        using var document = JsonDocument.Parse(File.ReadAllText(fixture));
        foreach (var row in document.RootElement.GetProperty("trajectories").EnumerateArray())
        {
            var trajectory = new T6MissilePresentation.Trajectory(row.GetProperty("type").GetByte(),
                100, 400, new(1.25f, -17.5f, 128), new(30, -64, 13));
            Vector3 result = T6MissilePresentation.Evaluate(trajectory, row.GetProperty("time").GetInt32(),
                _ => throw new InvalidOperationException("This retail fixture does not use gravity."));
            var bits = row.GetProperty("bits").EnumerateArray().Select(value => value.GetUInt32()).ToArray();
            rig.CheckEqual(BitConverter.SingleToUInt32Bits(result.X), bits[0], "unchanged retail velocity trajectory X bits");
            rig.CheckEqual(BitConverter.SingleToUInt32Bits(result.Y), bits[1], "unchanged retail velocity trajectory Y bits");
            rig.CheckEqual(BitConverter.SingleToUInt32Bits(result.Z), bits[2], "unchanged retail velocity trajectory Z bits");
        }
        var motion = new T6ClientMotion();
        motion.AdmitSnapshot(Snapshot(100, 1, new(1, 2, 3)));
        motion.AdmitSnapshot(Snapshot(125, 1, new(2, 0, 6)));
        rig.Check(motion.PacketVelocity(72, 100, 125, _ => 800) == new Vector3(40, -80, 120),
            "remote motion uses copied previous and next trajectory bases and snapshot times");
        rig.Check(motion.HasPacketCent(72) && !motion.HasPacketCent(0), "only a slot in the snapshot holds a packet centity");
        motion.AdmitSnapshot(Snapshot(150, 2, new(90, 90, 90)));
        rig.Check(motion.PacketVelocity(72, 125, 150, _ => 800) == Vector3.Zero,
            "reused entity generation resets previous centity instead of inheriting removed velocity");
        rig.Check(T6ClientMotion.Difference(new(1, 2, 3), new(90, 90, 90), 7, 7) == Vector3.Zero,
            "actual zero millisecond branch returns zero vector");
        var wrapped = T6ClientMotion.Difference(Vector3.Zero, new(1000, 0, 0), 1, 0);
        rig.CheckEqual(BitConverter.SingleToUInt32Bits(wrapped.X), BitConverter.SingleToUInt32Bits((float)(1000000.0 / uint.MaxValue)),
            "negative snapshot delta retains actual unsigned conversion");
        motion.Clear();
        bool retired = false;
        try { motion.PacketVelocity(72, 100, 125, _ => 800); }
        catch (GscTrapException) { retired = true; }
        rig.Check(retired, "motion retirement removes packet owners");

        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {},
            () => new(0, 0, false, false), () => 0);
        var instance = rig.Game.clientInst;
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        GscVm.Scr_InitSystem(instance); instance.gScrVmPub.debugCode = true;
        var oldCg = rig.ClientEngine.cgArray;
        int oldFlags = rig.ClientEngine.clientUIActiveFlags;
        var cg = new LuiCodCgame { clientNum = 5 };
        rig.ClientEngine.cgArray = cg; rig.ClientEngine.clientUIActiveFlags = 1;
        int serverTop = rig.Inst.gScrVmPub.top;
        byte[] ps = new byte[GL.playerState_s.Size];
        rig.Game.G_SetupWeaponDef();
        BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(GL.playerState_s.weapon),
            rig.Game.G_GetWeaponForFullName("mp7_mp"));
        BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(GL.playerState_s.clientNum), 5);
        WriteFloat(ps, GL.playerState_s.velocity, -32);
        WriteFloat(ps, GL.playerState_s.velocity + 4, 17);
        WriteFloat(ps, GL.playerState_s.velocity + 8, 3.5f);
        world.AdmitPrediction(ps); world.Motion.AdmitPrediction(ps);
        try
        {
            Call(0);
            cg.snap = new() { serverTime = 100 }; cg.nextSnap = new() { serverTime = 125 };
            cg.nextSnap.ps.clientNum = 5; cg.nextSnap.ps.otherFlags = 2;
            Call(1);
            cg.nextSnap = null;
            Call(0);
            rig.CheckEqual(rig.Inst.gScrVmPub.top, serverTop, "client velocity query leaves server VM stack untouched");
        }
        finally
        {
            rig.ClientEngine.cgArray = oldCg; rig.ClientEngine.clientUIActiveFlags = oldFlags;
            world.ClearLevel(); GscVm.Scr_ShutdownSystem(instance, true);
        }

        void Call(uint count)
        {
            var vm = instance.gScrVmPub; int bottom = vm.top;
            try
            {
                vm.outparamcount = 0; vm.inparamcount = 0;
                GscNatives.Method(0x007ca990)(instance, new(5, 0, 0));
                rig.CheckEqual(vm.inparamcount, count, "getvelocity CSC result count follows two-snapshot gate");
                if (count == 1)
                {
                    var value = instance.vmValues[vm.top];
                    rig.CheckEqual(value.type, VarType.VAR_VECTOR, "real local velocity returns client-owned vector");
                    rig.CheckEqual(GscVariable.VectorComponent(instance, value.u, 0), -32f, "prediction owns local X velocity");
                    rig.CheckEqual(GscVariable.VectorComponent(instance, value.u, 1), 17f, "prediction owns local Y velocity");
                    rig.CheckEqual(GscVariable.VectorComponent(instance, value.u, 2), 3.5f, "prediction owns local Z velocity");
                }
            }
            finally
            {
                while (vm.top > bottom)
                {
                    var value = instance.vmValues[vm.top--];
                    GscVariable.RemoveRefToValue(instance, value.type, value.u);
                }
                vm.inparamcount = 0;
            }
        }
    }

    static void WriteFloat(byte[] image, int offset, float value) =>
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(offset), BitConverter.SingleToInt32Bits(value));

    static ServerSnapshot Snapshot(int time, int generation, Vector3 origin)
    {
        byte[] image = new byte[GL.entityState_s.Size];
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), 72);
        int offset = GL.entityState_s.lerp + GL.LerpEntityState.pos + 12;
        WriteFloat(image, offset, origin.X); WriteFloat(image, offset + 4, origin.Y); WriteFloat(image, offset + 8, origin.Z);
        using var data = new MemoryStream();
        using (var writer = new BinaryWriter(data, System.Text.Encoding.UTF8, true))
        {
            writer.Write(1); writer.Write(1); writer.Write(72); writer.Write(generation); writer.Write(image.Length); writer.Write(image);
        }
        return new() { ServerTime = time, PlayerState = new byte[GL.playerState_s.Size],
            MatchState = new byte[GL.MatchState.Size], ClientStates = [],
            Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = data.ToArray() } };
    }
}
