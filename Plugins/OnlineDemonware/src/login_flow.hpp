// The pure decisions of the DEMONWARE sign-in (no network, no engine state), so tests/d2_login_tests.cpp can run them with a fake host:
//  * plan_login        : what the routed sign-in credentials must look like (EXTERNAL_PLATFORM_TICKET issued by the identity platform, an empty
//                        token, a display name). Fails closed: there is no default account name.
//  * request_app_ticket: asks the identity platform, through the engine host, for an encrypted application ticket that carries the 88 bytes
//                        AuthService::get_steam_request_data produced (cookie key + account name). The platform fetches nothing else.
//  * read_ticket_payload: the FerriteOnlineTicketPayload the host completion delivers.
//  * describe_auth_failure: the result code and message of a failed authentication.
// Nothing here logs ticket bytes or keys.
#pragma once

#include "bd/lobby/lobby_error_code.hpp"
#include "ferrite_online_platform_abi.h"

#include <cstdint>
#include <string>

namespace online_demonware
{
inline constexpr uint32_t kMaxAppTicketBytes = 4096; // an encrypted app ticket is far smaller; anything larger is refused

struct LoginPlan
{
    uint32_t code = FERRITE_ONLINE_OK; // OK = the credentials are usable
    std::string message;               // why not (no PII)
    std::string issuer;                // the platform whose app ticket authenticates the account (credentials.platform_name)
    std::string display_name;          // the account name (PII)
};

LoginPlan plan_login(const FerriteOnlineCredentials* credentials);

// PENDING when the request was started (the ticket completes through on_host_completion), else the refusal. `binding` is copied by the engine.
uint32_t request_app_ticket(const FerriteOnlineHostV1* host, FerriteOnlineRequestId request, const std::string& issuer, const uint8_t* binding,
    uint32_t binding_size);

// Validates the completion payload and returns the ticket bytes (a view into `payload`).
bool read_ticket_payload(const uint8_t* payload, uint32_t size, const uint8_t** bytes, uint32_t* count);

struct AuthFailure
{
    uint32_t code = FERRITE_ONLINE_ACCESS_DENIED;
    const char* message = "";
    bool retryable = false;
};
AuthFailure describe_auth_failure(bd::LobbyErrorCode code);
} // namespace online_demonware
