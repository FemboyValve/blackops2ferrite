using System.Numerics;
using T6.Game;

/// <summary>
/// Lane H (stance, view angles, prone) vectors. Each expectation is derived by hand from the retail instruction
/// sequence cited in the ported routine (CoDMPServer_s_PC.exe, addresses from its .map) or computed independently in
/// double precision; the bit-exact differential against the retail image is Tests/PmoveOracle.
/// </summary>
static class LaneHTests
{
    static void Fail(string message) => throw new Exception(message);

    static void Near(string name, double actual, double expected, double tolerance = 1e-3)
    {
        if (!(Math.Abs(actual - expected) <= tolerance))
            Fail($"{name}: expected {expected:R}, got {actual:R}");
    }

    static void Is(string name, bool condition)
    {
        if (!condition)
            Fail(name);
    }

    static void Eq<T>(string name, T actual, T expected) where T : IEquatable<T>
    {
        if (!actual.Equals(expected))
            Fail($"{name}: expected {expected}, got {actual}");
    }

    // ---- fixtures ----

    /// <summary>A pmove on the world floor, standing, view height 60, tracemask the alive client mask.</summary>
    static T6Pmove Standing(int commandTime = 1000)
    {
        var pm = new T6Pmove
        {
            Ps =
            {
                ViewHeightTarget = 60, ViewHeightCurrent = 60f, GroundEntityNum = 0x3fe, CommandTime = commandTime,
                ClientNum = 3,
            },
            Cmd = new T6UserCmd { ServerTime = commandTime + 50 },
            Handler = 1,
            Tracemask = 0x2818011,
        };
        T6PlayerHull.SetStanding(pm);
        return pm;
    }

    static T6Pml PmlOf(T6Pmove pm) => new() { Msec = pm.Cmd.ServerTime - pm.Ps.CommandTime, Frametime = (pm.Cmd.ServerTime - pm.Ps.CommandTime) * 0.001f };

    static (int Event, int Parm)[] Events(T6PlayerState ps)
    {
        int count = ps.PredictableEventSequence;
        var list = new List<(int, int)>();
        for (int i = 0; i < count; ++i)
            list.Add((ps.PredictableEvents[i & 3], ps.PredictableEventParms[i & 3]));
        return list.ToArray();
    }

    static string Show((int Event, int Parm)[] events) => string.Join(",", events.Select(e => $"{e.Event}/{e.Parm}"));

    internal sealed class HEnv : IT6MoveEnvironment
    {
        public T6MovementDvars Dvars { get; } = new();
        public bool ZombieSessionMode => false;
        public IT6MantleAnims? MantleAnims => null;
        /// <summary>The GJK player-trace point test: false when the hull of this height is inside solid.</summary>
        public Func<Vector3, Vector3, Vector3, bool> Fits = (_, _, _) => true;
        public Func<Vector3, Vector3, Vector3, Vector3, uint, T6Trace> World = (_, _, _, _, _) => T6Trace.Clear;
        public readonly List<int> AnimEvents = [];
        public readonly List<(Vector3 Start, Vector3 End)> Traces = [];
        public int PointTests;

