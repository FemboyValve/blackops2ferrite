using Ferrite.Managed;

namespace T6.Content.FerriteUi;

/// <summary>The launch argument that selects the product (Multiplayer or Zombies) and the relaunch that switches it. NOT RETAIL: retail
/// opened another Steam app (<c>steam://run/202990</c> or <c>212910</c>), a separate process; here the same executable starts again with the
/// other <c>--product</c> so one process holds one product and one Steam app id (the OnlineSteam plugin reads the same argument).</summary>
public static class T6ProductChoice
{
    /// <summary>The argument name without dashes; the OnlineSteam plugin's <c>ProductArgument</c> setting names the same one.</summary>
    public const string ArgumentName = "product";

    /// <summary>The product a launch argument list names, or null: <c>--product=multiplayer|zombies</c>, <c>--product multiplayer|zombies</c>
    /// and the short forms <c>mp</c> / <c>zm</c> the headless flow harness takes. The last one wins, as the engine reads options.</summary>
    public static T6ProductMode? FromArguments(IReadOnlyList<string>? arguments)
    {
        if (arguments is null) return null;
        T6ProductMode? found = null;
        for (int i = 0; i < arguments.Count; ++i)
        {
            string argument = arguments[i];
            string? value = null;
            if (argument.StartsWith("--" + ArgumentName + "=", StringComparison.OrdinalIgnoreCase)) value = argument[(ArgumentName.Length + 3)..];
            else if (string.Equals(argument, "--" + ArgumentName, StringComparison.OrdinalIgnoreCase) && i + 1 < arguments.Count) value = arguments[i + 1];
            if (value is null) continue;
            T6ProductMode? parsed = Parse(value);
            if (parsed is not null) found = parsed;
        }
        return found;
    }

    /// <summary>The product a value names ("multiplayer", "mp", "zombies", "zm"; any case), or null.</summary>
    public static T6ProductMode? Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "multiplayer" or "mp" => T6ProductMode.Multiplayer,
        "zombies" or "zm" => T6ProductMode.Zombies,
        _ => null,
    };

    /// <summary>The launch argument that starts a product: <c>--product=multiplayer</c> or <c>--product=zombies</c>.</summary>
    public static string ArgumentFor(T6ProductMode mode) =>
        "--" + ArgumentName + "=" + (mode == T6ProductMode.Zombies ? "zombies" : "multiplayer");

    /// <summary>Whether the chooser screen opens at startup: the launch names no product and the run is not an automated one (a
    /// startup map, a frame limit, a screenshot, an input script or a scripted front end), unless <c>T6_PRODUCT_CHOOSER=1</c> or an
    /// autopick (<c>T6_PRODUCT_CHOOSER_AUTOPICK</c>) asks for it; <c>T6_PRODUCT_CHOOSER=0</c> turns it off.</summary>
    public static bool ChooserWanted(IReadOnlyList<string>? arguments, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        if (FromArguments(arguments) is not null) return false;
        string? setting = environment("T6_PRODUCT_CHOOSER");
        if (setting == "0") return false;
        if (setting == "1" || !string.IsNullOrEmpty(environment("T6_PRODUCT_CHOOSER_AUTOPICK"))) return true;
        if (!string.IsNullOrEmpty(environment("T6_UI_SCRIPT")) || environment("T6_PROFILE_AUTOJOIN") == "1") return false;
        if (arguments is null) return true;
        foreach (string argument in arguments)
        {
            if (argument.StartsWith("+map", StringComparison.Ordinal) || argument.StartsWith("--map", StringComparison.Ordinal) ||
                argument.StartsWith("--frames", StringComparison.Ordinal) || argument.StartsWith("--screenshot", StringComparison.Ordinal) ||
                argument.StartsWith("--input-script", StringComparison.Ordinal) || argument.StartsWith("--connect", StringComparison.Ordinal))
                return false;
        }
        return true;
    }
}

/// <summary>Starts the game again as the other product. One entry for the chooser screen and the main menu's product switch.</summary>
public static class T6ProductRelaunch
{
    /// <summary>Test seam: replaces the engine call (receives the relaunch arguments, returns whether the relaunch was requested). Null: <see cref="Engine.RequestRelaunch"/>.</summary>
    internal static Func<IReadOnlyList<string>, bool>? Requester { get; set; }

    /// <summary>Requests a relaunch with the product's argument. False, with the reason reported, where the engine cannot relaunch (Play In
    /// Editor, a platform that cannot start a second instance) or is not present (a headless harness): the caller then switches in process.</summary>
    public static bool TryRequest(T6ProductMode target, Action<string>? report = null) => TryRequest(target, ferrite: false, report);

    /// <summary>The same relaunch, optionally on the DEPRECATED Ferrite online profile (<c>--online-profile=Ferrite</c>, Ferrite-to-Ferrite play for
    /// tests and tools). Only the chooser's hidden deprecated row passes <paramref name="ferrite"/>: true; the default (Retail) profile needs no argument.</summary>
    internal static bool TryRequest(T6ProductMode target, bool ferrite, Action<string>? report = null)
    {
        string[] arguments = ferrite
            ? [T6ProductChoice.ArgumentFor(target), T6RetailProfile.ArgumentFor(T6RetailProfile.FerriteName)]
            : [T6ProductChoice.ArgumentFor(target)];
        if (Requester is { } requester) return requester(arguments);
        if (!Engine.IsAvailable) return false;
        try
        {
            Engine.RequestRelaunch(arguments);
            report?.Invoke("T6 product: relaunch requested with " + string.Join(' ', arguments));
            return true;
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            report?.Invoke("T6 product: relaunch refused (" + error.Message + "); switching in this process");
            return false;
        }
    }
}
