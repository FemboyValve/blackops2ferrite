using System.Text;
using T6.Content.Hks;

namespace T6.Game;

// ============================================================================
// va() with the retail CRT's full format language (flags, width, precision, %c %s %i %u %x %f %g %e), for the server messages whose
// formats carry precisions or characters (GscFormat.va covers the plain conversions only). The conversions are the CRT's own
// (HksCrt._output, the VS2010 _output_s_l port the scripting runtime uses); this only converts the managed arguments.
// ============================================================================

internal static class T6Printf
{
    /// <summary>va(format, args...): an int / uint / long / char is an integer argument, a float / double a double (the C vararg
    /// promotion), a string or byte[] a char* ("(null)" for null).</summary>
    public static string Format(string format, params object?[] args)
    {
        var converted = new HksPrintfArg[args.Length];
        for (int i = 0; i < args.Length; ++i)
        {
            converted[i] = args[i] switch
            {
                int v => v,
                uint v => v,
                long v => v,
                char v => (int)v,
                byte v => (int)v,
                ushort v => (int)v,
                float v => (double)v,
                double v => v,
                string v => HksPrintfArg.Str(Encoding.Latin1.GetBytes(v)),
                byte[] v => HksPrintfArg.Str(v),
                null => HksPrintfArg.CStr(0),
                _ => throw new ArgumentException($"T6Printf: unsupported argument type {args[i]!.GetType()}"),
            };
        }
        return Encoding.Latin1.GetString(T6.Content.Hks.Hks.hks_sprintf(Encoding.Latin1.GetBytes(format), converted));
    }
}
