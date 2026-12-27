// Standalone check of the encrypted application ticket decisions (src/encrypted_app_ticket.hpp); no Steamworks SDK needed.
//   Windows: cl /nologo /std:c++20 /EHsc /I src /I ..\..\..\..\FerriteEngine\include\FerriteRuntime\online tests\encrypted_app_ticket_tests.cpp && encrypted_app_ticket_tests.exe
//   POSIX:   c++ -std=c++20 -I src -I ../../../../FerriteEngine/include/FerriteRuntime/online tests/encrypted_app_ticket_tests.cpp -o /tmp/eat && /tmp/eat
#include "encrypted_app_ticket.hpp"

#include <cstdio>
#include <vector>

using namespace online_steam;

namespace
{
int failures = 0;
void check(bool condition, const char* label)
{
    if (condition) return;
    ++failures;
    std::printf("FAIL: %s\n", label);
}
FerriteOnlineAudience audience(uint32_t kind, const std::vector<uint8_t>& bytes)
{
    FerriteOnlineAudience a{};
    a.struct_size = sizeof(a);
    a.kind = kind;
    a.bytes = FerriteOnlineBlob{bytes.empty() ? nullptr : bytes.data(), static_cast<uint32_t>(bytes.size())};
    return a;
}
}

int main()
{
    const std::vector<uint8_t> data(88, 7);
    FerriteOnlineAudience ok = audience(FERRITE_ONLINE_AUDIENCE_APP_DATA, data);
    check(check_app_data_audience(&ok) == FERRITE_ONLINE_OK, "a well formed APP_DATA audience is accepted");
    check(check_app_data_audience(nullptr) == FERRITE_ONLINE_INVALID_ARGUMENT, "a null audience is refused");
    FerriteOnlineAudience small = ok;
    small.struct_size = 4;
    check(check_app_data_audience(&small) == FERRITE_ONLINE_INVALID_ARGUMENT, "a short struct is refused");
    FerriteOnlineAudience service = audience(FERRITE_ONLINE_AUDIENCE_SERVICE, data);
    check(check_app_data_audience(&service) == FERRITE_ONLINE_NOT_SUPPORTED, "another audience kind is not served here");
    const std::vector<uint8_t> big(kMaxAppDataBytes + 1, 1);
    FerriteOnlineAudience too_big = audience(FERRITE_ONLINE_AUDIENCE_APP_DATA, big);
    check(check_app_data_audience(&too_big) == FERRITE_ONLINE_INVALID_ARGUMENT, "more than the maximum data is refused");
    const std::vector<uint8_t> exact(kMaxAppDataBytes, 1);
    FerriteOnlineAudience at_limit = audience(FERRITE_ONLINE_AUDIENCE_APP_DATA, exact);
    check(check_app_data_audience(&at_limit) == FERRITE_ONLINE_OK, "exactly the maximum data is accepted");
    FerriteOnlineAudience null_data = ok;
    null_data.bytes.data = nullptr;
    check(check_app_data_audience(&null_data) == FERRITE_ONLINE_INVALID_ARGUMENT, "a size without a pointer is refused");

    EncryptedTicketOutcome o = map_encrypted_ticket_result(false, kEResultOk);
    check(o.code == FERRITE_ONLINE_OK, "k_EResultOK is OK");
    o = map_encrypted_ticket_result(false, kEResultLimitExceeded);
    check(o.code == FERRITE_ONLINE_BUSY && o.retry_after_ms >= 10000 && o.retryable, "k_EResultLimitExceeded is BUSY with a retry-after");
    check(map_encrypted_ticket_result(false, kEResultDuplicateRequest).code == FERRITE_ONLINE_BUSY, "a duplicate request is BUSY");
    check(map_encrypted_ticket_result(false, kEResultNoConnection).code == FERRITE_ONLINE_NETWORK_ERROR, "no connection is a network error");
    check(map_encrypted_ticket_result(false, kEResultTimeout).code == FERRITE_ONLINE_TIMEOUT, "a timeout is a timeout");
    o = map_encrypted_ticket_result(false, 2); // k_EResultFail
    check(o.code == FERRITE_ONLINE_PLATFORM_ERROR && o.message != nullptr && o.message[0] != '\0', "any other failure is a PLATFORM_ERROR with a message");
    o = map_encrypted_ticket_result(true, 0);
    check(o.code == FERRITE_ONLINE_NETWORK_ERROR && o.retryable, "an unreadable call result is a retryable network error");

    std::printf(failures == 0 ? "encrypted_app_ticket_tests: all passed\n" : "encrypted_app_ticket_tests: %d failed\n", failures);
    return failures == 0 ? 0 : 1;
}
