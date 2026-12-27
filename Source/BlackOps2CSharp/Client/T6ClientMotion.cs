using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// Independent cgame copies: a script query must never read mutable server entities.
internal sealed class T6ClientMotion
{
    internal readonly record struct Sample(int Generation, byte[] Image);
    Dictionary<int, Sample> previous = [], current = [];
    ServerSnapshot? admitted;
    int previousServerTime;
    byte[]? predictedPlayerState;

    internal void AdmitSnapshot(ServerSnapshot snapshot)
    {
        if (ReferenceEquals(snapshot, admitted)) return;
        if (!snapshot.Extensions.TryGetValue(T6ServerGame.MovementEntityStateExtension, out var bytes))
            throw new InvalidDataException("Client motion requires the entity-state snapshot extension.");
        var decoded = T6MovementEntitySnapshot.Decode(bytes).ToDictionary(state => state.Slot,
            state => new Sample(state.Generation, state.Image.ToArray()));
        bool reset = admitted == null || ((admitted.SnapFlags ^ snapshot.SnapFlags) & 4) != 0;
        initialOnly = admitted == null;
        var prior = new Dictionary<int, Sample>();
        foreach (var item in decoded)
            prior.Add(item.Key, !reset && current.TryGetValue(item.Key, out var old) &&
                old.Generation == item.Value.Generation ? old : item.Value);
        previousServerTime = admitted?.ServerTime ?? snapshot.ServerTime;
        foreach (var (slot, sample) in current)                                                  // CG_SetNextSnap's departed slots
            if (!decoded.ContainsKey(slot)) kept[slot] = sample.Image;
        foreach (int slot in decoded.Keys) kept.Remove(slot);
        previous = prior; current = decoded; admitted = snapshot;
    }

    /// <summary>CG_TransitionSnapshot (0049a210): each centity of nextSnap takes its nextState.lerp as prevState, so a held
    /// pair (no next snapshot yet) reads the same state on both sides.</summary>
    internal void Transition()
    {
        if (admitted is null || initialOnly) return;
        previous = new Dictionary<int, Sample>(current);
        previousServerTime = admitted.ServerTime;
    }

    // CG_SetInitialSnapshot stores the first snapshot without a transition: the centities' prevState is still zeroed.
    bool initialOnly;

    // The cg_entities slots of packet entities that left the snapshot (F-Z10C; the dedicated map's cg_snapshot_mp.cpp,
    // server addresses). CG_TransitionSnapshot (0049a210) copies nextState.lerp into prevState only for the entities of
    // the new cg.snap, and CG_SetNextSnap (0049a8d0) only CG_ShutdownEntity's (004989a0) a slot absent from the next one:
    // those clear pose / union words and, for a ragdoll or physics trajectory, prevState.pos / apos.trType, never the
    // trBase vectors. So a departed slot keeps the lerp state of the last snapshot that held it (the transition into that
    // snapshot wrote it) until the entity returns (ResetEntity_Internal) or CG_Init zeroes cg_entities (Clear).
    readonly Dictionary<int, byte[]> kept = [];

    // A word of centity.prevState (the LerpEntityState the entity had before the last transition; its own on the
    // transition that reset it).
    internal uint PreviousLerpWord(int number, int offset)
    {
        if (!current.ContainsKey(number) || !previous.TryGetValue(number, out var prior))
            throw new GscTrapException(0x007cb900, $"Client entity {number} has no admitted packet centity.");
        return initialOnly ? 0 : BinaryPrimitives.ReadUInt32LittleEndian(prior.Image.AsSpan(GL.entityState_s.lerp + offset));
    }

    /// <summary>A vector of cg_entities[number].prevState's LerpEntityState at <paramref name="offset"/> as the slot holds it:
    /// the admitted packet centity's (zeroed before the first transition), else the state a departed slot kept. False for
    /// a slot no snapshot filled since CG_Init (all zero). Vectors only: CG_ShutdownEntity may have zeroed a departed
    /// slot's trType words, which this owner does not model.</summary>
    internal bool TryCentPreviousVector(int number, int offset, out Vector3 vector)
    {
        if (current.ContainsKey(number) && previous.TryGetValue(number, out var prior))
        {
            vector = initialOnly ? Vector3.Zero : ReadVector(prior.Image, GL.entityState_s.lerp + offset);
            return true;
        }
        if (kept.TryGetValue(number, out var image))
        {
            vector = ReadVector(image, GL.entityState_s.lerp + offset);
            return true;
        }
        vector = Vector3.Zero;
        return false;
    }

