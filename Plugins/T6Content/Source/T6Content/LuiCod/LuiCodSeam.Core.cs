using System.Runtime.CompilerServices;
using System.Text;
using T6.Content.Hks;
using T6.Content.Ui;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The LUI_CoD engine seam, core: the C-string pointer model the binding bodies share, the client engine state the
// seams read (the t6mp globals the reference's client seam reaches: clientGameStates, primaryLocalClient,
// cls.vidConfig, clientUIActives[0], the Live user record, the session-mode word, the controller input block of
// LUI_CoD.obj), the MSVC CRT pieces retail calls (atoi, I_stricmp, _vsnprintf through the VM's printf) and the
// com_clients controller mapping.
//
// Reference: E:\GitHub\BlackOps2 (the reconstruction), Game/Client/Executable/modules/lui_cod_pc/
// lui_cod_{t0,t1,mp,}_seam_client.cpp (the engine calls the bindings make) and the engine bodies they name
// (Engine/Modules/com_clients.obj_2cf159c5, q_shared.obj_f64e9c78, com_expressions_eval.obj_5d0902fa,
// Game/Client/Modules/ui_main.obj_b6a3bb25). Addresses are t6mp.exe unless marked "server" (CoDMPServer_s_PC.exe).
//
// The engine behind the seam is not a Ferrite engine (the contract's "engine seam" rule): the state below is plain
// data a host fills (display size, input source, ...), and the services a host provides (command buffer, sound,
// cursor, key bindings) are the delegates of LuiCodEngine. Every default is the retail boot value, and each says
// where that value comes from.
// ============================================================================

/// <summary>
/// A <c>const char *</c> the LUI_CoD bindings pass around: NULL, a NUL-terminated byte string in a managed buffer (an
/// engine .rdata literal, an engine buffer such as GetTempString's rotating 256-byte strings, or a zone string copied
/// out of the XAsset address space), or a C string in the current VM's memory (what lua_tolstring returns). The
/// pointer keeps retail's aliasing: two pointers into the same engine buffer see each other's writes.
/// </summary>
internal readonly struct LuiCStr
{
    readonly byte[]? buffer_;
    readonly int offset_;
    readonly uint vm_;

    LuiCStr(byte[]? buffer, int offset, uint vm)
    {
        buffer_ = buffer;
        offset_ = offset;
        vm_ = vm;
    }

    public static readonly LuiCStr Null = default;

    /// <summary>A pointer to <paramref name="offset"/> in a NUL-terminated engine buffer.</summary>
    public static LuiCStr At(byte[] buffer, int offset = 0) => new(buffer, offset, 0);

    /// <summary>A C string in the current VM's memory (0 = NULL).</summary>
    public static LuiCStr Vm(uint address) => address == 0 ? Null : new(null, 0, address);

    /// <summary>A new engine buffer holding <paramref name="bytes"/> and a terminating NUL (an .rdata literal or a
    /// zone string: text the port only reads).</summary>
    public static LuiCStr Copy(ReadOnlySpan<byte> bytes)
    {
        var b = new byte[bytes.Length + 1];
        bytes.CopyTo(b);
        return new(b, 0, 0);
    }

    /// <summary>NULL for a null array, else <see cref="Copy"/>.</summary>
    public static LuiCStr CopyOrNull(byte[]? bytes) => bytes is null ? Null : Copy(bytes);

    public bool IsNull => buffer_ is null && vm_ == 0;

    public bool IsVm => vm_ != 0;

    /// <summary>The VM address of a VM string (0 for an engine buffer or NULL).</summary>
    public uint VmAddress => vm_;

    /// <summary>*(p + i).</summary>
    public byte this[int i]
    {
        get
        {
            if (vm_ != 0)
                return M.U8(vm_ + (uint)i);
            if (buffer_ is null)
                throw new NullReferenceException("dereference of a NULL const char *");
            int at = offset_ + i;
            return at < buffer_.Length ? buffer_[at] : throw new IndexOutOfRangeException("read past an engine string buffer");
        }
    }

    /// <summary>p + n.</summary>
    public LuiCStr Add(int n) =>
        vm_ != 0 ? new(null, 0, vm_ + (uint)n) :
        buffer_ is null ? throw new NullReferenceException("arithmetic on a NULL const char *") : new(buffer_, offset_ + n, 0);

    /// <summary>The bytes up to (not including) the NUL; a NULL pointer is dereferenced as retail would (trap).</summary>
    public ReadOnlySpan<byte> Bytes
    {
        get
        {
            if (vm_ != 0)
                return M.CString(vm_);
            if (buffer_ is null)
                throw new NullReferenceException("strlen of a NULL const char *");
            var tail = buffer_.AsSpan(offset_);
            int n = tail.IndexOf((byte)0);
            return n < 0 ? throw new IndexOutOfRangeException("unterminated engine string") : tail[..n];
        }
    }

    /// <summary>strlen(p).</summary>
    public int Length => Bytes.Length;

    /// <summary>The string as the port's printf argument (%s).</summary>
    public HksPrintfArg Arg => vm_ != 0 ? HksPrintfArg.CStr(vm_) : buffer_ is null ? HksPrintfArg.CStr(0) : HksPrintfArg.Str(Bytes);

    /// <summary>Latin-1 view (diagnostics and the T6UiAssets string keys, which are Latin-1 views of the bytes).</summary>
    public string Text => IsNull ? "(null)" : Encoding.Latin1.GetString(Bytes);

    public override string ToString() => Text;
}

