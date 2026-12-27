using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

internal static class T6ClientVisionBuiltins
{
    internal static void Register()
    {
        // Authenticated t6mp007c7550. This prepares mode4; activation is
        // playerState.otherFlags1000 at the separate refdef publication path.
        GscNatives.Register(0x007c7550, (GscBuiltinMethod)((instance, reference) =>
        {
            var world = (instance.host as T6ClientScriptHost)?.Runtime.World as T6ClientScriptWorld ??
                throw new GscTrapException(0x007c7550, "setinfraredvisionset has no cgame vision owner");
            world.RequireGameplayPhase();
            if (reference.classnum != 0)
            {
                GscVm.Scr_Error(instance, "not an entity", false);
                return;
            }
            if (reference.client != 0)
                throw new GscTrapException(0x007c7550, "local-client vision owner is not admitted");
            // Retail only rejects a different entity when its dedicated-server
            // predicate is true. This is the admitted live client owner.
            string name = Encoding.Latin1.GetString(GscVm.Scr_GetString(instance, 0));
            world.VisionSets.SetInfrared(name);
        }));

        // ===== t6mp 007c1c10: CScr_VisionSetNaked (server 00481ac0) =====
        // (localClientNum, name[, seconds]). Two parameters: 1000 ms. Three: the float is read first, as
        // lrint((float)(seconds * 1000) + 2^-30) on the x87 stack (00c163dc, 00c085f8). Any other count returns.
        // Then the local client number, the name, CG_VisionSetStartLerp_To(NAKED, TO_SMOOTH, name, duration). The
        // name does not become cg.visionNameNaked: only the configstring writes that.
        GscNatives.Register(0x007c1c10, (GscBuiltinFunction)(instance =>
        {
            var world = World(instance, 0x007c1c10);
            int duration = 1000;
            uint count = GscVm.Scr_GetNumParam(instance);
            if (count != 2)
            {
                if (count != 3) return;
                float scaled = (float)((double)(float)GscVm.Scr_GetFloat(instance, 2) * 1000.0);
                duration = Fistp((double)scaled + 9.313225746154785e-10);
            }
            if (!LocalClient(instance)) return;
            string name = Encoding.Latin1.GetString(GscVm.Scr_GetString(instance, 1));
            world.VisionSets.StartLerpTo(Cgame(world, 0x007c1c10), T6ClientVisionSets.ModeNaked,
                T6ClientVisionSets.StyleToSmooth, name, duration);
        }));

        // ===== t6mp 007c1cc0: CScr_VisionSetNakedLerp (server 00481b70) =====
        // (localClientNum, nameTo, nameFrom, fraction): the fraction clamped to [0, 1], then
        // CG_VisionSetLerp_To(NAKED, CUSTOM_VALUE, nameTo, nameFrom, fraction) (006bb7e0).
        GscNatives.Register(0x007c1cc0, (GscBuiltinFunction)(instance =>
        {
            var world = World(instance, 0x007c1cc0);
            if (!LocalClient(instance)) return;
            string nameTo = Encoding.Latin1.GetString(GscVm.Scr_GetString(instance, 1));
            string nameFrom = Encoding.Latin1.GetString(GscVm.Scr_GetString(instance, 2));
            float fraction = T6ClientVisionSets.Clamp01((float)GscVm.Scr_GetFloat(instance, 3));
            world.VisionSets.LerpTo(Cgame(world, 0x007c1cc0), T6ClientVisionSets.ModeNaked, nameTo, nameFrom, fraction);
        }));

        // ===== t6mp 007c1d70: CScr_GetVisionSetNaked (server 00481c10) =====
        // Parameter 0 is read as an int and not checked; the result is cg.visionNameNaked.
        GscNatives.Register(0x007c1d70, (GscBuiltinFunction)(instance =>
        {
            var world = World(instance, 0x007c1d70);
            GscVm.Scr_GetInt(instance, 0);
            GscVm.Scr_AddString(instance, Encoding.Latin1.GetBytes(Cgame(world, 0x007c1d70).visionNameNaked + "\0"));
        }));
    }

    // fistp under the default rounding mode (nearest, ties to even); out of range stores the integer indefinite.
    static int Fistp(double value)
    {
        double rounded = Math.Round(value, MidpointRounding.ToEven);
        return rounded >= -2147483648.0 && rounded <= 2147483647.0 ? (int)rounded : int.MinValue;
    }

    // The local client test these functions inline (t6mp 007c1c68 ..): 0 is the only local client.
    static bool LocalClient(GscInstance instance)
    {
        int index = GscVm.Scr_GetInt(instance, 0);
        if (index == 0) return true;
        GscVm.Scr_Error(instance, $"Trying to get a local client index for a client '{index}' that is not a local client.", false);
        return false;
    }

    static T6.Content.LuiCod.LuiCodCgame Cgame(T6ClientScriptWorld world, uint address) => world.Engine.cgArray ??
        throw new GscTrapException(address, "The vision set builtin has no cgame owner.");

    static T6ClientScriptWorld World(GscInstance instance, uint address)
    {
        var world = (instance.host as T6ClientScriptHost)?.Runtime.World as T6ClientScriptWorld ??
            throw new GscTrapException(address, "The vision set builtin has no cgame vision owner.");
        world.RequireGameplayPhase();
        return world;
    }
}
