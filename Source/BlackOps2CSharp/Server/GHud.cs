using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// G4 (Docs/T6HudPort.md): the server game's HUD data path -- hud elems (g_hudelem), objectives, game messages, client
// HUD builtins. This file is the lane's shared base: the g_hudelems global in retail layout and the registration
// entry the server game calls once from RegisterServerBuiltins (a G2 hook, Docs/T6HudPort.md "G2 hooks").
//
// g_hudelems (t6mp 021c5140, 0x250e0 bytes = 1116 x game_hudelem_s 0x88): identical to the server's layout (GL.hudelem_s /
// GL.game_hudelem_s); t6mp's HudElem_Alloc 0061a970 scans `elem.type` (+0x70) for a free (0) slot.
// ============================================================================

internal sealed partial class T6ServerGame
{
    public const uint HudElemsAddress = 0x021c5140;
    public const int HUDELEM_SIZE = GL.game_hudelem_s.Size;            // 0x88
    public const int HUDELEMS_BYTES = 0x250e0;                         // HudElem_Alloc's bound (0061a984)
    public const int MAX_HUDELEMS = HUDELEMS_BYTES / HUDELEM_SIZE;     // 1116

    bool hudMemoryMapped_;

    /// <summary>Maps the g_hudelems global (zero-filled, as the .bss) into the game's address space on first use.</summary>
    void EnsureHudMemory()
    {
        if (hudMemoryMapped_)
            return;
        mem.MapGlobal(HudElemsAddress, HUDELEMS_BYTES, "g_hudelems");
        hudMemoryMapped_ = true;
    }

    /// <summary>The address of g_hudelems[index].</summary>
    public uint HudElem(int index)
    {
        EnsureHudMemory();
        return HudElemsAddress + (uint)index * HUDELEM_SIZE;
    }

    /// <summary>A hud elem member by its game_hudelem_s offset (GL.game_hudelem_s.elem + GL.hudelem_s.*).</summary>
    public ref T HudMember<T>(uint hudelem, int offset) where T : unmanaged => ref mem.R<T>(hudelem + (uint)offset);

    /// <summary>The hud elem a method was called on (the "classnum == 1" test every HECmd_* starts with): any other
    /// reference is the script error "not a hud element" (error_index -1, Scr_ObjectError; t6mp 006303e0).</summary>
    uint HudElemOfEntref(scr_entref_t entref)
    {
        if (entref.classnum == 1)
            return HudElem(entref.entnum);
        GscVm.Scr_ObjectError(inst, "not a hud element");
        return 0;
    }

    /// <summary>The server's bg_clientfields system (level_bgs): the round-trip tests read received words through it.</summary>
    internal T6.Content.LuiCod.BgClientFields ClientFieldSystem => ClientFields;

    /// <summary>The lane's registration entry (called once per process from RegisterServerBuiltins).</summary>
    void RegisterHud()
    {
        RegisterHudElems();
        RegisterObjectives();
        RegisterHudMessages();
        RegisterMatchState();
        RegisterStats();
        RegisterLoadout();
        RegisterSession();
        RegisterRecording();
        RegisterClientFields();
    }
}

/// <summary>The gclient_t members the HUD lane reads or writes, by name, at their t6mp offsets (one place: no literal
/// offsets in the lane's files). The first two derive from the generated layout (GC.sess_cs is the t6mp-shifted
/// clientState_s of sess.cs); the pins below make a layout regeneration that moves them a loud error.</summary>
internal static class GCH
{
    /// <summary>sess.cs.team (clientState_s.team): t6mp client + 0x54f4 (the t6mp client_fields table).</summary>
    public const int ClientStateTeam = GC.sess_cs + GL.clientState_s.team;

    /// <summary>sess.cs.clientUIVisibilityFlags: t6mp client + 0x5604 (setclientuivisibilityflag 00827840).</summary>
    public const int ClientUIVisibilityFlags = GC.sess_cs + GL.clientState_s.clientUIVisibilityFlags;

    /// <summary>The spectated client's number (client + 0x5680; the spectator loops of 00827xxx / 0059c2c0).</summary>
    public const int SpectatorClient = 0x5680;

    /// <summary>The player's rank and prestige as setrank 00829850 stores them (client + 0x5558 / 0x555c).</summary>
    public const int Rank = 0x5558, Prestige = 0x555c;

    /// <summary>The 64-bit league team id (client + 0x5578; getleagueteamid 0082a0e0).</summary>
    public const int LeagueTeamId = 0x5578;

    static GCH()
    {
        if (ClientStateTeam != 0x54f4 || ClientUIVisibilityFlags != 0x5604)
            throw new InvalidOperationException("gclient_t t6mp HUD offsets no longer match the t6mp instructions");
    }
}
