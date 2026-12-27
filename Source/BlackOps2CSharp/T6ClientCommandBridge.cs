using T6.Content.LuiCod;

namespace T6.Game;

/// <summary>
/// The plugin's client input (what its key bindings hold for the next usercmd: <see cref="ClientCommandInput"/>) in the
/// game's terms (<see cref="T6InputSample"/>'s client button word and <see cref="T6WeaponControls"/>).
/// </summary>
internal static class T6ClientCommandBridge
{
    // The stance kbuttons (+prone kb 0x1c -> w0 0x800000, kb 0x1d -> w0 0x400000, +gostand / jump kb 0x0a -> w0 0x200000,
    // +stance kb 0x1f -> w1 2) belong to the project's input actions (IA_Jump / IA_Crouch / IA_Prone, filled into the sample
    // by the device layer and turned into the stance request by T6ClientStanceInput). The same physical key also reaches the
    // client's bindings, so letting the bindings' bits through would process one key twice (a +gostand from a crouch must
    // stand, not jump: CL_ExecBinding 004a5e91 + the stance machine). Everything else CL_CmdButtons produced passes.
    const uint StanceWord0 = T6ButtonBits.Jump | T6ButtonBits.Crouch | T6ButtonBits.Prone | T6ButtonBits.StanceHeld;
    const uint StanceWord1 = 2u;

    /// <summary>The word-0 bits and the weapon controls of the client's input for one command.</summary>
    public static (uint ClientButtonBits0, T6WeaponControls Weapon) Map(in ClientCommandInput client) =>
        (client.Word0 & ~StanceWord0,
         new T6WeaponControls(client.Word1 & ~StanceWord1, client.AdsKeyActive, client.ToggleAds, client.CycleSteps,
             client.InventoryRequest, client.ActionSlot >= 0 ? client.ActionSlot : null, client.LastInput));
}
