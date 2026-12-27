namespace T6.Game;

// ============================================================================
// The client's server-time model (clientActive_t's clock members, t6mp cl_cgame_mp.obj):
//   CL_ParseSnapshot's tail    (cl_parse_mp.cpp:216..240)   oldSnapServerTime = snap.serverTime; snap = new; newSnapshots = 1
//   CL_FirstSnapshot           (004d1080)                    serverTime = snapServerTime = snap.serverTime; CL_ResetServerTimeDelta
//   CL_ResetServerTimeDelta    (004d0eb0)                    serverTimeDelta = snapServerTime - cls.realtime; the error stats cleared
//   CL_SetCGameTime            (004d11d0)                    the CA_PRIMED first-snapshot arm and the CA_ACTIVE clock
//   CL_AdjustTimeDelta         (004d0f20)                    the delta steering
// Its only inputs are cls.realtime (the client process' millisecond clock) and the snapshots the client parses: it has no
// reference to the server. cl.serverTime is the time the cgame presents at (CG_DrawActiveFrame's cg.time) and the time
// every usercmd carries (CL_FinishMove 004d7b80: cmd->serverTime = cl.serverTime).
//
// Retail constants (Engine/Data/ghidra_data_image.cpp, the image of CoDMPServer_s_PC.exe):
//   DCONSTsnd_isbig_distance  00aba2a8  1000.0f   the hard-reset threshold BIG (scaled by com_timescaleValue)
//   __real_42c80000           00aed290   100.0f   the fast-adjust (halving) threshold
//   s_ideal_time_behind       00bd7064   5        the initial ideal lag behind the newest snapshot (a process global;
//                                                 CL_AdjustTimeDelta's Zombies arm rewrites it)
// PORT-DIVERGENCE (single source): the client executable's own copy of these data was not read; the dedicated image is the
// shared data definitions' source and the code that reads them is the shared cl_cgame_mp.obj.
// ============================================================================

internal sealed class T6ClientClock
{
    /// <summary>DCONSTsnd_isbig_distance (00aba2a8): CL_AdjustTimeDelta's BIG.</summary>
    internal const float Big = 1000.0f;
    /// <summary>__real_42c80000 (00aed290): above it (scaled by the time scale) the delta halves towards its target.</summary>
    internal const float FastAdjust = 100.0f;
    /// <summary>s_ideal_time_behind's initial value (00bd7064).</summary>
    internal const int InitialIdealTimeBehind = 5;
    /// <summary>The Zombies unpausedTimeBehind CL_SetCGameTime installs on a forced resync (cl_cgame_mp.cpp:1467: 0x28).</summary>
    internal const int ZombiesResyncTimeBehind = 0x28;

    // ---- cl.snap (+0x50): the newest parsed snapshot's header ----
    /// <summary>cl.snap.valid (+0x50).</summary>
    internal bool SnapValid { get; private set; }
    /// <summary>cl.snap.snapFlags (+0x54).</summary>
    internal int SnapFlags { get; private set; }
    /// <summary>cl.snap.serverTime (+0x58).</summary>
    internal int SnapTime { get; private set; }
    /// <summary>cl.timeoutcount (+0x48).</summary>
    internal int TimeoutCount { get; set; }

