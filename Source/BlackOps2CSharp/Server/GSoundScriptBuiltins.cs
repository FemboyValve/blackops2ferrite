using System.Globalization;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Server sound builtins of the common_functions table (t6mp 00c74de0, Scr_GetFunction's second table; recovered
// ghidra_data_definitions.cpp:116047 and :116219).
// ============================================================================
internal sealed partial class T6ServerGame
{
    void RegisterSoundScriptBuiltins()
    {
        // ===== t6mp 00841280 (server 005c3a80, source_part118.cpp:2594-2611): Scr_SoundFade(volume [, time]) — soundfade =====
        // volume = Scr_GetFloat(0); with a second parameter time = (int)(Scr_GetFloat(1) * 1000.0f) (DCONSTsnd_isbig_distance
        // 00aba2a8, truncated), else 0. SV_SendServerCommand(NULL, 1, "%s", va("%c %f %i\n", 'b', volume, time)): every client,
        // reliable. The t6mp client's CG_DeployServerCommand has no 'b' case (its jump table 007d121c; the default prints
        // "Unknown client game command"), so no client consumes it.
        Fn(0x00841280, g =>
        {
            float volume = (float)GscVm.Scr_GetFloat(g.inst, 0);
            int time = 0;
            if (GscVm.Scr_GetNumParam(g.inst) > 1)
                time = T6PmoveMath.Cvttss2si((float)GscVm.Scr_GetFloat(g.inst, 1) * 1000.0f);
            g.SV_SendServerCommand(null, 1,
                $"{CommandChar(0x62)} {((double)volume).ToString("F6", CultureInfo.InvariantCulture)} {time}\n");
        });
        // ===== t6mp 0083d3f0 (server 005bb8b0, source_part66.cpp:2626-2663): GScr_GetWeaponProjExplosionSound — the
        // common_functions twin of getweaponprojexplosionsound =====
        // The same body as the functions-table entry 00857e80 (005eab40): the name must be a weapon with an index ("Invalid
        // weapon name %s" / "Invalid weapon name"), then its projExplosionSound or "". Scr_GetFunction finds the functions-table
        // entry first, so scripts link to 00857e80; this entry is registered for the table's completeness.
        Fn(0x0083d3f0, g => g.AddString(g.WeaponDefs.Def(g.InvalidNameWeaponParam()).projExplosionSound ?? ""));
    }
}
