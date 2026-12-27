using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientSoundEmitterTests
{
    [HudSuite("client-sound-emitters")]
    static void Commands(T6HudRig rig)
    {
        bool initialized = false;
        var owner = new T6SndEmitterCommands(() => initialized);
        var command = new T6SndEmitterCommands.Command(T6SndEmitterCommands.Kind.PlayLine,
            0x80123456, new(1.25f, -2.5f, -0.0f), new(5.75f, 6.25f, 7.5f));
        rig.Check(!owner.Submit(command) && owner.Count == 0, "uninitialized device never allocates a source command");
        rig.Check(!owner.TryTake(out _), "uninitialized output cannot consume a command");
        initialized = true;
        for (int i = 0; i < 1023; ++i)
            rig.Check(owner.Submit(command with { Alias = (uint)i + 1 }), "source ring accepts each usable slot");
        rig.Check(!owner.Submit(command), "source ring preserves sentinel slot and rejects overflow");
        for (int i = 0; i < 1023; ++i)
        {
            rig.Check(owner.TryTake(out var actual), "source command remains available to genuine consumer");
            rig.CheckEqual(actual.Alias, (uint)i + 1, "commands preserve publication order");
            rig.CheckEqual(actual.First, command.First, "first fractional origin remains immutable");
            rig.CheckEqual(actual.Second, command.Second, "second fractional origin remains immutable");
            rig.CheckEqual(actual.Type, command.Type, "source command retains original type");
        }
        rig.Check(!owner.TryTake(out _), "consumption retires queue ownership");
        owner.Submit(command); owner.Close();
        rig.Check(owner.Count == 0 && !owner.Submit(command) && !owner.TryTake(out _), "shutdown clears and permanently closes command owner");
        rig.CheckEqual(T6SndEmitterCommands.HashName(""u8), 0u, "empty alias has original zero hash");
        rig.CheckEqual(T6SndEmitterCommands.HashName("A"u8), 0x1505u * 0x1003fu + 97u, "source hash uses original seed and multiplier");
        rig.CheckEqual(T6SndEmitterCommands.HashName("Raid_Wind"u8), T6SndEmitterCommands.HashName("raid_wind\0ignored"u8), "alias hashing is C-locale insensitive and zero terminated");
    }

    [HudSuite("client-sound-emitters")]
    static void RegisteredUninitializedWrappers(T6HudRig rig)
    {
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {},
            () => new(0, 0, false, false), () => 0);
        var instance = rig.Game.clientInst;
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        GscVm.Scr_InitSystem(instance);
        try
        {
            foreach (uint address in new uint[] { 0x007bf300, 0x007bf340, 0x007bf380, 0x007bf3d0 })
            {
                var vm = instance.gScrVmPub;
                int bottom = vm.top;
                bool line = address >= 0x007bf380;
                try
                {
                    if (line) GscVm.Scr_AddVector(instance, new float[] { 1.125f, 2.25f, 3.5f });
                    GscVm.Scr_AddVector(instance, new float[] { -4.25f, 5.5f, -0.0f });
                    GscVm.Scr_AddString(instance, "raid_wind\0"u8);
                    vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
                    GscNatives.Function(address)(instance);
                    rig.CheckEqual(vm.inparamcount, 0u, "registered source emitter returns no script value");
                    rig.Check(world.SoundEmitters == null || world.SoundEmitters.Count == 0,
                        "genuine uninitialized session does not claim emitter playback or command admission");
                }
                finally
                {
                    GscVm.Scr_ClearOutParams(instance);
                    rig.CheckEqual(vm.top, bottom, "registered emitter releases owned string and vector arguments");
                    vm.inparamcount = 0;
                }
            }
        }
        finally { GscVm.Scr_ShutdownSystem(instance, true); }
    }
}
