using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// G4: the use-hint builtins of triggers and script movers -- setcursorhint, sethintstring, sethintstringforperk,
// setrevivehintstring. They write the entity's hint type / hint string index (an index into the hint-string
// configstrings 0x188 .. 0x1e7) into entityState_s members that the cgame reads for the "Press [use] to ..." prompt.
//
// entityState_s members used (t6mp offsets in the entity): un3 +0xa0 hint type (-1 inherit, 1..6 the HINT_* table, 7
// HINT_WEAPON), weapon +0xe4 (the hint weapon), un2 +0x91 / +0x92 the perk hint (perk index, hint string), un1 +0xf6 the
// hint string index (0xff none); gentity_t.team +0x173 (the trigger team of a radius / box trigger, revive hint),
// flags +0x188.
// ============================================================================

internal sealed partial class T6ServerGame
{
    const int EntHintType = 0xa0, EntHintWeapon = 0xe4, EntHintPerkIndex = 0x91, EntHintPerkString = 0x92, EntHintString = 0xf6;
    const int EntTeamByte = 0x173;
    const int MaxHintStrings = 0x60;

    /// <summary>g_hintstrings (t6mp 00d4dac8): the HINT_* type names; index 0 is the empty string.</summary>
    static readonly string[] s_hintTypeNames = ["", "HINT_NOICON", "HINT_SEAT", "HINT_ACTIVATE", "HINT_HEALTH", "HINT_SPECTATOR", "HINT_TEAMPOT"];

    // ===== t6mp 006aa830: G_HintStringIndex(string, &index) (server 00600?) =====
    // The first of the 0x60 hint-string configstrings (0x188..) that is empty (it takes the string) or equals it
    // (case-sensitive); none: index -1, false.
    bool G_HintStringIndex(string value, out int index)
    {
        for (int i = 0; i < MaxHintStrings; ++i)
        {
            string current = SV_GetConfigstring(0x188 + i);
            if (current.Length == 0)
            {
                SV_SetConfigstring(0x188 + i, value);
                index = i;
                return true;
            }
            if (string.Equals(current, value, StringComparison.Ordinal))
            {
                index = i;
                return true;
            }
        }
        index = -1;
        return false;
    }

    /// <summary>The trigger classnames the hint builtins accept (scr_const trigger_use, trigger_use_touch, trigger_radius,
    /// trigger_box, trigger_radius_use).</summary>
    bool IsHintTrigger(uint ent, bool use, bool useTouch, bool radius, bool box, bool radiusUse)
    {
        ushort classname = mem.U16(ent + GE.classname);
        return (use && classname == scr_const["trigger_use"]) || (useTouch && classname == scr_const["trigger_use_touch"])
            || (radius && classname == scr_const["trigger_radius"]) || (box && classname == scr_const["trigger_box"])
            || (radiusUse && classname == scr_const["trigger_radius_use"]);
    }

    const short ET_SCRIPTMOVER = 6;

