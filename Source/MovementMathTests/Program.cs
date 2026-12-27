using System.Numerics;
using T6.Game;

if (args.Length == 2 && args[0] == "--diagonal-input-content")
{
    DiagonalInputTests.Run(args[1]);
    return;
}
DiagonalInputTests.Run();
ProneSprintInputTests.Run();
WeaponViewAnimSprintTests.Run();
ClientAudioEngineTests.Run();
SndDuckTests.Run();
SndMixTests.Run();
WeaponSoundTests.Run();
AmbientSoundTests.Run();
LoopSoundTests.Run();

static void Check(string name, Vector3 actual, Vector3 expected)
{
    if (Vector3.Distance(actual, expected) > 0.0001f)
        throw new Exception($"{name}: expected {expected}, got {actual}");
}

// bg_pmove::PM_ProjectVelocity (server 0x00846f70): source-equation vectors.
Check("flat", T6PmoveMath.ProjectVelocity(new(100, 0, 0), new(0, 0, 1)),
    new(100, 0, 0));
Check("uphill", T6PmoveMath.ProjectVelocity(new(100, 0, 0), new(-0.6f, 0, 0.8f)),
    new(80, 0, 60));
Check("downhill", T6PmoveMath.ProjectVelocity(new(100, 0, 0), new(0.6f, 0, 0.8f)),
    new(80, 0, -60));
Check("vertical normal guard", T6PmoveMath.ProjectVelocity(new(100, 0, 0), new(1, 0, 0)),
    new(100, 0, 0));
Check("vertical velocity guard", T6PmoveMath.ProjectVelocity(new(0, 0, 100), new(-0.6f, 0, 0.8f)),
    new(0, 0, 100));
Check("nonprojecting downhill speed", T6PmoveMath.ProjectVelocity(new(100, 0, -100), new(-0.6f, 0, 0.8f)),
    new(100, 0, -100));
LaneWTests.Run();
LaneGTests.Run();
LaneMTests.Run();
LaneHTests.Run();
WeaponInputTests.Run();
ViewTests.Run(ViewOracleData());
LaneHOracleTests.Run(LaneHOracleData("laneh.json.gz"), LaneHOracleData("lanehc.json.gz"));
WeaponMovementTests.Run(WeaponMovementOracleData());
static string ViewOracleData()
{
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
    {
        string candidate = Path.Combine(dir.FullName, "Tests", "ViewOracle", "Data", "view.json.gz");
        if (File.Exists(candidate))
            return candidate;
    }
    throw new FileNotFoundException("Tests/ViewOracle/Data/view.json.gz (run Tests/ViewOracle/view_oracle.py)");
}
static string WeaponMovementOracleData()
{
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
    {
        string candidate = Path.Combine(dir.FullName, "Tests", "WeaponMovementOracle", "Data", "weaponmovement.json.gz");
        if (File.Exists(candidate))
            return candidate;
    }
    throw new FileNotFoundException("Tests/WeaponMovementOracle/Data/weaponmovement.json.gz (run Tests/WeaponMovementOracle/wm_oracle.py)");
}
static string LaneHOracleData(string name)
{
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
    {
        string candidate = Path.Combine(dir.FullName, "Tests", "LaneHOracle", "Data", name);
        if (File.Exists(candidate))
            return candidate;
    }
    throw new FileNotFoundException("Tests/LaneHOracle/Data/laneh.json.gz (run Tests/LaneHOracle/h_oracle.py)");
}
int bodyChecks = 0;
bool BodyCheck() { bodyChecks++; return true; }
if (T6Prone.CanEnterProne(true, true, true, 0, BodyCheck) ||
    T6Prone.CanEnterProne(false, false, false, 0, BodyCheck) ||
    T6Prone.CanEnterProne(false, false, true, 1, BodyCheck) || bodyChecks != 0 ||
    !T6Prone.CanEnterProne(false, false, true, 0, BodyCheck) || bodyChecks != 1 ||
    !T6Prone.CanEnterProne(false, true, false, 3, BodyCheck) || bodyChecks != 1)
    throw new Exception("PlayerProneAllowed gate or trace ordering differs");
var clientStance = new T6ClientStanceInput();
clientStance.Update(0, false, false, false, true, false);
if (clientStance.Preferred != T6Stance.Prone)
    throw new Exception("CL_ToggleStance must toggle stand to prone");