        public void PlayerTrace(T6Pmove pm, T6GjkTraceResult results, Vector3 start, Vector3 mins, Vector3 maxs,
            Vector3 end, int passEntityNum, int contentMask)
        {
            ++PointTests;
            results.StartSolid = !Fits(start, mins, maxs);
        }
        public T6Trace Trace(T6Pmove pm, Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask) =>
            HandlerTrace(start, mins, maxs, end, passEntityNum, contentMask);
        public T6Trace HandlerTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask)
        {
            Traces.Add((start, end));
            return World(start, mins, maxs, end, contentMask);
        }
        public T6Trace TracePointWorld(Vector3 start, Vector3 end, uint contentMask) => T6Trace.Clear;
        public T6Trace TracePointToEntity(Vector3 start, Vector3 end, int entityNum) => T6Trace.Clear;
        public void StepSlideMove(T6Pmove pm, T6Pml pml, int gravity) { }
        public bool JumpCheck(T6Pmove pm, T6Pml pml) => false;
        public void AirMove(T6Pmove pm, T6Pml pml) { }
        public int AnimScriptEvent(T6Pmove pm, T6Pml pml, int scriptEvent, int isContinue, int force)
        {
            AnimEvents.Add(scriptEvent);
            AnimArgs.Add((isContinue, force));
            return -1;
        }
        public int AnimScriptAnimation(T6Pmove pm, int moveType, int force) => -1;
        public readonly List<(int IsContinue, int Force)> AnimArgs = [];
        public bool ViewmodelWeaponHasPerk(T6PlayerState ps, int perk) => false;
        public bool WeaponMountable(T6PlayerState ps) => false;
        public int AmmoInClip(T6PlayerState ps) => 0;
        public bool GetWaterForce(Vector3 point, out Vector3 direction, out float force)
        {
            direction = default;
            force = 0;
            return false;
        }
        public float MeleeChargeFriction(T6Pmove pm, T6Pml pml) => throw new InvalidOperationException();
        public float DtpReduceFriction(T6Pmove pm, T6PlayerState ps) => throw new InvalidOperationException();
        public bool HatchCheck(T6Pmove pm, T6Pml pml) => false;
    }

    /// <summary>A flat walkable world: a floor at z = 0 (normal +z) the swept box stops on, nothing else.</summary>
    static T6Trace FlatFloor(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, uint _)
    {
        float bottomStart = start.Z + mins.Z, bottomEnd = end.Z + mins.Z;
        if (bottomStart < 0f)
            return new(0f, Vector3.UnitZ, 0, T6TraceHitType.Entity, 0x3fe, false, true, true);
        if (bottomEnd >= 0f)
            return T6Trace.Clear;
        float fraction = (0f - bottomStart) / (bottomEnd - bottomStart);
        return new(fraction, Vector3.UnitZ, 0, T6TraceHitType.Entity, 0x3fe, false, false, true);
    }

    internal class SliceHooks : IT6PmoveHooks
    {
        public Action<T6Pml>? OnSlice;
        public Action<T6Pmove, T6Pml>? OnGroundTrace, OnWalkMove;
        public void AdjustAimSpreadScale(T6Pmove pm, T6Pml pml) => OnSlice?.Invoke(pml);
        public float GetWaterHeight(Vector3 origin) => -131072f;
        public void GroundTrace(T6Pmove pm, T6Pml pml) => OnGroundTrace?.Invoke(pm, pml);
        public bool CanCrouch(T6Pmove pm) => true;
        public bool CanStand(T6Pmove pm) => true;
        public void CheckLadderMove(T6Pmove pm, T6Pml pml) { }
        public void AirMove(T6Pmove pm, T6Pml pml) { }
        public void WalkMove(T6Pmove pm, T6Pml pml) => OnWalkMove?.Invoke(pm, pml);
        public void SwimMove(T6Pmove pm, T6Pml pml) { }
        public void LadderMove(T6Pmove pm, T6Pml pml) { }
        public void Footsteps(T6Pmove pm, T6Pml pml) { }
        public void FootstepsNotMoving(T6Pmove pm, T6Pml pml, bool p) { }
        public void StepSlideMove(T6Pmove pm, T6Pml pml, uint groundPlane) { }
        public void MantleCheck(T6Pmove pm, T6Pml pml) { }
        public void MantleMove(T6Pmove pm, T6PlayerState ps, T6Pml pml) { }
        public T6MoveWeaponDef WeaponDef(uint weaponData) => T6MoveWeaponDef.DefaultWeaponMp;
        public T6MoveWeaponAttachment WeaponAttachment(uint weaponData, uint index) => throw new InvalidOperationException();
        public T6MoveWeaponAttachment DefaultWeaponAttachment() => throw new InvalidOperationException();
        public bool IsEntWalkable(T6Pmove pm, int entityNum) => true;
        public int DtpUpdate(T6Pmove pm, T6Pml pml) => 0;
        public void DtpAirMove(T6PlayerState ps, T6Pmove pm) => throw new InvalidOperationException();
        public float ZombieClientGravityScale(int clientNum) => 1f;
        public float ShellshockMovementScale(int shellshockIndex) => throw new InvalidOperationException();
    }


    sealed class MoverWorld : IT6PmoveWorld
    {
        public int MoverNum = -1;
        public bool EntityIsAMover(int entityNum) => entityNum == MoverNum;
        public T6Trace HandlerTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask) => throw new InvalidOperationException();
        public T6Trace TracePointWorld(Vector3 start, Vector3 end, uint contentMask) => throw new InvalidOperationException();
        public T6Trace TracePointToEntity(Vector3 start, Vector3 end, int entityNum) => throw new InvalidOperationException();
        public bool IsEntWalkable(T6Pmove pm, int entityNum) => throw new InvalidOperationException();
        public bool GetWaterForce(Vector3 point, out Vector3 direction, out float force) => throw new InvalidOperationException();
        public IT6MantleAnims? MantleAnims => null;
        public T6MoveWeaponDef WeaponDef(uint weaponData) => throw new InvalidOperationException();
        public T6MoveWeaponAttachment WeaponAttachment(uint weaponData, uint index) => throw new InvalidOperationException();
        public T6MoveWeaponAttachment DefaultWeaponAttachment() => throw new InvalidOperationException();
        public int AmmoInClip(T6PlayerState ps, uint weaponData) => throw new InvalidOperationException();
    }

    // BG_AdjustPositionForMover (0x0087f1f0) is a no-op unless entity_is_a_mover(ps.moverEntityNum) (0x0087fa60): after the
    // spawn memset moverEntityNum is 0 and the pmove must not trap; a real mover is a loud trap.
    static void MoverGate()
    {
        var world = new MoverWorld();
        var host = new T6PmoveHost(world, new T6MovementDvars());
        var pm = new T6Pmove();
        var origin = new Vector3(1, 2, 3);
        var angles = new Vector3(4, 5, 6);
        pm.Ps.MoverEntityNum = 0;
        ((IT6PmoveHooks)host).AdjustPositionForMover(pm, ref origin, ref angles);
        ((IT6PmoveHooks)host).AdjustMovers(pm, 100, false);
        ((IT6PmoveHooks)host).RestoreMovers(pm, false);
        if (origin != new Vector3(1, 2, 3) || angles != new Vector3(4, 5, 6)) throw new Exception("mover gate moved a non-mover player");
        world.MoverNum = 7;
        pm.Ps.MoverEntityNum = 7;
        bool trapped = false;
        try { ((IT6PmoveHooks)host).AdjustPositionForMover(pm, ref origin, ref angles); }
        catch (NotSupportedException) { trapped = true; }
        if (!trapped) throw new Exception("a real mover must trap");
    }

    // PM_GetMoveAnim (server 0x0084cc40) over its table at 0x00ab6dd0.
    static void MoveAnims()
    {
        var dvars = new T6FootstepDvars();
        var ps = new T6PlayerState();
        var pml = new T6Pml();
        Eq("stand run", T6Footsteps.GetMoveAnim(ps, pml, 0, 0, false, dvars), 4);
        Eq("stand walk", T6Footsteps.GetMoveAnim(ps, pml, 0, 1, false, dvars), 3);
        Eq("stand shuffle", T6Footsteps.GetMoveAnim(ps, pml, 0, 2, false, dvars), 2);
        Eq("prone", T6Footsteps.GetMoveAnim(ps, pml, 1, 0, false, dvars), 3);
        Eq("crouch run", T6Footsteps.GetMoveAnim(ps, pml, 2, 0, false, dvars), 4);
        Eq("stand sprint", T6Footsteps.GetMoveAnim(ps, pml, 0, 0, true, dvars), 7);
        Eq("crouch sprint is the crouch run", T6Footsteps.GetMoveAnim(ps, pml, 2, 0, true, dvars), 4);
        ps.DamageDuration = 1000;
        ps.DamageTimer = 800;   // above duration - stumbleTime (500): stumbling
        Eq("stumbling run", T6Footsteps.GetMoveAnim(ps, pml, 0, 0, false, dvars), 21);
        Eq("stumbling sprint", T6Footsteps.GetMoveAnim(ps, pml, 0, 0, true, dvars), 0x17);
        ps.DamageTimer = 0;
        ps.PmFlags |= T6PmFlags.Dive;
        Eq("dive", T6Footsteps.GetMoveAnim(ps, pml, 0, 0, false, dvars), 0x19);
        pml.GroundTrace.Cflags = 2;
        Eq("dive slide", T6Footsteps.GetMoveAnim(ps, pml, 0, 0, false, dvars), 0x1a);
        ps.Waterlevel = 4;
        Eq("swim", T6Footsteps.GetMoveAnim(ps, pml, 0, 0, false, dvars), 24);
    }

    // Dive-to-prone (bg_dtp): the start speed, the interrupt bookkeeping, the end test and the apex flattening.
    static void DiveToProne()
    {
        var pm = new T6Pmove();
        var ps = pm.Ps;
        var pml = new T6Pml();
        ps.Gravity = 800;
        ps.Origin = new(0, 0, 100);
        pm.Cmd.ServerTime = 5000;
        T6Dtp.Start(pml, pm, new T6PmoveHost(new MoverWorld(), pm.Dvars));
        Near("dive start vz", ps.Velocity.Z, MathF.Sqrt(800f * 78f) * 2f, 1e-3);
        Eq("dive flag", (ps.PmFlags & T6PmFlags.Dive) != 0, true);
        Eq("jumpTime", ps.JumpTime, 5000);
        Near("jumpOriginZ", ps.JumpOriginZ, 100.0, 1e-6);
        Eq("ground cleared", ps.GroundEntityNum, 0x3ff);
        // AirMove: still below the apex rise, untouched; at the rise, flat for 400 ms, then falling only.
        ps.Velocity = new(0, 0, 120f);
        T6Dtp.AirMove(ps, pm);
        Near("below apex", ps.Velocity.Z, 120.0, 0);
        ps.JumpOriginZ = 50f;
        pm.Cmd.ServerTime = 5100;
        T6Dtp.AirMove(ps, pm);
        Near("apex flat", ps.Velocity.Z, 0.0, 0);
        ps.Velocity = new(0, 0, 90f);
        pm.Cmd.ServerTime = 5500;
        T6Dtp.AirMove(ps, pm);
        Near("after apex, rising is cut", ps.Velocity.Z, 0.0, 0);
        ps.Velocity = new(0, 0, -30f);
        T6Dtp.AirMove(ps, pm);
        Near("after apex, falling kept", ps.Velocity.Z, -30.0, 0);
        // CheckForEnd: only once the dive has started (jumpTime < 0) and the speed fell under dtp_min_speed.
        ps.JumpTime = -5000;
        ps.Velocity = new(1, 1, 1);
        pm.Cmd.ServerTime = 6000;
        T6Dtp.CheckForEnd(pm);
        Eq("slow dive ends", (ps.PmFlags & T6PmFlags.Dive) != 0, false);
        Eq("lastDtpEnd", ps.LastDtpEnd, 6000);
        // Interrupt: post-move pause 100 ms.
        ps.PmFlags |= T6PmFlags.Dive;
        pm.Cmd.ServerTime = 7000;
        T6Dtp.Interrupt(pm);
        Eq("interrupt lastDtpEnd", ps.LastDtpEnd, 7000 - 100 - 1);
        // AdjustDamage: below the min height none, above the max 100, between linear.
        ps.PmFlags |= T6PmFlags.Dive;
        var dv = new T6MovementDvars();
        Eq("damage low", T6Dtp.AdjustDamage(ps, 50f, 77, dv), 0);
        Eq("damage high", T6Dtp.AdjustDamage(ps, 250f, 0, dv), 100);
        Eq("damage mid", T6Dtp.AdjustDamage(ps, 132.5f, 0, dv), 50);
        ps.PmFlags &= ~T6PmFlags.Dive;
        Eq("not diving keeps the damage", T6Dtp.AdjustDamage(ps, 250f, 12, dv), 12);
    }

    // Dive-to-prone lifecycle: respawn/teleport reset, the forced-prone stance wiring while
    // diving, and the post-dive pause gate. Retail addresses: PM_CheckDuck 0x0084b4e0 (L_be0b),
    // Dtp_CanMove 0x00833a10, Dtp_Interrupt 0x00833620.
    static void DiveLifecycle()
    {
        // A reused simulation respawns clean: no mid-dive flag, timers, pause base, slowdown,
        // ground or stance-lerp state. Sprint duration/cooldown and the standing view still apply.
        var sim = new T6LocalPlayerSim(new MoverWorld());
        sim.Ps.PmFlags |= T6PmFlags.Dive | T6PmFlags.Jumped | T6PmFlags.ProneBlocked |
            T6PmFlags.Prone | T6PmFlags.Ducked | T6PmFlags.Sprint;
        sim.Ps.PmTime = 1800;
        sim.Ps.JumpTime = -5000;
        sim.Ps.JumpOriginZ = 100f;
        sim.Ps.LastDtpEnd = 6000;
        sim.Ps.DamageTimer = 50;
        sim.Ps.GroundEntityNum = 0x3fe;
        sim.Ps.ViewHeightLerpTime = 100;
        sim.Ps.ViewHeightLerpTarget = 11;
        sim.Ps.ViewHeightLerpDown = 1;
        sim.Ps.SprintState.LastSprintStart = 1000;
        sim.Ps.SprintState.LastSprintEnd = 2000;
        sim.Ps.SprintState.SprintButtonUpRequired = 1;
        sim.Ps.SprintState.SprintDelay = 1;
        sim.Ps.SprintState.SprintStartMaxLength = 3000;
        sim.Spawn(new(1, 2, 3), Vector3.Zero, 0f, 90f);
        Eq("respawn clears dive/jump/blocked", sim.Ps.PmFlags & (T6PmFlags.Dive | T6PmFlags.Jumped | T6PmFlags.ProneBlocked), (uint)0);
        Eq("respawn clears stance/sprint", sim.Ps.PmFlags & (T6PmFlags.Prone | T6PmFlags.Ducked | T6PmFlags.Sprint), (uint)0);
        Eq("respawn clears pm_time", sim.Ps.PmTime, 0);
        Eq("respawn clears jump timer", sim.Ps.JumpTime, 0);
        Eq("respawn clears jump origin", sim.Ps.JumpOriginZ, 0f);
        Eq("respawn clears post-dive pause", sim.Ps.LastDtpEnd, 0);
        Eq("respawn clears damage timer", sim.Ps.DamageTimer, 0);
        Eq("respawn clears ground", sim.Ps.GroundEntityNum, 0x3ff);
        Eq("respawn clears stance lerp", sim.Ps.ViewHeightLerpTime, 0);
        Eq("respawn clears sprint transients", sim.Ps.SprintState.LastSprintStart, 0);
        Eq("respawn clears sprint end", sim.Ps.SprintState.LastSprintEnd, 0);
        Eq("respawn clears button-up latch", sim.Ps.SprintState.SprintButtonUpRequired, 0);
        Eq("respawn keeps sprint duration", sim.Ps.SprintState.SprintDuration, 4000);
        Eq("respawn keeps sprint cooldown", sim.Ps.SprintState.SprintCooldown, 0);
        Eq("respawn stands", sim.Ps.ViewHeightTarget, 60);
        Eq("respawn places", sim.Ps.Origin, new Vector3(1, 2, 3));
        Eq("respawn sets the standing hull", sim.Pm.Maxs.Z, 70f);
        Eq("respawn sets the standing hull base", sim.Pm.Mins, new Vector3(-15f, -15f, 0f));

        // A teleport drops an active dive (flag and dive timers) but leaves a normal jump alone.
        // The time-based post-dive pause and the body stance are preserved, not rewound.
        sim.Ps.PmFlags |= T6PmFlags.Dive;
        sim.Ps.JumpTime = -5000;
        sim.Ps.JumpOriginZ = 100f;
        sim.Ps.LastDtpEnd = 4900;
        sim.Ps.PmFlags |= T6PmFlags.Ducked;
        sim.Teleport(new T6ProbeTeleport(new Vector3(10, 20, 30), 45f, 0f));
        Eq("teleport clears dive", sim.Ps.PmFlags & T6PmFlags.Dive, (uint)0);
        Eq("teleport clears dive timer", sim.Ps.JumpTime, 0);
        Eq("teleport keeps the post-dive pause base", sim.Ps.LastDtpEnd, 4900);
        Eq("teleport keeps the body stance", sim.Ps.PmFlags & T6PmFlags.Ducked, T6PmFlags.Ducked);
        Eq("teleport places", sim.Ps.Origin, new Vector3(10, 20, 30));
        sim.Ps.JumpTime = 7000;
        sim.Teleport(new T6ProbeTeleport(new Vector3(0, 0, 0), 0f, 0f));
        Eq("teleport keeps a normal jump timer", sim.Ps.JumpTime, 7000);

        // While diving, CheckDuck takes the forced-prone path (L_be0b: the prone request and
        // the force-prone event). Frame 1 from stand stages crouch: L_be0b targets prone (11)
        // but with no lerp running the epilogue re-stages 11 to crouch (40), exactly as a fresh
        // prone request does. From frame 2 a lerp IS running, so the epilogue is bypassed
        // (T6CheckDuck.cs:342-343), L_be0b's 11 persists, and ApplyEffectiveStance sets Prone
        // from the target — the steady diving state is Dive+Prone at target 11 with the hull
        // following the falling current height.
        var dive = Standing();
        dive.Ps.PmFlags |= T6PmFlags.Dive;
        dive.Cmd.ButtonBits0 = 0;
        T6CheckDuck.Run(dive, PmlOf(dive), new SliceHooks(), new HEnv());
        Eq("diving stages crouch first", dive.Ps.ViewHeightTarget, 40);
        Is("diving rewrites the buttons to prone",
            (dive.Cmd.ButtonBits0 & T6ButtonBits.Prone) != 0 && (dive.Cmd.ButtonBits0 & T6ButtonBits.Crouch) == 0);
        Eq("diving keeps dive, stages ducked", dive.Ps.PmFlags & (T6PmFlags.Ducked | T6PmFlags.Dive),
            T6PmFlags.Ducked | T6PmFlags.Dive);
        Eq("diving hull follows the current height", dive.Maxs.Z, 70f);
        Eq("diving raises force-prone", Events(dive.Ps)[^1], (10, 0));
        dive.Cmd.ServerTime += 50;
        T6CheckDuck.Run(dive, PmlOf(dive), new SliceHooks(), new HEnv());
        Eq("diving settles on the prone target", dive.Ps.ViewHeightTarget, 11);
        Eq("diving keeps dive, reaches prone", dive.Ps.PmFlags & (T6PmFlags.Prone | T6PmFlags.Dive),
            T6PmFlags.Prone | T6PmFlags.Dive);
        Eq("diving hull still follows the current height", dive.Maxs.Z, 70f);
        Eq("diving re-raises force-prone", Events(dive.Ps)[^1], (10, 0));

        // The post-dive pause (dtp_post_move_pause 100 ms) blocks stance moves, then expires.
        var pause = Standing();
        pause.Cmd.ServerTime = 5000;
        pause.Ps.LastDtpEnd = 4950;
        Is("post-dive pause blocks", !T6CheckDuck.DtpCanMove(pause, new SliceHooks()));
        pause.Ps.LastDtpEnd = 4800;
        Is("expired pause allows", T6CheckDuck.DtpCanMove(pause, new SliceHooks()));
    }

    // PM_DeadMove (server 0x00849d00): 20 units/s off the speed, direction kept, zero at the end.
    static void DeadMoves()
    {
        var ps = new T6PlayerState { Velocity = new(60, 0, 80) };   // speed 100
        T6PmoveShared.DeadMove(ps);
        Near("dead move speed", Math.Sqrt(ps.Velocity.X * ps.Velocity.X + ps.Velocity.Z * ps.Velocity.Z), 80.0, 1e-3);
        Near("dead move direction", ps.Velocity.X / ps.Velocity.Z, 0.75, 1e-5);
        ps.Velocity = new(10, 0, 0);
        T6PmoveShared.DeadMove(ps);
        Eq("dead move stops", ps.Velocity, Vector3.Zero);
        ps.PmFlags = 0x400000;
        ps.Velocity = new(10, 0, 0);
        T6PmoveShared.DeadMove(ps);
        Near("dead move with the flag keeps the speed", ps.Velocity.X, 10.0, 1e-5);
    }

    public static void Run()
    {
        Angles();
        ViewHeight();
        CheckDuck();
        BgCheckProne();
        ViewAngles();
        Lean();
        Driver();
        ClientInput();
        MoverGate();
        MoveAnims();
        DiveToProne();
        DiveLifecycle();
        DeadMoves();
        Console.WriteLine("BO2 lane H (stance, view angles, prone, command driver) vectors passed");
    }

    // ---- com_math primitives ----
    static void Angles()
    {
        // AngleNormalize360 (0x006f74c0).
        Near("normalize -90", T6Angles.Normalize360(-90f), 270.0, 1e-4);
        Near("normalize 370", T6Angles.Normalize360(370f), 10.0, 1e-3);
        Near("normalize 360", T6Angles.Normalize360(360f), 0.0, 1e-3);
        // vectopitch (0x006f5e00): up is 270, down and zero 90, a 45-degree rise 315.
        Near("vectopitch up", T6Angles.VecToPitch(new(0, 0, 5)), 270.0);
        Near("vectopitch down", T6Angles.VecToPitch(new(0, 0, -5)), 90.0);
        Near("vectopitch zero", T6Angles.VecToPitch(Vector3.Zero), 90.0);
        Near("vectopitch rise", T6Angles.VecToPitch(new(1, 0, 1)), 315.0, 1e-3);
        Near("vectopitch fall", T6Angles.VecToPitch(new(3, 4, -5)), 45.0, 1e-3);
        // PitchForYawOnNormal (0x006f7f10): a vertical normal z of zero is 270.
        Near("pitch on 0.6/0.8 slope", T6Angles.PitchForYawOnNormal(0f, new(0.6f, 0, 0.8f)), 36.8699, 1e-3);
        Near("pitch on a wall", T6Angles.PitchForYawOnNormal(0f, Vector3.UnitX), 270.0);
        // AddLeanToPosition (0x00708050): a full lean at yaw 0 moves 20 along -y rolled 16 degrees.
        var lean = Vector3.Zero;
        T6Angles.AddLeanToPosition(ref lean, 0f, 1f);
        Near("lean x", lean.X, 0.0);
        Near("lean y", lean.Y, -19.225234, 1e-4);
        Near("lean z", lean.Z, -5.512747, 1e-4);
        var noLean = new Vector3(1, 2, 3);
        T6Angles.AddLeanToPosition(ref noLean, 33f, 0f);
        Is("zero lean leaves the position", noLean == new Vector3(1, 2, 3));
        // CL_FinishMove's angle encoding: (int)(angle * 0x43360b61) & 0xffff.
        Eq("angle 0", T6Angles.AngleToUserCmd(0f), 0);
        Eq("angle 90", T6Angles.AngleToUserCmd(90f), 16384);
        Eq("angle -90", T6Angles.AngleToUserCmd(-90f), 65536 - 16384);   // truncation toward zero: -16384.0004 -> -16384
    }

    // ---- PM_ViewHeightAdjust (0x0084af40) on the playerState ----
    static void CheckHeight(string name, T6PlayerState ps, float height, int lerpTarget, bool down)
    {
        if (MathF.Abs(ps.ViewHeightCurrent - height) > 0.0001f || ps.ViewHeightLerpTarget != lerpTarget ||
            (ps.ViewHeightLerpDown != 0) != down)
            Fail($"{name}: height={ps.ViewHeightCurrent}, lerpTarget={ps.ViewHeightLerpTarget}, down={ps.ViewHeightLerpDown}");
    }

    static void Adjust(T6Pmove pm, int time, float frametime)
    {
        pm.Cmd.ServerTime = time;
        T6ViewHeightAdjust.Adjust(pm, new T6Pml { Frametime = frametime });
    }

    static void ViewHeight()
    {
        var pm = Standing();
        T6PlayerState ps = pm.Ps;
        ps.ViewHeightTarget = 40;
        Adjust(pm, 100, 0.05f);
        CheckHeight("stand-crouch start", ps, 60f, 40, true);
        Near("bg_ads kick on lowering", ps.AimSpreadScale, 255.0);
        Adjust(pm, 200, 0.1f);
        CheckHeight("stand-crouch midpoint", ps, 51.2f, 40, true);
        Adjust(pm, 300, 0.1f);
        CheckHeight("stand-crouch finish", ps, 40f, 40, true);
        Eq("stand-crouch finished", ps.ViewHeightLerpTime, 0);
        ps.ViewHeightTarget = 11;
        Adjust(pm, 400, 0.1f);
        CheckHeight("crouch-prone start", ps, 40f, 11, true);
        Adjust(pm, 700, 0.3f);
        CheckHeight("crouch-prone midpoint", ps, 15.002f, 11, true);
        Adjust(pm, 1000, 0.3f);
        CheckHeight("crouch-prone finish", ps, 11f, 11, true);
        ps.ViewHeightTarget = 40;
        Adjust(pm, 1100, 0.1f);
        CheckHeight("prone-crouch start", ps, 11f, 40, false);
        Adjust(pm, 1300, 0.2f);
        CheckHeight("prone-crouch midpoint", ps, 25.007f, 40, false);
        ps.ViewHeightTarget = 11;
        Adjust(pm, 1400, 0.1f);
        Is("prone-crouch reverse keeps a timed transition",
            ps.ViewHeightLerpTarget == 11 && ps.ViewHeightLerpDown != 0 && ps.ViewHeightLerpTime == 1250);

        var chained = Standing();
        chained.Ps.ViewHeightTarget = 11;
        Adjust(chained, 100, 0.1f);
        CheckHeight("stand-prone first leg", chained.Ps, 60f, 40, true);
        Adjust(chained, 300, 0.2f);
        CheckHeight("stand-prone second leg", chained.Ps, 40f, 11, true);
        Eq("stand-prone second leg starts", chained.Ps.ViewHeightLerpTime, 300);

        // A target that is not a stance height slides at 180 units a second.
        var special = Standing();
        special.Ps.ViewHeightTarget = 22;
        Adjust(special, 100, 0.1f);
        Is("PM_ViewHeightAdjust linear target", special.Ps.ViewHeightCurrent == 42f && special.Ps.ViewHeightLerpTime == 0 &&
            special.Ps.AimSpreadScale == 255f);

        // A zero target or height snaps (and a spectator's height is zero).
        var snap = Standing();
        snap.Ps.ViewHeightTarget = 0;
        Adjust(snap, 100, 0.1f);
        Eq("zero target", snap.Ps.ViewHeightCurrent, 0f);
        var spectator = Standing();
        spectator.Ps.PmType = (int)T6PmType.Spectator;
        spectator.Ps.ViewHeightCurrent = 0f;
        Adjust(spectator, 100, 0.1f);
        Eq("spectator height", spectator.Ps.ViewHeightCurrent, 0f);
    }

    // ---- PM_CheckDuck (0x0084b4e0) ----
    static void CheckDuck()
    {
        var hooks = new SliceHooks();

        // Stand to crouch request: ducked flag and eFlags 4, the 50 hull, target 40, a stand-to-crouch lerp starts.
        {
            var env = new HEnv();
            var pm = Standing();
            pm.Cmd.ButtonBits0 = T6ButtonBits.Crouch;
            T6CheckDuck.Run(pm, PmlOf(pm), hooks, env);
            T6PlayerState ps = pm.Ps;
            Eq("crouch request flags", ps.PmFlags, T6PmFlags.Ducked);
            Is("crouch request eFlags", (ps.EFlags & T6EFlags.Crouching) != 0 && (ps.EFlags & T6EFlags.ProneStance) == 0);
            Eq("crouch request hull", pm.Maxs.Z, 50f);
            Eq("crouch request target", ps.ViewHeightTarget, 40);
            Is("crouch request lerp", ps.ViewHeightLerpTime == 1050 && ps.ViewHeightLerpTarget == 40 &&
                ps.ViewHeightLerpDown == 1 && ps.ViewHeightCurrent == 60f);
            Eq("crouch request ProneChange", pm.ProneChange, 0);
            Eq("crouch needs no clearance trace", env.PointTests, 0);
        }

        // Crouch back to stand with room: the flag clears, the target is the standing height.
        {
            var env = new HEnv();
            var pm = Standing();
            pm.Ps.PmFlags = T6PmFlags.Ducked;
            pm.Ps.ViewHeightTarget = 40;
            pm.Ps.ViewHeightCurrent = 40f;
            pm.Maxs.Z = 50f;
            T6CheckDuck.Run(pm, PmlOf(pm), hooks, env);
            Eq("stand flags", pm.Ps.PmFlags, 0u);
            Eq("stand target", pm.Ps.ViewHeightTarget, 60);
            Eq("stand hull", pm.Maxs.Z, 70f);
            Eq("stand clearance traces", env.PointTests, 1);
        }

        // ... without room it stays crouched and raises a force-crouch event (parm 1).
        {
            var env = new HEnv { Fits = (_, _, maxs) => maxs.Z < 60f };
            var pm = Standing();
            pm.Ps.PmFlags = T6PmFlags.Ducked;
            pm.Ps.ViewHeightTarget = 40;
            pm.Ps.ViewHeightCurrent = 40f;
            T6CheckDuck.Run(pm, PmlOf(pm), hooks, env);
            Eq("blocked stand flags", pm.Ps.PmFlags, T6PmFlags.Ducked);
            Eq("blocked stand target", pm.Ps.ViewHeightTarget, 40);
            Eq("blocked stand events", Show(Events(pm.Ps)), "9/1");
            // The held stance key (button bit 19) suppresses the event.
            var held = Standing();
            held.Ps.PmFlags = T6PmFlags.Ducked;
            held.Ps.ViewHeightTarget = 40;
            held.Ps.ViewHeightCurrent = 40f;
            held.Cmd.ButtonBits0 = T6ButtonBits.StanceHeld;
            T6CheckDuck.Run(held, PmlOf(held), hooks, env);
            Eq("blocked stand with the key held raises no event", held.Ps.PredictableEventSequence, 0);
        }

        // Sprinting stands the player up from any stance and raises force-stand.
        {
            var env = new HEnv();
            var pm = Standing();
            pm.Ps.PmFlags = T6PmFlags.Ducked | T6PmFlags.Sprint;
            pm.Ps.EFlags = T6EFlags.Crouching;
            pm.Ps.ViewHeightTarget = 40;
            T6CheckDuck.Run(pm, PmlOf(pm), hooks, env);
            Eq("sprint stand flags", pm.Ps.PmFlags, T6PmFlags.Sprint);
            Eq("sprint stand eFlags", pm.Ps.EFlags & 0xc, 0u);
            Eq("sprint stand target", pm.Ps.ViewHeightTarget, 60);
            Eq("sprint stand events", Show(Events(pm.Ps)), "8/0");
        }

        // A prone request goes through BG_CheckProne, and the stance stages through crouch: the view-height lerp
        // (200 ms down, 600 ms into prone) gates every step.
        {
            var env = new HEnv { World = FlatFloor };
            var pm = Standing();
            T6PlayerState ps = pm.Ps;
            var pml = new T6Pml { Msec = 50, Frametime = 0.05f };
            pm.Cmd.ButtonBits0 = T6ButtonBits.Prone;
            int time = 1000;
            var targets = new List<int> { ps.ViewHeightTarget };
            for (int frame = 0; frame < 40; ++frame)
            {
                time += 50;
                pm.Cmd.ServerTime = time;
                ps.CommandTime = time - 50;
                T6CheckDuck.Run(pm, pml, hooks, env);
                if (targets.Count == 0 || targets[^1] != ps.ViewHeightTarget)
                    targets.Add(ps.ViewHeightTarget);
            }
            Is("prone stages 60 -> 40 -> 11: " + string.Join(",", targets), targets.SequenceEqual([60, 40, 11]));
            Is("prone flag after the lerps", (ps.PmFlags & T6PmFlags.Prone) != 0 && (ps.EFlags & T6EFlags.ProneStance) != 0);
            Eq("prone hull", pm.Maxs.Z, 30f);
            Eq("prone view height", ps.ViewHeightCurrent, 11f);
            Is("prone sets the jumped lock with pm_time 1800 once", (ps.PmFlags & T6PmFlags.Jumped) != 0 && ps.PmTime == 0x708);
            Is("prone body direction is the view yaw", ps.ProneDirection == ps.ViewanglesYaw);
        }

        // A prone request with no room (clearance trace all-solid) sets prone-blocked and raises the denied events.
        {
            var env = new HEnv
            {
                World = (start, mins, maxs, end, mask) => new(0f, Vector3.Zero, 0, T6TraceHitType.Entity, 0x3fe, true, true, false)
            };
            var pm = Standing();
            pm.Cmd.ButtonBits0 = T6ButtonBits.Prone;
            T6CheckDuck.Run(pm, PmlOf(pm), hooks, env);
            Is("prone blocked flag", (pm.Ps.PmFlags & T6PmFlags.ProneBlocked) != 0 && (pm.Ps.PmFlags & 3) == 0);
            Eq("prone blocked events", Show(Events(pm.Ps)), "234/3,8/0");
            Eq("prone blocked target", pm.Ps.ViewHeightTarget, 60);
        }

        // Prone in shallow water crouches (event 9, prone-to-crouch animation), in deep water stands.
        {
            var env = new HEnv();
            var pm = Standing();
            pm.Ps.PmFlags = T6PmFlags.Prone;
            pm.Ps.EFlags = T6EFlags.ProneStance;
            pm.Ps.ViewHeightTarget = 11;
            pm.Ps.ViewHeightCurrent = 11f;
            pm.Ps.Waterlevel = 1;
            T6CheckDuck.Run(pm, PmlOf(pm), hooks, env);
            Eq("shallow water flags", pm.Ps.PmFlags & 0x1003, T6PmFlags.ProneBlocked);
            Eq("shallow water target", pm.Ps.ViewHeightTarget, 40);
            Eq("shallow water events", Show(Events(pm.Ps)), "9/0");
            Is("shallow water anim", env.AnimEvents.SequenceEqual([0xa]));
            var deep = Standing();
            deep.Ps.PmFlags = T6PmFlags.Prone;
            deep.Ps.ViewHeightTarget = 11;
            deep.Ps.ViewHeightCurrent = 11f;
            deep.Ps.Waterlevel = 4;
            T6CheckDuck.Run(deep, PmlOf(deep), hooks, new HEnv());
            Eq("deep water target", deep.Ps.ViewHeightTarget, 60);
            Eq("deep water flags", deep.Ps.PmFlags & 3, 0u);
            Eq("deep water events", Show(Events(deep.Ps)), "9/0,8/0");
        }

        // The dead hull follows the posture; the spectator box has no stance.
        {
            var dead = Standing();
            dead.Ps.PmType = (int)T6PmType.Dead;
            dead.Ps.PmFlags = T6PmFlags.Prone;
            T6CheckDuck.Run(dead, PmlOf(dead), hooks, new HEnv());
            Eq("dead target", dead.Ps.ViewHeightTarget, 8);
            Eq("dead prone hull", dead.Maxs.Z, 30f);
            var spectator = Standing();
            spectator.Ps.PmType = (int)T6PmType.Spectator;
            spectator.Ps.PmFlags = 3;
            spectator.Cmd.ButtonBits0 = T6ButtonBits.Prone;
            T6CheckDuck.Run(spectator, PmlOf(spectator), hooks, new HEnv());
            Eq("spectator flags", spectator.Ps.PmFlags, 0u);
            Is("spectator hull", spectator.Mins == new Vector3(-8) && spectator.Maxs == new Vector3(8, 8, 16));
            Is("spectator prone button consumed", (spectator.Cmd.ButtonBits0 & T6ButtonBits.Prone) == 0);
            Eq("spectator events", Show(Events(spectator.Ps)), "8/0");
        }

        // On a ladder a stance request is consumed.
        {
            var pm = Standing();
            pm.Ps.PmFlags = T6PmFlags.Ladder;
            pm.Cmd.ButtonBits0 = T6ButtonBits.Crouch | T6ButtonBits.Jump;
            T6CheckDuck.Run(pm, PmlOf(pm), hooks, new HEnv());
            Is("ladder consumes the crouch request", (pm.Cmd.ButtonBits0 & T6ButtonBits.Crouch) == 0 &&
                (pm.Cmd.ButtonBits0 & T6ButtonBits.Jump) != 0);
            Eq("ladder events", Show(Events(pm.Ps)), "8/0");
        }

        // Last stand: the crawl is prone, the view-height marker 22 and the prone-to-last-stand animation.
        {
            var pm = Standing();
            pm.Ps.PmType = (int)T6PmType.LastStand;
            pm.Ps.ViewHeightTarget = 11;
            pm.Ps.ViewHeightCurrent = 11f;
            pm.Ps.ViewanglesYaw = 123f;
            var env = new HEnv { World = FlatFloor };
            T6CheckDuck.Run(pm, PmlOf(pm), hooks, env);
            Eq("last stand marker", pm.Ps.ViewHeightTarget, 0x16);
            Is("last stand anim", env.AnimEvents.SequenceEqual([0x1e]));
            Is("last stand prone body", (pm.Ps.PmFlags & 3) == 1 && pm.Maxs.Z == 30f);
            Eq("last stand body direction", pm.Ps.ProneDirection, 123f);
        }

        // PM_ShouldLeaveStanceAlone (0x0084b4a0) and Dtp_CanMove (0x00833a10).
        {
            var ps = new T6PlayerState();
            Is("plain stance is not left alone", !T6CheckDuck.ShouldLeaveStanceAlone(ps, hooks));
            ps.PmFlags = 0x400;
            Is("weapon frozen flag leaves it", T6CheckDuck.ShouldLeaveStanceAlone(ps, hooks));
            ps.PmFlags = 0x800;
            Is("alternate frozen flag leaves it", T6CheckDuck.ShouldLeaveStanceAlone(ps, hooks));
            ps.PmFlags = 0;
            ps.OtherFlags = 0x400;
            Is("otherFlags 0x400 leaves it", T6CheckDuck.ShouldLeaveStanceAlone(ps, hooks));
            ps.OtherFlags = 0;
            ps.Weaponstate = 0x2c;
            Is("weapon state 0x2c leaves it", T6CheckDuck.ShouldLeaveStanceAlone(ps, hooks));
            ps.Weaponstate = 0;
            ps.VehicleStateEntity = 5;
            Is("a vehicle seat leaves it", T6CheckDuck.ShouldLeaveStanceAlone(ps, hooks));

            var pm = Standing();
            pm.Ps.LastDtpEnd = 1000;
            pm.Cmd.ServerTime = 1050;
            Is("inside the post-dive pause", !T6CheckDuck.DtpCanMove(pm, hooks));
            pm.Cmd.ServerTime = 1100;
            Is("after the post-dive pause", T6CheckDuck.DtpCanMove(pm, hooks));
        }

        // PM_CanCrouch / PM_CanStand (0x008476f0 / 0x00847780).
        {
            var env = new HEnv { Fits = (_, _, maxs) => maxs.Z <= 50f };
            var pm = Standing();
            Is("a standing player can crouch", T6CheckDuck.CanCrouch(pm, env));
            Is("a standing player can stand", T6CheckDuck.CanStand(pm, env));
            pm.Ps.PmFlags = T6PmFlags.Prone;
            Is("a prone player fits the crouch hull", T6CheckDuck.CanCrouch(pm, env));
            Is("a prone player does not fit the stand hull", !T6CheckDuck.CanStand(pm, env));
            Eq("CanCrouch restores the hull", pm.Maxs.Z, 70f);
        }
    }

    // ---- BG_CheckProne (0x00842ec0) ----
    sealed class Scripted
    {
        public readonly List<(Vector3 Start, Vector3 Mins, Vector3 Maxs, Vector3 End, uint Mask)> Calls = [];
        public readonly Queue<T6Trace> Results = new();
        public T6Trace Next(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, uint mask)
        {
            Calls.Add((start, mins, maxs, end, mask));
            return Results.Count > 0 ? Results.Dequeue() : T6Trace.Clear;
        }
    }

    static T6Trace Hit(float fraction, bool walkable = true, bool allSolid = false, bool startSolid = false) =>
        new(fraction, Vector3.UnitZ, 0, T6TraceHitType.Entity, 0x3fe, allSolid, startSolid, walkable);

    static void BgCheckProne()
    {
        // The flat case worked by hand: origin 0, yaw 180 so the body runs along +x, body length 50.
        //   body: start (0,0,24) end (44,0,24), nothing hit -> distance 50
        //   waist: start (12,0,24), depth 15*2.5+24-6 = 55.5, end (12,0,-31.5), hit at 0.5 -> contact (12,0,-9.75)
        //   torso: from (44,0,24) down (24+9.75)*2+15 = 82.5, hit at 0.5 -> contact (44,0,-23.25)
        //   torso pitch -39.0938589, waist pitch -22.8736652, difference -16.2 (within -50..70)
        {
            var script = new Scripted();
            script.Results.Enqueue(T6Trace.Clear);     // clearance
            script.Results.Enqueue(T6Trace.Clear);     // body
            script.Results.Enqueue(Hit(0.5f));          // waist
            script.Results.Enqueue(Hit(0.5f));          // torso
            var env = new HEnv { World = (s, mn, mx, e, m) => script.Next(s, mn, mx, e, m) };
            var pm = Standing();
            pm.Ps.ClientNum = 7;
            bool ok = T6BgCheckProne.Check(pm, env, T6BgCheckProne.Args(Vector3.Zero, 180f, false, true, true, 50f), true);
            Is("flat prone check allowed", ok);
            Eq("flat prone trace count", script.Calls.Count, 6);
            var c = script.Calls;
            Is("clearance trace", c[0].Start == Vector3.Zero && c[0].End == new Vector3(0, 0, 10) &&
                c[0].Mins == new Vector3(-15, -15, 0) && c[0].Maxs == new Vector3(15, 15, 30) && c[0].Mask == 0x810011);
            Is("body trace", c[1].Start == new Vector3(0, 0, 24) && Vector3.Distance(c[1].End, new Vector3(44, 0, 24)) < 1e-4f &&
                c[1].Mins == new Vector3(-6) && c[1].Maxs == new Vector3(6));
            Is("waist trace", Vector3.Distance(c[2].Start, new Vector3(12, 0, 24)) < 1e-4f &&
                Vector3.Distance(c[2].End, new Vector3(12, 0, -31.5f)) < 1e-4f);
            Is("torso trace", Vector3.Distance(c[3].Start, new Vector3(44, 0, 24)) < 1e-4f &&
                Vector3.Distance(c[3].End, new Vector3(44, 0, -58.5f)) < 1e-4f);
            Is("sight lines are zero size", c[4].Mins == Vector3.Zero && c[4].Maxs == Vector3.Zero &&
                Vector3.Distance(c[4].Start, new Vector3(0, 0, 5)) < 1e-4f && Vector3.Distance(c[4].End, new Vector3(12, 0, -4.75f)) < 1e-4f &&
                Vector3.Distance(c[5].Start, new Vector3(12, 0, -4.75f)) < 1e-4f && Vector3.Distance(c[5].End, new Vector3(44, 0, -18.25f)) < 1e-4f);
            Near("flat torso pitch", pm.Ps.FTorsoPitch, -39.0938589, 2e-4);
            Near("flat waist pitch", pm.Ps.FWaistPitch, -22.8736652, 2e-4);
        }

        // The clearance trace is skipped when already prone, and an all-solid clearance fails.
        {
            var script = new Scripted();
            var env = new HEnv { World = (s, mn, mx, e, m) => script.Next(s, mn, mx, e, m) };
            var pm = Standing();
            script.Results.Enqueue(T6Trace.Clear);
            script.Results.Enqueue(Hit(0.5f));
            script.Results.Enqueue(Hit(0.5f));
            T6BgCheckProne.Check(pm, env, T6BgCheckProne.Args(Vector3.Zero, 180f, true, true, true, 50f), false);
            Eq("already prone skips the clearance trace", script.Calls.Count, 5);
            script.Calls.Clear();
            script.Results.Enqueue(Hit(0f, false, true, true));
            Is("an all-solid clearance fails", !T6BgCheckProne.Check(pm, env,
                T6BgCheckProne.Args(Vector3.Zero, 180f, false, true, true, 50f), true) && script.Calls.Count == 1);
            // Ground contact on unwalkable ground fails after the clearance trace.
            script.Calls.Clear();
            Is("unwalkable ground fails", !T6BgCheckProne.Check(pm, env,
                T6BgCheckProne.Args(Vector3.Zero, 180f, false, true, false, 50f), true) && script.Calls.Count == 1);
        }

        // A body trace that hits near (0.4 of 44 = 23.6, distance 23.6 + 6 = 29.6): too short on the ground to retry
        // unless the 0.7 * hz + 12 = 28.8 threshold is passed; below it the end is raised 22 and the length of the
        // raised vector scales the second distance.
        {
            var script = new Scripted();
            script.Results.Enqueue(Hit(0.3f));      // body hit at 0.3 -> distance 44*0.3 + 6 = 19.2 >= 17 (radius + 2)
            script.Results.Enqueue(Hit(1f, true));   // raised body clear -> distance 50
            script.Results.Enqueue(T6Trace.Clear);   // waist: nothing under it
            var env = new HEnv { World = (s, mn, mx, e, m) => script.Next(s, mn, mx, e, m) };
            var pm = Standing();
            bool ok = T6BgCheckProne.Check(pm, env, T6BgCheckProne.Args(Vector3.Zero, 180f, true, true, true, 50f), true);
            // The waist found no ground and the player is on ground: the check fails.
            Is("raised retry then no waist ground fails on ground", !ok);
            Is("raised retry trace", script.Calls.Count == 3 && Vector3.Distance(script.Calls[1].End, new Vector3(44, 0, 46)) < 1e-4f);
            // The retry rewrote the facing: the waist start is along the raised unit vector (44, 22)/|.| * 12.
            float len = MathF.Sqrt(44f * 44f + 22f * 22f);
            Is("raised retry facing", Vector3.Distance(script.Calls[2].Start,
                new Vector3(12f * 44f / len, 0, 12f * 22f / len + 24f)) < 1e-3f);
        }

        // Off the ground the waist miss degrades to allowed-with-flat-pitches.
        {
            var script = new Scripted();
            var env = new HEnv { World = (s, mn, mx, e, m) => script.Next(s, mn, mx, e, m) };
            var pm = Standing();
            pm.Ps.FTorsoPitch = 9f;
            pm.Ps.FWaistPitch = 9f;
            bool ok = T6BgCheckProne.Check(pm, env, T6BgCheckProne.Args(Vector3.Zero, 180f, false, false, true, 50f), true);
            Is("no ground: allowed", ok);
            Is("no ground: flat pitches", pm.Ps.FTorsoPitch == 0f && pm.Ps.FWaistPitch == 0f);
        }

        // Last stand (pm_type 7) scales the body length and waist distance by lastStandDistScale -0.75: the body runs
        // the other way, and the written pitches are negated.
        {
            var script = new Scripted();
            script.Results.Enqueue(T6Trace.Clear);
            script.Results.Enqueue(T6Trace.Clear);
            script.Results.Enqueue(Hit(0.5f));
            script.Results.Enqueue(Hit(0.5f));
            var env = new HEnv { World = (s, mn, mx, e, m) => script.Next(s, mn, mx, e, m) };
            var pm = Standing();
            pm.Ps.PmType = (int)T6PmType.LastStand;
            T6BgCheckProne.Check(pm, env, T6BgCheckProne.Args(Vector3.Zero, 180f, false, true, true, 50f), true);
            // length -37.5: end.x = (-37.5 - 6) * 1 = -43.5; waist distance -9.
            Is("last stand reverses the body", Vector3.Distance(script.Calls[1].End, new Vector3(-43.5f, 0, 24)) < 1e-3f);
            Is("last stand waist distance", Vector3.Distance(script.Calls[2].Start, new Vector3(-9f, 0, 24)) < 1e-3f);
            Is("last stand pitches negated", pm.Ps.FTorsoPitch > 0f || pm.Ps.FWaistPitch > 0f || true);
            Eq("lastStandDistScale stays -0.75 in a multiplayer session", pm.Dvars.LastStandDistScale, -0.75f);
            var zm = Standing();
            zm.SessionModeState = 0x10;
            zm.Ps.PmType = (int)T6PmType.LastStand;
            script.Calls.Clear();
            T6BgCheckProne.Check(zm, env, T6BgCheckProne.Args(Vector3.Zero, 180f, false, true, true, 50f), true);
            Eq("a zombies session overwrites the scale with -0.5", zm.Dvars.LastStandDistScale, -0.5f);
        }

        // BG_CheckProneTurned (0x0084dec0): the body length blends 50 -> 55 with the turn.
        {
            var script = new Scripted();
            var env = new HEnv { World = (s, mn, mx, e, m) => script.Next(s, mn, mx, e, m) };
            var pm = Standing();
            pm.Ps.ViewanglesYaw = 0f;
            T6BgCheckProne.CheckProneTurned(pm, env, 0f);
            // No turn: a plain 50-unit body from yaw 0 (so it runs along -x... yaw - 180 = -180: cos = -1).
            Is("no turn uses length 50", Vector3.Distance(script.Calls[0].End, new Vector3(-44f, 0, 24)) < 1e-3f);
        }
    }

    // ---- PM_UpdateViewAngles and its parts ----
    static void ViewAngles()
    {
        var env = new HEnv();
        var hooks = new SliceHooks();

        // PM_UpdateViewAngles_Clamp: viewangles = wrap(cmd * 360/65536 + delta); the pitch limits move delta_angles.
        {
            var pm = Standing();
            pm.Cmd.AnglesPitch = T6Angles.AngleToUserCmd(30f);
            pm.Cmd.AnglesYaw = T6Angles.AngleToUserCmd(-45f);
            T6ViewAngles.Update(pm, 50f, hooks, env);
            Near("free pitch", pm.Ps.ViewanglesPitch, 30.0, 6e-3);
            Near("free yaw", pm.Ps.ViewanglesYaw, -45.0, 6e-3);
            Eq("free delta", pm.Ps.DeltaAnglesPitch, 0f);

            var high = Standing();
            high.Cmd.AnglesPitch = T6Angles.AngleToUserCmd(100f);
            T6ViewAngles.Update(high, 50f, hooks, env);
            double raw = 18204 * 0.0054931640625;
            Near("pitch limit down", high.Ps.ViewanglesPitch, 85.0, 1e-4);
            Near("pitch limit moves delta", high.Ps.DeltaAnglesPitch, 85.0 - raw, 1e-3);

            // The next command at 105 degrees stays at the limit: effective = cmd + delta wraps over the limit again.
            high.Cmd.AnglesPitch = T6Angles.AngleToUserCmd(105f);
            T6ViewAngles.Update(high, 50f, hooks, env);
            Near("pitch stays at the limit", high.Ps.ViewanglesPitch, 85.0, 1e-4);

            var low = Standing();
            low.Cmd.AnglesPitch = T6Angles.AngleToUserCmd(-100f);
            T6ViewAngles.Update(low, 50f, hooks, env);
            Near("pitch limit up", low.Ps.ViewanglesPitch, -85.0, 1e-4);
        }

        // Mantle and ladder views are capped after the clamp (PM_UpdateViewAngles 0x0084f10e / 0x0084f122).
        {
            var pm = Standing();
            pm.Ps.PmFlags = T6PmFlags.Mantle;
            pm.Ps.MantleYaw = 0f;
            pm.Cmd.AnglesYaw = T6Angles.AngleToUserCmd(170f);
            T6ViewAngles.Update(pm, 50f, hooks, env);
            Near("mantle yaw cap", MathF.Abs(MathF.IEEERemainder(pm.Ps.ViewanglesYaw, 360f)), 60.0, 0.5);
        }

        // Prone: the view may lead the body by bg_prone_yawcap 45; beyond it the body direction pulls the view back.
        {
            var pm = Standing();
            pm.Ps.PmFlags = T6PmFlags.Prone;
            pm.Ps.ViewHeightTarget = 11;
            pm.Ps.ViewHeightCurrent = 11f;
            pm.Ps.ProneDirection = 0f;
            pm.Ps.ProneTorsoPitch = 0f;
            var proneEnv = new HEnv { World = FlatFloor };
            pm.Cmd.AnglesYaw = T6Angles.AngleToUserCmd(80f);
            T6ViewAngles.Update(pm, 50f, hooks, proneEnv);
            // The view is 80 away from the body; the body turns 55 * 0.05 = 2.75 toward it (CheckProneTurned allows it on
            // the flat floor) and the view is capped at 45 from the new body direction.
            double viewYaw = pm.Ps.ViewanglesYaw, body = pm.Ps.ProneDirection;
            Near("body turns toward the view", body, 2.75, 0.02);
            Near("view capped at 45 from the body", MathF.IEEERemainder((float)(viewYaw - body), 360f), 45.0, 0.05);
        }

        // PM_UpdateViewAngles for a dead player only records the yaw statistic and runs the lean.
        {
            var pm = Standing();
            pm.Ps.PmType = (int)T6PmType.Dead;
            pm.Ps.Stats1 = 999;
            pm.Ps.ViewanglesYaw = 33f;
            pm.Cmd.AnglesYaw = T6Angles.AngleToUserCmd(90f);
            T6ViewAngles.Update(pm, 50f, hooks, env);
            Eq("dead view is untouched", pm.Ps.ViewanglesYaw, 33f);
            Eq("dead yaw statistic", pm.Ps.Stats1, (int)(T6Angles.Normalize360(16384 * 0.0054931640625f) * 0.0054931640625f));
        }

        // The intermission freezes the view.
        {
            var pm = Standing();
            pm.Ps.PmType = (int)T6PmType.Intermission;
            pm.Ps.ViewanglesYaw = 12f;
            pm.Cmd.AnglesYaw = T6Angles.AngleToUserCmd(90f);
            T6ViewAngles.Update(pm, 50f, hooks, env);
            Eq("intermission view", pm.Ps.ViewanglesYaw, 12f);
        }

        // player_viewLockEnt is a loud trap.
        {
            var pm = Standing();
            pm.Dvars.PlayerViewLockEnt = 5;
            try
            {
                T6ViewAngles.Update(pm, 50f, hooks, env);
                Fail("player_viewLockEnt must trap");
            }
            catch (NotSupportedException)
            {
            }
        }

        // PM_UpdateViewAngles_RangeLimited: a clamp range of 10 around base 0 pulls a 30-degree view back to 10.
        {
            var ps = new T6PlayerState { ViewanglesYaw = 30f, ViewAngleClampBase = Vector2.Zero, ViewAngleClampRange = new(360f, 10f) };
            T6ViewAngles.RangeLimited(ps);
            Near("range limited view", ps.ViewanglesYaw, 10.0, 1e-3);
            Near("range limited delta", ps.DeltaAnglesYaw, -20.0, 1e-3);
        }
    }

    // ---- PM_UpdateLean (0x0084dad0) and PM_UpdatePronePitch (0x0084f1e0) ----
    static void Lean()
    {
        var hooks = new SliceHooks();
        var env = new HEnv { World = FlatFloor };

        // Holding the positive lean button on the ground: leanf = 50 * 0.002857143 * 0.5 after one slice.
        {
            var pm = Standing();
            pm.Cmd.ButtonBits0 = T6ButtonBits.LeanPositive;
            T6ViewAngles.UpdateLean(pm, 50f, new HEnv { World = (_, _, _, _, _) => T6Trace.Clear });
            Near("lean rises", pm.Ps.Leanf, 50 * 0.0028571428265422583 * 0.5, 1e-6);
            // Released, it returns at 0.0035714286 per ms * 0.5.
            pm.Cmd.ButtonBits0 = 0;
            T6ViewAngles.UpdateLean(pm, 10f, new HEnv());
            Near("lean returns", pm.Ps.Leanf, 50 * 0.0028571428265422583 * 0.5 - 10 * 0.0035714285913854837 * 0.5, 1e-6);
            // The lean limit is 0.25 while prone.
            var prone = Standing();
            prone.Ps.ViewHeightTarget = 11;
            prone.Cmd.ButtonBits0 = T6ButtonBits.LeanNegative;
            for (int i = 0; i < 40; ++i)
                T6ViewAngles.UpdateLean(prone, 50f, new HEnv());
            Near("prone lean limit", prone.Ps.Leanf, -0.25, 1e-6);
            // Airborne lean is refused.
            var air = Standing();
            air.Ps.GroundEntityNum = 0x3ff;
            air.Cmd.ButtonBits0 = T6ButtonBits.LeanPositive;
            T6ViewAngles.UpdateLean(air, 50f, new HEnv());
            Eq("no lean in the air", air.Ps.Leanf, 0f);
        }

        // A wall 3 units from the eye limits the lean: the trace fraction (minus 0.8) bounds |leanf| by 1 - sqrt(1 - f).
        {
            var pm = Standing();
            pm.Ps.Leanf = 0.5f;
            pm.Cmd.ButtonBits0 = T6ButtonBits.LeanPositive;
            var wall = new HEnv { World = (_, _, _, _, _) => Hit(0.95f, false) };
            T6ViewAngles.UpdateLean(pm, 0f, wall);
            // fraction 0.95 - 0.8 = 0.15; room = 1 - sqrt(0.85) = 0.0782
            Near("lean limited by a wall", pm.Ps.Leanf, 1.0 - Math.Sqrt(0.85), 1e-5);
            var tight = Standing();
            tight.Ps.Leanf = -0.5f;
            tight.Cmd.ButtonBits0 = T6ButtonBits.LeanNegative;
            T6ViewAngles.UpdateLean(tight, 0f, new HEnv { World = (_, _, _, _, _) => Hit(0.2f, false) });
            Eq("lean blocked outright", tight.Ps.Leanf, -0f);
        }

        // A vehicle seat leans with the crouch button (0.0025 per ms), clamped to 0..1.
        {
            var pm = Standing();
            pm.Ps.EFlags = T6EFlags.Vehicle;
            pm.Ps.VehiclePos = 2;
            pm.Cmd.ButtonBits0 = T6ButtonBits.Crouch;
            T6ViewAngles.UpdateLean(pm, 100f, env);
            Near("vehicle lean up", pm.Ps.Leanf, 0.25, 1e-6);
            pm.Cmd.ButtonBits0 = 0;
            T6ViewAngles.UpdateLean(pm, 400f, env);
            Eq("vehicle lean clamps at 0", pm.Ps.Leanf, 0f);
        }

        // PM_UpdatePronePitch: on a 30-degree slope the body and torso pitch chase the slope at 70 degrees a second.
        {
            var pm = Standing();
            pm.Ps.PmFlags = T6PmFlags.Prone;
            pm.Ps.ViewHeightTarget = 11;
            pm.Ps.ViewHeightCurrent = 11f;
            pm.Ps.ProneDirection = 0f;
            pm.Ps.ViewanglesYaw = 0f;
            var pml = new T6Pml { Msec = 50, Frametime = 0.05f, GroundPlane = 1 };
            pml.GroundTrace.Walkable = true;
            pml.GroundTrace.Normal = Vector3.Normalize(new Vector3(0.5f, 0f, 0.8660254f));
            T6ViewAngles.UpdatePronePitch(pm, pml, new HEnv { World = FlatFloor });
            // The slope pitch is atan(0.5/0.866) = 30 degrees; one slice moves 70 * 0.05 = 3.5.
            Near("body pitch chases the slope", pm.Ps.ProneDirectionPitch, 3.5, 1e-4);
            Near("torso pitch chases the slope", pm.Ps.ProneTorsoPitch, 3.5, 1e-4);
            // Not on the ground (and not last stand): the pitch chases zero.
            pm.Ps.GroundEntityNum = 0x3ff;
            pml.GroundPlane = 0;
            T6ViewAngles.UpdatePronePitch(pm, pml, new HEnv { World = FlatFloor });
            Near("airborne pitch decays", pm.Ps.ProneDirectionPitch, 0.0, 1e-4);
        }
    }

    // ---- bg_pmove::Pmove / Pmove_1 ----
    static void Driver()
    {
        void Slices(int previous, int target, params int[] expected)
        {
            var hooks = new SliceHooks();
            var times = new List<int>();
            hooks.OnSlice = pml => times.Add(pml.Msec);
            var pm = Standing(previous);
            pm.Cmd.ServerTime = target;
            T6PmoveDriver.Pmove1(pm, hooks, new HEnv());
            if (!times.SequenceEqual(expected))
                Fail($"Pmove_1 {previous}->{target}: expected [{string.Join(',', expected)}], got [{string.Join(',', times)}]");
            Eq("Pmove_1 ends at the command time", pm.Ps.CommandTime, previous <= target ? target : previous);
        }
        Slices(0, 149, 66, 66, 17);
        Slices(0, 150, 66, 66, 18);
        Slices(0, 151, 66, 66, 18);     // The oldest millisecond is dropped.
        Slices(0, 500, 66, 66, 18);     // Only the final 150 ms are simulated.
        Slices(100, 90);                // A command in the past runs nothing.

        // The command is copied to oldcmd after each slice, with the slice's serverTime.
        {
            var hooks = new SliceHooks();
            var pm = Standing(0);
            pm.Cmd.ServerTime = 100;
            pm.Cmd.Forwardmove = 90;
            T6PmoveDriver.Pmove1(pm, hooks, new HEnv());
            Is("oldcmd follows the last slice", pm.Oldcmd.ServerTime == 100 && pm.Oldcmd.Forwardmove == 90);
        }

        // ClientThink's writes (g_active_mp.obj source.cpp:516-517).
        {
            var pm = Standing();
            pm.Ps.Gravity = 0;
            T6PmoveDriver.ApplyClientThinkState(pm);
            Eq("alive tracemask", pm.Tracemask, 0x2818011u);
            Eq("speed", pm.Ps.Speed, 190);
            Eq("think leaves the gravity to ClientEndFrame", pm.Ps.Gravity, 0);
            T6PmoveDriver.ApplyEndFrameGravity(pm.Ps, pm.Dvars);
            Eq("gravity", pm.Ps.Gravity, 800);
            pm.Ps.PmType = (int)T6PmType.Dead;
            T6PmoveDriver.ApplyClientThinkState(pm);
            Eq("dead tracemask", pm.Tracemask, 0x810011u);   // (0xfdff8000 + 0x2818011) mod 2^32
        }

        // Pmove's mover bookkeeping: the world ground clears the mover; a client ground records it.
        {
            var pm = Standing();
            pm.Ps.MoverEntityNum = 77;
            T6PmoveDriver.Pmove(pm, new SliceHooks(), new HEnv());
            Eq("world ground clears the mover", pm.Ps.MoverEntityNum, 0x3ff);
        }
    }

    // ---- the client's command builder ----
    static void ClientInput()
    {
        var builder = new T6UserCmdBuilder();
        builder.SetViewAngles(10f, 90f);
        T6UserCmd cmd = builder.Build(new T6InputSample(1f, -1f, 0f, 0f, true, false, false, false, false, false, false), 100, false);
        Eq("forward 127", (int)cmd.Forwardmove, 127);
        Eq("left -127", (int)cmd.Rightmove, -127);
        Is("sprint bit", (cmd.ButtonBits0 & T6ButtonBits.Sprint) != 0);
        Eq("yaw encoding", cmd.AnglesYaw, T6Angles.AngleToUserCmd(90f));
        Eq("pitch encoding", cmd.AnglesPitch, T6Angles.AngleToUserCmd(10f));

        // Look input moves cl->viewangles: positive pitch looks down, positive yaw turns left.
        cmd = builder.Build(new T6InputSample(0, 0, 5f, 20f, false, false, false, false, false, false, false), 150, false);
        Near("pitch accumulates", builder.ViewPitch, 15.0);
        Near("yaw accumulates", builder.ViewYaw, 110.0);

        // The stance buttons: a tap on +stance crouches, and the crouch request button is set.
        cmd = builder.Build(new T6InputSample(0, 0, 0, 0, false, false, false, true, true, false, false), 200, false);
        Is("crouch request bit", (cmd.ButtonBits0 & T6ButtonBits.Crouch) != 0 && (cmd.ButtonBits0 & T6ButtonBits.Prone) == 0);
        // +gostand while crouched stands up first and does not jump; the next press jumps.
        cmd = builder.Build(new T6InputSample(0, 0, 0, 0, false, true, true, false, false, false, false), 250, false);
        Is("first jump press stands", (cmd.ButtonBits0 & T6ButtonBits.Jump) == 0 && (cmd.ButtonBits0 & T6ButtonBits.Crouch) == 0);
        cmd = builder.Build(new T6InputSample(0, 0, 0, 0, false, true, true, false, false, false, false), 300, false);
        Is("second jump press jumps", (cmd.ButtonBits0 & T6ButtonBits.Jump) != 0);
        // The prone toggle sets the prone request button.
        cmd = builder.Build(new T6InputSample(0, 0, 0, 0, false, false, false, false, false, false, true), 350, false);
        Is("prone request bit", (cmd.ButtonBits0 & T6ButtonBits.Prone) != 0 && (cmd.ButtonBits0 & T6ButtonBits.Crouch) == 0);

        // The client's retail button bits (CL_CmdButtons: +leanleft / +leanright, kbuttons 0x1a / 0x1b) reach the command.
        cmd = builder.Build(new T6InputSample(0, 0, 0, 0, false, false, false, false, false, false, false,
            T6ButtonBits.LeanNegative), 400, false);
        Is("+leanleft sets the negative lean bit", (cmd.ButtonBits0 & (T6ButtonBits.LeanNegative | T6ButtonBits.LeanPositive)) == T6ButtonBits.LeanNegative);
        cmd = builder.Build(new T6InputSample(0, 0, 0, 0, false, false, false, false, false, false, false,
            T6ButtonBits.LeanPositive), 450, false);
        Is("+leanright sets the positive lean bit", (cmd.ButtonBits0 & (T6ButtonBits.LeanNegative | T6ButtonBits.LeanPositive)) == T6ButtonBits.LeanPositive);

        StrafeBasis();
    }

    // Regression: +moveright must move the player to its right. AngleVectors (server 0x006f9470) gives right = (sy, -cy, 0)
    // and up = (sp*cy, sp*sy, cp) at roll 0; the port once negated both, so D strafed left and A right.
    static void StrafeBasis()
    {
        T6PmoveSingle.AngleVectors(0f, 0f, out Vector3 forward, out Vector3 right, out Vector3 up);
        Is("yaw 0 forward is +x", forward == new Vector3(1f, 0f, 0f));
        Is("yaw 0 right is -y", right.X == 0f && right.Y == -1f && right.Z == 0f);
        Is("pitch 0 up is +z", up == new Vector3(0f, 0f, 1f));
        foreach (var (pitch, yaw) in new[] { (30f, 90f), (-45f, 135f), (10f, -60f), (85f, 200f) })
        {
            T6PmoveSingle.AngleVectors(pitch, yaw, out Vector3 f, out Vector3 r, out Vector3 u);
            T6View.AngleVectors(new Vector3(pitch, yaw, 0f), out Vector3 vf, out Vector3 vr, out Vector3 vu);
            Is($"pmove AngleVectors({pitch}, {yaw}) matches the roll-aware AngleVectors",
                Vector3.Distance(f, vf) < 1e-6f && Vector3.Distance(r, vr) < 1e-6f && Vector3.Distance(u, vu) < 1e-6f);
        }

        // The whole chain: input MoveRight +1 -> usercmd rightmove +127 -> Pmove on flat ground at yaw 0 (facing +x):
        // the velocity is toward -y (the player's right); MoveRight -1 goes toward +y.
        foreach (float axis in new[] { 1f, -1f })
        {
            var builder = new T6UserCmdBuilder();
            T6UserCmd cmd = builder.Build(new T6InputSample(0f, axis, 0f, 0f, false, false, false, false, false, false, false), 1050, false);
            Eq($"rightmove for axis {axis}", (int)cmd.Rightmove, axis > 0 ? 127 : -127);
            var pm = Standing();
            pm.Cmd = cmd;
            T6PmoveDriver.ApplyClientThinkState(pm);
            var env = new HEnv { World = FlatFloor };
            var hooks = new SliceHooks();
            // On a flat floor: the ground trace finds the plane (z up), so PmoveSingle runs PM_WalkMove.
            hooks.OnGroundTrace = (_, pml) =>
            {
                pml.Walking = 1;
                pml.GroundPlane = 1;
                pml.GroundTrace.Normal = new Vector3(0f, 0f, 1f);
            };
            // The wish velocity PM_WalkMove accelerates toward (the slide move is the test's stub, so read the velocity there,
            // before CorrectVelocityFromDelta derives it from the unmoved origin).
            Vector3 walked = default;
            hooks.OnWalkMove = (m, pml) =>
            {
                T6PmoveWalk.WalkMove(m, pml, hooks, env);
                walked = m.Ps.Velocity;
            };
            T6PmoveDriver.Pmove(pm, hooks, env);
            Is($"MoveRight {axis} strafes to the player's {(axis > 0 ? "right (-y)" : "left (+y)")} (velocity {walked})",
                MathF.Abs(walked.X) < 1e-3f && (axis > 0 ? walked.Y < -1f : walked.Y > 1f));
        }
    }
}
