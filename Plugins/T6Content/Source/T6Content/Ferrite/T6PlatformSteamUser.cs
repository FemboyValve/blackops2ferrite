using System.Buffers.Binary;
using System.Text;
using Ferrite.Managed;
using T6.Content.LuiCod;

namespace T6.Content.FerriteUi;

// ============================================================================
// The Steam client t6mp's Live code reads (IT6SteamUser, LuiCod/LiveSteam.cs), answered from the engine's generic
// online identity (Ferrite.Managed.OnlineServices.Identity) for the primary local user and on-disk DLC detection:
//   * Steam ID (0044a8f0 / the Live_Init base 0304f5f0): the platform id's 8 raw bytes as a little-endian 64-bit value
//     (the form a 64-bit platform account id - a Steam ID - reports as its raw bytes); an id of another size, or no
//     user, has no Steam ID (0).
//   * logged on (004aef10): SignInState.SignedIn with a Steam ID. The engine's local default (the OS user with a local
//     profile, SignInState.SignedInOffline) is Steam's offline mode: a valid Steam ID and persona, not logged on.
//   * persona (SteamFriends()->GetPersonaName, UTF-8): the display name of the user while one is signed in; none
//     without one (retail then formats the Steam ID, 004fea00).
//   * DLC (SteamApps()->BIsSubscribedApp / BIsDlcInstalled): probed from the install directory's zone/all fastfiles
//     (T6InstalledDlc) so installed DLC packs work without Steam.
// NOT RETAIL: retail's values come from the Steam client itself; the engine's online identity and on-disk zone
// detection stand in for it.
// ============================================================================

// The identity of the local user the Steam client answers from: OnlineServices.Identity in the game, a fake in the tests.
internal interface IT6LocalIdentity
{
    SignInState State { get; }
    OnlineUserId? UserId { get; }
    string DisplayName { get; }
}

// OnlineServices.Identity for the primary local user.
internal sealed class T6OnlineIdentity : IT6LocalIdentity
{
    LocalUser User => OnlineServices.Identity.PrimaryUser;

    public SignInState State => OnlineServices.Identity.GetSignInState(User);
    public OnlineUserId? UserId => OnlineServices.Identity.GetUserId(User);
    public string DisplayName => OnlineServices.Identity.GetDisplayName(User);
}

internal sealed class T6PlatformSteamUser : IT6SteamUser
{
    readonly IT6LocalIdentity identity_;
    readonly T6InstalledDlc installedDlc_;

    public T6PlatformSteamUser(IT6LocalIdentity identity, string? installRoot = null, IReadOnlySet<uint>? disabledPacks = null)
        : this(identity, T6InstalledDlc.Probe(installRoot).Without(disabledPacks ?? T6DlcSwitch.Parse(null)))
    {
    }

    public T6PlatformSteamUser(IT6LocalIdentity identity, T6InstalledDlc installedDlc)
    {
        identity_ = identity;
        installedDlc_ = installedDlc;
    }

    public ulong SteamId
    {
        get
        {
            var id = identity_.UserId;
            if (id is not { IsValid: true } value || value.Size != 8)
                return 0;
            return BinaryPrimitives.ReadUInt64LittleEndian(value.GetBytes());
        }
    }

    public bool LoggedOn => identity_.State == SignInState.SignedIn && SteamId != 0;

    public ulong SteamIdBase => SteamId;

    public byte[]? PersonaName =>
        identity_.State == SignInState.SignedOut
            ? null
            : Encoding.UTF8.GetBytes(identity_.DisplayName);

    public bool IsSubscribedApp(uint appId) => installedDlc_.IsInstalled(appId);

    public bool IsDlcInstalled(uint appId) => installedDlc_.IsInstalled(appId);

    public string Describe() =>
        $"sign-in state {identity_.State}, platform {(identity_.UserId is { IsValid: true } id ? id.Platform : "none")}, id size {identity_.UserId?.Size ?? 0}, steam id {SteamId:x}, " +
        // A LOCAL user that reads SignedInOffline while the native LOCAL platform answers SignedIn means the call never reached the engine (the managed fallback answered):
        // IsAvailable false = the host table has no online slot, true with a foreign thread = the engine session is bound to another thread.
        $"engine online available {OnlineServices.IsAvailable}, thread {Environment.CurrentManagedThreadId}, binding {DescribeBinding()}";

    static string DescribeBinding()
    {
        try
        {
            var binding = OnlineServices.GetBinding(OnlineService.Identity);
            return $"{binding.Platform} (available {binding.IsAvailable}, fallback {binding.UsedFallback}, {binding.Failure.Code})";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return error.GetType().Name;
        }
    }
}

// The identity of the local user as the online seam (IT6Online) answers it: the headless flow harness's fake online hub
// (--fake-online=<hub>:<user>) stands in for OnlineServices.Identity, so the Steam client the Live code reads follows the fake user's sign-in.
internal sealed class T6OnlineSeamIdentity(IT6Online online) : IT6LocalIdentity
{
    public SignInState State => online.SignInState;
    public OnlineUserId? UserId => online.UserId;
    public string DisplayName => online.DisplayName;
}

// The identity of the local user as the code that asks NOW sees it: the online seam (IT6Online: T6EngineOnline over the engine's online services for
// whatever platform the project routes to, STEAM in production, LOCAL in the two-process rig; or a harness's fake hub) once one is installed, else the
// engine's identity service directly (the seam is installed after the Steam client object is built). Every answer is read per call, never cached.
internal sealed class T6CurrentIdentity : IT6LocalIdentity
{
    static readonly T6OnlineIdentity s_engine = new();

    IT6LocalIdentity Source => T6Online.Current is { } online ? new T6OnlineSeamIdentity(online) : s_engine;

    public SignInState State => Source.State;
    public OnlineUserId? UserId => Source.UserId;
    public string DisplayName => Source.DisplayName;
}
