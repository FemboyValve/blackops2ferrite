namespace T6.Game;

internal static class T6ClientEntityWalkability
{
    // CG_IsEntWalkable t6mp 0047d170, CG_IsTurret 0045d4d0. The final union read has
    // NO actor type guard: it is nextState.lerp.u + 4, not a live server actor pointer.
    // The mover bit comes from prevState.u + 28, while eType comes from nextState.
    internal static bool Evaluate(short nextType, uint centityFlags, int nextUnionWord, byte previousMoverByte) =>
        nextType != 1 &&
        !((centityFlags & 2) != 0 && nextType == 6 && (previousMoverByte & 1) != 0) &&
        nextUnionWord != 1;
}

internal sealed partial class T6ServerGame
{
    [HudSuite("client-entity-walkable")]
    static void CheckClientEntityWalkability(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        bool Walk(short type, uint flags = 2, int union = 0, byte previous = 0) =>
            T6ClientEntityWalkability.Evaluate(type, flags, union, previous);
        rig.Check(!Walk(1) && !Walk(1, 0), "client player type rejects walking even with invalid centity flag");
        rig.Check(Walk(6) && Walk(6, previous: 2), "mover byte unrelated bits preserve walking");
        rig.Check(!Walk(6, previous: 1) && Walk(6, 0, previous: 1), "CG_IsTurret requires valid bit2 and previous mover bit0");
        rig.Check(Walk(4, previous: 1), "previous mover byte is ignored for a nonmover next type");
        rig.Check(!Walk(16, union: 1) && Walk(16, union: 2), "actor union species one boundary");
        rig.Check(!Walk(0, union: 1) && !Walk(4, union: 1) && !Walk(6, 0, 1),
            "final union word read has no actor type or validity guard");
        rig.Check(Walk(-1) && Walk(0, union: -1), "signed type and union comparisons preserve source inequality");

        var game = rig.Game;
        uint attached = T6GameMemory.Ent(702), maskedParent = T6GameMemory.Ent(703);
        foreach (int slot in new[] { 702, 703 })
        {
            uint fixture = T6GameMemory.Ent(slot);
            game.mem.Clear(fixture, T6GameMemory.GENTITY_SIZE);
            game.mem.I32(fixture + GE.s_number) = slot;
            game.mem.U8(fixture + GE.r_inuse) = 1;
        }
        game.mem.U16(attached + GL.entityState_s.clientLinkInfo) = 704;
        game.mem.U16(maskedParent + GL.entityState_s.clientLinkInfo) = 1;
        game.mem.U32(maskedParent + GL.entityState_s.clientMask) = 1;
        rig.Check(!game.PresentationVisibleTo(attached, 0),
            "packet local-link exclusion traverses a client-masked ancestor in the shared candidate list");
        game.mem.I16(attached + GE.s_eType) = 4;
        rig.Check(game.PresentationVisibleTo(attached, 0), "missile keeps the original local-link exclusion exception");
        game.mem.U8(attached + GE.r_inuse) = 0;
        game.mem.U8(maskedParent + GE.r_inuse) = 0;
        uint ent = T6GameMemory.Ent(700);
        game.mem.Clear(ent, T6GameMemory.GENTITY_SIZE);
        game.mem.I32(ent + GE.s_number) = 700;
        game.mem.U8(ent + GE.r_inuse) = 1;
        game.mem.I16(ent + GE.s_eType) = 6;
        uint mover = ent + GE.s_lerp + GL.LerpEntityState.u + 28;
        uint species = ent + GE.s_lerp + GL.LerpEntityState.u + 4;
        game.mem.U8(mover) = 1;
        ServerSnapshot Snapshot(int time, byte[]? data = null, byte[]? ps = null, int flags = 0) => new()
        {
            ServerTime = time, SnapFlags = flags, PlayerState = ps ?? [], MatchState = [], ClientStates = [],
            Extensions = new Dictionary<string, byte[]> { [MovementEntityStateExtension] = data ?? game.BuildMovementEntityStates(0) }
        };
        var consumer = new T6MovementEntitySnapshot();
        byte[] initial = game.BuildMovementEntityStates(0);
        consumer.Snapshot(Snapshot(100, initial));
        rig.Check(!consumer.IsEntWalkable(700) && consumer.IsEntWalkable(1022),
            "actual producer carries mover metadata while zero world centity stays walkable");
        game.mem.U8(mover) = 0;
        Array.Clear(initial);
        rig.Check(!consumer.IsEntWalkable(700), "accepted movement cache is independent of packet and live server mutation");
        consumer.Snapshot(Snapshot(150));
        rig.Check(consumer.IsEntWalkable(700), "immediate snapshot transition uses new previous mover byte before replay");
        game.mem.U8(mover) = 1;
        game.mem.I32(ent + GL.gentity_t.useCount)++;
        consumer.Snapshot(Snapshot(200));
        rig.Check(!consumer.IsEntWalkable(700), "reused entity generation cannot retain the former mover flag");

        byte[] truncated = game.BuildMovementEntityStates(0)[..^1];
        bool rejected = false;
        try { consumer.Snapshot(Snapshot(250, truncated)); }
        catch (IOException) { rejected = true; }
        rig.Check(rejected && !consumer.IsEntWalkable(700), "partial packet rejection leaves accepted entity state unchanged");
        game.mem.U32(ent + GL.entityState_s.clientMask) = 1;
        rig.Check(!T6MovementEntitySnapshot.Decode(game.BuildMovementEntityStates(0)).Any(state => state.Slot == 700) &&
            T6MovementEntitySnapshot.Decode(game.BuildMovementEntityStates(1)).Any(state => state.Slot == 700),
            "movement producer honors the receiving client's exclusion mask");
        game.mem.U32(ent + GL.entityState_s.clientMask) = 0;
        game.mem.U8(ent + GE.r_svFlags) = 1;
        rig.Check(!T6MovementEntitySnapshot.Decode(game.BuildMovementEntityStates(0)).Any(state => state.Slot == 700),
            "SVF_NOCLIENT omits movement entity metadata");
        consumer.Snapshot(Snapshot(300));
        rig.Check(consumer.IsEntWalkable(700), "omitted mover loses centity valid bit so previous turret bit no longer excludes walking");
        game.mem.U8(ent + GE.r_svFlags) = 0;
        game.mem.I16(ent + GE.s_eType) = 0;
        game.mem.I32(species) = 1;
        consumer.Snapshot(Snapshot(350));
        game.mem.U8(ent + GE.r_inuse) = 0;
        consumer.Snapshot(Snapshot(400));
        rig.Check(!consumer.IsEntWalkable(700), "absent entity preserves next union read despite cleared valid bit");
        consumer.Reset();
        rig.Check(consumer.IsEntWalkable(700), "connection reset clears stale source entity fields");

        byte[] localPs = new byte[GL.playerState_s.Size];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(localPs.AsSpan(GL.playerState_s.clientNum), 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(localPs.AsSpan(GL.playerState_s.otherFlags), 2);
        consumer.Snapshot(Snapshot(450, ps: localPs));
        rig.Check(!consumer.IsEntWalkable(0), "local entity is reconstructed from received playerState despite SV local-slot omission");
        consumer.Snapshot(Snapshot(1, flags: 4));
        rig.Check(consumer.IsEntWalkable(0) && consumer.IsEntWalkable(700), "server restart bit resets client movement centities before publishing");

        using var duplicate = new MemoryStream();
        using (var writer = new BinaryWriter(duplicate, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(1); writer.Write(2);
            for (int i = 0; i < 2; ++i)
            {
                writer.Write(700); writer.Write(1); writer.Write(GL.entityState_s.Size);
                writer.Write(game.mem.Bytes(ent, GL.entityState_s.Size).ToArray());
            }
        }
        rejected = false;
        try { T6MovementEntitySnapshot.Decode(duplicate.ToArray()); }
        catch (InvalidDataException) { rejected = true; }
        rig.Check(rejected, "duplicate raw movement entity identities are rejected");
    }
}