    void RegisterHudHints()
    {
        // 0084b990 setcursorhint(type [, entity]) (server 005?): on a trigger the type "HINT_INHERIT" is -1 and, with
        // tu12_zombies_allow_hint_weapon_from_script, "HINT_WEAPON" is 7 with the weapon of parameter 1 (G5: trap); any
        // other call copies the weapon of the entity parameter (when parameter 1 is not a string) and looks the type up
        // in g_hintstrings[1..6] -- else "%s is not a valid hint type. See above for list of valid hint types\n".
        Method(0x0084b990, (g, e) =>
        {
            uint ent = g.EntityOfEntref(e);
            string type = S(GscVm.Scr_GetString(g.inst, 0));
            if (g.IsHintTrigger(ent, true, true, true, true, true))
            {
                if (Same(type, "HINT_INHERIT"))
                {
                    g.mem.I32(ent + EntHintType) = -1;
                    return;
                }
                if (g.DvarBool("tu12_zombies_allow_hint_weapon_from_script"))
                {
                    if (Same(type, "HINT_WEAPON"))
                    {
                        g.mem.I32(ent + EntHintType) = 7;
                        throw Trap(0x006f80f0, "setcursorhint(HINT_WEAPON): BG_GetWeaponIndexFromName (weapons are G5)");
                    }
                    g.mem.I32(ent + EntHintWeapon) = 0;
                }
            }
            if (GscVm.Scr_GetNumParam(g.inst) > 1 && GscVm.Scr_GetType(g.inst, 1) != 2)
                g.mem.I32(ent + EntHintWeapon) = g.mem.I32(g.Scr_GetEntity(1) + EntHintWeapon);
            for (int i = 1; i < 7; ++i)
            {
                if (Same(type, s_hintTypeNames[i]))
                {
                    g.mem.I32(ent + EntHintType) = i;
                    return;
                }
            }
            GscVm.Scr_Error(g.inst, $"{type} is not a valid hint type. See above for list of valid hint types\n", false);
        });

        // 0084baf0 sethintstring(text...) (server 005?): trigger_use / use_touch / radius / box / radius_use or a script mover
        // ("The setHintString command only works on trigger_use, ... or script mover entities.\n"); an empty string
        // clears the index (0xff); else the "Hint String" message goes through G_HintStringIndex ("Too many different
        // hintstring values. Max allowed is 96 different strings").
        Method(0x0084baf0, (g, e) =>
        {
            uint ent = g.EntityOfEntref(e);
            if (!g.IsHintTrigger(ent, true, true, true, true, true) && g.mem.I16(ent + GE.s_eType) != ET_SCRIPTMOVER)
                GscVm.Scr_Error(g.inst, "The setHintString command only works on trigger_use, trigger_radius, trigger_box, trigger_radius_use, trigger_use_touch, or script mover entities.\n", false);
            g.SetHintStringFromParams(ent, 0);
        });

        // 0084bc00 sethintstringforperk(perk, text...): a script mover only ("The SetHintStringForPerk command only works on
        // script mover entities.\n"); an empty string is ignored; else perk index (BG_GetPerkIndexForName 00412b30, 0 for
        // 0x40 or more) at +0x91 and the hint string index at +0x92.
        Method(0x0084bc00, (g, e) =>
        {
            uint ent = g.EntityOfEntref(e);
            if (g.mem.I16(ent + GE.s_eType) != ET_SCRIPTMOVER)
                GscVm.Scr_Error(g.inst, "The SetHintStringForPerk command only works on script mover entities.\n", false);
            int perk = BgPerks.BG_GetPerkIndexForName(GscVm.Scr_GetString(g.inst, 0));
            if (GscVm.Scr_GetType(g.inst, 1) == 2 && S(GscVm.Scr_GetString(g.inst, 1)).Length == 0)
                return;
            string text = g.Scr_ConstructMessageString(1, 1, "Hint String", 0x400);
            if (!g.G_HintStringIndex(text, out int hint))
                GscVm.Scr_Error(g.inst, $"Too many different hintstring values. Max allowed is {MaxHintStrings} different strings", false);
            if (perk >= 0x40)
                perk = 0;
            g.mem.U8(ent + EntHintPerkIndex) = (byte)perk;
            g.mem.U8(ent + EntHintPerkString) = (byte)hint;
        });

        // 0085aad0 setrevivehintstring(text [, team]): trigger_use / use_touch / radius / box only ("The setHintString command only works on trigger_use, trigger_radius, trigger_box or trigger_use_touch entities."); an
        // empty string clears (0xff); a radius / box trigger takes the team byte (+0x173; 0 without a team parameter); then
        // the hint string as sethintstring.
        Method(0x0085aad0, (g, e) =>
        {
            uint ent = g.EntityOfEntref(e);
            if (!g.IsHintTrigger(ent, true, true, true, true, false))
                GscVm.Scr_Error(g.inst, "The setHintString command only works on trigger_use, trigger_radius, trigger_box or trigger_use_touch entities.\n", false);
            g.SetHintStringFromParams(ent, 1);
        });
    }

    // The common tail of sethintstring (t6mp 0084bb5a..0084bbf6) and setrevivehintstring (0085ab27..0085ac00).
    void SetHintStringFromParams(uint ent, int variant)
    {
        if (GscVm.Scr_GetType(inst, 0) == 2 && S(GscVm.Scr_GetString(inst, 0)).Length == 0)
        {
            mem.U8(ent + EntHintString) = 0xff;
            return;
        }
        if (variant == 1 && (mem.U16(ent + GE.classname) == scr_const["trigger_radius"] || mem.U16(ent + GE.classname) == scr_const["trigger_box"]))
        {
            mem.U8(ent + EntTeamByte) = 0;
            if (GscVm.Scr_GetNumParam(inst) > 1)
                mem.U8(ent + EntTeamByte) = (byte)Scr_GetTeam(1);
        }
        string text = Scr_ConstructMessageString(0, (int)GscVm.Scr_GetNumParam(inst) - 1, "Hint String", 0x400);
        if (!G_HintStringIndex(text, out int index))
            GscVm.Scr_Error(inst, $"Too many different hintstring values. Max allowed is {MaxHintStrings} different strings", false);
        mem.U8(ent + EntHintString) = (byte)index;
    }
}
