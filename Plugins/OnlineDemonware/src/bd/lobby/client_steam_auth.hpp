// client_steam_auth (chunk C4; recomp bdLobby/client_steam_auth.h: bdAuthService_GetSteamRequestData / bdAuthService_AuthorizeSteam).
// The two reconstructed client entry points as free functions over an AuthService (they are methods in this port: get_steam_request_data and
// authorize_steam). Header only.
#pragma once

#include "bd/lobby/auth_service.hpp"

namespace online_demonware::bd
{
inline const uchar* bd_auth_service_get_steam_request_data(AuthService& service, const char* user_name, uint* size)
{
    return service.get_steam_request_data(user_name, size);
}

inline bool bd_auth_service_authorize_steam(AuthService& service, const void* ticket, uint ticket_size, uint service_id)
{
    return service.authorize_steam(ticket, ticket_size, service_id);
}
} // namespace online_demonware::bd
