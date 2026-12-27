#include "bd/socket/qos_payload.hpp"

#include "bd/platform/platform_log.hpp"

#include <cstring>

namespace online_demonware::bd
{
namespace
{
// The LSB-first bit cursor of the retail message reader (msg_t.bit / readcount).
class BitCursor
{
public:
    BitCursor(const uchar* data, uint size_bytes) : m_data(data), m_sizeBits(size_bytes * 8u), m_position(0) {}

    int read_bit() { return static_cast<int>(read_bits(1)); }
    // Returns the value, or 0xffffffff when the message is exhausted (retail returns -1).
    uint read_bits(uint count)
    {
        uint result = 0;
        for (uint i = 0; i < count; ++i)
        {
            if (m_position >= m_sizeBits) return 0xffffffffu;
            const uint bit = (m_data[m_position >> 3] >> (m_position & 7u)) & 1u;
            result |= bit << (i & 31u);
            ++m_position;
        }
        return result;
    }

private:
    const uchar* m_data;
    uint m_sizeBits;
    uint m_position;
};

class BitWriter
{
public:
    explicit BitWriter(uchar* data) : m_data(data), m_position(0) {}
    void write_bits(ulong64 value, uint count)
    {
        for (uint i = 0; i < count; ++i)
        {
            if (((value >> i) & 1u) != 0) m_data[m_position >> 3] = static_cast<uchar>(m_data[m_position >> 3] | (1u << (m_position & 7u)));
            ++m_position;
        }
    }

private:
    uchar* m_data;
    uint m_position;
};
} // namespace

bool get_qos_payload(const uchar* data, int data_size, QoSPayload* payload)
{
    *payload = QoSPayload();
    if (data == nullptr)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/qos", "Received bad QoS response! Data: NULL");
        return false;
    }
    if (data_size != static_cast<int>(QoSPayload::kDataSize))
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/qos", "Received bad QoS response! Data size invalid: %d", data_size);
        return false;
    }
    BitCursor message(data, 12); // retail msg_t: maxsize = cursize = 0xc
    payload->protocol = static_cast<int>(message.read_bits(16));
    payload->isMP = message.read_bit();
    payload->isMigrating = message.read_bit(); // RECOVERY FIX: same message
    if (payload->protocol != QoSPayload::kProtocol)
    {
        BD_LOG(LogType::Warning, "warn/", "bdSocket/qos", "QoS protocol version mismatch!");
        return false;
    }
    payload->numAvailableSlots = static_cast<int>(message.read_bits(6));
    payload->maxLocalPlayersAllowed = static_cast<int>(message.read_bits(3));
    payload->allowGuests = message.read_bit();
    payload->isMatchEnding = message.read_bit(); // RECOVERY FIX: same message
    payload->isLoading = message.read_bit();     // RECOVERY FIX: same message
    payload->isDedicated = message.read_bit();   // RECOVERY FIX: same message
    const uint low = message.read_bits(32);
    const uint high = message.read_bits(32);
    payload->xuid = static_cast<ulong64>(low) | (static_cast<ulong64>(high) << 32); // retail 006CDC00(msg, 64)
    return true;
}

void put_qos_payload(const QoSPayload& payload, uchar* data16)
{
    std::memset(data16, 0, QoSPayload::kDataSize);
    BitWriter writer(data16);
    writer.write_bits(static_cast<ulong64>(payload.protocol), 16);
    writer.write_bits(static_cast<ulong64>(payload.isMP), 1);
    writer.write_bits(static_cast<ulong64>(payload.isMigrating), 1);
    writer.write_bits(static_cast<ulong64>(payload.numAvailableSlots), 6);
    writer.write_bits(static_cast<ulong64>(payload.maxLocalPlayersAllowed), 3);
    writer.write_bits(static_cast<ulong64>(payload.allowGuests), 1);
    writer.write_bits(static_cast<ulong64>(payload.isMatchEnding), 1);
    writer.write_bits(static_cast<ulong64>(payload.isLoading), 1);
    writer.write_bits(static_cast<ulong64>(payload.isDedicated), 1);
    writer.write_bits(payload.xuid & 0xffffffffull, 32);
    writer.write_bits(payload.xuid >> 32, 32);
}
} // namespace online_demonware::bd
