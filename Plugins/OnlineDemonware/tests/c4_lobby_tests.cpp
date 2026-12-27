// Standalone checks of chunk C4 (lobby core, auth, remote tasks, anticheat, HTTP wrapper, dwUtils): src/bd/lobby and src/bd/dw/dw_utils.cpp.
// Build and run with tests/run_tests.ps1 -Test c4_lobby (Windows) or tests/run_tests.sh (POSIX). Exit code 0 = all checks passed.
// No engine and no internet: the framing tests talk to a loopback TCP listener created by this file. Crypto checks need the vendored
// libtomcrypt and are reported as SKIP without it. Every RECOVERY FIX listed in Docs/DemonwareProvenance.md for C4 has a test here:
//   * AuthTicket reads both 64-bit ids and the session key              (test_auth_ticket)
//   * AuthHostToServicePlainText::serialize writes the whole license id (test_auth_common)
//   * initTaskBuffer task id is a uchar                                  (test_task_byte_buffer)
//   * sendTask IV zeroed / header built in place / HMAC + padding        (test_encrypted_frame, test_loopback_framing)
//   * handleSteamReply copies the session key and title id               (test_steam_reply)
//   * push 0x13 / 0x15 / 0x1d / 0x1e handler arguments                   (test_push_messages)
//   * dwGetLocalCommonAddr keeps an owned reference / real public IP     (test_dw_utils)
//   * every remote task start goes through the dispatcher                (test_dispatcher_gate)
#include "bd/core/bit_buffer.hpp"
#include "bd/core/byte_buffer.hpp"
#include "bd/core/crypto_backend.hpp"
#include "bd/core/crypto_utils.hpp"
#include "bd/core/h_mac_sha1.hpp"
#include "bd/dispatch/remote_task_dispatcher.hpp"
#include "bd/dw/dw_utils.hpp"
#include "bd/lobby/anti_cheat.hpp"
#include "bd/lobby/anti_cheat_challenges.hpp"
#include "bd/lobby/anti_cheat_responses.hpp"
#include "bd/lobby/auth_common.hpp"
#include "bd/lobby/auth_service.hpp"
#include "bd/lobby/auth_service_steam.hpp"
#include "bd/lobby/auth_ticket.hpp"
#include "bd/lobby/bool_result.hpp"
#include "bd/lobby/client_anticheat_report.hpp"
#include "bd/lobby/http_wrapper_curl.hpp"
#include "bd/lobby/key_value_pair.hpp"
#include "bd/lobby/lobby_connection.hpp"
#include "bd/lobby/lobby_error_code.hpp"
#include "bd/lobby/lobby_service.hpp"
#include "bd/lobby/notification.hpp"
#include "bd/lobby/remote_task.hpp"
#include "bd/lobby/remote_task_manager.hpp"
#include "bd/lobby/task_byte_buffer.hpp"
#include "bd/lobby/time_stamp.hpp"
#include "bd/lobby/title_utilities.hpp"
#include "bd/platform/platform_timing_win32.hpp"
#include "test_only_exe_keys.hpp"

#include <algorithm>
#include <chrono>
#include <cstdio>
#include <cstring>
#include <string>
#include <thread>
#include <vector>

#if defined(_WIN32)
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <winsock2.h>
#include <ws2tcpip.h>
#pragma comment(lib, "ws2_32.lib")
using test_socket_t = SOCKET;
constexpr test_socket_t kInvalidSocket = INVALID_SOCKET;
#else
#include <arpa/inet.h>
#include <netinet/in.h>
#include <sys/socket.h>
#include <unistd.h>
using test_socket_t = int;
constexpr test_socket_t kInvalidSocket = -1;
#endif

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

// Writes `fill` into a counting buffer, then into an exactly sized typed buffer.
template <class F>
Reference<ByteBuffer> make_typed_buffer(F fill)
{
    ByteBuffer counter(0u, true);
    fill(counter);
    Reference<ByteBuffer> real = make_reference<ByteBuffer>(counter.get_buffer_size(), true);
    real->allocate_buffer();
    fill(*real);
    return real;
}

// ---- TaskByteBuffer --------------------------------------------------------------------------------------------------------------------
void test_task_byte_buffer()
{
    {
        TaskByteBuffer buffer(10u, false);
        check(buffer.has_storage(), "task buffer allocates for a non zero size");
        check(buffer.get_padding_size() == 6, "padding = ((size + 0xb) & ~7) - size");
        check(buffer.get_task_data_size() == 6 + 14 + 10, "task data = padding + 14 + size");
        check(buffer.get_buffer() - buffer.get_header_start() == 14, "the payload starts 14 bytes behind the storage start");
        buffer.set_header_size(5);
        check(buffer.get_buffer() - buffer.get_header_start() == 5, "header start = payload - header size");
        buffer.set_header_size(13);
        check(buffer.get_valid_header_size() == 13, "header size 13 is kept");
        buffer.set_header_size(14);
        check(buffer.get_valid_header_size() == 14 && buffer.get_buffer() - buffer.get_header_start() == 14, "header size 14");
        buffer.set_header_size(200);
        check(buffer.get_valid_header_size() == 14, "a header size above 13 is clamped to 14");
    }
    {
        // Counting mode (size 0), then allocate_buffer (answerChallenges / writeStats use this).
        TaskByteBuffer counting(0u, true);
        check(!counting.has_storage(), "a size 0 task buffer has no storage");
        check(counting.write_uint32(1) && counting.write_uint16(2), "counting writes succeed");
        check(counting.get_buffer_size() == (1 + 4) + (1 + 2), "typed counting writes add tag + value bytes");
        counting.allocate_buffer();
        check(counting.has_storage() && counting.get_buffer() != nullptr, "allocate_buffer after counting");
        check(counting.get_buffer() - counting.get_header_start() == 14, "allocated storage keeps the header room");
        check(counting.write_uint32(1) && counting.write_uint16(2) && counting.get_data_size() == 8, "real writes after allocate_buffer");
        check(counting.get_buffer()[0] == static_cast<uchar>(BitBufferDataType::UnsignedInteger32), "typed value tag written first");
        counting.allocate_buffer(); // warns "Buffer already allocated." and changes nothing
        check(counting.get_data_size() == 8, "a second allocate_buffer keeps the buffer");
    }
    {
        const uchar source[5] = {1, 2, 3, 4, 5};
        TaskByteBuffer copy(static_cast<const void*>(source), 5u, false);
        check(copy.get_buffer_size() == 5 && std::memcmp(copy.get_buffer(), source, 5) == 0, "the byte constructor copies the payload");
        check(copy.get_data_size() == 0, "the byte constructor leaves the write pointer at the front (retail)");
        TaskByteBuffer none(static_cast<const void*>(nullptr), 5u, false);
        check(!none.has_storage(), "a null byte pointer allocates nothing");
    }
    {
        // RECOVERY FIX 00935740: the task id is a uchar (the retail slot was widened and read uninitialised).
        Reference<TaskByteBuffer> task = make_reference<TaskByteBuffer>(16u, true);
        RemoteTaskManager::init_task_buffer(task, 0x26, 4);
        check(task->get_data_size() == 3 && task->get_buffer()[0] == 0x26 && task->get_buffer()[1] == static_cast<uchar>(BitBufferDataType::UnsignedChar8) &&
                  task->get_buffer()[2] == 4,
            "initTaskBuffer writes service (raw) and task id (typed uchar)");
    }
    {
        TaskByteBuffer empty_payload(0u, true);
        empty_payload.reserve_header_room();
        check(empty_payload.has_storage() && empty_payload.get_header_start() != nullptr, "reserve_header_room gives an empty payload a header");
    }
}

