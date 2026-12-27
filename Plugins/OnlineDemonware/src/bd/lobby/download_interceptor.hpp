// bdDownloadInterceptor (chunk C4; recomp bdLobby/bdLobby_bdDownloadInterceptor.cpp: 0093c110 ctor, 0093c120 dtor). Header only.
// Callback object that receives the bytes of an HTTP download instead of a flat buffer (retail vtable slot 1).
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class DownloadInterceptor
{
public:
    virtual ~DownloadInterceptor() = default;
    // Returns the number of bytes consumed; anything but `size` aborts the transfer.
    virtual uint receive_data(const void* data, uint size) = 0;
};
} // namespace online_demonware::bd
