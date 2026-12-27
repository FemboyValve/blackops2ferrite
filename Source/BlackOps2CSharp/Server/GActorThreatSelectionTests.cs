using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-whole-threat")]
    static void ZombiesActorWholeThreatRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool(); game.G_InitActors();
        string[] floats = ["ai_playerNearAccuracy", "ai_playerNearRange", "ai_playerFarRange", "ai_playerFarAccuracy"];
        float[] values = [.5f, 800f, 2000f, .1f];
        for (int i = 0; i < floats.Length; ++i)
            if (game.Dvar(floats[i]) == null) game.Dvars.Dvar_RegisterFloat(System.Text.Encoding.UTF8.GetBytes(floats[i]), values[i], 0, float.MaxValue, 0, "");
        float[] saved = floats.Select(game.DvarFloat).ToArray();
        var interval = game.Dvar("ai_threatUpdateInterval") ?? game.Dvars.Dvar_RegisterInt("ai_threatUpdateInterval"u8, 500, 0, int.MaxValue, 0, "");
        var debug = game.Dvar("ai_debugThreatSelection") ?? game.Dvars.Dvar_RegisterBool("ai_debugThreatSelection"u8, false, 0, "");
        int savedInterval = game.DvarInt("ai_threatUpdateInterval"); bool savedDebug = game.DvarBool("ai_debugThreatSelection");
        uint[] entities = Enumerable.Range(0, 5).Select(_ => game.G_Spawn()).ToArray();
        uint[] sentients = entities.Select(e => game.Sentient_Alloc(e)).ToArray();
        uint actor = game.Actor_Alloc(), own = sentients[0];
        game.mem.U32(actor + 4) = entities[0]; game.mem.U32(actor + 8) = own;
        game.mem.U32(entities[0] + GL.gentity_t.actor) = actor; game.mem.I32(actor + 0xc) = 2;
        game.mem.I32(own + 4) = 1; game.mem.U8(own + 0x70) = 1;
        game.Sentient_Free(sentients[4]); // actual retired slot retained by stale favorite
        game.level_time = 2000;
        try
        {
            for (int i = 0; i < floats.Length; ++i) game.Dvars.Dvar_SetFloatFromSource(game.Dvar(floats[i])!, values[i], DvarSetSource.Internal);
            game.Dvars.Dvar_SetBoolFromSource(debug, false, DvarSetSource.Internal);
            game.Dvars.Dvar_SetIntFromSource(interval, 0, DvarSetSource.Internal);
            // Independent whole005e52f0 instruction receipt includes real scoring,
            // real cached-null nearest nodes, SetEnemy and secondary instructions.
            var fixtures = new (int Favorite, bool Ignore, float Priority, bool Script, int Target, int Preferred, byte Reaction, int[] Secondary)[]
            {
                (0,false,0f,false,1,1,0,[2,3]),
                (2,false,0f,false,2,1,1,[1,3]),
                (0,false,1f,true,3,0,0,[]),
                (0,true,0f,true,0,0,0,[]),
                (0,false,.8f,true,3,1,0,[1,2]),
                (4,false,0f,false,1,1,0,[2,3])
            };
            foreach (var fixture in fixtures)
            {
                game.EntHandle_SetEnt(own + 0x3c, 0); game.mem.I32(own + 0x2c) = 0;
                game.EntHandle_SetEnt(own + 0x40, fixture.Script ? entities[3] : 0);
                game.EntHandle_SetEnt(actor + 0xa84, 0); game.EntHandle_SetEnt(actor + 0xa98, 0);
                game.mem.U16(actor + 0xa6c) = fixture.Favorite == 0 ? (ushort)0 : (ushort)((sentients[fixture.Favorite] - game.LevelU32(GL.level_locals_t.sentients)) / SentientSize + 1);
                game.mem.U8(own + 0x15) = fixture.Ignore ? (byte)1 : (byte)0;
                game.mem.F32(own + 0x48) = fixture.Priority;
                game.mem.I32(actor + 0xa80) = game.mem.I32(actor + 0xab0) = 0;
                game.mem.U8(actor + 0xa4c) = 0;
                for (int i = 1; i <= 3; ++i)
                {
                    float x = i == 1 ? 300f : i == 3 ? -300f : 0f, y = i == 2 ? 300f : 0f;
                    uint sentient = sentients[i], info = game.Actor_SentientInfo(actor, sentient);
                    game.mem.I32(sentient + 4) = 2; game.mem.I32(sentient + 0xc) = 100;
                    game.mem.I32(sentient + 0x30) = 0; game.mem.U8(sentient + 0x70) = 1;
                    game.mem.F32(entities[i] + 0x134) = x; game.mem.F32(entities[i] + 0x138) = y;
                    game.mem.I32(entities[i] + GE.health) = game.mem.I32(entities[i] + GE.maxHealth) = 100;
                    game.mem.U8(info) = 1; game.mem.I32(info + 8) = game.mem.I32(info + 0x10) = 1900;
                    game.mem.U8(info + 0x18) = i == 2 ? (byte)1 : (byte)0;
                    game.mem.F32(info + 0x1c) = x; game.mem.F32(info + 0x20) = y;
                    game.mem.U32(info + 0x28) = 0x12340000u + (uint)i;
                }
                game.Actor_Threat(actor);
                rig.CheckEqual(game.Actor_GetTargetEntity(actor), fixture.Target == 0 ? 0u : entities[fixture.Target], "whole original threat selection with real managed scoring and SetEnemy");
                rig.CheckEqual(game.mem.I32(actor + 0xa50), fixture.Preferred, "whole threat preferred admission");
                rig.CheckEqual(game.mem.U8(actor + 0xa4c), fixture.Reaction, "whole threat selected reaction provenance");
                rig.CheckEqual(game.mem.I32(actor + 0xa80), fixture.Secondary.Length, "whole threat secondary tail ordering");
                for (int i = 0; i < fixture.Secondary.Length; ++i)
                    rig.CheckEqual(game.mem.U16(actor + 0xa84 + (uint)(20 * i)), (ushort)(game.mem.I32(entities[fixture.Secondary[i]] + GE.s_number) + 1), "whole threat secondary registry handle");
                for (int i = 1; i <= 3; ++i)
                    rig.CheckEqual(game.mem.I32(sentients[i] + 0x30), fixture.Target == i ? 1 : 0, "actual target attack-count publication");
            }
            game.Dvars.Dvar_SetIntFromSource(interval, 500, DvarSetSource.Internal);
            game.mem.I32(actor + 0xa68) = 2100; game.mem.I32(actor + 0xa50) = 123;
            byte[] before = game.mem.Bytes(actor, ActorSize).ToArray();
            game.Actor_Threat(actor);
            rig.Check(before.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)), "future cadence returns before any actor mutation");
            // Retire actual secondary and enemy producers; SetEnemy and registry
            // dissociation run without hooks or fabricated active publication.
            game.mem.I32(own + 0x2c) = 0; game.mem.U16(actor + 0xa6c) = 0;
            game.Sentient_Free(sentients[2]); game.G_FreeEntity(entities[2]);
            rig.CheckEqual(game.mem.U16(actor + 0xa84), (ushort)0, "whole caller secondary handle clears on real retirement");
            game.Sentient_Free(sentients[1]); game.G_FreeEntity(entities[1]);
            rig.CheckEqual(game.Actor_GetTargetEntity(actor), 0u, "whole caller enemy dissociates on real sentient retirement");
            rig.CheckEqual(game.mem.I32(sentients[1] + 0x30), 0, "real retirement removes enemy attacker count");
        }
        finally
        {
            for (int i = 0; i < floats.Length; ++i) game.Dvars.Dvar_SetFloatFromSource(game.Dvar(floats[i])!, saved[i], DvarSetSource.Internal);
            game.Dvars.Dvar_SetIntFromSource(interval, savedInterval, DvarSetSource.Internal);
            game.Dvars.Dvar_SetBoolFromSource(debug, savedDebug, DvarSetSource.Internal);
        }
        game.EntHandle_SetEnt(own + 0x40, 0); game.EntHandle_SetEnt(actor + 0xa84, 0); game.EntHandle_SetEnt(actor + 0xa98, 0);
        game.mem.U32(entities[0] + GL.gentity_t.actor) = 0;
        game.mem.U32(actor + 4) = game.mem.U32(actor + 8) = 0; game.Actor_ReleaseUnbound(actor);
        foreach (int i in new[] { 0, 3 }) { game.Sentient_Free(sentients[i]); game.G_FreeEntity(entities[i]); }
        game.G_FreeEntity(entities[4]);
    }

    [HudSuite("zombies-actor-secondary-selection")]
    static void ZombiesActorSecondarySelectionRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.TestInitializeSentientPool(); game.G_InitActors();
        uint[] entities = Enumerable.Range(0, 8).Select(_ => game.G_Spawn()).ToArray();
        uint[] sentients = entities.Select(e => game.Sentient_Alloc(e)).ToArray();
        uint actor = game.Actor_Alloc();
        game.mem.U32(actor + 4) = entities[0]; game.mem.U32(actor + 8) = sentients[0];
        game.mem.F32(entities[1] + 0x134) = 100f;
        for (int i = 0; i < entities.Length; ++i)
            game.mem.U32(game.Actor_SentientInfo(actor, sentients[i]) + 0x28) = 0x12340000u + (uint)i;
        ActorThreatCandidate C(int entity, int score, float distance, float x, float y) =>
            new(entities[entity], score, distance, x, y);
        // Captured from unchanged0090c3c0 plus actual writer/similarity/direction/
        // forward callees: target-selection/secondary-oracle.json.
        var cases = new (ActorThreatCandidate[] Input, int[] Selected, bool Enemy)[]
        {
            ([], [], true),
            ([C(2,0,300f,0f,1f)], [2], true),
            ([C(2,-5,300f,0f,1f), C(3,0,300f,0f,1f), C(4,0,300f,0f,1f)], [3], true),
            ([C(2,2,300f,0f,1f), C(3,3,300f,-1f,0f), C(4,4,300f,0f,-1f)], [2,4], true),
            ([C(1,99,300f,0f,1f), C(2,99,14.999f,0f,1f), C(3,99,2048.1f,0f,1f),
              C(4,99,300f,0f,0f), C(5,99,300f,1f,0f), C(6,0,15f,0f,1f), C(7,1,2048f,0f,-1f)], [5,6], true),
            ([C(2,-1,float.NaN,float.NaN,1f), C(3,0,300f,0f,1f)], [2,3], true),
            ([C(2,1,300f,0f,1f)], [], false)
        };
        foreach (var fixture in cases)
        {
            game.EntHandle_SetEnt(sentients[0] + 0x3c, fixture.Enemy ? entities[1] : 0);
            game.EntHandle_SetEnt(actor + 0xa84, entities[6]);
            game.EntHandle_SetEnt(actor + 0xa98, entities[7]);
            game.Actor_UpdateSecondaryTargets(actor, fixture.Input);
            rig.CheckEqual(game.mem.I32(actor + 0xa80), fixture.Selected.Length, "original whole secondary owner group count");
            rig.CheckEqual(game.mem.U8(actor + 0xaac), (byte)1, "original whole secondary owner hemisphere flag");
            for (int i = 0; i < fixture.Selected.Length; ++i)
            {
                int selected = fixture.Selected[i]; uint record = actor + 0xa84 + (uint)(20 * i);
                var input = fixture.Input.First(c => c.Entity == entities[selected]);
                rig.CheckEqual(game.mem.U16(record), (ushort)(game.mem.I32(entities[selected] + GE.s_number) + 1), "original whole secondary owner signed-score/tie selection");
                rig.CheckEqual(game.mem.U32(record + 0x10), 0x12340000u + (uint)selected, "real sentient-info nearest-node provenance");
                rig.CheckEqual(BitConverter.SingleToInt32Bits(game.mem.F32(record + 4)), BitConverter.SingleToInt32Bits(input.X), "secondary original X float bits");
                rig.CheckEqual(BitConverter.SingleToInt32Bits(game.mem.F32(record + 8)), BitConverter.SingleToInt32Bits(input.Y), "secondary original Y float bits");
                rig.CheckEqual(BitConverter.SingleToInt32Bits(game.mem.F32(record + 0xc)), BitConverter.SingleToInt32Bits(input.Distance), "secondary original distance float bits");
            }
            if (fixture.Selected.Length < 2)
                rig.CheckEqual(game.mem.U16(actor + 0xa98), (ushort)(game.mem.I32(entities[7] + GE.s_number) + 1), "native count reset retains unused handle ownership");
        }
        game.EntHandle_SetEnt(sentients[0] + 0x3c, entities[1]);
        game.Actor_UpdateSecondaryTargets(actor, [C(2,-1,300f,0f,1f), C(3,0,300f,0f,1f)]);
        game.Sentient_Free(sentients[2]); game.G_FreeEntity(entities[2]);
        rig.CheckEqual(game.mem.U16(actor + 0xa84), (ushort)(game.mem.I32(entities[3] + GE.s_number) + 1), "replacement dissociates the previous actual handle registry owner");
        game.Sentient_Free(sentients[3]); game.G_FreeEntity(entities[3]);
        rig.CheckEqual(game.mem.U16(actor + 0xa84), (ushort)0, "retiring selected entity clears its registered secondary handle");
        game.EntHandle_SetEnt(actor + 0xa84, 0); game.EntHandle_SetEnt(actor + 0xa98, 0);
        game.EntHandle_SetEnt(sentients[0] + 0x3c, 0);
        game.mem.U32(actor + 4) = game.mem.U32(actor + 8) = 0; game.Actor_ReleaseUnbound(actor);
        for (int i = 0; i < entities.Length; ++i)
            if (i != 2 && i != 3) { game.Sentient_Free(sentients[i]); game.G_FreeEntity(entities[i]); }
    }
}