clientStance.Update(1, false, false, false, true, false);
if (clientStance.Preferred != T6Stance.Stand)
    throw new Exception("CL_ToggleStance must toggle prone to stand");
clientStance.Update(10, true, true, false, false, false);
clientStance.Update(309, true, false, false, false, false);
if (clientStance.Preferred != T6Stance.Crouch)
    throw new Exception("+stance must remain crouched before its 300-ms threshold");
clientStance.Update(310, true, false, false, false, false);
if (clientStance.Preferred != T6Stance.Prone)
    throw new Exception("+stance must select prone at its 300-ms threshold");
clientStance.Update(311, false, false, true, false, false);
clientStance.Update(320, true, true, false, false, false);
clientStance.Update(321, false, false, true, false, false);
if (clientStance.Preferred != T6Stance.Crouch)
    throw new Exception("a short +stance press from prone must select crouch");
clientStance.Update(330, true, true, false, false, false);
clientStance.Update(331, false, false, true, false, false);
if (clientStance.Preferred != T6Stance.Stand)
    throw new Exception("a short +stance press from crouch must select stand");
clientStance.Update(340, false, false, false, true, false);
if (clientStance.GoStand() || clientStance.Preferred != T6Stance.Stand ||
    !clientStance.GoStand())
    throw new Exception("+gostand must stand before a subsequent press can jump");
var diveStance = new T6ClientStanceInput();
diveStance.Update(0, false, false, false, true, true);
if (diveStance.Preferred != T6Stance.DiveToProne)
    throw new Exception("CL_ToggleStance(prone) while sprinting must select dive-to-prone");
var diveCmd = new T6UserCmdBuilder().Build(default, 0, true);
if ((diveCmd.ButtonBits1 & T6ButtonBits.Dive) != 0)
    throw new Exception("a stand command must not carry the dive button");
var diveBuilder = new T6UserCmdBuilder();
diveCmd = diveBuilder.Build(new T6InputSample(0, 0, 0, 0, true, false, false, false, false, false, true), 0, true);
if ((diveCmd.ButtonBits1 & T6ButtonBits.Dive) == 0 || (diveCmd.ButtonBits0 & T6ButtonBits.Prone) == 0 ||
    (diveCmd.ButtonBits0 & T6ButtonBits.Crouch) != 0)
    throw new Exception("dive-to-prone must send the dive button with the prone request (CL_AddCurrentStanceToCmd state 3)");
diveStance.Update(1, false, false, false, true, false);
if (diveStance.Preferred != T6Stance.Prone)
    throw new Exception("prone pressed from dive-to-prone while not sprinting must select prone");
if (T6Prone.EffectiveStance(11, 0) != 1 || T6Prone.EffectiveStance(40, 0) != 2 ||
    T6Prone.EffectiveStance(60, 0) != 0 || T6Prone.EffectiveStance(22, 0) != 1 ||
    T6Prone.EffectiveStance(22, 1) != 2 || T6Prone.EffectiveStance(22, 3) != 0)
    throw new Exception("PM_GetEffectiveStance differs");
if (T6Prone.ViewHeightLerp(40, 11, 11, true, 100, 400, 60) != 0.5f ||
    T6Prone.ViewHeightLerp(11, 40, 40, false, 100, 300, 60) != 0.5f ||
    T6Prone.ViewHeightLerp(60, 40, 40, true, 100, 200, 60) != 0.5f ||
    T6Prone.ViewHeightLerp(40, 11, 40, true, 100, 400, 60) != 0f)
    throw new Exception("PM_GetViewHeightLerp differs");
if (MathF.Abs(T6Prone.SpeedFactor(false, 1, 0, 0) - 0.15f) > 1e-7f ||
    MathF.Abs(T6Prone.SpeedFactor(false, 2, 0, 0) - 0.6499999761581421f) > 1e-7f ||
    MathF.Abs(T6Prone.SpeedFactor(false, 0, 0.5f, 0) - 0.4f) > 1e-7f ||
    MathF.Abs(T6Prone.SpeedFactor(false, 0, 0, 0.5f) - 0.4f) > 1e-7f ||
    T6Prone.SpeedFactor(true, 1, 0, 0) != 1f)
    throw new Exception("PM_CmdScaleForStance differs");
