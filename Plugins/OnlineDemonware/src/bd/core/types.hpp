// Shared basic types and enums of the Demonware stack (chunk C1, foundation). Every other chunk includes this header.
//
// Naming rule of the whole port (Docs/DemonwarePort.md): class bdFoo -> online_demonware::bd::Foo, method fooBar -> foo_bar,
// member m_fooBar stays m_fooBar. Enumerators lose their BD_ prefix and become scoped (BD_NAT_OPEN -> NATType::Open).
// Provenance: Docs/DemonwareProvenance.md (types are the enums of the recomp's ghidra_types.h; values are protocol facts).
#pragma once

#include <cstddef>
#include <cstdint>

namespace online_demonware::bd
{
using uchar = std::uint8_t;
using ushort = std::uint16_t;
using uint = std::uint32_t;
using ulong64 = std::uint64_t;
using longlong = std::int64_t;

// bdNATType (bdCommonAddr::m_natType, serialized as one byte).
enum class NATType : int
{
    Unknown = 0,
    Open = 1,
    Moderate = 2,
    Strict = 3,
};

// bdLogMessageType.
enum class LogType : int
{
    Info = 0,
    Warning = 1,
    Error = 2,
};

// bdSocketStatusCode. The signed values are the wire of the platform socket layer (negative = error).
enum class SocketStatus : int
{
    ConnectionClosed = 0,
    Success = 1,
    HostUnreachable = -13,
    ConnectionRefused = -12,
    NotConnected = -11,
    InvalidHandle = -10,
    NotBound = -9,
    BlockingCallCanceled = -8,
    AddressInvalid = -7,
    MsgSize = -6,
    ConnectionReset = -5,
    AddressInUse = -4,
    SubsystemError = -3,
    WouldBlock = -2,
    Error = -1,
};

// bdSequenuceStatus (sic): the result of bdSequenceNumberStore::check (unsigned in the recomp: -1 and -2 wrap).
enum class SequenceStatus : std::uint32_t
{
    InvalidDuplicate = 0,
    ValidLarger = 1,
    ValidMuchLarger = 2,
    InvalidSmaller = 0xFFFFFFFEu,
    ValidSmaller = 0xFFFFFFFFu,
};

// bdStatus of bdGetHostByName (BD_LOOKUP_*).
enum class LookupStatus : int
{
    Uninitialized = 0,
    Pending = 1,
    Succeeded = 2,
    Failed = 3,
    Cancelled = 4,
    TimedOut = 5,
    Error = 6,
};

// bdBitBufferDataType: the tag written before every typed value of a type-checked buffer.
enum class BitBufferDataType : std::int8_t
{
    NoType = 0,
    Bool = 1,
    SignedChar8 = 2,
    UnsignedChar8 = 3,
    WChar16 = 4,
    SignedInteger16 = 5,
    UnsignedInteger16 = 6,
    SignedInteger32 = 7,
    UnsignedInteger32 = 8,
    SignedInteger64 = 9,
    UnsignedInteger64 = 10,
    RangedSignedInteger32 = 11,
    RangedUnsignedInteger32 = 12,
    Float32 = 13,
    Float64 = 14,
    RangedFloat32 = 15,
    SignedChar8String = 16,
    UnsignedChar8String = 17,
    MultiByteString = 18,
    Blob = 19,
    NaN = 20,
    FullType = 21,
    MaxType = 32,
};
} // namespace online_demonware::bd
