using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The bot input builtins (pressattackbutton, pressads, pressmelee, pressusebutton, pressdtpbutton) and the bot half of
// setstance. A bot is a test client (client_t.bIsTestClient == 1, 00607480) with a record in level.bots[slot]
// (stride 0x510, slot = (client - svs.clients)/0x4e180) that the bot AI fills; these builtins press its virtual
// buttons by setting bits of the record's button word, which G_BotThink turns into input. Until SV_AddTestClient
// allocates the slot (level.bots set by G_InitGame/G_InitBots), a call on a test client is a loud trap, and a call
// on a human is the retail error.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>Bot record members (level.bots[n], 0x510 bytes): the use-button release time (+0x4e4), the stance (+0x4e0) and
    /// the virtual button word (+0x50c; t6mp 00823750 / 00669bf0 / 00823e00).</summary>
    const uint BotRecordSize = 0x510, BotRecordStance = 0x4e0, BotRecordUseUntil = 0x4e4, BotRecordButtons = 0x50c;

    /// <summary>The bot button word's bits: ads held (00824130), allow-attack (00823fb0), melee (00824080), the three attack presses by
    /// pressattackbutton's parameter (none 0x1000, 1 -> 0x2000, 2 -> 0x4000; 00823e00) and the dive-to-prone (00823ef0).</summary>
    const ushort BotButtonAds = 0x0001, BotButtonMelee = 0x0004, BotButtonAttack = 0x1000, BotButtonAttackMode1 = 0x2000,
        BotButtonAttackMode2 = 0x4000, BotButtonDtp = 0x8000, BotButtonAllowAttack = 0x0002;

    /// <summary>Bot stances in the record (00669bf0): stand 0, crouch 1, prone 2.</summary>
    const int BotStanceStand = 0, BotStanceCrouch = 1, BotStanceProne = 2;

    void RegisterPlayerBots()
    {
        RegisterBotGoals();
        RegisterBotLifecycle();
        RegisterBotClass();
        RegisterBotRefillDvars();
        RegisterBotPerception();
        RegisterBotGrenade();
        // 00855310 istestclient(): whether the player is a bot (SV_IsBot 00607480); "istestclient: entity must be a player entity" otherwise.
        Method(0x00855310, (g, e) =>
        {
            uint ent = g.EntityOfEntref(e);
            if (g.mem.U32(ent + GE.client) == 0)
                GscVm.Scr_Error(g.inst, "istestclient: entity must be a player entity", false);
            AddBool(g.inst, g.SV_IsBot(g.mem.I32(ent + GE.s_number)));
        });
        // 00823e00 pressattackbutton([mode]): no parameter 0x1000; one parameter: mode 1 -> 0x2000, 2 -> 0x4000, else nothing.
        Method(0x00823e00, (g, e) =>
        {
            uint record = g.BotRecordOfEntref(e, "PressAttackButton");
            if (record == 0)
                return;
            ushort bits = BotButtonAttack;
            if (GscVm.Scr_GetNumParam(g.inst) == 1)
            {
                int mode = GscVm.Scr_GetInt(g.inst, 0);
                if (mode == 1)
                    bits = BotButtonAttackMode1;
                else if (mode == 2)
                    bits = BotButtonAttackMode2;
                else
                    return;
            }
            g.mem.U16(record + BotRecordButtons) |= bits;
        });
        // 00823ef0 pressdtpbutton(): the dive-to-prone press.
        Method(0x00823ef0, (g, e) =>
        {
            uint record = g.BotRecordOfEntref(e, "PressDTPButton");
            if (record != 0)
                g.mem.U16(record + BotRecordButtons) |= BotButtonDtp;
        });
        // 00824080 pressmelee(): the melee press.
        Method(0x00824080, (g, e) =>
        {
            uint record = g.BotRecordOfEntref(e, "Melee");
            if (record != 0)
                g.mem.U16(record + BotRecordButtons) |= BotButtonMelee;
        });
        // 00824130 pressads(bool): the ads button held (set) or released (cleared).
        Method(0x00824130, (g, e) =>
        {
            uint record = g.BotRecordOfEntref(e, "AllowAds");
            if (record == 0)
                return;
            if (GscVm.Scr_GetInt(g.inst, 0) != 0)
                g.mem.U16(record + BotRecordButtons) |= BotButtonAds;
            else
                g.mem.U16(record + BotRecordButtons) &= unchecked((ushort)~BotButtonAds);
        });
        // 00823750 pressusebutton(seconds): the use button held until level.time + (int)(seconds * 1000).
        Method(0x00823750, (g, e) =>
        {
            uint record = g.BotRecordOfEntref(e, "PressUseButton");
            if (record == 0)
                return;
            int milliseconds = (int)(GscVm.Scr_GetFloat(g.inst, 0) * PlayerScriptBits.MillisecondsPerSecond);
            g.mem.I32(record + BotRecordUseUntil) = g.level_time + milliseconds;
        });
    }

    /// <summary>The script error of a bot builtin called on a human: "Illegal call to %s(). Player '%s' is not a bot." with the
    /// player's name (clientState.name).</summary>
    void BotCallError(string name, uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        ReadOnlySpan<byte> field = mem.Bytes(client + (uint)GC.sess_cs + GL.clientState_s.name, 32);
        int length = field.IndexOf((byte)0);
        GscVm.Scr_Error(inst, $"Illegal call to {name}(). Player '{S(length < 0 ? field : field[..length])}' is not a bot.", false);
    }

    /// <summary>The player prologue and the bot test shared by the press builtins: the bot's record, or 0 after the script error.</summary>
    uint BotRecordOfEntref(scr_entref_t entref, string name)
    {
        uint ent = PlayerOfEntref(entref);
        int clientNum = mem.I32(ent + GE.s_number);
        if (!SV_IsBot(clientNum))
        {
            BotCallError(name, ent);
            return 0;
        }
        return BotRecordOfClient(clientNum);
    }

    // level.bots[slot] indexed by the physical client slot (client - svs.clients)/0x4e180:
    // t6mp wrappers 008232f0/00823430/00823750/00823e00/00502c10 take [client+0x558c] (client_t.gentity, set by
    // SV_ClientEnterWorld 00631baa) -> s.number (== the slot) * 0x510 + level.bots; G_BotThink 0040eac0, G_BotDisconnect
    // 00521d00 and Bot_SetStance 00669bf0 use the slot directly. The slot itself authenticates (SV_IsBot + range).
    internal uint BotRecordOfClient(int clientNum)
    {
        uint bots = LevelU32(GL.level_locals_t.bots);
        if (bots == 0)
            throw Trap(0x0060748a, $"bot record for client {clientNum}: level.bots is null (G_InitBots)");
        if (clientNum < 0 || clientNum >= T6GameMemory.MAX_CLIENTS)
            throw Trap(0x0060748a, $"bot record for client {clientNum}: slot out of range");
        if (!SV_IsBot(clientNum))
            throw Trap(0x0060748a, $"bot record for client {clientNum}: not a test client (SV_IsBot 00607480)");
        return bots + (uint)clientNum * BotRecordSize;
    }

    // ===== t6mp 00669bf0: Bot_SetStance(clientNum, stance) =====
    void SetBotStance(int clientNum, ushort stance)
    {
        uint record = BotRecordOfClient(clientNum);
        mem.I32(record + BotRecordStance) = stance == scr_const["prone"] ? BotStanceProne : stance == scr_const["crouch"] ? BotStanceCrouch : BotStanceStand;
    }

    /// <summary>bot_t.weapon (+0x4dc): the weapon the bot's script last selected (inline stores: G_SelectWeapon 0067d54c, Player_SwitchToWeapon
    /// 00822460, setspawnweapon 00822ed3; the standalone Bot_SetWeapon 006858b0 is the same store). Bot_UpdateWeapon 0057ee50, run by Bot_Think, copies it into
    /// the bot's usercmd.weapon (+0x18) while the weapon state allows a change; zero is "no selection yet".</summary>
    const uint BotRecordWeapon = 0x4dc;

    // ===== t6mp 006858b0: Bot_SetWeapon(clientNum, weapon) =====
    // level.bots[clientNum].weapon = weapon, no checks. The image has no caller of it (no call, jump or data reference): the
    // three retail stores are inline copies behind an SV_IsBot 00607480 test, and share this one helper here.
    internal void Bot_SetWeapon(int clientNum, uint weapon) => mem.U32(BotRecordOfClient(clientNum) + BotRecordWeapon) = weapon;

    /// <summary>Bot record members G_BotThink reads: the next allowed attack time (+0x4e8) and the virtual button word
    /// (+0x50c, a 16-bit word: <see cref="BotRecordButtons"/>).</summary>
    const uint BotRecordWeaponDelay = 0x4e8;

    /// <summary>usercmd button bits G_BotThink writes (t6mp 0040eac0): use, attack (bit 31; bit 30 is cleared with it), the
    /// dual-wield left gun, ADS, melee, frag, secondary offhand, dive-to-prone jump, crouch / prone and the dive word-1 bit;
    /// the stance masks are the retail and-masks.</summary>
    const uint CmdUse = 0x4000000, CmdAttack = 0x80000000, CmdAttackClear = 0x3fffffff, CmdDualWieldLeft = 0x80, CmdAds = 0x100000,
        CmdMelee = 0x20000000, CmdFrag = 0x20000, CmdOffhand = 0x10000, CmdJump = 0x200000, CmdCrouch = 0x400000, CmdProne = 0x800000,
        CmdStanceClear0 = 0xbff7ffff, CmdStanceClear1 = 0xfff7ffff, CmdStandClear0 = 0xff37ffff, CmdDive1 = 0x80000;

    // ===== t6mp 0058ea70: G_InitBots() =====
    // For each of the 18 records at level.bots: memset 0x510, then Path_Clear 00413aa0 on record+0xb8 (after the memset the
    // negotiation and path length are 0, so it only sets the lookahead index to 0xffff).
    internal void G_InitBots()
    {
        for (int i = 0; i < T6GameMemory.MAX_CLIENTS; ++i)
        {
            uint record = LevelU32(GL.level_locals_t.bots) + (uint)i * BotRecordSize;
            mem.Clear(record, (int)BotRecordSize);
            Path_Clear(record + 0xb8);
        }
    }

    // ===== t6mp 00489bd0: Bot_Clear(bot) =====
    // Bot_ClearPath 006b0030, memset 0x510, then the entity pointer back.
    void Bot_Clear(uint record)
    {
        uint ent = mem.U32(record);
        BotClearPath(record);
        mem.Clear(record, (int)BotRecordSize);
        mem.U32(record) = ent;
    }

    // ===== t6mp 00521d00: G_BotDisconnect(cl) =====
    // The game-drop wrappers (0067f9a9 / 0051e61c) call it for a test client right before ClientDisconnect 0041f150; the
    // slot's record gets Bot_Clear's body.
    internal void G_BotDisconnect(int clientNum) => Bot_Clear(BotRecordOfClient(clientNum));

    void RegisterBotLifecycle()
    {
        // 00853620 addtestclient(): SV_AddTestClient 00684ce0, then the entity (Scr_AddEntity 006a4790) unless it returned NULL.
        Fn(0x00853620, g =>
        {
            int slot = g.SV_AddTestClient();
            if (slot >= 0)
                g.Scr_AddEntity(T6GameMemory.Ent(slot));
        });
    }

    /// <summary>botNames[56] (t6mp 00d4cbd8: pointers to the strings of the image's .data).</summary>
    internal static readonly string[] BotNames =
    [
        "DVonderhaar", "DBunting", "AConserva", "MScronce", "RFeltrin", "SJCrowe", "BNandakumar", "RMoffat", "AHoggatt", "CCowell",
        "SNouriani", "SRoud", "PBabar", "JMattis", "PTasker", "IJKowalski", "CCSchneider", "GIDoron", "TJSchneider", "VKSharma",
        "MCG Gordon", "MLLeslie", "MLAM1A", "DLH Harper", "DMRoche", "DAA Anthony", "MDonlon", "AKrauss", "GJNg", "EFRich",
        "TJKeegan", "ABhura", "BLMercado", "JMorelli", "KTouevsky", "EOughton", "CStastny", "MManto", "BHutchinson", "PorterMM",
        "TurnerCJ", "MA Ainuddin", "JK Kohler", "CCNelson", "TBFlame", "MYYetter", "DSGermann", "TMRapp", "LZide", "MSoriano",
        "CKennedy", "KTakacs", "SEldredge", "TMcDevitt", "RFord", "Larry"
    ];

    /// <summary>nameIndex (t6mp 00d4ccc4, image value -1).</summary>
    internal int botNameIndex = -1;

    // ===== t6mp 004ca090: SV_BotNameRandom() =====
    // The first call draws G_irand(0, 56) from the shared game random stream (0067b260); every later call takes the next
    // name, wrapping to 0 after the 56th. The index is an image static: it persists across maps and bot additions.
    internal string SV_BotNameRandom()
    {
        if (botNameIndex == -1)
            botNameIndex = GscRandom.G_irand(0, BotNames.Length);
        else if ((uint)++botNameIndex >= (uint)BotNames.Length)
            botNameIndex = 0;
        return BotNames[botNameIndex];
    }

    // ===== t6mp 00684ce0: SV_AddTestClient() =====
    // Returns the new bot's slot, or -1 where retail returns NULL (no free slot; a refused connect leaves no client to find).
    // Retail order: the online-session early-out (00445cb0 / 0064eb20), stale test clients (state 3..4, not active) dropped
    // through SV_DropClient 005420d0, the first CS_FREE slot, SV_BotNameRandom, the connect string through 006b0790 ->
    // 008888f0 (SV_DirectConnect), bIsTestClient = 1, the 0xc400-byte memset at client+0x40298, Avoid_Allocate (the
    // entity's avoidHandle), 00429570, then SV_ClientEnterWorld 00631b10 with a zeroed 0x3c-byte command; the entity is
    // returned.
    public int SV_AddTestClient()
    {
        PortOmitted(0x00684d07, "online-session early-out (00445cb0 / 0064eb20)", "the loopback server has no online session");
        for (int i = 0; i < level_maxclients; ++i)
        {
            client_t cl = svs_clients[i];
            if (cl.bIsTestClient && cl.state != CS_ACTIVE && cl.state >= CS_CONNECTED)
                SV_DropClient(i, "", false);
        }
        int slot = -1;
        for (int i = 0; i < level_maxclients; ++i)
        {
            if (svs_clients[i].state == CS_FREE)
            {
                slot = i;
                break;
            }
        }
        if (slot < 0)
            return -1;
        if (SV_DirectConnect(slot, $"\\name\\{SV_BotNameRandom()}", true, true) != null)
            return -1;
        ClearTestClientCacInputs(slot);
        PortOmitted(0x00684f29, "client +0x4e050 / +0x4e054 stats packet initialization", "those client fields are not ported");
        uint ent = T6GameMemory.Ent(slot);
        AvoidFreeEntity(ent);
        mem.U8(ent + GL.gentity_t.avoidHandle) = AvoidAllocate(slot, BotVector(ent + GE.r_currentOrigin), 30f, 100f, false);
        PortOmitted(0x00429570, "per-client gamestate send for a test client", "the loopback transport sends full snapshots; no cached gamestate exists");
        SV_ClientEnterWorld(slot, new T6UserCmd());
        return slot;
    }

    // ===== t6mp 00457b80: SV_UpdateBots() =====
    // Run once per server frame by SV_Frame (008939bf) after the frame's G_RunFrame and SV_SendClientMessages: every test
    // client past state 2 gets G_BotThink's command and SV_ClientThink 0040f0e0 with it. During a host migration a test
    // client still in state 2 migrates (SV_MigrateTestClient 00544540) instead. Retail bounds the loop by com_maxclients and
    // points the thread's bgs at level_bgs around G_BotThink (not modelled).
    internal void SV_UpdateBots()
    {
        bool migrating = mem.U8(T6GameMemory.Level(GL.level_locals_t.hostMigrationActive)) != 0;
        for (int i = 0; i < level_maxclients; ++i)
        {
            client_t cl = svs_clients[i];
            if (migrating && cl.bIsTestClient && cl.state == 2)
                throw Trap(0x00544540, $"SV_MigrateTestClient({i}): host migration is not ported");
            if (cl.state >= CS_CONNECTED && cl.bIsTestClient)
            {
                T6UserCmd cmd;
                using (T6Profile.Scope(T6ProfileScopes.BotThink)) using (T6HitchTrace.Begin("bot.think", i)) cmd = G_BotThink(i);
                using (T6Profile.Scope(T6ProfileScopes.BotClientthink)) SV_ClientThink(i, cmd);
            }
        }
        ObserveLiveBots();
    }

    // Opt-in acceptance observations only: these reads never manufacture goals, inputs, damage or spawns.
    readonly bool observeRenderedBotIdentity = Environment.GetEnvironmentVariable("FERRITE_CAPTURED_RENDERED_SOURCE_DIAGNOSTIC") == "1";
    bool renderedBotIdentityWindowConfigured, renderedBotIdentityWindowValid, renderedBotIdentityOverflow;
    ulong renderedBotIdentityFirstTick, renderedBotIdentityLastTick;
    int renderedBotIdentityRows;
    bool RenderedBotIdentityTickSelected()
    {
        if (!renderedBotIdentityWindowConfigured)
        {
            renderedBotIdentityWindowConfigured = true;
            renderedBotIdentityWindowValid = ulong.TryParse(Environment.GetEnvironmentVariable("FERRITE_RENDERED_SOURCE_SAMPLE_FIRST_TICK"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out renderedBotIdentityFirstTick) &&
                ulong.TryParse(Environment.GetEnvironmentVariable("FERRITE_RENDERED_SOURCE_SAMPLE_LAST_TICK"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out renderedBotIdentityLastTick) &&
                renderedBotIdentityLastTick >= renderedBotIdentityFirstTick && renderedBotIdentityLastTick - renderedBotIdentityFirstTick < 256;
        }
        return renderedBotIdentityWindowValid && liveBotOwnerObservationScope &&
            liveBotObservationTick is { SchemaVersion: 1, WorldGeneration: not 0 } tick &&
            tick.EngineTickIndex >= renderedBotIdentityFirstTick && tick.EngineTickIndex <= renderedBotIdentityLastTick;
    }
    readonly bool observeLiveBots = Environment.GetEnvironmentVariable("T6_BOT_PROBE") == "1";
    internal bool ObserveLiveBotsEnabled => observeLiveBots;
    readonly Guid liveBotObservationSession = Environment.GetEnvironmentVariable("T6_BOT_PROBE") == "1" ? Guid.NewGuid() : Guid.Empty;
    readonly string liveBotCaptureSession = Environment.GetEnvironmentVariable("FERRITE_SHUTDOWN_SESSION_ID") ?? "unavailable";
    Ferrite.Managed.SimulationTickContext? liveBotObservationTick;
    bool liveBotOwnerObservationScope;
    internal LiveBotObservationScope EnterLiveBotObservation(Ferrite.Managed.SimulationTickContext? tick)
        => new(this, observeLiveBots ? tick : null);
    internal readonly struct LiveBotObservationScope : IDisposable
    {
        readonly T6ServerGame owner;
        readonly Ferrite.Managed.SimulationTickContext? previous;
        readonly bool previousOwnerScope;
        internal LiveBotObservationScope(T6ServerGame owner, Ferrite.Managed.SimulationTickContext? tick)
        {
            this.owner = owner;
            previous = owner.liveBotObservationTick;
            previousOwnerScope = owner.liveBotOwnerObservationScope;
            owner.liveBotObservationTick = tick;
            owner.liveBotOwnerObservationScope = owner.observeLiveBots;
        }
        public void Dispose()
        {
            owner.liveBotObservationTick = previous;
            owner.liveBotOwnerObservationScope = previousOwnerScope;
        }
    }
    readonly T6RenderedIdentityPacketArchive? renderedIdentityArchive = Environment.GetEnvironmentVariable("T6_RENDERED_IDENTITY_ACCEPTANCE") == "1" ? new() : null;
    int renderedSnapshotPacketRows;
    bool renderedSnapshotPacketOverflow;
    void ObserveRenderedSnapshotSent(int recipient, ServerSnapshot snapshot, bool live)
    {
        if (!observeRenderedBotIdentity || !RenderedBotIdentityTickSelected()) return;
        if (renderedSnapshotPacketRows == 256)
        {
            if (!renderedSnapshotPacketOverflow)
            {
                renderedSnapshotPacketOverflow = true;
                env_.Print(0, $"bot-snapshot-packet schema=1 captureSession={liveBotCaptureSession} overflow=True qualified=False\n", 0);
            }
            return;
        }
        if (!snapshot.Extensions.TryGetValue(PlayerPresentationExtension, out var data) || data.Length > 1048576) return;
        ++renderedSnapshotPacketRows;
        var tick = liveBotObservationTick!.Value;
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant();
        renderedIdentityArchive?.Archive(data, hash, liveBotCaptureSession, renderedSnapshotPacketRows,
            recipient, snapshot.TransportSequence, snapshot.ServerTime, text => env_.Print(0, text + "\n", 0));
        env_.Print(0, FormattableString.Invariant($"bot-snapshot-packet schema=1 ordinal={renderedSnapshotPacketRows} outcome=send_snapshot_returned captureSession={liveBotCaptureSession} session={liveBotObservationSession:N} engineTick={tick.EngineTickIndex} worldGeneration={tick.WorldGeneration} worldTick={tick.WorldTickIndex} sampleFirstTick={renderedBotIdentityFirstTick} sampleLastTick={renderedBotIdentityLastTick} recipient={recipient} snapshotSequence={snapshot.TransportSequence} snapshotServerTime={snapshot.ServerTime} snapshotTimeDelta={snapshot.TimeDelta} live={live} payloadSha256={hash} payloadBytes={data.Length}\n"), 0);
    }
    int nextLiveBotObservation;
    void ObserveLiveBots()
    {
        if (!observeLiveBots || level_time < nextLiveBotObservation) return;
        nextLiveBotObservation = level_time + 250;
        string nativeIdentity = "engineTick=unavailable worldGeneration=unavailable worldTick=unavailable";
        if (liveBotObservationTick is { SchemaVersion: 1, WorldGeneration: not 0 } tick)
            nativeIdentity = $"engineTick={tick.EngineTickIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)}" +
                $" worldGeneration={tick.WorldGeneration.ToString(System.Globalization.CultureInfo.InvariantCulture)}" +
                $" worldTick={tick.WorldTickIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

        for (int slot = 0; slot < level_maxclients; ++slot)
        {
            client_t state = svs_clients[slot];
            if (state.state < CS_CONNECTED) continue;
            uint ent = T6GameMemory.Ent(slot), client = mem.U32(ent + GE.client);
            if (client == 0) continue;
            if (observeRenderedBotIdentity && RenderedBotIdentityTickSelected())
            {
                if (renderedBotIdentityRows < 4096)
                {
                    ++renderedBotIdentityRows;
                    env_.Print(0, $"bot-source-identity schema=1 ordinal={renderedBotIdentityRows} captureSession={liveBotCaptureSession} session={liveBotObservationSession:N} ownerScope={liveBotOwnerObservationScope} {nativeIdentity} sampleFirstTick={renderedBotIdentityFirstTick} sampleLastTick={renderedBotIdentityLastTick} time={level_time} slot={slot} test={state.bIsTestClient} entityUseCount={mem.I32(ent + GL.gentity_t.useCount)}\n", 0);
                }
                else if (!renderedBotIdentityOverflow)
                {
                    renderedBotIdentityOverflow = true;
                    env_.Print(0, $"bot-source-identity schema=1 captureSession={liveBotCaptureSession} overflow=True qualified=False\n", 0);
                }
            }
            T6UserCmd command = state.lastCmd;
            string botState = "";
            if (state.bIsTestClient)
            {
                uint record = BotRecordOfClient(slot);
                botState = $" lookAt={(mem.U16(record + BotRecordButtons) & BotLookAtFlag) != 0}" +
                    $" lookTarget={BotVector(record + BotLookAt)} pathPoints={mem.I16(record + 0x438)} pathIndex={mem.U16(record + 0x440)}";
            }
            env_.Print(0, $"bot-live schema=2 ownerScope={liveBotOwnerObservationScope} session={liveBotObservationSession:N} captureSession={liveBotCaptureSession} {nativeIdentity}" +
                $" time={level_time} slot={slot} test={state.bIsTestClient} connected={state.state}" +
                $" health={mem.I32(ent + GE.health)} psHealth={mem.I32(client + GL.playerState_s.stats)}" +
                $" pmType={mem.I32(client + GL.playerState_s.pm_type)} spawnCount={mem.I32(client + GL.playerState_s.stats + 12)}" +
                $" team={mem.I32(client + GC.sess_cs + GL.clientState_s.team)} origin={BotVector(ent + GE.r_currentOrigin)}" +
                $" weapon=0x{mem.U32(client + GL.playerState_s.weapon):x} cmdtime={command.ServerTime}" +
                $" cmdButtons=0x{command.ButtonBits0:x} forward={command.Forwardmove} right={command.Rightmove}" + botState + "\n", 0);
        }
    }

    // ===== t6mp 0040eac0: G_BotThink(cl, cmd) =====
    // The command starts as the client's last usercmd with serverTime = level.time, no buttons or moves, meleeChargeEnt
    // 0x3ff and meleeChargeDist 0. A dead (health < 1) or archived (sess.archiveTime) bot and a spectator bot release their
    // record (use press kept, Bot_ClearPath, memset, entity restored, Avoid_Disable 006502e0) and return; a first-frame bot
    // (lastUsercmd.serverTime < 1) is Bot_Clear'ed; host migration returns early. Then Bot_KickAngles 0056fa10 and Bot_Think
    // 0081d680 (GBotThink.cs: goal navigation, aim and script-owned combat decisions) run, and the record's
    // virtual buttons, stance and use timer are translated into the command bits below. The bot_Fov cache refresh at the
    // top (g_botFovCos 021c46e4) and the netchan deltaMessage write only serve Bot_Think / the transport.
    internal T6UserCmd G_BotThink(int slot)
    {
        T6UserCmd last = svs_clients[slot].lastCmd;
        T6UserCmd cmd = last.Copy();
        cmd.ServerTime = level_time;
        cmd.ButtonBits0 = 0;
        cmd.ButtonBits1 = 0;
        cmd.Forwardmove = 0;
        cmd.Rightmove = 0;
        cmd.MeleeChargeEnt = 0x3ff;
        cmd.MeleeChargeDist = 0;
        uint ent = T6GameMemory.Ent(slot);
        uint record = BotRecordOfClient(slot);
        mem.U32(record) = ent;
        uint client = mem.U32(ent + GE.client);
        if (mem.I32(ent + GE.health) < 1 || mem.I32(T6GameMemory.Client(slot) + (uint)GC.sess_archiveTime) != 0
            || mem.I32(client + GC.sess_cs + GL.clientState_s.team) == TEAM_SPECTATOR)
        {
            if (mem.I32(record + BotRecordUseUntil) != 0)
                cmd.ButtonBits0 |= CmdUse;
            Bot_Clear(record);
            AvoidDisableEntity(ent);
            return cmd;
        }
        if (last.ServerTime < 1)
            Bot_Clear(record);
        if (mem.U8(T6GameMemory.Level(GL.level_locals_t.hostMigrationActive)) != 0)
            return cmd;
        Bot_KickAngles(record, client);
        Bot_Think(record, client, cmd);
        if (mem.I32(record + BotRecordUseUntil) != 0)
        {
            cmd.ButtonBits0 = 0;
            cmd.ButtonBits1 = 0;
            cmd.ButtonBits0 |= CmdUse;
            if (level_time >= mem.I32(record + BotRecordUseUntil))
                mem.I32(record + BotRecordUseUntil) = 0;
        }
        ref ushort flags = ref mem.U16(record + BotRecordButtons);
        if ((flags & BotButtonAttack) != 0)
        {
            cmd.ButtonBits0 = cmd.ButtonBits0 & CmdAttackClear | CmdAttack;
            flags &= unchecked((ushort)~BotButtonAttack);
        }
        else if ((flags & BotButtonAllowAttack) != 0 && level_time >= mem.I32(record + BotRecordWeaponDelay))
        {
            cmd.ButtonBits0 = cmd.ButtonBits0 & CmdAttackClear | CmdAttack;
            uint weapon = mem.U32(client + GL.playerState_s.weapon);
            if (WeaponDefs.VariantOrNull(weapon) is null)
                throw Trap(0x0040ece1, $"G_BotThink: weapon {weapon:x} has no variant def (BG_GetFireType 00573df0)");
            int fireType = T6BgWeapons.GetFireType(WeaponDefs, weapon);
            if (fireType == T6FireType.WEAPON_FIRETYPE_FULLAUTO || fireType == T6FireType.WEAPON_FIRETYPE_MINIGUN)
                mem.I32(record + BotRecordWeaponDelay) = 0;
            else
                mem.I32(record + BotRecordWeaponDelay) = GscRandom.G_irand(DvarInt("bot_MinFireTime"), DvarInt("bot_MaxFireTime")) + level_time;
            // 0040ed3c..0040ed65: a dual-wield weapon also fires its left gun when G_random 0067e090 < 0.9. G_random is one
            // stream step scaled by 2^-15, which is what G_flrand(0, 1) returns.
            if (WeaponDefs.Def(weapon).bDualWield && GscRandom.G_flrand(0f, 1f) < 0.9f)
                cmd.ButtonBits0 |= CmdDualWieldLeft;
        }
        else
            cmd.ButtonBits0 &= 0x7fffffff;
        if ((flags & BotButtonAds) != 0)
            cmd.ButtonBits0 |= CmdAds;
        else
            cmd.ButtonBits0 &= ~CmdAds;
        if ((flags & BotButtonMelee) != 0)
        {
            int ws = mem.I32(client + GL.playerState_s.weaponstate);
            if (ws != 0x13 && ws != 0x14 && ws != 0x15 && ws != 1 && ws != 2 && ws != 3 && ws != 4 && ws != 5 && (ws < 0x16 || ws > 0x1d))
                cmd.ButtonBits0 |= CmdMelee;
            flags &= unchecked((ushort)~BotButtonMelee);
        }
        if ((flags & BotButtonAttackMode1) != 0)
        {
            cmd.ButtonBits0 |= CmdFrag;
            flags &= unchecked((ushort)~BotButtonAttackMode1);
        }
        if ((flags & BotButtonAttackMode2) != 0)
        {
            cmd.ButtonBits0 |= CmdOffhand;
            flags &= unchecked((ushort)~BotButtonAttackMode2);
        }
        if ((flags & BotButtonDtp) != 0)
        {
            if ((mem.U32(client + GL.playerState_s.pm_flags) & 0x8000u) != 0)
            {
                cmd.ButtonBits1 |= CmdDive1;
                cmd.ButtonBits0 = cmd.ButtonBits0 & ~CmdCrouch | CmdProne;
            }
            else
                cmd.ButtonBits0 |= CmdJump;
            flags &= unchecked((ushort)~BotButtonDtp);
        }
        if ((cmd.ButtonBits1 >> 0x13 & 1) == 0)
        {
            int stance = mem.I32(record + BotRecordStance);
            if (stance == BotStanceCrouch)
            {
                cmd.ButtonBits0 &= CmdStanceClear0;
                cmd.ButtonBits1 &= CmdStanceClear1;
                cmd.ButtonBits0 = cmd.ButtonBits0 & ~CmdProne | CmdCrouch;
            }
            else if (stance == BotStanceProne)
            {
                cmd.ButtonBits0 &= CmdStanceClear0;
                cmd.ButtonBits1 &= CmdStanceClear1;
                cmd.ButtonBits0 = cmd.ButtonBits0 & ~CmdCrouch | CmdProne;
            }
            else
                cmd.ButtonBits0 &= CmdStandClear0;
        }
        if ((mem.U32(client + GL.playerState_s.pm_flags) & 4u) != 0
            && (mem.U32(client + GL.playerState_s.mantleState + GL.MantleState.flags) & 4u) != 0)
        {
            cmd.ButtonBits0 &= CmdStanceClear0;
            cmd.ButtonBits1 &= CmdStanceClear1;
            cmd.ButtonBits0 = cmd.ButtonBits0 & ~CmdProne | CmdCrouch;
        }
        if ((mem.U32(client + (uint)GC.AfterSess(GL.gclient_t.flags)) & 4u) != 0)
        {
            cmd.Forwardmove = 0;
            cmd.Rightmove = 0;
            cmd.AnglesPitch = last.AnglesPitch;
            cmd.AnglesYaw = last.AnglesYaw;
            cmd.AnglesRoll = last.AnglesRoll;
        }
        return cmd;
    }
}