// ---- error codes, results ----------------------------------------------------------------------------------------------------------------
void test_error_codes_and_results()
{
    check(std::strcmp(lobby_error_code_to_string(LobbyErrorCode::NoError), "BD_NO_ERROR") == 0, "error text of 0");
    check(std::strcmp(lobby_error_code_to_string(LobbyErrorCode::AuthNoError), "BD_AUTH_NO_ERROR") == 0 &&
              static_cast<uint>(LobbyErrorCode::AuthNoError) == 700,
        "BD_AUTH_NO_ERROR is 700");
    check(static_cast<uint>(LobbyErrorCode::LobbyProtocolError) == 113 && static_cast<uint>(LobbyErrorCode::AsynchronousError) == 200 &&
              static_cast<uint>(LobbyErrorCode::AuthBadRequest) == 701,
        "protocol error code values");
    check(std::strcmp(lobby_error_code_to_string(static_cast<LobbyErrorCode>(721)), "BD_AUTH_3DS_TOKEN_VERIFICATION_FAILED") == 0,
        "a value shared by two names returns the first");
    check(std::strcmp(lobby_error_code_to_string(static_cast<LobbyErrorCode>(99999)), "Unknown bdLobbyErrorCode") == 0, "unknown code text");
    char text[80] = {};
    dw_lobby_error_code_to_string(LobbyErrorCode::SendFailed, text);
    check(std::strcmp(text, "BD_SEND_FAILED") == 0, "error text into a buffer");

    TimeStamp stamp;
    Reference<ByteBuffer> value = make_typed_buffer([](ByteBuffer& b) { b.write_uint32(1234); });
    check(stamp.deserialize(value) && stamp.m_timeStamp == 1234, "bdTimeStamp reads one u32");
    BoolResult flag;
    value = make_typed_buffer([](ByteBuffer& b) { b.write_bool(true); });
    check(flag.deserialize(value) && flag.m_result, "bdBoolResult reads a bool");
    KeyValuePair pair;
    value = make_typed_buffer([](ByteBuffer& b) { b.write_uint16(7); b.write_int64(-5); });
    check(pair.deserialize(value) && pair.m_index == 7 && pair.m_value == -5 && pair.m_updateType == 1, "bdKeyValuePair reads index and value");
    Notification note;
    value = make_typed_buffer([](ByteBuffer& b)
        {
            b.write_uint32(3); b.write_uint32(99); b.write_uint64(5);
            b.write_uint64(11); b.write_string("src", 0x40);
            b.write_uint64(12); b.write_string("aff", 0x40);
            b.write_uint64(13); b.write_string("team", 0x40);
        });
    check(note.deserialize(value) && note.m_type == 3 && note.m_teamID == 13 && std::strcmp(note.m_teamName, "team") == 0 &&
              std::strcmp(note.m_sourceUserName, "src") == 0,
        "bdNotification reads all groups");
}

// ---- auth ---------------------------------------------------------------------------------------------------------------------------------
void test_auth_ticket()
{
    // RECOVERY FIX: both 64-bit ids and the 24 byte session key are read from the packed 128 byte ticket.
    uchar raw[128] = {};
    uint at = 0;
    const auto put = [&](const void* data, uint size) { std::memcpy(raw + at, data, size); at += size; };
    const uint magic = 0x11223344u, title = 0x47dd, issued = 100, expires = 200;
    const uchar type = 7;
    const ulong64 license = 0x1122334455667788ull, user = 0x99aabbccddeeff00ull;
    char name[64] = "tester";
    uchar key[24];
    for (uint i = 0; i < 24; ++i) key[i] = static_cast<uchar>(i + 1);
    const uchar hash_magic[3] = {'U', '3', '"'};
    const uchar hash[4] = {1, 2, 3, 4};
    put(&magic, 4); put(&type, 1); put(&title, 4); put(&issued, 4); put(&expires, 4); put(&license, 8); put(&user, 8);
    put(name, 64); put(key, 24); put(hash_magic, 3); put(hash, 4);
    check(at == 128, "the packed ticket is 128 bytes");
    AuthTicket ticket;
    check(ticket.deserialize(raw), "ticket deserializes");
    check(ticket.m_magicNumber == magic && ticket.m_type == 7 && ticket.m_titleID == 0x47dd && ticket.m_timeIssued == 100 && ticket.m_timeExpires == 200,
        "ticket scalar fields");
    check(ticket.m_licenseID == license && ticket.m_userID == user, "ticket reads both complete 64-bit ids");
    check(std::strcmp(ticket.m_username, "tester") == 0 && std::memcmp(ticket.m_sessionKey, key, 24) == 0, "ticket user name and 24 byte session key");
    check(std::memcmp(ticket.m_hash, hash, 4) == 0 && ticket.m_usingHashMagicNumber[0] == 'U', "ticket hash fields");
    AuthTicket defaults;
    check(defaults.m_usingHashMagicNumber[0] == 'U' && defaults.m_usingHashMagicNumber[1] == '3' && defaults.m_usingHashMagicNumber[2] == '"',
        "default hash magic is U3\"");
    check(!defaults.deserialize(nullptr), "a null ticket buffer is ignored");
}

bool magic_provider_value(void* user, uint* value, std::string*)
{
    *value = *static_cast<uint*>(user);
    return true;
}

void test_auth_common()
{
    uchar buffer[16];
    std::memset(buffer, 0xff, sizeof(buffer));
    AuthHostToServicePlainText plain;
    plain.m_licenseID = 0x0102030405060708ull;
    plain.serialize(buffer, sizeof(buffer));
    check(buffer[0] == 8 && buffer[7] == 1 && buffer[8] == 0 && buffer[15] == 0, "host-to-service plain text: whole license id, rest zeroed");

    AuthUtility::set_magic_number_provider(nullptr, nullptr);
    uint magic = 0;
    std::string error;
    check(!AuthUtility::magic_number(&magic, &error) && error.find("BD_MAGIC_NUMBER") != std::string::npos, "an unresolved BD_MAGIC_NUMBER fails with a clear message");
    uint stored = test_only::kMagicNumber;
    AuthUtility::set_magic_number_provider(&magic_provider_value, &stored);
    check(AuthUtility::magic_number(&magic, &error) && magic == stored, "a registered provider supplies BD_MAGIC_NUMBER");
    AuthUtility::set_magic_number_provider(nullptr, nullptr);

    uchar key[24];
    std::memset(key, 0x55, sizeof(key));
    error.clear();
    const bool have_key = AuthUtility::get_license_key(nullptr, key, &error);
    if (have_key)
    {
        // The installed game is present: the default key is read from its data and equals the test-only SDK placeholder.
        check(std::memcmp(key, test_only::kLicenseKey, 24) == 0, "the default license key read from the installed game equals the test-only placeholder");
        std::printf("note: default license key branch 'game installed' exercised; 'game absent' branch not exercised\n");
    }
    else
    {
        check(!error.empty(), "without the game the default license key fails with a clear message");
        bool zeroed = true;
        for (const uchar b : key) zeroed = zeroed && b == 0;
        check(zeroed, "a failed license key read leaves zeros");
        std::printf("SKIP: default license key value check (installed game not found: %s)\n", error.c_str());
    }

    if (crypto_available())
    {
        check(AuthUtility::get_user_id("Player") == AuthUtility::get_user_id("player") && AuthUtility::get_user_id("Player") != 0,
            "the user id is the Tiger-192 of the lower cased name");
        check(AuthUtility::get_license_id("ABC") != 0 && AuthUtility::get_license_id(nullptr) == 0, "license id");
        uchar a[24], b[24];
        check(AuthUtility::get_license_key("code", a) && AuthUtility::get_license_key("code", b) && std::memcmp(a, b, 24) == 0, "license key from a code");
    }
    else
    {
        std::printf("SKIP: AuthUtility hashes (libtomcrypt not vendored)\n");
    }
}

