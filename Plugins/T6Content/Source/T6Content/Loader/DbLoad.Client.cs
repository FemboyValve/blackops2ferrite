namespace T6.Content.Loader;

// t6mp.exe helpers of DB_LoadXFile that the server build folds or lacks, and the string loaders every other
// Load_* function builds on. Transcribed from Game/Client/Executable/modules/db_file_load_pc/db_file_load_client.cpp
// (t6mp addresses) and db_load.obj (server addresses).
internal sealed partial class DbLoad
{
    // ===== t6mp 00603be0: Load_ScriptStringList =====
    void Load_ScriptStringList(bool atStreamStart)
    {
        if (Load_Stream(atStreamStart, varScriptStringList, L.ScriptStringList.Size))
        {
            DB_PushStreamPos(5);
            if (U32(varScriptStringList + L.ScriptStringList.strings) != 0)
            {
                W32(varScriptStringList + L.ScriptStringList.strings, DB_AllocStreamPos(3));
                varTempString = U32(varScriptStringList + L.ScriptStringList.strings);
                Load_TempStringArray(I32(varScriptStringList + L.ScriptStringList.count));
            }
            DB_PopStreamPos();
        }
    }

    // ===== t6mp 006ebe10: Load_XAsset =====
    void Load_XAsset(bool atStreamStart)
    {
        if (Load_Stream(atStreamStart, varXAsset, L.XAsset.Size))
        {
            varXAssetHeader = varXAsset + L.XAsset.header;
            Load_XAssetHeader();
        }
    }

    // ===== 00513ec0: Load_XString =====
    void Load_XString()
    {
        uint value = U32(varXString);
        if (value == 0)
            return;
        if (value == 0xffffffff)
        {
            W32(varXString, g_streamPos);
            varConstChar = g_streamPos;
            int length = CopyFromDecompressBufferNullTerminal(g_streamPos);
            g_streamPos += (uint)length;
            return;
        }
        W32(varXString, DB_ConvertOffsetToPointer(value));
    }

    // ===== 00513f20: Load_XStringArray =====
    void Load_XStringArray(bool atStreamStart, int count)
    {
        if (!Load_Stream(atStreamStart, varXString, count * 4))
            return;
        uint slot = varXString;
        for (; count > 0; --count, slot += 4)
        {
            varXString = slot;
            uint value = U32(slot);
            if (value == 0)
                continue;
            if (value == 0xffffffff)
            {
                W32(slot, g_streamPos);
                varConstChar = g_streamPos;
                int length = CopyFromDecompressBufferNullTerminal(g_streamPos);
                g_streamPos += (uint)length;
            }
            else
                W32(slot, DB_ConvertOffsetToPointer(value));
        }
    }

    // ===== 00513e40: Load_TempStringArray =====
    void Load_TempStringArray(int count)
    {
        if (!Load_Stream(true, varTempString, count * 4))
            return;
        uint slot = varTempString;
        for (; count > 0; --count, slot += 4)
        {
            varTempString = slot;
            uint value = U32(slot);
            if (value == 0)
                continue;
            if (value == 0xffffffff)
            {
                W32(slot, g_streamPos);
                varConstChar = g_streamPos;
                Load_TempStringCustom();
            }
            else
                W32(slot, DB_ConvertOffsetToPointer(value));
        }
    }

    // ===== 00513df0: Load_ScriptStringArray =====
    // Each ushort is an index into the zone's script-string list; it becomes that entry's SL handle.
    void Load_ScriptStringArray(bool atStreamStart, int count)
    {
        if (!Load_Stream(atStreamStart, varScriptString, count * 2))
            return;
        uint strings = U32(varXAssetList + L.XAssetList.stringList + L.ScriptStringList.strings);
        uint slot = varScriptString;
        for (; count > 0; --count, slot += 2)
        {
            varScriptString = slot;
            W16(slot, (ushort)U32(strings + U16(slot) * 4u));
        }
    }
}
