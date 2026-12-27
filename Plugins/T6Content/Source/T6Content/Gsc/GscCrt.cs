using T6.Content.LuiCod;

namespace T6.Content.Gsc;

// ============================================================================
// The statically linked VS2010 CRT pieces the builtins call, over the port's existing transcriptions: printf's %g
// (Hks/HksLibCrt.cs), atoi (LuiCod CRuntime, strtol semantics), atof (strtod, HksLibCrt), and _ftol2 (t6mp 00a74ee0) as
// retail runs it on an SSE2 machine (__sse2_available set by the CRT startup: cvttsd2si of the double).
// ============================================================================

internal static class GscCrt
{
    /// <summary>printf("%g", (double)value), the VS2010 CRT's text.</summary>
    public static string FormatG(float value) =>
        System.Text.Encoding.Latin1.GetString(Hks.Hks.hks_sprintf("%g"u8, [(double)value]));

    /// <summary>atoi (00a7300a).</summary>
    public static int atoi(ReadOnlySpan<byte> s) => CRuntime.Atoi(s);

    /// <summary>atof (00a749b5): strtod of the text.</summary>
    public static double atof(ReadOnlySpan<byte> s) => Hks.HksCrt.strtod(s, out _);

    // ===== t6mp 00a74ee0: _ftol2 (the SSE2 arm: the x87 value stored as a double, cvttsd2si) =====
    // Truncation toward zero; NaN or a value outside [-2^31, 2^31) gives the integer indefinite 0x80000000.
    public static int _ftol2(double value)
    {
        if (double.IsNaN(value) || value >= 2147483648.0 || value <= -2147483649.0)
            return int.MinValue;
        return (int)Math.Truncate(value);
    }
}
