using System.Numerics;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// Per-client scanner for friendly overhead names (CG_DrawFriendlyNames) and
// crosshair target names (CG_ScanForCrosshairEntity / CG_DrawCrosshairNames).
// Produces camera-synchronized LuiCodOverheadNameEntry records sorted
// back-to-front by distance for LuiCodHudDraw.CG_DrawOverheadNames_desc.
// ============================================================================
internal sealed class T6OverheadNameScanner
{
    const uint EF_DEAD = 0x20u;
    const uint EF_NODRAW = 0x40000u;
    const int TEAM_FREE = 0;
    const int TEAM_SPECTATOR = 9;
    const short ET_PLAYER = 1;

    struct OverheadFadeState
    {
        public bool Visible;
        public int StartTime;
        public int LastTime;
    }

    readonly OverheadFadeState[] overheadFade = new OverheadFadeState[LuiCodCgame.MAX_CLIENTS];
    int crosshairClientNum = -1;
    bool crosshairVisible;
    int crosshairStartTime;
    int crosshairLastTime;

    public void Reset()
    {
        Array.Clear(overheadFade);
        crosshairClientNum = -1;
        crosshairVisible = false;
        crosshairStartTime = 0;
        crosshairLastTime = 0;
    }

    public IReadOnlyList<LuiCodOverheadNameEntry> Capture(
        LuiCodCgame cg,
        Dvars dvars,
        Vector3 viewOrigin,
        Vector3 viewForward,
        int localClientNum,
        int viewedClientNum,
        bool thirdPerson,
        Func<int, Vector3?> tryGetHeadPos,
        Func<Vector3, Vector3, int, (int HitEntity, float Fraction)>? traceCrosshair,
        Func<Vector3, Vector3, int, bool>? hasLineOfSight)
    {
        _ = localClientNum;
        if (cg.drawHud == 0 || cg.nextSnap is { ps.pm_type: 6 })
            return Array.Empty<LuiCodOverheadNameEntry>();

        float fwdLenSq = viewForward.LengthSquared();
        if (fwdLenSq <= 1e-8f)
            return Array.Empty<LuiCodOverheadNameEntry>();
        Vector3 forward = viewForward / MathF.Sqrt(fwdLenSq);

        int now = cg.time;
        float maxDist = DvarFloat(dvars, "cg_overheadNamesMaxDist"u8, 10000.0f);
        float maxDistSq = maxDist * maxDist;
        bool drawCrosshairNames = DvarBool(dvars, "cg_drawCrosshairNames"u8, true);
        bool drawFriendlyNames = DvarBool(dvars, "cg_drawFriendlyNames"u8, true);
        bool drawThroughWalls = DvarBool(dvars, "cg_drawThroughWalls"u8, false);
        int friendlyFadeIn = DvarInt(dvars, "cg_friendlyNameFadeIn"u8, 0);
        int friendlyFadeOut = DvarInt(dvars, "cg_friendlyNameFadeOut"u8, 1500);
        int enemyFadeIn = DvarInt(dvars, "cg_enemyNameFadeIn"u8, 250);
        int enemyFadeOut = DvarInt(dvars, "cg_enemyNameFadeOut"u8, 250);

        int myTeam = (uint)viewedClientNum < LuiCodCgame.MAX_CLIENTS && cg.clientinfo[viewedClientNum].infoValid
            ? cg.clientinfo[viewedClientNum].team
            : TEAM_FREE;

        var results = new List<LuiCodOverheadNameEntry>(4);

        // 1. Crosshair target scan (CG_ScanForCrosshairEntity / CG_DrawCrosshairNames).
        if (drawCrosshairNames)
        {
            int hitClient = -1;
            if (traceCrosshair is not null && maxDist > 0.0f)
            {
                Vector3 traceEnd = viewOrigin + forward * maxDist;
                var (hitEntity, _) = traceCrosshair(viewOrigin, traceEnd, viewedClientNum);
                if ((uint)hitEntity < LuiCodCgame.MAX_CLIENTS &&
                    (hitEntity != viewedClientNum || thirdPerson) &&
                    IsPlayerAliveAndValid(cg, hitEntity))
                {
                    hitClient = hitEntity;
                }
            }

            if (hitClient >= 0)
            {
                if (hitClient != crosshairClientNum || now < crosshairLastTime)
                {
                    crosshairClientNum = hitClient;
                    crosshairStartTime = now;
                }
                else if (!crosshairVisible)
                {
                    crosshairStartTime = now;
                }
                crosshairLastTime = now;
                crosshairVisible = true;
            }
            else
            {
                crosshairVisible = false;
            }

            if ((uint)crosshairClientNum < LuiCodCgame.MAX_CLIENTS)
            {
                if (!IsPlayerAliveAndValid(cg, crosshairClientNum) || now < crosshairLastTime)
                {
                    crosshairClientNum = -1;
                    crosshairVisible = false;
                }
                else
                {
                    bool isEnemy = IsEnemyClient(myTeam, cg.clientinfo[crosshairClientNum].team);
                    int fadeIn = isEnemy ? enemyFadeIn : friendlyFadeIn;
                    int fadeOut = isEnemy ? enemyFadeOut : friendlyFadeOut;
                    float alpha = ComputeFadeAlpha(now, crosshairVisible, crosshairStartTime, crosshairLastTime, fadeIn, fadeOut);
                    if (alpha > 0.001f)
                    {
                        if (TryResolveHeadPos(cg, crosshairClientNum, tryGetHeadPos, out Vector3 headPos))
                        {
                            float distSq = Vector3.DistanceSquared(headPos, viewOrigin);
                            results.Add(new LuiCodOverheadNameEntry(crosshairClientNum, headPos, alpha, isEnemy, distSq));
                        }
                    }
                    else if (!crosshairVisible)
                    {
                        crosshairClientNum = -1;
                    }
                }
            }
        }
        else
        {
            crosshairClientNum = -1;
            crosshairVisible = false;
        }

        // 2. Friendly overhead scan (CG_DrawFriendlyNames).
        if (drawFriendlyNames)
        {
            for (int slot = 0; slot < LuiCodCgame.MAX_CLIENTS; ++slot)
            {
                ref OverheadFadeState state = ref overheadFade[slot];
                if (slot == viewedClientNum && !thirdPerson)
                {
                    state = default;
                    continue;
                }
                if (!IsPlayerAliveAndValid(cg, slot))
                {
                    state = default;
                    continue;
                }

                int targetTeam = cg.clientinfo[slot].team;
                bool isFriendly = (myTeam != TEAM_FREE && myTeam == targetTeam) ||
                    (myTeam == TEAM_SPECTATOR && targetTeam != TEAM_SPECTATOR);
                if (!isFriendly)
                {
                    state = default;
                    continue;
                }

                if (!TryResolveHeadPos(cg, slot, tryGetHeadPos, out Vector3 headPos))
                {
                    state.Visible = false;
                    continue;
                }

                if (now < state.LastTime)
                    state = default;

                Vector3 delta = headPos - viewOrigin;
                float distSq = delta.LengthSquared();
                bool visible = Vector3.Dot(delta, forward) > 0.0f && distSq <= maxDistSq;
                if (visible && !drawThroughWalls && hasLineOfSight is not null)
                    visible = hasLineOfSight(viewOrigin, headPos, viewedClientNum);

                if (visible)
                {
                    if (!state.Visible)
                        state.StartTime = now;
                    state.LastTime = now;
                    state.Visible = true;
                }
                else
                {
                    state.Visible = false;
                }

                float alpha = ComputeFadeAlpha(now, state.Visible, state.StartTime, state.LastTime, friendlyFadeIn, friendlyFadeOut);
                if (alpha <= 0.001f)
                {
                    if (!state.Visible)
                        state.LastTime = 0;
                    continue;
                }

                MergeEntry(results, new LuiCodOverheadNameEntry(slot, headPos, alpha, false, distSq));
            }
        }

        if (results.Count == 0)
            return Array.Empty<LuiCodOverheadNameEntry>();

        // Sort back-to-front by DistanceSq so closer names draw on top of farther names.
        results.Sort(static (a, b) => b.DistanceSq.CompareTo(a.DistanceSq));
        return results;
    }

