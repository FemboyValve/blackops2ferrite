// dwTwitch glue. Recomp: dw/dwTwitch.cpp (00536410, 005364a0).
#include "bd/dw/dw_twitch.hpp"

#include "bd/dw/dw_utils.hpp"
#include "bd/lobby/lobby_service.hpp"
#include "bd/lobby/twitch.hpp"

namespace online_demonware::bd
{
Reference<RemoteTask> dw_twitch_register_account(uint controller_index, const char* auth_token)
{
    LobbyService* lobby = dw_get_lobby(controller_index);
    Twitch* twitch = lobby != nullptr ? lobby->get_service<Twitch>("bdLobbyService::getTwitch") : nullptr;
    if (twitch == nullptr || auth_token == nullptr) return Reference<RemoteTask>();
    return twitch->link_account(auth_token);
}

Reference<RemoteTask> dw_twitch_unregister_account(uint controller_index)
{
    LobbyService* lobby = dw_get_lobby(controller_index);
    Twitch* twitch = lobby != nullptr ? lobby->get_service<Twitch>("bdLobbyService::getTwitch") : nullptr;
    if (twitch == nullptr) return Reference<RemoteTask>();
    return twitch->unlink_account();
}
} // namespace online_demonware::bd
