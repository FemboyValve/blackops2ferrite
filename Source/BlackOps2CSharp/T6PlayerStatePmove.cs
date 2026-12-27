using System.Numerics;

namespace T6.Game;

/// <summary>
/// The playerState_s members PM_CheckDuck, PM_UpdateViewAngles and their callees read or write beyond the base movement
/// subset in T6PmoveState.cs. Offsets are the dedicated server's playerState_s (Server/GameLayout.g.cs, GL.playerState_s).
/// </summary>
internal sealed partial class T6PlayerState
{
    /// <summary>delta_angles.x (+0x98): PM_UpdateViewAngles_Clamp / PronePitchClamp / RangeLimited adjust it so the clamped
    /// view stays where the limit put it while the usercmd angle keeps moving (the y component is
    /// <see cref="DeltaAnglesYaw"/>).</summary>
    public float DeltaAnglesPitch;
    public float DeltaAnglesRoll, ViewanglesRoll;
    public Vector3 LinkAngles;
    public int CursorHint, CursorHintString;

    /// <summary>viewAngleClampBase (+0x218) and viewAngleClampRange (+0x220), (pitch, yaw): PM_UpdateViewAngles_RangeLimited
    /// (turrets, vehicles, linked players). A range of 360 or more leaves that axis free.</summary>
    public Vector2 ViewAngleClampBase, ViewAngleClampRange;

    /// <summary>stats[1] (+0x23c): PM_UpdateViewAngles records the yaw in 1/256ths while a dead or linked player's
    /// stat is 999.</summary>
    public int Stats1;

    /// <summary>proneDirectionPitch (+0x468) and proneTorsoPitch (+0x46c): the smoothed ground-slope pitches
    /// PM_UpdatePronePitch chases and PM_UpdateViewAngles_PronePitchClamp bounds the view pitch by. They are distinct from
    /// <see cref="FTorsoPitch"/> / <see cref="FWaistPitch"/> (+0x4d8 / +0x4dc), which BG_CheckProne writes.</summary>
    public float ProneDirectionPitch, ProneTorsoPitch;

    /// <summary>vehiclePos (+0x478) and vehicleType (+0x47c): the seat PM_UpdateLean steers the lean from.</summary>
    public int VehiclePos, VehicleType;

    /// <summary>lastDtpEnd (+0x4d4): the time the last dive-to-prone slide ended, Dtp_CanMove's post-move pause base.</summary>
    public int LastDtpEnd;
}