    /// <summary>The slot holds both centity states of an admitted packet entity, so the trajectory reads below succeed.</summary>
    internal bool HasPacketCent(int number) => current.ContainsKey(number) && previous.ContainsKey(number);

    /// <summary>centity.prevState.pos of an admitted packet entity (zeroed before the first transition), for the
    /// readers that evaluate it themselves (AimTarget_CreateTarget).</summary>
    internal T6MissilePresentation.Trajectory PreviousPosTrajectory(int number)
    {
        if (!current.ContainsKey(number) || !previous.TryGetValue(number, out var prior))
            throw new GscTrapException(0x007922b0, $"Client entity {number} has no admitted packet centity.");
        return initialOnly ? default : ReadTrajectory(prior.Image);
    }

    /// <summary>centity.nextState.lerp.pos of an admitted packet entity.</summary>
    internal T6MissilePresentation.Trajectory NextPosTrajectory(int number) =>
        current.TryGetValue(number, out var next) ? ReadTrajectory(next.Image)
            : throw new GscTrapException(0x007922b0, $"Client entity {number} has no admitted packet centity.");

    // BG_EvaluateTrajectory of prevState.pos at the previous snapshot's time and of nextState.lerp.pos at the next one's
    // (CScrCmd_GetSpeed 007c2d5f..007c2d87).
    internal (Vector3 Previous, Vector3 Next) PacketPositions(int number, int previousTime, int nextTime, Func<string, float> gravity)
    {
        if (admitted == null || admitted.ServerTime != nextTime || previousServerTime != previousTime)
            throw new GscTrapException(0x007c2c30, "getspeed packet trajectories do not belong to the cgame snapshot time pair");
        if (!current.TryGetValue(number, out var next) || !previous.TryGetValue(number, out var prior))
            throw new GscTrapException(0x007c2c30, "getspeed has no admitted previous/current packet centity owner");
        return (T6MissilePresentation.Evaluate(ReadTrajectory(prior.Image), previousTime, gravity),
            T6MissilePresentation.Evaluate(ReadTrajectory(next.Image), nextTime, gravity));
    }

    internal void AdmitPrediction(byte[] playerState)
    {
        if (playerState.Length != GL.playerState_s.Size)
            throw new InvalidDataException("Invalid client motion prediction image size.");
        predictedPlayerState = playerState.ToArray();
    }

    internal void Clear()
    {
        previous.Clear(); current.Clear(); kept.Clear(); admitted = null; predictedPlayerState = null; previousServerTime = 0; initialOnly = false;
    }

    internal Vector3 PredictedVelocity => predictedPlayerState is { } image
        ? ReadVector(image, GL.playerState_s.velocity)
        : throw new GscTrapException(0x007ca990, "getvelocity has no admitted predicted playerState owner");

    internal Vector3 PacketVelocity(int number, int previousTime, int nextTime, Func<string, float> gravity)
    {
        if (admitted == null || admitted.ServerTime != nextTime || previousServerTime != previousTime)
            throw new GscTrapException(0x007ca990, "getvelocity packet trajectories do not belong to the cgame snapshot time pair");
        if (!current.TryGetValue(number, out var next) || !previous.TryGetValue(number, out var prior))
            throw new GscTrapException(0x007ca990, "getvelocity has no admitted previous/current packet centity owner");
        Vector3 a = T6MissilePresentation.Evaluate(ReadTrajectory(prior.Image), previousTime, gravity);
        Vector3 b = T6MissilePresentation.Evaluate(ReadTrajectory(next.Image), nextTime, gravity);
        return Difference(a, b, previousTime, nextTime);
    }

    // 007cab20..007cab5c: SUB is modulo32, then FILD with unsigned correction;
    // the 1000/delta scale remains x87 double until each output FSTP float.
    internal static Vector3 Difference(Vector3 previous, Vector3 next, int previousTime, int nextTime)
    {
        uint milliseconds = unchecked((uint)(nextTime - previousTime));
        if (milliseconds == 0) return Vector3.Zero;
        double scale = 1000.0 / milliseconds;
        float x = next.X - previous.X, y = next.Y - previous.Y, z = next.Z - previous.Z;
        return new((float)(x * scale), (float)(y * scale), (float)(z * scale));
    }

    internal static Vector3 ReadVector(byte[] image, int offset) => new(
        BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(offset))),
        BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(offset + 4))),
        BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(offset + 8))));

    static T6MissilePresentation.Trajectory ReadTrajectory(byte[] image)
    {
        int offset = GL.entityState_s.lerp + GL.LerpEntityState.pos;
        return new(image[offset], BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(offset + 4)),
            BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(offset + 8)),
            ReadVector(image, offset + 12), ReadVector(image, offset + 24));
    }
}
