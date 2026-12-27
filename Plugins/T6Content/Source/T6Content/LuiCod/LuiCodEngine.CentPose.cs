using System.Numerics;

namespace T6.Content.LuiCod;

/// <summary>What CG_GetEntity (t6mp 0069d870: &amp;cg_entitiesArray[lcn][entNum], centity_t 0x380) gives a HUD reader of an
/// entity's pose: pose.origin (+0x2c), pose.angles (+0x38) and bit 1 of the flag word at +0x378 (the snapshot holds the
/// entity, or the client script entity is in use).</summary>
internal readonly record struct LuiCodCEntityPose(Vector3 Origin, Vector3 Angles, bool Valid);

internal sealed partial class LuiCodEngine
{
    /// <summary>cg_entitiesArray[lcn][entNum]'s pose for any entity number 0..0x3fe (the cgame's pose resolver: the
    /// host's client world). Null without a cgame world; a reader that needs it then traps. Readers: the compass
    /// objective draw (004b4690).</summary>
    public Func<int, LuiCodCEntityPose>? CgameEntityPose;
}
