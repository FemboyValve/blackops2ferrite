using System.Buffers.Binary;
using T6.Content.Gsc;

namespace T6.Game;

internal static partial class T6ClientScriptEntityTests
{
    // playloopsound / stoploopsound / isplayingloopsound / setloopstate on a client script entity, and the fade of a
    // stopping loop in the entity's frame. The rig's sound device is not initialised (g_snd.init 0).
    [HudSuite("csc-client-loop-sounds")]
    static void LoopSounds(T6HudRig rig)
    {
        using var f = new Fixture(rig);
        var world = f.World;
        f.Admit();
        int number = f.Spawn(10, 20, 30, "script_origin");
        byte[] image = world.FakeEntities.FindEntity(number)!.Image;
        uint Id() => BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.loopSoundId));
        short Fade() => BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.loopSoundFade));
        int Playing() { var value = f.On(0x007becd0, number); return value.type == VarType.VAR_INTEGER ? unchecked((int)value.u) : -99; }
        void Frame() { f.Reset(); f.Runtime.Frame(); }
        uint alias = T6SndEmitterCommands.HashName("amb_test_loop"u8);

        rig.CheckEqual(Playing(), 0, "no loop yet");
        var played = f.On(0x007be990, number, "amb_test_loop");
        rig.Check(played.type == VarType.VAR_INTEGER && unchecked((int)played.u) == -1, "playloopsound answers the playback id: -1 without an initialised device");
        rig.Check(Id() == alias && alias != 0 && Fade() == 0, "playloopsound stores SND_HashName of the alias, with no fade");
        rig.CheckEqual(Playing(), 1, "isplayingloopsound reads the stored id");
        f.On(0x007be990, number, "amb_test_loop", 2f);
        rig.CheckEqual((int)Fade(), 2000, "a fade is stored in milliseconds");
        rig.CheckEqual(f.Error(() => f.On(0x007be990, number, "amb_other_loop", 33f)),
            "playloopsound: invalid fade value 33.000000. it must be between 0 and 32 seconds.", "a fade over 32 seconds");
        rig.Check(Id() == T6SndEmitterCommands.HashName("amb_other_loop"u8), "the alias is stored before the fade is checked");
        Frame();
        rig.Check(Id() != 0, "a playing loop survives the entity's frame");

        // stoploopsound without a fade ends the loop at once.
        f.On(0x007beb80, number);
        rig.Check(Id() == 0 && Fade() == 0, "stoploopsound clears the id and the fade");
        rig.CheckEqual(Playing(), 0, "isplayingloopsound after the stop");
        f.On(0x007beb80, number, 1f);
        rig.Check(Id() == 0 && Fade() == 0, "stoploopsound without a loop does nothing");

        // With a fade the id stays; the frames count the negative fade up by cg.frametime.
        f.On(0x007be990, number, "amb_test_loop");
        f.On(0x007beb80, number, 1f);
        rig.Check(Id() == alias && Fade() == -1000, "a fading stop keeps the id and stores the fade negative");
        rig.CheckEqual(f.Error(() => f.On(0x007beb80, number, -1f)),
            "stoploopsound: invalid fade value -1.000000. it must be between 0 and 32 seconds.", "a negative stop fade");
        int clock = rig.ClientEngine.cgArray!.time;
        Frame();
        rig.Check(Id() == alias && Fade() == -1000, "a frame the cgame clock did not advance in fades nothing");
        void Step() { f.SetClientTime(clock += 400); Frame(); }
        Step();
        rig.Check(Id() == alias && Fade() == -600, "one frame of the fade");
        Step();
        rig.Check(Id() == alias && Fade() == -200, "two frames of the fade");
        Step();
        rig.Check(Id() == 0 && Fade() == 0, "the loop ends when the fade reaches 0");

        // setloopstate validates its rates; the command itself needs the device.
        rig.Check(f.Error(() => f.On(0x007bedd0, number, "amb_test_loop", 1f, 1f)) == null, "setloopstate with the default rates");
        rig.CheckEqual(f.Error(() => f.On(0x007bedd0, number, "amb_test_loop", 1f, 1f, float.NaN)), "attenuationRate cannot be NAN.", "a NaN attenuation rate");
        rig.CheckEqual(f.Error(() => f.On(0x007bedd0, number, "amb_test_loop", 1f, 1f, 1f, float.PositiveInfinity)), "pitchRate cannot be NAN.", "a non-finite pitch rate");

        var classRef = new scr_entref_t((ushort)number, 1, 0);
        rig.CheckEqual(f.Error(() => f.Call(0x007be990, classRef, "amb_test_loop")), "not an entity", "playloopsound on a non-entity");
        rig.CheckEqual(f.Error(() => f.Call(0x007beb80, classRef)), "not an entity", "stoploopsound on a non-entity");
        rig.CheckEqual(f.Error(() => f.Call(0x007becd0, classRef)), "not an entity", "isplayingloopsound on a non-entity");
        rig.CheckEqual(f.Error(() => f.Call(0x007bedd0, classRef, "amb_test_loop", 1f, 1f)), "not an entity", "setloopstate on a non-entity");
    }
}