if (T6Prone.WaterLevel(100f, 102.999f) != 0 ||
    T6Prone.WaterLevel(100f, 103f) != 1 ||
    T6Prone.WaterLevel(100f, 124f) != 2 ||
    T6Prone.WaterLevel(100f, 138f) != 3 ||
    T6Prone.WaterLevel(100f, 145f) != 4 ||
    T6Prone.WaterLevel(100f, 154f) != 5 ||
    T6Prone.WaterLevel(100f, 160f) != 6)
    throw new Exception("PM_GetWaterLevel thresholds differ");
if (MathF.Abs(T6Angles.PitchForYawOnNormal(0f,
        Vector3.Normalize(new Vector3(1, 0, 1))) - 45f) > 0.0001f ||
    T6Angles.PitchForYawOnNormal(90f, Vector3.UnitX) != 270f ||
    MathF.Abs(T6Prone.UpdatePitch(0f, 90f, 0.1f) - 7f) > 0.0001f ||
    MathF.Abs(T6Prone.UpdatePitch(179f, -179f, 0.1f) - -179f) > 0.0001f)
    throw new Exception("PitchForYawOnNormal or PM_UpdatePronePitch differs");
static void CheckHeight(string name, int fraction, T6Prone.HeightTransition transition, float expected)
{
    float actual = T6Prone.ViewHeightTableLerp(fraction, transition);
    if (MathF.Abs(actual - expected) > 0.0001f)
        throw new Exception($"{name}: expected {expected}, got {actual}");
}
CheckHeight("crouch-to-prone beginning", 0, T6Prone.HeightTransition.CrouchProne, 11f);
CheckHeight("crouch-to-prone keyframe", 50, T6Prone.HeightTransition.CrouchProne, 15.002f);
CheckHeight("crouch-to-prone interpolation", 5, T6Prone.HeightTransition.CrouchProne, 39.090455f);
CheckHeight("prone-to-crouch overshoot", 5, T6Prone.HeightTransition.ProneCrouch, 10.014f);
CheckHeight("crouch-to-stand end", 100, T6Prone.HeightTransition.CrouchStand, 60f);
CheckHeight("stand-to-crouch end", 100, T6Prone.HeightTransition.StandCrouch, 40f);
static void CheckTable(T6Prone.HeightTransition transition, params (int Fraction, uint Bits)[] expected)
{
    var actual = T6Prone.Waypoints(transition);
    if (actual.Length != expected.Length)
        throw new Exception($"{transition}: waypoint count differs");
    for (int i = 0; i < expected.Length; ++i)
        if (actual[i].Fraction != expected[i].Fraction ||
            BitConverter.SingleToUInt32Bits(actual[i].Percent) != expected[i].Bits)
            throw new Exception($"{transition}: waypoint {i} differs from the server data image");
}
CheckTable(T6Prone.HeightTransition.CrouchProne,
    (0, 0x3F800000), (11, 0x3F6E5604), (22, 0x3F424DD3), (34, 0x3EF74BC7),
    (45, 0x3E3020C5), (50, 0x3E0D4FDF), (55, 0x3E3020C5), (70, 0x3E76C8B4),
    (90, 0x3E53F7CF), (100, 0), (-1, 0));
CheckTable(T6Prone.HeightTransition.CrouchStand,
    (0, 0), (5, 0x3CCCCCCD), (10, 0x3D99999A), (20, 0x3E4CCCCD),
    (70, 0x3F4CCCCD), (96, 0x3F6CCCCD), (99, 0x3F79999A), (100, 0x3F800000), (-1, 0));
CheckTable(T6Prone.HeightTransition.ProneCrouch,
    (0, 0), (5, 0xBD0B4396), (30, 0x3EB0A3D7), (50, 0x3EF74BC7),
    (67, 0x3F30A3D7), (83, 0x3F4A3D71), (100, 0x3F800000), (-1, 0));
CheckTable(T6Prone.HeightTransition.StandCrouch,
    (0, 0x3F800000), (1, 0x3F79999A), (4, 0x3F6CCCCD), (30, 0x3F4CCCCD),
    (80, 0x3E4CCCCD), (90, 0x3D99999A), (95, 0x3CCCCCCD), (100, 0), (-1, 0));
