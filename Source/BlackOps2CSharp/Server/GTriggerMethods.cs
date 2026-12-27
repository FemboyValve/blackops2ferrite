using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The trigger-entity script methods that set a use trigger's team / perk / ignored entity / claimer: setteamfortrigger,
// setexcludeteamfortrigger, setperkfortrigger, setignoreentfortrigger, clientclaimtrigger, clientreleasetrigger,
// releaseclaimedtrigger. Each checks the entity's classname against its allowed trigger classes first (the error names the
// classes) and then writes a byte / word of the trigger's data (the union at gentity_t + 0x22c, the team byte, and
// s.otherEntityNum).
// ============================================================================

internal sealed partial class T6ServerGame
{
    const uint TriggerClaimerOffset = 0x238, TriggerPerkOffset = 0x23c, TriggerExcludeTeamOffset = 0x23f;   // gentity_t trigger data

    void RegisterTriggerMethods()
    {
        Method(0x0084bd20, (g, e) => g.ScriptEnt_UseTriggerRequireLookAt(e));
        Method(0x0084bd80, (g, e) => g.ScriptEnt_TriggerIgnoreTeam(e));
        Method(0x0085b180, (g, e) => g.ScriptEnt_SetTeamForTrigger(e, exclude: false));
        Method(0x0085b260, (g, e) => g.ScriptEnt_SetTeamForTrigger(e, exclude: true));
        Method(0x00854e80, (g, e) => g.ScriptEnt_SetPerkForTrigger(e));
        Method(0x00854f90, (g, e) => g.ScriptEnt_SetIgnoreEntForTrigger(e));
        Method(0x00854ff0, (g, e) => g.ScriptEnt_ClientClaimTrigger(e));
        Method(0x00855110, (g, e) => g.ScriptEnt_ClientReleaseTrigger(e));
        Method(0x00855220, (g, e) => g.ScriptEnt_ReleaseClaimedTrigger(e));
    }

    // ZM0084a850. Authored classes or handler22 qualify; no argument is read.
    // The player-use-list consumes this byte independently of trigger touch.
    void ScriptEnt_UseTriggerRequireLookAt(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        ushort classname = mem.U16(ent + GE.classname);
        if (classname != scr_const["trigger_use"] && classname != scr_const["trigger_radius_use"] &&
            classname != scr_const["trigger_box"] && mem.U8(ent + GE.handler) != 22)
            GscVm.Scr_Error(inst, "The UseTriggerRequireLookAt command only works on trigger_use entities.\n", false);
        mem.U8(ent + 0x23d) = 1;
    }

    // Canonical MP 0084bd80, authenticated ZM 0084a8b0. No parameters are read:
    // this is a boolean bypass for player-use-list team filtering, not a team mask.
    // The actual player-use consumer (ZM 0086b840) is not yet ported; touch filtering
    // has its own retail contract and must not start consulting this flag.
    void ScriptEnt_TriggerIgnoreTeam(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        RequireTriggerClass(ent, ["trigger_radius", "trigger_box", "trigger_radius_use"],
            "triggerignoreteam: trigger entity must be of type {0}, {1} or {2}");
        mem.U8(ent + 0x23e) = 1;
    }

    /// <summary>The five trigger classes the set / claim methods accept, in the order their errors print them (scr_const
    /// 24e56c2 trigger_use, 24e56c4 trigger_use_touch, 24e56ca trigger_radius, 24e56cc trigger_box, 24e56d0 trigger_radius_use).</summary>
    static readonly string[] SettableTriggerClasses = ["trigger_use", "trigger_use_touch", "trigger_radius", "trigger_box", "trigger_radius_use"];

    /// <summary>Script error unless the entity's classname is one of the classes (the message formats the class names).</summary>
    void RequireTriggerClass(uint ent, string[] classes, string messageFormat)
    {
        ushort classname = mem.U16(ent + GE.classname);
        foreach (string name in classes)
        {
            if (classname == scr_const[name])
                return;
        }
        GscVm.Scr_Error(inst, string.Format(messageFormat, classes.Cast<object>().ToArray()), false);
    }

