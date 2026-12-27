using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    void RegisterAdditionalPlayerButtons()
    {
        // g_client_script_cmd_mp.cpp: ordinary queries OR held inputs with
        // inputs latched since the previous script frame, for humans and bots.
        ButtonQuery(0x00695080, 0, 0x8);       // ChangeSeat0057eb50
        ButtonQuery(0x004c8530, 1, 0x40000);   // actionSlotOne0057ecd0
        ButtonQuery(0x0040a750, 1, 0x20000);   // actionSlotTwo0057ed90
        ButtonQuery(0x00436970, 1, 0x10000);   // actionSlotThree0057ee50
        ButtonQuery(0x004e5e40, 0, 0x100000);  // ads0057efd0
        ButtonQuery(0x004d6360, 0, 0x80);      // throw0057f090
        ButtonQuery(0x00692310, 0, 0x40000000);// sprint0057f210
        ButtonQuery(0x0047ad80, 1, 0x2);       // stance0057f450
        Method(0x00575ba0, (g, e) => g.PlayerCmd_UseButtonPressed(e));
    }

    // Actual client00575ba0; recovered PlayerCmd_useButtonPressed0057ea70.
    // Source gates both +use bits on pm_flags0x200000. useButtonDone is not a
    // query gate: it belongs to ClientThink's edge/latch update.
    void PlayerCmd_UseButtonPressed(scr_entref_t entref)
    {
        uint client = PlayerClientOfEntref(entref);
        bool allowed = (mem.U32(client + GL.playerState_s.pm_flags) & 0x200000) == 0;
        AddBool(inst, allowed && ScriptButtonPressed(client, 0, 0x14000000));
    }
}
