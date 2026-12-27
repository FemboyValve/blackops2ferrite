using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-damage")]
    static void ActorDamageCallbackRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_ParseHitLocDmgTable();
        game.G_SetupWeaponDef();
        rig.ConnectPlayer(1, 2);
        var instance = game.inst;
        var previousMemory = instance.scriptMemory;
        var previousObserver = instance.OpcodeObserver;
        var previousRunner = game.Scripts;
        uint previousCallback = game.g_scr_data.gametype_actordamage;
        using var database = new XAssetDatabase(Directory.GetCurrentDirectory(), "english");
        instance.scriptMemory = new GscScriptMemory(database, null);
        const uint entry = 0x1000;
        instance.scriptMemory.Memory.Map(entry, 3, "actor damage real VM callback fixture");
        instance.scriptMemory.Memory.Span(entry, 3)[0] = GscOp.OP_ClearParams;
        instance.scriptMemory.Memory.Span(entry, 3)[1] = GscOp.OP_CheckClearParams;
        instance.scriptMemory.Memory.Span(entry, 3)[2] = GscOp.OP_End;
        game.g_scr_data.gametype_actordamage = entry;
        game.Scripts = VmServerScriptRunner.Instance;
        var calls = new List<string[]>();
        uint? observedSelf = null;
        instance.OpcodeObserver = (inst, position, opcode, top) =>
        {
            previousObserver?.Invoke(inst, position, opcode, top);
            if (position != entry) return;
            calls.Add(Enumerable.Range(0, 11).Select(i => rig.Format(inst.vmValues[top - i])).ToArray());
            uint selfObject = inst.gScrVarGlob.objectVariableValue[inst.gFs.localId].u_f_next;
            ref var self = ref inst.gScrVarGlob.objectVariableValue[selfObject];
            observedSelf = (self.w & 0x7f) == VarType.VAR_ENTITY ? self.u_f_next : uint.MaxValue;
        };
        game.G_InitActors();
        uint actor = game.Actor_Alloc(), target = game.G_Spawn(), attacker = T6GameMemory.Ent(1);
        game.mem.U32(target + GL.gentity_t.actor) = actor;
        game.mem.U32(actor + 4) = target;
        game.mem.U8(target + GE.takedamage) = 1;
        game.mem.I32(target + GE.health) = 100;
        game.mem.I32(actor + 0x1bc8) = 1;
        int stack = instance.gScrVmPub.top;
        uint parameters = instance.gScrVmPub.inparamcount;
        byte[] actorBefore = game.mem.Bytes(actor, ActorSize).ToArray();
        byte[] entityBefore = game.mem.Bytes(target, GL.gentity_t.Size).ToArray();
        try
        {
            void Hit(int damage = 40, int mod = Mod.RifleBullet, int hit = 2, uint source = 0,
                uint cause = 0, uint weapon = 0, float[]? point = null, float[]? direction = null) =>
                game.G_Damage(target, cause, source, direction, point, damage, 0x123, mod, weapon, hit, 0, 0, -7, 65535);
            Hit(source: attacker, cause: attacker, point: [1, 2, 3], direction: [0, 0, 1]);
            rig.CheckEqual(calls.Count, 1, "actual G_Damage actor dispatch executes the mounted VM callback");
            rig.Check(observedSelf == (uint)game.mem.I32(target + GE.s_number), "callback VM self is the damaged entity");
            rig.CheckEqual(string.Join(" | ", calls[0]),
                "object20 | object20 | int:60 | int:291 | string:MOD_RIFLE_BULLET | string:none | vector:(1, 2, 3) | vector:(0, 0, 1) | string:head | int:-7 | int:65535",
                "all eleven actual VM arguments retain native order, vector values and unsigned bone index");
            Hit(1, hit: 9);
            rig.CheckEqual(calls[^1][2], "int:1", "truncated scaled damage is clamped after multiplication");
            Hit(mod: Mod.Melee);
            rig.CheckEqual(calls[^1][2], "int:40", "melee preserves input damage before callback");
            Hit(mod: -1, weapon: 0xff);
            rig.CheckEqual(calls[^1][4], "string:badMOD", "unsigned invalid means of death maps to badMOD");
            rig.Check(calls[^1][0] == "undefined" && calls[^1][1] == "undefined" &&
                calls[^1][6] == "undefined" && calls[^1][7] == "undefined", "missing entities and vectors remain undefined");
            rig.CheckEqual(calls[^1][5], "string:none", "unset weapon without sources resolves to none");
            Hit(weapon: 0xff, source: attacker);
            rig.CheckEqual(calls[^1][5], "string:none", "unset weapon falls back to actual attacker weapon");
            int count = calls.Count;
            Hit(0); Hit(-1); Hit(hit: HitLocShield);
            game.mem.U8(target + GE.takedamage) = 0; Hit();
            game.mem.U8(target + GE.takedamage) = 1;
            game.mem.I32(actor + 0x1bc8) = 0; Hit();
            game.mem.I32(actor + 0x1bc8) = 1;
            rig.CheckEqual(calls.Count, count, "zero/negative damage, shield, disabled damage and dead physics never start callback");
            rig.Check(actorBefore.AsSpan().SequenceEqual(game.mem.Bytes(actor, ActorSize)) &&
                entityBefore.AsSpan().SequenceEqual(game.mem.Bytes(target, GL.gentity_t.Size)),
                "native dispatch leaves all health, points, death and actor bytes to authored script policy");
            rig.Check(instance.gScrVmPub.top == stack && instance.gScrVmPub.inparamcount == parameters &&
                instance.gScrVmPub.function_count == 0, "completed real VM callback releases arguments and thread execution frame");
        }
        finally
        {
            instance.OpcodeObserver = previousObserver;
            instance.scriptMemory = previousMemory;
            game.Scripts = previousRunner;
            game.g_scr_data.gametype_actordamage = previousCallback;
            game.mem.U32(target + GL.gentity_t.actor) = 0;
            game.mem.U32(actor + 4) = 0;
            game.Actor_ReleaseUnbound(actor);
            game.G_FreeEntity(target);
        }
    }

    [HudSuite("zombies-actor-damage")]
    static void ActorDamageOriginalConversionRegression(T6HudRig rig)
    {
        //32 whole unchanged original CRT executions, dual feature domains.
        // Input caller only FLD-loads binary64 and jumps to00a6eaf0.
        (double Input, uint X87, uint Sse2)[] fixtures =
        [
            (0d, 0, 0), (-0d, 0, 0), (.9d, 0, 0), (-.9d, 0, 0),
            (1.9d, 1, 1), (-1.9d, 0xffffffff, 0xffffffff),
            (2147483647d, 0x7fffffff, 0x7fffffff),
            (2147483648d, 0x80000000, 0x80000000),
            (-2147483648d, 0x80000000, 0x80000000),
            (-2147483649d, 0x7fffffff, 0x80000000),
            (4294967296d, 0, 0x80000000), (4294967297d, 1, 0x80000000),
            (9223372036854775808d, 0, 0x80000000),
            (double.PositiveInfinity, 0, 0x80000000),
            (double.NegativeInfinity, 0, 0x80000000),
            (double.NaN, 0, 0x80000000),
        ];
        foreach (var fixture in fixtures)
        {
            rig.CheckEqual(unchecked((uint)ActorDamageConvert(fixture.Input, false)), fixture.X87,
                "whole original x87 FISTP/correction EAX");
            rig.CheckEqual(unchecked((uint)ActorDamageConvert(fixture.Input, true)), fixture.Sse2,
                "whole original FSTP64/CVTTSD2SI EAX");
        }
    }
}
