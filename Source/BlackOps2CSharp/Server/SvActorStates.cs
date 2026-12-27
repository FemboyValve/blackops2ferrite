namespace T6.Game;

// The actor half of a snapshot (clientSnapshot_t.actors / numActors): every in-use actor's actorState_s, which
// Actor_UpdateActorInfo (t6zm 008f8d80) keeps inside actor_t at +0xd4 (actorIndex, entityNum, modelindex,
// attachModelIndex[6], attachTagIndex[6], attachIgnoreCollision, name[32], animScriptedAnim; 0x64 bytes). Retail sends
// them for each actor whose flags bit 0 is set, in actor order (t6zm 00893100, the snapshot's actor writer; t6mp
// SV_ArchiveSnapshot 00682f30 archives the same 0x19-dword records): no visibility filter applies to actors. The loopback
// transport carries the images as a lane-owned extension the client's CG_SetNextSnap actor loop decodes.
internal sealed partial class T6ServerGame
{
    internal const string ActorStateExtension = "t6.actor-states";
    internal const int ActorStateSize = 0x64;

    internal byte[] BuildActorStates(int localClient)
    {
        if ((uint)localClient >= T6GameMemory.MAX_CLIENTS)
            throw new ArgumentOutOfRangeException(nameof(localClient));
        BinaryWriter output = ExtensionWriter();
        MemoryStream bytes = extensionStream_;
        uint pool = LevelU32(GL.level_locals_t.actors);
        var actors = new List<uint>();
        for (uint i = 0; pool != 0 && i < GameObjectCount; ++i)
        {
            uint actor = pool + i * ActorSize;
            if ((mem.U32(actor) & 1) != 0) actors.Add(actor);
        }
        output.Write(actors.Count);
        foreach (uint actor in actors) output.Write(mem.Bytes(actor + 0xd4, ActorStateSize));
        return bytes.ToArray();
    }

    /// <summary>The actorState_s images of a snapshot, in the server's actor order.</summary>
    internal static IReadOnlyList<byte[]> DecodeActorStates(ServerSnapshot snapshot)
    {
        if (!snapshot.Extensions.TryGetValue(ActorStateExtension, out var bytes)) return [];
        using var reader = new BinaryReader(new MemoryStream(bytes, writable: false));
        int count = reader.ReadInt32();
        if ((uint)count > GameObjectCount) throw new InvalidDataException("Snapshot actor count exceeds the 32-actor pool.");
        var states = new byte[count][];
        for (int i = 0; i < count; ++i) states[i] = reader.ReadBytes(ActorStateSize);
        return states;
    }
}
