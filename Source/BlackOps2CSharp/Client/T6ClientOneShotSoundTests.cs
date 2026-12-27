using System.Numerics;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6ClientOneShotSoundTests
{
    [HudSuite("client-one-shot-sound-vm")]
    static void Wrappers(T6HudRig rig)
    {
        var world = new T6ClientScriptWorld(rig.Game, rig.ClientEngine, () => {},
            () => new(0, 0, false, false), () => 0);
        var instance = rig.Game.clientInst;
        using var runtime = new T6ClientScriptRuntime(instance, rig.Game.ClientScriptEnvironment, world, _ => 0);
        GscVm.Scr_InitSystem(instance);
        instance.gScrVmPub.debugCode = true;
        int serverTop = rig.Inst.gScrVmPub.top;
        int evaluatedRequests = 0;
        world.AudioContext.CaptureEvaluatedSoundPose = _ => { ++evaluatedRequests; return new(11, 13, 17); };
        try
        {
            Call(0x007be400, () =>
            {
                GscVm.Scr_AddString(instance, "sound_fixture"u8);
                GscVm.Scr_AddInt(instance, 0);
            });
            rig.CheckEqual(evaluatedRequests, 0, "function default position reads source reserved world slot");
            Call(0x007be5a0, () =>
            {
                GscVm.Scr_AddVectorInternal(instance, new float[] { 3, 5, 7 });
                GscVm.Scr_AddString(instance, "sound_fixture"u8);
                GscVm.Scr_AddInt(instance, 0);
            }, new(7, 0, 0));
            rig.CheckEqual(evaluatedRequests, 0, "exact-three method uses explicit vector without reading centity pose");
            Call(0x007be5a0, () =>
            {
                GscVm.Scr_AddFloat(instance, .25f);
                GscVm.Scr_AddInt(instance, 123); // Source exact-four intentionally ignores argument2.
                GscVm.Scr_AddString(instance, "sound_fixture"u8);
                GscVm.Scr_AddInt(instance, 0);
            }, new(7, 0, 0));
            rig.CheckEqual(evaluatedRequests, 1, "exact-four method reads real pose and ignores nonvector argument2");
            rig.CheckEqual(rig.Inst.gScrVmPub.top, serverTop, "one-shot wrappers preserve separate server VM stack");
        }
        finally
        {
            world.AudioContext.Clear();
            GscVm.Scr_ShutdownSystem(instance, true);
        }

        void Call(uint address, Action push, scr_entref_t? reference = null)
        {
            var vm = instance.gScrVmPub;
            int bottom = vm.top;
            try
            {
                push(); vm.outparamcount = vm.inparamcount; vm.inparamcount = 0;
                if (reference is { } entity) GscNatives.Method(address)(instance, entity);
                else GscNatives.Function(address)(instance);
                rig.CheckEqual(vm.inparamcount, 1u, "one-shot wrapper returns one client-owned VM value");
                var result = instance.vmValues[vm.top];
                rig.CheckEqual(result.type, VarType.VAR_INTEGER, "one-shot source returns integer playback result");
                rig.CheckEqual(unchecked((int)result.u), -1, "disabled source driver returns actual negative playback result");
            }
            finally
            {
                if (vm.outparamcount != 0) GscVm.Scr_ClearOutParams(instance);
                while (vm.top > bottom)
                {
                    var retired = instance.vmValues[vm.top--];
                    GscVariable.RemoveRefToValue(instance, retired.type, retired.u);
                }
                vm.inparamcount = 0;
                rig.CheckEqual(vm.top, bottom, "one-shot wrapper retires inputs and result references");
            }
        }
    }

    [HudSuite("client-one-shot-sound")]
    static void Sounds(T6HudRig rig)
    {
        var owner = new T6ClientAudioContext(() => false);
        rig.CheckEqual(owner.PlayOneShot(new(0, 1022, 123, Vector3.One, 0, 1)), -1,
            "genuine disabled SND_Playback returns negative1 rather than a fabricated playbackID");
        rig.CheckEqual(owner.PlayOneShot(new(0, 1022, 0, Vector3.One, 0, 1)), -1,
            "CG_PlaySoundWithHandle rejects hash0");
        rig.CheckEqual(owner.SoundPose(1022), Vector3.Zero, "reserved source sound slot starts zero-cleared");
        bool failed = false;
        try { owner.SoundPose(0); } catch (GscTrapException) { failed = true; }
        rig.Check(failed, "active sound poses require actual evaluated cgame ownership");
        owner.CaptureEvaluatedSoundPose = entity => new(entity, 2, 3);
        rig.CheckEqual(owner.SoundPose(7), new Vector3(7, 2, 3), "actual evaluated pose publication is retained");
        failed = false;
        try { owner.SoundPose(1024); } catch (GscTrapException) { failed = true; }
        rig.Check(failed, "fake-entity index cannot escape original sound centity allocation");
        rig.CheckEqual(T6ClientAudioContext.SoundVolume(-1), 0f, "negative volume clamps0");
        rig.CheckEqual(T6ClientAudioContext.SoundVolume(2), 1f, "volume above1 clamps1");
        rig.CheckEqual(T6ClientAudioContext.SoundVolume(0.25f), 0.25f, "fractional volume retained");
        rig.Check(float.IsNaN(T6ClientAudioContext.SoundVolume(float.NaN)), "unordered source volume retains NaN");
        rig.CheckEqual(BitConverter.SingleToInt32Bits(T6ClientAudioContext.SoundVolume(-0f)), 0, "source volume signed-zero store is positive0");
        rig.CheckEqual(T6ClientAudioContext.SoundFade(32), (short)32000, "source fade seconds use float multiply then signed16milliseconds");
        rig.CheckEqual(T6ClientAudioContext.SoundFade(float.NaN), (short)0, "unordered fade conversion retains x86 indefinite low16zero");
        var initialized = new T6ClientAudioContext(() => true);
        failed = false;
        try { initialized.PlayOneShot(new(0, 1022, 1, Vector3.Zero, 0, 1)); } catch (GscTrapException) { failed = true; }
        rig.Check(failed, "initialized output requires genuine voice/playback/DSP admission");

        var poses = new T6ClientAudioContext(() => false);
        var cgame = new LuiCodCgame { clientNum = 3 };
        int ordinaryRequests = 0;
        var binding = new T6ClientAudioPoseOwner(poses, cgame, entity =>
        {
            ++ordinaryRequests;
            return new(entity, 19, 23);
        });
        rig.CheckEqual(poses.SoundPose(3), new Vector3(3, 19, 23),
            "a player the presentation has not drawn has the cgame pose resolver's pose");
        cgame.PublishRenderedEntityPose(3, new(31, 37, 41));
        rig.CheckEqual(poses.SoundPose(3), new Vector3(31, 37, 41),
            "local player sound consumes published predicted actor pose");
        rig.CheckEqual(poses.SoundPose(71), new Vector3(71, 19, 23),
            "ordinary entity sound delegates to evaluated received model owner");
        rig.CheckEqual(poses.SoundPose(1022), Vector3.Zero, "world sound stays zero even with active pose provider");
        rig.CheckEqual(ordinaryRequests, 2, "reserved world slot never reaches the cgame pose resolver");
        cgame.clientEntities[3].poseOriginValid = false;
        rig.CheckEqual(poses.SoundPose(3), new Vector3(3, 19, 23),
            "a removed player's drawn pose is not reused: the resolver answers");
        binding.Dispose();
        rig.Check(poses.CaptureEvaluatedSoundPose is null, "pose owner retirement detaches its own delegate");
        binding.Dispose();
        using var replacement = new T6ClientAudioPoseOwner(poses, cgame, entity => new(entity, 43, 47));
        binding.Dispose();
        rig.CheckEqual(poses.SoundPose(71), new Vector3(71, 43, 47),
            "old pose retirement cannot detach replacement owner");
        poses.Clear();
        rig.Check(poses.CaptureEvaluatedSoundPose is null, "audio level retirement releases presentation callback");
    }
}
