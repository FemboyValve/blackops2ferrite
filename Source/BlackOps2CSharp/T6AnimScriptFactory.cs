using T6.Content.Loader;
using System.Runtime.CompilerServices;
using T6.Content;
using T6.Content.LuiCod;

namespace T6.Game;

/// <summary>
/// Builds the player animation script host of a pmove host from the loaded zones (rawfile mp/playeranim.script resolved against
/// animtrees/multiplayer.atr and the bgame's player anim types, <see cref="T6ZoneAnimScript"/>) and assigns it to
/// <see cref="T6PmoveHost.AnimScripts"/>. The resolved script data is immutable after the build and cached per process (per
/// database); each pmove host gets its own host, because the per-client condition state belongs to the owner of the clients
/// (the server's pmove, a prediction client, the local simulation).
/// </summary>
internal static class T6AnimScriptFactory
{
    static readonly ConditionalWeakTable<XAssetDatabase, T6AnimScriptData> Cache = new();

    /// <summary>True once the bgame weapon registry has loaded mp/playeranimtypes.txt (BG_ClearWeaponDef), which the script needs.</summary>
    public static bool Ready(BgWeapons registry) => registry.g_playerAnimTypeNames.Count > 0;

    /// <summary>The resolved script data of the database (built once). Requires <see cref="Ready"/>.</summary>
    public static T6AnimScriptData Data(XAssetDatabase database, BgWeapons registry, IEnumerable<string>? scriptNames = null, bool checkAll = false)
    {
        if (!Ready(registry))
            throw new InvalidOperationException("the player anim types are not loaded (BG_ClearWeaponDef has not run)");
        return Cache.GetValue(database, db =>
        {
            T6EntityAnimRates.For(db).Reset();
            return T6PlayerAnimEntries.Finalize(
                T6ZoneAnimScript.Load(db, registry.g_playerAnimTypeNames), T6PlayerAnimEntries.Load(db), scriptNames, checkAll);
        });
    }

    /// <summary>The host over the script data; <paramref name="hooks"/> answers the perk queries (the pmove host).</summary>
    public static IT6PlayerAnimScript Create(XAssetDatabase database, BgWeapons registry, IT6WeaponDefs defs, IT6PmoveHooks hooks) =>
        new T6AnimScriptHost(Data(database, registry), defs, hooks);

    /// <summary>
    /// Sets <c>host.AnimScripts</c> once the weapon registry is ready; false (and nothing assigned) before, which keeps the
    /// documented "no script, nothing chosen" behaviour of a host without weapon definitions.
    /// </summary>
    public static bool Attach(T6PmoveHost host, XAssetDatabase database, BgWeapons registry, IT6WeaponDefs defs)
    {
        host.EntityAnimRates = T6EntityAnimRates.For(database);
        if (host.AnimScripts is not null)
            return true;
        if (!Ready(registry))
            return false;
        host.AnimScripts = Create(database, registry, defs, host);
        return true;
    }
}
