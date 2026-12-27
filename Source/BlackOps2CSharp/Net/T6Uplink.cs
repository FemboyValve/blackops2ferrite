using System.Buffers.Binary;
using System.Text;

namespace T6.Game;

// ============================================================================
// The retail uplink, client half: CL_WritePacket (t6mp 004d7c40, source Game/Client/src/ClientCore/cl_input_mp.cpp) and the stats upload
// (CL_CheckForResend 004ddb10's CA_SENDINGSTATS arm + CL_HighestPriorityStatPacket 004dda90, Game/Client/src/ClientCore/cl_main.cpp).
// The server half is Server/SvClientMessage.cs (SV_ExecuteClientMessage 0068b5a0, SV_UserMove 0068b0a0, SV_ClientCommand 0068ac90,
// SV_ProcessClientCommands 0068af70, SV_ReceiveStats [recomp] 00708550). Addresses are the recomp's function labels [recomp].
//
// The message (what Netchan_Transmit carries on the client -> server channel):
//   [serverId : byte][messageAcknowledge : long][reliableAcknowledge : long]            9 raw bytes (SV_PacketEvent reads them)
//   then, Huffman-compressed as one block (MSG_WriteBitsCompress marker byte + codes; MSG_ReadBitsCompress at SV_ExecuteClientMessage):
//     (clc_clientCommand = 2 : 3 bits, sequence : raw long, string)*      every unacknowledged client command, oldest first
//     clc_moveNoDelta = 1 / clc_move = 0 : 3 bits, count : raw byte,
//       count * MSG_WriteDeltaUsercmdKey (from = the previous command, the first from MSG_SetDefaultUserCmd(snap.ps)),
//       predicted origin (3 raw floats), predicted server time (raw long), vehicle bit (+ origin, fullPhysics bit, 9 longs)
//     clc_EOF = 3 : 3 bits
// key of the usercmd XOR = Com_HashKey(serverCommands[serverCommandSequence & 0x7f], 0x20) ^ checksumFeed ^ serverMessageSequence
// (the server: Com_HashKey(reliableCommandInfo[reliableAcknowledge & 0x7f].cmd, 0x20) ^ messageAcknowledge ^ sv.checksumFeed).
// There is no checksum check in retail: a wrong key decodes every usercmd field to garbage (the server's time and weapon filters are all
// that stops it). The redundancy is built in: a packet carries every command since the packet TWO sequences back (cl_packetdup is not a
// dvar in this build: outPackets[(outgoingSequence - 2) & mask].p_cmdNumber), at most 32.
//
// NOT RETAIL: the raw longs are written little-endian (the retail BigLong of this build is the identity: the server reads them with
// MSG_ReadLong); a CA_SENDINGSTATS packet's LiveStats_CompressStats is not modelled (the caller supplies the 0xc400-byte buffer and
// the packet count); the netchan transmit is the caller's (WritePacket returns the wire bytes).
// ============================================================================

/// <summary>MD5-free retail string hash: Com_HashKey 006fab10.</summary>
internal static class T6ComHash
{
    /// <summary>Com_HashKey(string, maxlen): sum of (0x77 + i) * (signed char) up to maxlen / NUL, then two xor-shift folds. null = 0.</summary>
    public static int HashKey(string? text, int maxLen)
    {
        if (text is null)
            return 0;
        uint h = 0;
        int n = Math.Min(maxLen, text.Length);
        for (int i = 0; i < n; ++i)
        {
            char c = text[i];
            if (c == 0)
                break;
            h += (uint)((0x77 + i) * (sbyte)(byte)(c < 256 ? c : '?'));
        }
        return ((int)(((int)h >> 10) ^ (int)h) >> 10) ^ (int)h;
    }

    /// <summary>The usercmd XOR key of a packet (both sides compute it from the same three values).</summary>
    public static int UsercmdKey(string? serverCommand, int checksumFeed, int messageSequence) =>
        HashKey(serverCommand, 0x20) ^ checksumFeed ^ messageSequence;
}

