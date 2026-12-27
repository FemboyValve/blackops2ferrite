using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    /// <summary>button_bits word 0 bits the selection acts on (t6mp 0043fc2e / 0043fc66): 0xf confirms, 0xe cancels.</summary>
    const int ButtonConfirmLocation = 0xf, ButtonCancelLocation = 0xe;
    /// <summary>The button_bits kept while selecting (bitarray&lt;64&gt;(12, 8, 9) at 0043fc81: bit n is 0x80000000 &gt;&gt; n of its word).</summary>
    const uint LocationSelectionKeptButtons = 0x00c80000;

    // ===== t6mp 0043fb66..0043fcbc: the location selection of ClientThink_real (killstreak targeting) =====
    // While ps.locationSelectionInfo is set and any button was pressed since the last frame, the selected map point (selectedLocation, two signed bytes
    // 0..255 across the compass map, rotated by compassNorth from compassMapUpperLeft) goes to the script with the selected yaw (*2) on a confirm press
    // ("confirm_location"); a cancel press notifies "cancel_location". Then every button but the kept three (12, 8, 9 of the bit array) is cleared from
    // button_bits, latched_button_bits and button_bitsSinceLastFrame.
    void ClientThink_LocationSelection(uint ent, uint client, T6UserCmd cmd)
    {
        uint bb = CF(client, GL.gclient_t.button_bits), latched = CF(client, GL.gclient_t.latched_button_bits);
        uint since = CF(client, GL.gclient_t.button_bitsSinceLastFrame);
        int number = mem.I32(ent + GE.s_number);
        if (mem.U32(since) != 0 || mem.U32(since + 4) != 0)                                     // 0043fb79 0049ba00
        {
            float f16 = (cmd.SelectedLocationX + 128f) * (1f / 255f) * LevelFloat(GL.level_locals_t.compassMapWorldSize);
            float f17 = (cmd.SelectedLocationY + 128f) * (1f / 255f) * LevelFloat(GL.level_locals_t.compassMapWorldSize + 4);
            float north0 = LevelFloat(GL.level_locals_t.compassNorth), north1 = LevelFloat(GL.level_locals_t.compassNorth + 4);
            float x = (f16 * north1 + LevelFloat(GL.level_locals_t.compassMapUpperLeft)) - f17 * north0;
            float y = (LevelFloat(GL.level_locals_t.compassMapUpperLeft + 4) - f16 * north0) - f17 * north1;
            if (((mem.U32(since) >> ButtonConfirmLocation) & 1) != 0)
            {
                GscVm.Scr_AddInt(inst, cmd.SelectedYaw * 2);                                    // 0043fc3c 00523b50
                GscVm.Scr_AddVector(inst, [x, y, 0f]);                                          // 0043fc48 0052c450
                GscVm.Scr_NotifyNum(inst, number, 0, scr_const["confirm_location"], 2);
            }
        }
        if (((mem.U32(since) >> ButtonCancelLocation) & 1) != 0)
            GscVm.Scr_NotifyNum(inst, number, 0, scr_const["cancel_location"], 0);
        foreach (uint words in new[] { bb, latched, since })
            mem.U32(words) &= LocationSelectionKeptButtons;                                     // 0043fc9b..0043fcbc (word 1 mask is 0)
        foreach (uint words in new[] { bb, latched, since })
            mem.U32(words + 4) = 0;
    }

    float LevelFloat(int offset) => mem.F32(T6GameMemory.Level(offset));
}
