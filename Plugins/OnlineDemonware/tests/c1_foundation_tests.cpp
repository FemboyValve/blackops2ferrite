// Standalone checks of the C1 foundation (src/bd/core, src/bd/platform); no engine, no network (only a numeric DNS lookup).
// Build and run with tests/run_tests.ps1 (Windows) or tests/run_tests.sh (POSIX). Exit code 0 = all checks passed.
// Crypto checks need the vendored libtomcrypt and are reported as SKIP without it. Each RECOVERY FIX of the recomp has a test here.
#include "bd/core/addr.hpp"
#include "bd/core/base64.hpp"
#include "bd/core/bit_buffer.hpp"
#include "bd/core/bit_operations.hpp"
#include "bd/core/byte_buffer.hpp"
#include "bd/core/byte_packer.hpp"
#include "bd/core/common_addr.hpp"
#include "bd/core/common_addr_info.hpp"
#include "bd/core/core.hpp"
#include "bd/core/crypto_backend.hpp"
#include "bd/core/crypto_utils.hpp"
#include "bd/core/endpoint.hpp"
#include "bd/core/exe_keys.hpp"
#include "bd/core/get_host_by_name.hpp"
#include "bd/core/malloc_memory.hpp"
#include "bd/core/memory.hpp"
#include "bd/core/random.hpp"
#include "bd/core/security_info.hpp"
#include "bd/core/sequence_number_store.hpp"
#include "bd/core/string.hpp"
#include "bd/platform/platform_string.hpp"
#include "bd/platform/platform_timing_win32.hpp"
#include "test_only_exe_keys.hpp"

#include <chrono>
#include <cstdio>
#include <cstring>
#include <exception>
#include <thread>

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

void test_bit_operations()
{
    check(BitOperations::high_bit_number(1) == 0 && BitOperations::high_bit_number(31) == 4 && BitOperations::high_bit_number(0x80000000u) == 31,
        "high_bit_number");
    check(BitOperations::next_power_of_2(5) == 8 && BitOperations::next_power_of_2(8) == 8 && BitOperations::next_power_of_2(0x1001) == 0x2000,
        "next_power_of_2");
}

void test_byte_packer()
{
    uchar buffer[8] = {};
    uint offset = 0;
    check(BytePacker::append_encoded_uint16(buffer, 8, 0, &offset, 0x7f) && offset == 1 && buffer[0] == 0x7f, "encoded uint16 small = 1 byte");
    check(BytePacker::append_encoded_uint16(buffer, 8, 0, &offset, 0x1234) && offset == 2, "encoded uint16 large = 2 bytes");
    ushort value = 0;
    uint read_offset = 0;
    check(BytePacker::remove_encoded_uint16(buffer, 8, 0, &read_offset, &value) && value == 0x1234 && read_offset == 2, "encoded uint16 round trip");
    check(!BytePacker::append_buffer(buffer, 2, 1, &offset, "abc", 3), "append_buffer refuses overflow");
    check(BytePacker::append_buffer(nullptr, 0, 0, &offset, "abc", 3) && offset == 3, "append_buffer counting pass");
}

void test_byte_buffer()
{
    ByteBuffer count(0, true);
    count.write_uint32(7);
    count.write_string("hi", 8);
    check(count.get_buffer_size() == 5 + 1 + 3, "counting pass sizes (tag+4, tag+3)");
    ByteBuffer buffer(count.get_buffer_size(), true);
    buffer.allocate_buffer();
    check(buffer.write_uint32(7) && buffer.write_string("hi", 8), "typed writes");
    buffer.set_data_size(buffer.get_buffer_size());
    uint u = 0;
    char text[8] = {};
    check(buffer.read_uint32(&u) && u == 7 && buffer.read_string(text, 8) && std::strcmp(text, "hi") == 0, "typed read round trip");
    ByteBuffer wrong(8, true);
    wrong.allocate_buffer();
    wrong.write_uint32(1);
    wrong.set_data_size(5);
    int i = 0;
    check(!wrong.read_int32(&i), "type mismatch is refused");
    ByteBuffer nan(8, false);
    nan.allocate_buffer();
    check(!nan.write_uint32(0xffffffffu), "NaN sentinel needs a type checked buffer");
    ByteBuffer array(64, false);
    array.allocate_buffer();
    check(array.write_array_start(3, 2, 4) && array.write_uint32(1) , "array start");
    array.write_array_end();
    array.set_data_size(array.get_data_size());
    uint elements = 0;
    check(array.read_array_start(3, &elements) && elements == 2, "array start round trip");
}

