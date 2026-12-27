using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The S8-MP seam entries the MP UIExpression bodies call (lui_cod_mp.h:48-67), ported from the reference's client
// implementation (lui_cod_mp_seam_client.cpp:59-205). Party state is the engine's g_lobbyData (012a7000) /
// g_partyData (012b2308) at their retail addresses in the VM's memory (LuiCodParty, Party.Globals.cs): the bodies read
// the PartyData fields the disassembly reads (party 0 = g_lobbyData, 1 = g_partyData).
// ============================================================================

internal static partial class LuiCodSeam
{
    /// <summary>LUI_CoD_MPPartyField (lui_cod_mp.h:24-32).</summary>
    public const int LUI_MP_PARTYFIELD_IN_PARTY = 1;
    public const int LUI_MP_PARTYFIELD_ARE_WE_HOST = 2;

    /// <summary>t6mp 0064a740: Com_SessionMode_IsMode: bit `mode` of sSessionModeState (02562ac4).</summary>
    public static bool LUI_CoD_MPSeam_SessionModeIsMode(int mode) => (E.sessionModeState & (1 << (mode & 0x1f))) != 0;

    /// <summary>t6mp 00598260: Com_LocalClient_IsBeingUsed.</summary>
    public static bool LUI_CoD_MPSeam_LocalClientIsBeingUsed(int localClientNum) => Com_LocalClient_IsBeingUsed(localClientNum);

    /// <summary>t6mp 008b3660: CopyTempString.</summary>
    public static LuiCStr LUI_CoD_MPSeam_CopyTempString(LuiCStr s) => CopyTempString(s);

    /// <summary>
    /// t6mp 0064eec0 (Live_IsSignedInToLive_desc): 004aef10 (the SteamUser is logged on) and then the Live user
    /// record's signInState == 2 (lui_cod_mp_seam_client.cpp:100-117).
    /// </summary>
    public static bool LUI_CoD_MPSeam_LiveIsSignedInToLive_desc(int controllerIndex)
    {
        if (LUI_CoD_T1Seam_SteamUserLoggedOn() == 0)
            return false;
        return LUI_CoD_T1Seam_LiveSigninState(controllerIndex) == 2;
    }

    /// <summary>t6mp 0068f030: the Live user record's tier (+0x1068; written only by the Demonware sign-in).</summary>
    public static int LUI_CoD_MPSeam_LiveUserTier_desc(int controllerIndex) =>
        controllerIndex == 0 ? E.liveTier
            : throw new HksTrapException(0x0068f030, $"s_winUserData[{controllerIndex}]: PC has one Live user record");

    static uint PartyAddress(int party) => party == 0 ? LuiCodParty.g_lobbyData : LuiCodParty.g_partyData;

    /// <summary>The PartyData fields t6mp's bindings read directly (`mov eax, [012b058c]` ...): inParty (+0x958c) and
    /// areWeHost (+0x9584) of g_lobbyData (0) / g_partyData (1).</summary>
    public static int LUI_CoD_MPSeam_PartyField_desc(int party, int field) => field switch
    {
        LUI_MP_PARTYFIELD_IN_PARTY => HksVm.Current.Memory.I32(PartyAddress(party) + 0x958c),
        LUI_MP_PARTYFIELD_ARE_WE_HOST => HksVm.Current.Memory.I32(PartyAddress(party) + 0x9584),
        _ => throw new HksTrapException(0x012a7000, $"party field {field} is not modelled by the LUI port"),
    };

    /// <summary>t6mp 0056b180: Party_CountMembersEvenIfInactive (LuiCodParty).</summary>
    public static int LUI_CoD_MPSeam_PartyCountMembersEvenIfInactive(int party) =>
        LuiCodParty.Party_CountMembersEvenIfInactive(PartyAddress(party));

    /// <summary>partyMembers[currentHost.hostNum (+0x94a0)].player (+0x38) (008b45bc: imul 0x148, [+0x12b2548]).</summary>
    public static ulong LUI_CoD_MPSeam_PartyHostMemberXuid_desc(int party)
    {
        var m = HksVm.Current.Memory;
        uint member = LuiCodParty.Member(PartyAddress(party), m.I32(PartyAddress(party) + 0x94a0));
        return m.U32(member + 0x38) | (ulong)m.U32(member + 0x3c) << 32;
    }

    /// <summary>t6mp 00673f60: Party_FindMemberByXUID (LuiCodParty).</summary>
    public static int LUI_CoD_MPSeam_PartyFindMemberByXUID(int party, ulong xuid) =>
        LuiCodParty.Party_FindMemberByXUID(PartyAddress(party), xuid);
}
