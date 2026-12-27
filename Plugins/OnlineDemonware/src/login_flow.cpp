#include "login_flow.hpp"

#include <cstddef>
#include <cstring>

namespace online_demonware
{
namespace
{
bool covers(uint32_t struct_size, size_t offset, size_t member_size) { return struct_size >= offset + member_size; }
} // namespace

LoginPlan plan_login(const FerriteOnlineCredentials* credentials)
{
    LoginPlan plan;
    const auto refuse = [&plan](uint32_t code, const char* message)
    {
        plan.code = code;
        plan.message = message;
        return plan;
    };
    if (credentials == nullptr || credentials->struct_size < offsetof(FerriteOnlineCredentials, token) + sizeof(credentials->token))
        return refuse(FERRITE_ONLINE_INVALID_ARGUMENT, "DEMONWARE signs in with the identity platform's credentials; none were given");
    if (credentials->kind != FERRITE_ONLINE_CREDENTIAL_EXTERNAL_PLATFORM_TICKET)
        return refuse(FERRITE_ONLINE_NOT_SUPPORTED, "DEMONWARE signs in only with an EXTERNAL_PLATFORM_TICKET routed from the identity platform");
    if (credentials->platform_name.data == nullptr || credentials->platform_name.size == 0 || credentials->platform_name.size > 64)
        return refuse(FERRITE_ONLINE_INVALID_ARGUMENT, "the credentials do not name the platform that issues the ticket");
    if (credentials->token.size != 0)
        return refuse(FERRITE_ONLINE_INVALID_ARGUMENT, "the token must be empty: DEMONWARE fetches its own ticket and takes the account id from the service");
    plan.issuer.assign(credentials->platform_name.data, credentials->platform_name.size);
    if (covers(credentials->struct_size, offsetof(FerriteOnlineCredentials, display_name), sizeof(credentials->display_name)) &&
        credentials->display_name.data != nullptr)
        plan.display_name.assign(credentials->display_name.data, credentials->display_name.size);
    if (plan.display_name.empty())
        return refuse(FERRITE_ONLINE_INVALID_ARGUMENT, "the credentials carry no display name: the account name is never guessed");
    if (plan.display_name.find('\0') != std::string::npos)
        return refuse(FERRITE_ONLINE_INVALID_ARGUMENT, "the display name contains a NUL byte");
    return plan;
}

uint32_t request_app_ticket(const FerriteOnlineHostV1* host, FerriteOnlineRequestId request, const std::string& issuer, const uint8_t* binding,
    uint32_t binding_size)
{
    if (host == nullptr || !covers(host->struct_size, offsetof(FerriteOnlineHostV1, request_external_ticket2), sizeof(host->request_external_ticket2)) ||
        host->request_external_ticket2 == nullptr)
        return FERRITE_ONLINE_NOT_SUPPORTED;
    if (issuer.empty() || binding == nullptr || binding_size == 0 || binding_size > FERRITE_ONLINE_AUDIENCE_APP_DATA_MAX_BYTES)
        return FERRITE_ONLINE_INVALID_ARGUMENT;
    FerriteOnlineAudience audience;
    std::memset(&audience, 0, sizeof(audience));
    audience.struct_size = sizeof(audience);
    audience.kind = FERRITE_ONLINE_AUDIENCE_APP_DATA;
    audience.bytes = FerriteOnlineBlob{binding, binding_size};
    audience.purpose = FerriteOnlineStr{"login", 5};
    return host->request_external_ticket2(host->host, request, FerriteOnlineStr{issuer.data(), static_cast<uint32_t>(issuer.size())}, &audience);
}

bool read_ticket_payload(const uint8_t* payload, uint32_t size, const uint8_t** bytes, uint32_t* count)
{
    if (bytes != nullptr) *bytes = nullptr;
    if (count != nullptr) *count = 0;
    if (payload == nullptr || size < sizeof(FerriteOnlineTicketPayload) || bytes == nullptr || count == nullptr) return false;
    FerriteOnlineTicketPayload ticket;
    std::memcpy(&ticket, payload, sizeof(ticket));
    if (ticket.bytes.size == 0 || ticket.bytes.size > kMaxAppTicketBytes || static_cast<uint64_t>(ticket.bytes.offset) + ticket.bytes.size > size) return false;
    *bytes = payload + ticket.bytes.offset;
    *count = ticket.bytes.size;
    return true;
}

AuthFailure describe_auth_failure(bd::LobbyErrorCode code)
{
    using bd::LobbyErrorCode;
    AuthFailure out;
    switch (code)
    {
    case LobbyErrorCode::AuthNoError:
        out.code = FERRITE_ONLINE_OK;
        out.message = "";
        break;
    case LobbyErrorCode::AuthBadAccount:
    case LobbyErrorCode::AuthAccountExpired:
    case LobbyErrorCode::AuthAccountLocked:
    case LobbyErrorCode::UseridBanned:
        out.code = FERRITE_ONLINE_ACCESS_DENIED;
        out.message = "the online service refused this account (bad, expired, locked or banned)";
        break;
    case LobbyErrorCode::AuthSteamAppIdMismatch:
        out.code = FERRITE_ONLINE_ACCESS_DENIED;
        out.message = "the online service refused the Steam ticket: it belongs to another app id";
        break;
    case LobbyErrorCode::AuthTitleDisabled:
        out.code = FERRITE_ONLINE_SERVICE_UNAVAILABLE;
        out.message = "the online service has this title disabled";
        out.retryable = true;
        break;
    case LobbyErrorCode::AuthBadRequest:
    case LobbyErrorCode::AuthBadTitleId:
        out.code = FERRITE_ONLINE_PLATFORM_ERROR;
        out.message = "the online service rejected the authentication request";
        break;
    case LobbyErrorCode::AuthUnknownError:
        out.code = FERRITE_ONLINE_PLATFORM_ERROR;
        out.message = "the authentication reply could not be verified (BD_AUTH_UNKNOWN_ERROR)";
        break;
    default:
        out.code = FERRITE_ONLINE_ACCESS_DENIED;
        out.message = "the online service refused the sign-in";
        break;
    }
    return out;
}
} // namespace online_demonware
