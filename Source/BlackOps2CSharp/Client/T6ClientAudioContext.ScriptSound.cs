namespace T6.Game;

// The g_snd.init gate of the client sound script builtins (T6ClientSoundScriptBuiltins.cs): the same admission the
// publishers of this context test (RequirePublisher, SetEntContext).
internal sealed partial class T6ClientAudioContext
{
    /// <summary>g_snd.init as the client script sound commands see it.</summary>
    internal bool SoundInitialized => initialized();
}
