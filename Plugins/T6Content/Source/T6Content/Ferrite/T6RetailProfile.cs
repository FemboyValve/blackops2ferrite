using Ferrite.Managed;

namespace T6.Content.FerriteUi;

/// <summary>
/// The two online routing profiles of the project (<c>Online.Profiles</c> in the femproj) and the front end's use of them.
/// <c>Retail</c> is the default and the supported online mode: sessions, matchmaking, connections and storage go to the retail service so
/// the game plays with retail players like the retail game. <c>Ferrite</c> is DEPRECATED: Ferrite-to-Ferrite play over the Steam lobby, kept
/// working for automated tests and tools and started only explicitly with <c>--online-profile=Ferrite</c> (the chooser shows its row only
/// with <c>T6_PRODUCT_CHOOSER_LEGACY=1</c>). A profile is fixed per process, so switching relaunches.
/// The Retail profile refuses to run when the retail platform does not come up (the installed game does not validate, the platform is
/// missing): <see cref="RefusalReason"/> says why, <see cref="EnforceOnce"/> reports it and the run stays offline. It never falls back to the
/// Ferrite profile on its own.
/// </summary>
internal static class T6RetailProfile
{
    /// <summary>The default profile: play with retail players.</summary>
    public const string RetailName = "Retail";
    /// <summary>DEPRECATED profile: Ferrite-to-Ferrite play over the Steam lobby (tests and tools).</summary>
    public const string FerriteName = "Ferrite";
    /// <summary>The launch option name without dashes.</summary>
    public const string ArgumentName = "online-profile";

    /// <summary>The text of the screen shown before the deprecated Ferrite profile is started from the chooser (pixel font: letters only, one line each).</summary>
    public static readonly string[] FerriteWarningLines =
    [
        "FERRITE PLAYERS ONLINE IS DEPRECATED",
        "RETAIL PLAYERS IS THE SUPPORTED ONLINE MODE",
        "THIS MODE IS FOR TESTS AND TOOLS",
    ];

    /// <summary>The one-line warning logged when the deprecated Ferrite profile is active.</summary>
    public const string FerriteDeprecationText = "online profile 'Ferrite' is deprecated; the retail profile is the supported online mode";

    /// <summary><c>--online-profile=&lt;name&gt;</c>.</summary>
    public static string ArgumentFor(string profile) => "--" + ArgumentName + "=" + profile;

    /// <summary>The profile a launch argument list names (<c>--online-profile=X</c> or <c>--online-profile X</c>; the last wins), or null.</summary>
    public static string? FromArguments(IReadOnlyList<string>? arguments)
    {
        if (arguments is null) return null;
        string? found = null;
        for (int i = 0; i < arguments.Count; ++i)
        {
            string argument = arguments[i];
            if (argument.StartsWith("--" + ArgumentName + "=", StringComparison.OrdinalIgnoreCase)) found = argument[(ArgumentName.Length + 3)..];
            else if (string.Equals(argument, "--" + ArgumentName, StringComparison.OrdinalIgnoreCase) && i + 1 < arguments.Count) found = arguments[i + 1];
        }
        return found;
    }

    /// <summary>Whether a profile name is the Retail one (any case).</summary>
    public static bool IsRetail(string? profile) => string.Equals(profile, RetailName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a profile name is the deprecated Ferrite one (any case).</summary>
    public static bool IsFerrite(string? profile) => string.Equals(profile, FerriteName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Test seam: replaces the engine's active profile and Sessions binding. Null: the engine's <see cref="OnlineServices"/>.</summary>
    internal static Func<(string Profile, bool Available, bool UsedFallback, string Platform, string Failure)>? Probe { get; set; }

    /// <summary>The reason the Retail profile cannot run, or null when it is not the active profile or the retail platform is up. The check
    /// resolves the Sessions binding, which creates the retail platform's context; with <c>RequireInstalledGame</c> set in the profile's plugin
    /// settings the platform answers there when the installed executable does not validate.</summary>
    public static string? RefusalReason()
    {
        string profile, platform, failure;
        bool available, usedFallback;
        if (Probe is { } probe) (profile, available, usedFallback, platform, failure) = probe();
        else
        {
            if (!OnlineServices.IsAvailable) return null;   // no engine online services (a harness): nothing routes anywhere
            profile = OnlineServices.ActiveProfile;
            if (!IsRetail(profile)) return null;
            var binding = OnlineServices.GetBinding(OnlineService.Sessions);
            (available, usedFallback, platform, failure) = (binding.IsAvailable, binding.UsedFallback, binding.Platform, binding.Failure.Message);
        }
        if (!IsRetail(profile)) return null;
        if (available && !usedFallback && T6.Content.LuiCod.T6RetailWire.IsRetailPlatformName(platform)) return null;
        return string.IsNullOrEmpty(failure)
            ? "the retail platform is not available (" + (platform.Length == 0 ? "no platform" : platform) + ")"
            : failure;
    }

    static int refusalHandled_;
    static int deprecationLogged_;

    /// <summary>The refusal reason the front end shows (null: none).</summary>
    public static string? LastRefusal { get; private set; }

    /// <summary>Checks the Retail profile once per process: when it cannot run, logs why (a clear message) and remembers it in
    /// <see cref="LastRefusal"/>; the run stays offline (the platform is unavailable, Fallback is NONE) and never switches to the Ferrite
    /// profile by itself. True when the profile was refused.</summary>
    public static bool EnforceOnce(Action<string>? report)
    {
        if (Volatile.Read(ref refusalHandled_) != 0) return LastRefusal is not null;
        string? reason = RefusalReason();
        if (reason is null) return false;   // not Retail, or the platform is up: check again later (the host may not be ready yet)
        if (Interlocked.Exchange(ref refusalHandled_, 1) != 0) return true;
        LastRefusal = reason;
        report?.Invoke("T6 retail: the Retail online profile cannot start: " + reason + ". Online play is unavailable in this run; the game stays offline.");
        return true;
    }

    /// <summary>Logs <see cref="FerriteDeprecationText"/> once when the deprecated Ferrite profile is the active one. True when it is.</summary>
    public static bool ReportDeprecatedProfile(Action<string>? report)
    {
        string profile;
        if (Probe is { } probe) profile = probe().Profile;
        else if (OnlineServices.IsAvailable) profile = OnlineServices.ActiveProfile;
        else return false;
        if (!IsFerrite(profile)) return false;
        if (Interlocked.Exchange(ref deprecationLogged_, 1) == 0) report?.Invoke("T6 online: " + FerriteDeprecationText);
        return true;
    }

    /// <summary>Test seam: forgets a handled refusal and the logged deprecation.</summary>
    internal static void ResetForTests()
    {
        Volatile.Write(ref refusalHandled_, 0);
        Volatile.Write(ref deprecationLogged_, 0);
        LastRefusal = null;
    }
}
