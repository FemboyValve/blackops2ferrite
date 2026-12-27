using System.Buffers.Binary;
using T6.Content.Gsc;

namespace T6.Game;

// Client entity queries that read the centity's entityState only. The shared prologue of these methods (retail inlines
// it): a class number other than 0 is "not an entity"; the entity number of cg.clientNum is cg.predictedPlayerEntity,
// any other one cg_entities[entnum].
internal static class T6ClientEntityQueryBuiltins
{
    internal static void Register()
    {
        // ===== t6mp 007c9c70 (body 0048b570): CScr_IsGrenadeDud =====
        // A missile (eType 4) whose lerp.u word 0 is not 0; every other type reads 0.
        Method(0x007c9c70, (instance, world, image, _) => GscVm.Scr_AddInt(instance, Type(image) == 4 &&
            BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.u)) != 0 ? 1 : 0));
        // ===== t6mp 007c6a50 (body 00487f30): CScrCmd_IsPlayer =====
        Method(0x007c6a50, (instance, world, image, _) => GscVm.Scr_AddInt(instance, Type(image) == 1 ? 1 : 0));
        // ===== t6mp 007c6b20 (body 00487ff0): CScrCmd_IsAI =====
        Method(0x007c6b20, (instance, world, image, _) => GscVm.Scr_AddInt(instance, Type(image) == 0x10 ? 1 : 0));
        // ===== t6mp 00473a10 (body 004805d0): CScrCmd_IsAlive =====
        // Only an actor, player, vehicle, helicopter, plane or type 0xf may be asked; each of them reads 1.
        Method(0x00473a10, (instance, world, image, _) =>
        {
            if (Type(image) is not (0x10 or 1 or 0xe or 0xc or 0xd or 0xf))
                GscVm.Scr_Error(instance, "IsAlive called on the wrong kind of entity", false);
            GscVm.Scr_AddInt(instance, 1);
        });
        // ===== t6mp 007ce850 (body 00492930): CScrCmd_GetOwner =====
        // The entity of the client slot in lerp.faction.teamAndOwnerIndex >> 4, read as that centity's nextState.number:
        // the slot itself once the client's centity has been admitted, 0 for one never seen (zeroed centity memory).
        Method(0x007ce850, (instance, world, image, _) =>
        {
            if (!LocalClient(instance)) return;
            int owner = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.faction)) >> 4;
            int number = world.CentityEverAdmitted(owner) ? owner : 0;
            GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, number, 0, 0));
        });
        // ===== t6mp 007cf110 (body 00493340): CScr_GetParentEntity =====
        // CG_EntGetLinkToParent (00416a40) on cg_entities[entnum]: no class or predicted-entity test.
        GscNatives.Register(0x007cf110, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = World(instance, 0x007cf110);
            if (reference.client != 0) throw new GscTrapException(0x007cf110, "getparententity has no local-client owner.");
            int parent = world.LinkParentNumber(reference.entnum);
            if (parent < 0) { GscVm.Scr_AddUndefined(instance); return; }
            GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, parent, 0, 0));
        }));
        // ===== t6mp 007c6af0 (body 00487fc0): CScrCmd_IsLocalPlayer =====
        // CG_GetLocalClientFromEntity (00448470): an active local client whose next snapshot has otherFlags & 6 and
        // this client number.
        GscNatives.Register(0x007c6af0, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = World(instance, 0x007c6af0);
            var snap = world.Engine.cgArray?.nextSnap;
            GscVm.Scr_AddInt(instance, world.LocalClientUiActive && snap != null && (snap.ps.otherFlags & 6) != 0 &&
                reference.entnum == snap.ps.clientNum ? 1 : 0);
        }));
    }

    static void Method(uint address, Action<GscInstance, T6ClientScriptWorld, byte[], scr_entref_t> body) =>
        GscNatives.Register(address, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = World(instance, address);
            if (Centity(instance, world, reference, address) is { } image) body(instance, world, image, reference);
        }));

    // The entity prologue. Null after the script error of a non-entity reference.
    internal static byte[]? Centity(GscInstance instance, T6ClientScriptWorld world, scr_entref_t reference, uint address)
    {
        if (reference.classnum != 0) { GscVm.Scr_Error(instance, "not an entity", false); return null; }
        if (reference.client != 0) throw new GscTrapException(address, "Client entity method has no local-client owner.");
        return reference.entnum == world.ClientNum
            ? world.PredictedEntityImage ?? throw new GscTrapException(address, "Client entity method has no predicted centity image.")
            : world.RequireEntity(reference.entnum).Image;
    }

    // CScr_GetLocalClientNum (004750e0) over parameter 0.
    internal static bool LocalClient(GscInstance instance)
    {
        int index = GscVm.Scr_GetInt(instance, 0);
        if (index == 0) return true;
        GscVm.Scr_Error(instance, $"Trying to get a local client index for a client '{index}' that is not a local client.", false);
        return false;
    }

    static int Type(byte[] image) => BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType));

    internal static T6ClientScriptWorld World(GscInstance instance, uint address)
    {
        var world = (instance.host as T6ClientScriptHost)?.Runtime.World as T6ClientScriptWorld ??
            throw new GscTrapException(address, "Client entity method has no admitted cgame owner.");
        world.RequireGameplayPhase();
        return world;
    }
}