/// <summary>clientGameState_t (t6mp clientGameStates 02560870, 0x18 bytes per client; one on PC).</summary>
internal sealed class LuiCodClientGameState
{
    public int controllerIndex;      // +0x00
    public int uiContextIndex;       // +0x04
    public int flags;                // +0x08 (bit 0: Com_LocalClient_IsBeingUsed)
    public int localClientNum;       // +0x0c
    public int networkID;            // +0x10
    public int lastInput;            // +0x14 LastInput_t (0 = LAST_INPUT_GAMEPAD)
}

/// <summary>
/// The client engine state the LUI_CoD seams read and write (the t6mp globals of the reference's client seam files).
/// One instance per LUI VM, reached ambiently like <see cref="HksVm.Current"/> (retail has one LUI VM per process and
/// these are its process globals). Every field default is the retail value at the first frontend frame, with its
/// evidence.
/// </summary>
internal sealed partial class LuiCodEngine
{
    /// <summary>va's per-thread buffers (Sys_GetValue(1): four 0x400-byte buffers, the index at +0x1000).</summary>
    public readonly byte[][] vaBuffers = [new byte[0x400], new byte[0x400], new byte[0x400], new byte[0x400]];
    public int vaIndex;

    // ---- com_clients ------------------------------------------------------------------------------------------------

    /// <summary>
    /// clientGameStates[] (PC: one). Defaults are Com_InitClientGameStates (server 00663480, com_clients.obj:71-107):
    /// controller 0, UI_CONTEXT_FRONTEND (0), flags 0, LOCAL_CLIENT_0, NS_CLIENT1 (0), LAST_INPUT_GAMEPAD (0; the
    /// record is .bss zero at boot until IN_UpdateControllerInputSource 00404710 sees keyboard / mouse input,
    /// lui_cod_functions_t1.cpp:606-614).
    /// </summary>
    public readonly LuiCodClientGameState[] clientGameStates = [new() { controllerIndex = 0, uiContextIndex = 0, flags = 0, localClientNum = 0, networkID = 0, lastInput = 0 }];

    /// <summary>primaryLocalClient (t6mp 00d52b40): LOCAL_CLIENT_0.</summary>
    public int primaryLocalClient;

    // ---- cls.vidConfig --------------------------------------------------------------------------------------------

    /// <summary>cls.vidConfig.displayWidth / displayHeight (t6mp 011d0744 / 011d0748): the host's window.</summary>
    public uint displayWidth = 1280, displayHeight = 720;

    /// <summary>cls.vidConfig.aspectRatioWindow (t6mp 011d0764): the host's window aspect.</summary>
    public float aspectRatioWindow = 1280.0f / 720.0f;

    /// <summary>cls.forceFullscreen (t6mp 011d0ad0).</summary>
    public int forceFullscreen;