var boxMins = new Vector3(-1);
var boxMaxs = new Vector3(1);
if (!T6Walkability.Brush(boxMins, boxMaxs, [], new(0, 0, 1), Vector3.UnitZ) ||
    T6Walkability.Brush(boxMins, boxMaxs, [], new(1, 0, 0), Vector3.UnitZ) ||
    !T6Walkability.Brush(new(-2), new(2),
        [new(new(0.6f, 0, 0.8f), 0.6f)], new(1, 0, 0), Vector3.UnitZ))
    throw new Exception("retail brush walkability plane selection differs");
T6Walkability.Triangle floor = new(new(0, 0, 0), new(0, 1, 0), new(1, 0, 0));
T6Walkability.Triangle wall = new(new(0, 0, 0), new(0, 0, 1), new(0, 1, 0));
if (!T6Walkability.Partition([floor], new(0.2f, 0.2f, 0), Vector3.UnitZ) ||
    T6Walkability.Partition([wall], new(0, 0.2f, 0.2f), Vector3.UnitZ) ||
    T6Walkability.Partition([], Vector3.Zero, Vector3.UnitZ))
    throw new Exception("retail partition walkability plane selection differs");
int geometryCalls = 0;
bool GeometryWalkable() { geometryCalls++; return true; }
if (T6Walkability.TraceFoot(false, Vector3.UnitZ, GeometryWalkable) || geometryCalls != 0 ||
    !T6Walkability.TraceFoot(true, Vector3.UnitZ, GeometryWalkable) || geometryCalls != 0 ||
    !T6Walkability.TraceFoot(true, Vector3.UnitX, GeometryWalkable) || geometryCalls != 1)
    throw new Exception("retail GJK foot/normal/geometry walkability ordering differs");
var queryFloor = new Ferrite.Managed.CollisionQueryTriangle(Vector3.Zero,
    Vector3.UnitY, Vector3.UnitX, Ferrite.Managed.CollisionObjectTypes.Solid,
    0x10011U, 7U, 17U, 42U, 0b011U); // neutral A-B/B-C/C-A from CM mask 0b101
var floorGeometry = new Ferrite.Managed.CollisionQueryGeometry([queryFloor], []);
var floorTrace = T6CmTrace.Clip(floorGeometry,
    new(0.2f, 0.2f, 1f), new(0.2f, 0.2f, -1f),
    Vector3.Zero, Vector3.Zero, 0x10011U);
if (floorTrace.Fraction != 0.5f || !floorTrace.Walkable ||
    floorTrace.SourceGroup != 17U || floorTrace.SourcePrimitive != 42U ||
    floorTrace.Contents != 0x10011U)
    throw new Exception("runtime CM point terrain composition or provenance differs");
var edgeGeometry = new Ferrite.Managed.CollisionQueryGeometry(
    [queryFloor with { EdgeFlags = 0b100U }], []); // CM C-A bit 1 -> neutral C-A bit 2
var edgeTrace = T6CmTrace.Clip(edgeGeometry,
    new(0.5f, -0.1f, 1f), new(0.5f, -0.1f, -1f),
    new(-0.2f), new(0.2f), 0x10011U);
if (!edgeTrace.Walkable || edgeTrace.Fraction <= 0.33f || edgeTrace.Fraction >= 0.37f ||
    edgeTrace.Normal.Y >= 0f)
    throw new Exception("runtime CM neutral-to-T6 edge walkability permutation differs");
var axialPlanes = new Ferrite.Managed.CollisionQueryPlane[6];
for (int face = 0; face < axialPlanes.Length; ++face)
    axialPlanes[face] = new(face switch
    {
        0 => -Vector3.UnitX, 1 => -Vector3.UnitY, 2 => -Vector3.UnitZ,
        3 => Vector3.UnitX, 4 => Vector3.UnitY, _ => Vector3.UnitZ
    }, 10f, 1U, (uint)(100 + face));
var queryBrush = new Ferrite.Managed.CollisionQueryBrush(new(-10f), new(10f),
    Ferrite.Managed.CollisionObjectTypes.Solid, 1U, 3U, axialPlanes);
