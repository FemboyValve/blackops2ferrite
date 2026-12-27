using System.Numerics;
using T6.Content.Hks;
using T6.Content.LuiCod;

namespace T6.Game;

// P-05: the compass objective icon (t6mp 004b4690, Lui/LuiElementCompassObjectives.cs) against retail. The oracle rows
// (T6CompassObjectiveOracle.g.cs) are t6mp's 004b4690 run whole in unicorn by Tests/ViewOracle/compass_objective_oracle.py
// on random cgame, element, objective, map-info, dvar and entity states; each row holds the inputs and what retail did:
// no draw, the faction-colour stop (0040aa70, which the port traps), or the arguments 005ace00 received. The replay builds
// the same state in the port's model and compares the draw bit for bit.
internal static partial class T6CompassObjectiveTests
{
    static float F(uint bits) => BitConverter.UInt32BitsToSingle(bits);

    [HudSuite("compass-objective-oracle")]
    static void CompassObjectiveOracle(T6HudRig rig)
    {
        var engine = rig.ClientEngine;
        using var scope = engine.Enter();
        var assets = T6.Content.Lui.Lui.Assets
            ?? throw new InvalidOperationException("the rig has no LUI material registry");
        uint[] handles = OracleMaterialNames.Select(n =>
        {
            uint m = assets.FindMaterial(System.Text.Encoding.Latin1.GetBytes(n));
            return m != 0 ? m : assets.DefaultMaterial;
        }).ToArray();
        rig.Check(handles.Distinct().Count() == handles.Length && !handles.Contains(assets.DefaultMaterial),
            "the oracle's material names are distinct registered materials of the zones");
        rig.CheckEqual(engine.GamerProfile.GamerProfile_GetInt(0x61, LuiCodSeam.Com_LocalClient_GetControllerIndex(0)), 0,
            "PROFILE_SHOUTCASTER_MAP_ICON_COLORS is 0 (the oracle's 00535ca0)");

        Dvars.Current.CG_RegisterHudDvars_desc();   // hud_enable (CG_Init 00506e61), which CG_FadeCompass reads
        string[] dvarNames = ["compassMaxRange", "compassObjectiveWidth", "compassObjectiveHeight", "g_TeamColor_MyTeamAlt",
                              "g_TeamColor_EnemyTeamAlt", "hud_enable"];
        var dvars = dvarNames.Select(n => Dvars.Current.Dvar_FindVar(System.Text.Encoding.Latin1.GetBytes(n))
            ?? throw new InvalidOperationException($"dvar {n} is not registered")).ToArray();
        var savedValues = dvars.Select(d => d.Current).ToArray();
        var savedCg = engine.cgArray;
        var savedPose = engine.CgameEntityPose;
        int compared = 0, mismatches = 0, traps = 0, empty = 0;
        try
        {
            dvars[5].Current.W0 = 1;   // hud_enable: CG_FadeCompass gives 1.0, as the oracle's 006c2a00
            for (int row = 0; row < Oracle.Length / OracleRow; ++row)
            {
                ReadOnlySpan<uint> c = Oracle.AsSpan(row * OracleRow, OracleRow);
                int compassType = (int)c[0], slot = (int)c[1], index = (int)c[4];
                bool stencil = c[2] != 0, client = c[3] != 0;
                var cg = engine.cgArray = new LuiCodCgame { time = 1000, drawHud = 1 };
                var snap = new LuiCodSnapshot();
                cg.nextSnap = snap;
                cg.clientNum = (int)c[28];
                snap.ps.clientNum = (int)c[29];
                foreach (var info in cg.clientinfo)
                    info.infoValid = true;
                cg.clientinfo[(int)c[29]].infoValid = c[30] != 0;
                cg.clientinfo[(int)c[29]].team = (int)c[31];
                cg.clientinfo[(int)c[28]].team = (int)c[32];
                for (int i = 0; i < 3; ++i) cg.refdefVieworg[i] = F(c[33 + i]);
                cg.refdefViewAngles[1] = F(c[36]);
                cg.compassNorth[0] = F(c[37]); cg.compassNorth[1] = F(c[38]);
                cg.compassMapUpperLeft[0] = F(c[39]); cg.compassMapUpperLeft[1] = F(c[40]);
                cg.compassMapWorldSize[0] = F(c[41]); cg.compassMapWorldSize[1] = F(c[42]);
                cg.colorBlindAssist = (byte)c[43];
                cg.scramblerEnemyAlpha = F(c[44]);
                cg.globalScramblerActive = 0;
                cg.inKillCam = (int)c[45];
                dvars[0].Current.W0 = c[46]; dvars[1].Current.W0 = c[47]; dvars[2].Current.W0 = c[48];
                dvars[3].Current.W0 = c[49]; dvars[4].Current.W0 = c[50];
                var objective = client ? cg.clientObjectives[index] : cg.predictedObjectives[index];
                objective.state = 1;
                for (int i = 0; i < 3; ++i) objective.origin[i] = F(c[13 + i]);
                objective.entNum = unchecked((short)c[16]);
                objective.size[0] = F(c[17]); objective.size[1] = F(c[18]);
                objective.icon = unchecked((int)c[19]);
                objective.ownerNum = unchecked((short)c[20]);
                objective.teamNum = (byte)c[21];
                int bank = index + (client ? 32 : 0);
                for (int s = 0; s < 2; ++s)
                {
                    var info = cg.objectiveMapInfo[bank * 2 + s];
                    uint name = c[22 + s * 3];
                    info.icon = name == 0 ? 0 : handles[name - 1];
                    info.iconSize = F(c[23 + s * 3]);
                    info.flags = (byte)c[24 + s * 3];
                }
                var entity = new LuiCodCEntityPose(new Vector3(F(c[51]), F(c[52]), F(c[53])),
                    new Vector3(F(c[54]), F(c[55]), F(c[56])), (c[57] & 2) != 0);
                engine.CgameEntityPose = n => n == objective.entNum ? entity
                    : throw new InvalidOperationException($"row {row}: CG_GetEntity({n}) of another entity");
                int iconConfig = 0x82a + objective.icon;
                bool setConfig = (uint)(objective.icon - 1) <= 0xfe;
                if (setConfig)
                    engine.gameState.Modified(iconConfig, c[58] == 0 ? Array.Empty<byte>() : System.Text.Encoding.Latin1.GetBytes(OracleMaterialNames[c[58] - 1]));
                Span<float> rect = [F(c[5]), F(c[6]), F(c[7]), F(c[8])];
                Span<float> color = [F(c[9]), F(c[10]), F(c[11]), F(c[12])];
                uint result = c[59];
                try
                {
                    var draw = T6.Content.Lui.Lui.LUIX_CompassObjective(0, cg, slot, rect, color, objective, bank, compassType, stencil);
                    if (result == 2)
                    {
                        ++mismatches;
                        Console.WriteLine($"row {row}: retail stops at the faction colour (return {c[60]:x8}), the port went on");
                    }
                    else if (draw is not { } d)
                    {
                        if (result != 0) { ++mismatches; Console.WriteLine($"row {row}: retail draws, the port does not"); }
                        else ++empty;
                    }
                    else if (result == 0)
                    {
                        ++mismatches;
                        Console.WriteLine($"row {row}: the port draws, retail does not");
                    }
                    else
                    {
                        uint[] got = [BitConverter.SingleToUInt32Bits(d.Left), BitConverter.SingleToUInt32Bits(d.Top),
                                      BitConverter.SingleToUInt32Bits(d.Right), BitConverter.SingleToUInt32Bits(d.Bottom),
                                      BitConverter.SingleToUInt32Bits(d.R), BitConverter.SingleToUInt32Bits(d.G),
                                      BitConverter.SingleToUInt32Bits(d.B), BitConverter.SingleToUInt32Bits(d.A),
                                      BitConverter.SingleToUInt32Bits(d.Angle)];
                        uint wantMaterial = c[60] == 0 ? 0 : handles[c[60] - 1];
                        bool same = d.Material == wantMaterial && got.AsSpan().SequenceEqual(c.Slice(61, 9));
                        ++compared;
                        if (!same)
                        {
                            ++mismatches;
                            Console.WriteLine($"row {row}: port {string.Join(' ', got.Select(v => v.ToString("x8")))} material {d.Material:x}, " +
                                $"retail {string.Join(' ', c.Slice(61, 9).ToArray().Select(v => v.ToString("x8")))} material {wantMaterial:x}");
                        }
                    }
                }
                catch (HksTrapException e) when (e.Address is 0x004b497c or 0x004b4dc9)
                {
                    // 0040aa70 returns to 004b4981 / 004b4dce; the port traps at the call.
                    if (result == 2 && c[60] == e.Address + 5) ++traps;
                    else { ++mismatches; Console.WriteLine($"row {row}: the port traps at {e.Address:x8}, retail result {result} {c[60]:x8}"); }
                }
                finally
                {
                    if (setConfig)
                        engine.gameState.Modified(iconConfig, []);
                }
            }
        }
        finally
        {
            for (int i = 0; i < dvars.Length; ++i) dvars[i].Current = savedValues[i];
            engine.cgArray = savedCg;
            engine.CgameEntityPose = savedPose;
        }
        Console.WriteLine($"compass-objective-oracle: {Oracle.Length / OracleRow} rows: {compared} draws compared, {empty} not drawn, " +
            $"{traps} faction-colour traps, {mismatches} mismatches");
        rig.CheckEqual(mismatches, 0, "004b4690 matches t6mp on every oracle row");
        rig.Check(compared > 100 && traps > 0 && empty > 100, "the oracle covers draws, no-draws and the faction-colour stop");
    }
}