void test_bit_buffer()
{
    BitBuffer buffer(256, true);
    buffer.write_uint32(0xdeadbeefu);
    buffer.write_ranged_uint32(5, 0, 10, true);
    uint u = 0;
    uint r = 0;
    check(buffer.read_uint32(&u) && u == 0xdeadbeefu, "bit buffer uint32");
    check(buffer.read_ranged_uint32(&r, 0, 10, true) && r == 5, "bit buffer ranged");
    BitBuffer clone(buffer.get_data(), buffer.get_max_write_position(), true);
    check(clone.get_type_check(), "type check bit survives the copy");
    char name[40];
    BitBuffer::type_to_string(BitBufferDataType::UnsignedInteger32, name, sizeof(name));
    check(std::strcmp(name, "UInt32") == 0, "type_to_string");
}

void test_sequence_numbers()
{
    // RECOVERY FIX: operator+ / operator- are this +/- other.
    check((SequenceNumber(10) + SequenceNumber(3)).get_value() == 13 && (SequenceNumber(10) - SequenceNumber(3)).get_value() == 7, "sequence +/-");
    SequenceNumber last(0x1fe);
    check(SequenceNumber(last, 0x001, 9).get_value() == 0x201, "sequence wraps forward (9 bits)");
    check(SequenceNumber(SequenceNumber(-1), 5, 9).get_value() == 5, "unset last takes the received value");
    // RECOVERY FIX (store): delta direction.
    SequenceNumberStore store(SequenceNumber(10));
    check(store.check(SequenceNumber(11)) == SequenceStatus::ValidLarger, "store: next");
    check(store.check(SequenceNumber(11)) == SequenceStatus::InvalidDuplicate, "store: duplicate");
    check(store.check(SequenceNumber(10)) == SequenceStatus::ValidSmaller, "store: older inside the window");
    check(store.check(SequenceNumber(100)) == SequenceStatus::ValidMuchLarger, "store: much larger");
    check(store.check(SequenceNumber(1)) == SequenceStatus::InvalidSmaller, "store: far older");
}

void test_addresses()
{
    Addr addr("1.2.3.4:5678");
    char text[32];
    addr.to_string(text, sizeof(text));
    check(std::strcmp(text, "1.2.3.4:5678") == 0, "Addr parse/format");
    uchar wire[6];
    uint offset = 0;
    check(addr.serialize(wire, 6, 0, &offset) && offset == 6 && wire[0] == 1 && wire[3] == 4, "Addr serialize 6 bytes");
    Addr back;
    check(back.deserialize(wire, 6, 0, &offset) && back == addr, "Addr round trip");

    Addr a("10.0.0.1:3074");
    Addr b("10.0.0.2:3074");
    Reference<CommonAddr> ca = make_reference<CommonAddr>(a);
    Reference<CommonAddr> cb = make_reference<CommonAddr>(b);
    uchar blob[CommonAddr::kSerializedSize];
    ca->serialize(blob);
    CommonAddr read;
    check(read.deserialize(Reference<CommonAddr>(), blob) && read == *ca && read.get_public_addr() == a, "CommonAddr round trip (37 bytes)");
    if (crypto_available())
    {
        // RECOVERY FIX (calculateHash): two addresses on one IP with different ports must hash differently.
        Reference<CommonAddr> c1 = make_reference<CommonAddr>(Addr("10.0.0.1:1000"));
        Reference<CommonAddr> c2 = make_reference<CommonAddr>(Addr("10.0.0.1:2000"));
        check(c1->get_hash() != c2->get_hash(), "CommonAddr hash includes the port");
        SecurityID id;
        Endpoint e1(ca, id);
        // RECOVERY FIX (Endpoint::get_hash): hash = ca hash + base-31 over the 8 id bytes.
        uint expected = 0;
        for (const uchar byte : id.ab) expected = expected * 0x1f + byte;
        check(e1.get_hash() == expected + ca->get_hash(), "Endpoint hash arithmetic");
        check(Endpoint().get_hash() == 0, "Endpoint without address hashes to 0");
        check(!(Endpoint(ca, id) == Endpoint(cb, id)), "Endpoint equality by address hash");
    }
    else std::printf("SKIP: CommonAddr/Endpoint hash checks (libtomcrypt not vendored)\n");
    char info[256];
    check(CommonAddrInfo::get_brief_info(*ca, info, sizeof(info)) > 0 && std::strstr(info, "Public Addr: 10.0.0.1:3074") != nullptr, "brief info");
}