// The client copies of the script string and vector functions (each its own function over SCRIPTINSTANCE_CLIENT) and
// the parameterless client queries.
internal static class T6ClientScriptCommonBuiltins
{
    internal static void Register()
    {
        // ===== t6mp 007bd7e0 (body 00476870): CScr_Distance =====
        GscNatives.Register(0x007bd7e0, (GscBuiltinFunction)(instance =>
        {
            Span<float> a = stackalloc float[3], b = stackalloc float[3];
            GscVm.Scr_GetVector(instance, 0, a);
            GscVm.Scr_GetVector(instance, 1, b);
            float y = b[1] - a[1], x = b[0] - a[0], z = b[2] - a[2];
            GscVm.Scr_AddFloat(instance, MathF.Sqrt(y * y + x * x + z * z));
        }));
        // ===== t6mp 007bd920 (body 004769e0): CScr_Length =====
        GscNatives.Register(0x007bd920, (GscBuiltinFunction)(instance =>
        {
            Span<float> v = stackalloc float[3];
            GscVm.Scr_GetVector(instance, 0, v);
            GscVm.Scr_AddFloat(instance, MathF.Sqrt(v[1] * v[1] + v[0] * v[0] + v[2] * v[2]));
        }));
        // ===== t6mp 007bd980 (body 00476a40): CScr_LengthSquared =====
        GscNatives.Register(0x007bd980, (GscBuiltinFunction)(instance =>
        {
            Span<float> v = stackalloc float[3];
            GscVm.Scr_GetVector(instance, 0, v);
            GscVm.Scr_AddFloat(instance, v[1] * v[1] + v[0] * v[0] + v[2] * v[2]);
        }));
        // ===== t6mp 006e15e0 (body 0047da20): CScr_GetSubStr =====
        // [start, end) of the string, end defaulting to 0x7fffffff; stops at the terminator; "string too long" before
        // the 0x401st character is copied.
        GscNatives.Register(0x006e15e0, (GscBuiltinFunction)(instance =>
        {
            byte[] text = Text(instance, 0);
            int start = GscVm.Scr_GetInt(instance, 1);
            int end = instance.gScrVmPub.outparamcount < 3 ? 0x7fffffff : GscVm.Scr_GetInt(instance, 2);
            var result = new List<byte>();
            for (int at = start; at < end; ++at)
            {
                if (result.Count > 0x3ff) GscVm.Scr_Error(instance, "string too long", false);
                // Retail indexes the string without a bounds test: an index outside it is the port's loud failure.
                if ((uint)at >= (uint)text.Length) throw new GscTrapException(0x006e15e0, "getsubstr start index is outside the string");
                if (text[at] == 0) break;
                result.Add(text[at]);
            }
            result.Add(0);
            GscVm.Scr_AddString(instance, result.ToArray());
        }));
        // ===== t6mp 007c0790 (body 0047d9c0): CScr_IsSubStr =====
        GscNatives.Register(0x007c0790, (GscBuiltinFunction)(instance =>
        {
            byte[] needle = Text(instance, 1), text = Text(instance, 0);
            GscVm.Scr_AddInt(instance, text.AsSpan(0, text.Length - 1).IndexOf(needle.AsSpan(0, needle.Length - 1)) >= 0 ? 1 : 0);
        }));
        // ===== t6mp 005e7cc0 (body 0047daf0): CScr_StrTok =====
        // An array of the runs between delimiter characters; a run of 0x400 characters is "string too long".
        GscNatives.Register(0x005e7cc0, (GscBuiltinFunction)(instance =>
        {
            uint textId = GscVm.Scr_GetConstString(instance, 0), delimiterId = GscVm.Scr_GetConstString(instance, 1);
            byte[] text = Bytes(instance, textId), delimiters = Bytes(instance, delimiterId);
            int delimiterCount = delimiters.Length - 1;
            instance.sl.SL_AddRefToString(textId); instance.sl.SL_AddRefToString(delimiterId);
            var token = new List<byte>();
            GscVm.Scr_MakeArray(instance);
            foreach (byte c in text)
            {
                if (c == 0) break;
                if (delimiters.AsSpan(0, delimiterCount).IndexOf(c) >= 0)
                {
                    if (token.Count != 0) { Flush(); }
                    continue;
                }
                token.Add(c);
                if (token.Count > 0x3ff)
                {
                    instance.sl.SL_RemoveRefToString(textId); instance.sl.SL_RemoveRefToString(delimiterId);
                    GscVm.Scr_Error(instance, "string too long", false);
                }
            }
            if (token.Count != 0) Flush();
            instance.sl.SL_RemoveRefToString(textId); instance.sl.SL_RemoveRefToString(delimiterId);

            void Flush()
            {
                token.Add(0);
                GscVm.Scr_AddString(instance, token.ToArray());
                GscVm.Scr_AddArray(instance);
                token.Clear();
            }
        }));
        // ===== t6mp 0053d7f0 (body 004752b0): CScr_ToLower =====
        GscNatives.Register(0x0053d7f0, (GscBuiltinFunction)(instance =>
        {
            byte[] text = Text(instance, 0);
            byte[] lower = new byte[0x400];
            for (int index = 0; index < 0x400; ++index)
            {
                byte c = text[index];
                lower[index] = c is >= (byte)'A' and <= (byte)'Z' ? (byte)(c + 0x20) : c;
                if (lower[index] == 0) { GscVm.Scr_AddString(instance, lower.AsSpan(0, index + 1)); return; }
            }
            GscVm.Scr_Error(instance, "string too long", false);
        }));
        // ===== t6mp 007bf6b0 (body 0047c210): CScr_GetRealTime =====
        // Sys_Milliseconds: timeGetTime() less the time base its first use takes.
        GscNatives.Register(0x007bf6b0, (GscBuiltinFunction)(instance =>
            GscVm.Scr_AddInt(instance, instance.host!.Sys_Milliseconds())));
        // ===== t6mp 007be1e0 (body 0047faa0): CScr_IsSplitScreen =====
        GscNatives.Register(0x007be1e0, (GscBuiltinFunction)(instance => GscVm.Scr_AddInt(instance, 0)));
        // ===== t6mp 007c1000 (body 0047fa30): CScr_LocalClientActive =====
        // clientUIActives[parameter 0].flags & 1, the index unchecked: this client has the one slot.
        GscNatives.Register(0x007c1000, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007c1000);
            int index = GscVm.Scr_GetInt(instance, 0);
            if (index != 0) throw new GscTrapException(0x007c1000, $"localclientactive({index}) reads past the single clientUIActives slot");
            GscVm.Scr_AddInt(instance, world.LocalClientUiActive ? 1 : 0);
        }));
    }

    // Scr_GetConstString's text, terminator included.
    static byte[] Text(GscInstance instance, uint index) => Bytes(instance, GscVm.Scr_GetConstString(instance, index));

    static byte[] Bytes(GscInstance instance, uint id)
    {
        var text = instance.sl.SL_ConvertToString(id);
        int end = text.IndexOf((byte)0);
        byte[] result = new byte[(end < 0 ? text.Length : end) + 1];
        text[..(result.Length - 1)].CopyTo(result);
        return result;
    }
}

internal sealed partial class T6ClientScriptWorld
{
    // The cg_entities slots a snapshot has ever filled this level (nextState.number is the slot from then on).
    readonly HashSet<int> centitiesAdmitted = [];
    internal bool CentityEverAdmitted(int number) => centitiesAdmitted.Contains(number);
    internal int LinkParentNumber(int number) => LinkParent(number);
}
