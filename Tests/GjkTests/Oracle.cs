using System.IO.Compression;

/// <summary>The oracle vectors are gzipped JSON (../GjkOracle/probe_*.py write them).</summary>
static class Oracle
{
    internal static string Read(string path)
    {
        using var stream = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