    static bool IsPlayerAliveAndValid(LuiCodCgame cg, int slot)
    {
        if ((uint)slot >= (uint)cg.clientinfo.Length || !cg.clientinfo[slot].infoValid)
            return false;
        LuiCodCEntity cent = cg.clientEntities[slot];
        if (cent.nextStateType != 0 && cent.nextStateType != ET_PLAYER)
            return false;
        if ((cent.nextStateLerpEFlags & (EF_DEAD | EF_NODRAW)) != 0)
            return false;
        return true;
    }

    static bool IsEnemyClient(int myTeam, int targetTeam)
    {
        if (myTeam == TEAM_SPECTATOR)
            return false;
        if (myTeam == TEAM_FREE)
            return true;
        return targetTeam != myTeam;
    }

    static bool TryResolveHeadPos(LuiCodCgame cg, int slot, Func<int, Vector3?>? tryGetHeadPos, out Vector3 headPos)
    {
        if (tryGetHeadPos?.Invoke(slot) is { } tagPos)
        {
            headPos = tagPos + new Vector3(0.0f, 0.0f, 10.0f);
            return true;
        }
        LuiCodCEntity cent = cg.clientEntities[slot];
        if (cent.poseOriginValid)
        {
            headPos = cent.poseOrigin + new Vector3(0.0f, 0.0f, 82.0f);
            return true;
        }
        headPos = default;
        return false;
    }