void test_steam_request()
{
    AuthService service(0x47dd, Addr("127.0.0.1:3074"));
    uint size = 0;
    const uchar* data = service.get_steam_request_data("Player", &size);
    check(size == 88 && data != nullptr, "steam request data is 88 bytes");
    bool alnum = true;
    for (uint i = 0; i < 24; ++i)
    {
        const uchar c = data[i];
        alnum = alnum && ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'));
    }
    check(alnum, "the cookie key is 24 alphanumeric characters");
    check(std::strcmp(reinterpret_cast<const char*>(data + 24), "Player") == 0 && data[24 + 6] == 0, "the user name follows the cookie key");
    const std::string long_name(100, 'x');
    data = service.get_steam_request_data(long_name.c_str(), &size);
    check(data[24 + 62] == 'x' && data[24 + 63] == 0, "the user name is cut at 63 characters");

    // The type 28 request (no discriminator): byte 0x1c, one untyped bool bit, three typed u32 and the ticket bits.
    uchar cookie[24];
    for (uint i = 0; i < 24; ++i) cookie[i] = static_cast<uchar>('a' + i % 26);
    const uchar ticket[5] = {0xa1, 0xa2, 0xa3, 0xa4, 0xa5};
    Reference<BitBuffer> request = build_steam_authorization_request(cookie, 0x47dd, ticket, 5, 0, 0xaabbccddu);
    check(request && request->get_data()[0] == 0x1c, "the request starts with message type 28");
    check(request && request->get_write_position() == 8 + 1 + 3 * 37 + 40 && request->get_data_byte_size() == 20, "request bit length");
    if (request)
    {
        BitBuffer reader(request->get_data(), request->get_write_position(), true);
        uchar rest = 0;
        uchar bool_bit = 0;
        uint seed = 0, title = 0, length = 0;
        uchar echoed[5] = {};
        check(reader.read_bits(&rest, 7) && rest == (0x1c >> 1), "type byte bits");
        check(reader.read_bits(&bool_bit, 1) && (bool_bit & 1) == 1, "the type-check bit of the header is set");
        reader.set_type_check(true);
        check(reader.read_uint32(&seed) && seed == 0xaabbccddu, "typed IV seed");
        check(reader.read_uint32(&title) && title == 0x47dd, "typed title id 0x47dd");
        check(reader.read_uint32(&length) && length == 5, "typed ticket length");
        check(reader.read_bits(echoed, 40) && std::memcmp(echoed, ticket, 5) == 0, "ticket bytes");
    }
    // A discriminator needs BD_MAGIC_NUMBER: unresolved -> no request.
    AuthUtility::set_magic_number_provider(nullptr, nullptr);
    check(!build_steam_authorization_request(cookie, 0x47dd, ticket, 5, 0x11, 1), "a discriminator without BD_MAGIC_NUMBER builds nothing");
    uint magic = test_only::kMagicNumber;
    AuthUtility::set_magic_number_provider(&magic_provider_value, &magic);
    if (crypto_available())
    {
        Reference<BitBuffer> with_discriminator = build_steam_authorization_request(cookie, 0x47dd, ticket, 5, 0x11, 1);
        check(with_discriminator && with_discriminator->get_write_position() == 8 + 1 + 3 * 37 + 40 + 37 + 64, "request with discriminator: typed 8 + 64 bits");
        if (with_discriminator)
        {
            // Decrypt the discriminator with the cookie key: {BD_MAGIC_NUMBER (test-only 0xEFBDADDE), service id}.
            BitBuffer reader(with_discriminator->get_data(), with_discriminator->get_write_position(), true);
            uchar skip[8] = {};
            uint value = 0;
            uchar encrypted[8] = {};
            reader.read_bits(skip, 7);                     // rest of the type byte (the constructor consumed the flag bit)
            reader.read_bits(skip, 1);                     // untyped type-check bit
            reader.set_type_check(true);
            reader.read_uint32(&value); reader.read_uint32(&value); reader.read_uint32(&value); // seed, title, ticket length
            uchar ticket_echo[5];
            reader.read_bits(ticket_echo, 40);
            const bool got_bits = reader.read_uint32(&value) && value == 8 && reader.read_bits(encrypted, 64);
            if (!got_bits) std::printf("  discriminator length: actual %u expected 8, read position %u of %u bits\n", value, reader.get_read_position(), reader.get_max_write_position());
            check(got_bits, "discriminator length and bits");
            uchar iv[24] = {};
            CryptoUtils::calculate_initial_vector(1, iv);
            uint plain[2] = {};
            const bool decrypted = CryptoUtils::decrypt(cookie, iv, encrypted, reinterpret_cast<uchar*>(plain), 8) && plain[0] == test_only::kMagicNumber && plain[1] == 0x11;
            if (!decrypted) std::printf("  discriminator: actual magic %08x service %08x, expected %08x %08x\n", plain[0], plain[1], test_only::kMagicNumber, 0x11u);
            check(decrypted, "the discriminator decrypts to {test-only BD_MAGIC_NUMBER, service id}");
        }
    }
    else
    {
        std::printf("SKIP: steam request discriminator (libtomcrypt not vendored)\n");
    }
    AuthUtility::set_magic_number_provider(nullptr, nullptr);
}

void test_steam_reply()
{
    if (!crypto_available())
    {
        std::printf("SKIP: handleSteamReply (libtomcrypt not vendored)\n");
        return;
    }
    uint magic = test_only::kMagicNumber;
    AuthUtility::set_magic_number_provider(&magic_provider_value, &magic);
    AuthService service(0x47dd, Addr("127.0.0.1:3074"));
    uint size = 0;
    const uchar* request_data = service.get_steam_request_data("Player", &size);
    uchar cookie[24];
    std::memcpy(cookie, request_data, 24);

    uchar plain[128] = {};
    uint at = 0;
    const uint title = 0x47dd;
    const uchar type = 1;
    std::memcpy(plain + at, &magic, 4); at += 4;
    std::memcpy(plain + at, &type, 1); at += 1;
    std::memcpy(plain + at, &title, 4); at += 4;
    at += 4 + 4 + 8 + 8 + 64; // times, ids, user name
    uchar session[24];
    for (uint i = 0; i < 24; ++i) session[i] = static_cast<uchar>(0x40 + i);
    std::memcpy(plain + at, session, 24);

    const uint seed = 0x1234abcdu;
    uchar iv[24] = {};
    CryptoUtils::calculate_initial_vector(seed, iv);
    uchar cipher[128] = {};
    check(CryptoUtils::encrypt(cookie, iv, plain, cipher, 128), "3DES encryption of the ticket");
    uchar service_ticket[128];
    for (uint i = 0; i < 128; ++i) service_ticket[i] = static_cast<uchar>(i * 3);

    const auto make_reply = [&](uint error_code, uint ticket_magic_override)
    {
        uchar cipher_used[128];
        std::memcpy(cipher_used, cipher, 128);
        if (ticket_magic_override != 0)
        {
            uchar altered[128];
            std::memcpy(altered, plain, 128);
            std::memcpy(altered, &ticket_magic_override, 4);
            CryptoUtils::encrypt(cookie, iv, altered, cipher_used, 128);
        }
        const uchar head = 0;
        Reference<BitBuffer> reply = make_reference<BitBuffer>(&head, 8u, true);
        reply->set_type_check(true);
        reply->write_uint32(error_code);
        reply->write_uint32(seed);
        reply->write_bits(cipher_used, 0x400);
        reply->write_bits(service_ticket, 0x400);
        // The reply reader starts after the type-check bit, exactly like a received reply.
        Reference<BitBuffer> received = make_reference<BitBuffer>(reply->get_data(), reply->get_write_position(), true);
        uchar skip = 0;
        received->read_bits(&skip, 7); // the rest of the head byte
        received->set_type_check(true);
        return received;
    };

    {
        Reference<BitBuffer> reply = make_reply(700, 0);
        const LobbyErrorCode code = service.handle_reply(kAuthSteamReplyType, reply);
        check(code == LobbyErrorCode::AuthNoError, "a good steam reply returns BD_AUTH_NO_ERROR (700)");
        const AuthInfo& info = service.get_auth_info();
        check(std::memcmp(info.m_sessionKey, session, 24) == 0, "RECOVERY FIX: handleSteamReply copies the 24 byte session key");
        check(info.m_titleID == 0x47dd && info.m_IVSeed == seed, "title id and IV seed are stored");
        check(std::memcmp(info.m_data, service_ticket, 128) == 0, "the 128 byte service ticket is stored");
    }
    {
        Reference<BitBuffer> reply = make_reply(701, 0);
        check(service.handle_reply(kAuthSteamReplyType, reply) == LobbyErrorCode::AuthBadRequest, "a server error code is returned as is");
    }
    {
        Reference<BitBuffer> reply = make_reply(700, 0x0badf00du);
        check(service.handle_reply(kAuthSteamReplyType, reply) == LobbyErrorCode::AuthUnknownError, "a ticket with the wrong magic fails (retail succeeded silently)");
        check(service.handle_reply(0x0b, make_reply(700, 0)) == LobbyErrorCode::AuthUnknownError, "an unsupported reply type fails");
    }
    AuthUtility::set_magic_number_provider(nullptr, nullptr);
    AuthService other(0x47dd, Addr("127.0.0.1:3074"));
    other.get_steam_request_data("x", &size);
    check(other.handle_reply(kAuthSteamReplyType, make_reply(700, 0)) == LobbyErrorCode::AuthUnknownError, "without BD_MAGIC_NUMBER the ticket cannot be verified and fails");
}

