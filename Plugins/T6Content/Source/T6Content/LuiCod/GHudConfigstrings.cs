using System.Text;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The client's configstring table (G4, Docs/T6HudPort.md): cls.gameState as the cgame reads it. Retail keeps
// stringOffsets[0xaf6] (t6mp 0121153c) into one stringData block (t6mp 01216cec, 0x10000 bytes, byte 0 the shared "")
// and CL_ConfigstringModified (t6mp 007e8680) rebuilds the whole block whenever one string changes. The observable
// behaviour is the table itself and the two errors the rebuild raises; the port keeps the strings as byte arrays and
// checks the same byte budget.
// ============================================================================

/// <summary>cls.gameState: the configstrings the server sent (the gamestate, then the '2' server commands).</summary>
internal sealed class LuiCodGameState
{
    public const int MAX_CONFIGSTRINGS = 0xaf6;
    public const int MAX_GAMESTATE_CHARS = 0x10000;

    readonly byte[][] strings_ = new byte[MAX_CONFIGSTRINGS][];

    /// <summary>The server id (configstring 3, atoi): the client's 011d0acc / clients[lcn] + 0x2abc.</summary>
    public int serverId;

    /// <summary>Counts the changes of the table (a configstring that changed, a gamestate message). A reader that derived
    /// something from the strings asks whether this moved instead of comparing the strings themselves.</summary>
    public ulong Revision { get; private set; }

    public LuiCodGameState()
    {
        for (int i = 0; i < strings_.Length; ++i)
            strings_[i] = [];
    }

    // ===== t6mp 0063c1d0: the configstring getter (stringData + stringOffsets[index]) =====
    // No range check in retail; the port refuses an index outside the table.
    public ReadOnlySpan<byte> Get(int index)
    {
        if ((uint)index >= MAX_CONFIGSTRINGS)
            throw new HksTrapException(0x0063c1d0, $"configstring index {index} is outside the table (retail reads past stringOffsets)");
        return strings_[index];
    }

    public string GetString(int index) => Encoding.Latin1.GetString(Get(index));

    // ===== t6mp 007e8680: CL_ConfigstringModified (argv[1] = the index, argv[2] = the string) =====
    // An index outside 0..0xaf5 is Com_Error(ERR_DROP, "configstring > MAX_CONFIGSTRINGS"). An unchanged string does
    // nothing but the serverId refresh of index 3. Otherwise the block is rebuilt with the new string at the index
    // (every non-empty string appended with its NUL after the shared "" byte): a rebuild past 0x10000 bytes is
    // Com_Error(ERR_DROP, "MAX_GAMESTATE_CHARS exceeded"). Index 3 then refreshes the server id (00563e80:
    // atoi(configstring 3)).
    public void Modified(int index, ReadOnlySpan<byte> value)
    {
        if (index < 0 || index >= MAX_CONFIGSTRINGS)
            Lui.Lui.Com_Error(1, "configstring > MAX_CONFIGSTRINGS");
        if (Get(index).SequenceEqual(value))
        {
            if (index == 3)
                serverId = LuiCodSeam.atoi(LuiCStr.Copy(Get(3)));
            return;
        }
        int used = 1;
        for (int i = 0; i < MAX_CONFIGSTRINGS; ++i)
        {
            int length = i == index ? value.Length : strings_[i].Length;
            if (length == 0)
                continue;
            if (used + length + 1 > MAX_GAMESTATE_CHARS)
                Lui.Lui.Com_Error(1, "MAX_GAMESTATE_CHARS exceeded");
            used += length + 1;
        }
        strings_[index] = value.ToArray();
        ++Revision;
        if (index == 3)
            serverId = LuiCodSeam.atoi(LuiCStr.Copy(Get(3)));
    }

    /// <summary>The gamestate message (CL_ParseGamestate): every configstring replaced at once (the server's whole
    /// table; entries beyond <paramref name="all"/> are "").</summary>
    public void SetAll(IReadOnlyList<string> all)
    {
        int used = 1;
        for (int i = 0; i < MAX_CONFIGSTRINGS; ++i)
        {
            byte[] bytes = i < all.Count ? Encoding.Latin1.GetBytes(all[i]) : [];
            if (bytes.Length != 0)
            {
                if (used + bytes.Length + 1 > MAX_GAMESTATE_CHARS)
                    Lui.Lui.Com_Error(1, "MAX_GAMESTATE_CHARS exceeded");
                used += bytes.Length + 1;
            }
            strings_[i] = bytes;
        }
        ++Revision;
        serverId = LuiCodSeam.atoi(LuiCStr.Copy(Get(3)));
    }
}

internal sealed partial class LuiCodEngine
{
    /// <summary>cls.gameState (t6mp 0121153c / 01216cec): the configstrings the cgame reads.</summary>
    public readonly LuiCodGameState gameState = new();
}
