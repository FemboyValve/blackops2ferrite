using System.Buffers.Binary;
using T6.Content.Gsc;

namespace T6.Game;

// The ambient package / ambient room owner of the cgame (cg_sound.cpp):
//   CG_SoundInitAmbientColliders       0049f400  the 64 colliders back to their initial words, cg.ambientRoomOverride 0
//   CG_GetHighestPriorityRoomIndices   0049f640  the highest-priority room and package record naming a trigger
//   CG_SoundAmbientCheckOverrides      0049f820  forceambientroom / forceambientpackage, and the room-change test
//   CG_SoundUpdateAmbient              0049f8b0  CG_AddPacketEntities (cg_ents_mp.cpp 159), after the pending trigger
//                                                list became the current one and ahead of CG_NotifyTriggers
//   CScr_SoundSetAmbientState          0048b440  the soundsetambientstate callback of clientscripts/mp/_callbacks
// The ambient records are T6ClientAudioContext.Ambient (cg.soundAmbientData, CG_SoundSetAmbientData 0049f460): 0xfc bytes,
// isAmbientRoom +0, isAmbientPackage +1, isDefaultRoom +2, entnums short[16] +4, priorities char[16] +0x24, name +0x34,
// hash +0x74, numContexts +0x78, contexts {type, value}[16] +0x7c.
internal sealed partial class T6ClientScriptWorld
{
    /// <summary>snd_ambient_collider (0x2c bytes, cg.soundAmbientColliderData[64]).</summary>
    internal struct AmbientCollider
    {
        public int RoomTriggerIndex;          // +0x00
        public int PreviousRoomTriggerIndex;  // +0x04
        public int PackageTriggerIndex;       // +0x08
        public int RoomPriorityIndex;         // +0x0c
        public int PackagePriorityIndex;      // +0x10
        public int Entnum;                    // +0x14
        public uint Hash;                     // +0x18
        public int ColliderEntnum;            // +0x1c
        public bool FirstFrame;               // +0x20 (no store of CG_SoundInitAmbientColliders reaches it)
        public bool InUse;                    // +0x21
        public uint PlayerRingoff;            // +0x24
        public bool Updated;                  // +0x28
        public bool LocalPlayer;              // +0x29

        // ===== 0049f400: CG_SoundInitAmbientColliders, one collider =====
        internal void Init()
        {
            RoomTriggerIndex = -1; PreviousRoomTriggerIndex = -2; PackageTriggerIndex = -1;
            RoomPriorityIndex = 0; PackagePriorityIndex = 0; Entnum = -1; Hash = 0; ColliderEntnum = -1;
            InUse = false; PlayerRingoff = 0; Updated = false; LocalPlayer = false;
        }
    }

    internal const int AmbientColliderCount = 0x40;
    readonly AmbientCollider[] ambientColliders = NewAmbientColliders();
    internal ReadOnlySpan<AmbientCollider> AmbientColliders => ambientColliders;

    static AmbientCollider[] NewAmbientColliders()
    {
        var colliders = new AmbientCollider[AmbientColliderCount];
        for (int i = 0; i < colliders.Length; ++i) colliders[i].Init();
        return colliders;
    }

    // SND_HashName("ringoff_plr"): the static playerRingoffType of CG_SoundUpdateAmbient (0049f8d5).
    static readonly uint PlayerRingoffType = T6SndEmitterCommands.HashName("ringoff_plr"u8);

    // ===== 0049f400: CG_SoundInitAmbientColliders =====
    // Every collider's words, then cg.ambientRoomOverride = 0 (cg.ambientPackageOverride is left alone). Retail runs it
    // with the GAME_RESET of CG_Init, CG_MapRestart and the client's level start; the port at the level's retirement.
    internal void InitAmbientColliders()
    {
        for (int i = 0; i < ambientColliders.Length; ++i) ambientColliders[i].Init();
        if (engine?.cgArray is { } cg) cg.ambientRoomOverride = 0;
    }

