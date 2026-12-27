namespace T6.Content.Hks;

/// <summary>
/// HavokScript's longjmp (T6HksPortContract.md, "Errors"). hksD_throw (t6mp 0050b760) longjmps to the innermost
/// rawrunprotected (0051c520) with a status; the port throws this exception instead and catches it only where the
/// reference has its setjmp (pcall / cpcall / resume / the protected parser). The error value itself travels on the
/// VM stack exactly as in retail; the exception carries only the status.
/// Status codes as t6mp writes them (hks_types.h): <see cref="Hks.HKS_ERRRUN"/> -100 (luaL_error 004d2db0),
/// <see cref="Hks.HKS_ERRMEM"/> -200 (hksi_lua_load 00688860 on allocation failure), <see cref="Hks.HKS_ERRERR"/>
/// -300 (hksi_lua_pcall 006d70b0 when the handler fails), <see cref="Hks.HKS_ERRFILE"/> -5
/// (hksL_loadfile_FastFile 005822c0), <see cref="Hks.HKS_ERRSECURE"/> -4 (f_parser).
/// </summary>
internal sealed class HksThrow(int status) : Exception($"HavokScript error status {status}")
{
    public readonly int Status = status;
}

/// <summary>
/// A loud trap: a reference function that is a trap/stub, or a C function address with no registered body
/// (<see cref="HksNatives"/>). Never caught by the VM's protected calls: it is a port gap, not a Lua error.
/// </summary>
internal sealed class HksTrapException(uint t6mpAddress, string what)
    : Exception($"HKS trap: {what} (t6mp {t6mpAddress:x8})")
{
    public readonly uint Address = t6mpAddress;
}

static partial class Hks
{
    // Status codes, hks_types.h (t6mp luaD_throw 0050b760 callers, hksi_lua_load 00688860,
    // hksL_loadfile_FastFile 005822c0, hksi_lua_pcall 006d70b0).
    public const int HKS_OK = 0;
    public const int HKS_ERRRUN = -100;
    public const int HKS_ERRMEM = -200;
    public const int HKS_ERRERR = -300;
    public const int HKS_ERRFILE = -5;
    public const int HKS_ERRSECURE = -4;
    public const int HKS_THREADSTATUS_ERROR = -500;   // lua_State+0x64 = 0xfffffe0c written by luaD_throw
}
