using T6.Content.Loader;
using T6.Content.LuiCod;
using T6.Content.Ui;

namespace T6.Game;

/// <summary>
/// The server game's environment over a running client host: the one place the host's facts (dvars, session state, string tables, gametype
/// settings) become the <see cref="T6ServerEnvironment"/> the game reads. The headless server and the live listen server both boot through it.
/// </summary>
internal static class T6ServerBoot
{
    public static T6ServerEnvironment CreateEnvironment(XAssetDatabase database, LuiCodHost host, T6UiAssets ui, string? standinRoot,
        Func<int> sysMilliseconds, Action<string> serverPrint, Action<string> logFile, uint? profileSeed = null) => new()
    {
        Database = database,
        Dvars = host.Dvars,
        StandinRoot = standinRoot,
        Sys_Milliseconds = sysMilliseconds,
        // Only startup RNG seeding reads this delegate; the live clock stays real.
        timeGetTime = () => profileSeed ?? (uint)sysMilliseconds(),
        Print = (channel, text, type) => serverPrint(text.TrimEnd('\n')),
        SessionModeState = () => (uint)host.Engine.sessionModeState,
        GameModeState = () => (uint)host.Engine.gameModeState,
        DemoPlaybackInitialized = () => host.Engine.demoPlaybackInited,
        GameLobbyMemberCount = () =>
        {
            using var scope = host.Enter();
            return LuiCodSeam.LUI_CoD_MPSeam_PartyCountMembersEvenIfInactive(0);
        },
        GametypeSettings = host.Engine.GametypeSettings,
        StringTable_GetAsset = ui.GetStringTable,
        BG_GetCoreAsset = index => ui.GetStringTable(BgUnlockables.s_coreAssetNames[index]),
        RunDvarCatalogStage = stage => host.Dvars.Boot(host, stage),
        LogFile = line => logFile(line.TrimEnd('\n')),
        PhysWorld = T6PhysWorld.ForHost(host),
        ScriptProcess = T6ScriptProcess.ForHost(host),
        CgameGlobals = T6CgameGlobals.ForHost(host),
    };
}