// ---- anticheat -------------------------------------------------------------------------------------------------------------------------------
void test_anti_cheat_classes()
{
    Reference<ByteBuffer> wire = make_typed_buffer([](ByteBuffer& b)
        {
            b.write_uint16(2);
            b.write_uint16(5); b.write_uint64(0x1234); b.write_uint16(2);
            const uchar p0[3] = {1, 2, 3};
            const uchar p1[1] = {9};
            b.write_blob(p0, 3); b.write_blob(p1, 1);
            b.write_uint16(6); b.write_uint64(0x5678); b.write_uint16(0);
        });
    AntiCheatChallenges challenges;
    check(challenges.deserialize(wire) && challenges.get_num_challenges() == 2, "two challenges deserialize");
    const AntiCheatChallenge* first = challenges.get_challenge_by_index(0);
    check(first != nullptr && first->m_functionID == 5 && first->m_challengeID == 0x1234 && first->m_parameters.size() == 2, "challenge header");
    check(first != nullptr && first->m_parameters[0].get_size() == 3 && first->m_parameters[0].get_data()[2] == 3 && first->m_parameters[1].get_data()[0] == 9,
        "challenge parameters are blobs");
    check(challenges.get_challenge_by_index(2) == nullptr, "an out of range challenge index returns null");

    Reference<ByteBuffer> truncated = make_typed_buffer([](ByteBuffer& b)
        {
            b.write_uint16(3);
            b.write_uint16(5); b.write_uint64(1); b.write_uint16(0);
        });
    AntiCheatChallenges broken;
    check(!broken.deserialize(truncated), "a challenge list shorter than its count fails");

    AntiCheatResponses responses;
    AntiCheatChallenge a, b;
    a.m_challengeID = 77;
    b.m_challengeID = 88;
    responses.add_response(a, 5);
    responses.add_response(b, 9);
    responses.add_response(a, 6); // the same challenge: replaced
    check(responses.get_num_responses() == 2, "an answer to a known challenge replaces the old one");
    ByteBuffer counting(0u, true);
    check(responses.serialize(&counting), "responses serialize into a counting buffer");
    Reference<ByteBuffer> out = make_reference<ByteBuffer>(counting.get_buffer_size(), true);
    out->allocate_buffer();
    check(responses.serialize(out.get()), "responses serialize");
    ushort count = 0;
    ulong64 id0 = 0, id1 = 0;
    longlong r0 = 0, r1 = 0;
    uint blob_size = 0;
    out->set_data_size(out->get_buffer_size());
    check(out->read_uint16(&count) && count == 2 && out->read_uint64(&id0) && id0 == 77 && out->read_int64(&r0) && r0 == 6 && out->read_uint64(&id1) &&
              id1 == 88 && out->read_int64(&r1) && r1 == 9 && out->read_blob(nullptr, &blob_size) && blob_size == 0,
        "serialized responses read back: count, (id, answer) pairs, empty log blob");
    responses.set_log_message("hello", 5);
    check(responses.get_log_message_size() == 5, "log message size");
    responses.clear();
    check(responses.get_num_responses() == 0 && responses.get_log_message_size() == 0, "clear");
}

// ---- remote task / manager ---------------------------------------------------------------------------------------------------------------
struct FakeLink
{
    Reference<LobbyConnection> connection;
    explicit FakeLink(LobbyConnectionStatus status = LobbyConnectionStatus::Connecting)
    {
        connection = make_reference<LobbyConnection>(make_reference<CommonAddr>(Addr("127.0.0.1:1")), static_cast<LobbyConnectionListener*>(nullptr));
        connection->set_status_for_tests(status);
    }
};

// Starts getServerTime with the fake link forced to Connecting (a real socket may close the unconnected connection while it pumps).
Reference<RemoteTask> start_time_task(FakeLink& link, TitleUtilities& titles, TimeStamp* stamp)
{
    link.connection->set_status_for_tests(LobbyConnectionStatus::Connecting);
    return titles.get_server_time(stamp);
}

