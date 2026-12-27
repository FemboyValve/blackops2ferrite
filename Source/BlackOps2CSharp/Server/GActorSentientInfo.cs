namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // ZM0068da50: these are inline records, not a separately allocated pointer.
    // Actor_Alloc clears all 72 records and actor retirement owns their lifetime.
    const uint ActorSentientInfoOffset = 0xc88;
    const int ActorSentientInfoSize = 52;

    uint Actor_SentientInfo(uint actor, uint sentient)
    {
        uint pool = LevelU32(GL.level_locals_t.sentients);
        if (sentient < pool || sentient >= pool + SentientCount * SentientSize ||
            (sentient - pool) % SentientSize != 0)
            throw new ArgumentOutOfRangeException(nameof(sentient));
        return Actor_IndexedSentientInfo(actor, (int)((sentient - pool) / SentientSize));
    }

    uint Actor_IndexedSentientInfo(uint actor, int slot)
    {
        if ((uint)slot >= SentientCount) throw new ArgumentOutOfRangeException(nameof(slot));
        uint pool = LevelU32(GL.level_locals_t.actors);
        if (actor < pool || actor >= pool + GameObjectCount * ActorSize || (actor - pool) % ActorSize != 0)
            throw new ArgumentOutOfRangeException(nameof(actor));
        return actor + ActorSentientInfoOffset + (uint)(slot * ActorSentientInfoSize);
    }

    // Complete ZM006b3550. The SOURCE actor's flags bits6..10 select which
    // recipient species may receive information. Timestamp comparison is signed.
    void Actor_ReceiveSentientInfo(uint recipient, uint source, int slot)
    {
        uint destination = Actor_IndexedSentientInfo(recipient, slot);
        uint origin = Actor_IndexedSentientInfo(source, slot);
        uint mask = (mem.U32(source) >> 6) & (1u << mem.I32(recipient + 0xc));
        if ((mask & 0x1f) == 0 || mem.I32(destination + 0x10) >= mem.I32(origin + 0x10)) return;
        mem.U32(destination + 0xc) = 0;
        mem.U32(destination + 0x14) = 0;
        mem.U32(destination + 0x10) = mem.U32(origin + 0x10);
        for (uint k = 0; k < 3; ++k) mem.F32(destination + 0x1c + k * 4) = mem.F32(origin + 0x1c + k * 4);
        mem.U32(destination + 0x28) = mem.U32(origin + 0x28);
    }

    // Tail of ZM005a0b40, after its reaction/perception prerequisite438d10.
    // Keep this distinct: publishing a known position is not a sight test.
    void Actor_RecordKnownSentientPosition(uint actor, uint sentient)
    {
        uint info = Actor_SentientInfo(actor, sentient), entity = mem.U32(sentient);
        mem.I32(info + 0x10) = level_time;
        for (uint k = 0; k < 3; ++k) mem.U32(info + 0x1c + k * 4) = mem.U32(entity + GE.r_currentOrigin + k * 4);
        mem.U32(info + 0x28) = mem.U32(sentient + 0x6c);
    }

    // ZM006c2620 clears a matching target through the actual SetEnemy owner.
    void Actor_DissociateSentient(uint actor, uint other)
    {
        Actor_ValidateDissociateSentient(actor, other);
        uint sentient = mem.U32(actor + 8);
        ushort target = mem.U16(sentient + 0x3c);
        if (target != 0 && mem.U32(T6GameMemory.Ent(target - 1) + GL.gentity_t.sentient) == other)
            Sentient_SetEnemy(sentient, 0, true, true);
        mem.Clear(Actor_SentientInfo(actor, other), ActorSentientInfoSize);
    }

    void Actor_ValidateDissociateSentient(uint actor, uint other)
    {
        uint sentient = mem.U32(actor + 8);
        ushort target = mem.U16(sentient + 0x3c);
        if (target != 0 && mem.U32(T6GameMemory.Ent(target - 1) + GL.gentity_t.sentient) == other)
            Sentient_PreflightSetEnemy(sentient, 0, true);
    }

    [HudSuite("zombies-actor-dissociation")]
    static void ZombiesActorDissociationRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool();
        game.G_InitActors();
        uint entity = game.G_Spawn(), otherEntity = game.G_Spawn();
        uint actor = game.Actor_Alloc(), sentient = game.Sentient_Alloc(entity), other = game.Sentient_Alloc(otherEntity);
        game.mem.U32(entity + GL.gentity_t.actor) = actor;
        game.mem.U32(actor + 4) = entity;
        game.mem.U32(actor + 8) = sentient;
        uint info = game.Actor_SentientInfo(actor, other);
        game.mem.Bytes(actor + ActorSentientInfoOffset, SentientCount * ActorSentientInfoSize).Fill(0x77);
        game.Actor_DissociateSentient(actor, other);
        rig.Check(game.mem.Bytes(info, ActorSentientInfoSize).IndexOfAnyExcept((byte)0) < 0,
            "non-target dissociation clears the complete inline retail info record");
        rig.CheckEqual(game.mem.U8(info + ActorSentientInfoSize), (byte)0x77, "adjacent sentient info remains owned");
        game.mem.U8(actor + 0xa4c) = 1;
        game.Sentient_Dissociate(sentient);
        rig.CheckEqual(game.mem.U8(actor + 0xa4c), (byte)0, "no-target dissociation retires actor enemy reaction");
        rig.CheckEqual(game.mem.I32(sentient + 4), 9, "dissociated actor sentient joins retail neutral team");
        game.mem.U32(entity + GL.gentity_t.actor) = 0;
        game.mem.U32(actor + 4) = game.mem.U32(actor + 8) = 0;
        game.Actor_ReleaseUnbound(actor);
        game.Sentient_Free(sentient);
        game.Sentient_Free(other);
        game.G_FreeEntity(entity);
        game.G_FreeEntity(otherEntity);
        game.G_InitActors();
    }

    [HudSuite("zombies-actor-sentient-info")]
    static void ZombiesActorSentientInfoRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool();
        game.G_InitActors();
        uint actor = game.Actor_Alloc(), source = game.Actor_Alloc();
        for (int slot = 0; slot < SentientCount; ++slot)
        {
            uint sentient = T6GameMemory.SentientsAddress + (uint)(slot * SentientSize);
            rig.CheckEqual(game.Actor_SentientInfo(actor, sentient), actor + 0xc88 + (uint)(slot * 52),
                "inline sentient-info slot matches unchanged retail pointer oracle");
        }
        uint destination = game.Actor_IndexedSentientInfo(actor, 71), origin = game.Actor_IndexedSentientInfo(source, 71);
        game.mem.Bytes(destination, 52).Fill(0x55);
        game.mem.Bytes(origin, 52).Fill(0x77);
        game.mem.I32(destination + 0x10) = 100;
        game.mem.I32(origin + 0x10) = 101;
        game.mem.F32(origin + 0x1c) = 12;
        game.mem.F32(origin + 0x20) = -34;
        game.mem.F32(origin + 0x24) = 56;
        game.mem.U32(origin + 0x28) = 0x12345678;
        game.Actor_ReceiveSentientInfo(actor, source, 71);
        rig.Check(game.mem.Bytes(destination, 52).SequenceEqual(T6ZombiesActorSentientInfoOracle.SharedRecord),
            "complete shared record matches unchanged retail routine, preserving all unrelated bytes");
        byte[] unchanged = game.mem.Bytes(destination, 52).ToArray();
        game.Actor_ReceiveSentientInfo(actor, source, 71);
        rig.Check(game.mem.Bytes(destination, 52).SequenceEqual(unchanged), "equal timestamp does not overwrite information");
        game.mem.I32(origin + 0x10) = 102;
        game.mem.U32(source) &= ~(1u << 8); // recipient species2 permission.
        game.Actor_ReceiveSentientInfo(actor, source, 71);
        rig.Check(game.mem.Bytes(destination, 52).SequenceEqual(unchanged), "source sharing mask prevents unauthorized species copy");
        game.mem.U32(source) |= 1u << 8;
        game.mem.I32(origin + 0x10) = int.MinValue;
        game.Actor_ReceiveSentientInfo(actor, source, 71);
        rig.Check(game.mem.Bytes(destination, 52).SequenceEqual(unchanged), "signed older timestamp does not overwrite information");
        uint entity = game.G_Spawn(), ownedSentient = game.Sentient_Alloc(entity);
        game.WriteVec(entity + GE.r_currentOrigin, [9, 8, 7]);
        game.mem.U32(ownedSentient + 0x6c) = 0x2468;
        game.Actor_RecordKnownSentientPosition(actor, ownedSentient);
        uint info = game.Actor_SentientInfo(actor, ownedSentient);
        rig.CheckEqual(game.mem.I32(info + 0x10), game.level_time, "known-position publication records level time");
        rig.Check(game.ReadVec(info + 0x1c).SequenceEqual(new float[] { 9, 8, 7 }), "known-position publication copies actual sentient entity origin");
        rig.CheckEqual(game.mem.U32(info + 0x28), 0x2468u, "known-position publication preserves the actual nearest-node identity");
        game.Actor_ReleaseUnbound(actor);
        game.Actor_ReleaseUnbound(source);
        game.Sentient_Free(ownedSentient);
        game.G_FreeEntity(entity);
        game.G_InitActors();
        uint reused = game.Actor_Alloc();
        rig.Check(game.mem.Bytes(reused + ActorSentientInfoOffset, SentientCount * ActorSentientInfoSize).SequenceEqual(new byte[SentientCount * ActorSentientInfoSize]),
            "actor reuse clears every inline sentient-info record");
        game.Actor_ReleaseUnbound(reused);
    }
}
