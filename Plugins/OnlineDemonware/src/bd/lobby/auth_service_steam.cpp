// bdAuthService-steam. Recomp: bdLobby/bdLobby_bdAuthService-steam.cpp (MP 00a44db0 / ZM 00a41640 request builder, MP 00a44d30 / ZM 00a415c0
// GetSteamRequestData, MP 00a45170 / ZM 00a41a00 AuthorizeSteam, 0093beb0 handleSteamReply).
//
// Evidence kept (CLIENT_ONLINE_RESTORATION_RESEARCH.md): message type 28, the type-check bit, three typed u32 values (IV seed, title 0x47dd,
// ticket length), 485 bytes on the wire for the production service; the cipher is 3DES (slot 1 of the cipher table); the Tiger-192 IV.
// RECOVERY FIXes: handleSteamReply copies the 24 byte session key and the title id of the ticket (the recomp lost the copy through a stack
// alias); the packed ticket parser reads both 64-bit ids.
// Deviation: retail returned success from handleSteamReply even when the ticket magic did not match (session key left untouched, later
// BD_LOBBY_PROTOCOL_ERROR 113); this port fails the reply instead (BD_AUTH_UNKNOWN_ERROR).
#include "bd/lobby/auth_service_steam.hpp"

#include "bd/core/crypto_utils.hpp"
#include "bd/core/truly_random.hpp"
#include "bd/lobby/auth_service.hpp"
#include "bd/lobby/remote_task_manager.hpp"
#include "bd/platform/platform_log.hpp"

#include <cstring>

namespace online_demonware::bd
{
namespace
{
constexpr const char* kChannel = "auth service";

void secure_zero(void* data, size_t size)
{
    volatile unsigned char* p = static_cast<volatile unsigned char*>(data);
    while (size-- != 0) *p++ = 0;
}
} // namespace

Reference<BitBuffer> build_steam_authorization_request(const uchar* cookie_key24, uint title_id, const void* ticket, uint ticket_size,
    uint service_id, uint iv_seed)
{
    uint magic = 0;
    uchar encrypted[8] = {};
    if (service_id != 0)
    {
        std::string error;
        if (!AuthUtility::magic_number(&magic, &error))
        {
            BD_LOG(LogType::Error, "err/", kChannel, "Cannot build the authorization discriminator: %s", error.c_str());
            return Reference<BitBuffer>();
        }
        const uint discriminator[2] = {magic, service_id};
        uchar iv[24] = {};
        CryptoUtils::calculate_initial_vector(iv_seed, iv);
        if (!CryptoUtils::encrypt(cookie_key24, iv, reinterpret_cast<const uchar*>(discriminator), encrypted, 8))
        {
            BD_LOG(LogType::Error, "err/", kChannel, "Cannot encrypt the authorization discriminator");
            return Reference<BitBuffer>();
        }
    }
    const uchar type = kAuthSteamRequestType;
    Reference<BitBuffer> buffer = make_reference<BitBuffer>(&type, 8u, true);
    buffer->set_type_check(false);
    buffer->write_data_type(BitBufferDataType::Bool); // a no-op while the type check is off
    const uchar checked = 0xff;
    buffer->write_bits(&checked, 1);
    buffer->set_type_check(true);
    buffer->write_uint32(iv_seed);
    buffer->write_uint32(title_id);
    buffer->write_uint32(ticket_size);
    buffer->write_bits(ticket, ticket_size * 8);
    if (service_id != 0)
    {
        buffer->write_uint32(8);
        buffer->write_bits(encrypted, 64);
    }
    return buffer;
}

const uchar* AuthService::get_steam_request_data(const char* user_name, uint* size)
{
    // 00a44d30: 24 random alphanumeric characters, then the zero padded, zero terminated user name (at most 63 characters).
    std::memset(m_steamCookieKey, 0, kSteamCookieKeySize);
    TrulyRandomImpl::get_instance().get_random_ubyte8(m_steamCookieKey, kSteamCookieKeySize);
    for (uint i = 0; i < kSteamCookieKeySize; ++i)
    {
        int value = static_cast<signed char>(m_steamCookieKey[i]);
        if (value <= 0) value = -value;
        value %= 62;
        m_steamCookieKey[i] = static_cast<uchar>(value < 26 ? value + 'a' : value < 52 ? value + 39 : value - 4);
    }
    uchar* name = m_steamCookieKey + kSteamCookieKeySize;
    std::memset(name, 0, kSteamUserNameSize);
    uint length = user_name != nullptr ? static_cast<uint>(std::strlen(user_name)) : 0u;
    if (length >= 63) length = 63;
    if (length != 0) std::memcpy(name, user_name, length);
    *size = kSteamRequestDataSize;
    return m_steamCookieKey;
}

bool AuthService::authorize_steam(const void* ticket, uint ticket_size, uint service_id)
{
    // 00a45170: only the ready state may replace the request.
    if (m_status != AuthStatus::Ready) return false;
    Reference<BitBuffer> request = build_steam_authorization_request(m_steamCookieKey, m_titleID, ticket, ticket_size, service_id,
        CryptoUtils::get_new_iv_seed());
    if (!request)
    {
        m_errorCode = LobbyErrorCode::StartTaskFailed;
        return false;
    }
    m_request = request;
    start_exchange();
    return true;
}

bool AuthService::handle_steam_reply(Reference<BitBuffer> reply)
{
    // 0093beb0
    uint seed = 0;
    bool ok = reply->read_uint32(&seed);
    uchar iv[24] = {};
    CryptoUtils::calculate_initial_vector(seed, iv);
    uchar encrypted_ticket[AuthTicket::kSerializedSize] = {};
    uchar plain_ticket[AuthTicket::kSerializedSize] = {};
    ok = ok && reply->read_bits(encrypted_ticket, 0x400);
    ok = ok && CryptoUtils::decrypt(m_steamCookieKey, iv, encrypted_ticket, plain_ticket, AuthTicket::kSerializedSize);
    AuthTicket ticket;
    ok = ok && ticket.deserialize(plain_ticket);
    ok = ok && reply->read_bits(m_authInfo.m_data, 0x400);
    if (ok)
    {
        uint magic = 0;
        std::string error;
        if (!AuthUtility::magic_number(&magic, &error))
        {
            BD_LOG(LogType::Error, "err/", kChannel, "Cannot verify the authorization ticket: %s", error.c_str());
            ok = false;
        }
        else if (ticket.m_magicNumber != magic)
        {
            BD_LOG(LogType::Warning, "warn/", kChannel, "The authorization ticket has the wrong magic number");
            ok = false;
        }
        else
        {
            std::memcpy(m_authInfo.m_sessionKey, ticket.m_sessionKey, sizeof(m_authInfo.m_sessionKey));
            m_authInfo.m_titleID = ticket.m_titleID;
            m_authInfo.m_IVSeed = seed;
            m_authTicket = ticket;
        }
    }
    secure_zero(plain_ticket, sizeof(plain_ticket));
    secure_zero(encrypted_ticket, sizeof(encrypted_ticket));
    return ok;
}
} // namespace online_demonware::bd
