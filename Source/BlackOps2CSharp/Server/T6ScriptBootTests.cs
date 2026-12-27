using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("script-boot-entity-lifecycle")]
    static void ScriptBootEntityLifecycle(T6HudRig rig)
    {
        var game = rig.Game;
        var instance = game.inst;
        rig.Check(instance.gScrVarPub.bInited && game.clientInst.gScrVarPub.bInited,
            "process boot calls full Scr_Init for both script instances");
        rig.Check(game.clientInst.gScrVarPub.tempVariable != 0 &&
            game.clientInst.gScrVarPub.timeArrayId == 0 && game.clientInst.gScrVarPub.levelId == 0,
            "client VM boot creates its stack temporary without admitting a cgame system");

        uint entity = game.G_Spawn();
        int number = game.mem.I32(entity + GE.s_number);
        uint retained = GscVariable.Scr_GetEntityId(instance, number, 0, 0);
        GscVariable.AddRefToObject(instance, retained);
        // A script can retain the object after native deletion. The native slot
        // must leave the class array immediately and cannot revive that reference.
        game.G_FreeEntity(entity);
        rig.Check(GscVariable.FindEntityId(instance, number, 0, 0) == 0 &&
            (instance.gScrVarGlob.objectVariableValue[retained].w & 0x1f) == VarType.VAR_DEAD_ENTITY,
            "G_FreeEntity retires its script identity before clearing and recycling the native slot");
        rig.Check(instance.gScrVarPub.freeEntList == retained,
            "native entity deletion queues its retained dead script object for VM cleanup");

        var memory = instance.scriptMemory!.Memory;
        const uint code = 0x1100;
        memory.Map(code, 16, "script boot retained-entity isdefined regression");
        memory.Span(code, 16).Clear();
        memory.Span(code, 5)[0] = GscOp.OP_ClearParams;
        memory.Span(code, 5)[1] = GscOp.OP_CheckClearParams;
        memory.Span(code, 5)[2] = GscOp.OP_GetSelf;
        memory.Span(code, 5)[3] = GscOp.OP_IsDefined;
        memory.Span(code, 5)[4] = GscOp.OP_Return;
        try
        {
            CheckDefined(0, "authored OP_IsDefined treats a retained deleted entity as undefined");
            GscVariable.Scr_FreeEntityList(instance);
            rig.Check(instance.gScrVarPub.freeEntList == 0 &&
                (instance.gScrVarGlob.objectVariableValue[retained].w & 0x1f) == VarType.VAR_DEAD_ENTITY,
                "VM cleanup drains the dead entity queue while preserving a script's outstanding reference");
            int previousTime = game.level_time;
            game.level_time += 500;
            uint replacement = game.G_Spawn();
            game.level_time = previousTime;
            uint replacementId = GscVariable.Scr_GetEntityId(instance, number, 0, 0);
            rig.Check(replacement == entity && replacementId != retained &&
                (instance.gScrVarGlob.objectVariableValue[replacementId].w & 0x1f) == VarType.VAR_ENTITY,
                "G_Spawn reuses the native slot with a distinct live script identity");
            CheckDefined(0, "slot reuse leaves the old script reference undefined");
            game.G_FreeEntity(replacement);
            GscVariable.Scr_FreeEntityList(instance);
        }
        finally
        {
            memory.Unmap(code);
            GscVariable.RemoveRefToObject(instance, retained);
        }

        void CheckDefined(uint expected, string description)
        {
            GscVariable.AddRefToObject(instance, retained);
            uint thread = (uint)typeof(GscVm).GetMethod("AllocThread",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(null, [instance, retained])!;
            uint executed = GscVm.VM_Execute(instance, thread, code, 0);
            var result = instance.vmValues[instance.gScrVmPub.top];
            rig.Check(result.type == VarType.VAR_INTEGER && result.u == expected, description);
            GscVariable.RemoveRefToValue(instance, result.type, result.u);
            instance.vmValues[instance.gScrVmPub.top].type = VarType.VAR_UNDEFINED;
            --instance.gScrVmPub.top;
            --instance.gScrVmPub.inparamcount;
            GscVariable.RemoveRefToObject(instance, executed);
        }
    }
}