    // ---- clientUIActives[0] (t6mp 011c7838, one 0x458-byte entry on PC) -------------------------------------------

    /// <summary>clientUIActives[0].flags: bit 0 = the local client is UI-active (CL_LocalClient0_UIActive_desc
    /// 004c9850). Set once the frontend's client is active (the reference's headless double returns 1).</summary>
    public int clientUIActiveFlags = 1;

    /// <summary>clientUIActives[0].migrationState (t6mp 011c7850): CMSTATE_INACTIVE=0.
    /// The offline listen connection never enters host migration.</summary>
    public int clientMigrationState;

    /// <summary>clientUIActives[0].keyCatchers (t6mp 011c7844): 0 at boot.</summary>
    public uint keyCatchers;

    // ---- Live -------------------------------------------------------------------------------------------------------

    /// <summary>
    /// s_winUserData[0] (t6mp 03050c60, 0x1070 bytes): connectionState +0, signInState +8, tier +0x1068. Offline:
    /// Live_Base_Init (0052f780) sets connectionState 1 and signInState 0; t6mp 006d8e50 signs controller 0 in locally
    /// at Com_Init (005e07c0, state 1). Only the Steam / Demonware sign-in (out of scope) raises the state to 2 and
    /// writes the tier (lui_cod_t0_seam_client.cpp:333-356, lui_cod_mp_seam_client.cpp:119-128).
    /// </summary>
    public int liveConnectionState = 1, liveSignInState = 1, liveTier;

    /// <summary>SteamUser() logged on with a valid SteamID (004aef10). Offline: false.</summary>
    public bool steamUserLoggedOn;

    /// <summary>Demonware lobby connected and LiveStorage_DoWeHaveAllStats (00672f20 &amp;&amp; 004b9f10); only
    /// consulted after the sign-in-state test, which fails offline.</summary>
    public bool demonwareLobbyConnected, liveStorageHaveAllStats;

    // ---- com_sessionmode / com_gamemode ---------------------------------------------------------------------------

    /// <summary>sSessionModeState (t6mp 02562ac4): bit 0 offline, 1 system link, 2 online, 3 private. 0 at the
    /// frontend before a session is chosen (Com_SessionMode_ResetModes 004b1930 clears bits 2, 3, 1, 0).</summary>
    public T6ModeProfile ModeProfile { get; init; } = T6ModeProfile.Multiplayer;
    public int sessionModeState;

    // ---- renderer / cgame -----------------------------------------------------------------------------------------

    /// <summary>r_dualPlayEnable (t6mp 03455b70; R_RegisterDvars 00719d40: Dvar_RegisterBool default 0).</summary>
    public bool dualPlayEnable;

    /// <summary>cgsArray's scene viewport {x, y, w, h} (+0x14..+0x20), null while cgsArray is NULL (the frontend has
    /// no cgame).</summary>
    public float[]? sceneViewport;

    /// <summary>The split-screen viewport table rows (t6mp 00d485b4, 5 floats per row); row 1 is the full-screen
    /// single-client viewport {0, 0, 1, 1, 1} (lui_cod_t1_seam_standalone.cpp:137-144).</summary>
    public float[][] viewportTable = [[0, 0, 1, 1, 1], [0, 0, 1, 1, 1]];

    // ---- com_gametypesettings (client) ----------------------------------------------------------------------------

    /// <summary>g_gametypeSettingsEditingPresetClass_desc (t6mp 00d52c10): .data 10, rewritten to 10 by
    /// Com_GametypeSettings_Init (0052c63f); 10 = "no preset class being edited" (lui_cod_functions_t0.cpp:92-107).</summary>
    public int gametypeSettingsEditingPresetClass = 10;

    // ---- client services the host provides --------------------------------------------------------------------------

    /// <summary>The live asset database's UI view (string tables, localized strings).</summary>
    public T6UiAssets? Assets;

    /// <summary>Observer of Cbuf_AddText(localClientNum, text) (005bdf70), called before the text is queued in
    /// <see cref="Cmd"/> (the command system executes it at the next Cbuf_Execute).</summary>
    public Action<int, byte[]>? CbufAddText;

