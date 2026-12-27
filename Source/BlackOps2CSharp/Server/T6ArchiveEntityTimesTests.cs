using System.Buffers.Binary;

namespace T6.Game;

internal static class T6ArchiveEntityTimesTests
{
    [HudSuite("archive-entity-time")]
    static void RetimeImages(T6HudRig rig)
    {
        int[] fields = [0x10, 0x34, 0x80, 0x54];
        // Complete-image vectors also run unchanged in archived_entity_time_client_oracle.py.
        foreach (short type in new short[] { 0, 1, 2, 4, 0x12, 0x60, 0x61, 0x62 })
        foreach (var (values, delta) in new (uint[], int)[]
        {
            ([100, 200, 300, 400], 1500), ([0, 0, 0, 0], 1500),
            ([100, 0, 300, 400], -50), ([0x7ffffff0, 0xfffffff0, 300, 400], 100),
        })
        {
            byte[] actual = Enumerable.Repeat((byte)0xa5, GL.entityState_s.Size).ToArray();
            BinaryPrimitives.WriteInt16LittleEndian(actual.AsSpan(0xd8), type);
            for (int i = 0; i < fields.Length; ++i)
                BinaryPrimitives.WriteUInt32LittleEndian(actual.AsSpan(fields[i]), values[i]);
            byte[] expected = actual.ToArray();
            for (int i = 0; i < fields.Length; ++i)
                if (values[i] != 0 && (i != 3 || type is 0 or 4 or 0x61))
                    BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(fields[i]), unchecked(values[i] + (uint)delta));
            T6ArchiveEntityTimes.Retime(actual, delta);
            rig.Check(actual.SequenceEqual(expected), $"native00890960 full entity image type={type} delta={delta}");
        }

        byte[] Image(int slot, short type, int begin)
        {
            var image = new byte[GL.entityState_s.Size];
            BinaryPrimitives.WriteInt32LittleEndian(image, slot);
            BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), type);
            foreach (int field in fields) BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(field), begin);
            return image;
        }
        byte[] parent = Image(10, 0, 100), child = Image(11, 4, 200);
        BinaryPrimitives.WriteUInt16LittleEndian(child.AsSpan(GL.entityState_s.clientLinkInfo), 11);
        using var movement = new MemoryStream();
        using (var writer = new BinaryWriter(movement, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(1); writer.Write(2);
            foreach (var (slot, image) in new[] { (10, parent), (11, child) })
            { writer.Write(slot); writer.Write(7); writer.Write(image.Length); writer.Write(image); }
        }
        byte[] packet = movement.ToArray(), saved = packet.ToArray();
        byte[] changed = T6ArchiveEntityTimes.RetimeMovement(packet, 1500);
        var states = T6MovementEntitySnapshot.Decode(changed);
        rig.Check(packet.SequenceEqual(saved) && states[0].Generation == 7 && states[1].Slot == 11 &&
            BinaryPrimitives.ReadInt32LittleEndian(states[1].Image.AsSpan(0x54)) == 1700,
            "movement packet retimes delivered images while preserving source archive and identities");

        using var missiles = new MemoryStream();
        using (var writer = new BinaryWriter(missiles, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(2); writer.Write(2);
            writer.Write(10); writer.Write(7); writer.Write(parent.Length); writer.Write(parent);
            writer.Write(false); writer.Write(-1); writer.Write(false);
            writer.Write(11); writer.Write(8); writer.Write(child.Length); writer.Write(child);
            writer.Write(true); writer.Write(7); writer.Write(true);
            foreach (float component in new float[] { 0, 0, 0, 1, 12, 34, 56, 1 }) writer.Write(component);
        }
        packet = missiles.ToArray(); saved = packet.ToArray();
        var missileStates = T6MissilePresentation.Decode(T6ArchiveEntityTimes.RetimeMissiles(packet, 1500));
        var originalStates = T6MissilePresentation.Decode(packet);
        rig.Check(packet.SequenceEqual(saved) && missileStates[1].LaunchTime == 1700 &&
            missileStates[1].ParentGeneration == 7 && Nullable.Equals(missileStates[1].ParentTag, originalStates[1].ParentTag),
            "linked missile packet retains exact historical parent/tag metadata while retiming image clocks");
        var world = new Dictionary<string, byte[]> { [T6ServerGame.MissileStateExtension] = packet,
            [T6ServerGame.MovementEntityStateExtension] = movement.ToArray(), ["opaque"] = [3, 4, 5] };
        var result = T6ArchiveEntityTimes.RetimeWorld(world, 1500);
        rig.Check(result["opaque"].SequenceEqual(new byte[] { 3, 4, 5 }) &&
            T6MissilePresentation.Decode(result[T6ServerGame.MissileStateExtension])[1].LaunchTime == 1700 &&
            T6MissilePresentation.Decode(T6ArchiveEntityTimes.RetimeWorld(world, 1500)[T6ServerGame.MissileStateExtension])[1].LaunchTime == 1700,
            "multiple archive deliveries do not accumulate delay or alter opaque lane data");
        bool rejected = false;
        try { _ = T6ArchiveEntityTimes.RetimeMissiles(packet[..^1], 1500); }
        catch (InvalidDataException) { rejected = true; }
        catch (EndOfStreamException) { rejected = true; }
        rig.Check(rejected && packet.SequenceEqual(saved), "malformed archived packet fails before source mutation");
    }
}