void test_misc()
{
    // RECOVERY FIX (retail 009480e0): wrap-around of the low resolution clock.
    check(PlatformTiming::get_lo_res_elapsed_time(1000, 6000) == 5, "lo-res elapsed seconds");
    check(PlatformTiming::get_lo_res_elapsed_time(0xfffffc00u, 2000) == (((static_cast<ulong64>(1) << 32) | 1999u) - 0xfffffc00u) / 1000, "lo-res elapsed wrap quirk kept");
    char out[32];
    Base64::encode(reinterpret_cast<const uchar*>("Man"), out, 3);
    check(std::strcmp(out, "TWFu") == 0, "base64 3 bytes");
    Base64::encode(reinterpret_cast<const uchar*>("Ma"), out, 2);
    check(std::strcmp(out, "TWE=") == 0, "base64 padding");
    Random random(1);
    check(random.next_uint() == 16807u, "Park-Miller first value");
    Random zero(0);
    check(zero.next_uint() != 0, "seed 0 is replaced");
    check(delim_substr("core/bytebuffer", "core", "\\/") && !delim_substr("net/x", "core", "\\/"), "log channel matching");
    SecurityID id;
    char hex[32];
    check(SecurityInfo::to_string(id, hex, sizeof(hex)) == 17 && std::strcmp(hex, "01010101 01010101") == 0, "security id text");
    String s1("hello");
    String s2 = s1;
    check(s1.c_str() == s2.c_str() && s2.length() == 5 && String().length() == 0, "string sharing");
    void* p = Memory::allocate(100);
    check(p != nullptr && MallocMemory::allocation_count() >= 1, "malloc chain allocates");
    Memory::deallocate(p);
}

void test_dns_numeric()
{
    GetHostByName lookup;
    GetHostByNameConfig config;
    check(lookup.start("127.0.0.1", config), "lookup starts");
    for (int i = 0; i < 100 && lookup.get_status() == LookupStatus::Pending; ++i) std::this_thread::sleep_for(std::chrono::milliseconds(20));
    check(lookup.get_status() == LookupStatus::Succeeded && lookup.get_num_addresses() == 1, "numeric lookup succeeds");
    lookup.quit();
    check(lookup.get_status() == LookupStatus::Uninitialized, "quit resets the status");
}

void test_crypto()
{
    if (!crypto_available())
    {
        std::printf("SKIP: crypto checks (libtomcrypt not vendored)\n");
        return;
    }
    uchar iv[24];
    CryptoUtils::calculate_initial_vector(0x01020304u, iv);
    uchar key[24] = {1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24};
    uchar plain[16] = {};
    uchar cipher[16];
    uchar again[16];
    std::memcpy(plain, "0123456789abcdef", 16);
    check(CryptoUtils::encrypt(key, iv, plain, cipher, 16) && CryptoUtils::decrypt(key, iv, cipher, again, 16) && std::memcmp(plain, again, 16) == 0,
        "3DES-CBC round trip");
}

