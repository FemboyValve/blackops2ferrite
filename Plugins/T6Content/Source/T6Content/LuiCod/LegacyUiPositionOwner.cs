using T6.Content.Loader;
using L = T6.Content.Loader.L;

namespace T6.Content.LuiCod;

// Menu_UpdatePosition006d8cb0. This publishes authored item geometry after
// animation/event updates and before Window_Paint / Item_Paint.
internal sealed class LegacyUiPositionOwner(XMemory memory)
{
    internal void Update(uint menu, int contextIndex)
    {
        if (menu == 0) return;
        // Recovered UI_CONTEXT_COUNT is one; textRect is authored as [1].
        if (contextIndex != 0) throw new ArgumentOutOfRangeException(nameof(contextIndex));
        float x = memory.F32(menu + L.windowDef_t.rect);
        float y = memory.F32(menu + L.windowDef_t.rect + 4);
        if (memory.U8(menu + L.windowDef_t.border) != 0)
        { float border = memory.F32(menu + L.windowDef_t.borderSize); x += border; y += border; }
        int count = memory.I32(menu + L.menuDef_t.itemCount);
        uint items = memory.U32(menu + L.menuDef_t.items);
        for (int i = 0; i < count; ++i)
        {
            uint item = memory.U32(items + (uint)i * 4);
            if (item == 0) continue;
            float itemX = x, itemY = y;
            if (memory.U8(item + L.windowDef_t.border) != 0)
            { float border = memory.F32(item + L.windowDef_t.borderSize); itemX += border; itemY += border; }
            uint rect = item + L.windowDef_t.rect;
            memory.Copy(rect, item + L.windowDef_t.rectClient, L.rectDef_s.Size);
            Float(rect, memory.F32(rect) + itemX);
            Float(rect + 4, memory.F32(rect + 4) + itemY);
            if (memory.I32(rect + L.rectDef_s.horzAlign) == 0 && memory.I32(rect + L.rectDef_s.vertAlign) == 0)
            {
                memory.Copy(rect + L.rectDef_s.horzAlign, menu + L.windowDef_t.rect + L.rectDef_s.horzAlign, 8);
            }
            // The recovered position owner invalidates only text-like types.
            if (memory.I32(item + L.itemDef_s.dataType) is not
                (1 or 3 or 4 or 5 or 7 or 8 or 9 or 10 or 11 or 12 or 13 or 14 or 15 or 16 or 18 or 20 or 22)) continue;
            uint text = memory.U32(item + L.itemDef_s.typeData);
            if (text == 0) continue;
            uint textRect = text + L.textDef_s.textRect + (uint)contextIndex * L.rectDef_s.Size;
            // x/y remain intact; w/h and both alignments are reset.
            for (uint offset = 8; offset < L.rectDef_s.Size; offset += 4) memory.W32(textRect + offset, 0);
        }
    }

    void Float(uint address, float value) => memory.W32(address, BitConverter.SingleToUInt32Bits(value));
}