internal sealed partial class T6ServerGame
{
    [HudSuite("archive-entity-time")]
    static void ArchivedEntityDelivery(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        const int slot = 17;
        uint client = T6GameMemory.Client(slot);
        byte[] savedClient = g.mem.Bytes(client, T6GameMemory.GCLIENT_SIZE).ToArray();
        int oldTime = g.svs_time;
        try
        {
            g.ResetSnapshotArchive();
            byte[] image = new byte[GL.entityState_s.Size];
            BinaryPrimitives.WriteInt32LittleEndian(image, 10);
            BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), 4);
            foreach (int field in new[] { 0x10, 0x34, 0x54, 0x80 })
                BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(field), 100);
            byte[] Packet(bool missile)
            {
                using var stream = new MemoryStream();
                using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
                {
                    writer.Write(missile ? 2 : 1); writer.Write(1);
                    writer.Write(10); writer.Write(7); writer.Write(image.Length); writer.Write(image);
                    if (missile) { writer.Write(false); writer.Write(-1); writer.Write(false); }
                }
                return stream.ToArray();
            }
            byte[] movement = Packet(false), missiles = Packet(true);
            var extensions = new Dictionary<string, byte[]>
            {
                [MovementEntityStateExtension] = movement, [MissileStateExtension] = missiles,
            };
            var frame = new T6SnapshotArchive.Frame(100, new byte[GL.MatchState.Size],
                [new(slot, g.archiveClientGenerations[slot], new byte[GL.clientState_s.Size], new byte[GL.playerState_s.Size])],
                new Dictionary<int, IReadOnlyDictionary<string, byte[]>> { [slot] = extensions });
            rig.Check(g.snapshotArchive.Add(frame), "retiming fixture records complete server archive frame");
            // Current server time differs from both the archived frame and requested delay.
            // MSG_WriteEntity uses the recipient's selected delay, not a recomputed frame age.
            g.svs_time = 1000;
            for (int delivery = 0; delivery < 2; ++delivery)
            {
                g.mem.I32(client + GC.sess_archiveTime) = 50;
                ServerSnapshot snapshot = g.SV_BuildClientSnapshot(slot);
                var moved = T6MovementEntitySnapshot.Decode(snapshot.Extensions[MovementEntityStateExtension]);
                var missile = T6MissilePresentation.Decode(snapshot.Extensions[MissileStateExtension]);
                rig.Check(snapshot.ServerTime == 1000 && snapshot.TimeDelta == 50 &&
                    BinaryPrimitives.ReadInt32LittleEndian(moved[0].Image.AsSpan(0x10)) == 150 &&
                    missile[0].LaunchTime == 150 && missile[0].Generation == 7,
                    "SV_BuildClientSnapshot retimes delivered entity clocks by selected delay");
                snapshot.Extensions[MovementEntityStateExtension][20 + 0x10] = 0xff;
            }
            rig.Check(BinaryPrimitives.ReadInt32LittleEndian(movement.AsSpan(20 + 0x10)) == 100 &&
                BinaryPrimitives.ReadInt32LittleEndian(missiles.AsSpan(20 + 0x54)) == 100,
                "server delivery and consumer mutations preserve retained entity history");
        }
        finally
        {
            g.ResetSnapshotArchive();
            savedClient.CopyTo(g.mem.Bytes(client, T6GameMemory.GCLIENT_SIZE));
            g.svs_time = oldTime;
        }
    }
}
