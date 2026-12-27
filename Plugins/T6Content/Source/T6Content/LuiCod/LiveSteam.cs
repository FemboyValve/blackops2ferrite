using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The Steam client as t6mp's Live code reads it (live_steam / live_win of t6mp), and the identity statements of the
// local sign-in that take the Live user's xuid and gamertag from it. Transcribed from the decrypted t6mp image.
//
// Retail PC always runs with Steam: LiveSteam_Init (005cd100, from 0052f790) calls SteamAPI_Init (IAT 00b70644) and,
// on failure, shows WIN_ERROR / WIN_NO_STEAM (005cd114..005cd139) and quits (Sys_Quit 006f0c80). So the local Live
// user's xuid is the Steam ID and its gamertag the Steam persona name. The port reads the Steam client through
// IT6SteamUser; the Ferrite client (Ferrite/T6PlatformSteamUser.cs) answers it from the engine's generic platform
// identity (Ferrite.Managed.Online: the local default is the OS user, signed in with a local profile, which maps to
// Steam's offline mode: a valid Steam ID and persona, not logged on). Without any user (NoSteamUser: headless tests)
// the xuid is 0 and the gamertag "0", as the retail code would compute with a Steam ID of 0.
// ============================================================================

/// <summary>The Steam client the Live code reads (SteamUser / SteamFriends / SteamApps).</summary>
internal interface IT6SteamUser
{
    /// <summary>004aef10: SteamUser() exists, its Steam ID is valid (00531ac0) and BLoggedOn() (vtable +4).</summary>
    bool LoggedOn { get; }
    /// <summary>0044a8f0: SteamUser()->GetSteamID() (vtable +8) when it is valid (00531ac0), else 0 (00447c30 is
    /// "valid"). 004fea00 reads GetSteamID without the validity test; the port has no invalid non-zero IDs.</summary>
    ulong SteamId { get; }
    /// <summary>0304f5f0: Live_Init's Steam-ID base (0067f390: 0044a8f0 at Live_Init).</summary>
    ulong SteamIdBase { get; }
    /// <summary>SteamFriends()->GetPersonaName() (vtable +0; UTF-8), or null when SteamFriends() is NULL.</summary>
    byte[]? PersonaName { get; }
    /// <summary>00574790: SteamApps()->BIsSubscribedApp(appId) (ISteamApps005, vtable +0x18): the account owns the app.</summary>
    bool IsSubscribedApp(uint appId);
    /// <summary>005e3e90: SteamApps()->BIsDlcInstalled(appId) (ISteamApps005, vtable +0x1c): the DLC is owned and installed.</summary>
    bool IsDlcInstalled(uint appId);
    /// <summary>NOT RETAIL: what LoggedOn / SteamId were derived from (platform, sign-in state), for the log when a sign-in is refused.</summary>
    string Describe() => "";
}

/// <summary>No Steam client at all: no user, ID 0, no persona, no DLC (the headless tests' host).</summary>
internal sealed class NoSteamUser : IT6SteamUser
{
    public bool LoggedOn => false;
    public ulong SteamId => 0;
    public ulong SteamIdBase => 0;
    public byte[]? PersonaName => null;
    public bool IsSubscribedApp(uint appId) => false;
    public bool IsDlcInstalled(uint appId) => false;
}

internal sealed partial class LuiCodEngine
{
    /// <summary>The host's Steam client (none by default; the Ferrite client installs the platform user's).</summary>
    public IT6SteamUser SteamUser = new NoSteamUser();

    /// <summary>t6mp 02f62578 (0x80 bytes): 004fea00's persona-name buffer.</summary>
    public readonly byte[] steamPersonaName_desc = new byte[0x80];
}

