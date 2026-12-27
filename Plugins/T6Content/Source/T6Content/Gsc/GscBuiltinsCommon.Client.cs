using static T6.Content.Gsc.GscVm;

namespace T6.Content.Gsc;

internal static partial class GscBuiltinsCommon
{
    // Separate client dispatch addresses. These array operations use the shared
    // variable primitives with SCRIPTINSTANCE_CLIENT; their parent IDs, refs and
    // error state stay in the supplied instance. No name-based fallback exists.
    static void RegisterClient()
    {
        RegisterClientMath();
        RegisterClientSurfaces();
        RegisterClientStartup();
        RegisterClientTick();
        RegisterClientSystemTime();
        GscNatives.Register(0x007c15e0, CScr_Array);
        GscNatives.Register(0x007c16c0, GScr_ArrayRemoveValue);
        GscNatives.Register(0x007c1750, GScr_ArrayRemoveIndex);
        GscNatives.Register(0x007c17e0, GScr_ArrayInsert);
        GscNatives.Register(0x007c1850, GScr_ArrayCombine);
        GscNatives.Register(0x007c1910, GScr_ArrayCopy);
        GscNatives.Register(0x007c19a0, GScr_IsInArray);
        GscNatives.Register(0x007bfb00, GScr_GetArrayKeys);
        GscNatives.Register(0x007bd180, GScr_IsString);
        GscNatives.Register(0x007bd1a0, GScr_IsArray);
        // Each table wrapper passes instance 1 to the identical shared body.
        GscNatives.Register(0x007c2210, GScr_TableLookup);
        GscNatives.Register(0x007c2220, GScr_TableLookupIString);
        GscNatives.Register(0x007c21f0, GScr_TableLookupRowNum);
        GscNatives.Register(0x007c2200, GScr_TableLookupColumnForRow);
        GscNatives.Register(0x007c21e0, GScr_TableLookupFindCoreAsset);
        GscNatives.Register(0x007bd3d0, CScr_RandomInt);
        GscNatives.Register(0x007bd410, CScr_RandomFloat);
        GscNatives.Register(0x007bd450, CScr_RandomIntRange);
        GscNatives.Register(0x007bd4a0, CScr_RandomFloatRange);
    }

    // 007c15e0..007c16a4 differs from server 008414b0: after copying each
    // argument with a ref, the client adds it to the result but has no server
    // RemoveRefToValue tail. Preserve the actual client reference transaction.
    static void CScr_Array(GscInstance inst)
    {
        int count = (int)Scr_GetNumParam(inst);
        var values = new VariableValue[Math.Max(count, 0)];
        for (int i = 0; i < count; ++i)
        {
            if (Scr_GetType(inst, (uint)i) == VarType.VAR_UNDEFINED)
            {
                count = i;
                break;
            }
            values[i] = GetParamValue(inst, (uint)i);
            GscVariable.AddRefToValue(inst, values[i].type, values[i].u);
        }
        Scr_MakeArray(inst);
        for (int i = 0; i < count; ++i)
        {
            Scr_AddValue(inst, values[i]);
            Scr_AddArray(inst);
        }
    }

    // Retail client owns holdrand at 00d631f8, independent of server 00d51934.
    // 0056b250 and 006d2690 step the same LCG but never share the server state.
    static uint clientHoldrand = 0x89abcdef;
    /// <summary>NOT RETAIL, diagnostics: the client random stream state (client-state fingerprint).</summary>
    internal static uint ClientRandomState => clientHoldrand;
    static uint ClientRandomNext()
    {
        clientHoldrand = unchecked(clientHoldrand * 0x343fd + 0x269ec3);
        return clientHoldrand >> 17;
    }

    static int ClientRandomInt(int min, int max) =>
        unchecked((int)(((long)unchecked(max - min) * ClientRandomNext()) >> 15) + min);

    // Actual paired client 006d2690 uses x87 arithmetic, with the caller storing
    // the result to float. Do not substitute single precision source recovery.
    static float ClientRandomFloat(float min, float max) =>
        (float)(((double)max - min) * ClientRandomNext() * 3.0517578125e-05 + min);

    static void CScr_RandomInt(GscInstance inst)
    {
        int max = Scr_GetInt(inst, 0);
        if (max <= 0)
        {
            Scr_Error(inst, "RandomInt parm must be positive integer.\n", false);
            return;
        }
        Scr_AddInt(inst, ClientRandomInt(0, max));
    }

    static void CScr_RandomFloat(GscInstance inst) =>
        Scr_AddFloat(inst, ClientRandomFloat(0, (float)Scr_GetFloat(inst, 0)));

    static void CScr_RandomIntRange(GscInstance inst)
    {
        int min = Scr_GetInt(inst, 0), max = Scr_GetInt(inst, 1);
        if (max <= min)
            Scr_Error(inst, "RandomIntRange range must be positive integer.\n", false);
        Scr_AddInt(inst, ClientRandomInt(min, max));
    }

    static void CScr_RandomFloatRange(GscInstance inst)
    {
        float min = (float)Scr_GetFloat(inst, 0), max = (float)Scr_GetFloat(inst, 1);
        // 007bd4c8: jbe permits equal endpoints and unordered operands. The
        // server's 0083dcc8 jb rejects equality and cannot be aliased here.
        if (max < min)
            Scr_Error(inst, "Scr_RandomFloatRange range must be positive float.\n", false);
        Scr_AddFloat(inst, ClientRandomFloat(min, max));
    }
}
