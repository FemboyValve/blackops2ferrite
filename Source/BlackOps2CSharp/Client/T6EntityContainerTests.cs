using System.Numerics;
using T6.Content.Hks;
using T6.Content.LuiCod;
using HL = T6.Content.Hks.HL;

namespace T6.Game;

// P-05b: the LUI entity container's layout math (Lui/LuiElementEntityContainer.cs) against retail. The oracle rows
// (T6EntityContainerOracle.g.cs) are t6mp's 0098d210 (one state's placement: WorldPosToLUIPos 0058ad80, the distance
// scale, the edge clamp 0098cc00 with its events, the target fade 0098cfe0 and the fade clock 0098cb90 / 0098cb20) or
// 0098d0d0 (the stop-updating alpha refresh) run whole in unicorn by Tests/ViewOracle/entity_container_oracle.py on
// random cgame, cgs, placement, dvar, entity and element states. Each row holds the inputs and what retail left: the
// state's global rectangle and alpha, the element's flags and option word, cg.waypointFadeTime and the event it sent.
// The replay builds the same state in the port's model and compares bit for bit.
internal static partial class T6EntityContainerTests
{
    static float F(uint bits) => BitConverter.UInt32BitsToSingle(bits);

    static readonly string[] DvarNames =
    [
        "r_dualPlayActive", "waypointOffscreenPointerHeight", "waypointOffscreenPointerDistance", "waypointOffscreenPadLeft",
        "waypointOffscreenPadRight", "waypointOffscreenPadTop", "waypointOffscreenPadBottom",
        "waypointOffscreenRoundedCorners", "waypointOffscreenCornerRadius", "waypointTimeFade", "waypointDistFade", "dedicated",
    ];

