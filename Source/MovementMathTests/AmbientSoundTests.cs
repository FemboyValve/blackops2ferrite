using System.Buffers.Binary;
using System.Numerics;

using T6.Game;

// CG_GetHighestPriorityRoomIndices / CG_SoundAmbientCheckOverrides / CG_SoundSetAmbientContext (T6ClientSoundAmbient.cs),
// the shield hit decode and the vehicle impact override aliases, on hand-built records.
static class AmbientSoundTests
{
    static byte[] Record(bool room, bool package, uint hash, params (short Entnum, sbyte Priority)[] slots)
    {
        var record = new byte[0xfc];
        record[0] = (byte)(room ? 1 : 0); record[1] = (byte)(package ? 1 : 0);
        for (int i = 0; i < slots.Length; ++i)
        {
            BinaryPrimitives.WriteInt16LittleEndian(record.AsSpan(4 + i * 2), slots[i].Entnum);
            record[0x24 + i] = unchecked((byte)slots[i].Priority);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(0x74), hash);
        return record;
    }

    static T6ClientScriptWorld.AmbientCollider Fresh(int entnum)
    {
        var collider = new T6ClientScriptWorld.AmbientCollider();
        collider.Init();
        collider.Entnum = entnum;
        return collider;
    }

    sealed class Rig
    {
        internal int Checks;
        internal void Check(bool condition, string label)
        {
            ++Checks;
            if (!condition) throw new Exception($"AmbientSoundTests: {label}");
        }
        internal void CheckEqual<T>(T actual, T expected, string label) =>
            Check(EqualityComparer<T>.Default.Equals(actual, expected), $"{label} (expected {expected}, got {actual})");
    }