internal static partial class LuiCodParty
{
    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00924610's identity statements (the local sign-in, 005e07c0 for a controller in sign-in state 0): xuid =
    // 0044a8f0 (the Steam ID) when 00447c30 (a valid Steam ID), else Live_Init's Steam-ID base (0304f5f0) shifted left
    // by the controller (psllq); the Live user record's xuid (03051ca8), its hex string (+0x1050, _ui64toa 16), tier
    // (+0x1068) = 0; a zeroed 16-byte local filled by 004fea00(local, 0x10, 0); with a logged-on Steam user (004aef10)
    // in sign-in state 2 and an empty gamertag, I_strncpyz(gamertag, local, 0x20) (overwritten below);
    // xblive_loggedin = 1; 00520700 (the controller's Demonware clan / stats caches cleared: not modelled, no reader on
    // the client path); I_strncpyz(gamertag (03051c82), local, 0x10); player_name = the gamertag (0047f0a0); 00436330
    // (the controller's "online/mp" content permissions, Demonware: not modelled).
    // ---------------------------------------------------------------------------------------------------------------
    public static void Live_SignInLocally_Identity_desc(int controller)
    {
        if (controller != 0)
            throw new HksTrapException(0x00924610, $"s_winUserData[{controller}]: PC has one Live user record");
        var steam = E.SteamUser;
        if (steam.SteamId == 0 && steam.PersonaName == null)
            LuiCodSeam.Print("T6 Live: no Steam user and no platform user (retail LiveSteam_Init 005cd100 quits with " +
                             "WIN_NO_STEAM): the local Live user's xuid is 0 and its gamertag \"0\"\n");
        ulong xuid = steam.SteamId != 0 ? steam.SteamId : steam.SteamIdBase << controller;
        E.liveXuid = xuid;
        E.liveTier = 0;
        byte[] local = new byte[0x10];
        Live_GetSteamUserName_desc(local, 0x10, false);
        if (steam.LoggedOn && E.liveSignInState == 2 && E.liveGamertag[0] == 0)
            LuiCodSeam.I_strncpyz(E.liveGamertag, LuiCStr.At(local), 0x20);
        SetBool("xblive_loggedin"u8, true);
        LuiCodSeam.I_strncpyz(E.liveGamertag, LuiCStr.At(local), 0x10);
        int n = Array.IndexOf(E.liveGamertag, (byte)0);
        SetString("player_name"u8, E.liveGamertag.AsSpan(0, n < 0 ? E.liveGamertag.Length : n));
    }

