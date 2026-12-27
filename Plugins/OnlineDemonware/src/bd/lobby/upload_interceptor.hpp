// bdUploadInterceptor (chunk C4; recomp bdLobby/bdLobby_bdUploadInterceptor.cpp: 0093c160 ctor, 0093c170 dtor). Header only.
// Callback object that supplies the bytes of an HTTP upload (retail vtable slot 1: (buffer, size, bytesTransferredSoFar)).
#pragma once

#include "bd/core/types.hpp"

namespace online_demonware::bd
{
class UploadInterceptor
{
public:
    virtual ~UploadInterceptor() = default;
    // Fills `buffer` with up to `size` bytes; returns how many (0 ends the upload).
    virtual uint load_data(void* buffer, uint size, uint bytes_transferred) = 0;
};
} // namespace online_demonware::bd
