using System.Buffers.Binary;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    internal uint TestSentientAllocate(uint entity) => Sentient_Alloc(entity);
    internal void TestInitializeSentientPool()
    {
        // Actual G_InitGame 006a2653 binding followed by G_InitSentients.
        // The HUD fixture intentionally does not run a full server G_InitGame.
        LevelU32(GL.level_locals_t.sentients) = T6GameMemory.SentientsAddress;
        G_InitSentients();
    }
    internal void Sentient_Free(uint sentient)
    {
        Sentient_PreflightFree(sentient);
        uint entity = mem.U32(sentient);
        // t6zm 00503cb0..00503ce7: every live actor piling up on this entity (navigation.pPileUpEnt) drops its pile-up
        // (00628560) before G_FreeEntityRefs.
        uint actors = LevelU32(GL.level_locals_t.actors);
        for (uint i = 0; actors != 0 && i < GameObjectCount; ++i)
        {
            uint actor = actors + i * ActorSize;
            if ((mem.U8(actor) & 1) != 0 && mem.U32(actor + 0x980) == entity)
                Actor_ClearPileUp(actor);
        }
        if ((mem.U32(entity + GE.flags) & 0x400000) != 0)
            throw Trap(0x0055f290, "Sentient_Free: linked turret entity references are not ported");
        Sentient_Dissociate(sentient);
        mem.U32(entity + GL.gentity_t.sentient) = 0;
        // Actual incoming SentientHandle owners in the captured pathnode array.
        // Clearing is by pool slot number, independent of entity-slot reuse.
        uint slot = (sentient - T6GameMemory.SentientsAddress) / SentientSize + 1;
        var zone = Database.Memory;
        for (int i = 0; i < PathNodesInUse; ++i)
        {
            uint handle = PathNodeAt(PathNodes, i) + 0x44;
            if (zone.U16(handle) == slot) SentientHandle_Clear(zone, handle);
        }
        // The game-memory handle owners: every actor's favoriteenemy (+a6c, the only F_SENTIENTHANDLE actor field).
        for (uint i = 0; actors != 0 && i < GameObjectCount; ++i)
        {
            uint actor = actors + i * ActorSize;
            if ((mem.U8(actor) & 1) != 0 && mem.U16(actor + 0xa6c) == slot) SentientHandle_Clear(actor + 0xa6c);
        }
        // 00466210 uses the compact free-field table c74858, NOT script
        // SentientFields c87f18. It releases these five handles only; the
        // scriptTargetTag string is deliberately not part of this table.
        foreach (uint offset in new uint[] { 0x3c, 0x40, 0x34, 0x38, 8 })
            EntHandle_SetEnt(sentient + offset, 0);
        mem.U8(sentient + 0x80) = 0;
    }

    // Paired ZM00499a60 / 00681d50 (shared MP0062ac90 / 00403690).
    internal void Sentient_Dissociate(uint sentient)
    {
        Sentient_PreflightDissociate(sentient);
        uint entity = mem.U32(sentient);
        uint actor = mem.U32(entity + GL.gentity_t.actor);
        ushort target = mem.U16(sentient + 0x3c);
        // Validate the one branch that acquires a goal-update owner before
        // releasing its target handle or decrementing the enemy count.
        if (actor != 0 && target != 0 && mem.U8(actor + 0x9d8) != 0)
            Actor_PreflightGoalPosition(actor, clearEnemyGoal: true);
        // Check incoming actor targets before mutating any outgoing owner.
        // A pending Sentient_SetEnemy implementation must not leave half of
        // the sentient pool dissociated on its explicit failure path.
        uint pool = LevelU32(GL.level_locals_t.sentients);
        for (int i = 0; i < SentientCount; ++i)
        {
            uint other = pool + (uint)(i * SentientSize);
            if (other == sentient || mem.U8(other + 0x80) == 0) continue;
            uint otherActor = mem.U32(mem.U32(other) + GL.gentity_t.actor);
            if (otherActor != 0) Actor_ValidateDissociateSentient(otherActor, sentient);
        }
        if (target != 0)
        {
            uint enemySentient = mem.U32(T6GameMemory.Ent(target - 1) + GL.gentity_t.sentient);
            if (enemySentient != 0) mem.I32(enemySentient + 0x30)--;
            mem.I32(sentient + 0x2c) = 0;
            EntHandle_SetEnt(sentient + 0x3c, 0);
            if (actor != 0)
            {
                mem.U8(actor + 0xa4c) = 0;
                if (mem.U8(actor + 0x9d8) != 0) Actor_ClearEnemyGoal(actor);
                mem.I32(actor + 0xa68) = 0;
                mem.I32(actor + 0x42c) = mem.I32(actor + 0x428) = 0;
                mem.I32(actor + 0x154) = 0;
                mem.U8(actor + 0x408) = 0;
                // ZM00564a20 rereads target after clearing it, so its sight
                // publication branch is unreachable on this retirement path.
                mem.I32(entity + 0x60) = 0x3ff;
            }
        }
        if (actor != 0) mem.U8(actor + 0xa4c) = 0;
        if (mem.U32(sentient + 0x64) != 0) Sentient_RelinquishClaimedNode(sentient);
        int oldTeam = mem.I32(sentient + 4);
        mem.I32(sentient + 4) = 9;
        for (int i = 0; i < SentientCount; ++i)
        {
            uint other = pool + (uint)(i * SentientSize);
            if (other != sentient && mem.U8(other + 0x80) != 0)
                Sentient_DissociateSentient(other, sentient, oldTeam);
        }
    }

    void Sentient_DissociateSentient(uint self, uint other, int previousTeam)
    {
        uint entity = mem.U32(self), deadEntity = mem.U32(other);
        uint actor = mem.U32(entity + GL.gentity_t.actor);
        if (actor != 0) Actor_DissociateSentient(actor, other);
        uint veh = mem.U32(entity + GL.gentity_t.vehicle);
        if (veh != 0)
            Vehicle_DissociateSentientImpl(veh, other);                                         // 00459e50 (GVehicleThreat.cs)
        int number = mem.I32(deadEntity + GE.s_number);
        uint client = mem.U32(entity + GE.client);
        if (client != 0 && mem.I32(client + GL.playerState_s.throwBackGrenadeOwner) == number)
            mem.I32(client + GL.playerState_s.throwBackGrenadeOwner) = 0x3fe;
        ushort target = mem.U16(self + 0x3c);
        if (actor != 0 && target != 0 && mem.U32(T6GameMemory.Ent(target - 1) + GL.gentity_t.sentient) == other)
            mem.U8(actor + 0x408) = 0;
        for (uint offset = 0x4c; offset <= 0x58; offset += 4)
            if (mem.I32(self + offset) != 0 && mem.I32(self + offset) == number)
                mem.I32(self + offset) = 0;
    }

    // Paired client 005c9730 -> 0047d080, immediate relinquishment only.
    void Sentient_RelinquishClaimedNode(uint sentient)
    {
        var zone = Database.Memory;
        uint node = mem.U32(sentient + 0x64);
        mem.U32(sentient + 0x64) = 0;
        GscVm.Scr_NotifyNum(inst, mem.I32(mem.U32(sentient) + GE.s_number), 0, scr_const["node_relinquished"], 0);
        mem.U8(sentient + 0x70) = 0;
        zone.W32(node + 0x48, 0);
        SentientHandle_Clear(zone, node + 0x44);
        for (uint offset = 0x38; offset <= 0x3a; offset += 2)
        {
            short index = zone.I16(node + offset);
            if (index < 0) break;
            uint overlap = PathNodeAt(PathNodes, index);
            BinaryPrimitives.WriteInt16LittleEndian(zone.Span(overlap + 0x6a, 2), unchecked((short)(zone.I16(overlap + 0x6a) - 1)));
            if (zone.I16(overlap + 0x6a) == 0)
            {
                SentientHandle_Clear(zone, overlap + 0x44);
                zone.W32(overlap + 0x48, 0);
            }
        }
    }

    // A zero target releases all four bytes, including the source pool's info index.
    // The port currently exposes pathnode incoming sentient handles only; their
    // storage is the authenticated mutable gameworld capture, not entity memory.
    static void SentientHandle_Clear(T6.Content.Loader.XMemory owner, uint handle)
    {
        if (owner.U16(handle) != 0) owner.W32(handle, 0);
    }

    // WorldObject compact fields live in game memory, unlike captured pathnode handles.
    void SentientHandle_Clear(uint handle)
    {
        if (mem.U16(handle) != 0) mem.U32(handle) = 0;
    }

    // ===== t6zm 005a22b0: SentientHandle::setSentient (ECX handle, sentient) for a game-memory handle =====
    // number = pool slot + 1 (level.sentients 02334658, 0x8c each). Retail links the handle into the sentient's
    // reference list (0218a4f0, 0081b4b0 / 0081b440) so Sentient_Free can clear it; the port keeps infoIndex 0 and
    // Sentient_Free scans the owners instead (the path-node and actor favoriteenemy handles).
    void SentientHandle_SetSentient(uint handle, uint sentient)
    {
        ushort number = mem.U16(handle);
        if (number != 0 && T6GameMemory.SentientsAddress + (uint)((number - 1) * SentientSize) == sentient) return;
        mem.U32(handle) = sentient == 0 ? 0 : (sentient - T6GameMemory.SentientsAddress) / SentientSize + 1;
    }
}