var brushGeometry = new Ferrite.Managed.CollisionQueryGeometry([], [queryBrush]);
var brushTrace = T6CmTrace.Clip(brushGeometry, new(30, 0, 0), Vector3.Zero,
    new(-6f), new(6f), 1U);
if (MathF.Abs(brushTrace.Fraction - 0.4625f) > 1e-6f ||
    brushTrace.Normal != Vector3.UnitX || brushTrace.SurfaceFlags != 103U ||
    brushTrace.StartSolid || brushTrace.AllSolid || brushTrace.Walkable ||
    brushTrace.SourcePrimitive != 3U)
    throw new Exception("runtime CM exact-brush composition differs");
var insideBrush = T6CmTrace.PositionTest(brushGeometry, Vector3.Zero,
    Vector3.Zero, Vector3.Zero, 1U);
var touchingBrush = T6CmTrace.PositionTest(brushGeometry, new(10, 0, 0),
    Vector3.Zero, Vector3.Zero, 1U);
if (!insideBrush.StartSolid || !insideBrush.AllSolid || insideBrush.Fraction != 0f ||
    touchingBrush.StartSolid || touchingBrush.AllSolid || touchingBrush.Fraction != 1f)
    throw new Exception("CM_TestBoxInBrush strict stationary bounds differ");
var touchingFloor = T6CmTrace.PositionTest(floorGeometry, Vector3.Zero,
    new(-15, -15, 0), new(15, 15, 30), 0x10011U);
var penetratingFloor = T6CmTrace.PositionTest(floorGeometry, new(0, 0, -0.125f),
    new(-15, -15, 0), new(15, 15, 30), 0x10011U);
if (touchingFloor.StartSolid || touchingFloor.AllSolid || touchingFloor.Fraction != 1f ||
    !penetratingFloor.StartSolid || !penetratingFloor.AllSolid ||
    penetratingFloor.Fraction != 0f || penetratingFloor.SourceGroup != 17U)
    throw new Exception("CM_PositionTestCapsuleInTriangle touching boundary differs");
var edgeCapsuleHit = T6CmTrace.PositionTest(floorGeometry, new(0.5f, -0.5f, -1f),
    new(-1, -1, 0), new(1, 1, 4), 0x10011U);
var edgeCapsuleMiss = T6CmTrace.PositionTest(floorGeometry, new(0.5f, -1.01f, -1f),
    new(-1, -1, 0), new(1, 1, 4), 0x10011U);
if (!edgeCapsuleHit.StartSolid || edgeCapsuleMiss.StartSolid)
    throw new Exception($"CM_DoesCapsuleIntersectTriangle edge distance differs: hit={edgeCapsuleHit.StartSolid} miss={edgeCapsuleMiss.StartSolid}");
var bevelPlanes = axialPlanes.Concat([
    new Ferrite.Managed.CollisionQueryPlane(Vector3.Normalize(new(1, 1, 0)), 5f, 1U, 200U)
]).ToArray();
var beveledBrush = new Ferrite.Managed.CollisionQueryBrush(new(-10f), new(10f),
    Ferrite.Managed.CollisionObjectTypes.Solid, 1U, 4U, bevelPlanes);
