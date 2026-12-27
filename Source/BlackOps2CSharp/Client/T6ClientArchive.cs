using System.Buffers.Binary;

namespace T6.Game;

// ============================================================================
// cl->clientArchive[256], the client's prediction history the retail server relies on when it leaves origin / velocity / vehicle out of a playerState
// delta (retail wire only; T6RetailWire.Enabled). Ports of, from the recomp (I:\github\BlackOps2):
//   CL_SavePredictedPlayerInformationForServerTime 004e6570  Game/Client/src/ClientCore/cl_parse.cpp:~1050 (stores when the previous entry has another serverTime)
//   CL_SavePredictedVehicleForServerTime           004e6770  cl_parse.cpp:~1090 (writes into the entry at clientArchiveIndex, i.e. the NEXT slot: retail quirk kept)
//   CL_GetClientArchiveIndexForServerTime          004e6670  cl_parse.cpp:100 (newest entry whose serverTime <= asked, within 256 steps back)
//   CL_GetPredictedPlayerInformationForServerTime  004e66c0  cl_parse.cpp:124 (origin, velocity, bobCycle, movementDir)
//   CL_GetPredictedVehicleForServerTime            004e6870  cl_parse.cpp:~170 (the whole PlayerVehicleState block members it lists)
// The callers: CL_WritePacket 004d7c40 (cl_input_mp.cpp:262, 293) through IT6UplinkPredictionSink, MSG_ReadDeltaPlayerstate through IT6PsPredictionSource.
// Note (recomp quirk, kept): after CL_SavePredictedPlayerInformationForServerTime the entry before clientArchiveIndex already holds the asked time, so the
// "CL_SavePredictedVehicleForServerTime" test in CL_WritePacket is false in practice and the vehicle archive stays at its initial state.
// ============================================================================

/// <summary>What the cgame's prediction holds at the moment CL_WritePacket stores the history (cl->cgameOrigin, cgameVelocity, cgameBobCycle, cgameMovementDir).</summary>
internal readonly record struct T6PredictedSample(float OriginX, float OriginY, float OriginZ, float VelocityX, float VelocityY, float VelocityZ, int BobCycle, int MovementDir);

internal sealed class T6ClientArchive : IT6UplinkPredictionSink, IT6PsPredictionSource
{
    public const int Size = 256;

    sealed class Entry
    {
        public int ServerTime;
        public T6PredictedSample Sample;
        public readonly byte[] Vehicle = new byte[GL.PlayerVehicleState.Size];
    }

    readonly Entry[] entries = new Entry[Size];
    int index;
    readonly Func<T6PredictedSample?> current;
    readonly Func<byte[]?>? currentVehicle;

    /// <param name="current">cl->cgameOrigin / cgameVelocity / cgameBobCycle / cgameMovementDir (null before the cgame predicted).</param>
    /// <param name="currentVehicle">cl->cgamePlayerVehState as a PlayerVehicleState image (84 bytes); null = no vehicle.</param>
    public T6ClientArchive(Func<T6PredictedSample?> current, Func<byte[]?>? currentVehicle = null)
    {
        this.current = current;
        this.currentVehicle = currentVehicle;
        for (int i = 0; i < Size; ++i)
            entries[i] = new Entry();
    }

    /// <summary>cl->clientArchiveIndex.</summary>
    public int Index => index;
    public int ServerTimeAt(int slot) => entries[slot & (Size - 1)].ServerTime;

    /// <summary>The gamestate clears clientActive_t (memset 0x8a7a0 at gameStateMarker): the history starts empty.</summary>
    public void Reset()
    {
        index = 0;
        foreach (Entry e in entries)
        {
            e.ServerTime = 0;
            e.Sample = default;
            Array.Clear(e.Vehicle);
        }
    }

    public void SavePredictedPlayer(int serverTime)
    {
        if (entries[(index + 0xff) & 0xff].ServerTime == serverTime)
            return;
        Entry e = entries[index];
        e.ServerTime = serverTime;
        e.Sample = current() ?? default;
        index = (index + 1) & 0xff;
    }

    public bool VehicleArchiveIsStale(int serverTime) => entries[(index + 0xff) & 0xff].ServerTime != serverTime;

    public void SavePredictedVehicle()
    {
        byte[]? vehicle = currentVehicle?.Invoke();
        Entry e = entries[index];
        if (vehicle is { Length: >= GL.PlayerVehicleState.Size })
            vehicle.AsSpan(0, GL.PlayerVehicleState.Size).CopyTo(e.Vehicle);
        else
            Array.Clear(e.Vehicle);
    }

    /// <summary>CL_GetClientArchiveIndexForServerTime 004e6670.</summary>
    public bool TryGetIndexForServerTime(int serverTime, out int result)
    {
        int at = index + 0xff;
        for (int steps = 0; steps <= 0xff; ++steps, --at)
        {
            int slot = at & 0xff;
            if (entries[slot].ServerTime <= serverTime)
            {
                result = slot;
                return true;
            }
        }
        result = 0;
        return false;
    }

    /// <summary>CL_GetPredictedPlayerInformationForServerTime 004e66c0: origin, velocity, bobCycle and movementDir into the playerState image.</summary>
    public bool GetPredictedPlayer(int serverTime, Span<byte> ps)
    {
        if (!TryGetIndexForServerTime(serverTime, out int slot))
            return false;
        T6PredictedSample s = entries[slot].Sample;
        BinaryPrimitives.WriteSingleLittleEndian(ps[GL.playerState_s.origin..], s.OriginX);
        BinaryPrimitives.WriteSingleLittleEndian(ps[(GL.playerState_s.origin + 4)..], s.OriginY);
        BinaryPrimitives.WriteSingleLittleEndian(ps[(GL.playerState_s.origin + 8)..], s.OriginZ);
        BinaryPrimitives.WriteSingleLittleEndian(ps[GL.playerState_s.velocity..], s.VelocityX);
        BinaryPrimitives.WriteSingleLittleEndian(ps[(GL.playerState_s.velocity + 4)..], s.VelocityY);
        BinaryPrimitives.WriteSingleLittleEndian(ps[(GL.playerState_s.velocity + 8)..], s.VelocityZ);
        BinaryPrimitives.WriteInt32LittleEndian(ps[GL.playerState_s.bobCycle..], s.BobCycle);
        BinaryPrimitives.WriteInt32LittleEndian(ps[GL.playerState_s.movementDir..], s.MovementDir);
        return true;
    }

    /// <summary>CL_GetPredictedVehicleForServerTime 004e6870: flags, origin, angles, velocity, angVelocity, tilt, tiltVelocity (the members the retail copy lists).</summary>
    public bool GetPredictedVehicle(int serverTime, Span<byte> vehicleState)
    {
        if (!TryGetIndexForServerTime(serverTime, out int slot))
            return false;
        byte[] v = entries[slot].Vehicle;
        Copy(v, vehicleState, GL.PlayerVehicleState.flags, 4);
        Copy(v, vehicleState, GL.PlayerVehicleState.origin, 12);
        Copy(v, vehicleState, GL.PlayerVehicleState.angles, 12);
        Copy(v, vehicleState, GL.PlayerVehicleState.velocity, 12);
        Copy(v, vehicleState, GL.PlayerVehicleState.angVelocity, 12);
        Copy(v, vehicleState, GL.PlayerVehicleState.tilt, 8);
        Copy(v, vehicleState, GL.PlayerVehicleState.tiltVelocity, 8);
        return true;
    }

    static void Copy(byte[] source, Span<byte> destination, int offset, int length) => source.AsSpan(offset, length).CopyTo(destination[offset..]);
}
