using System.Text;
using T6.Content.Loader;
using T6.Content.LuiCod;
using L = T6.Content.Loader.L;

namespace T6.Game;

internal static class T6LegacyUiDisplayOwnersTests
{
    [HudSuite("legacy-ui-event-script-owner")]
    static void Events(T6HudRig rig)
    {
        var z = new XMemory(); z.Map(0x1000, 0x3000, "legacy event fixture");
        var actions = new List<string>(); var errors = new List<string>();
        int expressions = 0;
        var owner = new LegacyUiEventScriptOwner(z, (item, exp) => { ++expressions; return true; },
            (item, text) => actions.Add(text), errors.Add);
        // Unconditional script, true condition, reused outcome, false prerequisite,
        // absent prior prerequisite, and unconditional type-3 construct.
        for (int i = 0; i < 6; ++i)
        {
            uint s = 0x1000u + (uint)i * 0x40;
            uint text = 0x2000u + (uint)i * 0x20;
            Encoding.ASCII.GetBytes($"action{i}\0").CopyTo(z.Span(text, 8));
            z.W32(s + L.GenericEventScript.action, text);
            z.W32(s + L.GenericEventScript.next, i == 5 ? 0 : s + 0x40);
            if (i == 0) continue;
            z.W32(s + L.GenericEventScript.blockID, (uint)(i == 2 ? 1 : i));
            z.W32(s + L.GenericEventScript.constructID, 1);
            z.W32(s + L.GenericEventScript.condition + L.ExpressionStatement.filename, 0x2000);
            z.Span(s + L.GenericEventScript.fireOnTrue, 1)[0] = 1;
        }
        z.W32(0x10c0 + L.GenericEventScript.prerequisites, 0x2400);
        z.W32(0x2400 + L.ScriptCondition.blockID, 1);
        z.W32(0x2400 + L.ScriptCondition.constructID, 1); // wants false, actual true
        z.W32(0x1100 + L.GenericEventScript.prerequisites, 0x2420);
        z.W32(0x2420 + L.ScriptCondition.blockID, 99);
        z.W32(0x2420 + L.ScriptCondition.constructID, 1);
        z.W32(0x1140 + L.GenericEventScript.type, 3);
        owner.Run(0x3000, 0x1000);
        rig.Check(actions.SequenceEqual(new[] { "action0", "action1", "action2", "action5" }),
            "linked event conditions, first matching construct and prerequisites control actions");
        rig.CheckEqual(expressions, 1, "reused outcomes and rejected prerequisites do not reevaluate expressions");
        rig.CheckEqual(errors.Count, 0, "bounded authored chain needs no overflow diagnostics");
        // A false branch sees a false earlier outcome and executes when fireOnTrue is false.
        actions.Clear(); expressions = 0;
        z.Span(0x1040 + L.GenericEventScript.fireOnTrue, 1)[0] = 0;
        owner.Run(0x3000, 0x1000);
        rig.Check(actions.SequenceEqual(new[] { "action0", "action3", "action5" }),
            "false prerequisite accepts a recorded non-firing construct");
        rig.CheckEqual(expressions, 2, "false prerequisite admits its own condition evaluation");
        z.W32(0x1140 + L.GenericEventScript.next, 0x1000);
        bool cycle = false;
        try { owner.Run(0x3000, 0x1000); } catch (ZoneMemoryException) { cycle = true; }
        rig.Check(cycle, "cyclic zone event storage fails explicitly");
    }

    [HudSuite("legacy-ui-position-owner")]
    static void Position(T6HudRig rig)
    {
        var z = new XMemory(); z.Map(0x1000, 0x3000, "legacy position fixture");
        const uint menu = 0x1000, item = 0x1400, text = 0x2000;
        z.W32(menu + L.menuDef_t.itemCount, 2); z.W32(menu + L.menuDef_t.items, 0x3000);
        z.W32(0x3000, item); z.W32(0x3004, 0);
        F(menu + L.windowDef_t.rect, 100); F(menu + L.windowDef_t.rect + 4, 200);
        z.Span(menu + L.windowDef_t.border, 1)[0] = 1; F(menu + L.windowDef_t.borderSize, 2);
        z.W32(menu + L.windowDef_t.rect + L.rectDef_s.horzAlign, 7);
        z.W32(menu + L.windowDef_t.rect + L.rectDef_s.vertAlign, 9);
        z.Span(item + L.windowDef_t.border, 1)[0] = 1; F(item + L.windowDef_t.borderSize, 3);
        F(item + L.windowDef_t.rectClient, 10); F(item + L.windowDef_t.rectClient + 4, 20);
        F(item + L.windowDef_t.rectClient + 8, 30); F(item + L.windowDef_t.rectClient + 12, 40);
        z.W32(item + L.itemDef_s.dataType, 1); z.W32(item + L.itemDef_s.typeData, text);
        F(text, 11); F(text + 4, 12); F(text + 8, 99); z.W32(text + 16, 4);
        var owner = new LegacyUiPositionOwner(z); owner.Update(menu, 0);
        rig.CheckEqual(z.F32(item + L.windowDef_t.rect), 115f, "menu and item border offsets publish X");
        rig.CheckEqual(z.F32(item + L.windowDef_t.rect + 4), 225f, "menu and item border offsets publish Y");
        rig.CheckEqual(z.F32(item + L.windowDef_t.rect + 8), 30f, "authored width survives position update");
        rig.CheckEqual(z.I32(item + L.windowDef_t.rect + 16), 7, "zero alignments inherit menu alignment");
        rig.CheckEqual(z.F32(text), 11f, "text rectangle X stays intact");
        rig.CheckEqual(z.F32(text + 8), 0f, "text extent invalidates before paint");
        z.W32(item + L.windowDef_t.rectClient + 16, 2); owner.Update(menu, 0);
        rig.CheckEqual(z.I32(item + L.windowDef_t.rect + 20), 0, "one authored nonzero alignment prevents pair inheritance");
        owner.Update(menu, 0);
        rig.CheckEqual(z.F32(item + L.windowDef_t.rect), 115f, "repeated position update does not accumulate parent offset");
        void F(uint address, float value) => z.W32(address, BitConverter.SingleToUInt32Bits(value));
    }
}