    /// <summary>Observer of Cbuf_ExecuteBuffer(localClientNum, controller, text) (004e78c0 -> 00888f70(lcn, ctrl,
    /// NULL, text)), called before <see cref="Cmd"/> executes it; null text is passed as null.</summary>
    public Action<int, int, byte[]?>? CbufExecuteBuffer;

    /// <summary>UI_PlaySound(localClientNum, alias) (004b5800; NULL alias as null).</summary>
    public Action<int, byte[]?>? UIPlaySound;

    /// <summary>SND_SetFrontendMusic(name) (00461d80).</summary>
    public Action<byte[]>? SndSetFrontendMusic;

    /// <summary>The Engine.SetMouseCursor state: the cursor type (t6mp 02986340, read by Win_MainWndProc's
    /// WM_SETCURSOR arm), sharedUiInfo.assets.cursor (0295936c; the Material's VM address as the binding holds it)
    /// and the WM_SETCURSOR post.</summary>
    public int mouseCursorType;
    public uint cursorMaterial;
    public Action? PostSetCursor;

    /// <summary>CL_ClearKeys(localClientNum) (005788f0: playersKb[lcn] zeroed, gAttackEdgeDetected[lcn] = 0).</summary>
    public Action<int>? ClearKeys;

    /// <summary>CG_SetView with an explicit viewport (t6mp 00611210), UNRESOLVED in the reference (its client seam
    /// fails with the address); null keeps it a loud trap.</summary>
    public Action<int, int, int, float[]?>? CgSetView;

    /// <summary>The key-binding state (the engine's playerKeys / command table), null = no key bound.</summary>
    public ILuiCodKeyBindings? KeyBindings = new LuiCodKeyBindingState();

    /// <summary>The LUI error / engine print sink (retail's Com_PrintMessage / Com_PrintWarning); null discards.</summary>
    public Action<string>? Print;

    // ---- ambient instance -----------------------------------------------------------------------------------------

    static LuiCodEngine? current_;

    /// <summary>The engine state of the process's LUI VM (retail: one per process; set by the host like
    /// Lui.Engine / Lui.Assets, or scoped with <see cref="Enter"/>).</summary>
    public static LuiCodEngine Current =>
        current_ ?? throw new InvalidOperationException("no LUI_CoD engine state is current (LuiCodEngine.Enter)");

    public static LuiCodEngine? CurrentOrNull => current_;

    /// <summary>Makes this state current until the scope is disposed.</summary>
    public Scope Enter()
    {
        var previous = current_;
        current_ = this;
        return new Scope(previous);
    }

    public readonly struct Scope(LuiCodEngine? previous) : IDisposable
    {
        public void Dispose() => current_ = previous;
    }
}

/// <summary>
/// The engine key-binding services UI_GetKeyBindingLocalizedString reaches (cl_keys: Key_GetBindingForCmd 006e8110,
/// Key_GetCommandAssignmentInternal server 004d9c10, Key_KeynumToStringBuf server 004eb240 with translate 1). The key
/// system is not part of this plugin; the host that owns input implements it.
/// </summary>
internal interface ILuiCodKeyBindings
{
    /// <summary>Key_GetBindingForCmd(command): the command's binding index (0 = none).</summary>
    int GetBindingForCmd(ReadOnlySpan<byte> command);

    /// <summary>Key_GetCommandAssignmentInternal(lcn, binding, twoKeys, bindIndex, gamePadOnly): 0, 1 or 2 keys.</summary>
    int GetCommandAssignment(int localClientNum, int binding, Span<int> twoKeys, int bindIndex, bool gamePadOnly);

    /// <summary>Key_KeynumToStringBuf(keynum, buf, 128) with translate 1: the key's name bytes (at most 127).</summary>
    byte[] KeynumToString(int keynum);
}

internal static partial class LuiCodSeam
{
    static LuiCodEngine E => LuiCodEngine.Current;

    // =============================================================================================================
    // MSVC CRT / q_shared
    // =============================================================================================================

