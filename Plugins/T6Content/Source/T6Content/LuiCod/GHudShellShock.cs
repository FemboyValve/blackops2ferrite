using System.Text;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

internal sealed partial class LuiCodEngine
{
    // bg_shellshockParms0324d768 is shared source state. Its lifetime is the
    // client host, not a renderer component or each rebuilt cgame viewport.
    internal readonly byte[][] ShellShockParameters=Enumerable.Range(0,16)
        .Select(_=>new byte[BgShellShock.ParmsSize]).ToArray();
}

internal sealed partial class LuiCodCgame
{
    internal int TestShockTime,TestShockDuration;
}

internal sealed partial class LuiCodCgameHudState
{
    byte[]? ShellShockRawFile(string name)
    {
        var file=engine_.Assets?.FindRawFile(name);
        if(file is null)return null;
        byte[] text=new byte[file.Length+1];file.Bytes.CopyTo(text,0);return text;
    }
    // CG_ConfigStringModified007d0670 shellshock branch: empty/failed loads
    // retain the indexed original block; successful loads use actual dvars.
    bool RegisterShellShock(int index,ReadOnlySpan<byte> name,bool required)
    {
        if(name.IsEmpty || name[0]==0)return false;
        string text=Encoding.Latin1.GetString(name);
        if(!BgShellShock.BG_LoadShellShockDvars(Dvars.Current,text,ShellShockRawFile))
        {
            if(required)throw new HksTrapException(0x00643bd0,$"couldn't register shell shock '{text}' -- see console");
            return false;
        }
        BgShellShock.BG_SetShellShockParmsFromDvars(Dvars.Current,engine_.ShellShockParameters[index]);
        return true;
    }
    // CG_RegisterGraphics' initial gamestate cells1..15. Zero is the test shock
    // parameter block and is not fabricated from shipping registration defaults.
    void RegisterInitialShellShocks()
    {
        for(int i=1;i<16;++i)RegisterShellShock(i,engine_.gameState.Get(BgShellShock.ConfigstringBase+i),true);
    }
}
