namespace T6.Game;

/// <summary>
/// The dvars the shared weapon code reads (the typed fields are generated: T6WeaponDvars.g.cs, at the registration
/// defaults). A host copies live values in with <see cref="RefreshFrom"/>; a retail NULL dvar pointer (an unregistered
/// dvar) reads as 0 in the retail accessors, which the port reproduces only where the dvar is genuinely unregistered.
/// </summary>
internal sealed partial class T6WeaponDvars
{
    /// <summary>
    /// Sets every field from <paramref name="read"/>: given a dvar name and its kind (the generated <see cref="Kinds"/>: 'b' bool,
    /// 'i' int, 'f' float, the type the field was registered with), the dvar's numeric value, or null when it is not registered.
    /// The host reads each dvar by that type, as the retail accessors do (Dvar_GetBool / Dvar_GetInt / Dvar_GetFloat).
    /// </summary>
    public void RefreshFrom(Func<string, char, double?> read)
    {
        for (int i = 0; i < Names.Length; ++i)
        {
            string name = Names[i];
            double? value = read(name, Kinds[i]);
            if (value.HasValue)
                Set(name, value.Value);
        }
    }
}

/// <summary>
/// What the weapon code needs from its host besides the player state: the weapon definitions and the dvars.
/// </summary>
internal sealed class T6WeaponContext(IT6WeaponDefs defs, T6WeaponDvars dvars)
{
    public IT6WeaponDefs Defs { get; } = defs;
    public T6WeaponDvars Dvars { get; } = dvars;
}

/// <summary>
/// A <see cref="T6WeaponDvars"/> kept current from a dvar source (the server's dvar system, a client's): hand <see cref="Values"/> to
/// the consumers once, call <see cref="Refresh"/> when the values may have changed (before each command).
/// </summary>
internal sealed class T6LiveWeaponDvars(Func<string, char, double?> read, Func<long>? version = null)
{
    readonly Func<string, char, double?> read_ = read ?? throw new ArgumentNullException(nameof(read));
    readonly Func<long>? version_ = version;
    long lastVersion_ = long.MinValue;

    /// <summary>The weapon dvars; the same instance for the provider's lifetime.</summary>
    public T6WeaponDvars Values { get; } = new();

    public void Refresh()
    {
        if (version_ is not null)
        {
            long current = version_();
            if (current == lastVersion_)
                return;
            lastVersion_ = current;
        }
        Values.RefreshFrom(read_);
    }
}