void test_remote_task_replies()
{
    FakeLink link;
    RemoteTaskManager manager(link.connection, false);
    TitleUtilities titles(&manager);

    // The frame of an unencrypted task: [u32 length][u8 0][service 0x0c][typed uchar tag 3][task 6][no-type tag 0].
    TimeStamp stamp;
    Reference<RemoteTask> task = start_time_task(link, titles, &stamp);
    check(task && task->get_status() == TaskStatus::Pending && manager.get_num_pending_tasks() == 1, "getServerTime starts a pending task");
    std::vector<uchar> frame;
    link.connection->get_queued_bytes(&frame);
    const uchar expected_frame[] = {5, 0, 0, 0, 0, 0x0c, static_cast<uchar>(BitBufferDataType::UnsignedChar8), 6, static_cast<uchar>(BitBufferDataType::NoType)};
    check(frame.size() == sizeof(expected_frame) && std::memcmp(frame.data(), expected_frame, sizeof(expected_frame)) == 0, "unencrypted task frame bytes");

    // First reply: transaction id, error 0, one result set, numResults, totalNumResults, the row.
    Reference<ByteBuffer> reply = make_typed_buffer([](ByteBuffer& b)
        {
            b.write_uint64(0x1111); b.write_uint32(0); b.write_ubyte8(1); b.write_uint32(1); b.write_uint32(1); b.write_uint32(1234);
        });
    manager.handle_lsg_task_reply(reply);
    check(task->get_status() == TaskStatus::Done && task->get_error_code() == LobbyErrorCode::NoError && task->get_transaction_id() == 0x1111, "task completes");
    check(stamp.m_timeStamp == 1234 && manager.get_num_pending_tasks() == 0, "the result row is filled and the task leaves the queue");
    manager.handle_lsg_task_reply(reply); // nothing pending: warns, no crash

    // Error reply.
    TimeStamp stamp2;
    Reference<RemoteTask> failing = start_time_task(link, titles, &stamp2);
    manager.handle_lsg_task_reply(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(5); b.write_uint32(108); }));
    check(failing->get_status() == TaskStatus::Failed && failing->get_error_code() == LobbyErrorCode::ServiceNotAvailable, "a server error fails the task");

    // Asynchronous reply: first BD_ASYNCHRONOUS_ERROR, then the async result by transaction id.
    TimeStamp stamp3;
    Reference<RemoteTask> async_task = start_time_task(link, titles, &stamp3);
    manager.handle_lsg_task_reply(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(0x2222); b.write_uint32(200); }));
    check(async_task->get_status() == TaskStatus::Pending && manager.get_num_async_tasks() == 1, "BD_ASYNCHRONOUS_ERROR parks the task");
    manager.handle_async_result(make_typed_buffer([](ByteBuffer& b)
        {
            b.write_uint64(0x2222); b.write_uint32(0); b.write_uint32(1); b.write_uint32(1); b.write_uint32(777);
        }));
    check(async_task->get_status() == TaskStatus::Done && stamp3.m_timeStamp == 777 && manager.get_num_async_tasks() == 0, "the async result completes the parked task");

    // The async result arrives BEFORE the first reply: it is stored and applied when the reply comes.
    TimeStamp stamp4;
    Reference<RemoteTask> early = start_time_task(link, titles, &stamp4);
    manager.handle_async_result(make_typed_buffer([](ByteBuffer& b)
        {
            b.write_uint64(0x3333); b.write_uint32(0); b.write_uint32(1); b.write_uint32(1); b.write_uint32(888);
        }));
    check(manager.get_num_async_results() == 1, "an early async result is stored");
    manager.handle_lsg_task_reply(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(0x3333); b.write_uint32(200); }));
    check(early->get_status() == TaskStatus::Done && stamp4.m_timeStamp == 888 && manager.get_num_async_results() == 0, "the stored async result is applied");

    // Orphaned async results are discarded when no task is waiting.
    manager.handle_async_result(make_typed_buffer([](ByteBuffer& b) { b.write_uint64(0x4444); }));
    manager.clean_up_async_state();
    check(manager.get_num_async_results() == 0, "no pending task: an unknown async result is not kept");

    // The non LSG reply path (lobby message type 1): the oldest task completes with the raw reply.
    TimeStamp stamp5;
    Reference<RemoteTask> plain_task = start_time_task(link, titles, &stamp5);
    ByteBuffer* raw_reply = new ByteBuffer(16u, false);
    raw_reply->allocate_buffer();
    const ulong64 tx = 0x5555;
    raw_reply->write(&tx, 8);
    manager.handle_task_reply(Reference<ByteBuffer>(raw_reply));
    check(plain_task->get_status() == TaskStatus::Done && plain_task->get_transaction_id() == 0x5555, "handleTaskReply stops the oldest task");

    // The manager fails tasks that are still waiting when it is destroyed.
    Reference<RemoteTask> orphan;
    {
        FakeLink other_link;
        RemoteTaskManager other(other_link.connection, false);
        TitleUtilities other_titles(&other);
        TimeStamp s;
        orphan = start_time_task(other_link, other_titles, &s);
        check(orphan->get_status() == TaskStatus::Pending, "pending before the manager dies");
    }
    check(orphan->get_status() == TaskStatus::Failed && orphan->get_error_code() == LobbyErrorCode::StartTaskFailed, "~RemoteTaskManager fails waiting tasks");

    // No lobby connection: the send fails.
    RemoteTaskManager detached(Reference<LobbyConnection>(), false);
    TitleUtilities detached_titles(&detached);
    TimeStamp s6;
    Reference<RemoteTask> lost = detached_titles.get_server_time(&s6);
    check(lost && lost->get_status() == TaskStatus::Failed && lost->get_error_code() == LobbyErrorCode::SendFailed, "no connection: BD_SEND_FAILED");
}

void test_remote_task_timeout()
{
    RemoteTask task;
    check(task.get_status() == TaskStatus::Empty, "a new task is empty");
    task.start(0.01f);
    check(task.get_status() == TaskStatus::Pending, "started task is pending");
    std::this_thread::sleep_for(std::chrono::milliseconds(60));
    check(task.get_status() == TaskStatus::TimedOut, "a pending task times out");
    task.start(0.0f);
    std::this_thread::sleep_for(std::chrono::milliseconds(20));
    check(task.get_status() == TaskStatus::Pending, "timeout 0 never times out");
    task.cancel_task();
    check(task.get_status() == TaskStatus::Cancelled, "cancel");
}

void test_dispatcher_gate()
{
    FakeLink link;
    RemoteTaskManager manager(link.connection, false);
    bool called = false;
    const LobbyErrorCode refused = RemoteTaskManager::submit_task(4, 1, "test writeStats", [&] { called = true; return LobbyErrorCode::NoError; });
    check(refused == LobbyErrorCode::StartTaskFailed && !called, "a refused (stats write) pair is not started");
    const LobbyErrorCode unknown = RemoteTaskManager::submit_task(0x7e, 0x7e, "test unknown", [&] { called = true; return LobbyErrorCode::NoError; });
    check(unknown == LobbyErrorCode::StartTaskFailed && !called, "an unclassified pair is not started");
    const LobbyErrorCode allowed = RemoteTaskManager::submit_task(0x26, 4, "test", [&] { called = true; return LobbyErrorCode::NoError; });
    check(allowed == LobbyErrorCode::NoError && called, "an allowed pair runs");

    // start_lsg_task with a pair the allowlist does not know never reaches the connection.
    Reference<RemoteTask> task;
    const LobbyErrorCode lsg = RemoteTaskManager::submit_task(0x0a, 1, "test storage upload", [&] { return manager.start_lsg_task(&task, 0x0a, 1, "x", 1); });
    check(lsg == LobbyErrorCode::StartTaskFailed && manager.get_num_pending_tasks() == 0, "a storage upload is refused before it is framed");

    // Allowed pairs of this chunk are classified.
    check(classify(kAuthService, 1).allowed && classify(0x26, 2).allowed && classify(0x26, 4).allowed && classify(0x0c, 6).allowed, "the C4 pairs are allowed");
    for (const TaskSite& site : emittable_sites_core())
        if (site.service != 0 || site.task != 0) check(find_rule(site.service, site.task) != nullptr, "a C4 emit site is classified");
}

