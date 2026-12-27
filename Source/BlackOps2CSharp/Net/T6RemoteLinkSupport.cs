using System.Buffers.Binary;

namespace T6.Game;

// ============================================================================
// Small pieces shared by the two ends of a remote client link (task A6): the delta base of a packet's first usercmd and a datagram that
// serves several address kinds.
//
// DEFAULT USERCMD (MSG_SetDefaultUserCmd, see Net/T6Uplink.cs): the first usercmd of an uplink packet is delta coded against a command
// built from the player state of the snapshot the client built it from; the client takes it from its newest snapshot, the server from the
// snapshot it sent with that message number (client_t.deltaMessage selects it, SV_UserMove 0068b0a0). Both ends must derive the SAME bytes.
// NOT RETAIL: the angles of the default command are zero here. Retail takes viewangles - delta_angles, but the server's snapshot writer
// does not send the player's OWN viewangles (the client rebuilds them from its usercmds, T6WireReceiver.OwnViewAngles), so the client's
// decoded playerState cannot supply them. Only members that are exact integers on the wire feed the base (the weapon and offhand weapon INDEX,
// the stance, pm_flags and other-flags bits SetDefault reads); the lean and weapon position members are quantised floats on the wire, so they are
// left out (the server's copy would differ from the client's decoded one) and the first command carries those buttons itself.
// ============================================================================

internal static class T6RemoteUplinkDefaults
{
    /// <summary>The delta base inputs of a playerState image (gclient_t.ps layout, as a snapshot carries it).</summary>
    public static T6UsercmdDefaultInputs FromPlayerState(ReadOnlySpan<byte> ps)
    {
        if (ps.Length < GL.playerState_s.fWeaponPosFrac + 4)
            return default;
        return new T6UsercmdDefaultInputs
        {
            Weapon = BinaryPrimitives.ReadUInt32LittleEndian(ps[GL.playerState_s.weapon..]) & 0xff,
            OffHandWeapon = BinaryPrimitives.ReadUInt32LittleEndian(ps[GL.playerState_s.offHandWeapon..]) & 0xff,
            MeleeChargeEnt = 0,
            OtherFlags = BinaryPrimitives.ReadUInt32LittleEndian(ps[GL.playerState_s.otherFlags..]) & 4,
            EFlags = BinaryPrimitives.ReadUInt32LittleEndian(ps[GL.playerState_s.eFlags..]) & 0xc,
            PmFlags = BinaryPrimitives.ReadUInt32LittleEndian(ps[GL.playerState_s.pm_flags..]) & 0x8000,
        };
    }

    /// <summary>
    /// The retail inputs of MSG_SetDefaultUserCmd 00672e00 (recomp Engine/src/Network/UserCommandCodec.cpp:346): the FULL weapon and off-hand weaponData, the
    /// melee charge entity (low 16 bits), viewangles and delta_angles (pitch, yaw), otherFlags, eFlags, leanf, fWeaponPosFrac and pm_flags of the playerState
    /// image of cl.snap.ps. <see cref="FromPlayerState"/> keeps only the bits the Ferrite server mirrors (angles and lean are zero there); a retail server
    /// derives its default from its own playerState (SV_UserMove 0068b0a0, sv_client_mp.cpp:2798), so every member counts.
    /// </summary>
    public static T6UsercmdDefaultInputs FromRetailPlayerState(ReadOnlySpan<byte> ps)
    {
        if (ps.Length < GL.playerState_s.Size)
            return default;
        return new T6UsercmdDefaultInputs
        {
            Weapon = BinaryPrimitives.ReadUInt32LittleEndian(ps[GL.playerState_s.weapon..]),
            OffHandWeapon = BinaryPrimitives.ReadUInt32LittleEndian(ps[GL.playerState_s.offHandWeapon..]),
            MeleeChargeEnt = BinaryPrimitives.ReadUInt16LittleEndian(ps[GL.playerState_s.meleeChargeEnt..]),
            ViewAnglesPitch = BinaryPrimitives.ReadSingleLittleEndian(ps[GL.playerState_s.viewangles..]),
            ViewAnglesYaw = BinaryPrimitives.ReadSingleLittleEndian(ps[(GL.playerState_s.viewangles + 4)..]),
            DeltaAnglesPitch = BinaryPrimitives.ReadSingleLittleEndian(ps[GL.playerState_s.delta_angles..]),
            DeltaAnglesYaw = BinaryPrimitives.ReadSingleLittleEndian(ps[(GL.playerState_s.delta_angles + 4)..]),
            OtherFlags = BinaryPrimitives.ReadUInt32LittleEndian(ps[GL.playerState_s.otherFlags..]),
            EFlags = BinaryPrimitives.ReadUInt32LittleEndian(ps[GL.playerState_s.eFlags..]),
            PmFlags = BinaryPrimitives.ReadUInt32LittleEndian(ps[GL.playerState_s.pm_flags..]),
            Leanf = BinaryPrimitives.ReadSingleLittleEndian(ps[GL.playerState_s.leanf..]),
            WeaponPosFrac = BinaryPrimitives.ReadSingleLittleEndian(ps[GL.playerState_s.fWeaponPosFrac..]),
        };
    }

    /// <summary>MSG_SetDefaultUserCmd over <paramref name="inputs"/>.</summary>
    public static void Fill(in T6UsercmdDefaultInputs inputs, Span<byte> cmd) => T6UsercmdWire.SetDefault(in inputs, cmd);
}

/// <summary>One <see cref="IT6Datagram"/> over several, by address kind: a send goes to the part that serves the destination's kind, a receive
/// drains the parts in turn. A listen host serves in-process clients and UDP clients through one T6NetServerEndpoint with it.</summary>
internal sealed class T6CompositeDatagram : IT6Datagram, IT6DatagramIdentity
{
    readonly (T6NetAddressKind Kind, IT6Datagram Part)[] parts;
    int next;

    public T6CompositeDatagram(params (T6NetAddressKind Kind, IT6Datagram Part)[] parts) => this.parts = parts;

    public bool Send(in T6NetAddress to, ReadOnlySpan<byte> data)
    {
        foreach (var (kind, part) in parts)
            if (kind == to.Kind)
                return part.Send(to, data);
        return false;
    }

    /// <summary>NOT RETAIL: the part that serves the destination's kind decides (a platform part carries less than a UDP one).</summary>
    public int MaxPayloadFor(in T6NetAddress to)
    {
        foreach (var (kind, part) in parts)
            if (kind == to.Kind)
                return part.MaxPayloadFor(to);
        return T6Netchan.PacketSize;
    }

    public int MaxPayload
    {
        get
        {
            int min = T6Netchan.PacketSize;
            foreach (var (_, part) in parts)
                min = Math.Min(min, part.MaxPayload);
            return min;
        }
    }

    /// <summary>The part of the peer's kind proves identities when it can (the platform part); the others never do.</summary>
    public bool TryGetVerifiedId(in T6NetAddress peer, out ulong id)
    {
        foreach (var (kind, part) in parts)
            if (kind == peer.Kind && part is IT6DatagramIdentity identity)
                return identity.TryGetVerifiedId(peer, out id);
        id = 0;
        return false;
    }

    public bool TryReceive(Span<byte> buffer, out int length, out T6NetAddress from)
    {
        for (int i = 0; i < parts.Length; ++i)
        {
            int at = (next + i) % parts.Length;
            if (parts[at].Part.TryReceive(buffer, out length, out from))
            {
                next = (at + 1) % parts.Length;
                return true;
            }
        }
        length = 0;
        from = default;
        return false;
    }
}
