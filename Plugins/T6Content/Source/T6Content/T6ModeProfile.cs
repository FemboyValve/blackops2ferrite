using T6.Content.Loader;

namespace T6.Content;

/// <summary>Product identity, independent of gametype and network/session selection.</summary>
public enum T6ProductMode { Multiplayer, Zombies }

/// <summary>Immutable boot policy selected before creating a database or Lua host.</summary>
public sealed partial class T6ModeProfile
{
    public static T6ModeProfile Multiplayer { get; } = new(T6ProductMode.Multiplayer);
    public static T6ModeProfile Zombies { get; } = new(T6ProductMode.Zombies);
    public static T6ModeProfile For(T6ProductMode mode) => mode switch
    {
        T6ProductMode.Multiplayer => Multiplayer,
        T6ProductMode.Zombies => Zombies,
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    T6ModeProfile(T6ProductMode mode) => Mode = mode;
    public T6ProductMode Mode { get; }
    public bool IsZombies => Mode == T6ProductMode.Zombies;
    public string ZoneSuffix => IsZombies ? "_zm" : "_mp";
    public string LocalizationFile => IsZombies ? "localization_zm.txt" : "localization_mp.txt";
    public string BindingFile => IsZombies ? "bindings_zm.bdg" : "bindings_mp.bdg";
    // Paired HardwareProfile load/save: MP 008d8240/008d7f80,
    // ZM 008d6780/008d64c0, both in the players directory.
    public string HardwareProfileFile => IsZombies ? "hardware_zm.chp" : "hardware_mp.chp";
    // GamerProfile_WriteExeProfile: MP 0086b560 / ZM 0086a1f0.
    public string ExeProfileFile => IsZombies ? "user_zm.cgp" : "user_mp.cgp";
    public string DefaultConfig => "default_mp.cfg";
    public string NotificationModule => IsZombies ? "T6.Zombie.ffotdzm" : "T6.ffotdmp";
    public string TableDirectory => IsZombies ? "zm/" : "mp/";
    public string MapsTable => TableDirectory + "mapsTable.csv";
    public string GametypesTable => TableDirectory + "gametypesTable.csv";
    public string GamesettingsPrefix => TableDirectory + "gamesettings_";
    public string RankTable => IsZombies ? "mp/rankTable_zm.csv" : "mp/rankTable.csv";
    public string RankIconTable => IsZombies ? "mp/rankicontable_zm.csv" : "mp/rankicontable.csv";
    public T6ImageSource.ClientExecutable ImageClient => IsZombies
        ? T6ImageSource.ClientExecutable.T6Zm : T6ImageSource.ClientExecutable.T6Mp;
    public string CommonZone => "common" + ZoneSuffix;
    public IReadOnlyList<XZoneInfo> StartupZones => Array.AsReadOnly(new[]
    {
        new XZoneInfo("code_pre_gfx" + ZoneSuffix, 1, 0),
        new XZoneInfo("patch" + ZoneSuffix, 2, 0),
        new XZoneInfo("code_post_gfx" + ZoneSuffix, 8, 0),
    });
    public IReadOnlyList<XZoneInfo> FrontendZones => Array.AsReadOnly(new[]
    {
        new XZoneInfo("patch_ui" + ZoneSuffix, 0x8000000, 0),
        new XZoneInfo("ui" + ZoneSuffix, 0x2000000, 0),
    });
}