void test_anti_cheat_tasks()
{
    FakeLink link;
    RemoteTaskManager manager(link.connection, false);
    AntiCheat anti_cheat(&manager);
    AntiCheatResponses responses;
    AntiCheatChallenge challenge;
    challenge.m_challengeID = 3;
    responses.add_response(challenge, 42);
    link.connection->set_status_for_tests(LobbyConnectionStatus::Connecting);
    Reference<RemoteTask> task = anti_cheat.answer_challenges(responses);
    check(task && task->get_status() == TaskStatus::Pending, "answerChallenges starts a task");
    std::vector<uchar> frame;
    link.connection->get_queued_bytes(&frame);
    // Frame: [len][0][0x26][tag 3, 2][u16 tag + count 1] ...
    check(frame.size() > 9 && frame[4] == 0 && frame[5] == 0x26 && frame[6] == static_cast<uchar>(BitBufferDataType::UnsignedChar8) && frame[7] == 2, "answerChallenges header: service 0x26 task 2");
    check(frame[8] == static_cast<uchar>(BitBufferDataType::UnsignedInteger16) && frame[9] == 1 && frame[10] == 0, "answerChallenges: typed u16 response count");
    check(frame.back() == static_cast<uchar>(BitBufferDataType::NoType), "the frame ends with the no-type tag");

    // reportConsoleDetails
    FakeLink link2;
    RemoteTaskManager manager2(link2.connection, false);
    AntiCheat anti_cheat2(&manager2);
    ConsoleDetails details;
    const ConsoleDetailsDefaults defaults = console_details_defaults(GameProduct::Multiplayer);
    check(defaults.platform == 2 && defaults.build == 0x1cf6f4, "multiplayer console details defaults");
    const ConsoleDetailsDefaults zombies = console_details_defaults(GameProduct::Zombies);
    check(zombies.platform == 3 && zombies.build == 0x1d0723, "zombies console details defaults");
    details.platform = defaults.platform;
    details.build = defaults.build;
    details.identifier = 0x0102030405060708ull;
    details.controller_id = 9;
    details.internal_address = 0x0a010203ull;
    const uchar mac[6] = {1, 2, 3, 4, 5, 6};
    std::memcpy(details.mac, mac, 6);
    link2.connection->set_status_for_tests(LobbyConnectionStatus::Connecting);
    Reference<RemoteTask> report = client_anticheat_report_console_details(&anti_cheat2, details);
    check(report && report->get_status() == TaskStatus::Pending, "reportConsoleDetails starts a task");
    link2.connection->get_queued_bytes(&frame);
    // [len 4][0][0x26][tag][4][blob tag][len u32 tag?]... check the fixed prefix and the default platform id bytes.
    check(frame.size() > 20 && frame[5] == 0x26 && frame[7] == 4, "reportConsoleDetails header: service 0x26 task 4");
    bool found_default_id = false;
    const uchar default_id[8] = {0xb3, 0xb5, 0x56, 0x07, 0, 0, 0, 0};
    for (size_t i = 0; i + 8 <= frame.size(); ++i)
        if (std::memcmp(frame.data() + i, default_id, 8) == 0) found_default_id = true;
    check(found_default_id, "the default PC platform id 0x0756b5b3 is serialised");
    bool found_mac = false;
    for (size_t i = 0; i + 6 <= frame.size(); ++i)
        if (std::memcmp(frame.data() + i, mac, 6) == 0) found_mac = true;
    check(found_mac, "the MAC blob is serialised");
    check(client_anticheat_report_console_details(nullptr, details) == Reference<RemoteTask>(), "no service: no task");
}

void test_encrypted_frame()
{
    if (!crypto_available())
    {
        std::printf("SKIP: encrypted frame (libtomcrypt not vendored)\n");
        return;
    }
    FakeLink link;
    uchar session[24];
    for (uint i = 0; i < 24; ++i) session[i] = static_cast<uchar>(i + 1);
    link.connection->set_session_key(session);
    RemoteTaskManager manager(link.connection, true);
    TitleUtilities titles(&manager);
    TimeStamp stamp;
    Reference<RemoteTask> task = start_time_task(link, titles, &stamp);
    check(task && task->get_status() == TaskStatus::Pending, "encrypted task started");
    std::vector<uchar> frame;
    link.connection->get_queued_bytes(&frame);
    // message = 4 bytes (0x0c, tag 3, 6, no-type tag 0); padded = (4 + 0xb) & ~7 = 8; length field = 8 + 5 = 13; frame = 4 + 13 bytes.
    check(frame.size() == 4 + 13, "encrypted frame size");
    if (frame.size() != 17) return;
    uint length_field = 0, seed = 0xffffffffu;
    std::memcpy(&length_field, frame.data(), 4);
    std::memcpy(&seed, frame.data() + 5, 4);
    check(length_field == 13 && frame[4] == 1 && seed == 0, "length field, encryption flag 1 and the message counter as IV seed");
    uchar iv[24] = {};
    CryptoUtils::calculate_initial_vector(seed, iv);
    uchar plain[8] = {};
    check(CryptoUtils::decrypt(session, iv, frame.data() + 9, plain, 8), "the block decrypts with the session key");
    check(plain[4] == 0x0c && plain[5] == static_cast<uchar>(BitBufferDataType::UnsignedChar8) && plain[6] == 6 && plain[7] == 0,
        "the message follows the 4 HMAC bytes");
    HMacSHA1 mac(session, 24);
    uchar digest[20] = {};
    uint digest_size = sizeof(digest);
    check(mac.process(plain + 5, 3) && mac.get_data(digest, &digest_size) && std::memcmp(digest, plain, 4) == 0,
        "the first 4 HMAC-SHA1 bytes cover the message from byte 1 (the type byte is not covered)");
    // Second task: the message counter advances.
    TimeStamp stamp2;
    link.connection->set_status_for_tests(LobbyConnectionStatus::Connecting);
    titles.get_server_time(&stamp2);
    link.connection->get_queued_bytes(&frame);
    uint second_seed = 0;
    if (frame.size() >= 34) std::memcpy(&second_seed, frame.data() + 17 + 5, 4);
    check(frame.size() == 34 && second_seed == 1 && link.connection->get_message_count() == 2, "the message counter increments per frame");
}

// ---- push messages -----------------------------------------------------------------------------------------------------------------------
struct RecordingHandler : LobbyEventHandler
{
    ulong64 challenge_user = 0;
    uint challenge_count = 0;
    ulong64 im_sender = 0;
    std::string im_name, im_text;
    ulong64 logon_user = 0;
    ulong64 banned_user = 0;
    uint banned_level = 0;
    uint unhandled = 0;
    void on_challenges_received(ulong64 user_id, Reference<AntiCheatChallenges> challenges) override
    {
        challenge_user = user_id;
        challenge_count = challenges ? challenges->get_num_challenges() : 0;
    }
    void on_global_instant_message(ulong64 sender_id, const char* name, const void* message, uint size) override
    {
        im_sender = sender_id;
        im_name = name;
        im_text.assign(static_cast<const char*>(message), size);
    }
    void on_multiple_logon(ulong64 user_id) override { logon_user = user_id; }
    void on_player_banned(ulong64 user_id, uint level) override
    {
        banned_user = user_id;
        banned_level = level;
    }
    void on_unhandled_push_message(uint push_type, Reference<ByteBuffer>) override { unhandled = push_type; }
};