    // ---- the clock members ----
    /// <summary>cl.snapServerTime (+0x2a98): the snapshot time CL_ResetServerTimeDelta re-bases on.</summary>
    internal int SnapServerTime { get; private set; }
    /// <summary>cl.oldSnapServerTime (+0x2a9c): the serverTime of the snapshot before cl.snap (the interval's start).</summary>
    internal int OldSnapServerTime { get; private set; }
    /// <summary>cl.serverTime (+0x2aa4).</summary>
    internal int ServerTime { get; private set; }
    /// <summary>cl.oldServerTime (+0x2aa8): the previous frame's serverTime (the clock never runs backwards past it).</summary>
    internal int OldServerTime { get; private set; }
    /// <summary>cl.oldFrameServerTime (+0x2aac): cl.snap.serverTime at the previous CL_SetCGameTime.</summary>
    internal int OldFrameServerTime { get; private set; }
    /// <summary>cl.serverTimeDelta (+0x2ab0): serverTime - cls.realtime.</summary>
    internal int ServerTimeDelta { get; private set; }
    /// <summary>cl.extrapolatedSnapshot (+0x2ab4).</summary>
    internal bool ExtrapolatedSnapshot { get; private set; }
    /// <summary>cl.newSnapshots (+0x2ab8).</summary>
    internal bool NewSnapshots { get; private set; }
    /// <summary>cl.forceNewSnapshots (+0x2ac0): CL_ForceNewSnapshots (004d11a0) sets it; the Zombies resync consumes it.</summary>
    internal bool ForceNewSnapshots { get; set; }
    /// <summary>cl.unpausedTimeBehind (+0x2ac4): the Zombies ideal lag, decayed by CL_AdjustTimeDelta.</summary>
    internal int UnpausedTimeBehind { get; private set; }
    /// <summary>s_ideal_time_behind (00bd7064). A process global in retail; one listen client per process here.</summary>
    internal int IdealTimeBehind { get; private set; } = InitialIdealTimeBehind;
    /// <summary>The CA_ACTIVE connection state CL_FirstSnapshot enters (clientUIActives[lcn].connectionState == 10).</summary>
    internal bool Active { get; private set; }
    /// <summary>cls.realtime of the last CL_SetCGameTime.</summary>
    internal int Realtime { get; private set; }

    // serverTimeErrorIndex .. serverTimeErrorPrev (+0x2ac8..+0x2ad8) and serverTimeError / serverTimeError2 (+0x2adc,
    // +0x2b2c: 20 ints each): the time-error statistics CL_ResetServerTimeDelta clears. Nothing in the clock reads them.
    readonly int[] serverTimeErrorStats = new int[5];
    readonly int[] serverTimeError = new int[20], serverTimeError2 = new int[20];

    /// <summary>The CL_AdjustTimeDelta outcomes the last call took (the oracle suite's observation; not a retail field).</summary>
    internal enum Adjustment { None, Demo, HardReset, Halve, Increment, Decrement, Extrapolated, Hold }
    internal Adjustment LastAdjustment { get; private set; }

    /// <summary>A new gamestate (CL_ParseGamestate, cl_parse.cpp: memset(&amp;cl->gameStateMarker, 0, 0x8a7a0) clears
    /// clientActive_t from +0x40, cl.snap and every clock member with it): the connection waits for CL_FirstSnapshot.
    /// s_ideal_time_behind is a global and keeps its value.</summary>
    internal void ParseGamestate()
    {
        Active = false;
        SnapValid = false; SnapFlags = 0; SnapTime = 0; TimeoutCount = 0;
        SnapServerTime = OldSnapServerTime = ServerTime = OldServerTime = OldFrameServerTime = ServerTimeDelta = 0;
        ExtrapolatedSnapshot = NewSnapshots = ForceNewSnapshots = false;
        UnpausedTimeBehind = 0;
        Array.Clear(serverTimeErrorStats); Array.Clear(serverTimeError); Array.Clear(serverTimeError2);
    }

    /// <summary>CL_ParseSnapshot's tail (cl_parse_mp.cpp:216..240): the received snapshot becomes cl.snap.</summary>
    internal void ParseSnapshot(int serverTime, int snapFlags)
    {
        OldSnapServerTime = SnapTime;                                                     // :216
        SnapValid = true; SnapFlags = snapFlags; SnapTime = serverTime;                   // :217 memcpy(&cl->snap, &newSnap)
        NewSnapshots = true;                                                              // :239
    }

    // ===== 004d1080: CL_FirstSnapshot =====
    // Nothing for an inactive snapshot (snap.snapFlags & 2); otherwise connectionState = CA_ACTIVE, serverTime =
    // snapServerTime = snap.serverTime and CL_ResetServerTimeDelta. PORT-OMITTED here (the cgame/UI halves, LuiCodHost
    // .FirstSnapshot): the frontend music, CG_RegisterSounds, Menus_CloseAll / UI_SetActiveMenu, Con_TimeJumped, the
    // first_snapshot LUI event.
    internal void FirstSnapshot(int realtime)
    {
        if ((SnapFlags & 2) != 0) return;                                                 // 004d1080 +0x54 & 2
        Active = true;                                                                    // CA_ACTIVE
        ServerTime = SnapTime;                                                            // cl_cgame_mp.cpp:681
        SnapServerTime = SnapTime;                                                        // :682
        Realtime = realtime;
        ResetServerTimeDelta(realtime);                                                   // :683
    }

