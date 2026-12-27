namespace T6.Content.LuiCod;

// ============================================================================
// Com_EncodeYEnc (t6mp 006dca50) / Com_DecodeYEnc (006dcac0): the byte codec of the stats-change server command "e" [recomp
// Engine/src/Core/YEncCodec.cpp]. Every input byte + 42 is sent as is, or as '=' and the byte + 64 when it is NUL, '=', LF, CR, 127, '\\',
// '%', 146, '"' or ';'. The output holds at most 127 characters (the encoder returns 0 when a byte does not fit); the decoder yields at
// most 64 bytes (0 when the input is longer).
// ============================================================================
internal static class ComYEnc
{
    static bool RequiresEscape(byte value) =>
        value == 0 || value == (byte)'=' || value == (byte)'\n' || value == (byte)'\r' || value == 127 || value == (byte)'\\' ||
        value == (byte)'%' || value == 146 || value == (byte)'"' || value == (byte)';';

    /// <summary>Com_EncodeYEnc: the encoded text (one char per byte, Latin-1), or null where retail returns 0 (the output would pass 127 characters).</summary>
    public static string? Encode(ReadOnlySpan<byte> input)
    {
        Span<char> output = stackalloc char[128];
        int length = 0;
        foreach (byte b in input)
        {
            byte value = unchecked((byte)(b + 42));
            if (RequiresEscape(value))
            {
                value = unchecked((byte)(value + 64));
                if (length == 127)
                    return null;
                output[length++] = '=';
            }
            if (length == 127)
                return null;
            output[length++] = (char)value;
        }
        return new string(output[..length]);
    }

    /// <summary>Com_DecodeYEnc: the decoded bytes, or an empty array where retail returns 0 (more than 64 bytes).</summary>
    public static byte[] Decode(ReadOnlySpan<char> input)
    {
        var output = new List<byte>();
        bool escaped = false;
        foreach (char c in input)
        {
            byte value = unchecked((byte)c);
            if (!escaped && value == (byte)'=')
            {
                escaped = true;
                continue;
            }
            if (output.Count == 64)
                return [];
            if (escaped)
            {
                value = unchecked((byte)(value - 64));
                escaped = false;
            }
            output.Add(unchecked((byte)(value - 42)));
        }
        return [.. output];
    }
}