/// <summary>The members of the playerState_s that MSG_SetDefaultUserCmd 00672e00 (UserCommandCodec::SetDefault) reads.</summary>
internal struct T6UsercmdDefaultInputs
{
    public uint Weapon, OffHandWeapon;
    public int MeleeChargeEnt;
    public float ViewAnglesPitch, ViewAnglesYaw, DeltaAnglesPitch, DeltaAnglesYaw;
    public uint OtherFlags, EFlags, PmFlags;
    public float Leanf, WeaponPosFrac;
}

/// <summary>The port's T6UserCmd (the t6mp 0x3c layout) &lt;-&gt; the retail wire image (usercmd_s, 0x44 bytes, the layout of GL.usercmd_s).</summary>
internal static class T6UsercmdWire
{
    public const int Size = GL.usercmd_s.Size;

    /// <summary>Encode: members the port does not model (upmove, pitchmove, yawmove, the Wii U members) are zero.</summary>
    public static void ToBytes(T6UserCmd c, Span<byte> d)
    {
        d[..Size].Clear();
        BinaryPrimitives.WriteInt32LittleEndian(d[GL.usercmd_s.serverTime..], c.ServerTime);
        BinaryPrimitives.WriteUInt32LittleEndian(d[GL.usercmd_s.button_bits..], c.ButtonBits0);
        BinaryPrimitives.WriteUInt32LittleEndian(d[(GL.usercmd_s.button_bits + 4)..], c.ButtonBits1);
        BinaryPrimitives.WriteInt32LittleEndian(d[GL.usercmd_s.angles..], c.AnglesPitch);
        BinaryPrimitives.WriteInt32LittleEndian(d[(GL.usercmd_s.angles + 4)..], c.AnglesYaw);
        BinaryPrimitives.WriteInt32LittleEndian(d[(GL.usercmd_s.angles + 8)..], c.AnglesRoll);
        BinaryPrimitives.WriteUInt32LittleEndian(d[GL.usercmd_s.weapon..], c.WeaponData);
        BinaryPrimitives.WriteUInt32LittleEndian(d[GL.usercmd_s.offHandWeapon..], c.OffHandWeapon);
        BinaryPrimitives.WriteUInt32LittleEndian(d[GL.usercmd_s.lastWeaponAltModeSwitch..], c.LastWeaponAltModeSwitch);
        d[GL.usercmd_s.forwardmove] = (byte)c.Forwardmove;
        d[GL.usercmd_s.rightmove] = (byte)c.Rightmove;
        BinaryPrimitives.WriteInt16LittleEndian(d[GL.usercmd_s.meleeChargeEnt..], (short)c.MeleeChargeEnt);
        d[GL.usercmd_s.meleeChargeDist] = (byte)c.MeleeChargeDist;
        // t6mp's field18 (+0x30) is the recomp's field18_0x38 (usercmd_s of the recomp's Engine/Include): the damage kick shorts.
        BinaryPrimitives.WriteInt16LittleEndian(d[GL.usercmd_s.field18_0x38..], c.DamageKickPitch);
        BinaryPrimitives.WriteInt16LittleEndian(d[(GL.usercmd_s.field18_0x38 + 2)..], c.DamageKickRoll);
        d[GL.usercmd_s.selectedLocation] = (byte)c.SelectedLocationX;
        d[GL.usercmd_s.selectedLocation + 1] = (byte)c.SelectedLocationY;
        d[GL.usercmd_s.selectedYaw] = c.SelectedYaw;
        BinaryPrimitives.WriteInt16LittleEndian(d[GL.usercmd_s.airburstMarkDistance..], (short)c.AirburstMarkDistance);
        BinaryPrimitives.WriteInt16LittleEndian(d[GL.usercmd_s.lastInput..], (short)c.LastInput);
    }

