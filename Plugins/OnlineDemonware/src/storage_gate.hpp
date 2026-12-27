// The one decision a Storage call makes before it touches the lobby: is the account signed in to the Demonware lobby? Kept free of platform state so
// tests/e2_storage_tests.cpp can check it. A call made before the routed sign-in completed (or after the lobby dropped) is refused AT ONCE with
// FERRITE_ONLINE_NOT_SIGNED_IN: it is never queued, never dropped silently and never left pending, so the caller can retry once the sign-in is up.
#pragma once

#include "ferrite_online_platform_abi.h"

#include <cstdint>

namespace online_demonware
{
inline uint32_t storage_gate(uint64_t request_context, uint64_t platform_context, uint64_t request_user, uint64_t local_user_handle, uint32_t sign_in_state, bool lobby_connected)
{
    if (request_context != platform_context || platform_context == 0) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if ((request_user != 0 && request_user != local_user_handle) || sign_in_state != FERRITE_ONLINE_SIGNED_IN || !lobby_connected) return FERRITE_ONLINE_NOT_SIGNED_IN;
    return FERRITE_ONLINE_OK;
}
} // namespace online_demonware
