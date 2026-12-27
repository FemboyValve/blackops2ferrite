using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    /// <summary>
    /// DIAGNOSTIC (headless hosts without evaluated client DObjs): the world position of the named tag on the server's DObj
    /// of the entity (G_DObjGetWorldTagPos, t6mp 0062c2a0), or null without the DObj or the tag. The tag is any scr_const
    /// member whose text it is (equal text interns to the same script string).
    /// </summary>
    internal Vector3? DiagnosticServerTagPos(int entnum, string tag)
    {
        if (Com_GetServerDObj(entnum) is null) return null;
        foreach (var (_, member, text) in GscConsts.LoadOrder)
            if (text == tag)
                return G_DObjGetWorldTagPos(T6GameMemory.Ent(entnum), scr_const[member], out Vector3 pos) ? pos : null;
        throw new InvalidOperationException($"DiagnosticServerTagPos: '{tag}' is not a scr_const string");
    }
}