    static float ComputeFadeAlpha(int now, bool visible, int startTime, int lastTime, int fadeInMs, int fadeOutMs)
    {
        if (visible)
        {
            if (fadeInMs <= 0)
                return 1.0f;
            return Math.Clamp((float)(now - startTime) / fadeInMs, 0.0f, 1.0f);
        }

        if (lastTime <= 0 || fadeOutMs <= 0)
            return 0.0f;

        int elapsed = now - lastTime;
        if (elapsed >= fadeOutMs)
            return 0.0f;

        float peak = fadeInMs <= 0 ? 1.0f : Math.Clamp((float)(lastTime - startTime) / fadeInMs, 0.0f, 1.0f);
        float outFrac = Math.Clamp(1.0f - (float)elapsed / fadeOutMs, 0.0f, 1.0f);
        return peak * outFrac;
    }

    static void MergeEntry(List<LuiCodOverheadNameEntry> list, LuiCodOverheadNameEntry entry)
    {
        for (int i = 0; i < list.Count; ++i)
        {
            if (list[i].ClientNum == entry.ClientNum)
            {
                if (entry.Alpha > list[i].Alpha)
                    list[i] = list[i] with { Alpha = entry.Alpha, HeadWorldPos = entry.HeadWorldPos, DistanceSq = entry.DistanceSq };
                return;
            }
        }
        list.Add(entry);
    }

    static bool DvarBool(Dvars? dvars, ReadOnlySpan<byte> name, bool fallback) =>
        dvars?.Dvar_FindVar(name) is { } d ? Dvars.Dvar_GetBool(d) : fallback;

    static int DvarInt(Dvars? dvars, ReadOnlySpan<byte> name, int fallback) =>
        dvars?.Dvar_FindVar(name) is { } d ? Dvars.Dvar_GetInt(d) : fallback;

    static float DvarFloat(Dvars? dvars, ReadOnlySpan<byte> name, float fallback) =>
        dvars?.Dvar_FindVar(name) is { } d ? Dvars.Dvar_GetFloat(d) : fallback;
}