var bevelGeometry = new Ferrite.Managed.CollisionQueryGeometry([], [beveledBrush]);
if (!T6CmTrace.PositionTest(bevelGeometry, Vector3.Zero, Vector3.Zero,
        Vector3.Zero, 1U).StartSolid ||
    T6CmTrace.PositionTest(bevelGeometry, new(8, 8, 0), Vector3.Zero,
        Vector3.Zero, 1U).StartSolid)
    throw new Exception("CM_TestBoxInBrush non-axial side differs");

    // ---- T6 command/player state model and PmoveSingle dispatch ----
    var calls = new List<string>();
    var hooks = new RecordingHooks(calls);
    var env = new StubEnvironment();
    var pm = new T6Pmove
    {
        Ps =
        {
            ViewanglesYaw = 90f,
            CommandTime = 1000,
            Origin = new Vector3(1, 2, 3),
            Weaponstate = 0
        },
        Cmd = new T6UserCmd { ServerTime = 1016, Forwardmove = 127, ButtonBits0 = T6ButtonBits.Sprint }
    };
    T6PmoveSingle.Run(pm, hooks, env);
    if (pm.Ps.CommandTime != 1016)
        throw new Exception("PmoveSingle must set ps.commandTime to cmd.serverTime");
    if (pm.Ps.Waterlevel != 0)
        throw new Exception("PmoveSingle water level must come from CM_GetWaterLevel");
    // pml.msec is clamped to [1, 200] and pml.frametime = msec * delta_min.
    var bigGap = new T6Pmove { Ps = { CommandTime = 0 }, Cmd = new() { ServerTime = 1000 } };
    T6PmoveSingle.Run(bigGap, hooks, env);
    if (hooks.LastMsec != 200 || MathF.Abs(hooks.LastFrametime - 0.2f) > 0.0001f)
        throw new Exception($"pml.msec must clamp to 200 (got {hooks.LastMsec})");
    var zeroGap = new T6Pmove { Ps = { CommandTime = 1000 }, Cmd = new() { ServerTime = 1000 } };
    T6PmoveSingle.Run(zeroGap, hooks, env);
    if (hooks.LastMsec != 1 || MathF.Abs(hooks.LastFrametime - 0.001f) > 0.000001f)
        throw new Exception($"pml.msec must clamp to 1 (got {hooks.LastMsec})");
    // The normal-path dispatch order must match the recovered PmoveSingle sequence.
    calls.Clear();
    var orderPm = new T6Pmove
    {
        Ps = { CommandTime = 1000, ViewanglesYaw = 0, Weaponstate = 0, Waterlevel = 0 },
        Cmd = new T6UserCmd { ServerTime = 1016, Forwardmove = 127, ButtonBits0 = T6ButtonBits.Sprint }
    };
    T6PmoveSingle.Run(orderPm, hooks, env);
    string[] expectedSequence =
    [
        // PM_UpdateViewAngles, PM_CheckDuck and PM_UpdatePronePitch are shared code (T6ViewAngles / T6CheckDuck), not hooks.
        "AdjustAimSpreadScale", "GetWaterHeight", "MeleeChargeUpdate",
        "UpdateAimDownSightFlag",
        "GroundTrace", "MantleCheck", "UpdateScriptedAnim", "UpdateVisionAnims",
        "CheckLadderMove", "WeaponThrustCheck", "DtpCheckForEnd",
        "WalkMove", "UpdatePush", "GroundTrace", "Footsteps", "Weapon", "Weapon", "FoliageSounds"
    ];
    for (int i = 0; i < expectedSequence.Length; i++)
        if (calls.Count <= i || calls[i] != expectedSequence[i])
            throw new Exception($"PmoveSingle dispatch order differs at {i}: " +
                $"expected {expectedSequence[i]}, got {(calls.Count > i ? calls[i] : "<missing>")}");
    if (calls.Count != expectedSequence.Length)
        throw new Exception($"PmoveSingle issued {calls.Count} hook calls, expected {expectedSequence.Length}");
    // Air dispatch when pml.walking is 0.
    calls.Clear();
    hooks.Walkable = false;
    var airPm = new T6Pmove
    {
        Ps = { CommandTime = 1000, Weaponstate = 0 },
        Cmd = new T6UserCmd { ServerTime = 1016, Forwardmove = 127, ButtonBits0 = T6ButtonBits.Sprint }
    };
    T6PmoveSingle.Run(airPm, hooks, env);
    hooks.Walkable = true;
    int walkIndex = calls.IndexOf("WalkMove");
    int airIndex = calls.IndexOf("AirMove");
    if (airIndex < 0 || walkIndex >= 0)
        throw new Exception("PmoveSingle must dispatch AirMove when pml.walking is 0");
    // PM_UpdateSprint: with no sprint duration the sprint flag stays clear.
    var sprintPs = new T6PlayerState { CommandTime = 1000, Weaponstate = 0, SprintState = new() };
    var sprintPm = new T6Pmove { Ps = sprintPs, Cmd = new T6UserCmd { ServerTime = 1016, Forwardmove = 127, ButtonBits0 = T6ButtonBits.Sprint } };
    T6Sprint.Update(sprintPm, hooks);
    if ((sprintPs.PmFlags & T6PmFlags.Sprint) != 0)
        throw new Exception("PM_UpdateSprint must not start a sprint with zero duration");
    // PM_UpdateSprint: a held sprint with a duration sets the sprint flag and records the start.