    /// <summary>Decode into an existing command (no allocation).</summary>
    public static void FromBytes(ReadOnlySpan<byte> d, T6UserCmd c)
    {
        c.ServerTime = BinaryPrimitives.ReadInt32LittleEndian(d[GL.usercmd_s.serverTime..]);
        c.ButtonBits0 = BinaryPrimitives.ReadUInt32LittleEndian(d[GL.usercmd_s.button_bits..]);
        c.ButtonBits1 = BinaryPrimitives.ReadUInt32LittleEndian(d[(GL.usercmd_s.button_bits + 4)..]);
        c.AnglesPitch = BinaryPrimitives.ReadInt32LittleEndian(d[GL.usercmd_s.angles..]);
        c.AnglesYaw = BinaryPrimitives.ReadInt32LittleEndian(d[(GL.usercmd_s.angles + 4)..]);
        c.AnglesRoll = BinaryPrimitives.ReadInt32LittleEndian(d[(GL.usercmd_s.angles + 8)..]);
        c.WeaponData = BinaryPrimitives.ReadUInt32LittleEndian(d[GL.usercmd_s.weapon..]);
        c.OffHandWeapon = BinaryPrimitives.ReadUInt32LittleEndian(d[GL.usercmd_s.offHandWeapon..]);
        c.LastWeaponAltModeSwitch = BinaryPrimitives.ReadUInt32LittleEndian(d[GL.usercmd_s.lastWeaponAltModeSwitch..]);
        c.Forwardmove = (sbyte)d[GL.usercmd_s.forwardmove];
        c.Rightmove = (sbyte)d[GL.usercmd_s.rightmove];
        c.MeleeChargeEnt = BinaryPrimitives.ReadUInt16LittleEndian(d[GL.usercmd_s.meleeChargeEnt..]);
        c.MeleeChargeDist = d[GL.usercmd_s.meleeChargeDist];
        c.DamageKickPitch = BinaryPrimitives.ReadInt16LittleEndian(d[GL.usercmd_s.field18_0x38..]);
        c.DamageKickRoll = BinaryPrimitives.ReadInt16LittleEndian(d[(GL.usercmd_s.field18_0x38 + 2)..]);
        c.SelectedLocationX = (sbyte)d[GL.usercmd_s.selectedLocation];
        c.SelectedLocationY = (sbyte)d[GL.usercmd_s.selectedLocation + 1];
        c.SelectedYaw = d[GL.usercmd_s.selectedYaw];
        c.AirburstMarkDistance = BinaryPrimitives.ReadInt16LittleEndian(d[GL.usercmd_s.airburstMarkDistance..]);
        c.LastInput = BinaryPrimitives.ReadUInt16LittleEndian(d[GL.usercmd_s.lastInput..]);
    }

    /// <summary>MSG_SetDefaultUserCmd 00672e00 (UserCommandCodec::SetDefault): zero, the ps weapons / melee charge entity / view angles (view - delta)
    /// * 0x43360b61 &amp; 0xffff, and when otherFlags bit 2 is set the stance / lean / weapon position / pm_flags 0x8000 button bits.</summary>
    public static void SetDefault(in T6UsercmdDefaultInputs ps, Span<byte> cmd)
    {
        cmd[..Size].Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(cmd[GL.usercmd_s.weapon..], ps.Weapon);
        BinaryPrimitives.WriteUInt32LittleEndian(cmd[GL.usercmd_s.offHandWeapon..], ps.OffHandWeapon);
        BinaryPrimitives.WriteUInt16LittleEndian(cmd[GL.usercmd_s.meleeChargeEnt..], (ushort)ps.MeleeChargeEnt);
        BinaryPrimitives.WriteInt32LittleEndian(cmd[GL.usercmd_s.angles..], EncodeAngle(ps.ViewAnglesPitch, ps.DeltaAnglesPitch));
        BinaryPrimitives.WriteInt32LittleEndian(cmd[(GL.usercmd_s.angles + 4)..], EncodeAngle(ps.ViewAnglesYaw, ps.DeltaAnglesYaw));
        if ((ps.OtherFlags & 4) == 0)
            return;
        uint b0 = 0;
        if ((ps.EFlags & 8) != 0) b0 |= 0x800000;
        else if ((ps.EFlags & 4) != 0) b0 |= 0x400000;
        if (ps.Leanf > 0f) b0 |= 0x01000000;
        else if (ps.Leanf < 0f) b0 |= 0x02000000;
        if (ps.WeaponPosFrac != 0f || float.IsNaN(ps.WeaponPosFrac)) b0 |= 0x100000;
        if ((ps.PmFlags & 0x8000) != 0) b0 |= 0x40000000;
        BinaryPrimitives.WriteUInt32LittleEndian(cmd[GL.usercmd_s.button_bits..], b0);
    }