    static bool AmbientIsRoom(byte[] record) => record[0] != 0;
    static bool AmbientIsPackage(byte[] record) => record[1] != 0;
    static short AmbientEntnum(byte[] record, int index) => BinaryPrimitives.ReadInt16LittleEndian(record.AsSpan(4 + index * 2));
    // char priorities[16]: MSVC char is signed (a script priority of 99 stored as 0xff compares as -1).
    static sbyte AmbientPriority(byte[] record, int index) => unchecked((sbyte)record[0x24 + index]);
    static uint AmbientHash(byte[] record) => BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(0x74));

    static byte[] AmbientName(byte[] record)
    {
        int end = Array.IndexOf(record, (byte)0, 0x34, 0x40);
        return record.AsSpan(0x34, (end < 0 ? 0x74 : end) - 0x34).ToArray();
    }

    // ===== 0049f640: CG_GetHighestPriorityRoomIndices(cgameGlob, currentCollider) =====
    // Over every record and its 16 entity slots in order: a slot naming the collider's trigger entity takes the package
    // (an ambient package record) and the room (an ambient room record) when none is chosen yet or its priority is
    // strictly greater than the chosen one's (signed char compare).
    internal static void GetHighestPriorityRoomIndices(IReadOnlyList<byte[]> records, ref AmbientCollider collider)
    {
        for (int record = 0; record < records.Count; ++record)
        {
            byte[] data = records[record];
            for (int slot = 0; slot < 16; ++slot)
            {
                if (collider.Entnum != AmbientEntnum(data, slot)) continue;
                sbyte priority = AmbientPriority(data, slot);
                if (AmbientIsPackage(data) && (collider.PackageTriggerIndex < 0 ||
                    AmbientPriority(records[collider.PackageTriggerIndex], collider.PackagePriorityIndex) < priority))
                {
                    collider.PackageTriggerIndex = record;
                    collider.PackagePriorityIndex = slot;
                }
                if (AmbientIsRoom(data) && (collider.RoomTriggerIndex < 0 ||
                    AmbientPriority(records[collider.RoomTriggerIndex], collider.RoomPriorityIndex) < priority))
                {
                    collider.RoomTriggerIndex = record;
                    collider.RoomPriorityIndex = slot;
                }
            }
        }
    }

    // ===== 0049f820: CG_SoundAmbientCheckOverrides(cgameGlob, collider) =====
    // A forced room: the first record of that hash becomes the room (updated when it differs). A forced package: the first
    // record of that hash that differs from the chosen package becomes it (a record equal to it is passed over, as the
    // retail loop only breaks on a change). Then a chosen room unlike the previous one marks the collider updated.
    internal static void AmbientCheckOverrides(IReadOnlyList<byte[]> records, uint roomOverride, uint packageOverride,
        ref AmbientCollider collider)
    {
        if (roomOverride != 0)
        {
            for (int i = 0; i < records.Count; ++i)
            {
                if (AmbientHash(records[i]) != roomOverride) continue;
                if (collider.RoomTriggerIndex != i) collider.Updated = true;
                collider.RoomTriggerIndex = i;
                break;
            }
        }
        if (packageOverride != 0)
        {
            for (int i = 0; i < records.Count; ++i)
            {
                if (AmbientHash(records[i]) == packageOverride && collider.PackageTriggerIndex != i)
                {
                    collider.Updated = true;
                    collider.PackageTriggerIndex = i;
                    break;
                }
            }
        }
        if (collider.RoomTriggerIndex > -1 && collider.RoomTriggerIndex != collider.PreviousRoomTriggerIndex)
            collider.Updated = true;
    }

    // The entity CG_SoundUpdateAmbient compares a collider with (0049fbe6..0049fc1b, 0049fa8d..0049fac5): the predicted
    // player or the view-locked entity resolves to the view-locked entity while one is set (0x3ff none), to the predicted
    // player's number otherwise; any other entity is itself.
    internal static int AmbientViewEntity(int collider, int predictedNumber, int viewlocked)
    {
        if (collider == predictedNumber || collider == viewlocked)
            return viewlocked != 0x3ff ? viewlocked : predictedNumber;
        return collider;
    }

    // ===== 0049f8b0: CG_SoundUpdateAmbient =====
    // Of the primary local client, while its UI is active: every current trigger pair whose trigger has the targetname
    // "ambient_package" gives its toucher a collider (the toucher's own, else the first free one) and picks the
    // highest-priority room and package of that trigger. Then each collider in use: the overrides, and on a room change of
    // the local player's collider the soundsetambientstate callback and the room record's entity contexts on the toucher.
    public void UpdateSoundAmbient(T6ClientScriptRuntime runtime)
    {
        RequireGameplayPhase();
        if (snapshot == null || engine.cgArray is not { } cg) return;
        if (!LocalClientUiActive) return;                                                       // 0049f8f6
        var records = AudioContext.Ambient;
        var instance = runtime.Instance;
        uint ambientPackage = instance.scr_const!["ambient_package"];
        foreach (var info in currentTriggers)
        {
            var trigger = FakeEntities.FindEntity(info.Entnum) ?? FindPacketEntity(info.Entnum);
            if (trigger == null ||
                BinaryPrimitives.ReadUInt16LittleEndian(trigger.Image.AsSpan(GL.entityState_s.targetname)) != ambientPackage)
                continue;                                                                       // 0049f94b
            int found = -1;
            for (int i = 0; i < AmbientColliderCount; ++i)
                if (ambientColliders[i].InUse && ambientColliders[i].ColliderEntnum == info.OtherEntnum) { found = i; break; }
            if (found < 0)
                for (int i = 0; i < AmbientColliderCount; ++i)
                    if (!ambientColliders[i].InUse) { ambientColliders[i].InUse = true; found = i; break; }
            if (found < 0) continue;
            ref var assigned = ref ambientColliders[found];                                     // 0049f9ae
            assigned.ColliderEntnum = info.OtherEntnum;
            assigned.Entnum = info.Entnum;
            GetHighestPriorityRoomIndices(records, ref assigned);
        }

        var next = cg.nextSnap;
        bool viewing = next != null && (next.ps.otherFlags & 6) != 0;
        int viewClient = next?.ps.clientNum ?? -1;
        int predicted = PredictedEntityNumber;
        int viewlocked = cg.predictedPlayerState.viewlockedEntNum;
        for (int index = 0; index < AmbientColliderCount; ++index)
        {
            ref var c = ref ambientColliders[index];
            if (!c.InUse) continue;
            AmbientCheckOverrides(records, cg.ambientRoomOverride, cg.ambientPackageOverride, ref c);
            bool notUpdated = !c.Updated;
            if (c.Updated && c.RoomTriggerIndex > -1)
            {
                int room = c.RoomTriggerIndex;
                if (viewing && c.ColliderEntnum == viewClient &&
                    c.ColliderEntnum != AmbientViewEntity(c.ColliderEntnum, predicted, viewlocked))
                    notUpdated = true;                                                          // 0049fac9: goto LAB_0049fbc4
                else
                    UpdateAmbientCollider(runtime, records, ref c, room, viewing, viewClient, predicted, viewlocked);
            }
            if (notUpdated && c.RoomTriggerIndex > -1 && viewing && c.ColliderEntnum == viewClient &&
                AmbientViewEntity(c.ColliderEntnum, predicted, viewlocked) != c.ColliderEntnum)
            {
                // LAB_0049fbc4: the viewed player's collider while the view belongs to another entity.
                c.Updated = true;
                c.PreviousRoomTriggerIndex = -2;
            }
            c.RoomTriggerIndex = -1;                                                            // 0049fc4c
            c.PackageTriggerIndex = -1;
        }
    }

    // The updated arm of CG_SoundUpdateAmbient (0049fad0..0049fc40) for a collider with a room.
    void UpdateAmbientCollider(T6ClientScriptRuntime runtime, IReadOnlyList<byte[]> records, ref AmbientCollider c, int room,
        bool viewing, int viewClient, int predicted, int viewlocked)
    {
        int collider = c.ColliderEntnum;
        if ((collider == predicted || collider == viewlocked) && ((viewing && collider == viewClient) || viewlocked == collider))
            c.LocalPlayer = true;
        byte[] roomRecord = records[room];
        c.Hash = AmbientHash(roomRecord);
        byte[]? packageName = c.PackageTriggerIndex < 0 ? null : AmbientName(records[c.PackageTriggerIndex]);
        if (c.LocalPlayer && c.RoomTriggerIndex != c.PreviousRoomTriggerIndex)
        {
            AudioContext.CurrentAmbientRoom = roomRecord;
            // The package collider centity is the collider's own one when a package was chosen.
            SoundSetAmbientState(runtime, AmbientName(roomRecord), packageName, collider,
                c.PackageTriggerIndex < 0 ? -1 : collider, false);
            c.PreviousRoomTriggerIndex = c.RoomTriggerIndex;
        }
        c.PlayerRingoff = 0;
        for (int n = 0; n < 16; ++n)
        {
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(roomRecord.AsSpan(0x7c + n * 8));
            if (type == 0) continue;
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(roomRecord.AsSpan(0x80 + n * 8));
            // SND_SetEntContext(CG_SndEntHandle(localClientNum, colliderEntnum), type, value) (007ccc30).
            AudioContext.SetEntContext(collider, type, value);
            if (type == PlayerRingoffType) c.PlayerRingoff = value;
        }
        // 0049fbf0: the collider's words back to a fresh pick, its previous room the one just applied. playerRingoff is
        // cleared again here, as retail does.
        int applied = c.RoomTriggerIndex;
        c.RoomTriggerIndex = -1; c.PackageTriggerIndex = -1; c.RoomPriorityIndex = 0; c.PackagePriorityIndex = 0;
        c.Entnum = -1; c.PlayerRingoff = 0; c.Updated = false; c.LocalPlayer = false; c.InUse = true;
        c.PreviousRoomTriggerIndex = applied;
    }

    // ===== 0048b440: CScr_SoundSetAmbientState(roomName, packageName, roomColliderCent, packageColliderCent, defaultRoom) =====
    // With the callback loaded: (room, package, room collider or undefined, package collider or undefined, defaultRoom),
    // pushed last to first, on the primary local client.
    void SoundSetAmbientState(T6ClientScriptRuntime runtime, byte[]? room, byte[]? package, int roomCollider,
        int packageCollider, bool defaultRoom)
    {
        if (!runtime.HasCallback("soundsetambientstate")) return;
        var instance = runtime.Instance;
        GscVm.Scr_AddInt(instance, defaultRoom ? 1 : 0);
        if (packageCollider < 0) GscVm.Scr_AddUndefined(instance);
        else GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, packageCollider, 0, 0));
        if (roomCollider < 0) GscVm.Scr_AddUndefined(instance);
        else GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, roomCollider, 0, 0));
        GscVm.Scr_AddString(instance, [.. package ?? [], 0]);
        GscVm.Scr_AddString(instance, [.. room ?? [], 0]);
        runtime.ExecuteCallback("soundsetambientstate", 5);
    }
}
