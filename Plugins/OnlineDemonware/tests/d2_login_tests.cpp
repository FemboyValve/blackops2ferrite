// Standalone checks of the DEMONWARE sign-in path (src/login_flow.*, AuthService::get_auth_ticket). No engine, no network: a fake engine host returns a
// canned application ticket. Build and run with tests/run_tests.ps1 -Test d2_login.
//   * plan_login          : the routed credentials (EXTERNAL_PLATFORM_TICKET, issuer named, empty token, display name); a missing display name fails closed
//   * request_app_ticket  : the host call carries APP_DATA with exactly the 88 request bytes; no host call / refusal is reported
//   * read_ticket_payload : the canned ticket payload is read back; malformed payloads are refused
//   * auth request bytes  : the type 28 request built from that ticket (type, title id, ticket length, ticket bits)
//   * auth reply          : the account id and name come from the service's reply (get_auth_ticket); an auth failure maps to a clear status
#include "bd/core/bit_buffer.hpp"
#include "bd/core/crypto_backend.hpp"
#include "bd/core/crypto_utils.hpp"
#include "bd/lobby/auth_common.hpp"
#include "bd/lobby/auth_service.hpp"
#include "bd/lobby/auth_service_steam.hpp"
#include "login_flow.hpp"
#include "test_only_exe_keys.hpp"

#include <cstdio>
#include <cstring>
#include <string>
#include <vector>

using namespace online_demonware;
using namespace online_demonware::bd;

namespace
{
int failures = 0;
void check(bool condition, const char* label)
{
    if (condition) return;
    ++failures;
    std::printf("FAIL: %s\n", label);
}

bool magic_provider_value(void* user, uint* value, std::string*)
{
    *value = *static_cast<uint*>(user);
    return true;
}

// ---- a fake engine host ------------------------------------------------------------------------------------------------------------
struct FakeHost
{
    int calls = 0;
    FerriteOnlineRequestId request = 0;
    std::string platform;
    uint32_t kind = 0;
    std::string purpose;
    std::vector<uint8_t> data;
    uint32_t answer = FERRITE_ONLINE_PENDING;

