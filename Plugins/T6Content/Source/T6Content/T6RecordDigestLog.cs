using System.Security.Cryptography;
using System.Text;

namespace T6.Content;

/// <summary>
/// Opt-in determinism evidence: with <c>T6_RECORD_DIGEST_LOG</c> naming a file, every record the provider produces
/// (synchronous capture or retained source operation) appends one tab-separated line -- identity, representation
/// FourCC, subtype, payload bytes, payload SHA-256 and the product digest Resolve named for it -- so two sessions over
/// the same install can be diffed record by record. Off (the default) it costs one null check per record.
/// </summary>
internal static class T6RecordDigestLog
{
    static readonly string? path_ = Environment.GetEnvironmentVariable("T6_RECORD_DIGEST_LOG") is { Length: > 0 } value
        ? value : null;
    static readonly object gate_ = new();

    internal static bool Enabled => path_ is not null;

    internal static void Write(string identity, uint fourCC, uint subtype, ReadOnlySpan<byte> payload, string digest)
    {
        if (path_ is null) return;
        try
        {
            string line = $"{identity}\t{FourCCText(fourCC)}\t{subtype}\t{payload.Length}\t" +
                $"{Convert.ToHexString(SHA256.HashData(payload))}\t{digest}\n";
            lock (gate_)
                File.AppendAllText(path_, line, Encoding.UTF8);
        }
        catch (Exception)
        {
            // Diagnostics never change a capture's outcome.
        }
    }

    static string FourCCText(uint value) => new([(char)(value & 0xFF), (char)((value >> 8) & 0xFF),
        (char)((value >> 16) & 0xFF), (char)(value >> 24)]);
}