void test_push_messages()
{
    LobbyService service;
    RecordingHandler handler;
    service.register_event_handler(&handler);
    service.handle_push_message(make_typed_buffer([](ByteBuffer& b)
        {
            b.write_uint32(0x13); b.write_uint64(0xabcdef); b.write_string("name", 0x40);
            b.write_uint16(1); b.write_uint16(1); b.write_uint64(3); b.write_uint16(0);
        }));
    check(handler.challenge_user == 0xabcdef && handler.challenge_count == 1, "push 0x13: onChallengesReceived(userID, list) (RECOVERY FIX case 19)");
    service.handle_push_message(make_typed_buffer([](ByteBuffer& b)
        {
            b.write_uint32(0x15); b.write_uint64(0x99); b.write_string("bob", 0x40);
            b.write_blob("hi", 2);
        }));
    check(handler.im_sender == 0x99 && handler.im_name == "bob" && handler.im_text == "hi", "push 0x15: onGlobalInstantMessage(sender, name, text) (RECOVERY FIX case 21)");
    service.handle_push_message(make_typed_buffer([](ByteBuffer& b) { b.write_uint32(0x1d); b.write_uint64(0x77); }));
    check(handler.logon_user == 0x77, "push 0x1d: onMultipleLogon(userID) (RECOVERY FIX case 29)");
    service.handle_push_message(make_typed_buffer([](ByteBuffer& b) { b.write_uint32(0x1e); b.write_uint64(0x78); b.write_uint32(3); }));
    check(handler.banned_user == 0x78 && handler.banned_level == 3, "push 0x1e: onPlayerBanned(userID, level) (RECOVERY FIX case 30)");
    service.handle_push_message(make_typed_buffer([](ByteBuffer& b) { b.write_uint32(0x06); }));
    check(handler.unhandled == 6, "other push types reach onUnhandledPushMessage");
    service.handle_push_message(make_typed_buffer([](ByteBuffer& b) { b.write_uint32(0x14); b.write_uint64(1); })); // no task manager: ignored

    check(service.get_status() == LobbyConnectionStatus::NotConnected, "a new lobby service is not connected");
    check(service.get_anti_cheat() == nullptr && service.get_title_utilities() == nullptr, "service getters need a connection");
    check(!service.connect(Addr("127.0.0.1:1"), nullptr, false), "connect without auth info fails");
}

// ---- loopback framing ----------------------------------------------------------------------------------------------------------------------
struct RecordingListener : LobbyConnectionListener
{
    bool connected = false;
    bool failed = false;
    bool disconnected = false;
    void on_connect(Reference<LobbyConnection>) override { connected = true; }
    void on_connect_failed(Reference<LobbyConnection>) override { failed = true; }
    void on_disconnect(Reference<LobbyConnection>) override { disconnected = true; }
};

bool socket_send_all(test_socket_t s, const void* data, size_t size)
{
    const char* p = static_cast<const char*>(data);
    while (size != 0)
    {
        const int n = static_cast<int>(::send(s, p, static_cast<int>(size), 0));
        if (n <= 0) return false;
        p += n;
        size -= static_cast<size_t>(n);
    }
    return true;
}

bool socket_recv_exact(test_socket_t s, void* data, size_t size, int timeout_ms)
{
    char* p = static_cast<char*>(data);
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::milliseconds(timeout_ms);
    while (size != 0)
    {
        if (std::chrono::steady_clock::now() > deadline) return false;
        fd_set readable;
        FD_ZERO(&readable);
        FD_SET(s, &readable);
        timeval wait{0, 50 * 1000};
        if (::select(static_cast<int>(s) + 1, &readable, nullptr, nullptr, &wait) <= 0) continue;
        const int n = static_cast<int>(::recv(s, p, static_cast<int>(size), 0));
        if (n <= 0) return false;
        p += n;
        size -= static_cast<size_t>(n);
    }
    return true;
}

void close_socket(test_socket_t s)
{
#if defined(_WIN32)
    ::closesocket(s);
#else
    ::close(s);
#endif
}

void test_loopback_framing()
{
#if defined(_WIN32)
    WSADATA wsa;
    WSAStartup(MAKEWORD(2, 2), &wsa);
#endif
    test_socket_t listener = ::socket(AF_INET, SOCK_STREAM, 0);
    if (listener == kInvalidSocket)
    {
        std::printf("SKIP: loopback framing (no socket)\n");
        return;
    }
    sockaddr_in local = {};
    local.sin_family = AF_INET;
    local.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    local.sin_port = 0;
    if (::bind(listener, reinterpret_cast<sockaddr*>(&local), sizeof(local)) != 0 || ::listen(listener, 1) != 0)
    {
        std::printf("SKIP: loopback framing (bind/listen failed)\n");
        close_socket(listener);
        return;
    }
#if defined(_WIN32)
    int len = sizeof(local);
#else
    socklen_t len = sizeof(local);
#endif
    ::getsockname(listener, reinterpret_cast<sockaddr*>(&local), &len);
    const unsigned short port = ntohs(local.sin_port);

    RecordingListener events;
    char endpoint[32];
    std::snprintf(endpoint, sizeof(endpoint), "127.0.0.1:%u", static_cast<unsigned>(port));
    Reference<LobbyConnection> connection =
        make_reference<LobbyConnection>(make_reference<CommonAddr>(Addr(endpoint)), static_cast<LobbyConnectionListener*>(&events));
    AuthInfo auth;
    for (uint i = 0; i < 24; ++i) auth.m_sessionKey[i] = static_cast<uchar>(i + 1);
    check(connection->connect(&auth), "connect starts");
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::seconds(5);
    while (!events.connected && !events.failed && std::chrono::steady_clock::now() < deadline)
    {
        connection->pump();
        PlatformTiming::sleep(5);
    }
    check(events.connected && connection->get_status() == LobbyConnectionStatus::Connected, "the connection reaches Connected and tells the listener");
    test_socket_t peer = ::accept(listener, nullptr, nullptr);
    if (!events.connected || peer == kInvalidSocket)
    {
        close_socket(listener);
        if (peer != kInvalidSocket) close_socket(peer);
        return;
    }

    const auto receive_message = [&](uchar* type, Reference<ByteBuffer>* payload)
    {
        const auto end = std::chrono::steady_clock::now() + std::chrono::seconds(5);
        while (std::chrono::steady_clock::now() < end)
        {
            if (connection->get_message_to_dispatch(type, payload)) return true;
            PlatformTiming::sleep(5);
        }
        return false;
    };

    // Plain frame, preceded by a keep alive (four zero bytes) that must be ignored. Frame: [u32 length][0][type][payload].
    {
        Reference<ByteBuffer> body = make_typed_buffer([](ByteBuffer& b) { b.write_uint32(0xcafe); b.write_string("hello", 0x20); });
        std::vector<uchar> frame(4, 0); // keep alive
        const uint length = 1 + 1 + body->get_buffer_size();
        frame.insert(frame.end(), reinterpret_cast<const uchar*>(&length), reinterpret_cast<const uchar*>(&length) + 4);
        frame.push_back(0); // not encrypted
        frame.push_back(1); // message type
        frame.insert(frame.end(), body->get_buffer(), body->get_buffer() + body->get_buffer_size());
        check(socket_send_all(peer, frame.data(), frame.size()), "peer sends a plain frame");
        uchar type = 0;
        Reference<ByteBuffer> payload;
        check(receive_message(&type, &payload) && type == 1, "the plain frame arrives with its type");
        uint value = 0;
        char text[32] = {};
        check(payload && payload->read_uint32(&value) && value == 0xcafe && payload->read_string(text, sizeof(text)) && std::strcmp(text, "hello") == 0,
            "the plain payload is the typed body");
        // A frame split into single bytes is reassembled.
        std::vector<uchar> second;
        const uint length2 = 2 + 3;
        second.insert(second.end(), reinterpret_cast<const uchar*>(&length2), reinterpret_cast<const uchar*>(&length2) + 4);
        second.push_back(0);
        second.push_back(2);
        second.push_back(9);
        second.push_back(8);
        second.push_back(7);
        for (const uchar byte : second)
        {
            socket_send_all(peer, &byte, 1);
            connection->pump();
        }
        check(receive_message(&type, &payload) && type == 2 && payload->get_buffer_size() == 3 && payload->get_buffer()[0] == 9, "a byte wise frame is reassembled");
    }

    // The client sends a plain task frame.
    {
        const uchar message[3] = {0x26, 0x55, 0x66};
        check(connection->send(message, 3, false), "send (plain)");
        uchar received[8] = {};
        check(socket_recv_exact(peer, received, 8, 3000), "peer receives the plain frame");
        const uchar expected[8] = {4, 0, 0, 0, 0, 0x26, 0x55, 0x66};
        check(std::memcmp(received, expected, 8) == 0, "plain frame: u32 length (message + 1), flag 0, message");
    }

    // Encrypted reply: [u32 length][1][u32 seed][3DES(0xdeadbeef, type, payload...)].
    if (crypto_available())
    {
        uchar plain[16] = {};
        const uint check_word = 0xdeadbeefu;
        std::memcpy(plain, &check_word, 4);
        plain[4] = 5;       // type
        plain[5] = 0x11;    // payload
        plain[6] = 0x22;
        const uint seed = 77;
        uchar iv[24] = {};
        CryptoUtils::calculate_initial_vector(seed, iv);
        uchar cipher[16] = {};
        check(CryptoUtils::encrypt(auth.m_sessionKey, iv, plain, cipher, 16), "peer encrypts a reply");
        std::vector<uchar> frame;
        const uint length = 1 + 4 + 16;
        frame.insert(frame.end(), reinterpret_cast<const uchar*>(&length), reinterpret_cast<const uchar*>(&length) + 4);
        frame.push_back(1);
        frame.insert(frame.end(), reinterpret_cast<const uchar*>(&seed), reinterpret_cast<const uchar*>(&seed) + 4);
        frame.insert(frame.end(), cipher, cipher + 16);
        check(socket_send_all(peer, frame.data(), frame.size()), "peer sends the encrypted frame");
        uchar type = 0;
        Reference<ByteBuffer> payload;
        check(receive_message(&type, &payload) && type == 5, "the encrypted frame is decrypted and its check word verified");
        check(payload && payload->get_buffer_size() == 16 - 5 && payload->get_buffer()[0] == 0x11 && payload->get_buffer()[1] == 0x22, "the encrypted payload follows the type");

        // A wrong check word is rejected ("Decryption failed.").
        plain[0] ^= 0xff;
        CryptoUtils::encrypt(auth.m_sessionKey, iv, plain, cipher, 16);
        std::copy(cipher, cipher + 16, frame.begin() + 9);
        socket_send_all(peer, frame.data(), frame.size());
        bool rejected = true;
        const auto end = std::chrono::steady_clock::now() + std::chrono::milliseconds(500);
        while (std::chrono::steady_clock::now() < end)
        {
            if (connection->get_message_to_dispatch(&type, &payload)) rejected = false;
            PlatformTiming::sleep(5);
        }
        check(rejected, "a reply with a wrong check word is not dispatched");
    }
    else
    {
        std::printf("SKIP: encrypted loopback frame (libtomcrypt not vendored)\n");
    }

    // An oversized length closes the connection.
    {
        LobbyConnection& c = *connection;
        const uint huge = 0x7fffffffu;
        socket_send_all(peer, &huge, 4);
        const auto end = std::chrono::steady_clock::now() + std::chrono::seconds(2);
        uchar type = 0;
        Reference<ByteBuffer> payload;
        while (c.get_status() == LobbyConnectionStatus::Connected && std::chrono::steady_clock::now() < end)
        {
            c.get_message_to_dispatch(&type, &payload);
            PlatformTiming::sleep(5);
        }
        check(c.get_status() == LobbyConnectionStatus::Disconnected && events.disconnected, "a message larger than the receive buffer closes the connection");
    }
    close_socket(peer);
    close_socket(listener);
}