void test_exe_keys_structure()
{
    // The installed game is optional: only the structural parts run when it is present.
    ExeKeys keys;
    std::string error;
    if (!keys.load("", GameProduct::Multiplayer, &error))
    {
        std::printf("SKIP: exe_keys (%s)\n", error.c_str());
        return;
    }
    std::printf("INFO: exe_keys opened %s\n", keys.image().path().string().c_str());
    const PeSection* rdata = keys.image().find_section(".rdata");
    check(rdata != nullptr && rdata->readable_on_disk, ".rdata is readable");
    const PeSection* text = keys.image().find_section(".text");
    check(text != nullptr && text->executable, "the executable has an executable .text section");
    if (text != nullptr)
    {
        // The SteamStub wrapped retail exe has an encrypted .text (entropy ~8.0 bits/byte); an unwrapped exe would show a lower value.
        // The reader must agree with its own measurement either way; the values are printed so the situation is visible.
        std::printf("INFO: .text entropy %.3f bits/byte -> %s on disk\n", text->entropy,
            text->readable_on_disk ? "plain (readable)" : "encrypted (not readable)");
        check(text->readable_on_disk == (text->entropy < 7.5), "ExeImage flags .text as encrypted exactly when its entropy is >= 7.5");
    }
    // Auth constants of the installed game (addresses in exe_keys.cpp, structurally validated) against the TEST ONLY table.
    std::vector<uchar> bytes;
    check(keys.get(KeyId::LicenseKey, &bytes, &error) && bytes.size() == 24 && std::memcmp(bytes.data(), test_only::kLicenseKey, 24) == 0,
        "BD_MAGIC_LICENSE_KEY of the installed MP client matches the test table");
    uint magic = 0;
    check(keys.get_uint32(KeyId::MagicNumber, &magic, &error) && magic == test_only::kMagicNumber, "BD_MAGIC_NUMBER of the installed MP client");
    ExeKeys zombies;
    if (zombies.load("", GameProduct::Zombies, &error))
    {
        check(zombies.get(KeyId::LicenseKey, &bytes, &error) && std::memcmp(bytes.data(), test_only::kLicenseKey, 24) == 0,
            "BD_MAGIC_LICENSE_KEY of the installed ZM client matches the test table");
        magic = 0;
        check(zombies.get_uint32(KeyId::MagicNumber, &magic, &error) && magic == test_only::kMagicNumber, "BD_MAGIC_NUMBER of the installed ZM client");
    }
    else std::printf("SKIP: t6zm.exe (%s)\n", error.c_str());
}

void test_exe_key_validators()
{
    // Runs without the game: the structural validators accept the placeholder layout and reject anything else.
    const KeyLocation* key = find_key_location(KeyId::LicenseKey);
    const KeyLocation* magic = find_key_location(KeyId::MagicNumber);
    check(key != nullptr && key->validate != nullptr && key->validate(test_only::kLicenseKey, 24), "license key validator accepts the placeholder layout");
    uchar broken[24];
    std::memcpy(broken, test_only::kLicenseKey, 24);
    broken[20] = 1;
    check(!key->validate(broken, 24), "license key validator rejects non-zero tail");
    std::memcpy(broken, test_only::kLicenseKey, 24);
    broken[5] ^= 0xff;
    check(!key->validate(broken, 24), "license key validator rejects a different repeated dword");
    const uchar zero[4] = {};
    const uchar value[4] = {0xDE, 0xAD, 0xBD, 0xEF};
    check(magic != nullptr && !magic->validate(zero, 4) && magic->validate(value, 4), "magic number validator: non-zero only");
    check(find_key_location(KeyId::LicenseId) != nullptr && find_key_location(KeyId::LicenseId)->va_multiplayer == 0x00BFB308u, "license id row present");
}

void run_case(const char* name, void (*test)())
{
    std::printf("-- %s\n", name);
    std::fflush(stdout);
    test();
    std::fflush(stdout);
}
} // namespace

int main()
{
    std::setvbuf(stdout, nullptr, _IONBF, 0); // unbuffered: a crash must not lose the trace
    try
    {
        // Install the allocator FIRST: blocks allocated through the C-heap fallback before Core::init must never be freed by the
        // malloc-chain allocator (it reads a header in front of the block). A String/ByteBuffer that outlives Core::init crashed here.
        Core::init(true);
        run_case("bit_operations", test_bit_operations);
        run_case("byte_packer", test_byte_packer);
        run_case("byte_buffer", test_byte_buffer);
        run_case("bit_buffer", test_bit_buffer);
        run_case("sequence_numbers", test_sequence_numbers);
        run_case("addresses", test_addresses);
        run_case("misc", test_misc);
        run_case("dns_numeric", test_dns_numeric);
        run_case("crypto", test_crypto);
        run_case("exe_key_validators", test_exe_key_validators);
        run_case("exe_keys_structure", test_exe_keys_structure);
    }
    catch (const std::exception& e)
    {
        std::printf("FAIL: exception: %s\n", e.what());
        return 2;
    }
    catch (...)
    {
        std::printf("FAIL: unknown exception\n");
        return 2;
    }
    if (failures == 0) std::printf("all C1 foundation checks passed\n");
    return failures == 0 ? 0 : 1;
}
