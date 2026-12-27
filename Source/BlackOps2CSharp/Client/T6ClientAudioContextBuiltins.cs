using System.Buffers.Binary;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientAudioContextBuiltins
{
    internal static void Register()
    {
        Bind(0x007bf0d0, (i, owner) => owner.AllocateRandoms(GscVm.Scr_GetInt(i, 0)));
        Bind(0x007bf720, (i, owner) =>
        {
            byte[] snap = Text(i, 0);
            owner.RequirePublisher(0x007bf720);
            owner.SetGroupSnapshotHandler?.Invoke(System.Text.Encoding.Latin1.GetString(snap).TrimEnd('\0'));
        });
        Bind(0x007c2510, SetAmbient);
        // ===== t6mp 007c2710 (body 00482810): CScr_SetAmbientRoomContext(name, type, value[, all]) =====
        // The three const strings, `all` = parameter 3 == 1 when given, then CG_SoundSetAmbientContext(SND_HashName(name),
        // type, value, all) (0049f550), which writes the ambient records CG_SoundUpdateAmbient applies.
        Bind(0x007c2710, (i, owner) =>
        {
            byte[] name = Text(i, 0), type = Text(i, 1), value = Text(i, 2);
            bool all = GscVm.Scr_GetNumParam(i) >= 4 && GscVm.Scr_GetInt(i, 3) == 1;
            owner.SetAmbientContext(T6SndEmitterCommands.HashName(name), type, value, all);
        });
        Bind(0x007bf9b0, (i, owner) =>
        {
            uint count = GscVm.Scr_GetNumParam(i);
            // Actual jump table accepts precisely 2..5; other arities return.
            if (count < 2 || count > 5) return;
            float fade = count == 5 ? (float)GscVm.Scr_GetFloat(i, 4) : 0.5f;
            float wet = count >= 4 ? (float)GscVm.Scr_GetFloat(i, 3) : 0.5f;
            float dry = count >= 3 ? (float)GscVm.Scr_GetFloat(i, 2) : 1f;
            byte[] room = Text(i, 1);
            int priority = Priority(i);
            owner.RequirePublisher(0x007bf9b0);
            owner.SetReverbHandler?.Invoke(priority, System.Text.Encoding.Latin1.GetString(room).TrimEnd('\0'), dry, wet, fade);
        });
        Bind(0x007bf8e0, (i, owner) =>
        {
            uint count = GscVm.Scr_GetNumParam(i);
            float fade = count == 2 ? (float)GscVm.Scr_GetFloat(i, 1) : 0f;
            int priority = count == 1 || count == 2 ? Priority(i) : 0;
            // Unlike SetReverb, wrong arity still calls the genuine publisher
            // with priority zero and the default zero fade.
            owner.RequirePublisher(0x007bf8e0);
            owner.DeactivateReverbHandler?.Invoke(priority, fade);
        });
    }

    static void Bind(uint address, Action<GscInstance, T6ClientAudioContext> handler) =>
        GscNatives.Register(address, (GscBuiltinFunction)(instance =>
        {
            var world = (instance.host as T6ClientScriptHost)?.Runtime.World as T6ClientScriptWorld ??
                throw new GscTrapException(address, "client audio context has no cgame owner");
            world.RequireGameplayPhase(); handler(instance, world.AudioContext);
        }));

    static byte[] Text(GscInstance instance, uint index)
    {
        uint id = GscVm.Scr_GetConstString(instance, index);
        return id == 0 ? [] : instance.sl.SL_ConvertToString(id).ToArray();
    }
    // The env-effect priority (CScr_SetReverb source_part38.cpp 1521-1599): 1 = level, 2 = shellshock; anything else is a
    // script error and priority 0.
    static int Priority(GscInstance instance)
    {
        var name = Text(instance, 0);
        // Actual 005b9a00 is I_strnicmp, using ASCII case folding.
        for (int n = 0; n < name.Length; n++)
            if (name[n] >= (byte)'A' && name[n] <= (byte)'Z') name[n] += 32;
        if (name.AsSpan().SequenceEqual("snd_enveffectsprio_level"u8)) return 1;
        if (name.AsSpan().SequenceEqual("snd_enveffectsprio_shellshock"u8)) return 2;
        GscVm.Scr_Error(instance, "priority must be 'snd_enveffectsprio_level' or 'snd_enveffectsprio_shellshock'\n", false);
        return 0;
    }
    static uint ArrayObject(GscInstance instance, uint index)
    {
        if (GscVm.Scr_GetPointerType(instance, index) != VarType.VAR_ARRAY)
            GscVm.Scr_ParamError(instance, index, $"Parameter ({GscVm.Scr_GetTypeName(instance, index)}) must be an array");
        return instance.vmValues[instance.gScrVmPub.top - (int)index].u;
    }
    static void SetAmbient(GscInstance instance, T6ClientAudioContext owner)
    {
        bool room = GscVm.Scr_GetInt(instance, 0) == 1;
        bool package = GscVm.Scr_GetInt(instance, 1) == 1;
        bool defaultRoom = GscVm.Scr_GetInt(instance, 3) == 1;
        byte[] name = Text(instance, 4);
        uint entities = ArrayObject(instance, 5);
        if (name.Length >= 64)
            throw new GscTrapException(0x007c2510, "ambient package name exceeds the source record's 64-byte owner");
        byte[] data = new byte[0xfc];
        data[0] = (byte)(room ? 1 : 0); data[1] = (byte)(package ? 1 : 0); data[2] = (byte)(defaultRoom ? 1 : 0);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0x74), T6SndEmitterCommands.HashName(name));
        name.CopyTo(data, 0x34);
        Copy(entities, 4, true);
        if (GscVm.Scr_GetNumParam(instance) >= 7) Copy(ArrayObject(instance, 6), 0x24, false);
        owner.SetAmbient(data);

        void Copy(uint array, int offset, bool shorts)
        {
            int count = Math.Min(16, (int)instance.gScrVarGlob.objectVariableValue[array].u_f_next);
            for (uint n = 0; n < count; n++)
            {
                // Genuine 005bbe40 creates missing numeric keys, including
                // sparse arrays; only integer children advance the output.
                uint child = GscVariable.GetArrayVariableIndex(instance, array, n);
                var value = instance.gScrVarGlob.childVariableValue[child];
                if (value.type != (byte)VarType.VAR_INTEGER) continue;
                if (shorts)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), unchecked((ushort)value.u)); offset += 2;
                }
                else data[offset++] = value.u == 99 ? (byte)255 : unchecked((byte)value.u);
            }
        }
    }
}