// ---- HTTP, dw ---------------------------------------------------------------------------------------------------------------------------------
void test_http_urls()
{
    HTTPWrapper http;
    char host[HTTPWrapperBase::kMaxServerHostSize + 1] = {};
    const char* path = nullptr;
    uint port = 0;
    check(http.parse_url("http://files.example.com:8080/a/b?x=1", host, &path, &port) && std::strcmp(host, "files.example.com") == 0 && port == 8080 &&
              std::strcmp(path, "/a/b?x=1") == 0,
        "parseURL with an explicit port");
    check(http.parse_url("https://example.com/x", host, &path, &port) && std::strcmp(host, "example.com") == 0 && port == 443, "https default port 443");
    check(http.parse_url("http://example.com/x", host, &path, &port) && port == 80, "http default port 80");
    check(!http.parse_url("ftp://example.com/x", host, &path, &port), "a non http URL is rejected");
    check(!http.parse_url("http://example.com", host, &path, &port), "a URL without a path is rejected");
    check(!http.parse_url("http://example.com:0/x", host, &path, &port), "port 0 is rejected");
    check(http.parse_url_port("http://h:81/x") == 81 && http.parse_url_port("http://h/x") == 0 && http.parse_url_port("h:70000") == 0, "parseURLPort");
    check(http.get_status() == TaskStatus::Empty && http.is_okay_to_start(), "a new wrapper is idle");
    check(http.get_transfer_progress() == 0 && http.get_transfer_speed() == 0.0f && http.get_last_http_error() == 0, "transfer counters start at zero");
}

Reference<CommonAddr> g_local_addr;
Reference<CommonAddr> local_provider(void*) { return g_local_addr; }

void test_dw_utils()
{
    char buffer[8];
    check(bd_strlcpy(buffer, "abcdefghij", sizeof(buffer)) == 10 && std::strcmp(buffer, "abcdefg") == 0, "bdStrlcpy truncates, terminates and returns the source length");
    check(bd_strlcpy(buffer, "ab", sizeof(buffer)) == 2 && std::strcmp(buffer, "ab") == 0, "bdStrlcpy short source");

    const InetAddr auth_ip("10.0.0.5");
    AuthService* first = dw_get_auth_service(auth_ip, 0x47dd);
    check(first != nullptr && first == dw_get_auth_service(InetAddr("10.0.0.6"), 1) && first->get_title_id() == 0x47dd, "dwGetAuthService is a singleton");
    dw_destroy_auth_service();

    LobbyService* lobby0 = dw_get_lobby(0);
    check(lobby0 != nullptr && lobby0 == dw_get_lobby(0) && dw_get_lobby(1) != lobby0 && dw_get_lobby(kMaxControllers) == nullptr, "dwGetLobby: one service per controller");
    check(dw_create_lobby(0) != nullptr, "dwCreateLobby replaces the controller's service");
    dw_destroy_lobbies();

    // RECOVERY FIX: the local common address Reference is owned by the caller; the report carries the real public IP.
    InAddr in_addr;
    check(!dw_get_local_public_in_addr(&in_addr), "no provider: no local address");
    g_local_addr = make_reference<CommonAddr>(Addr("203.0.113.9:3074"));
    dw_set_local_common_addr_provider(&local_provider, nullptr);
    Reference<CommonAddr> held = dw_get_local_common_addr();
    check(held && held->get_reference_count() >= 2, "dwGetLocalCommonAddr hands out an owned reference");
    check(dw_get_local_public_in_addr(&in_addr) && in_addr.m_caddr[0] == 203 && in_addr.m_caddr[3] == 9, "the console details carry the real public IP");
    ulong64 internal = 0;
    check(dw_get_local_public_address_u64(&internal) && internal != 0, "the u64 internal address field");
    dw_set_local_common_addr_provider(nullptr, nullptr);
    g_local_addr.reset();
}
} // namespace

int main()
{
    test_task_byte_buffer();
    test_error_codes_and_results();
    test_auth_ticket();
    test_auth_common();
    test_steam_request();
    test_steam_reply();
    test_anti_cheat_classes();
    test_remote_task_replies();
    test_remote_task_timeout();
    test_dispatcher_gate();
    test_anti_cheat_tasks();
    test_encrypted_frame();
    test_push_messages();
    test_loopback_framing();
    test_http_urls();
    test_dw_utils();
    if (failures == 0) std::printf("c4_lobby_tests: all checks passed\n");
    return failures == 0 ? 0 : 1;
}
