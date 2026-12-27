// bdLobbyEventHandler (chunk C4; recomp bdLobby/bdLobby_bdLobbyEventHandler.cpp: 0092d7b0 ctor, 0092d7c0 dtor, 0092d8d0 onChallengesReceived and the
// no-op defaults of the other slots). The game derives from it (retail: dwLobbyEventHandler) to receive server push messages.
//
// Only the push messages whose payload classes belong to chunk C4 are decoded here (challenges, multiple logon, ban, global instant message);
// every other push type (chat channels, friends, session invites, twitch/youtube, ...: payload classes of chunk C5b) reaches
// on_unhandled_push_message(type, buffer) with the buffer positioned right after the push type word.
#pragma once

#include "bd/core/byte_buffer.hpp"
#include "bd/core/referencable.hpp"
#include "bd/lobby/anti_cheat_challenges.hpp"

namespace online_demonware::bd
{
class LobbyEventHandler
{
public:
    LobbyEventHandler() = default;
    virtual ~LobbyEventHandler() = default;

    // Push 0x13: the server challenges the client (Demonware sends none today). The list is passed by reference (RECOVERY FIX, retail 009e6a10 case 19).
    virtual void on_challenges_received(ulong64 user_id, Reference<AntiCheatChallenges> challenges) { (void)user_id; (void)challenges; }
    // Push 0x15 (RECOVERY FIX, retail case 21): a global instant message.
    virtual void on_global_instant_message(ulong64 sender_id, const char* sender_name, const void* message, uint message_size)
    {
        (void)sender_id;
        (void)sender_name;
        (void)message;
        (void)message_size;
    }
    // Push 0x1d (RECOVERY FIX, retail case 29): the account logged in elsewhere.
    virtual void on_multiple_logon(ulong64 user_id) { (void)user_id; }
    // Push 0x1e (RECOVERY FIX, retail case 30): the player was banned (reputation level).
    virtual void on_player_banned(ulong64 user_id, uint reputation_level) { (void)user_id; (void)reputation_level; }
    // Every other push message type.
    virtual void on_unhandled_push_message(uint push_type, Reference<ByteBuffer> message) { (void)push_type; (void)message; }
};
} // namespace online_demonware::bd
