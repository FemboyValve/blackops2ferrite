// bdAuthService-steam (chunk C4; recomp bdLobby/bdLobby_bdAuthService-steam.cpp: MP 00a44db0 request builder, 00a44d30 GetSteamRequestData,
// 00a45170 AuthorizeSteam, 0093beb0 handleSteamReply). The members live in auth_service.hpp; this header exposes the pure request builder so
// the byte layout can be tested.
//
// Request bit layout (BitBuffer, little endian bit order): byte 0x1c (the message type), the type-check flag bit set (header "type 28, the
// type-check bit"), then typed u32 values: IV seed, title id, ticket length in bytes, followed by the ticket bits; with a discriminator:
// typed u32 8, then 64 bits = 3DES-CBC(cookieKey, IV(seed)) of {BD_MAGIC_NUMBER, serviceId}.
#pragma once

#include "bd/core/bit_buffer.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
// The type 28 authorization request. Null when a discriminator is requested but BD_MAGIC_NUMBER cannot be resolved, or its encryption fails.
Reference<BitBuffer> build_steam_authorization_request(const uchar* cookie_key24, uint title_id, const void* ticket, uint ticket_size,
    uint service_id, uint iv_seed);
} // namespace online_demonware::bd