    static int EncodeAngle(float view, float delta) => T6PmoveMath.Cvttss2si((view - delta) * T6MsgMath.Angle16Scale) & 0xffff;
}

/// <summary>cl.cgamePlayerVehState as CL_WritePacket sends it (entity 0x3ff = not in a vehicle).</summary>
internal sealed class T6UplinkVehicle
{
    public int Entity = 0x3ff;
    public float OriginX, OriginY, OriginZ;
    public bool FullPhysics;
    public float AnglesX, AnglesY, AnglesZ, VelocityX, VelocityY, VelocityZ, AngVelocityX, AngVelocityY, AngVelocityZ;
}

/// <summary>The client's prediction history hooks CL_WritePacket calls (CL_SavePredictedPlayerInformationForServerTime / CL_SavePredictedVehicleForServerTime):
/// the archive entry the server's ClientArchive reply is matched against.</summary>
internal interface IT6UplinkPredictionSink
{
    /// <summary>CL_SavePredictedPlayerInformationForServerTime(cl, cgamePredictedDataServerTime), after the predicted origin was written.</summary>
    void SavePredictedPlayer(int serverTime);
    /// <summary>clientArchive[(clientArchiveIndex + 0xff) &amp; 0xff].serverTime != serverTime.</summary>
    bool VehicleArchiveIsStale(int serverTime);
    /// <summary>CL_SavePredictedVehicleForServerTime(cl, &amp;cgamePlayerVehState).</summary>
    void SavePredictedVehicle();
}

/// <summary>CL_WritePacket's client state (the clientActive_t / clientConnection_t members it reads) and the writer.</summary>
internal sealed class T6UplinkClient
{
    public const int CommandBackup = 128, PacketBackup = 32, ReliableBackup = 128, MaxPacketUsercmds = 32, HeaderSize = 9;
    public const int MessageSize = 0x800;
    public const int MaxCommandChars = 1024;

    // ---- connection state the server's messages set
    /// <summary>cl.serverId (the byte the server's gamestate gave).</summary>
    public int ServerId;
    /// <summary>clc.serverMessageSequence: the sequence of the last server message received (the server's messageAcknowledge).</summary>
    public int ServerMessageSequence;
    /// <summary>clc.serverCommandSequence: the last server command received (the server's reliableAcknowledge).</summary>
    public int ServerCommandSequence;
    /// <summary>clc.checksumFeed (from the gamestate).</summary>
    public int ChecksumFeed;
    /// <summary>clc.reliableCommands.acknowledge: the last client command the server acknowledged (set from the server message header).</summary>
    public int ReliableAcknowledge;
    /// <summary>The packet redundancy: a packet carries the commands since the packet this many sequences back (retail: 2).</summary>
    public int PacketDup = 2;

    // ---- snapshot / prediction state
    public bool NoDelta, SnapshotValid;
    public int SnapshotMessageNum;
    /// <summary>(cgArray->predictedPlayerState.eFlags2 &gt;&gt; 0x12) &amp; 1: forceSendAngles of MSG_WriteDeltaUsercmdKey.</summary>
    public bool ForceSendAngles;
    public float CgameOriginX, CgameOriginY, CgameOriginZ;
    public int PredictedDataServerTime;
    public readonly T6UplinkVehicle Vehicle = new();
    public IT6UplinkPredictionSink? Prediction;
    public IT6UsercmdWeaponInfo Weapons = T6NoMeleeUsercmdWeapons.Instance;
    /// <summary>MSG_SetDefaultUserCmd(&amp;snap.ps, &amp;nullcmd): fills the 68-byte command the first usercmd of a packet is a delta from.</summary>
    public Action<Span<byte>>? DefaultCommand;

