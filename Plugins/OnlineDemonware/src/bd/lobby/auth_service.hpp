// bdAuthService (chunk C4; recomp bdLobby/bdLobby_bdAuthService.cpp: 00934770 ctor, 009348e0 dtor, 00934140 getAuthInfo, 00934130 getErrorCode,
// 00935620 getStatus, 00934b50 handleReply, 00934150 onConnect, 00934250 onConnectFailed, 00934330 onDisconnect, 00934530 startTask) and the
// Steam half in bdLobby/bdLobby_bdAuthService-steam.cpp (auth_service_steam.cpp: request data, authorize, handleSteamReply).
//
// The authentication service (title 0x47dd, port 0xc02, service id 0x11 in the retail client): a short TCP exchange over a LobbyConnection:
//   client -> 4 zero bytes (raw), then ONE framed (unencrypted) message holding the bit buffer request;
//   server -> one framed reply: [type byte][bit buffer: u32 error code (700 = BD_AUTH_NO_ERROR), ... ].
//  Steam request  type 0x1c (28) : type-check bit, u32 IV seed, u32 title id, u32 ticket length, ticket bits [, u32 8, 64 bit discriminator].
//  Steam reply    type 0x1d      : u32 IV seed, 128 byte ticket encrypted with the 24 byte cookie key (3DES, IV = Tiger-192 of the seed), the
//                                  128 byte service ticket (AuthInfo::m_data).
// Scope decision (Docs/DemonwarePort.md): the owner's path is the Steam ENCRYPTED APP TICKET. The legacy reply types (user/password 0x0b, license
// 0x0d/0x11, usernames 0x15, cd key 0x19/0x1b, migration 0x0f) and authorizeDedicatedHost / makeAuthHostForService (dedicated server logins)
// are NOT ported: they need key material (BD_MAGIC_LICENSE_KEY, a cd key XOR constant) this port never embeds, and a client never uses them.
//
// SEAM for the Steam ticket (owner decision): the ticket itself comes from the engine (request_external_ticket). The adapter calls
//     const void* data = service.get_steam_request_data(user_name, &size);   // 88 bytes the Steam ticket must be bound to
//     ... obtain the encrypted app ticket for `data` from the engine ...
//     service.authorize_steam(ticket, ticket_size, 0);
// then pumps get_status() until it leaves PendingReply and reads get_auth_info() (feed it to LobbyService::connect).
//
// Allowlist: starting the exchange is the pair (kAuthService, 1) of the dispatcher (kind Auth, Allowed).
#pragma once

#include "bd/core/addr.hpp"
#include "bd/core/bit_buffer.hpp"
#include "bd/core/common_addr.hpp"
#include "bd/core/referencable.hpp"
#include "bd/lobby/auth_common.hpp"
#include "bd/lobby/auth_ticket.hpp"
#include "bd/lobby/lobby_connection.hpp"
#include "bd/lobby/lobby_connection_listener.hpp"
#include "bd/lobby/lobby_error_code.hpp"
#include "bd/lobby/task_status.hpp"

namespace online_demonware::bd
{
// Auth request/reply message types (BD_AUTH_*). Only the Steam pair is ported.
constexpr uchar kAuthSteamRequestType = 0x1c; // 28
constexpr uchar kAuthSteamReplyType = 0x1d;

class AuthService : public LobbyConnectionListener
{
public:
    static constexpr uint kSteamCookieKeySize = 24;
    static constexpr uint kSteamUserNameSize = 64;
    static constexpr uint kSteamRequestDataSize = kSteamCookieKeySize + kSteamUserNameSize; // 88
    static constexpr ushort kDefaultAuthPort = 0xc02;                                       // 3074 (dwGetAuthService)

    AuthService(uint title_id, const Addr& auth_service_addr);
    ~AuthService() override;
    AuthService(const AuthService&) = delete;
    AuthService& operator=(const AuthService&) = delete;

    // ---- Steam (auth_service_steam.cpp) -------------------------------------------------------------------------------------------------
    // bdAuthService_GetSteamRequestData (MP 00a44d30): fills a fresh 24 byte alphanumeric cookie key and the NUL terminated user name (63 chars max)
    // behind it; *size = 88. The returned pointer is valid until the next call. Steam must bind exactly these 88 bytes into the ticket.
    const uchar* get_steam_request_data(const char* user_name, uint* size);
    // bdAuthService_AuthorizeSteam (MP 00a45170): builds the type 28 request and starts the exchange. False unless the service is Ready or
    // when the request cannot be built (service_id != 0 needs BD_MAGIC_NUMBER, see auth_common.hpp). `service_id` 0 = no discriminator.
    bool authorize_steam(const void* ticket, uint ticket_size, uint service_id);
    // handleSteamReply (0093beb0): decrypts and stores the ticket / session key of a type 0x1d reply. False on a malformed reply.
    bool handle_steam_reply(Reference<BitBuffer> reply);

    // ---- common --------------------------------------------------------------------------------------------------------------------------
    // Pumps the connection; returns Ready again once the reply was handled (then get_error_code() holds the result: 700 = success).
    AuthStatus get_status();
    const AuthInfo& get_auth_info() const { return m_authInfo; }
    // The decrypted ticket of the last good reply (user id, account name, times); all zero before one. Never log the session key.
    const AuthTicket& get_auth_ticket() const { return m_authTicket; }
    LobbyErrorCode get_error_code() const { return m_errorCode; }
    uint get_title_id() const { return m_titleID; }
    void set_buffer_sizes(uint send_buf_size, uint recv_buf_size)
    {
        m_sendBufSize = send_buf_size;
        m_recvBufSize = recv_buf_size;
    }
    // handleReply (00934b50): decodes a reply (error code first). Returns the server's code (BD_AUTH_NO_ERROR on success).
    LobbyErrorCode handle_reply(uchar reply_type, Reference<BitBuffer> reply);

    // LobbyConnectionListener
    void on_connect(Reference<LobbyConnection> connection) override;
    void on_connect_failed(Reference<LobbyConnection> connection) override;
    void on_disconnect(Reference<LobbyConnection> connection) override;

    // Test seam: the request that would be sent.
    const Reference<BitBuffer>& get_request() const { return m_request; }

private:
    void start_exchange();
    bool begin_connection();

    uint m_titleID;
    Reference<CommonAddr> m_authServiceAddr;
    Reference<LobbyConnection> m_connection;
    AuthStatus m_status;
    Reference<BitBuffer> m_request;
    AuthInfo m_authInfo;
    AuthTicket m_authTicket;
    uchar m_steamCookieKey[kSteamRequestDataSize];
    LobbyErrorCode m_errorCode;
    uint m_sendBufSize;
    uint m_recvBufSize;
};
} // namespace online_demonware::bd