    // ===== 004d0eb0: CL_ResetServerTimeDelta =====
    internal void ResetServerTimeDelta(int realtime)
    {
        ServerTimeDelta = SnapServerTime - realtime;                                      // :1175
        Array.Clear(serverTimeErrorStats);
        Array.Clear(serverTimeError);
        Array.Clear(serverTimeError2);
    }

    /// <summary>The inputs of one CL_SetCGameTime the clock does not own.</summary>
    /// <param name="Zombies">sSessionModeState &amp; 0x10.</param>
    /// <param name="TimeScale">com_timescaleValue (Com_TimeScaleMsec's msec ratio; 1 without slow motion).</param>
    /// <param name="Localhost">cls.servername is "localhost" (a listen client): a snapshot time behind the last frame's
    /// re-syncs (CL_FirstSnapshot) instead of dropping the connection.</param>
    /// <param name="Paused">sv_paused and cl_paused with a running server: the clock stands still.</param>
    /// <param name="SlowMotionModified">cg.slowMotionModified (CG_ParseTimeScale); CL_SetCGameTime clears it.</param>
    internal readonly record struct Frame(bool Zombies = false, float TimeScale = 1.0f, bool Localhost = true,
        bool Paused = false, bool SlowMotionModified = false);

    /// <summary>The result of CL_SetCGameTime: whether the cgame runs a frame at <see cref="ServerTime"/>.</summary>
    internal enum SetResult { NotActive, Paused, Running }

    // ===== 004d11d0: CL_SetCGameTime =====
    // Before CA_ACTIVE (the CA_PRIMED arm, textures loaded): a new snapshot runs CL_FirstSnapshot; the frame proceeds once
    // the connection is active. Active: !cl->snap.valid drops; the pause gate returns; the Zombies forced resync
    // (forceNewSnapshots: CL_FirstSnapshot, unpausedTimeBehind 0x28, timeoutcount 0); a snapshot time behind the last
    // frame's re-syncs on a listen client; serverTime = realtime + serverTimeDelta, never below oldServerTime;
    // extrapolatedSnapshot when that time is within s_ideal_time_behind of the newest snapshot; CL_AdjustTimeDelta when a
    // snapshot arrived (or the time scale changed). PORT-OMITTED: the demo arms (no demo playback client), the Zombies
    // resetLuiNeeded score reset (a cgame field the HUD feed owns), the migration CG_MapReset arm.
    internal SetResult SetCGameTime(int realtime, in Frame frame, out bool slowMotionConsumed)
    {
        slowMotionConsumed = false;
        Realtime = realtime;
        if (!Active)
        {
            if (NewSnapshots)                                                             // :1417 (+0x2ab8)
            {
                NewSnapshots = false;                                                     // :1418
                FirstSnapshot(realtime);                                                  // :1419
            }
            if (!Active) return SetResult.NotActive;                                      // :1432
        }
        if (!SnapValid)
            throw new InvalidOperationException("CL_SetCGameTime: !cl->snap.valid");    // :1433 Com_Error(ERR_DROP)
        if (frame.Paused) return SetResult.Paused;                                        // :1436..1462
        if (ForceNewSnapshots && frame.Zombies)                                           // :1464
        {
            FirstSnapshot(realtime);                                                      // :1465
            ForceNewSnapshots = false;                                                    // :1466
            UnpausedTimeBehind = ZombiesResyncTimeBehind;                                 // :1467
            TimeoutCount = 0;                                                             // :1468
        }
        if (SnapTime < OldFrameServerTime)                                                // :1470
        {
            if (!frame.Localhost)
                throw new InvalidOperationException("cl->snap.serverTime < cl->oldFrameServerTime");   // :1476
            FirstSnapshot(realtime);                                                      // :1473
        }
        OldFrameServerTime = SnapTime;                                                    // :1480
        ServerTime = unchecked(realtime + ServerTimeDelta);                               // :1549..1550
        if (ServerTime < OldServerTime) ServerTime = OldServerTime;                       // :1551..1553
        OldServerTime = ServerTime;                                                       // :1554
        if (SnapTime - IdealTimeBehind <= ServerTimeDelta + realtime)                     // :1555
            ExtrapolatedSnapshot = true;                                                  // :1556
        LastAdjustment = Adjustment.None;
        if (NewSnapshots || frame.SlowMotionModified)                                     // :1559
        {
            AdjustTimeDelta(frame);                                                       // :1560
            slowMotionConsumed = frame.SlowMotionModified;                                // :1561 cg.slowMotionModified = false
        }
        return SetResult.Running;
    }

