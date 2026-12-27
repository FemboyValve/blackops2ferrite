namespace T6.Game;

// ============================================================================
// The weapon-select transactions that reach a bot's record (t6mp G_SelectWeapon 0067d510, Player_SwitchToWeapon 00822410 and
// the setspawnweapon tail 00822eb3..00822ed3). They are kept free of the game types so that Tests/BotOracle/weapon_oracle.py
// can replay them against the retail routines: everything a transaction reads or writes outside its own control flow is a
// call of IBotWeaponCalls, each one a retail callee or inline store, and the oracle compares the ordered calls and results.
// Docs/T6BotPort.md "Bot weapon selection".
// ============================================================================

/// <summary>The retail callees and inline stores of the weapon-select transactions.</summary>
internal interface IBotWeaponCalls
{
    /// <summary>t6mp 00607480: SV_IsBot, the client's test-client flag (client_t +0x4028c).</summary>
    bool IsBot(int clientNum);

    /// <summary>t6mp 00539660 + 006b2920: the reliable server command "%c %i" (0x68, weapon) to the client.</summary>
    void SendSelectCommand(int clientNum, uint weapon);

    /// <summary>The inline store level.bots[clientNum].weapon (+0x4dc) at 0067d54c / 00822460 / 00822ed3.</summary>
    void StoreBotWeapon(int clientNum, uint weapon);

    /// <summary>t6mp 004420e0: the player holds the weapon.</summary>
    bool HasWeapon(uint weapon);

    /// <summary>The immediate switch's ps.weapon = 0 (ps +0x1b8, 008224b1).</summary>
    void ClearPlayerWeapon();

    /// <summary>ps.clientNum (ps +0x1a0), the client G_SelectWeapon addresses for a human.</summary>
    int PlayerClientNum { get; }

    /// <summary>t6mp 00523b50: Scr_AddInt(result).</summary>
    void ReturnInt(int value);
}

internal static class T6BotWeaponSelection
{
    /// <summary>t6mp 0067d510 G_SelectWeapon: the command for every client, then the store for a test client.</summary>
    public static void SelectWeapon(IBotWeaponCalls calls, int clientNum, uint weapon)
    {
        calls.SendSelectCommand(clientNum, weapon);
        if (calls.IsBot(clientNum))
            calls.StoreBotWeapon(clientNum, weapon);
    }

    /// <summary>t6mp 00822410 Player_SwitchToWeapon after the weapon parameter is verified. A test client holding the weapon stores
    /// it (no command, ps untouched, <paramref name="immediate"/> unused) and returns 1; a human holding it optionally clears
    /// ps.weapon, selects it for ps.clientNum and returns 1; anything else returns 0.</summary>
    public static void SwitchToWeapon(IBotWeaponCalls calls, int clientNum, bool immediate, uint weapon)
    {
        if (calls.IsBot(clientNum))
        {
            bool has = calls.HasWeapon(weapon);
            if (has)
                calls.StoreBotWeapon(clientNum, weapon);
            calls.ReturnInt(has ? 1 : 0);
            return;
        }
        if (calls.HasWeapon(weapon))
        {
            if (immediate)
                calls.ClearPlayerWeapon();
            SelectWeapon(calls, calls.PlayerClientNum, weapon);
            calls.ReturnInt(1);
            return;
        }
        calls.ReturnInt(0);
    }

    /// <summary>t6mp 00822eb5..00822ed3, the end of setspawnweapon: G_SelectWeapon, then the test-client store once more (the same
    /// value, so the record ends identical).</summary>
    public static void SetSpawnWeaponTail(IBotWeaponCalls calls, int clientNum, uint weapon)
    {
        SelectWeapon(calls, clientNum, weapon);
        if (calls.IsBot(clientNum))
            calls.StoreBotWeapon(clientNum, weapon);
    }
}