    /// <summary>
    /// atoi (t6mp 00a7300a; LIBCMT atox.obj): atoi = atol = strtol(s, NULL, 10), read from the shipped server image
    /// (CoDMPServer_s_PC.exe _atoi 0096c6f1 jmp _atol 0096c6db, which calls _strtol 0096db7c with base 10). Leading
    /// white space (isspace, "C" locale: ' ', 0x09..0x0d), an optional sign, decimal digits; an out-of-range value
    /// saturates to LONG_MAX / LONG_MIN. A NULL string is dereferenced as retail would (trap).
    /// </summary>
    public static int atoi(LuiCStr s)
    {
        var b = s.Bytes;
        int i = 0;
        while (i < b.Length && (b[i] == ' ' || (b[i] >= 9 && b[i] <= 13)))
            ++i;
        bool negative = false;
        if (i < b.Length && (b[i] == '-' || b[i] == '+'))
            negative = b[i++] == '-';
        long total = 0;
        bool overflow = false;
        while (i < b.Length && b[i] >= '0' && b[i] <= '9')
        {
            total = total * 10 + (b[i++] - '0');
            if (total > 0x80000000L)
            {
                overflow = true;
                total = 0x80000000L;
            }
        }
        if (negative)
            return overflow || total == 0x80000000L ? int.MinValue : (int)-total;
        return overflow || total > int.MaxValue ? int.MaxValue : (int)total;
    }

    /// <summary>
    /// I_stricmp (q_shared.obj, server 00706bc0 = I_strnicmp(a, b, 0x7fffffff)): ASCII case folding ('A'..'Z'), the
    /// difference of the first unequal folded bytes as -1 / 1 (the server body returns (c1 &lt; c2) * 2 - 1).
    /// </summary>
    public static int I_stricmp(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        for (int i = 0; ; ++i)
        {
            int c1 = i < a.Length ? a[i] : 0;
            int c2 = i < b.Length ? b[i] : 0;
            if (c1 != c2)
            {
                if (c1 - 'A' < 26u)
                    c1 += 0x20;
                if (c2 - 'A' < 26u)
                    c2 += 0x20;
                if (c1 != c2)
                    return c1 < c2 ? -1 : 1;
            }
            if (c1 == 0)
                return 0;
        }
    }