    public static void Run()
    {
        var rig = new Rig();
        // Room records 0 and 2 and package record 1 name trigger 0x405; record 2's priority is the higher.
        var records = new List<byte[]>
        {
            Record(true, false, 11, (0x405, 1), (0x406, 9)),
            Record(false, true, 12, (0x407, 3), (0x405, 2)),
            Record(true, true, 13, (0x405, 5)),
        };
        var c = Fresh(0x405);
        T6ClientScriptWorld.GetHighestPriorityRoomIndices(records, ref c);
        rig.Check(c.RoomTriggerIndex == 2 && c.RoomPriorityIndex == 0, "the highest-priority room record naming the trigger wins");
        rig.Check(c.PackageTriggerIndex == 2 && c.PackagePriorityIndex == 0, "a record that is both room and package takes both picks");

        // Equal priority keeps the first (strictly greater replaces); 99 is stored as 0xff and compares as -1.
        records = [Record(true, false, 21, (0x410, 4)), Record(true, false, 22, (0x410, 4)), Record(true, false, 23, (0x410, -1))];
        c = Fresh(0x410);
        T6ClientScriptWorld.GetHighestPriorityRoomIndices(records, ref c);
        rig.CheckEqual(c.RoomTriggerIndex, 0, "an equal priority does not replace the chosen room");
        records = [Record(true, false, 31, (0x411, -1)), Record(true, false, 32, (0x411, 0))];
        c = Fresh(0x411);
        T6ClientScriptWorld.GetHighestPriorityRoomIndices(records, ref c);
        rig.CheckEqual(c.RoomTriggerIndex, 1, "a stored 0xff priority is the signed char -1, below 0");
        c = Fresh(0x499);
        T6ClientScriptWorld.GetHighestPriorityRoomIndices(records, ref c);
        rig.Check(c.RoomTriggerIndex == -1 && c.PackageTriggerIndex == -1, "a trigger no record names picks nothing");

        // Overrides: the forced room; a forced package equal to the pick is passed over; a room change marks updated.
        records = [Record(true, false, 41), Record(true, true, 42), Record(false, true, 43), Record(false, true, 42)];
        c = Fresh(1);
        c.RoomTriggerIndex = 0; c.PreviousRoomTriggerIndex = 0;
        T6ClientScriptWorld.AmbientCheckOverrides(records, 0, 0, ref c);
        rig.Check(!c.Updated, "an unchanged room leaves the collider not updated");
        T6ClientScriptWorld.AmbientCheckOverrides(records, 42, 0, ref c);
        rig.Check(c.Updated && c.RoomTriggerIndex == 1, "forceambientroom selects the first record of its hash");
        c = Fresh(1);
        c.PackageTriggerIndex = 1;
        T6ClientScriptWorld.AmbientCheckOverrides(records, 0, 42, ref c);
        rig.Check(c.Updated && c.PackageTriggerIndex == 3, "forceambientpackage passes over the record already chosen");
        c = Fresh(1);
        T6ClientScriptWorld.AmbientCheckOverrides(records, 0, 99, ref c);
        rig.Check(!c.Updated && c.RoomTriggerIndex == -1, "an override no record has changes nothing");
        c = Fresh(1);
        c.RoomTriggerIndex = 2; c.PreviousRoomTriggerIndex = -2;
        T6ClientScriptWorld.AmbientCheckOverrides(records, 0, 0, ref c);
        rig.Check(c.Updated, "the first room of a collider is a change");

        // The entity the local player's collider resolves to.
        rig.CheckEqual(T6ClientScriptWorld.AmbientViewEntity(3, 3, 0x3ff), 3, "the predicted player without a view lock is itself");
        rig.CheckEqual(T6ClientScriptWorld.AmbientViewEntity(3, 3, 70), 70, "the predicted player resolves to its view-locked entity");
        rig.CheckEqual(T6ClientScriptWorld.AmbientViewEntity(70, 3, 70), 70, "the view-locked entity is itself");
        rig.CheckEqual(T6ClientScriptWorld.AmbientViewEntity(9, 3, 70), 9, "another entity is itself");

        // setambientroomcontextengine: contexts[0] of the named record, or of every default room with `all`.
        var context = new T6ClientAudioContext(() => true);
        var named = Record(true, false, T6SndEmitterCommands.HashName("room_a"u8));
        var defaultRoom = Record(true, false, 77); defaultRoom[2] = 1;
        var full = Record(true, false, T6SndEmitterCommands.HashName("room_a"u8));
        BinaryPrimitives.WriteInt32LittleEndian(full.AsSpan(0x78), 16);
        context.Ambient.AddRange([named, defaultRoom, full]);
        context.SetAmbientContext(T6SndEmitterCommands.HashName("room_a"u8), "ringoff_plr"u8, "indoor"u8, false);
        rig.Check(BinaryPrimitives.ReadUInt32LittleEndian(named.AsSpan(0x7c)) == T6SndEmitterCommands.HashName("ringoff_plr"u8) &&
            BinaryPrimitives.ReadUInt32LittleEndian(named.AsSpan(0x80)) == T6SndEmitterCommands.HashName("indoor"u8),
            "the named record takes the context in slot 0");
        rig.Check(BinaryPrimitives.ReadUInt32LittleEndian(defaultRoom.AsSpan(0x7c)) == 0 && BinaryPrimitives.ReadUInt32LittleEndian(full.AsSpan(0x7c)) == 0,
            "another record and a record with 16 contexts keep theirs");
        context.SetAmbientContext(0, "ringoff_plr"u8, "outdoor"u8, true);
        rig.Check(BinaryPrimitives.ReadUInt32LittleEndian(defaultRoom.AsSpan(0x80)) == T6SndEmitterCommands.HashName("outdoor"u8) &&
            BinaryPrimitives.ReadUInt32LittleEndian(named.AsSpan(0x80)) == T6SndEmitterCommands.HashName("indoor"u8),
            "`all` reaches the default room records only");
        var uninitialized = new T6ClientAudioContext(() => false);
        uninitialized.Ambient.Add(Record(true, false, 5));
        uninitialized.SetAmbientContext(5, "a"u8, "b"u8, false);
        rig.CheckEqual(BinaryPrimitives.ReadUInt32LittleEndian(uninitialized.Ambient[0].AsSpan(0x7c)), 0u, "without g_snd.init nothing is written");
        uninitialized.SetEntContext(1, 2, 3);
        bool trapped = false;
        try { context.SetEntContext(1, 2, 3); } catch (T6.Content.Gsc.GscTrapException) { trapped = true; }
        rig.Check(trapped, "an initialized entity context needs its sound command consumer");

        // BG_ShieldHitDecode over view model ranges (width -16..16, height -8..8) and the view placement.
        Vector3 local = T6ClientShieldHitSound.Decode(0x51, -16f, 16f, -8f, 8f, out bool front);
        rig.Check(front && local == new Vector3(1f, -16f * 1 + 1f + 5f * 2f, -8f + 1f), "the shield hit cell centre and side decode");
        Vector3 back = T6ClientShieldHitSound.Decode(0x0e, -16f, 16f, -8f, 8f, out front);
        rig.Check(!front && back.X == -1f && back.Z == -8f + 1f + 7f * 2f, "a hit from behind is x -1, the top vertical cell");
        Vector3 placed = T6ClientShieldHitSound.ViewPosition(new(1f, 2f, 3f), [100f, 200f, 300f], [1f, 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f]);
        rig.Check(placed == new Vector3(111f, 202f, 303f), "the decoded point sits 10 units ahead of the view origin");

        // CG_RegisterImpactTypeSounds names.
        rig.Check(T6CgMediaSounds.VehicleImpactSound(T6CgMediaSounds.VehicleArmorImpactPrefix, 1) == T6CgMediaSounds.Hash("prj_impact_veh_armor_bullet_small") &&
            T6CgMediaSounds.VehicleImpactSound(T6CgMediaSounds.VehicleTreadImpactPrefix, 15) == T6CgMediaSounds.Hash("prj_impact_veh_locomotion_blade") &&
            T6CgMediaSounds.VehicleImpactSound(T6CgMediaSounds.VehicleArmorImpactPrefix, 0) == T6CgMediaSounds.Hash("prj_impact_veh_armor_default"),
            "the vehicle armor / tread tables are <prefix>_<impact type name>");
        Console.WriteLine($"AmbientSoundTests: {rig.Checks} checks passed");
    }
}
