// bdTaskResult (chunk C4; recomp bdLobby/bdLobby_bdTaskResult.cpp: 009295d0 bdTaskResult, 009295e0 ~bdTaskResult). Header only.
//
// Base of every deserialisable result row of a remote task. Retail vtable: slot 0 destructor, slot 1 deserialize(Reference<ByteBuffer>),
// slot 2 sizeOf(). bdRemoteTask walks an array of results by sizeOf() bytes (the array element type is the concrete subclass, so
// size_of() must return sizeof(that subclass)).
#pragma once

#include "bd/core/byte_buffer.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class TaskResult
{
public:
    TaskResult() = default;
    virtual ~TaskResult() = default;
    // Reads this row from the reply buffer; false on a short or mistyped buffer.
    virtual bool deserialize(Reference<ByteBuffer> buffer) = 0;
    // sizeof(the concrete result type): the stride of a result array.
    virtual uint size_of() const = 0;
};
} // namespace online_demonware::bd
