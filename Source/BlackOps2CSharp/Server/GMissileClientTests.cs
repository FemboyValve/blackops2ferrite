using System.Buffers.Binary;
using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("missile-client")]
    static void CheckMissileClient(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_SetupWeaponDef();
        rig.ConnectPlayer(0, 1);
        uint frag = game.G_GetWeaponForFullName("frag_grenade_mp");
        uint missile = game.G_FireGrenade(T6GameMemory.Ent(0), [1644.5f, 1414.72f, 300f],
            [30f, 40f, 100f], frag, 0, false, 3000);
        int slot = game.mem.I32(missile + GE.s_number);
        int launch = game.mem.I32(missile + GrenadeStateLaunchTime);
        ServerSnapshot Snapshot(int time, byte[]? data = null) => new()
        {
            ServerTime = time, PlayerState = [], MatchState = [], ClientStates = [],
            Extensions = new Dictionary<string, byte[]> { [MissileStateExtension] = data ?? game.BuildMissileStates(0) }
        };
        var consumer = new T6MissilePresentation();
        consumer.Snapshot(Snapshot(launch));
        var entity = consumer.Entities[slot];
        rig.Check(entity.Current.Weapon == frag && entity.Current.LaunchTime == launch,
            "real fired grenade immutable client image retains weapon and launch time");
        rig.Check(!T6MissilePresentation.Visible(entity.Current, launch - 1) &&
            T6MissilePresentation.Visible(entity.Current, launch), "source launch boundary includes equality");
        float Gravity(string name) => name == "bg_gravity" ? 800 : name == "bg_lowGravity" ? 400 : 200;
        Span<float> expected = stackalloc float[3];
        foreach (int offset in new[] { 0, 5, 17, 50, 101, 250 })
        {
            game.BG_EvaluateTrajectory(missile + GE.s_pos, launch + offset, expected);
            var value = T6MissilePresentation.Evaluate(entity.Previous.Pos, launch + offset, Gravity);
            rig.Check(value == new Vector3(expected[0], expected[1], expected[2]),
                "snapshot client trajectory agrees with independent raw-memory retail evaluator at " + offset);
        }
        var tr = new T6MissilePresentation.Trajectory(6, 1000, 0, new(10, 20, 30), new(100, -50, 200));
        rig.Check(T6MissilePresentation.Evaluate(tr, 1500, Gravity) == new Vector3(60, -5, 30),
            "independent half-second 800 gravity parabola returns authored endpoint");
        tr = new(4, 1000, 250, new(10, 20, 30), new(100, -50, 200));
        rig.Check(T6MissilePresentation.Evaluate(tr, 999, Gravity) == tr.Base &&
            T6MissilePresentation.Evaluate(tr, 2000, Gravity) == new Vector3(35, 7.5f, 80),
            "linear-stop clamps both before-start and beyond-duration boundaries");
        // Actual client CG_InterpolateEntityPosition7a0000, previous/next stationary
        // Euler triples, frameInterpolation=.5: reverse wrap retains source rounding.
        rig.Check(BitConverter.SingleToInt32Bits(T6MissilePresentation.LerpAngle(350, 10, .5f)) == 0x43b40000 &&
            BitConverter.SingleToInt32Bits(T6MissilePresentation.LerpAngle(10, 350, .5f)) == 0x36c00000 &&
            BitConverter.SingleToInt32Bits(T6MissilePresentation.LerpAngle(0, 180, .5f)) == unchecked((int)0xc2b40000),
            "actual client Euler interpolation matches exact wrap and negative half-turn bits");
        consumer.Snapshot(Snapshot(launch + 50));
        var a = T6MissilePresentation.Evaluate(entity.Previous.Pos, launch, Gravity);
        var b = T6MissilePresentation.Evaluate(entity.Current.Pos, launch + 50, Gravity);
        var midpoint = new Vector3((b.X - a.X) * .5f + a.X, (b.Y - a.Y) * .5f + a.Y, (b.Z - a.Z) * .5f + a.Z);
        rig.Check(T6MissilePresentation.Pose(entity, launch + 25, new T6CgameLerp(entity.PreviousTime, entity.CurrentTime, .5f), Gravity).Origin == midpoint,
            "actual client469adb interpolates gravity trajectories at both snapshot times");
        var def = game.WeaponDefs.Def(frag);
        game.mem.U32(missile + GE.s_eFlags) |= 0x20;
        consumer.Snapshot(Snapshot(launch + 51));
        rig.Check(!T6MissilePresentation.Visible(consumer.Entities[slot].Current, launch + 50),
            "hidden missile remains tracked but cannot submit its model");
        byte[] valid = game.BuildMissileStates(0);
        void Reject(byte[] packet, string description)
        {
            bool rejected = false;
            try { consumer.Snapshot(Snapshot(launch + 100, packet)); }
            catch (Exception error) when (error is InvalidDataException or EndOfStreamException) { rejected = true; }
            rig.Check(rejected && ReferenceEquals(entity, consumer.Entities[slot]) && entity.CurrentTime == launch + 51,
                description + "; no partial state publication");
        }
        Reject(valid[..^1], "truncated linked-parent byte is rejected");
        Reject([.. valid, 0], "trailing snapshot data is rejected");
        byte[] wrongType = (byte[])valid.Clone();
        BinaryPrimitives.WriteInt16LittleEndian(wrongType.AsSpan(20 + GL.entityState_s.eType), 21);
        Reject(wrongType, "missile state type mismatch is rejected");
        int generation = game.mem.I32(missile + GL.gentity_t.useCount);
        game.mem.I32(missile + GL.gentity_t.useCount) = generation + 1;
        consumer.Snapshot(Snapshot(launch + 150));
        var replacement = consumer.Entities[slot];
        rig.Check(!ReferenceEquals(entity, replacement) && replacement.PreviousTime == launch + 150 && replacement.MiscTime == 0,
            "reused entity generation resets interpolation and retrieval lifecycle");
        uint mover = game.G_Spawn();
        game.mem.I16(mover + GE.s_eType) = 6;
        game.G_SetOrigin(mover, [100, 200, 300]); game.G_SetAngle(mover, [0, 0, 0]);
        game.G_SetOrigin(missile, [120, 230, 340]); game.G_SetAngle(missile, [0, 0, 0]);
        rig.Check(game.G_EntLinkTo(missile, mover, 0), "real resting grenade accepts empty-tag mover parent");
        game.G_CalcTagAxis(missile, false); game.G_GeneralLink(missile); game.G_UpdateClientLinkInfo(missile);
        consumer.Snapshot(Snapshot(launch + 200));
        rig.Check(consumer.Entities[slot].Current.ParentValid && consumer.Entities.Count == 2,
            "v2 includes otherwise unrendered mover ancestor with matching generation");
        rig.Check(consumer.WorldPose(consumer.Entities[slot], launch + 200, new T6CgameLerp(launch + 200, launch + 200, 0), Gravity).Origin == new Vector3(120, 230, 340),
            "source linked local offset composes with mover world origin rather than world zero");
        game.G_SetOrigin(mover, [120, 200, 300]); game.G_GeneralLink(missile); game.G_UpdateClientLinkInfo(missile);
        consumer.Snapshot(Snapshot(launch + 250));
        rig.Check(consumer.WorldPose(consumer.Entities[slot], launch + 225, new T6CgameLerp(launch + 200, launch + 250, .5f), Gravity).Origin
            == new Vector3(130, 230, 340), "the linked mover parent interpolates the cgame's snapshot pair");
        game.mem.U32(mover + GL.entityState_s.clientMask) = 1;
        consumer.Snapshot(Snapshot(launch + 300));
        rig.Check(!consumer.Entities[slot].Current.ParentValid && consumer.Entities.Count == 1,
            "client-hidden parent is unavailable to link consumer");
        game.mem.U32(mover + GL.entityState_s.clientMask) = 0;
        game.mem.U32(missile + GL.entityState_s.clientMask) = 1;
        consumer.Snapshot(Snapshot(launch + 350));
        rig.Check(consumer.Entities.Count == 0, "clientMask removal releases missile and ancestor lifecycle state");
        game.mem.U32(missile + GL.entityState_s.clientMask) = 0;
        uint parentModel = def.projectileModel;
        game.G_SetModel(mover, game.ZoneString(game.Database.Memory.U32(parentModel)));
        game.G_DObjUpdate(mover);
        string parentTagName = game.PoseSampler.Model(parentModel).Bones[0].Name;
        ushort parentTag = (ushort)game.sl.SL_GetString(Z(parentTagName), 0, 6);
        rig.Check(game.G_EntLinkTo(missile, mover, parentTag), "authored parent bone supports real named-tag grenade link");
        game.sl.SL_RemoveRefToString(parentTag);
        game.G_CalcTagAxis(missile, false); game.G_GeneralLink(missile); game.G_UpdateClientLinkInfo(missile);
        consumer.Snapshot(Snapshot(launch + 375));
        var taggedState = consumer.Entities[slot].Current;
        var rawTag = game.ServerDObjBoneSample(mover, game.SV_DObjGetBoneIndex(mover, parentTag));
        rig.Check(taggedState.ParentTag.HasValue && System.Runtime.InteropServices.MemoryMarshal.AsBytes(new[] { rawTag }.AsSpan())
            .SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(new[] { taggedState.ParentTag!.Value }.AsSpan())),
            "v2 named tag transfers all32 raw DObjAnimMat bytes without normalization");
        var linkedOrigin = consumer.WorldPose(consumer.Entities[slot], launch + 375, new T6CgameLerp(launch + 350, launch + 375, 1), Gravity).Origin;
        var authoredOrigin = new Vector3(game.mem.F32(missile + GE.r_currentOrigin), game.mem.F32(missile + GE.r_currentOrigin + 4), game.mem.F32(missile + GE.r_currentOrigin + 8));
        rig.Check(Vector3.Distance(linkedOrigin, authoredOrigin) < .001f,
            "named-tag client source composition agrees with actual server tag placement");
        Span<float> nativeLocal = [1.25f,-2.5f,3.75f,-4.5f,5.25f,-6.75f,7.5f,-8.25f,9.5f,10.25f,-11.5f,12.75f];
        Span<float> nativeParent = [-13.25f,14.5f,-15.75f,16.25f,-17.5f,18.75f,-19.25f,20.5f,-21.75f,22.25f,-23.5f,24.75f];
        uint[] nativeBits = [0xc3016000,0x430ac000,0xc3142000,0x43897000,0xc393c000,0x439e1000,
            0xc3d02800,0x43dff000,0xc3efb800,0xc4087800,0x4412f000,0xc41d6800];
        Span<float> nativeResult = stackalloc float[12];
        T6MissilePresentation.Multiply43(nativeLocal, nativeParent, nativeResult);
        for (int i = 0; i < 12; ++i) rig.Check(unchecked((uint)BitConverter.SingleToInt32Bits(nativeResult[i])) == nativeBits[i],
            "unchanged retail MatrixMultiply43_6bf3e0 result word " + i);
        game.G_FreeEntity(missile);
        game.G_FreeEntity(mover);
        consumer.Snapshot(Snapshot(launch + 400));
        rig.Check(!consumer.Entities.ContainsKey(slot), "freed missile removes client lifecycle state");
    }
}
