using T6.Content.Loader;
using L = T6.Content.Loader.L;

namespace T6.Content.LuiCod;

// This is the legacy MenuDef state owner, not LUI. The display context must
// supply its expression/event interpreters and real position/paint publication.
// No default context is installed by the CSC dispatch.
internal interface ILegacyUiAnimationContext
{
    int RealTime { get; }
    int SystemTime { get; }
    float SpeedScale { get; }
    void RequireItemOwner(uint item, uint targetState);
    float EvaluateExpression(uint item, uint expression);
    void RunEventScript(uint item, uint script);
}

internal sealed class LegacyUiAnimationOwner(XMemory memory, ILegacyUiAnimationContext context)
{
    readonly HashSet<uint> active = new();

    // Item_AnimateToState: stop the old interpolation, capture current item
    // properties, resolve expression-backed rects, copy all 108 target bytes.
    internal void Animate(uint item, uint targetState, int milliseconds, bool systemTime = false)
    {
        uint info = memory.U32(item + L.itemDef_s.animInfo);
        if (info == 0) return;
        context.RequireItemOwner(item, targetState); // before mutating authored bytes
        bool interrupted = memory.I32(info + L.UIAnimInfo.animating) != 0;
        memory.W32(info + L.UIAnimInfo.animating, 0);
        uint current = info + L.UIAnimInfo.currentAnimState;
        Capture(item, current);
        uint expressions = memory.U32(item + L.itemDef_s.rectExpData);
        if (expressions != 0)
            for (uint axis = 0; axis < 4; ++axis)
            {
                uint expression = expressions + axis * L.ExpressionStatement.Size;
                if (memory.U32(expression + L.ExpressionStatement.filename) == 0) continue;
                float value;
                if (interrupted) value = memory.F32(item + L.windowDef_t.rect + axis * 4);
                else
                {
                    value = context.EvaluateExpression(item, expression);
                    if (axis < 2)
                    {
                        uint parent = memory.U32(item + L.itemDef_s.parent);
                        value += memory.F32(parent + L.windowDef_t.rect + axis * 4);
                    }
                }
                Float(current + L.animParamsDef_t.rectClient + axis * 4, value);
            }
        memory.Copy(info + L.UIAnimInfo.nextAnimState, targetState, L.animParamsDef_t.Size);
        float duration = (1f / context.SpeedScale) * milliseconds;
        // x86 cvttss2si returns the indefinite integer for NaN/overflow.
        int converted = !float.IsFinite(duration) || duration >= 2147483648f || duration < -2147483648f
            ? int.MinValue : (int)duration;
        memory.W32(info + L.UIAnimInfo.animDuration, unchecked((uint)converted));
        memory.W32(info + L.UIAnimInfo.animStartTime, unchecked((uint)(systemTime ? context.SystemTime : context.RealTime)));
        memory.W32(info + L.UIAnimInfo.animating, systemTime ? 2u : 1u);
        active.Add(item);
        Update(item);
    }

    internal void Advance()
    {
        // onEnter can synchronously start another animation.
        foreach (uint item in active.ToArray()) Update(item);
    }

    // The zone owner must call this before unmapping the authored menu storage.
    // Retirement does not synthesize completion or execute onEnter.
    internal void Clear()
    {
        foreach (uint item in active)
        {
            uint info = memory.U32(item + L.itemDef_s.animInfo);
            if (info != 0) memory.W32(info + L.UIAnimInfo.animating, 0);
        }
        active.Clear();
    }

