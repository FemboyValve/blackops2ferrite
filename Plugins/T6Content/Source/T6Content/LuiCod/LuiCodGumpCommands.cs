using System.Text;

namespace T6.Content.LuiCod;

// A live GUMP owner must perform actual DB/client retirement and publication.
// XAssetDatabase.LoadSourceGump deliberately does not implement this contract.
internal interface IT6RuntimeGump
{
    void Load(string name, uint slot, int sync);
    void Flush(int slot);
    bool ConsumeLoaded();
    bool ConsumeFlushed();
}

internal sealed partial class LuiCodEngine
{
    internal IT6RuntimeGump? RuntimeGump { get; set; }
    internal Action? GumpCompletionCheck { get; set; }
}

internal static class LuiCodGumpCommands
{
    // ZM004e69e0: CL_LoadGump. The argc>4 arm still consumes args1..3;
    // the protected warning branch in the image is not a reason to drop it.
    internal static void Load(LuiCodCmd cmd)
    {
        if (cmd.Cmd_Argc() < 2 || cmd.Cmd_Argv(1).IsEmpty) return;
        int sync = cmd.Cmd_Argc() < 3 ? 0 : LuiCodSeam.atoi(LuiCStr.Copy(cmd.Cmd_Argv(2)));
        uint slot = cmd.Cmd_Argc() < 4 ? 0 : unchecked((uint)LuiCodSeam.atoi(LuiCStr.Copy(cmd.Cmd_Argv(3))));
        var owner = LuiCodEngine.Current.RuntimeGump ??
            throw new InvalidOperationException("CL_LoadGump requires live GUMP database, placed DynEnt and client publication ownership");
        owner.Load(Encoding.Latin1.GetString(cmd.Cmd_Argv(1)), slot, sync);
    }
}
