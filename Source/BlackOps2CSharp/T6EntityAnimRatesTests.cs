using T6.Content.LuiCod;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6EntityAnimRatesTests
{
    [HudSuite("zombies-air-gravity")]
    static void Rates(T6HudRig rig)
    {
        var rates = new T6EntityAnimRates();
        rates.Reset();
        for (int index = 0; index < T6EntityAnimRates.Count; ++index)
            rig.CheckEqual(rates.Client(index), 1f, "parser reset fills every client slot");
        rates.SetClient(61, .25f); rates.SetServer(61, .75f);
        rig.CheckEqual(rates.Client(61), .25f, "client callback owns its distinct mutable rate");
        rig.CheckEqual(rates.Server(61), .75f, "server script rate is distinct from client rate");
        rates.SetClient(-1, 0); rates.SetClient(62, 0);
        rig.CheckEqual(rates.Client(-1), 1f, "unsigned negative index reads one");
        rig.CheckEqual(rates.Client(62), 1f, "index62 reads one");
        rates.SetClient(2, -2);
        var state = new T6PlayerState { ClientNum = 2, Gravity = 800 };
        T6PmoveAir.ZombieGravity(state, 800, rates.Client);
        rig.CheckEqual(state.Gravity, -1600, "unclamped native callback rate scales bg_gravity in air movement");
        rates.Reset();
        rig.CheckEqual(rates.Client(61), 1f, "map restart resets mutable client state");
        rig.CheckEqual(rates.Server(61), 1f, "map restart resets mutable server state");
        var owner = T6EntityAnimRates.For(rig.Game.Database);
        var first = new T6PmoveHost(new ServerPmoveWorld(rig.Game), new T6MovementDvars()) { EntityAnimRates = owner };
        var second = new T6PmoveHost(new ServerPmoveWorld(rig.Game), new T6MovementDvars()) { EntityAnimRates = owner };
        float prior = owner.Client(3);
        try
        {
            first.EntityAnimRates.SetClient(3, .5f);
            rig.CheckEqual(((IT6PmoveHooks)second).ZombieClientGravityScale(3), .5f,
                "prediction and server hosts consume the same loaded bgame client owner");
        }
        finally { owner.SetClient(3, prior); }

        var instance = rig.Game.clientInst;
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {}, () => new(0, 10, false, false), () => 0);
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        GscVm.Scr_InitSystem(instance);
        var registry = world.ClientFields;
        rig.CheckEqual(registry.Fields.GetClientFieldSetFromSetName("allplayers"), ClientFieldSet.AllPlayersClient,
            "real client bgs routes authored allplayers to set3 rather than server set4");
        uint type = ClientFieldType.Float;
        var field = registry.Fields.RegisterClientFieldInternal(ClientFieldSet.AllPlayersClient,
            "gravity_native_callback", 1, 2, type, 0, 0, 1)!;
        field.floatMin = 0; field.floatMax = 1;
        registry.FinalizeRegistration();
        var callbacks = world.FieldCallbacks;
        var vm = instance.gScrVmPub;
        int bottom = vm.top;
        float oldRate = world.EntityAnimRates.Client(5);
        try
        {
            GscVm.Scr_AddString(instance, "gravity_native_callback\0"u8);
            GscVm.Scr_AddInt(instance, 1);
            GscVm.Scr_AddString(instance, "allplayers\0"u8);
            vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
            GscNatives.Function(0x007ce200)(instance);
            GscVm.Scr_ClearOutParams(instance);
            callbacks.ProcessSet(ClientFieldSet.AllPlayersClient, 0, 5, new Words(0), new Words(1), false, false, false);
            callbacks.Execute(instance, 0);
            rig.CheckEqual(world.EntityAnimRates.Client(5), 1f / 3f,
                "actual setupclientfieldanimspeedcallbacks binds received packed float to bgame client table");
        }
        finally
        {
            if (vm.outparamcount != 0) GscVm.Scr_ClearOutParams(instance);
            while (vm.top > bottom)
            {
                var value = instance.vmValues[vm.top--];
                GscVariable.RemoveRefToValue(instance, value.type, value.u);
            }
            vm.inparamcount = 0;
            world.EntityAnimRates.SetClient(5, oldRate);
        }
    }
    sealed class Words(uint value) : IClientFieldWords
    {
        uint word = value;
        public ref uint Word(uint offset) => ref word;
    }
}
