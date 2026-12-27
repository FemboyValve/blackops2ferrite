using System.Buffers.Binary;

namespace T6.Game;

internal static class T6ClientKillcamResetTests
{
    static byte[] Entity(int number, int type, uint flags)
    {
        var image = new byte[GL.entityState_s.Size];
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), number);
        BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), (short)type);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags), flags);
        return image;
    }

    static ServerSnapshot Snapshot(int time, int snapFlags, params byte[][] images)
    {
        using var stream = new MemoryStream(); using var output = new BinaryWriter(stream);
        output.Write(1); output.Write(images.Length);
        foreach (var image in images)
        {
            output.Write(BinaryPrimitives.ReadInt32LittleEndian(image)); output.Write(1);
            output.Write(image.Length); output.Write(image);
        }
        return new ServerSnapshot
        {
            ServerTime = time, SnapFlags = snapFlags, PlayerState = [], ClientStates = [], MatchState = [],
            Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MovementEntityStateExtension] = stream.ToArray() }
        };
    }

    [HudSuite("killcam-reset-owner")]
    static void ResetOwner(T6HudRig rig)
    {
        var order = new List<string>();
        var snapshot = Snapshot(5000, 0);
        var owners = new T6ClientKillcamReset.Owners(
            (s, time) => order.Add($"smoke {ReferenceEquals(s, snapshot)} {time}"),
            (s, time) => order.Add($"destructibles {ReferenceEquals(s, snapshot)} {time}"),
            () => order.Add("marks"),
            s => order.Add($"lerp {ReferenceEquals(s, snapshot)}"));
        T6ClientKillcamReset.Transition(true, snapshot, 4950, owners, null, begin => order.Add($"script {begin}"));
        rig.Check(order.SequenceEqual(["smoke True 4950", "destructibles True 4950", "marks", "script True"]),
            "killcam entry: smoke restart, destructible restart, view model marks, then killcam_begin (007d22a0 order)");
        order.Clear();
        T6ClientKillcamReset.Transition(false, snapshot, 5000, owners, null, begin => order.Add($"script {begin}"));
        rig.Check(order.SequenceEqual(["smoke True 5000", "destructibles True 5000", "marks", "lerp True", "script False"]),
            "killcam exit: the three restarts, the entity reset, then killcam_end");
        order.Clear();
        T6ClientKillcamReset.Transition(false, snapshot, 5000, owners, null, null);
        rig.Check(order.Count == 4 && order[^1] == "lerp True", "a host without a client VM still resets its presentation owners");
        bool rejected = false;
        try { _ = new T6ClientKillcamReset.Owners(null!, (_, _) => { }, () => { }, _ => { }); }
        catch (ArgumentNullException) { rejected = true; }
        rig.Check(rejected, "a reset owner set with a missing member cannot be constructed");

        // The view model list of the client marks pool is what FX_ClearViewmodelMarks frees.
        var marks = new T6FxMarkPool();
        marks.ClearViewmodel();
        rig.Check(marks.ActiveCount == 0, "clearing an empty view model mark list leaves the pool empty");

        // Killcam exit clears aim-assist targets and active lock handles.
        var aimAssist = new T6ClientAimAssist(null!);
        aimAssist.ClearTargetsForKillcamExit();
        T6ClientKillcamReset.Transition(false, snapshot, 5050, owners, null, null, aimAssist);
        rig.Check(aimAssist.TargetCount == 0 && aimAssist.ScreenTargetCount == 0 && aimAssist.AutoMeleeTargetEnt == 0x3ff,
            "killcam exit clears aim-assist targets and resets active target handles to NoEntity");
    }

    [HudSuite("killcam-destructible-census")]
    static void DestructibleCensus(T6HudRig rig)
    {
        var reports = new List<string>();
        var census = new T6ClientDestructibleCensus(reports.Add);
        var plain = Snapshot(100, 0, Entity(40, 6, 0), Entity(41, 4, 0x20000), Entity(3, 1, 0));
        census.Admit(plain);
        census.Restart(plain, 100);
        rig.Check(!census.Admitted && reports.Count == 0, "script movers without the destructible flag and flagged non-destructible types allocate no cg destructible");
        var withDestructible = Snapshot(150, 0, Entity(40, 6, 0x20000));
        census.Admit(withDestructible);
        rig.Check(census.Admitted, "an eFlags 0x20000 script mover is a cg destructible (CG_DestructibleUpdate)");
        census.Admit(plain);
        census.Restart(plain, 200);
        census.Restart(plain, 250);
        rig.Check(reports.Count == 1 && reports[0].Contains("00590e60") && census.Reported,
            "a level that sent a destructible reports the unmounted presentation once, at CG_RestartDestructibles");
        // The census stands in only while no destructible presentation exists.
        uint address = 0;
        try { census.RestartOwner(new PresentationProbe(), session: null)(plain, 300); }
        catch (T6.Content.Gsc.GscTrapException trap) { address = trap.Address; }
        rig.Check(address == 0x00590e60 && reports.Count == 1,
            "a mounted destructible presentation without its rewinding session traps at CG_RestartDestructibles");
        census.RestartOwner(presentation: null, session: null)(plain, 300);
        rig.Check(reports.Count == 1, "without any presentation the restart is the census report");
        census.Admit(Snapshot(250, 4, Entity(40, 15, 0)));
        rig.Check(!census.Admitted && !census.Reported, "the server-restart snapshot bit retires the cg destructibles");
        census.Admit(Snapshot(300, 4, Entity(77, 14, 0x20000)));
        census.Clear();
        rig.Check(!census.Admitted, "a level change clears the census");
    }

    sealed class PresentationProbe : IT6ClientDestructiblePresentation
    {
        public void Publish(int entity, int generation, uint model, ReadOnlySpan<uint> hiddenParts, System.Numerics.Vector3 origin,
            System.Numerics.Vector3 angles) { }
        public void DetachMarks(int entity, int generation) { }
        public void UpdateMarkVisibility(int entity, int generation, ReadOnlySpan<uint> oldParts, ReadOnlySpan<uint> newParts) { }
        public void Damage(T6ClientDestructibles.Instance instance, int piece, int oldHealth, int newHealth,
            System.Numerics.Vector3 point, System.Numerics.Vector3 direction, int mod, int eventCode) { }
        public void Remove(int entity, int generation) { }
        public void SetVisible(int entity, int generation, bool visible) { }
    }

    [HudSuite("killcam-missile-lerp-reset")]
    static void MissileLerpReset(T6HudRig rig)
    {
        var missiles = new T6MissilePresentation();
        ServerSnapshot Missiles(int time, float x)
        {
            var image = Entity(60, 4, 0);
            BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(
                GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase), x);
            using var stream = new MemoryStream(); using var output = new BinaryWriter(stream);
            output.Write(2); output.Write(1);
            output.Write(60); output.Write(1); output.Write(image.Length); output.Write(image);
            output.Write((byte)0); output.Write(-1); output.Write((byte)0);
            return new ServerSnapshot
            {
                ServerTime = time, PlayerState = [], ClientStates = [], MatchState = [],
                Extensions = new Dictionary<string, byte[]> { [T6ServerGame.MissileStateExtension] = stream.ToArray() }
            };
        }
        missiles.Snapshot(Missiles(1000, 10));
        missiles.Snapshot(Missiles(1050, 20));
        var entity = missiles.Entities[60];
        rig.Check(entity.Previous.Pos.Base.X == 10 && entity.Current.Pos.Base.X == 20 && entity.PreviousTime == 1000,
            "a retained missile keeps its previous and current packet states");
        T6RemotePlayerPresentation.ResetMissileLerp(missiles);
        rig.Check(entity.Previous.Pos.Base.X == 20 && entity.PreviousTime == 1050 && ReferenceEquals(entity.Previous, entity.Current),
            "ResetEntity_Internal: prevState takes nextState, so the live pose is not blended from the replayed one");
    }
}
