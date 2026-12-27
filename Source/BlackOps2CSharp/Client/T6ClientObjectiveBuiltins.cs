using System.Text;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// The client script objectives: cg.clientObjectives[32] (objective_t) and their map icons objectiveMapInfo[32 + i][2].
// The compass draws the ones in state 1 (LUIElement_Compass_Objectives 0087adf0, through cg.localObjectiveStates_desc,
// which these builtins keep equal to the objectives' states).
internal static class T6ClientObjectiveBuiltins
{
    // objectiveState_t as the state parser yields it (CObjectiveStateIndexFromString, recovered 0048f380 / t6mp
    // 006ddf50): empty 0, active 1, invisible 2.
    const int OBJST_EMPTY = 0, OBJST_ACTIVE = 1, OBJST_INVISIBLE = 2;

    internal static void Register()
    {
        // ===== t6mp 007cc6b0 (body 0048f400): CScr_Objective_Add =====
        // (localClientNum, index, state[, origin[, team[, owner]]]). The entity link is dropped; the origin is
        // truncated to integers; the team is 0 without parameter 4.
        Function(0x007cc6b0, (instance, cg) =>
        {
            uint count = GscVm.Scr_GetNumParam(instance);
            if (Index(instance) is not { } index) return;
            var objective = cg.clientObjectives[index];
            objective.entNum = 0x3ff;
            uint text = GscVm.Scr_GetConstString(instance, 2) & 0xffff;
            if (!State(instance, text, out int state))
                GscVm.Scr_ParamError(instance, 2, $"Illegal objective state \"{Name(instance, text)}\". Valid states are \"empty\", \"invisible\", \"current\", \"active\"\n");
            SetState(cg, index, state);
            if (count > 3)
            {
                Span<float> origin = stackalloc float[3];
                GscVm.Scr_GetVector(instance, 3, origin);
                objective.origin[0] = (int)origin[0]; objective.origin[1] = (int)origin[1]; objective.origin[2] = (int)origin[2];
                objective.entNum = 0x3ff;
            }
            objective.teamNum = count < 5 ? (byte)0 : (byte)Team(instance, 4);
            if (count > 5) objective.ownerNum = unchecked((short)GscVm.Scr_GetEntityRef(instance, 5).entnum);
        });
        // ===== t6mp 007ccce0 (body 0048fab0): CScr_Objective_Delete =====
        Function(0x007ccce0, (instance, cg) =>
        {
            if (Index(instance) is not { } index) return;
            var objective = cg.clientObjectives[index];
            SetState(cg, index, OBJST_EMPTY);
            objective.origin[0] = objective.origin[1] = objective.origin[2] = 0;
            objective.entNum = 0x3ff;
            objective.teamNum = 0;
            objective.icon = 0;
            for (int slot = 0; slot < 2; ++slot)
            {
                var info = cg.objectiveMapInfo[(index + 32) * 2 + slot];
                info.icon = 0; info.iconSize = 0; info.flags = 0;
            }
        });
        // ===== t6mp 007ccdc0 (body 0048fb90): CScr_Objective_State =====
        // An empty or invisible objective drops its entity link.
        Function(0x007ccdc0, (instance, cg) =>
        {
            if (Index(instance) is not { } index) return;
            uint text = GscVm.Scr_GetConstString(instance, 2) & 0xffff;
            if (!State(instance, text, out int state))
                GscVm.Scr_ParamError(instance, 2, $"Illegal objective state \"{Name(instance, text)}\". Valid states are \"empty\", \"invisible\", \"current\", \"active\"\n");
            SetState(cg, index, state);
            if (state is OBJST_EMPTY or OBJST_INVISIBLE) cg.clientObjectives[index].entNum = 0x3ff;
        });
        // ===== t6mp 007cc820 (body 0048f5a0): CScr_Objective_SetIcon =====
        // (localClientNum, index, material): "" is rgp.defaultMaterial, else Material_Register (00734000); the same
        // material goes to the objective and to both of its map infos.
        GscNatives.Register(0x007cc820, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, 0x007cc820);
            var cg = world.Engine.cgArray ?? throw new GscTrapException(0x007cc820, "objective_seticon has no cgame owner");
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            int index = GscVm.Scr_GetInt(instance, 1);
            byte[] name = instance.sl.SL_ConvertToString(GscVm.Scr_GetConstString(instance, 2)).ToArray();
            int end = Array.IndexOf(name, (byte)0);
            if (end >= 0) name = name[..end];
            if (index is < 0 or > 0x1f) { IndexError(instance, index); return; }
            var assets = T6.Content.Lui.Lui.Assets ??
                throw new GscTrapException(0x007cc820, "objective_seticon has no material registry");
            uint material = name.Length == 0 ? assets.DefaultMaterial : assets.FindMaterial(name);
            cg.clientObjectives[index].icon = unchecked((int)material);   // objective_t.icon (cg + 0x68f7c + index * 0x30)
            cg.objectiveMapInfo[(index + 32) * 2].icon = material;
            cg.objectiveMapInfo[(index + 32) * 2 + 1].icon = material;
        }));
        // ===== t6mp 007cc9b0 (body 0048f760): CScr_Objective_SetIconSize =====
        Function(0x007cc9b0, (instance, cg) =>
        {
            int index = GscVm.Scr_GetInt(instance, 1);
            float size = (float)GscVm.Scr_GetFloat(instance, 2);
            if (index is < 0 or > 0x1f) { IndexError(instance, index); return; }
            cg.objectiveMapInfo[(index + 32) * 2].iconSize = size;
            cg.objectiveMapInfo[(index + 32) * 2 + 1].iconSize = size;
        }, parameters: 3);
        // ===== t6mp 007cc8d0 (body 0048f670): CScr_Objective_SetStencil =====
        // Bit 5 (stencilToPartialMap) of both map infos' flags.
        Function(0x007cc8d0, (instance, cg) =>
        {
            int index = GscVm.Scr_GetInt(instance, 1);
            int value = GscVm.Scr_GetInt(instance, 2);
            if (index is < 0 or > 0x1f) { IndexError(instance, index); return; }
            Flags(cg, index, 0xdf, (byte)((value & 1) << 5));
        }, parameters: 3);
        // ===== t6mp 007ccc00 (body 0048f9c0): CScr_Objective_FlipIcon =====
        // Bit 2 of both map infos' flags. Retail asks for exactly 3 parameters (the table admits only 2).
        Function(0x007ccc00, (instance, cg) =>
        {
            if (Index(instance) is not { } index) return;
            Flags(cg, index, 0xfb, (byte)(GscVm.Scr_GetInt(instance, 2) != 0 ? 4 : 0));
        }, parameters: 3);
        // ===== t6mp 007cca80 (body 0048f830): CScr_Objective_OnEntity =====
        // (localClientNum, index, entity, rotateWithEntity, clipToMap, colorMaterialInCode): the entity link and bits
        // 1, 3 and 4 of both map infos' flags.
        Function(0x007cca80, (instance, cg) =>
        {
            if (Index(instance) is not { } index) return;
            var entity = GscVm.Scr_GetEntityRef(instance, 2);
            int rotate = GscVm.Scr_GetInt(instance, 3), clip = GscVm.Scr_GetInt(instance, 4), color = GscVm.Scr_GetInt(instance, 5);
            cg.clientObjectives[index].entNum = unchecked((short)entity.entnum);
            Flags(cg, index, 0xe5, (byte)((rotate != 0 ? 2 : 0) | (clip != 0 ? 8 : 0) | (color != 0 ? 0x10 : 0)));
        }, parameters: 6);
    }

    static void SetState(LuiCodCgame cg, int index, int state)
    {
        cg.clientObjectives[index].state = state;
        cg.localObjectiveStates_desc[index] = state;
    }

    static void Flags(LuiCodCgame cg, int index, byte keep, byte set)
    {
        for (int slot = 0; slot < 2; ++slot)
        {
            var info = cg.objectiveMapInfo[(index + 32) * 2 + slot];
            info.flags = (byte)(info.flags & keep | set);
        }
    }

    // CObjectiveStateIndexFromString: "empty", "invisible" and "active" parse; anything else (the "current" the error
    // text still lists) is 0 and the script error.
    static bool State(GscInstance instance, uint text, out int state)
    {
        var names = instance.scr_const!;
        if (text == names["empty"]) { state = OBJST_EMPTY; return true; }
        if (text == names["invisible"]) { state = OBJST_INVISIBLE; return true; }
        if (text == names["active"]) { state = OBJST_ACTIVE; return true; }
        state = OBJST_EMPTY;
        return false;
    }

    static string Name(GscInstance instance, uint text) => text == 0 ? "(null)"
        : Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(text)).TrimEnd('\0');

    // Parameter 1: the objective index, 0..31.
    static int? Index(GscInstance instance)
    {
        int index = GscVm.Scr_GetInt(instance, 1);
        if (index is >= 0 and <= 0x1f) return index;
        IndexError(instance, index);
        return null;
    }

    static void IndexError(GscInstance instance, int index) =>
        GscVm.Scr_ParamError(instance, 1, $"index {index} is an illegal objective index. Valid indexes are 0 to {0x1f}\n");

    // Scr_GetTeam (t6mp 00617b30, recovered 0077aea0) on the client instance.
    internal static int Team(GscInstance instance, uint index)
    {
        ushort text = (ushort)GscVm.Scr_GetConstString(instance, index);
        var names = instance.scr_const!;
        if (text == names["axis"]) return 2;
        if (text == names["allies"]) return 1;
        for (int team = 3; team <= 8; ++team)
            if (text == names[$"team{team}"]) return team;
        if (text == names["neutral"]) return 0;
        if (text == names["spectator"]) return 9;
        if (text != names["none"] && text != names["free"])
            GscVm.Scr_Error(instance, $"'{Name(instance, text)}' is an illegal team string. Must be allies, axis, team3, team4, team5, team6, team7, team8, none, or spectator.", false);
        return 0;
    }

    // The shared prologue: the exact parameter count some of them demand ("Expected N parameters, received M"), then
    // CScr_GetLocalClientNum.
    static void Function(uint address, Action<GscInstance, LuiCodCgame> body, int parameters = 0) =>
        GscNatives.Register(address, (GscBuiltinFunction)(instance =>
        {
            var world = T6ClientEntityQueryBuiltins.World(instance, address);
            var cg = world.Engine.cgArray ?? throw new GscTrapException(address, "client objective builtin has no cgame owner");
            if (parameters != 0 && GscVm.Scr_GetNumParam(instance) != parameters)
                GscVm.Scr_Error(instance, $"Expected {parameters} parameters, received {GscVm.Scr_GetNumParam(instance)}\n", false);
            if (!T6ClientEntityQueryBuiltins.LocalClient(instance)) return;
            body(instance, cg);
        }));
}