    [HudSuite("entity-container-oracle")]
    static void EntityContainerOracle(T6HudRig rig)
    {
        var engine = rig.ClientEngine;
        using var scope = engine.Enter();
        var dvars = DvarNames.Select(n => Dvars.Current.Dvar_FindVar(System.Text.Encoding.Latin1.GetBytes(n))
            ?? throw new InvalidOperationException($"dvar {n} is not registered")).ToArray();
        var savedValues = dvars.Select(d => d.Current).ToArray();
        var savedCg = engine.cgArray;
        var savedCgs = engine.cgsArray;
        var savedPose = engine.CgameEntityPose;
        var savedPlace = engine.hudDraw.scrPlaceView[0];
        var memory = Hks.M;
        uint element = memory.SysAlloc((uint)HL.LUIElement.Size, 16, "entity-container-oracle element");
        uint stateBlock = memory.SysAlloc((uint)HL.LUIAnimationState.Size, 16, "entity-container-oracle state");
        int compared = 0, mismatches = 0, clampedEvents = 0, unclampedEvents = 0, holds = 0;
        try
        {
            for (int row = 0; row < Oracle.Length / OracleRow; ++row)
            {
                ReadOnlySpan<uint> c = Oracle.AsSpan(row * OracleRow, OracleRow);
                bool hold = c[0] != 0, stateIsElement = c[1] != 0;
                var cg = engine.cgArray = new LuiCodCgame { time = (int)c[35], waypointFadeTime = (int)c[36] };
                engine.cgsArray = new LuiCodCgs { viewAspect = F(c[37]) };
                for (int i = 0; i < 3; ++i) cg.refdefVieworg[i] = F(c[4 + i]);
                for (int i = 0; i < 9; ++i) cg.refdefViewaxis[i] = F(c[7 + i]);
                cg.refdefTanHalfFovX = F(c[16]);
                cg.refdefTanHalfFovY = F(c[17]);
                cg.refdefFovX = F(c[18]);
                cg.predictedPlayerState.fWeaponPosFrac = F(c[34]);
                engine.hudDraw.scrPlaceView[0] = new LuiCodScreenPlacement
                {
                    scaleVirtualToReal = new Vector2(F(c[44]), F(c[45])),
                    realViewportSize = new Vector2(F(c[38]), F(c[39])),
                    realTweakableMin = new Vector2(F(c[40]), F(c[41])),
                    realTweakableMax = new Vector2(F(c[42]), F(c[43])),
                };
                var origin = new Vector3(F(c[19]), F(c[20]), F(c[21]));
                short entNum = unchecked((short)c[3]);
                engine.CgameEntityPose = n => n == entNum ? new LuiCodCEntityPose(origin, Vector3.Zero, true)
                    : throw new InvalidOperationException($"row {row}: CG_GetEntity({n}) of another entity");
                dvars[0].Current.W0 = c[46];
                dvars[1].Current.W0 = c[47];
                dvars[2].Current.W0 = c[48];
                for (int i = 0; i < 4; ++i) dvars[3 + i].Current.W0 = c[49 + i];
                dvars[7].Current.W0 = c[53];
                dvars[8].Current.W0 = c[54];
                dvars[9].Current.W0 = c[55];
                dvars[10].Current.W0 = c[56];
                dvars[11].Current.W0 = 0;

                memory.Fill(element, 0, HL.LUIElement.Size);
                memory.Fill(stateBlock, 0, HL.LUIAnimationState.Size);
                memory.W32(element + (uint)HL.LUIElement.flags, c[33]);
                for (int i = 0; i < 4; ++i) memory.W32(element + (uint)HL.LUIElement.left + 4u * (uint)i, c[29 + i]);
                memory.W16(element + 0xb8, (ushort)c[3]);
                memory.W16(element + 0xba, (ushort)c[2]);
                for (int i = 0; i < 3; ++i) memory.W32(element + 0x120 + 4u * (uint)i, c[22 + i]);
                uint target = stateIsElement ? element : stateBlock;
                for (int i = 0; i < 4; ++i) memory.W32(target + (uint)HL.LUIAnimationState.left + 4u * (uint)i, c[25 + i]);

                if (hold)
                {
                    ++holds;
                    T6.Content.Lui.Lui.LUIElement_EntityContainerHoldAlpha(0, element, target);
                }
                else
                {
                    T6.Content.Lui.Lui.LUIElement_EntityContainerLayout_Internal(0, element, target, 0);
                }
                uint[] got =
                [
                    memory.U32(target + (uint)HL.LUIAnimationState.globalLeft), memory.U32(target + (uint)HL.LUIAnimationState.globalTop),
                    memory.U32(target + (uint)HL.LUIAnimationState.globalRight), memory.U32(target + (uint)HL.LUIAnimationState.globalBottom),
                    memory.U32(target + (uint)HL.LUIAnimationState.alpha), memory.U32(element + (uint)HL.LUIElement.flags),
                    memory.U16(element + 0xba), unchecked((uint)cg.waypointFadeTime),
                ];
                // The event the options' bit 5 transition stands for (the replay's L = 0 sends none; retail's hook recorded it).
                uint eventSent = ((c[2] ^ got[6]) & 0x20) == 0 ? 0u : (got[6] & 0x20) != 0 ? 1u : 2u;
                if (eventSent == 1) ++clampedEvents;
                if (eventSent == 2) ++unclampedEvents;
                ++compared;
                if (!got.AsSpan().SequenceEqual(c.Slice(57, 8)) || eventSent != c[65])
                {
                    ++mismatches;
                    if (mismatches <= 20)
                        Console.WriteLine($"row {row} (hold {c[0]}): port {string.Join(' ', got.Select(v => v.ToString("x8")))} event {eventSent}, " +
                            $"retail {string.Join(' ', c.Slice(57, 8).ToArray().Select(v => v.ToString("x8")))} event {c[65]}");
                }
            }
        }
        finally
        {
            for (int i = 0; i < dvars.Length; ++i) dvars[i].Current = savedValues[i];
            engine.cgArray = savedCg;
            engine.cgsArray = savedCgs;
            engine.CgameEntityPose = savedPose;
            engine.hudDraw.scrPlaceView[0] = savedPlace;
            memory.SysFree(element);
            memory.SysFree(stateBlock);
        }
        Console.WriteLine($"entity-container-oracle: {compared} rows compared ({holds} stop-updating refreshes, {clampedEvents} clamped / " +
            $"{unclampedEvents} unclamped events), {mismatches} mismatches");
        rig.CheckEqual(mismatches, 0, "0098d210 / 0098d0d0 match t6mp on every oracle row");
        rig.Check(compared > 500 && holds > 100 && clampedEvents > 50 && unclampedEvents > 10,
            "the oracle covers placements, refreshes and both edge events");
    }
}
