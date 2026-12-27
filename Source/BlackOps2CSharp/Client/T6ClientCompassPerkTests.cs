using System.Buffers.Binary;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientCompassPerkTests
{
    [HudSuite("client-compass-perks")]
    static void ReceivedPerks(T6HudRig rig)
    {
        var cg = new LuiCodCgame();
        int calls = 0;
        uint capturedWeapon = 0;
        bool Weapon(uint weapon, int perk) { ++calls; capturedWeapon = weapon; return perk == 27; }
        var remote = cg.clientinfo[7];
        remote.perks[0] = 1u << 27;
        rig.Check(!cg.ClientHasPerk(7, 27, Weapon) && calls == 0, "invalid clientinfo and absent centity reject stale perk bits");
        remote.infoValid = true;
        rig.Check(cg.ClientHasPerk(7, 27, Weapon) && calls == 0, "received valid clientinfo bit wins before weapon lookup");
        remote.perks[1] = 0x80000001;
        rig.Check(cg.ClientHasPerk(7, 32, Weapon) && cg.ClientHasPerk(7, 63, Weapon), "both boundaries of second perk word use received clientinfo");
        remote.perks[0] = 0;
        cg.predictedPlayerState.weapon = 0x123;
        cg.clientEntities[7].flags378 = 2;
        cg.clientEntities[7].nextStateWeapon = 0x923456;
        rig.Check(cg.ClientHasPerk(7, 27, Weapon) && capturedWeapon == 0x923456 && calls == 1,
            "missing clientinfo bit uses this remote centity packed weapon, independently of local prediction");
        remote.infoValid = false;
        rig.Check(!cg.ClientHasPerk(7, 32, Weapon) && calls == 2, "invalid info skips stored bit but still evaluates valid weapon");
        cg.clientEntities[7].flags378 = 1;
        rig.Check(!cg.ClientHasPerk(7, 27, Weapon) && calls == 2, "only centity validity bit two permits weapon query");

        byte[] state = new byte[GL.clientState_s.Size];
        BinaryPrimitives.WriteInt32LittleEndian(state.AsSpan(GL.clientState_s.clientIndex), 7);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(GL.clientState_s.perks), 1u << 27);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(GL.clientState_s.perks + 4), 1u << 26);
        byte[] entity = new byte[GL.entityState_s.Size];
        BinaryPrimitives.WriteInt32LittleEndian(entity.AsSpan(GL.entityState_s.number), 7);
        BinaryPrimitives.WriteInt16LittleEndian(entity.AsSpan(GL.entityState_s.eType), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(entity.AsSpan(GL.entityState_s.weapon), 0x923456);
        byte[] extension;
        using (var stream = new MemoryStream())
        {
            using var writer = new BinaryWriter(stream);
            writer.Write(1); writer.Write(1); writer.Write(7); writer.Write(9);
            writer.Write(entity.Length); writer.Write(entity);
            extension = stream.ToArray();
        }
        var parsed = CgameSnapshotFeed.Parse(new ServerSnapshot
        {
            PlayerState = new byte[GL.playerState_s.Size], MatchState = new byte[GL.MatchState.Size],
            ClientStates = [state], Extensions = new Dictionary<string, byte[]>
                { [T6ServerGame.MovementEntityStateExtension] = extension }
        });
        rig.Check(parsed.clients[0].perks0 == 1u << 27 && parsed.clients[0].perks1 == 1u << 26,
            "wire parser reads both clientState perk words at authored offsets");
        rig.Check(parsed.entityWeapons.Single() == (7, 0x923456u), "wire parser reads packed nextState weapon at authored offset");

        var engine = rig.ClientEngine;
        var savedCg = engine.cgArray; var savedCgs = engine.cgsArray;
        try
        {
            engine.cgArray = cg; engine.cgsArray = new LuiCodCgs();
            var feed = new LuiCodCgameHudState(engine);
            feed.ReceiveSnapshot(parsed);
            parsed.clients[0].perks0 = parsed.clients[0].perks1 = 0;
            parsed.entityWeapons[0] = (7, 0);
            feed.GetSnapshot(new(), cg, engine.cgsArray);
            rig.Check(cg.clientinfo[7].infoValid && cg.clientinfo[7].perks[0] == 1u << 27 &&
                cg.clientinfo[7].perks[1] == 1u << 26, "deferred snapshot admission owns clientinfo perk words");
            rig.Check(cg.clientEntities[7].nextStateWeapon == 0x923456 && (cg.clientEntities[7].flags378 & 2) != 0,
                "deferred snapshot admission owns genuine centity weapon and validity");
            feed.ReceiveSnapshot(new()); feed.GetSnapshot(new(), cg, engine.cgsArray);
            // The owner-less feed presents at the newest snapshot, so the second one is transitioned to at once:
            // CG_TransitionSnapshot (0049a210, cg_snapshot_mp.cpp:1667..1685) frees each client of the old snap whose
            // nextValid the new snapshot did not set (memset of the clientinfo).
            rig.Check((cg.clientEntities[7].flags378 & 2) == 0 && !cg.clientinfo[7].infoValid && cg.clientinfo[7].perks[0] == 0,
                "absent entity retires weapon eligibility; the transition frees the clientinfo the next snapshot did not list");
        }
        finally { engine.cgArray = savedCg; engine.cgsArray = savedCgs; }
    }
}
