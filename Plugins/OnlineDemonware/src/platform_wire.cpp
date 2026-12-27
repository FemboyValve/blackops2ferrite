// The retail packet framing of the Demonware path (see platform_wire.hpp for the recomp references).
#include "platform_wire.hpp"

#include <cctype>
#include <cstring>
#include <utility>

namespace online_demonware::wire
{
uint16_t sys_checksum(const uint8_t* data, uint32_t length)
{
    // Retail sums words in four byte steps into two accumulators; the total is the same as one running sum.
    uint64_t sum = 0;
    uint32_t i = 0;
    for (; i + 1 < length; i += 2) sum += static_cast<uint32_t>((static_cast<uint32_t>(data[i]) << 8) | data[i + 1]);
    if (i < length) sum += data[i];
    while ((sum >> 16) != 0) sum = (sum & 0xffffu) + (sum >> 16);
    return static_cast<uint16_t>(~static_cast<uint16_t>(sum));
}

bool frame_packet(uint8_t source_netsrc, uint8_t target_netsrc, const uint8_t* payload, uint32_t length, uint32_t max_framed, std::vector<uint8_t>* out)
{
    if (out == nullptr || (payload == nullptr && length != 0)) return false;
    if (source_netsrc > kNsMaxLocal || target_netsrc > kNsMaxLocal) return false;
    if (static_cast<uint64_t>(length) + kFrameOverhead > max_framed) return false;
    std::vector<uint8_t> packet(static_cast<size_t>(length) + kFrameOverhead);
    packet[0] = static_cast<uint8_t>(kServerId & 0xffu); // MSG_WriteShort: little endian
    packet[1] = static_cast<uint8_t>(kServerId >> 8);
    packet[2] = static_cast<uint8_t>((target_netsrc << 4) | (source_netsrc & 0xfu));
    if (length != 0) std::memcpy(packet.data() + kHeaderSize, payload, length);
    const uint16_t checksum = sys_checksum(packet.data() + kHeaderSize, length);
    // Low byte first. Proven live 2026-12-03: a retail dedicated host's reply 'disconnect' ended in ea e6 for Sys_Checksum 0xe6ea, so on PC
    // _BigShort leaves the value as is and the short is stored little endian. (A high-byte-first checksum is only accepted when it is
    // symmetric, e.g. 0xffff for an all-zero payload, which is why a zero probe was answered and every joinParty was dropped silently.)
    packet[kHeaderSize + length] = static_cast<uint8_t>(checksum & 0xffu);
    packet[kHeaderSize + length + 1] = static_cast<uint8_t>(checksum >> 8);
    *out = std::move(packet);
    return true;
}

bool unframe_packet(const uint8_t* data, uint32_t length, Unframed* out)
{
    if (data == nullptr || out == nullptr || length < kHeaderSize + kChecksumSize) return false;
    const uint8_t nibbles = data[2];
    const uint8_t source = nibbles & 0xfu;
    const uint8_t target = static_cast<uint8_t>(nibbles >> 4);
    if (target > kNsMaxLocal || source > kNsMaxLocal) return false; // "-1 < target < 5" and NS_MAXCLIENTS >= source
    const uint32_t body = length - kHeaderSize;
    const uint32_t payload_length = body - kChecksumSize;
    if (payload_length == 0) return false;
    const uint16_t expected = sys_checksum(data + kHeaderSize, payload_length);
    const uint16_t stored = static_cast<uint16_t>(data[kHeaderSize + payload_length] | (static_cast<uint32_t>(data[kHeaderSize + payload_length + 1]) << 8)); // little endian, see frame_packet
    if (stored != expected) return false;
    out->source_netsrc = source;
    out->target_netsrc = target;
    out->payload_offset = kHeaderSize;
    out->payload_length = payload_length;
    return true;
}

Purpose classify_purpose(const uint8_t* payload, uint32_t length)
{
    if (payload != nullptr && length > 4 && payload[0] == 0xff && payload[1] == 0xff && payload[2] == 0xff && payload[3] == 0xff)
        if (payload[4] >= '0' && payload[4] <= '2') return Purpose::Party;
    return Purpose::Game;
}

const char* purpose_name(Purpose purpose) { return purpose == Purpose::Party ? kPurposeParty : kPurposeGame; }

bool purpose_from_name(const char* name, Purpose* out)
{
    if (name == nullptr || out == nullptr) return false;
    if (std::strcmp(name, kPurposeParty) == 0) { *out = Purpose::Party; return true; }
    if (std::strcmp(name, kPurposeGame) == 0) { *out = Purpose::Game; return true; }
    return false;
}
} // namespace online_demonware::wire

namespace online_demonware::wire
{
std::string redact_ipv4(const char* line)
{
    std::string text(line != nullptr ? line : "");
    size_t i = 0;
    while (i < text.size())
    {
        const bool boundary = i == 0 || !(std::isalnum(static_cast<unsigned char>(text[i - 1])) || text[i - 1] == '.');
        size_t j = i;
        int groups = 0;
        while (boundary && j < text.size() && std::isdigit(static_cast<unsigned char>(text[j])))
        {
            while (j < text.size() && std::isdigit(static_cast<unsigned char>(text[j]))) ++j;
            ++groups;
            if (groups < 4 && j + 1 < text.size() && text[j] == '.' && std::isdigit(static_cast<unsigned char>(text[j + 1]))) ++j;
            else break;
        }
        if (groups == 4) { text.replace(i, j - i, "x.x.x.x"); i += 7; }
        else i = j > i ? j : i + 1;
    }
    return text;
}

std::string to_hex_lower(const uint8_t* data, uint32_t length)
{
    static const char digits[] = "0123456789abcdef";
    std::string text;
    if (data == nullptr) return text;
    text.reserve(static_cast<size_t>(length) * 2);
    for (uint32_t i = 0; i < length; ++i)
    {
        text.push_back(digits[data[i] >> 4]);
        text.push_back(digits[data[i] & 0xf]);
    }
    return text;
}
} // namespace online_demonware::wire