    // ---- rings
    readonly string?[] serverCommands = new string?[ReliableBackup];
    readonly string?[] reliableCommands = new string?[ReliableBackup];
    int reliableSequence;
    readonly byte[] cmds = new byte[CommandBackup * T6UsercmdWire.Size];
    int cmdNumber;
    readonly int[] outCmdNumber = new int[PacketBackup], outServerTime = new int[PacketBackup], outRealTime = new int[PacketBackup];

    // ---- statistics
    public int PacketsWritten, CommandsWritten, UsercmdsWritten, Overflows;

    readonly T6Msg msg = new();
    readonly byte[] buffer = new byte[MessageSize];
    readonly byte[] nullCmd = new byte[T6UsercmdWire.Size];

    public int CmdNumber => cmdNumber;
    public int ReliableSequence => reliableSequence;

    /// <summary>The server command text at a sequence (the key of the usercmd XOR hashes serverCommands[serverCommandSequence &amp; 0x7f]).</summary>
    public void SetServerCommand(int sequence, string? text) => serverCommands[sequence & (ReliableBackup - 1)] = text;

    /// <summary>CL_AddReliableCommand: false when 128 commands are unacknowledged (retail Com_Error "Client command overflow").</summary>
    public bool AddReliableCommand(string text)
    {
        if (reliableSequence - ReliableAcknowledge >= ReliableBackup)
            return false;
        ++reliableSequence;
        reliableCommands[reliableSequence & (ReliableBackup - 1)] = text;
        return true;
    }

    /// <summary>The client's command number after CL_CreateNewCommands: stores the command in the ring (cl->cmds[cmdNumber &amp; 0x7f]).</summary>
    public int AddUserCmd(T6UserCmd cmd)
    {
        ++cmdNumber;
        T6UsercmdWire.ToBytes(cmd, cmds.AsSpan((cmdNumber & (CommandBackup - 1)) * T6UsercmdWire.Size, T6UsercmdWire.Size));
        return cmdNumber;
    }

    /// <summary>The usercmds written so far are not repeated by later packets (a packet carries the commands since the packet <see cref="PacketDup"/> sequences back):
    /// a connection handed to the next cgame (a level change) must not enter the client into the new level's world with the old cgame's last commands while the
    /// new level still loads.</summary>
    public void ForgetUsercmds() => Array.Fill(outCmdNumber, cmdNumber);

    /// <summary>The same with an already encoded 68-byte command.</summary>
    public int AddUserCmdBytes(ReadOnlySpan<byte> wireCmd)
    {
        ++cmdNumber;
        wireCmd[..T6UsercmdWire.Size].CopyTo(cmds.AsSpan((cmdNumber & (CommandBackup - 1)) * T6UsercmdWire.Size, T6UsercmdWire.Size));
        return cmdNumber;
    }

    static void WriteString(T6Msg m, string s)
    {
        int len = s.IndexOf('\0');
        if (len < 0) len = s.Length;
        if (len >= MaxCommandChars) // MSG_WriteString: "MAX_STRING_CHARS" warning, an empty string goes out
        {
            m.WriteByte(0);
            return;
        }
        for (int i = 0; i < len; ++i)
        {
            char c = s[i];
            m.WriteByte(c == 0x92 ? '\'' : c < 256 ? c : '?');
        }
        m.WriteByte(0);
    }

