// Encrypted application tickets: the decisions that need no Steamworks types, so tests/encrypted_app_ticket_tests.cpp builds
// without the SDK. The platform serves FERRITE_ONLINE_AUDIENCE_APP_DATA (caller data bound into an encrypted app ticket) with
// ISteamUser::RequestEncryptedAppTicket(data) and, when the EncryptedAppTicketResponse_t call result arrives,
// ISteamUser::GetEncryptedAppTicket. Nothing here names the service that will decrypt the ticket.
#pragma once

#include "ferrite_online_platform_abi.h"

#include <cstdint>

namespace online_steam
{
constexpr uint32_t kMaxAppDataBytes = FERRITE_ONLINE_AUDIENCE_APP_DATA_MAX_BYTES; // what the engine accepts
constexpr uint32_t kEncryptedTicketBufferBytes = 4096;                            // first GetEncryptedAppTicket buffer
constexpr uint32_t kEncryptedTicketMaxBytes = 65536;                              // refuse anything larger than this
constexpr uint64_t kEncryptedTicketStaleUs = 60ull * 1000000ull;                  // a call result that never arrives frees the slot
constexpr uint32_t kEncryptedTicketRetryAfterMs = 10000;                          // Steam rate limits these requests

// EResult values this file maps (platform_core.cpp static_asserts each against the SDK enum).
constexpr int kEResultOk = 1;
constexpr int kEResultNoConnection = 3;
constexpr int kEResultBusy = 10;
constexpr int kEResultTimeout = 16;
constexpr int kEResultLimitExceeded = 25;
constexpr int kEResultDuplicateRequest = 29;
constexpr int kEncryptedAppTicketResponseCallback = 154; // EncryptedAppTicketResponse_t::k_iCallback

// Is this audience a well formed APP_DATA request? OK, or the result code to refuse it with.
inline uint32_t check_app_data_audience(const FerriteOnlineAudience* audience)
{
    if (audience == nullptr || audience->struct_size < sizeof(FerriteOnlineAudience)) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (audience->kind != FERRITE_ONLINE_AUDIENCE_APP_DATA) return FERRITE_ONLINE_NOT_SUPPORTED;
    if (audience->bytes.size > kMaxAppDataBytes) return FERRITE_ONLINE_INVALID_ARGUMENT;
    if (audience->bytes.size != 0 && audience->bytes.data == nullptr) return FERRITE_ONLINE_INVALID_ARGUMENT;
    return FERRITE_ONLINE_OK;
}

struct EncryptedTicketOutcome
{
    uint32_t code = FERRITE_ONLINE_PLATFORM_ERROR;
    uint32_t retry_after_ms = 0;
    bool retryable = false;
    const char* message = "Steam did not issue the encrypted app ticket.";
};

// The result of the Steam call: `io_failed` is true when the call result itself could not be read.
inline EncryptedTicketOutcome map_encrypted_ticket_result(bool io_failed, int eresult)
{
    EncryptedTicketOutcome out;
    if (io_failed)
    {
        out.code = FERRITE_ONLINE_NETWORK_ERROR;
        out.retryable = true;
        out.message = "Steam did not answer the encrypted app ticket request.";
        return out;
    }
    switch (eresult)
    {
    case kEResultOk:
        out.code = FERRITE_ONLINE_OK;
        out.message = "";
        break;
    case kEResultLimitExceeded:
    case kEResultDuplicateRequest:
    case kEResultBusy:
        out.code = FERRITE_ONLINE_BUSY;
        out.retry_after_ms = kEncryptedTicketRetryAfterMs;
        out.retryable = true;
        out.message = "Steam limits encrypted app ticket requests; retry later.";
        break;
    case kEResultNoConnection:
        out.code = FERRITE_ONLINE_NETWORK_ERROR;
        out.retryable = true;
        out.message = "Steam has no connection for the encrypted app ticket.";
        break;
    case kEResultTimeout:
        out.code = FERRITE_ONLINE_TIMEOUT;
        out.retryable = true;
        out.message = "Steam timed out issuing the encrypted app ticket.";
        break;
    default:
        out.code = FERRITE_ONLINE_PLATFORM_ERROR; // the EResult travels as the platform code
        break;
    }
    return out;
}
} // namespace online_steam