    FerriteOnlineHostV1 table{};
    FakeHost()
    {
        table.struct_size = sizeof(table);
        table.host = this;
        table.request_external_ticket2 = &FakeHost::ticket2;
    }
    static uint32_t FERRITE_ONLINE_CALL ticket2(void* host, FerriteOnlineRequestId request, FerriteOnlineStr platform, const FerriteOnlineAudience* audience)
    {
        auto* self = static_cast<FakeHost*>(host);
        ++self->calls;
        self->request = request;
        self->platform.assign(platform.data, platform.size);
        self->kind = audience->kind;
        self->purpose.assign(audience->purpose.data, audience->purpose.size);
        self->data.assign(audience->bytes.data, audience->bytes.data + audience->bytes.size);
        return self->answer;
    }
};

FerriteOnlineCredentials credentials(const char* issuer, const char* name, uint32_t kind = FERRITE_ONLINE_CREDENTIAL_EXTERNAL_PLATFORM_TICKET)
{
    FerriteOnlineCredentials c{};
    c.struct_size = sizeof(c);
    c.kind = kind;
    if (issuer != nullptr) c.platform_name = FerriteOnlineStr{issuer, static_cast<uint32_t>(std::strlen(issuer))};
    if (name != nullptr) c.display_name = FerriteOnlineStr{name, static_cast<uint32_t>(std::strlen(name))};
    return c;
}

void test_plan_login()
{
    FerriteOnlineCredentials good = credentials("STEAM", "Alice");
    LoginPlan plan = plan_login(&good);
    check(plan.code == FERRITE_ONLINE_OK && plan.issuer == "STEAM" && plan.display_name == "Alice", "routed credentials with a display name are accepted");
    FerriteOnlineCredentials no_name = credentials("STEAM", nullptr);
    plan = plan_login(&no_name);
    check(plan.code == FERRITE_ONLINE_INVALID_ARGUMENT && plan.display_name.empty() && !plan.message.empty(), "a missing display name fails closed (no default name)");
    FerriteOnlineCredentials empty_name = credentials("STEAM", "");
    check(plan_login(&empty_name).code == FERRITE_ONLINE_INVALID_ARGUMENT, "an empty display name fails closed");
    FerriteOnlineCredentials old_layout = good;
    old_layout.struct_size = static_cast<uint32_t>(offsetof(FerriteOnlineCredentials, display_name)); // a caller built before contract minor 2
    check(plan_login(&old_layout).code == FERRITE_ONLINE_INVALID_ARGUMENT, "credentials too short to carry a display name fail closed");
    FerriteOnlineCredentials no_issuer = credentials(nullptr, "Alice");
    check(plan_login(&no_issuer).code == FERRITE_ONLINE_INVALID_ARGUMENT, "credentials without an issuing platform are refused");
    FerriteOnlineCredentials automatic = credentials("STEAM", "Alice", FERRITE_ONLINE_CREDENTIAL_AUTO);
    check(plan_login(&automatic).code == FERRITE_ONLINE_NOT_SUPPORTED, "only the routed ticket credential is supported");
    const uint8_t id_bytes[8] = {1, 2, 3, 4, 5, 6, 7, 8};
    FerriteOnlineCredentials with_token = good;
    with_token.token = FerriteOnlineBlob{id_bytes, 8};
    check(plan_login(&with_token).code == FERRITE_ONLINE_INVALID_ARGUMENT, "a token (a user id in disguise) is refused");
    check(plan_login(nullptr).code == FERRITE_ONLINE_INVALID_ARGUMENT, "no credentials are refused");
}

void test_request_app_ticket()
{
    FakeHost host;
    uint8_t binding[AuthService::kSteamRequestDataSize];
    for (uint32_t i = 0; i < sizeof(binding); ++i) binding[i] = static_cast<uint8_t>(0x30 + i);
    const uint32_t code = request_app_ticket(&host.table, 77, "STEAM", binding, sizeof(binding));
    check(code == FERRITE_ONLINE_PENDING && host.calls == 1 && host.request == 77, "the app ticket request reaches the host");
    check(host.platform == "STEAM" && host.kind == FERRITE_ONLINE_AUDIENCE_APP_DATA && host.purpose == "login", "APP_DATA audience for the issuing platform, purpose login");
    check(host.data.size() == 88 && std::memcmp(host.data.data(), binding, 88) == 0, "the audience carries exactly the 88 request bytes (binary, no encoding)");

    host.answer = FERRITE_ONLINE_BUSY;
    check(request_app_ticket(&host.table, 78, "STEAM", binding, 88) == FERRITE_ONLINE_BUSY, "a host refusal is reported as is");
    FerriteOnlineHostV1 old_host = host.table;
    old_host.struct_size = static_cast<uint32_t>(offsetof(FerriteOnlineHostV1, request_external_ticket2)); // an engine before the call existed
    check(request_app_ticket(&old_host, 79, "STEAM", binding, 88) == FERRITE_ONLINE_NOT_SUPPORTED, "an engine without request_external_ticket2 is NOT_SUPPORTED");
    check(request_app_ticket(nullptr, 80, "STEAM", binding, 88) == FERRITE_ONLINE_NOT_SUPPORTED, "no host: NOT_SUPPORTED");
    check(request_app_ticket(&host.table, 81, "", binding, 88) == FERRITE_ONLINE_INVALID_ARGUMENT, "no issuer: INVALID_ARGUMENT");
    check(request_app_ticket(&host.table, 82, "STEAM", binding, 0) == FERRITE_ONLINE_INVALID_ARGUMENT, "no data: INVALID_ARGUMENT");
    check(host.calls == 2, "refused requests never reach the host");
}

std::vector<uint8_t> ticket_payload(const std::vector<uint8_t>& bytes)
{
    std::vector<uint8_t> payload(sizeof(FerriteOnlineTicketPayload) + bytes.size(), 0);
    FerriteOnlineTicketPayload head{};
    head.ticket = 5;
    head.bytes = FerriteOnlineSpan{static_cast<uint32_t>(sizeof(head)), static_cast<uint32_t>(bytes.size())};
    std::memcpy(payload.data(), &head, sizeof(head));
    if (!bytes.empty()) std::memcpy(payload.data() + sizeof(head), bytes.data(), bytes.size());
    return payload;
}

void test_ticket_payload()
{
    const std::vector<uint8_t> ticket = {0xa1, 0xa2, 0xa3, 0xa4, 0xa5};
    const std::vector<uint8_t> payload = ticket_payload(ticket);
    const uint8_t* bytes = nullptr;
    uint32_t count = 0;
    check(read_ticket_payload(payload.data(), static_cast<uint32_t>(payload.size()), &bytes, &count) && count == 5 && std::memcmp(bytes, ticket.data(), 5) == 0,
        "the canned ticket payload is read back");
    check(!read_ticket_payload(payload.data(), 4, &bytes, &count), "a short payload is refused");
    check(!read_ticket_payload(nullptr, 0, &bytes, &count), "no payload is refused");
    const std::vector<uint8_t> empty = ticket_payload({});
    check(!read_ticket_payload(empty.data(), static_cast<uint32_t>(empty.size()), &bytes, &count), "an empty ticket is refused");
    std::vector<uint8_t> overrun = payload;
    FerriteOnlineTicketPayload head{};
    std::memcpy(&head, overrun.data(), sizeof(head));
    head.bytes.size = 4000;
    std::memcpy(overrun.data(), &head, sizeof(head));
    check(!read_ticket_payload(overrun.data(), static_cast<uint32_t>(overrun.size()), &bytes, &count), "a span beyond the payload is refused");
    head.bytes.size = kMaxAppTicketBytes + 1;
    std::vector<uint8_t> huge(sizeof(head) + kMaxAppTicketBytes + 1, 0);
    std::memcpy(huge.data(), &head, sizeof(head));
    check(!read_ticket_payload(huge.data(), static_cast<uint32_t>(huge.size()), &bytes, &count), "a ticket above the limit is refused");
}

void test_auth_request_from_ticket()
{
    // The binding: what the service asks the identity platform to bind into the app ticket.
    AuthService service(0x47dd, Addr("127.0.0.1:3074"));
    uint size = 0;
    const uchar* data = service.get_steam_request_data("Alice", &size);
    check(size == 88 && data != nullptr && std::strcmp(reinterpret_cast<const char*>(data + 24), "Alice") == 0, "the binding is cookie key + the credentials' account name");
    // The canned ticket, as the host would deliver it, becomes the type 28 request.
    const std::vector<uint8_t> ticket = {0x10, 0x20, 0x30, 0x40, 0x50, 0x60, 0x70};
    uchar cookie[24];
    std::memcpy(cookie, data, 24);
    Reference<BitBuffer> request = build_steam_authorization_request(cookie, 0x47dd, ticket.data(), static_cast<uint>(ticket.size()), 0, 0x01020304u);
    check(request && request->get_data()[0] == 0x1c, "the request is message type 28");
    if (request)
    {
        BitBuffer reader(request->get_data(), request->get_write_position(), true);
        uchar rest = 0, flag = 0, echoed[7] = {};
        uint seed = 0, title = 0, length = 0;
        check(reader.read_bits(&rest, 7) && rest == (0x1c >> 1) && reader.read_bits(&flag, 1) && (flag & 1) == 1, "type byte and the type-check bit");
        reader.set_type_check(true);
        check(reader.read_uint32(&seed) && seed == 0x01020304u && reader.read_uint32(&title) && title == 0x47dd && reader.read_uint32(&length) && length == 7,
            "IV seed, title id and ticket length");
        check(reader.read_bits(echoed, 56) && std::memcmp(echoed, ticket.data(), 7) == 0, "the ticket bytes are carried unchanged");
    }
}

void test_auth_reply_account_id()
{
    if (!crypto_available())
    {
        std::printf("SKIP: auth reply (libtomcrypt not vendored)\n");
        return;
    }
    uint magic = test_only::kMagicNumber;
    AuthUtility::set_magic_number_provider(&magic_provider_value, &magic);
    AuthService service(0x47dd, Addr("127.0.0.1:3074"));
    uint size = 0;
    const uchar* binding = service.get_steam_request_data("Alice", &size);
    uchar cookie[24];
    std::memcpy(cookie, binding, 24);
    check(service.get_auth_ticket().m_userID == 0, "before a reply there is no account id");

    uchar plain[128] = {};
    uint at = 0;
    const uint title = 0x47dd;
    const uchar type = 1;
    const ulong64 account = 0x0123456789abcdefull;
    std::memcpy(plain + at, &magic, 4); at += 4;
    std::memcpy(plain + at, &type, 1); at += 1;
    std::memcpy(plain + at, &title, 4); at += 4;
    at += 4 + 4 + 8; // issued, expires, license id
    std::memcpy(plain + at, &account, 8); at += 8;
    std::memcpy(plain + at, "Alice", 5); at += 64;
    uchar session[24];
    for (uint i = 0; i < 24; ++i) session[i] = static_cast<uchar>(0x40 + i);
    std::memcpy(plain + at, session, 24);
    const uint seed = 0x1234abcdu;
    uchar iv[24] = {};
    CryptoUtils::calculate_initial_vector(seed, iv);
    uchar cipher[128] = {};
    check(CryptoUtils::encrypt(cookie, iv, plain, cipher, 128), "ticket encryption");
    uchar service_ticket[128];
    for (uint i = 0; i < 128; ++i) service_ticket[i] = static_cast<uchar>(i * 3);

    const auto make_reply = [&](uint error_code)
    {
        const uchar head = 0;
        Reference<BitBuffer> reply = make_reference<BitBuffer>(&head, 8u, true);
        reply->set_type_check(true);
        reply->write_uint32(error_code);
        reply->write_uint32(seed);
        reply->write_bits(cipher, 0x400);
        reply->write_bits(service_ticket, 0x400);
        Reference<BitBuffer> received = make_reference<BitBuffer>(reply->get_data(), reply->get_write_position(), true);
        uchar skip = 0;
        received->read_bits(&skip, 7);
        received->set_type_check(true);
        return received;
    };
    check(service.handle_reply(kAuthSteamReplyType, make_reply(700)) == LobbyErrorCode::AuthNoError, "the good reply authenticates");
    check(service.get_auth_ticket().m_userID == account, "the account id is the service's (AuthTicket::m_userID), not a caller's");
    check(std::strcmp(service.get_auth_ticket().m_username, "Alice") == 0, "the account name of the ticket is readable");

    // a refused account maps to a clear status
    const LobbyErrorCode refused = service.handle_reply(kAuthSteamReplyType, make_reply(714));
    check(refused == LobbyErrorCode::AuthAccountLocked, "the server's refusal code is returned");
    const AuthFailure failure = describe_auth_failure(refused);
    check(failure.code == FERRITE_ONLINE_ACCESS_DENIED && failure.message[0] != '\0', "a locked account is ACCESS_DENIED with a message");
    check(describe_auth_failure(LobbyErrorCode::AuthSteamAppIdMismatch).code == FERRITE_ONLINE_ACCESS_DENIED, "an app id mismatch is ACCESS_DENIED");
    check(describe_auth_failure(LobbyErrorCode::AuthTitleDisabled).retryable, "a disabled title is retryable");
    check(describe_auth_failure(LobbyErrorCode::AuthUnknownError).code == FERRITE_ONLINE_PLATFORM_ERROR, "an unverifiable reply is a PLATFORM_ERROR");
    check(describe_auth_failure(LobbyErrorCode::AuthNoError).code == FERRITE_ONLINE_OK, "no error is OK");
    AuthUtility::set_magic_number_provider(nullptr, nullptr);
}
} // namespace

int main()
{
    test_plan_login();
    test_request_app_ticket();
    test_ticket_payload();
    test_auth_request_from_ticket();
    test_auth_reply_account_id();
    if (failures == 0) std::printf("d2_login_tests: all checks passed\n");
    return failures == 0 ? 0 : 1;
}
