using System.Buffers.Binary;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientScriptMixerLightTests
{
    // The mixer lights (T6ClientScriptMixerLights.cs): the pool, the per-side setters, the cross-fade of
    // CG_RunMixerLights, activation by builtin and by level notify, and the ported behaviours.
    [HudSuite("client-mixer-lights")]
    static void Mixers(T6HudRig rig)
    {
        using var f = new T6ClientScriptEntityTests.Fixture(rig);
        var world = f.World;
        var instance = f.Instance;
        f.Admit();
        int count = world.ComPrimaryLightCount(0);
        int index = Enumerable.Range(0, count).FirstOrDefault(i => world.ComPrimaryLight(i, 0).Radius > 0f, -1);
        if (index < 0) index = count - 1;
        int Light()
        {
            int number = f.Spawn(0, 0, 0);
            f.On(0x007c3120, number, index);
            return number;
        }
        Span<byte> State(int number) => T6ClientScriptLightBuiltins.LightState(world.FakeEntities.FindEntity(number)!.Image);

        rig.CheckEqual(Int(f.Fn(0x007bf030, "generic_strobe")), 1, "ismixerlightbehaviorhardcoded of a hardcoded behaviour");
        rig.CheckEqual(Int(f.Fn(0x007bf030, "light_solid")), 1, "light_solid is a hardcoded name (without logic)");
        rig.CheckEqual(Int(f.Fn(0x007bf030, "my_script_light")), 0, "a script light type is not hardcoded");
        rig.CheckEqual(Int(f.Fn(0x007bf080, "robot")), 1, "ismixerbehaviorhardcoded(robot)");
        rig.CheckEqual(Int(f.Fn(0x007bf080, "generic_strobe")), 0, "a light behaviour is not a mixer behaviour");

        int plain = f.Spawn(5, 6, 7);
        f.Fn(0x007bef60, 3);
        rig.CheckEqual(world.MixerLightCount, 0, "allocatemixerlights starts with no mixer");
        rig.Check(f.Error(() => f.On(0x007c7d90, plain, "evt"))?.StartsWith("MakeMixerLight can only be called on ents that have been turned into lights using the 'makelight' command.  Failed light is at (5.00, 6.00, 7.00)") == true,
            "makemixerlight needs a light entity");
        int a = Light();
        rig.CheckEqual(f.Error(() => f.On(0x007c7eb0, a)), "Attempt to call light mixer function on a light that doesn't have a mixer associated with it.",
            "a mixer method on a light without a mixer");
        f.On(0x007c7d90, a, "mixer_evt");
        rig.CheckEqual(world.MixerLightCount, 1, "makemixerlight takes the next mixer");
        rig.CheckEqual(BinaryPrimitives.ReadInt32LittleEndian(State(a)[0x14..]), 1, "the light's mixer index is 1-based");
        var mixer = world.Mixer(1, 0);
        rig.CheckEqual(mixer.Light, a, "the mixer drives the light entity");
        f.On(0x007c3e60, a, index);   // makelightslave assigns nothing while every mixer has its light

        // The per-side setters.
        f.On(0x007c9000, a, "left", 1f); f.On(0x007c9000, a, "right", 0f); f.On(0x007c9000, a, 1, -2f);
        rig.Check(mixer.Channels[0].Intensity == 1f && mixer.Channels[1].Intensity == 0f, "setmixerlightintensity by side name and number; negative is 0");
        f.On(0x007c9150, a, "left", new float[] { 1f, 0.5f, 0f }); f.On(0x007c9150, a, "right", new float[] { 0f, 0f, 1f });
        f.On(0x007c92b0, a, "left", 250); f.On(0x007c92b0, a, "right", -3);
        rig.Check(mixer.Channels[0].Color is [1f, 0.5f, 0f, 100f] && mixer.Channels[1].Color is [0f, 0f, 1f, 0f], "setmixerlightcolor keeps the exponent; setmixerlightexponent clamps to 0..100");
        f.On(0x007c93f0, a, "left", 100f); f.On(0x007c93f0, a, "right", -5f);
        rig.Check(mixer.Channels[0].Radius == 100f && mixer.Channels[1].Radius == 0f, "setmixerlightradius; a radius <= 0 is 0");
        f.On(0x007c9540, a, "left", 60f, 30f); f.On(0x007c9540, a, "right", 90f);
        rig.Check(mixer.Channels[0].FovOuter == 60f && mixer.Channels[0].FovInner == 30f, "setmixerlightfovrange keeps degrees");
        rig.Check(mixer.Channels[1].FovOuter == 90f && mixer.Channels[1].FovInner == 0f, "without an inner fov the channel's inner fov stays when it is below outer + 0.001");
        rig.CheckEqual(f.Error(() => f.On(0x007c9540, a, "left", 60f, 61f)), "inner fov must be in the range of 0 to outer fov", "the inner fov bound");
        f.On(0x007c8c90, a, 2f); f.On(0x007c8dc0, a, -1f);
        rig.Check(mixer.LtrRampTime == 2f && mixer.RtlRampTime == 0f, "the ramp times; negative is 0");
        f.On(0x007c8660, a, 0);
        f.On(0x007c88c0, a, "left", 3, 0.25f); f.On(0x007c88c0, a, "left", 4, 7); f.On(0x007c88c0, a, "left", 5, "snd");
        rig.Check(mixer.Channels[0].F(3) == 0.25f && mixer.Channels[0].I(4) == 7 && mixer.Channels[0].Params[5] != 0, "setmixerlightparam stores a float, an int or a script string");
        // (side, index, undefined), pushed by hand: the fixture has no undefined argument.
        f.Reset();
        GscVm.Scr_AddUndefined(instance); GscVm.Scr_AddInt(instance, 3); GscVm.Scr_AddString(instance, "left\0"u8);
        instance.gScrVmPub.outparamcount = instance.gScrVmPub.inparamcount; instance.gScrVmPub.inparamcount = 0;
        GscNatives.Method(0x007c88c0)(instance, new scr_entref_t((ushort)a, 0, 0));
        GscVm.Scr_ClearOutParams(instance);
        rig.CheckEqual(mixer.Channels[0].Params[3], T6ClientScriptWorld.MixerLight.Unset, "an undefined parameter is the unset value");
        rig.CheckEqual(f.Error(() => f.On(0x007c88c0, a, "left", 17, 1)), "Please ensure light logic param number specified is in range 0 - 16\n", "the light parameter range");
        rig.CheckEqual(f.Error(() => f.On(0x007c88c0, a, "left", 1, new float[] { 0, 0, 0 })), "Light logic parameter specified is of an invalid type.", "the light parameter types");
        f.On(0x007c8ab0, a, 2, 9);
        rig.CheckEqual(mixer.P[2], 9u, "setmixerparam");
        rig.CheckEqual(f.Error(() => f.On(0x007c8ab0, a, 5, 1)), "Please ensure light logic param number specified is in range 0 - 4\n", "the mixer parameter range");
        rig.CheckEqual(f.Error(() => f.On(0x007c84e0, a, "left", "disco")), "Light behavior 'disco' unknown.", "an unknown behaviour name");
        f.On(0x007c84e0, a, "left", "light_solid");
        rig.CheckEqual(mixer.Channels[0].Logic, -1, "light_solid has no logic");

        // The cross-fade: left -> right over ltrRampTime, then mixPos flips.
        int start = f.Time;
        f.SetClientTime(start);
        f.On(0x007c7eb0, a);
        rig.Check(mixer.Active && mixer.StartCrossfadeTime == start, "activatemixer starts the cross-fade at cg.time");
        f.SetClientTime(start + 1000);
        world.RunMixerLights(f.Runtime);
        var u = State(a).ToArray();
        rig.Check(u[0] == 128 && u[1] == 64 && u[2] == 128, "half way: the blended colour is packed into the light");
        rig.CheckEqual(u[3], (byte)255, "the blended exponent (50) goes through Byte4PackRgba's * 255 like a colour channel (retail)");
        rig.CheckEqual(BitConverter.ToSingle(u, 4), 0.5f, "half way: the blended intensity");
        rig.CheckEqual(BitConverter.ToSingle(u, 8), 50f, "half way: the blended radius");
        rig.CheckEqual(BitConverter.ToSingle(u, 0xc), SpawnLibm.cosf(75f * GscBuiltinsCommon.DEG2RAD * 0.5f), "half way: the cosine of the blended outer fov");
        rig.CheckEqual(BitConverter.ToSingle(u, 0x10), SpawnLibm.cosf(15f * GscBuiltinsCommon.DEG2RAD * 0.5f), "half way: the cosine of the blended inner fov");
        rig.Check(mixer.Active && mixer.MixPos == 0, "the fade is still running");
        f.SetClientTime(start + 2000);
        world.RunMixerLights(f.Runtime);
        rig.Check(!mixer.Active && mixer.MixPos == 1, "the fade ends at the ramp time and the mix position flips");
        rig.CheckEqual(BitConverter.ToSingle(State(a)[4..]), 0f, "the light ends on the right channel");
        // Back: the right-to-left ramp time is 0, so the fade is immediate.
        f.On(0x007c7eb0, a);
        world.RunMixerLights(f.Runtime);
        rig.Check(!mixer.Active && mixer.MixPos == 0, "a zero ramp time ends the fade in the same frame");
        rig.CheckEqual(BitConverter.ToSingle(State(a)[4..]), 1f, "back on the left channel");

        // Activation by the mixer's level notify (CG_MixerLightNotifyListener).
        f.SetClientTime(start + 3000);
        GscVm.Scr_NotifyLevel(instance, "mixer_evt"u8);
        rig.Check(mixer.Active && mixer.StartCrossfadeTime == start + 3000, "the mixer's level notify activates it");
        mixer.Active = false;

        // light_off on the dominant channel: the light goes dark, the logic removes itself.
        f.On(0x007c84e0, a, "left", "light_off");
        world.RunMixerLights(f.Runtime);
        rig.Check(mixer.Channels[0].Intensity == 0f && mixer.Channels[0].Logic == -1, "light_off zeroes the channel and removes itself");
        u = State(a).ToArray();
        rig.Check(u[0] == 0 && u[1] == 0 && u[2] == 0 && BitConverter.ToSingle(u, 4) == 0f, "the dominant light_off writes the dark light");
        rig.CheckEqual(mixer.Channels[0].Color[3], (float)u[3], "light_off keeps the light's exponent in the channel");

        // generic_strobe on a second light: dark p[0] seconds, lit p[1] seconds.
        int b = Light();
        f.On(0x007c7d90, b, "");
        var strobe = world.Mixer(2, 0);
        f.On(0x007c9000, b, "left", 0.8f);
        f.On(0x007c84e0, b, "left", "generic_strobe");
        // The script passes undefined for the parameters it leaves to the behaviour's defaults.
        strobe.Channels[0].Params[0] = strobe.Channels[0].Params[1] = strobe.Channels[0].Params[11] = T6ClientScriptWorld.MixerLight.Unset;
        int t = start + 4000;
        f.SetClientTime(t); world.RunMixerLights(f.Runtime);
        rig.Check(strobe.Channels[0].State == 3 && strobe.Channels[0].Intensity == 0f && strobe.Channels[0].I(15) == t + 100,
            "the strobe starts dark for its default 0.1 s");
        rig.CheckEqual(BitConverter.ToSingle(State(b)[4..]), 0f, "the dominant strobe writes the dark light");
        f.SetClientTime(t + 100); world.RunMixerLights(f.Runtime);
        rig.CheckEqual(strobe.Channels[0].State, (short)4, "after the dark time the next state is taken");
        world.RunMixerLights(f.Runtime);
        rig.Check(strobe.Channels[0].Intensity == 0.8f && BitConverter.ToSingle(State(b)[4..]) == 0.8f && strobe.Channels[0].I(15) == t + 200,
            "then lit at the kept intensity for the default 0.1 s");
        f.SetClientTime(t + 200); world.RunMixerLights(f.Runtime); world.RunMixerLights(f.Runtime);
        rig.Check(strobe.Channels[0].Intensity == 0f && strobe.Channels[0].NextState == 4, "and dark again");
        f.On(0x007c84e0, b, "left", "generic_double_strobe");
        strobe.Channels[0].Params[1] = T6ClientScriptWorld.MixerLight.Unset;
        f.On(0x007c9000, b, "left", 0.8f);
        world.RunMixerLights(f.Runtime);
        rig.CheckEqual(strobe.Channels[0].F(1), 0.05f, "the double strobe's default lit time is 0.05 s");

        // Every behaviour runs: the television picks its target from the client seed on its first frame.
        f.On(0x007c84e0, b, "right", "television");
        uint seedBefore = rig.Game.holdrand_d631f8;
        world.RunMixerLights(f.Runtime);
        rig.Check(strobe.Channels[1].State == 3 && strobe.Channels[1].NextState == 5 && rig.Game.holdrand_d631f8 != seedBefore,
            "the television runs on the client seed (00d631f8)");
        f.On(0x007c84e0, b, "right", "light_solid");
        world.RunMixerLights(f.Runtime);

        Oracle(rig, f, b, strobe, f.Spawn(1, 2, 3));

        // The pool bound.
        int c = Light();
        f.On(0x007c7d90, c, "");
        int d = Light();
        bool trapped = false;
        try { f.On(0x007c7d90, d, ""); } catch (GscTrapException) { trapped = true; }
        rig.Check(trapped, "a mixer past the allocated pool traps (retail overruns it)");

        int Int(VariableValue value) { rig.CheckEqual(value.type, VarType.VAR_INTEGER, "the builtin returns an integer"); return unchecked((int)value.u); }
    }

    // T6ClientMixerLightOracle: the t6mp routines' rows replayed on the port (Tests/ViewOracle/client_mixer_light_oracle.py).
    // `lightNumber` is a light with mixer `mixer` (its left channel replays the behaviours), `spare` a plain light that
    // serves as the light-model / spinner parent.
    static void Oracle(T6HudRig rig, T6ClientScriptEntityTests.Fixture f, int lightNumber, T6ClientScriptWorld.MixerLight mixer, int spare)
    {
        var world = f.World;
        var light = world.FakeEntities.FindEntity(lightNumber)!;
        Span<byte> U() => T6ClientScriptLightBuiltins.LightState(light.Image);
        var channel = mixer.Channels[0];
        var other = mixer.Channels[1];
        other.Logic = -1; other.Paused = true;
        mixer.Active = false; mixer.RobotLogic = false; mixer.ExploderId = 0; mixer.HasExploder = false;
        mixer.ModelParent = spare;
        mixer.RotateTime = 0f; mixer.SpinOnModel = 0;

        // The behaviours.
        int differ = 0, rows = 0;
        string? first = null;
        foreach (var row in T6ClientMixerLightOracle.Behaviours)
        {
            int k = 0;
            int behaviour = (int)row[k++]; bool dominant = row[k++] != 0; int time = (int)row[k++]; uint seed = row[k++];
            Load(channel, row.AsSpan(k)); k += 35;
            for (int w = 0; w < 5; ++w) BinaryPrimitives.WriteUInt32LittleEndian(U()[(w * 4)..], row[k + w]);
            k += 6;
            world.SetEntityModelIndex(spare, (short)row[k]); mixer.OnModel = (short)row[k + 1]; mixer.OffModel = (short)row[k + 2];
            k += 3;
            rig.Game.holdrand_d631f8 = seed;
            f.SetClientTime(time);
            world.RunLightBehavior(f.Runtime, mixer, channel, time, dominant);
            uint[] got = [.. Save(channel), .. Words(U(), 5)];
            uint[] want = [.. row.AsSpan(k, 35), .. row.AsSpan(k + 35, 5)];
            ushort parent = BinaryPrimitives.ReadUInt16LittleEndian(world.RequireEntity(spare).Image.AsSpan(GL.entityState_s.index));
            bool same = got.AsSpan().SequenceEqual(want) && parent == (ushort)row[k + 41] && rig.Game.holdrand_d631f8 == row[k + 42] && row[k + 43] == 0;
            ++rows;
            if (same) continue;
            ++differ;
            if (first == null)
            {
                int at = Enumerable.Range(0, got.Length).FirstOrDefault(i => got[i] != want[i], -1);
                first = $"behaviour {behaviour} (logic {(int)row[4 + 9]}) state {row[4 + 34]:x8} time {time}: word {at} " +
                    (at >= 0 ? $"{got[at]:x8} != {want[at]:x8}" : "") +
                    $", parent {parent} / {row[k + 41]}, seed {rig.Game.holdrand_d631f8:x8} / {row[k + 42]:x8}";
            }
        }
        rig.Check(differ == 0, $"the light behaviours replay t6mp bit for bit ({rows} rows, {differ} differ" + (first == null ? ")" : "; first: " + first + ")"));
        foreach (int behaviour in new[] { 0, 1, 2, 3, 4, 5, 6, 8, 9, 10, 11 })
            rig.Check(T6ClientMixerLightOracle.Behaviours.Any(row => row[4 + 9] == behaviour), $"the oracle covers behaviour {behaviour}");

        // robot_mixer_behavior.
        differ = 0; first = null;
        foreach (var row in T6ClientMixerLightOracle.Robot)
        {
            for (int p = 0; p < 5; ++p) mixer.P[p] = row[p];
            mixer.Active = row[5] != 0; mixer.StartCrossfadeTime = (int)row[6];
            int time = (int)row[7];
            rig.Game.holdrand_d631f8 = row[8];
            f.SetClientTime(time);
            world.RobotMixerBehavior(mixer, time);
            if (mixer.P[2] == row[9] && mixer.P[4] == row[10] && (mixer.Active ? 1u : 0u) == row[11] &&
                (uint)mixer.StartCrossfadeTime == row[12] && rig.Game.holdrand_d631f8 == row[13]) continue;
            ++differ;
            first ??= $"state {row[4]:x8} p {row[0]:x8} {row[1]:x8} {row[2]:x8} time {time}: p2 {mixer.P[2]:x8} / {row[9]:x8} state {mixer.P[4]:x8} / {row[10]:x8}";
        }
        rig.Check(differ == 0, $"robot_mixer_behavior replays t6mp ({T6ClientMixerLightOracle.Robot.Length} rows, {differ} differ" + (first == null ? ")" : "; first: " + first + ")"));
        mixer.Active = false; mixer.P.AsSpan().Clear();

        // CG_HandleSpinnerLights, the rotate time: CScriptMover_Rotate and the slot's direction. Each row's previous client
        // frame ran at its bgs.time (CG_DrawActiveFrame's clock), so the mover starts there.
        int index = T6ClientScriptLightBuiltins.LightIndex(light.Image);
        int apos = GL.entityState_s.lerp + GL.LerpEntityState.apos;
        differ = 0; first = null;
        foreach (var row in T6ClientMixerLightOracle.Rotate)
        {
            mixer.RotateTime = BitConverter.UInt32BitsToSingle(row[0]);
            mixer.NextRotateEndTime = (int)row[1];
            int time = (int)row[2];
            f.SetClientTime((int)row[3]);
            world.CG_EndActiveFrameClock();
            world.CG_DrawActiveFrameClock();
            light.Angles = new(F(row[4]), F(row[5]), F(row[6]));
            WriteTrajectory(light.Image, apos, row.AsSpan(7, 9));
            f.SetClientTime(time);
            world.ScriptPrimaryLights.TryGetValue(index, out var before);
            world.HandleSpinnerLights(f.Runtime, mixer, time);
            world.ScriptPrimaryLights.TryGetValue(index, out var after);
            uint[] trajectory = ReadTrajectory(light.Image, apos);
            bool same = (uint)mixer.NextRotateEndTime == row[17] && trajectory.AsSpan().SequenceEqual(row.AsSpan(18, 9));
            if (row[27] == T6ClientMixerLightOracle.NotWritten) same &= after == before;
            else same &= after.Dir is { } dir && Bits(dir.X) == row[27] && Bits(dir.Y) == row[28] && Bits(dir.Z) == row[29];
            if (same) continue;
            ++differ;
            first ??= $"rotate {mixer.RotateTime} end {row[1]} time {time} bgs {(int)row[3]} apos type {row[7]}: end {mixer.NextRotateEndTime} / {row[17]}, " +
                $"apos [{string.Join(' ', trajectory.Select(x => x.ToString("x8")))}] / [{string.Join(' ', row.Skip(18).Take(9).Select(x => x.ToString("x8")))}], dir {after.Dir}";
        }
        rig.Check(differ == 0, $"the spinner rotation replays t6mp ({T6ClientMixerLightOracle.Rotate.Length} rows, {differ} differ" + (first == null ? ")" : "; first: " + first + ")"));
        mixer.RotateTime = 0f;

        // CG_HandleSpinnerLights, the spinner models (CG_DeleteLightModels / CG_CreateLightModelsAndFX recorded by the oracle).
        var engine = rig.ClientEngine;
        var connection = engine.ConnectionStateProvider;
        engine.ConnectionStateProvider = () => 10;
        try
        {
            var parent = world.RequireEntity(spare);
            mixer.SpinParent = spare; mixer.SpinFx = 0; mixer.SpinTag = null;
            differ = 0; first = null;
            foreach (var row in T6ClientMixerLightOracle.Models)
            {
                mixer.SpinState = (short)row[0]; mixer.SpinOnModel = (short)row[1]; mixer.SpinOffModel = (short)row[2];
                BinaryPrimitives.WriteUInt32LittleEndian(U()[4..], row[3]);
                light.Angles = new(F(row[8]), F(row[9]), F(row[10]));
                parent.Angles = new(F(row[11]), F(row[12]), F(row[13]));
                int old = -1;
                if (row[4] != 0)
                {
                    var model = world.SpawnClientEntity();
                    old = BinaryPrimitives.ReadInt32LittleEndian(model.Image.AsSpan(GL.entityState_s.number));
                    model.Angles = new(F(row[5]), F(row[6]), F(row[7]));
                }
                mixer.SpinModelEntity = old;
                world.HandleSpinnerLights(f.Runtime, mixer, f.Time);
                int current = mixer.SpinModelEntity;
                var entity = current >= 0 ? world.FakeEntities.FindEntity(current) : null;
                bool same = (ushort)mixer.SpinState == row[14] && (current >= 0 ? 1u : 0u) == row[17] &&
                    (current >= 0 && current != old ? 1u : 0u) == row[18];
                if (row[15] != 0 && old >= 0) same &= (world.RequireClientCent(old).Flags1 & 1) != 0 && current != old;
                if (row[16] != 0) same &= entity != null && BinaryPrimitives.ReadInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index)) == (short)row[16];
                if (entity != null)
                {
                    same &= Bits(entity.Angles.X) == row[19] && Bits(entity.Angles.Y) == row[20] && Bits(entity.Angles.Z) == row[21];
                    uint[] trajectory = ReadTrajectory(entity.Image, apos);
                    bool written = trajectory[0] == 0 && trajectory[1] == 0 && trajectory[2] == 0 && trajectory.AsSpan(3, 3).SequenceEqual(row.AsSpan(19, 3)) &&
                        trajectory[6] == 0 && trajectory[7] == 0 && trajectory[8] == 0;
                    if (row[22] != 0) same &= written;
                }
                if (!same)
                {
                    ++differ;
                    first ??= $"state {row[0]} on {row[1]} off {row[2]} intensity {F(row[3])} model {row[4]}: state {mixer.SpinState} / {row[14]}, model {current} (was {old}) index " +
                        $"{(entity == null ? -1 : BinaryPrimitives.ReadInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.index)))} / {row[16]}";
                }
                if (old >= 0 && world.FakeEntities.FindEntity(old) != null) world.FreeClientEntity(old);
                if (current >= 0 && current != old && world.FakeEntities.FindEntity(current) != null) world.FreeClientEntity(current);
            }
            rig.Check(differ == 0, $"the spinner models replay t6mp ({T6ClientMixerLightOracle.Models.Length} rows, {differ} differ" + (first == null ? ")" : "; first: " + first + ")"));
        }
        finally { engine.ConnectionStateProvider = connection; }
        mixer.SpinOnModel = 0; mixer.SpinModelEntity = -1; mixer.SpinState = 0;
        other.Paused = false;

        static float F(uint bits) => BitConverter.UInt32BitsToSingle(bits);
        static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);
    }

    // _lightParams_t as the oracle words it: paused, color[4], intensity, radius, fovInner, fovOuter, behaviour (-1 none),
    // p[24], state | nextState << 16.
    static void Load(T6ClientScriptWorld.MixerChannel channel, ReadOnlySpan<uint> words)
    {
        channel.Paused = words[0] != 0;
        for (int k = 0; k < 4; ++k) channel.Color[k] = BitConverter.UInt32BitsToSingle(words[1 + k]);
        channel.Intensity = BitConverter.UInt32BitsToSingle(words[5]);
        channel.Radius = BitConverter.UInt32BitsToSingle(words[6]);
        channel.FovInner = BitConverter.UInt32BitsToSingle(words[7]);
        channel.FovOuter = BitConverter.UInt32BitsToSingle(words[8]);
        channel.Logic = unchecked((int)words[9]);
        words.Slice(10, 24).CopyTo(channel.Params);
        channel.State = unchecked((short)words[34]); channel.NextState = unchecked((short)(words[34] >> 16));
    }

    static uint[] Save(T6ClientScriptWorld.MixerChannel channel)
    {
        uint[] words = new uint[35];
        words[0] = channel.Paused ? 1u : 0u;
        for (int k = 0; k < 4; ++k) words[1 + k] = BitConverter.SingleToUInt32Bits(channel.Color[k]);
        words[5] = BitConverter.SingleToUInt32Bits(channel.Intensity);
        words[6] = BitConverter.SingleToUInt32Bits(channel.Radius);
        words[7] = BitConverter.SingleToUInt32Bits(channel.FovInner);
        words[8] = BitConverter.SingleToUInt32Bits(channel.FovOuter);
        words[9] = unchecked((uint)channel.Logic);
        channel.Params.CopyTo(words.AsSpan(10));
        words[34] = (ushort)channel.State | (uint)(ushort)channel.NextState << 16;
        return words;
    }

    static uint[] Words(ReadOnlySpan<byte> bytes, int count)
    {
        uint[] words = new uint[count];
        for (int k = 0; k < count; ++k) words[k] = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(k * 4)..]);
        return words;
    }

    // trajectory_t as the oracle words it: trType, trTime, trDuration, trBase[3], trDelta[3].
    static void WriteTrajectory(byte[] image, int at, ReadOnlySpan<uint> words)
    {
        image.AsSpan(at, GL.trajectory_t.Size).Clear();
        image[at + GL.trajectory_t.trType] = (byte)words[0];
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(at + GL.trajectory_t.trTime), words[1]);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(at + GL.trajectory_t.trDuration), words[2]);
        for (int k = 0; k < 6; ++k) BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(at + GL.trajectory_t.trBase + 4 * k), words[3 + k]);
    }

    static uint[] ReadTrajectory(byte[] image, int at)
    {
        uint[] words = new uint[9];
        words[0] = image[at + GL.trajectory_t.trType];
        words[1] = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(at + GL.trajectory_t.trTime));
        words[2] = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(at + GL.trajectory_t.trDuration));
        for (int k = 0; k < 6; ++k) words[3 + k] = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(at + GL.trajectory_t.trBase + 4 * k));
        return words;
    }
}
