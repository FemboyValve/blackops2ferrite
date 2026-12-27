// QoS payload (chunk C3b): the 16 data bytes a host puts into its QoS reply (QoSReplyPacket data) and a joining client reads back.
// Recomp: Engine/src/Online/live_sessions.cpp 007d8d70 GetQoSPayload (retail 00850F30), read-side bit order of MSG_ReadBit(s):
// bits are consumed LSB first from byte 0, multi-bit values are assembled LSB first. Only the first 12 bytes carry bits (the message
// is 12 bytes long); the data must be exactly 16 bytes.
//   protocol 16 bits (kProtocol = 0x82B), isMP 1, isMigrating 1, numAvailableSlots 6, maxLocalPlayersAllowed 3, allowGuests 1,
//   isMatchEnding 1, isLoading 1, isDedicated 1, xuid 64 (low 32 bits first, then the high 32 bits) = 95 bits.
// A protocol mismatch is reported after isMP/isMigrating were read and fails the call.
// RECOVERY FIX (kept): every field is read from the one message (Ghidra's decompile read isMigrating, isMatchEnding, isLoading and
// isDedicated from an uninitialised message). Covered by tests/c3b_nat_qos_tests.cpp.
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
struct QoSPayload
{
    static constexpr uint kDataSize = 16;
    static constexpr int kProtocol = 0x82B;

    int protocol = 0;
    int isMP = 0;
    int isMigrating = 0;
    int numAvailableSlots = 0;
    int maxLocalPlayersAllowed = 0;
    int allowGuests = 0;
    int isMatchEnding = 0;
    int isLoading = 0;
    int isDedicated = 0;
    ulong64 xuid = 0;
};

// Decodes `data`; false for null data, a size other than 16 or a protocol other than kProtocol (the fields read so far stay set).
bool get_qos_payload(const uchar* data, int data_size, QoSPayload* payload);

// Host side: writes the 16 bytes (the unused tail is zero). Values are masked to their bit widths.
void put_qos_payload(const QoSPayload& payload, uchar* data16);
} // namespace online_demonware::bd
