using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-expected-players")]
    static void ZombiesExpectedPlayersRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        rig.Check(!game.Database.IsZoneTypeLoaded(0x02000000), "mounted map fixture has no frontend zone and selects the real lobby branch");
        foreach (var client in game.svs_clients) client.state = 0;
        game.svs_clients[0].state = 1;
        game.svs_clients[1].state = 2;
        game.svs_clients[2].state = 3;
        game.svs_clients[3].state = 4;
        rig.CheckResult(rig.CallFn(0x006546e0), "int:1", "retail lobby minimum remains one instead of substituting three connected server slots");
    }
    [HudSuite("zombies-actor-fields")]
    static void ZombiesActorFieldsRegression(T6HudRig rig)
    {
        using var isolate = rig.Isolate();
        var game = rig.Game;
        game.G_InitActors();
        game.TestInitializeSentientPool();
        uint entity = game.G_Spawn(), actor = game.Actor_Alloc();
        uint sentient = game.TestSentientAllocate(entity);
        var self = new T6HudRig.EntityArg(game.mem.I32(entity + GE.s_number));
        // This unit fixture connects real allocation producers only to exercise
        // VM fields. It deliberately does not claim SP_actor or natural spawn.
        game.mem.U32(entity + GL.gentity_t.actor) = actor;
        game.mem.U32(actor + 4) = entity;
        game.mem.U32(actor + 8) = sentient;
        int ActorField(string name) => Array.FindIndex(GameFields.ActorFields, entry => entry.Name == name) | 0x4000;
        int SentientField(string name) => Array.FindIndex(GameFields.SentientFields, entry => entry.Name == name) | 0x2000;
        rig.CheckResult(rig.GetField(self, ActorField("interval")), "float:96", "actual allocated actor interval through VM field bridge");
        rig.CheckResult(rig.GetField(self, ActorField("isdog")), "int:0", "ZM species has no dog classification");
        game.mem.I32(actor + 0xc) = 3;
        rig.CheckResult(rig.GetField(self, ActorField("isdog")), "int:1", "paired ZM helper classifies species3 as a dog");
        game.mem.I32(actor + 0xc) = 2;
        uint entityId = GscVariable.Scr_GetEntityId(game.inst, game.mem.I32(entity + GE.s_number), 0, 0);
        uint allowDeath = GscObjCompiler.SL_GetCanonicalString(game.inst, "allowdeath", false);
        int stackBefore = game.inst.gScrVmPub.top;
        GscVariable.SetVariableEntityFieldValue(game.inst, entityId, allowDeath, new VariableValue { type = 7, intValue = 1 });
        rig.CheckEqual(game.inst.gScrVmPub.top, stackBefore, "native field bridge returns to caller stack instead of setter scratch");
        GscVm.Scr_AddInt(game.inst, 123);
        rig.CheckEqual(game.inst.gScrVmPub.top, stackBefore + 1, "next VM argument uses the real caller stack after native setter");
        game.inst.gScrVmPub.inparamcount = 0;
        --game.inst.gScrVmPub.top;
        rig.CheckResult(rig.SetField(self, ActorField("allowdeath"), 1), "none", "script enables actor death byte");
        rig.CheckEqual(game.mem.U8(actor + 0x1da), (byte)1, "allowdeath writes paired actor byte without clobbering adjacent flags");
        rig.CheckEqual(game.mem.U8(actor + 0x1db), (byte)0, "adjacent delayeddeath remains unmodified");
        rig.CheckResult(rig.SetField(self, ActorField("lookforward"), new T6HudRig.VectorArg(1, 2, 3)),
            "error:actor field lookforward is read-only", "actor readonly field rejects VM mutation");
        rig.CheckResult(rig.GetField(self, SentientField("aiteam")), "string:spectator", "sentient allocation's team uses native team-name conversion");
        rig.CheckResult(rig.SetField(self, SentientField("ignoreme"), 1), "none", "generic sentient byte setter is owned");
        rig.CheckEqual(game.mem.U8(sentient + 0x14), (byte)1, "sentient ignore byte reaches authentic source offset");
        rig.CheckEqual(game.mem.U8(sentient + 0x15), (byte)0, "ignoreall is not clobbered by ignoreme");
        rig.CheckResult(rig.SetField(self, SentientField("maxvisibledist"), 300f), "none", "sentient float setter reaches native VM bridge");
        rig.CheckResult(rig.GetField(self, SentientField("maxvisibledist")), "float:300", "sentient float getter returns updated value");
        rig.CheckResult(rig.SetField(self, SentientField("enemy"), self), "error:sentient property 'enemy' is read-only", "read-only enemy setter cannot bypass perception owner");
    }
}