    /// <summary>
    /// CL_WritePacket 004d7c40: writes the uplink message for <paramref name="outgoingSequence"/> (netchan.outgoingSequence of the packet about to be sent)
    /// into <paramref name="wire"/> (at least <see cref="MessageSize"/> + 2 bytes) and returns its length, or -1 when the message overflowed
    /// (retail Com_Error: the caller disconnects). The caller hands the bytes to Netchan_Transmit.
    /// </summary>
    public int WritePacket(int outgoingSequence, int realTime, Span<byte> wire)
    {
        T6Msg m = msg;
        m.Init(buffer, MessageSize);
        Span<byte> from = nullCmd;
        if (DefaultCommand is not null) DefaultCommand(from); else from.Clear();
        int lastServerTime = BinaryPrimitives.ReadInt32LittleEndian(from);

        m.WriteByte(ServerId);
        m.WriteLong(ServerMessageSequence);
        m.WriteLong(ServerCommandSequence);
        for (int seq = ReliableAcknowledge + 1; seq <= reliableSequence; ++seq)
        {
            m.WriteBits(2, 3); // clc_clientCommand
            m.WriteLong(seq);
            WriteString(m, reliableCommands[seq & (ReliableBackup - 1)] ?? "");
            ++CommandsWritten;
        }

        int count = cmdNumber - outCmdNumber[(outgoingSequence - PacketDup) & (PacketBackup - 1)];
        if (count > MaxPacketUsercmds)
            count = MaxPacketUsercmds;
        if (count > 0)
        {
            bool noDelta = NoDelta || !SnapshotValid || ServerMessageSequence != SnapshotMessageNum;
            m.WriteBits(noDelta ? 1 : 0, 3); // clc_moveNoDelta : clc_move
            m.WriteByte(count);
            int key = T6ComHash.UsercmdKey(serverCommands[ServerCommandSequence & (ReliableBackup - 1)], ChecksumFeed, ServerMessageSequence);
            for (int i = 0; i < count; ++i)
            {
                int index = ((i - count) + 1 + cmdNumber) & (CommandBackup - 1);
                ReadOnlySpan<byte> to = cmds.AsSpan(index * T6UsercmdWire.Size, T6UsercmdWire.Size);
                T6MsgDelta.WriteDeltaUsercmdKey(m, key, from, to, ForceSendAngles, Weapons);
                lastServerTime = BinaryPrimitives.ReadInt32LittleEndian(to);
                // the next delta is from this command (copy: the ring slot may be overwritten, `from` must stay valid)
                to.CopyTo(nullCmd);
                from = nullCmd;
                ++UsercmdsWritten;
            }
            m.WriteLong(BitConverter.SingleToInt32Bits(CgameOriginX));
            m.WriteLong(BitConverter.SingleToInt32Bits(CgameOriginY));
            m.WriteLong(BitConverter.SingleToInt32Bits(CgameOriginZ));
            m.WriteLong(PredictedDataServerTime);
            Prediction?.SavePredictedPlayer(PredictedDataServerTime);
            WriteVehicle(m);
            if (Prediction?.VehicleArchiveIsStale(PredictedDataServerTime) == true)
                Prediction.SavePredictedVehicle();
        }
        m.WriteBits(3, 3); // clc_EOF

        if (m.Overflowed || m.CurSize > MessageSize)
        {
            ++Overflows;
            return -1;
        }
        // 9 raw header bytes, the rest MSG_WriteBitsCompress(false, ...)
        buffer.AsSpan(0, HeaderSize).CopyTo(wire);
        int packed = T6MsgHuffman.Compress(buffer.AsSpan(HeaderSize, m.CurSize - HeaderSize), wire[HeaderSize..]);

        int slot = outgoingSequence & (PacketBackup - 1);
        outRealTime[slot] = realTime;
        outServerTime[slot] = lastServerTime;
        outCmdNumber[slot] = cmdNumber;
        ++PacketsWritten;
        return HeaderSize + packed;
    }

