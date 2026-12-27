using System.Text;
using T6.Content.Loader;
using T6.Content.LuiCod;
using L = T6.Content.Loader.L;

namespace T6.Game;

internal static class T6LegacyUiAnimationOwnerTests
{
    [HudSuite("legacy-ui-animation-owner")]
    static void StateOwner(T6HudRig rig)
    {
        var memory = new XMemory();
        memory.Map(0x1000, 0x2000, "legacy UI authored-state fixture");
        const uint item = 0x1000, info = 0x1200, state = 0x1400, rectExpressions = 0x1600, parent = 0x1800;
        memory.W32(item + L.itemDef_s.animInfo, info);
        memory.W32(item + L.itemDef_s.parent, parent);
        memory.W32(item + L.itemDef_s.dataType, 1);
        memory.W32(item + L.itemDef_s.typeData, 0x1d00);
        F(0x1d00 + L.textDef_s.textscale, 1);
        F(state + L.animParamsDef_t.textScale, 3);
        memory.W32(item + L.windowDef_t.rectClient + L.rectDef_s.horzAlign, 7);
        memory.W32(item + L.windowDef_t.rectClient + L.rectDef_s.vertAlign, 9);
        F(item + L.windowDef_t.rectClient, 10);
        F(state + L.animParamsDef_t.rectClient, 110);
        F(item + L.windowDef_t.borderSize, 2);
        F(state + L.animParamsDef_t.borderSize, 6);
        F(item + L.windowDef_t.foreColor, -2);
        F(state + L.animParamsDef_t.foreColor, 4);
        var context = new FixtureContext();
        var owner = new LegacyUiAnimationOwner(memory, context);
        context.Time = 100;
        owner.Animate(item, state, 100);
        rig.CheckEqual(memory.F32(item + L.windowDef_t.rectClient), 10f, "start preserves captured rectangle");
        rig.CheckEqual(memory.U32(info + L.UIAnimInfo.animating), 1u, "display context clock mode");
        context.Time = 150;
        owner.Advance();
        rig.CheckEqual(memory.F32(item + L.windowDef_t.rectClient), 60f, "midpoint rectangle interpolation");
        rig.CheckEqual(memory.F32(item + L.windowDef_t.borderSize), 4f, "border interpolation");
        rig.CheckEqual(memory.F32(0x1d00 + L.textDef_s.textscale), 2f, "authored text scale interpolates through textDef");
        rig.CheckEqual(memory.F32(item + L.windowDef_t.foreColor), 1f, "color lerp clamps after interpolation");
        rig.CheckEqual(memory.U32(item + L.windowDef_t.rectClient + L.rectDef_s.horzAlign), 7u, "alignment is not interpolated");
        rig.CheckEqual(memory.U32(item + L.windowDef_t.rectClient + L.rectDef_s.vertAlign), 9u, "vertical alignment survives");
        context.Time = 200;
        owner.Advance();
        rig.CheckEqual(memory.F32(item + L.windowDef_t.rectClient), 110f, "completion publishes target");
        rig.CheckEqual(memory.U32(info + L.UIAnimInfo.animating), 0u, "completion retires interpolation");
        byte[] completed = memory.Span(info, L.UIAnimInfo.Size).ToArray();
        owner.Advance();
        rig.Check(memory.Span(info, L.UIAnimInfo.Size).SequenceEqual(completed), "completed owner is not updated again");

        // Expression capture adds parent X/Y on an idle item. Subsequent lerp
        // evaluates the live expression target without that capture adjustment.
        memory.W32(item + L.itemDef_s.rectExpData, rectExpressions);
        memory.W32(rectExpressions + L.ExpressionStatement.filename, 0x1f00);
        F(parent + L.windowDef_t.rect, 5);
        context.Expression = 20;
        context.Time = 300;
        owner.Animate(item, state, 100);
        rig.CheckEqual(memory.F32(info + L.UIAnimInfo.currentAnimState + L.animParamsDef_t.rectClient), 25f,
            "idle expression capture adds parent origin");
        context.Time = 350;
        owner.Advance();
        rig.CheckEqual(memory.F32(item + L.windowDef_t.rectClient), 22.5f, "expression controls live lerp target");
        F(item + L.windowDef_t.rect, 33);
        owner.Animate(item, state, 100);
        rig.CheckEqual(memory.F32(info + L.UIAnimInfo.currentAnimState + L.animParamsDef_t.rectClient), 33f,
            "interrupted expression captures published absolute rect");

        // The first case-insensitive onEnter event runs once, after properties
        // update and retirement; painting belongs to the later Menu_Paint phase.
        const uint eventHandler = 0x1a00, eventName = 0x1b00;
        Encoding.Latin1.GetBytes("OnEnTeR\0").CopyTo(memory.Span(eventName, 8));
        memory.W32(eventHandler + L.GenericEventHandler.name, eventName);
        memory.W32(eventHandler + L.GenericEventHandler.eventScript, 0x1c00);
        memory.W32(state + L.animParamsDef_t.onEvent, eventHandler);
        owner.Animate(item, state, 0);
        rig.CheckEqual(context.Events, 1, "zero-duration animation executes real event owner immediately");
        rig.CheckEqual(context.LastScript, 0x1c00u, "authored GenericEventScript pointer is preserved");
        owner.Advance();
        rig.CheckEqual(context.Events, 1, "completion event does not repeat");

        context.Scale = 2;
        owner.Animate(item, state, 100);
        rig.CheckEqual(memory.I32(info + L.UIAnimInfo.animDuration), 50, "speed scale converts duration");
        context.Time -= 1;
        owner.Advance();
        rig.CheckEqual(memory.U32(info + L.UIAnimInfo.animating), 0u, "negative elapsed time completes using duration");
        context.Scale = 0;
        owner.Animate(item, state, 1);
        rig.CheckEqual(memory.I32(info + L.UIAnimInfo.animDuration), int.MinValue, "x86 indefinite conversion for zero scale");

        context.Scale = 1;
        context.System = 500;
        owner.Animate(item, state, 100, true);
        rig.CheckEqual(memory.U32(info + L.UIAnimInfo.animating), 2u, "system clock mode remains separate");
        context.System = 600;
        owner.Advance();
        rig.CheckEqual(memory.U32(info + L.UIAnimInfo.animating), 0u, "system clock completion");

        context.Reject = true;
        byte[] prior = memory.Span(info, L.UIAnimInfo.Size).ToArray();
        bool rejected = false;
        try { owner.Animate(item, state, 100); }
        catch (InvalidOperationException) { rejected = true; }
        rig.Check(rejected, "missing display capability rejects animation");
        rig.Check(memory.Span(info, L.UIAnimInfo.Size).SequenceEqual(prior), "capability rejection precedes authored-state mutation");
        context.Reject = false;
        owner.Animate(item, state, 100);
        int eventsBeforeRetire = context.Events;
        owner.Clear();
        rig.CheckEqual(memory.U32(info + L.UIAnimInfo.animating), 0u, "display-context retirement clears active state before zone release");
        rig.CheckEqual(context.Events, eventsBeforeRetire, "retirement does not synthesize completion event");
        void F(uint address, float value) => memory.W32(address, BitConverter.SingleToUInt32Bits(value));
    }

    // Explicit recording fixture, not a live display context or rendering proof.
    sealed class FixtureContext : ILegacyUiAnimationContext
    {
        internal int Time, System, Events;
        internal float Scale = 1, Expression;
        internal uint LastScript;
        internal bool Reject;
        public int RealTime => Time;
        public int SystemTime => System;
        public float SpeedScale => Scale;
        public void RequireItemOwner(uint item, uint targetState)
        { if (Reject) throw new InvalidOperationException("fixture capability rejection"); }
        public float EvaluateExpression(uint item, uint expression) => Expression;
        public void RunEventScript(uint item, uint script) { ++Events; LastScript = script; }
    }
}
