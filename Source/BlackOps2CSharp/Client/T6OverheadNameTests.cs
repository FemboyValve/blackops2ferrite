using System.Numerics;
using System.Text;
using T6.Content.Lui;
using T6.Content.LuiCod;

namespace T6.Game;

// Overhead friendly names and crosshair target names: scanner fade/sorting/LOS rules,
// distance scaling, relative team/colorblind colors, and CG_DrawOverheadNames_desc rendering.
internal static class T6OverheadNameTests
{
    [HudSuite("overhead-names")]
    static void OverheadNames(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var engine = rig.ClientEngine;
        var draw = engine.hudDraw;
        var dvars = Dvars.Current;
        var sink = (LuiRenderRecordingSink)Lui.RenderSink;
        var savedCg = engine.cgArray;
        var savedDebugTexts = draw.DebugDrawnTexts;
        try
        {
            dvars.CG_RegisterHudDvars_desc();
            var cg = engine.cgArray = new LuiCodCgame { clientNum = 0, drawHud = 1, time = 1000 };
            cg.nextSnap = new LuiCodSnapshot();
            cg.nextSnap.ps.clientNum = 0;
            cg.nextSnap.ps.pm_type = 0;
            cg.refdefVieworg[0] = 0.0f; cg.refdefVieworg[1] = 0.0f; cg.refdefVieworg[2] = 60.0f;
            cg.refdefViewaxis[0] = 1.0f; cg.refdefViewaxis[1] = 0.0f; cg.refdefViewaxis[2] = 0.0f;
            cg.refdefViewaxis[3] = 0.0f; cg.refdefViewaxis[4] = 1.0f; cg.refdefViewaxis[5] = 0.0f;
            cg.refdefViewaxis[6] = 0.0f; cg.refdefViewaxis[7] = 0.0f; cg.refdefViewaxis[8] = 1.0f;
            cg.refdefTanHalfFovX = 1.0f;
            cg.refdefTanHalfFovY = 0.5625f;

            // Local player (slot 0, team 1), two friendlies (slots 1, 2, team 1), one enemy (slot 3, team 2).
            SetupClient(cg, 0, team: 1, name: "Local", clan: "SOG", origin: new Vector3(0, 0, 0));
            SetupClient(cg, 1, team: 1, name: "Mason", clan: "SOG", origin: new Vector3(100, 0, 0));
            SetupClient(cg, 2, team: 1, name: "Woods", clan: "SOG", origin: new Vector3(400, 0, 0));
            SetupClient(cg, 3, team: 2, name: "Menendez", clan: "CRD", origin: new Vector3(250, 0, 0));

            var viewOrigin = new Vector3(0, 0, 60);
            var viewForward = Vector3.UnitX;

            // ---- 1. Friendly fade-in/out (0 / 1500 ms) + back-to-front sorting ----
            var scanner = new T6OverheadNameScanner();
            bool friendlyLos = true;
            var entries = scanner.Capture(cg, dvars, viewOrigin, viewForward, 0, 0, false,
                _ => null, null, (_, _, _) => friendlyLos);
            rig.Check(entries.Count == 2, $"both visible friendlies are captured ({entries.Count})");
            rig.Check(entries[0].ClientNum == 2 && entries[1].ClientNum == 1 && entries[0].DistanceSq > entries[1].DistanceSq,
                "entries are sorted back-to-front by DistanceSq");
            rig.Check(MathF.Abs(entries[0].Alpha - 1.0f) < 1e-4f && !entries[0].IsEnemy,
                "friendly fadeIn=0ms reaches full alpha immediately");

            // Lose LOS -> fades linearly over 1500 ms.
            friendlyLos = false;
            cg.time = 1750;
            entries = scanner.Capture(cg, dvars, viewOrigin, viewForward, 0, 0, false,
                _ => null, null, (_, _, _) => friendlyLos);
            rig.Check(entries.Count == 2 && MathF.Abs(entries[0].Alpha - 0.5f) < 1e-4f,
                $"friendly fadeOut=1500ms is 0.5 at +750ms ({(entries.Count > 0 ? entries[0].Alpha : -1f)})");

            cg.time = 2500;
            entries = scanner.Capture(cg, dvars, viewOrigin, viewForward, 0, 0, false,
                _ => null, null, (_, _, _) => friendlyLos);
            rig.Check(entries.Count == 0, "friendly overhead name expires at +1500ms");

            // ---- 2. Enemy crosshair fade-in/out (250 / 250 ms) ----
            scanner.Reset();
            int traceHit = 3;
            cg.time = 3000;
            entries = scanner.Capture(cg, dvars, viewOrigin, viewForward, 0, 0, false,
                _ => null, (_, _, _) => (traceHit, 0.25f), (_, _, _) => false);
            rig.Check(entries.Count == 0, "enemy crosshair name starts at alpha 0 at t+0ms (fadeIn=250ms)");

            cg.time = 3125;
            entries = scanner.Capture(cg, dvars, viewOrigin, viewForward, 0, 0, false,
                _ => null, (_, _, _) => (traceHit, 0.25f), (_, _, _) => false);
            rig.Check(entries.Count == 1 && entries[0].ClientNum == 3 && entries[0].IsEnemy &&
                MathF.Abs(entries[0].Alpha - 0.5f) < 1e-4f,
                $"enemy crosshair name reaches alpha 0.5 at +125ms ({(entries.Count > 0 ? entries[0].Alpha : -1f)})");

            cg.time = 3250;
            entries = scanner.Capture(cg, dvars, viewOrigin, viewForward, 0, 0, false,
                _ => null, (_, _, _) => (traceHit, 0.25f), (_, _, _) => false);
            rig.Check(entries.Count == 1 && MathF.Abs(entries[0].Alpha - 1.0f) < 1e-4f,
                "enemy crosshair name reaches alpha 1.0 at +250ms");

            traceHit = -1;
            cg.time = 3375;
            entries = scanner.Capture(cg, dvars, viewOrigin, viewForward, 0, 0, false,
                _ => null, (_, _, _) => (traceHit, 1.0f), (_, _, _) => false);
            rig.Check(entries.Count == 1 && MathF.Abs(entries[0].Alpha - 0.5f) < 1e-4f,
                "enemy crosshair name fades out to 0.5 at +125ms after leaving crosshair");

            cg.time = 3500;
            entries = scanner.Capture(cg, dvars, viewOrigin, viewForward, 0, 0, false,
                _ => null, (_, _, _) => (traceHit, 1.0f), (_, _, _) => false);
            rig.Check(entries.Count == 0, "enemy crosshair name expires at +250ms after leaving crosshair");

            // ---- 3. Distance clamping (NearDist=64, FarDist=512, FarScale=0.7) ----
            float nearScale = LuiCodHudDraw.OverheadDistanceScale(32.0f * 32.0f, 64.0f, 512.0f, 0.7f);
            float midScale = LuiCodHudDraw.OverheadDistanceScale(288.0f * 288.0f, 64.0f, 512.0f, 0.7f);
            float farScale = LuiCodHudDraw.OverheadDistanceScale(900.0f * 900.0f, 64.0f, 512.0f, 0.7f);
            rig.Check(MathF.Abs(nearScale - 1.0f) < 1e-4f, $"near distance clamps to 1.0 ({nearScale})");
            rig.Check(MathF.Abs(midScale - 0.85f) < 1e-4f, $"midpoint distance interpolates to 0.85 ({midScale})");
            rig.Check(MathF.Abs(farScale - 0.7f) < 1e-4f, $"far distance clamps to FarScale 0.7 ({farScale})");

            // ---- 4. Team, enemy, and colorblind color selection ----
            Span<float> expected = stackalloc float[4];
            cg.colorBlindAssist = 0;
            Vector4 myCol = draw.CG_RelativeTeamColor(cg, isEnemy: false, alpha: 0.8f);
            Dvars.Dvar_GetUnpackedColor(dvars.Dvar_FindVar("g_TeamColor_MyTeam"u8)!, expected);
            rig.Check(ColorsClose(myCol, expected, 0.8f), "friendly color matches g_TeamColor_MyTeam with entry alpha");

            Vector4 enemyCol = draw.CG_RelativeTeamColor(cg, isEnemy: true, alpha: 0.6f);
            Dvars.Dvar_GetUnpackedColor(dvars.Dvar_FindVar("g_TeamColor_EnemyTeam"u8)!, expected);
            rig.Check(ColorsClose(enemyCol, expected, 0.6f), "enemy color matches g_TeamColor_EnemyTeam with entry alpha");

            cg.colorBlindAssist = 1;
            Vector4 myAlt = draw.CG_RelativeTeamColor(cg, isEnemy: false, alpha: 0.75f);
            Dvars.Dvar_GetUnpackedColor(dvars.Dvar_FindVar("g_TeamColor_MyTeamAlt"u8)!, expected);
            rig.Check(ColorsClose(myAlt, expected, 0.75f), "colorblind friendly color matches g_TeamColor_MyTeamAlt");

            Vector4 enemyAlt = draw.CG_RelativeTeamColor(cg, isEnemy: true, alpha: 0.5f);
            Dvars.Dvar_GetUnpackedColor(dvars.Dvar_FindVar("g_TeamColor_EnemyTeamAlt"u8)!, expected);
            rig.Check(ColorsClose(enemyAlt, expected, 0.5f), "colorblind enemy color matches g_TeamColor_EnemyTeamAlt");
            cg.colorBlindAssist = 0;

            // ---- 5. CG_DrawOverheadNames_desc emits text draw commands ----
            var env = new LuiCodHudDraw.ViewEnvironment(1280, 720, 1.0f, 1.0f, 1.0f, false, false, false, 0.0f, 0.0f);
            draw.ScrPlace_SetupFloatViewport(draw.scrPlaceView[0], env, 0.0f, 0.0f, 1280.0f, 720.0f, false);

            var drawnTexts = new List<string>();
            draw.DebugDrawnTexts = drawnTexts;
            var renderEntries = new[]
            {
                new LuiCodOverheadNameEntry(1, new Vector3(150, 0, 82), 1.0f, false, 150.0f * 150.0f),
            };

            // teamIndicator = 0: full [clan]name
            cg.teamIndicator = 0;
            sink.Clear();
            drawnTexts.Clear();
            draw.CG_DrawOverheadNames_desc(0, renderEntries);
            rig.Check(sink.Count(LuiRenderCommandKind.DrawUIQuads) > 0 && drawnTexts.Contains("[SOG]Mason"),
                $"CG_DrawOverheadNames_desc draws [clan]name ({string.Join(", ", drawnTexts)})");

            // teamIndicator = 1: name only
            cg.teamIndicator = 1;
            sink.Clear();
            drawnTexts.Clear();
            draw.CG_DrawOverheadNames_desc(0, renderEntries);
            rig.Check(drawnTexts.Count == 1 && drawnTexts[0] == "Mason",
                $"teamIndicator=1 draws name only ({string.Join(", ", drawnTexts)})");

            // teamIndicator = 2: rank icon only (no name text)
            cg.teamIndicator = 2;
            sink.Clear();
            drawnTexts.Clear();
            draw.CG_DrawOverheadNames_desc(0, renderEntries);
            rig.Check(drawnTexts.Count == 0, "teamIndicator=2 omits name text");

            // Intermission / drawHud=0 gates suppress drawing.
            cg.teamIndicator = 0;
            cg.nextSnap.ps.pm_type = 6;
            sink.Clear();
            drawnTexts.Clear();
            draw.CG_DrawOverheadNames_desc(0, renderEntries);
            rig.Check(sink.Count(LuiRenderCommandKind.DrawUIQuads) == 0 && drawnTexts.Count == 0,
                "intermission (pm_type=6) suppresses overhead name drawing");

            cg.nextSnap.ps.pm_type = 0;
            cg.drawHud = 0;
            sink.Clear();
            drawnTexts.Clear();
            draw.CG_DrawOverheadNames_desc(0, renderEntries);
            rig.Check(sink.Count(LuiRenderCommandKind.DrawUIQuads) == 0 && drawnTexts.Count == 0,
                "drawHud=0 suppresses overhead name drawing");
        }
        finally
        {
            draw.DebugDrawnTexts = savedDebugTexts;
            engine.cgArray = savedCg;
        }
    }

    static void SetupClient(LuiCodCgame cg, int slot, int team, string name, string clan, Vector3 origin)
    {
        var ci = cg.clientinfo[slot];
        ci.infoValid = true;
        ci.team = team;
        ci.name = Encoding.Latin1.GetBytes(name);
        ci.clanAbbrev = Encoding.Latin1.GetBytes(clan);
        ci.rank = 1;
        ci.prestige = 0;

        var cent = cg.clientEntities[slot];
        cent.poseOrigin = origin;
        cent.poseOriginValid = true;
        cent.nextStateType = 1;
        cent.nextStateLerpEFlags = 0;
    }

    static bool ColorsClose(Vector4 actual, ReadOnlySpan<float> expectedRgb, float expectedAlpha) =>
        MathF.Abs(actual.X - expectedRgb[0]) < 1e-3f &&
        MathF.Abs(actual.Y - expectedRgb[1]) < 1e-3f &&
        MathF.Abs(actual.Z - expectedRgb[2]) < 1e-3f &&
        MathF.Abs(actual.W - expectedAlpha) < 1e-4f;
}
