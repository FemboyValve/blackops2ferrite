using System.Text;
using T6.Content.Gsc;
using static T6.Content.Gsc.VarType;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    static int[] QueryActorSpeciesArray(T6HudRig rig, params string[] args)
    {
        var inst = rig.Inst; var vm = inst.gScrVmPub; int bottom = vm.top;
        var values = args.Select(s => new VariableValue(VAR_STRING,
            inst.sl.SL_GetString([.. Encoding.Latin1.GetBytes(s), 0], 0, 0xe))).ToArray();
        for (int i = values.Length - 1; i >= 0; --i) inst.vmValues[++vm.top] = values[i];
        foreach (var value in values) GscVariable.AddRefToValue(inst, value.type, value.u);
        vm.outparamcount = (uint)values.Length; vm.inparamcount = 0;
        try
        {
            GscNatives.Function(0x00841dd0)(inst);
            var top = inst.vmValues[vm.top];
            var glob = inst.gScrVarGlob;
            rig.Check(vm.inparamcount == 1 && top.type == VAR_POINTER &&
                (glob.objectVariableValue[top.u].w & 0x7f) == VAR_ARRAY,
                "getaispeciesarray pushes exactly one real VM array");
            int size = (int)glob.objectVariableValue[top.u].u_f_next;
            var result = new int[size];
            for (uint i = 0; i < size; ++i)
            {
                uint child = GscVariable.FindVariable(inst, top.u, (i + 0xff800000u) & 0xffffff);
                ref var value = ref glob.childVariableValue[child];
                rig.Check(value.type == VAR_POINTER &&
                    (glob.objectVariableValue[value.u].w & 0x7f) == VAR_ENTITY,
                    "species array retains native entity objects");
                result[i] = (int)(glob.objectVariableValue[value.u].u_f_next & 0x3fff);
            }
            return result;
        }
        finally
        {
            if (vm.outparamcount != 0) GscVm.Scr_ClearOutParams(inst);
            while (vm.top > bottom)
            {
                GscVariable.RemoveRefToValue(inst, inst.vmValues[vm.top].type, inst.vmValues[vm.top].u);
                --vm.top;
            }
            vm.inparamcount = 0;
            foreach (var value in values) GscVariable.RemoveRefToValue(inst, value.type, value.u);
        }
    }

    [HudSuite("zombies-actor-species")]
    static void ZombiesActorSpeciesRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_InitActors(); game.TestInitializeSentientPool();
        uint Record(int number, int team, int species, int alive = 1, byte delayed = 0)
        {
            uint entity = T6GameMemory.Ent(number);
            game.mem.U8(entity + GE.r_inuse) = 1;
            game.mem.I32(entity + GE.s_number) = number;
            uint sentient = game.TestSentientAllocate(entity), actor = game.Actor_Alloc();
            game.mem.U32(actor + 4) = entity; game.mem.U32(actor + 8) = sentient;
            game.mem.I32(sentient + 4) = team;
            game.mem.I32(actor + 0xc) = species;
            game.mem.I32(actor + 0x1bc8) = alive;
            game.mem.U8(actor + 0x1db) = delayed;
            return actor;
        }
        Record(62, 1, 0); Record(63, 1, 1); Record(64, 1, 2); Record(65, 1, 3);
        Record(66, 2, 2); Record(67, 1, 2, alive: 0); Record(68, 1, 2, delayed: 2);
        uint inactive = Record(69, 1, 2); game.mem.U8(inactive) &= 0xfe;
        Record(70, 0, 2); Record(71, 9, 2); Record(72, 1, 7); Record(73, 1, 2, alive: -1);
        void Check(string[] args, int[] expected, string message) =>
            rig.Check(QueryActorSpeciesArray(rig, args).SequenceEqual(expected), message);
        Check([], [62, 63, 64, 65, 66, 72, 73], "default includes all live species and excludes none/spectator");
        Check(["allies"], [62, 63, 64, 65, 72, 73], "omitted species includes dogs and unknown species in actor slot order");
        Check(["allies", "all"], [62, 63, 64, 65, 72, 73], "explicit all species matches omitted species");
        Check(["allies", "dog"], [62], "ZM dog species zero");
        Check(["allies", "bigdog"], [63], "ZM bigdog species one");
        Check(["allies", "zombie"], [64, 73], "ZM zombie species two requires nonzero alive and zero delayed death");
        Check(["allies", "zombie_dog"], [65], "ZM zombie dog species three");
        Check(["all", "zombie"], [64, 66, 73], "all team mask spans ordinary teams only");
        Check(["none", "zombie"], [70], "explicit none includes team zero");
        Check(["spectator", "zombie"], [71], "explicit spectator includes team nine");
        Check(["axis", "dog"], [], "no matching actor returns an actual empty VM array");
        rig.CheckResult(rig.CallFn(0x00841dd0, "allies", "human"),
            "error:unknown species 'human' (should be human, dog, bigdog or all)",
            "preserves retail ZM species names and stale native error text");
        rig.CheckResult(rig.CallFn(0x00841dd0, "bogus", "zombie"),
            "error:'bogus' is an illegal team string. Must be allies, axis, team3, team4, team5, team6, team7, team8, none, or spectator.",
            "team validation precedes species validation");
        rig.CheckResult(rig.CallFn(0x00841dd0, "allies", "axis"),
            "error:unknown species 'axis' (should be human, dog, bigdog or all)",
            "second parameter is a species rather than another team mask");
    }
}