    // ===== t6mp 0085b180 / 0085b260: setteamfortrigger(team) / setexcludeteamfortrigger(team) =====
    // The team byte (gentity_t.team) and whether it excludes (+0x23f); both print "setteamfortrigger:" in their error.
    void ScriptEnt_SetTeamForTrigger(scr_entref_t entref, bool exclude)
    {
        uint ent = EntityOfEntref(entref);
        RequireTriggerClass(ent, SettableTriggerClasses, "setteamfortrigger: trigger entity must be of type {0}, {1}, {2}, {3} or {4}");
        mem.U8(ent + (uint)GL.gentity_t.team) = (byte)Scr_GetTeam(0);                           // 0085b32f 00617b30
        mem.U8(ent + TriggerExcludeTeamOffset) = (byte)(exclude ? 1 : 0);
    }

    // ===== t6mp 00854e80: setperkfortrigger(perk) =====
    void ScriptEnt_SetPerkForTrigger(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        RequireTriggerClass(ent, SettableTriggerClasses, "setperkfortrigger: trigger entity must be of type {0}, {1}, {2}, {3} or {4}");
        var name = GscVm.Scr_GetString(inst, 0);                                                // 00854f49 0054e990
        int perk = BgPerks.BG_GetPerkIndexForName(name);                                        // 00854f51 00412b30
        if ((uint)perk > 0xff)
            GscVm.Scr_Error(inst, $"setperkfortrigger: perk index '{perk}' is out of bounds for perk '{S(name)}'", false);
        mem.U8(ent + TriggerPerkOffset) = (byte)perk;
    }

    // ===== t6mp 00854f90: setignoreentfortrigger(entity) =====
    // Only a trigger_radius_use; its error text says "setperkfortrigger" (retail copy). The entity's number goes to
    // s.otherEntityNum.
    void ScriptEnt_SetIgnoreEntForTrigger(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        RequireTriggerClass(ent, ["trigger_radius_use"], "setperkfortrigger: trigger entity must be of type {0}");
        uint other = SpawnScrGetEntity(0);                                                      // 00854fda 00443170
        mem.U16(ent + (uint)(GL.gentity_t.s + GL.entityState_s.otherEntityNum)) = (ushort)mem.I32(other + GE.s_number);
    }

    // ===== t6mp 00854ff0: clientclaimtrigger(trigger) =====
    // The method's entity must be a client. A free trigger (claimer 0x3ff) or one this client already claims is claimed
    // by this client's number.
    void ScriptEnt_ClientClaimTrigger(scr_entref_t entref)
    {
        uint client = ClaimerClient(entref, "clientclaimtrigger: claimer must be a client.");
        uint trigger = SpawnScrGetEntity(0);                                                    // 00855022
        RequireTriggerClass(trigger, SettableTriggerClasses,
            "clientclaimtrigger: trigger entity must be of type {0} or {1} or {2} or {3} or {4}");
        int claimer = mem.I32(trigger + TriggerClaimerOffset);
        int number = mem.I32(client + GL.playerState_s.clientNum);
        if (claimer == 0x3ff || claimer == number)
            mem.I32(trigger + TriggerClaimerOffset) = number;
    }

    // ===== t6mp 00855110: clientreleasetrigger(trigger) =====
    void ScriptEnt_ClientReleaseTrigger(scr_entref_t entref)
    {
        uint client = ClaimerClient(entref, "clientreleasetrigger: releaser must be a client.");
        uint trigger = SpawnScrGetEntity(0);                                                    // 00855142
        RequireTriggerClass(trigger, SettableTriggerClasses,
            "clientreleasetrigger: trigger entity must be of type {0} or {1} or {2} or {3} or {4}");
        if (mem.I32(trigger + TriggerClaimerOffset) == mem.I32(client + GL.playerState_s.clientNum))
            mem.I32(trigger + TriggerClaimerOffset) = 0x3ff;
    }

    // ===== t6mp 00855220: releaseclaimedtrigger() =====
    void ScriptEnt_ReleaseClaimedTrigger(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        RequireTriggerClass(ent, ["trigger_use", "trigger_use_touch"], "releaseclaimedtrigger: trigger entity must be of type {0} or {1}");
        mem.I32(ent + TriggerClaimerOffset) = 0x3ff;
    }

    uint ClaimerClient(scr_entref_t entref, string notClientError)
    {
        uint ent = EntityOfEntref(entref);
        uint client = mem.U32(ent + GE.client);
        if (client == 0)
            GscVm.Scr_Error(inst, notClientError, false);
        return client;
    }
}