    // ===== 004d0f20: CL_AdjustTimeDelta (source_part27.cpp:1875..1949) =====
    // Zombies: unpausedTimeBehind decays by 5 to a floor of 5 and becomes s_ideal_time_behind. newSnapshots = 0. The
    // target is snap.serverTime - realtime - s_ideal_time_behind - interval (interval = snap.serverTime -
    // oldSnapServerTime); deltaDelta = |target - serverTimeDelta|, less one interval (not below 0) when the client is behind
    // its target and the interval is within BIG. Beyond BIG (scaled by the time scale): the hard reset (serverTime =
    // oldServerTime = snap.serverTime, serverTimeDelta = snap.serverTime - realtime - s_ideal_time_behind). Beyond 100: the
    // delta halves towards the target. Otherwise one millisecond towards it, or two back after an extrapolated snapshot.
    // PORT-OMITTED: Con_TimeNudged (the console's notify-line times).
    internal void AdjustTimeDelta(in Frame frame)
    {
        if (frame.Zombies)                                                                // :1888
        {
            UnpausedTimeBehind = UnpausedTimeBehind < 0xb ? 5 : UnpausedTimeBehind - 5;  // :1889..1894
            IdealTimeBehind = UnpausedTimeBehind;                                         // :1895
        }
        NewSnapshots = false;                                                             // :1897
        int oldDelta = ServerTimeDelta;                                                   // :1901
        int snapTime = SnapTime;
        int baseDelta = unchecked(snapTime - Realtime - IdealTimeBehind);                 // :1903
        int interval = unchecked(snapTime - OldSnapServerTime);                           // :1904
        int newDelta = unchecked(baseDelta - interval);                                   // :1905
        int deltaDelta = unchecked(newDelta - oldDelta);                                  // :1906
        float big = frame.TimeScale * Big;
        if (deltaDelta < 1) deltaDelta = -deltaDelta;                                     // :1907..1908
        else
        {
            // (float)interval, read as unsigned (+2^32 when negative).
            float intervalF = interval < 0 ? (float)interval + 4294967296.0f : interval;  // :1911..1914
            if (intervalF <= big)                                                         // :1915
            {
                deltaDelta -= interval;
                if (deltaDelta < 0) deltaDelta = 0;                                       // :1916..1917
            }
        }
        if ((float)deltaDelta <= big)                                                     // :1920
        {
            int delta = oldDelta;
            if (frame.TimeScale * FastAdjust < deltaDelta)                                // :1922
            {
                delta = (delta + newDelta) >> 1;                                          // :1923
                LastAdjustment = Adjustment.Halve;
            }
            else if (!ExtrapolatedSnapshot)                                               // :1925
            {
                if (delta < newDelta) { ++delta; LastAdjustment = Adjustment.Increment; } // :1926..1927
                else if (delta > newDelta) { --delta; LastAdjustment = Adjustment.Decrement; }   // :1930..1931
                else { LastAdjustment = Adjustment.Hold; return; }                        // :1929 goto LAB_004d105a
            }
            else
            {
                ExtrapolatedSnapshot = false;                                             // :1935
                delta -= 2;                                                               // :1936
                LastAdjustment = Adjustment.Extrapolated;
            }
            ServerTimeDelta = delta;                                                      // :1944
        }
        else
        {
            OldServerTime = snapTime;                                                     // :1940
            ServerTime = snapTime;                                                        // :1941
            ServerTimeDelta = baseDelta;                                                  // :1944 (iVar5 kept its first value)
            LastAdjustment = Adjustment.HardReset;
        }
    }
}