    internal void Update(uint item)
    {
        uint info = memory.U32(item + L.itemDef_s.animInfo);
        if (info == 0 || memory.I32(info + L.UIAnimInfo.animating) == 0)
        { active.Remove(item); return; }
        int mode = memory.I32(info + L.UIAnimInfo.animating);
        int elapsed = unchecked((mode == 1 ? context.RealTime : context.SystemTime) - memory.I32(info + L.UIAnimInfo.animStartTime));
        int duration = memory.I32(info + L.UIAnimInfo.animDuration);
        if (elapsed < 0) elapsed = duration;
        float fraction = 1f;
        if (duration != 0)
        {
            float ratio = (float)elapsed / duration;
            if (ratio - 1f < 0f) fraction = ratio;
            if (-ratio >= 0f) fraction = 0f;
        }
        Lerp(item, info, fraction);
        if (duration > elapsed) return;
        memory.W32(info + L.UIAnimInfo.animating, 0);
        active.Remove(item);
        uint handler = memory.U32(info + L.UIAnimInfo.nextAnimState + L.animParamsDef_t.onEvent);
        while (handler != 0)
        {
            uint name = memory.U32(handler + L.GenericEventHandler.name);
            if (name != 0 && string.Equals(memory.CString(name), "onEnter", StringComparison.OrdinalIgnoreCase))
            {
                context.RunEventScript(item, memory.U32(handler + L.GenericEventHandler.eventScript));
                return; // source executes only the first matching event
            }
            handler = memory.U32(handler + L.GenericEventHandler.next);
        }
    }

    void Capture(uint item, uint state)
    {
        memory.Copy(state + L.animParamsDef_t.name, item + L.windowDef_t.name, 4);
        memory.Copy(state + L.animParamsDef_t.rectClient, item + L.windowDef_t.rectClient, L.rectDef_s.Size);
        foreach (var field in Fields)
            memory.Copy(state + (uint)field.State, item + (uint)field.Window, field.Bytes);
        uint text = Text(item);
        if (text != 0) memory.Copy(state + L.animParamsDef_t.textScale, text + L.textDef_s.textscale, 4);
    }

    void Lerp(uint item, uint info, float fraction)
    {
        uint from = info + L.UIAnimInfo.currentAnimState, to = info + L.UIAnimInfo.nextAnimState;
        uint expressions = memory.U32(item + L.itemDef_s.rectExpData);
        for (uint axis = 0; axis < 4; ++axis)
        {
            uint offset = L.animParamsDef_t.rectClient + axis * 4;
            uint expression = expressions == 0 ? 0 : expressions + axis * L.ExpressionStatement.Size;
            float target = expression != 0 && memory.U32(expression + L.ExpressionStatement.filename) != 0
                ? context.EvaluateExpression(item, expression) : memory.F32(to + offset);
            Float(item + L.windowDef_t.rectClient + axis * 4,
                target * fraction + memory.F32(from + offset) * (1f - fraction));
        }
        foreach (var field in Fields)
            for (uint component = 0; component < field.Bytes; component += 4)
            {
                float start = memory.F32(from + (uint)field.State + component);
                float end = memory.F32(to + (uint)field.State + component);
                // Colors use subtract/multiply/add; geometry uses two multiplies.
                float value = field.Color ? (end - start) * fraction + start
                    : end * fraction + start * (1f - fraction);
                if (field.Color)
                { if (value < 0f) value = 0f; else if (value > 1f) value = 1f; }
                Float(item + (uint)field.Window + component, value);
            }
        uint text = Text(item);
        if (text != 0)
            Float(text + L.textDef_s.textscale, memory.F32(to + L.animParamsDef_t.textScale) * fraction
                + memory.F32(from + L.animParamsDef_t.textScale) * (1f - fraction));
    }

    uint Text(uint item)
    {
        if (memory.I32(item + L.itemDef_s.dataType) is not
            (1 or 3 or 4 or 5 or 7 or 8 or 9 or 10 or 11 or 12 or 13 or 14 or 15 or 16 or 18 or 20 or 22))
            return 0;
        uint text = memory.U32(item + L.itemDef_s.typeData);
        if (text == 0) throw new ZoneMemoryException("legacy animation text item has no authored textDef owner");
        return text;
    }
    void Float(uint address, float value) => memory.W32(address, BitConverter.SingleToUInt32Bits(value));
    static readonly (int State, int Window, int Bytes, bool Color)[] Fields =
    [
        (L.animParamsDef_t.borderSize, L.windowDef_t.borderSize, 4, false),
        (L.animParamsDef_t.rotation, L.windowDef_t.rotation, 4, false),
        (L.animParamsDef_t.foreColor, L.windowDef_t.foreColor, 16, true),
        (L.animParamsDef_t.backColor, L.windowDef_t.backColor, 16, true),
        (L.animParamsDef_t.borderColor, L.windowDef_t.borderColor, 16, true),
        (L.animParamsDef_t.outlineColor, L.windowDef_t.outlineColor, 16, true),
    ];
}