    /// <summary>
    /// Com_sprintf (server 00706fe0, q_shared.obj:221-231): _vsnprintf(dest, size, fmt, ...) then dest[size - 1] = 0;
    /// returns _vsnprintf's result (-1 on truncation).
    /// </summary>
    public static int Com_sprintf(byte[] dest, int size, ReadOnlySpan<byte> fmt, params ReadOnlySpan<HksPrintfArg> args)
    {
        int n = hks_vsnprintf(dest.AsSpan(0, size), fmt, args);
        dest[size - 1] = 0;
        return n;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00539660: va(format, ...): the next of the thread's four 0x400-byte buffers (Sys_GetValue(1): index at
    // +0x1000, advanced mod 4 before the format), _vsnprintf(buffer, 0x400, ...), buffer[0x3ff] = 0; a negative or
    // >= 0x400 result prints "\x15Attempted to overrun string in call to va(): '%s'" through Com_Printf(1, ...)
    // (00c12124) and the truncated text is returned.
    // ---------------------------------------------------------------------------------------------------------------
    public static LuiCStr va(ReadOnlySpan<byte> format, params ReadOnlySpan<HksPrintfArg> args)
    {
        var e = E;
        int index = e.vaIndex;
        e.vaIndex = (index + 1) & 3;
        byte[] buffer = e.vaBuffers[index];
        int n = hks_vsnprintf(buffer.AsSpan(0, 0x400), format, args);
        buffer[0x3ff] = 0;
        if (n < 0 || n >= 0x400)
            Print($"\u0015Attempted to overrun string in call to va(): '{Latin1(LuiCStr.At(buffer).Bytes)}'");
        return LuiCStr.At(buffer);
    }

    /// <summary>
    /// I_strncpyz (server 00706b90, q_shared.obj:755-783): NULL src clears dest; else copy up to destsize bytes
    /// stopping after the NUL, then dest[destsize - 1] = 0.
    /// </summary>
    public static void I_strncpyz(byte[] dest, LuiCStr src, int destsize)
    {
        if (src.IsNull)
        {
            dest[0] = 0;
            return;
        }
        var s = src.Bytes;
        for (int i = 0; i < destsize; ++i)
        {
            byte c = i < s.Length ? s[i] : (byte)0;
            dest[i] = c;
            if (c == 0)
                break;
        }
        dest[destsize - 1] = 0;
    }

    /// <summary>strcmp on byte strings (the inlined compare loops retail uses for literal tests).</summary>
    public static bool StrEq(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b) => a.SequenceEqual(b);

    // =============================================================================================================
    // com_clients (server com_clients.obj_2cf159c5; t6mp bodies are the same functions)
    // =============================================================================================================

    /// <summary>
    /// t6mp 00576cc0: Com_ControllerIndexes_GetPrimary (server 00663970): clientGameStates[primaryLocalClient]'s
    /// controller when that record belongs to the primary client, else INVALID_CONTROLLER_PORT (-1).
    /// </summary>
    public static int Com_ControllerIndexes_GetPrimary()
    {
        var e = E;
        var state = e.clientGameStates[e.primaryLocalClient];
        return state.localClientNum != e.primaryLocalClient ? -1 : state.controllerIndex;
    }

    /// <summary>
    /// t6mp 0042efe0: Com_ControllerIndex_GetLocalClientNum (server 00663910): the local client whose record has the
    /// controller, else INVALID_LOCAL_CLIENT (-1).
    /// </summary>
    public static int Com_ControllerIndex_GetLocalClientNum(int controllerIndex)
    {
        foreach (var state in E.clientGameStates)
        {
            if (state.controllerIndex == controllerIndex)
                return state.localClientNum;
        }
        return -1;
    }

    /// <summary>
    /// t6mp 00534d70: Com_LocalClient_GetControllerIndex (server 00663850): the record's controller when its
    /// localClientNum matches, else INVALID_CONTROLLER_PORT (-1). Indexes the array without a range check, as retail.
    /// </summary>
    public static int Com_LocalClient_GetControllerIndex(int localClientNum)
    {
        var state = E.clientGameStates[localClientNum];
        return state.localClientNum != localClientNum ? -1 : state.controllerIndex;
    }

    /// <summary>t6mp 006b40f0: Com_LocalClients_GetPrimary: primaryLocalClient (00d52b40).</summary>
    public static int Com_LocalClients_GetPrimary() => E.primaryLocalClient;

    /// <summary>t6mp 0067bc30: Com_LocalClient_LastInput_Get: clientGameStates[lcn].lastInput (02560884).</summary>
    public static int Com_LocalClient_LastInput_Get(int localClientNum) => E.clientGameStates[localClientNum].lastInput;

    /// <summary>t6mp 00598260: Com_LocalClient_IsBeingUsed: -1 -> false, else clientGameStates[lcn].flags &amp; 1.</summary>
    public static bool Com_LocalClient_IsBeingUsed(int localClientNum) =>
        localClientNum != -1 && (E.clientGameStates[localClientNum].flags & 1) != 0;

    // ---- the S8-REG seam names the bindings call ---------------------------------------------------------------------

    public static int LUI_CoD_Seam_GetPrimaryControllerIndex() => Com_ControllerIndexes_GetPrimary();

    public static int LUI_CoD_Seam_ControllerIndexGetLocalClientNum(int controllerIndex) =>
        Com_ControllerIndex_GetLocalClientNum(controllerIndex);

    /// <summary>t6mp 005bdf70: Cbuf_AddText into the client's command buffer (LuiCodCmd); the host's
    /// <see cref="LuiCodEngine.CbufAddText"/> observes the text first.</summary>
    public static void LUI_CoD_Seam_CbufAddText(int localClientNum, LuiCStr text)
    {
        var e = E;
        e.CbufAddText?.Invoke(localClientNum, text.Bytes.ToArray());
        e.Cmd.Cbuf_AddText(localClientNum, text.Bytes);
    }

    // =============================================================================================================
    // Engine prints
    // =============================================================================================================

    internal static void Print(string text) => LuiCodEngine.CurrentOrNull?.Print?.Invoke(text);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static Exception NotTranscribed(uint t6mpAddress, string what) =>
        new HksTrapException(t6mpAddress, $"{what} is not transcribed yet");
}