    void WriteVehicle(T6Msg m)
    {
        T6UplinkVehicle v = Vehicle;
        if (v.Entity == 0x3ff)
        {
            m.WriteBit0();
            return;
        }
        m.WriteBit1();
        m.WriteLong(BitConverter.SingleToInt32Bits(v.OriginX));
        m.WriteLong(BitConverter.SingleToInt32Bits(v.OriginY));
        m.WriteLong(BitConverter.SingleToInt32Bits(v.OriginZ));
        if (!v.FullPhysics)
        {
            m.WriteBit0();
            return;
        }
        m.WriteBit1();
        m.WriteLong(BitConverter.SingleToInt32Bits(v.AnglesX));
        m.WriteLong(BitConverter.SingleToInt32Bits(v.AnglesY));
        m.WriteLong(BitConverter.SingleToInt32Bits(v.AnglesZ));
        m.WriteLong(BitConverter.SingleToInt32Bits(v.VelocityX));
        m.WriteLong(BitConverter.SingleToInt32Bits(v.VelocityY));
        m.WriteLong(BitConverter.SingleToInt32Bits(v.VelocityZ));
        m.WriteLong(BitConverter.SingleToInt32Bits(v.AngVelocityX));
        m.WriteLong(BitConverter.SingleToInt32Bits(v.AngVelocityY));
        m.WriteLong(BitConverter.SingleToInt32Bits(v.AngVelocityZ));
    }
}

/// <summary>
/// The client's stats upload (CA_SENDINGSTATS): the connectionless "stats" packets of CL_CheckForResend 004ddb10 and the "statresponse" reply.
/// Packet = "stats\0" [qport : short][packet : byte][count : byte][min(0xc400 - packet * 0x4c8, 0x4c8) bytes]; sent every 100 ms (the oldest
/// unacknowledged packet first, a never sent one before that: CL_HighestPriorityStatPacket 004dda90); the server answers every accepted packet with
/// "statresponse %lld" = the bitmask of the packets it still misses, and the upload ends when that is 0.
/// Ferrite path: <see cref="Begin"/> takes the buffer as the compressed stats image. Retail wire: <see cref="BeginCompressed"/> with the output of T6LiveStats.CompressStats (Net/T6RetailConnect.cs).
/// </summary>
internal sealed class T6StatsUplinkClient
{
    public const int PacketSize = 0x4c8, BufferSize = 0xc400, MaxPackets = 0x29, ResendIntervalMs = 100;

    readonly byte[] buffer = new byte[BufferSize];
    readonly int[] sendTime = new int[MaxPackets];
    int packetCount;
    int lastPacketSentTime = -9999;

    /// <summary>clc.statPacketsToSend.</summary>
    public ulong ToSend { get; private set; }
    public bool Active { get; private set; }
    public bool Done => Active && ToSend == 0;
    /// <summary>The stats pass's clc->lastPacketSentTime (the connection copies it into the netchan gate's clock: retail has ONE variable).</summary>
    public int LastPacketSentTime => lastPacketSentTime;
    public int PacketsSent;

    /// <summary>The "requeststats" arm / the connect arm: memset(statPacketSendTime, 0, 0xa4), statPacketsToSend = 0x1ff:ffffffff.</summary>
    /// <summary>NOT RETAIL: a platform link sends <see cref="Burst"/> packets per pass every <see cref="IntervalMs"/> (retail: one per 100 ms, so the 41 packets of a full image take 4 s) and resends a packet only after <see cref="ResendAfterMs"/>.</summary>
    public int Burst = 1, IntervalMs = ResendIntervalMs, ResendAfterMs;
    /// <summary>NOT RETAIL, diagnostics: progress of the upload.</summary>
    public Action<string>? Log;
    /// <summary>Retail wire: the "statresponse" arm sets lastPacketSentTime = -9999 (recomp CIL_library/source_part28.cpp:742), so the next pass sends at once instead of
    /// waiting out the 100 ms. Off (Ferrite path) the pacing is unchanged.</summary>
    public bool ResetPacingOnResponse;

    public void Begin(ReadOnlySpan<byte> stats, int numCompressedPackets)
    {
        buffer.AsSpan().Clear();
        stats[..Math.Min(stats.Length, BufferSize)].CopyTo(buffer);
        packetCount = Math.Clamp(numCompressedPackets, 0, MaxPackets);
        Array.Clear(sendTime);
        ToSend = 0x1ffUL << 32 | 0xffffffffUL;
        lastPacketSentTime = -9999;
        Active = true;
    }