sprintPs.SprintState.SprintDuration = 4000;
sprintPm.Cmd = new T6UserCmd { ServerTime = 1016, Forwardmove = 127, ButtonBits0 = T6ButtonBits.Sprint };
T6Sprint.Update(sprintPm, hooks);
if ((sprintPs.PmFlags & T6PmFlags.Sprint) == 0 ||
    sprintPs.SprintState.LastSprintStart != 1016 ||
    sprintPs.SprintState.SprintStartMaxLength != 4000)
    throw new Exception("PM_UpdateSprint must start a sprint with a forward deflection above the minimum");
// Dropping the forward deflection below the minimum ends the sprint while the button
// is still held; EndSprint then sets sprintButtonUpRequired.
sprintPm.Cmd = new T6UserCmd { ServerTime = 1032, Forwardmove = 0, ButtonBits0 = T6ButtonBits.Sprint };
T6Sprint.Update(sprintPm, hooks);
if ((sprintPs.PmFlags & T6PmFlags.Sprint) != 0 ||
    sprintPs.SprintState.LastSprintEnd != 1032 ||
    sprintPs.SprintState.SprintButtonUpRequired != 1)
    throw new Exception("PM_UpdateSprint must end a sprint when the forward deflection drops");
    // PM_EndSprint records the end time and the button-up requirement.
    var endPs = new T6PlayerState { SprintState = new() };
    var endPm = new T6Pmove { Ps = endPs, Cmd = new T6UserCmd { ServerTime = 2000, ButtonBits0 = T6ButtonBits.Sprint } };
    T6Sprint.End(endPs, endPm);
    if (endPs.SprintState.LastSprintEnd != 2000 ||
        endPs.SprintState.SprintButtonUpRequired != 1 ||
        (endPs.PmFlags & T6PmFlags.Sprint) != 0)
        throw new Exception("PM_EndSprint differs");
    // PM_GetSprintLeft returns the max sprint time when no sprint is active.
    var leftPs = new T6PlayerState
    {
        SprintState = new() { SprintDuration = 4000, LastSprintStart = 0, SprintStartMaxLength = 4000 }
    };
    if (T6Sprint.GetSprintLeft(leftPs, 1100, new T6Pmove { Ps = leftPs }, hooks) != 4000)
        throw new Exception("PM_GetSprintLeft must return the full duration for a fresh sprint");
    // During an active sprint the remaining time is (startMaxLength - gametime) + lastSprintStart.
    var activeLeft = new T6PlayerState
    {
        SprintState = new() { SprintDuration = 4000, LastSprintStart = 1000, SprintStartMaxLength = 4000 }
    };
    if (T6Sprint.GetSprintLeft(activeLeft, 1100, new T6Pmove { Ps = activeLeft }, hooks) != 3900)
        throw new Exception("PM_GetSprintLeft remaining-time computation differs");
    Console.WriteLine("BO2 source-equation movement, command-slice and speed-scale vectors passed");

