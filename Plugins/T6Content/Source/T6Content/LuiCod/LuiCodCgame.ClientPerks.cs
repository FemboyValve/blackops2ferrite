namespace T6.Content.LuiCod;

internal sealed partial class LuiCodCgame
{
    // t6mp 0042bd20; recovered cg_players_mp.cpp CG_ClientHasPerk.
    // Missing a clientinfo bit does not suppress the weapon fallback.
    internal bool ClientHasPerk(int client, int perk, Func<uint, int, bool> weaponHasPerk)
    {
        if ((uint)client >= clientinfo.Length || (uint)perk >= 64)
            throw new ArgumentOutOfRangeException((uint)client >= clientinfo.Length ? nameof(client) : nameof(perk));
        var info = clientinfo[client];
        if (info.infoValid && (info.perks[perk >> 5] & (1u << (perk & 31))) != 0)
            return true;
        var entity = clientEntities[client];
        return (entity.flags378 & 2) != 0 && weaponHasPerk(entity.nextStateWeapon, perk);
    }
}