    /// <summary>The retail upload: <paramref name="compressedStats"/> is LiveStats_CompressStats' output (<paramref name="length"/> valid bytes of the 0xc400 buffer), the
    /// packet count is its return value (length + 0x4c8) / 0x4c8 (cl_main.cpp:303..309). The bytes after <paramref name="length"/> inside the last packet are uninitialised stack in
    /// retail (the server's inflate ignores them); here they are zero.</summary>
    public void BeginCompressed(ReadOnlySpan<byte> compressedStats, int length)
    {
        length = Math.Clamp(length, 0, Math.Min(compressedStats.Length, BufferSize));
        Begin(compressedStats[..length], (length + PacketSize) / PacketSize);
    }

    /// <summary>CL_HighestPriorityStatPacket: a packet never sent, else the one sent longest ago; -1 when none is wanted.</summary>
    public int HighestPriorityPacket(int realTime)
    {
        int best = -1, oldest = realTime;
        for (int i = 0; i < packetCount; ++i)
        {
            if ((ToSend & (1UL << i)) == 0)
                continue;
            if (sendTime[i] == 0)
                return i;
            if (sendTime[i] < oldest && realTime - sendTime[i] >= ResendAfterMs)
            {
                oldest = sendTime[i];
                best = i;
            }
        }
        return best;
    }

    /// <summary>The next "stats" packet if one is due (100 ms since the last send): the connectionless payload (after the 0xffffffff marker) written into
    /// <paramref name="payload"/> (at least 6 + 4 + <see cref="PacketSize"/> bytes). Returns its length, 0 when nothing is due.</summary>
    public int BuildPacket(int realTime, int qport, Span<byte> payload, bool continuation = false)
    {
        if (!Active || (!continuation && realTime - lastPacketSentTime < IntervalMs))
            return 0;
        int packet = HighestPriorityPacket(realTime);
        if (packet < 0)
        {
            // retail writes packet -1 (a 0xff byte) and a garbage slice (the server ignores it) and still stamps clc->lastPacketSentTime
            // (cl_main.cpp:325), which also holds back CL_ReadyToSendPacket; nothing is sent here, the stamp is kept.
            lastPacketSentTime = realTime;
            return 0;
        }
        int at = 0;
        "stats"u8.CopyTo(payload);
        at = 5;
        payload[at++] = 0;
        BinaryPrimitives.WriteInt16LittleEndian(payload[at..], (short)qport);
        at += 2;
        payload[at++] = (byte)packet;
        payload[at++] = (byte)packetCount;
        int size = Math.Min(BufferSize - packet * PacketSize, PacketSize);
        buffer.AsSpan(packet * PacketSize, size).CopyTo(payload[at..]);
        at += size;
        sendTime[packet] = realTime == 0 ? 1 : realTime; // 0 means "never sent"
        lastPacketSentTime = realTime;
        Log?.Invoke($"T6 stats upload: sent packet {packet}/{packetCount} ({size} bytes, {PacketsSent + 1} sent, missing mask 0x{ToSend:x})\n");
        ++PacketsSent;
        return at;
    }

    /// <summary>The "statresponse %lld" reply (the text after the command word): statPacketsToSend = the value; 0 ends the upload (CA_CONNECTED).</summary>
    public bool OnStatResponse(ReadOnlySpan<char> argument)
    {
        // retail: _atoi64(Cmd_Argv(1)) (source_part28.cpp:~724): the FIRST token only; anything after it (a trailing newline, a second word) is not part of the number.
        argument = argument.Trim();
        int tokenEnd = argument.IndexOfAny(new[] { ' ', '\t', '\n', '\r' });
        if (tokenEnd >= 0)
            argument = argument[..tokenEnd];
        if (!Active || !long.TryParse(argument, out long value))
            return false;
        ToSend = value == 0 ? 0 : ((ulong)value & 0x1ff_ffffffffUL);
        if (ResetPacingOnResponse)
            lastPacketSentTime = -9999;
        Log?.Invoke($"T6 stats upload: statresponse, still missing 0x{ToSend:x}\n");
        return true;
    }
}