sealed class RecordingHooks(List<string> calls) : IT6PmoveHooks
{
    public bool OverlayReticleBlocksMove(T6PlayerState ps) => false;
    public bool WeaponAmmoAvailable(T6PlayerState ps) => true;
    public bool WeaponOverheating(T6PlayerState ps) => false;
    public bool IsDualWield(T6PlayerState ps) => false;
    public uint DualWieldWeaponData(T6PlayerState ps) => 0;
    public int AmmoInClip(T6PlayerState ps, uint weaponData) => 1;
    public bool WeaponUnlimitedAmmo(T6PlayerState ps, uint weaponData) => false;
    public bool PlayerDisableWeaponsOnVehicle() => false;
    public bool WeaponFreezeMovementWhenFiring(T6PlayerState ps) => false;
    public bool WeaponOffhandSlotIsEquipment(T6PlayerState ps) => false;
    public void VehicleMove(T6Pmove pm, T6Pml pml) { }
    public bool GametypeCondition(T6Pmove pm) => false;
    public void MeleeChargeUpdate(T6Pmove pm, T6Pml pml) => calls.Add("MeleeChargeUpdate");
    // Called right after PmoveSingle fills pml.msec / pml.frametime.
    public void AdjustAimSpreadScale(T6Pmove pm, T6Pml pml)
    {
        calls.Add("AdjustAimSpreadScale");
        LastMsec = pml.Msec;
        LastFrametime = pml.Frametime;
    }
    public int LastMsec { get; private set; }
    public float LastFrametime { get; private set; }
    public float GetWaterHeight(Vector3 origin)
    {
        calls.Add("GetWaterHeight");
        return -131072f;
    }
    public void GroundTrace(T6Pmove pm, T6Pml pml)
    {
        calls.Add("GroundTrace");
        pml.Walking = Walkable ? 1 : 0;
    }
    public bool Walkable { get; set; } = true;
    public bool CanCrouch(T6Pmove pm) => true;
    public bool CanStand(T6Pmove pm) => true;
    public void UpdateScriptedAnim(T6Pmove pm, T6Pml pml) => calls.Add("UpdateScriptedAnim");
    public void UpdateAimDownSightFlag(T6Pmove pm, T6Pml pml) => calls.Add("UpdateAimDownSightFlag");
    public void UpdateAimDownSightLerp(T6Pmove pm, T6Pml pml) { }
    public void UpdateSpinLerp(T6Pmove pm, T6Pml pml) { }
    public void FlyMove(T6Pmove pm, T6Pml pml) { }
    public void ClipCameraToHeliPatch(T6Pmove pm) { }
    public void WeaponIdle(T6PlayerState ps) { }
    public void WeaponTurret(T6Pmove pm, T6Pml pml) { }
    public void TurretNvgTrigger(T6Pmove pm) { }
    public void VehicleDrive(T6Pmove pm) { }
    public void DtpInterrupt(T6Pmove pm) { }
    public void UpdateVisionAnims(T6Pmove pm, T6Pml pml) => calls.Add("UpdateVisionAnims");
    public void DeadMove(T6PlayerState ps) { }
    public void CheckLadderMove(T6Pmove pm, T6Pml pml) => calls.Add("CheckLadderMove");
    public void WeaponThrustCheck(T6Pmove pm, T6Pml pml) => calls.Add("WeaponThrustCheck");
    public void DtpCheckForEnd(T6Pmove pm) => calls.Add("DtpCheckForEnd");
    public void AirMove(T6Pmove pm, T6Pml pml) => calls.Add("AirMove");
    public void WalkMove(T6Pmove pm, T6Pml pml) => calls.Add("WalkMove");
    public void SwimMove(T6Pmove pm, T6Pml pml) { }
    public void LadderMove(T6Pmove pm, T6Pml pml) { }
    public void UpdatePush(T6Pmove pm) => calls.Add("UpdatePush");
    public void Footsteps(T6Pmove pm, T6Pml pml) => calls.Add("Footsteps");
    public void Weapon(T6Pmove pm, T6Pml pml) => calls.Add("Weapon");
    public void FoliageSounds(T6Pmove pm, T6Pml pml) => calls.Add("FoliageSounds");
    public void FootstepsNotMoving(T6Pmove pm, T6Pml pml, bool p) { }
    public void StepSlideMove(T6Pmove pm, T6Pml pml, uint groundPlane) => calls.Add("StepSlideMove");
    public void MantleCheck(T6Pmove pm, T6Pml pml) => calls.Add("MantleCheck");
    public void MantleMove(T6Pmove pm, T6PlayerState ps, T6Pml pml) { }
    public T6MoveWeaponDef WeaponDef(uint weaponData) => (weaponData & 0xff) == 0
        ? T6MoveWeaponDef.DefaultWeaponMp : throw new InvalidOperationException("test weapon");
    public T6MoveWeaponAttachment WeaponAttachment(uint weaponData, uint index) =>
        throw new InvalidOperationException("test attachment");
    public T6MoveWeaponAttachment DefaultWeaponAttachment() => throw new InvalidOperationException("test attachment");
    public bool IsEntWalkable(T6Pmove pm, int entityNum) => true;
    public int DtpUpdate(T6Pmove pm, T6Pml pml) => 0;
    public void DtpAirMove(T6PlayerState ps, T6Pmove pm) => throw new InvalidOperationException("dtp");
    public float ZombieClientGravityScale(int clientNum) => 1f;
    public float ShellshockMovementScale(int shellshockIndex) => throw new InvalidOperationException("shellshock");
}