    /// <summary>004fea00(buf, size, 0) as Live_UserGetName (004fcb00) calls it, into a fresh buffer of <paramref
    /// name="size"/> bytes; the name without its terminator.</summary>
    static ReadOnlySpan<byte> Live_SteamUserName_desc(int size = 0x10)
    {
        byte[] buf = new byte[size];
        Live_GetSteamUserName_desc(buf, size, false);
        int n = Array.IndexOf(buf, (byte)0);
        return buf.AsSpan(0, n < 0 ? size : n);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004fea00: Live_GetSteamUserName_desc(buf, size, replaceMultibyte): id = SteamUser()->GetSteamID() (vtable
    // +8, SteamUser() not tested); with SteamFriends() (IAT 00b70664): I_strncpyz(02f62578, GetPersonaName(), 0x80)
    // (0049b6a0), 006e2f20(02f62578, replaceMultibyte) (the printable-text filter, in place), 009202a0(buf, size)
    // (the UTF-8-aware copy from 02f62578); without it I_strncpyz(buf, va("%llx", id) (00be05c4), size). Returns buf.
    // ---------------------------------------------------------------------------------------------------------------
    static void Live_GetSteamUserName_desc(byte[] buf, int size, bool replaceMultibyte)
    {
        var steam = E.SteamUser;
        ulong id = steam.SteamId;
        if (steam.PersonaName is { } persona)
        {
            byte[] personaBuffer = E.steamPersonaName_desc;
            LuiCodSeam.I_strncpyz(personaBuffer, LuiCStr.Copy(persona), 0x80);
            Com_FilterPrintableText_desc(personaBuffer, replaceMultibyte);
            Utf8_Strncpyz_desc(buf, size, personaBuffer);
            return;
        }
        LuiCodSeam.I_strncpyz(buf, LuiCodSeam.va("%llx"u8, (long)id), size);
    }

    /// <summary>The byte count of the UTF-8 sequence a lead byte starts (the branch-free sum 006e2f20 / 009202a0
    /// compute): 1 for ASCII, 2..6 for the lead-byte forms 110x.., 1110.., 11110.., 111110.., 1111110x; 0 for a
    /// continuation byte (10......) or 0xfe / 0xff.</summary>
    static int Utf8SequenceLength_desc(byte c) =>
        ((c & 0x80) == 0 ? 1 : 0) + ((c & 0xe0) == 0xc0 ? 2 : 0) + ((c & 0xf0) == 0xe0 ? 3 : 0) +
        ((c & 0xf8) == 0xf0 ? 4 : 0) + ((c & 0xfc) == 0xf8 ? 5 : 0) + ((c & 0xfe) == 0xfc ? 6 : 0);

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006e2f20: the printable-text filter (text, replaceMultibyte), in place: end = text + strlen(text); the
    // read cursor walks while below end and not at a NUL. A byte with sequence length 0 (a stray continuation byte,
    // 0xfe, 0xff) ends the walk. A multi-byte lead of length n: with replaceMultibyte one '.' is written, else only
    // the lead byte is written and the write cursor advances by n (the rest of the sequence stays as the buffer
    // holds it); the read cursor advances by n. An ASCII byte: a colour / binding escape (00553ed0) is skipped whole;
    // else a byte in 0x20..0x7f is kept, anything else dropped. The text is terminated at the write cursor; returns its
    // length.
    // ---------------------------------------------------------------------------------------------------------------
    static int Com_FilterPrintableText_desc(byte[] text, bool replaceMultibyte)
    {
        int end = Array.IndexOf(text, (byte)0);
        if (end < 0)
            throw new HksTrapException(0x006e2f20, "the printable-text filter: an unterminated text");
        int src = 0, dst = 0;
        while (src < end)
        {
            byte c = text[src];
            if (c == 0)
                break;
            int n = Utf8SequenceLength_desc(c);
            if (n == 0)
                break;
            if (n == 1)
            {
                int skip = Com_SkipEscape_desc(text, src);
                if (skip != 0)
                {
                    src += skip;
                    continue;
                }
                if ((uint)(c - 0x20) <= 0x5f)
                    text[dst++] = c;
                ++src;
                continue;
            }
            if (replaceMultibyte)
            {
                text[dst++] = (byte)'.';
                src += n;
                continue;
            }
            text[dst] = c;
            dst += n;
            src += n;
        }
        text[dst] = 0;
        return dst;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00553ed0: the length of an escape at p: '^' followed by a non-NUL -> 2; "[{" -> 2; otherwise a '^' or '['
    // followed by an escape (recursively) -> that length + 1; else 0.
    // ---------------------------------------------------------------------------------------------------------------
    static int Com_SkipEscape_desc(byte[] text, int p)
    {
        byte c = text[p];
        if (c == (byte)'^' && text[p + 1] != 0)
            return 2;
        if (c == (byte)'[' && text[p + 1] == (byte)'{')
            return 2;
        if (c == (byte)'^' || c == (byte)'[')
        {
            int r = Com_SkipEscape_desc(text, p + 1);
            return r == 0 ? 0 : r + 1;
        }
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 009202a0 (source in ECX): the UTF-8-aware strncpyz(dest, size): count = size; per sequence of length n: a
    // length 0 / 1 byte is copied (count - 1), and a NUL ends the copy; a longer sequence that does not leave room for
    // the terminator (count <= n) terminates dest there and ends the copy, else its n bytes are copied (count - n).
    // dest[size - 1] = 0 always. (A size of 0 writes dest[-1] in retail: a loud trap here.)
    // ---------------------------------------------------------------------------------------------------------------
    static void Utf8_Strncpyz_desc(byte[] dest, int size, byte[] src)
    {
        if (size <= 0)
            throw new HksTrapException(0x009202a0, "the UTF-8 strncpyz with size 0 writes dest[-1]");
        int count = size, i = 0, o = 0;
        while (count != 0)
        {
            byte c = src[i];
            int n = Utf8SequenceLength_desc(c);
            if (n <= 1)
            {
                dest[o++] = src[i++];
                --count;
                if (c == 0)
                    break;
                continue;
            }
            if (count <= n)
            {
                dest[o] = 0;
                break;
            }
            count -= n;
            for (; n > 0; --n)
                dest[o++] = src[i++];
        }
        dest[size - 1] = 0;
    }
}
