// bdSecurityInfo (recomp bdCore/bdCore_bdSecurityInfo.cpp: 00926340 bufferToString, 009263b0 toString(bdSecurityID), 009263d0 toString(bdSecurityKey)).
#include "bd/core/security_info.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
uint SecurityInfo::buffer_to_string(const uchar* buffer, uint length, char* out, uint out_size)
{
    char* cursor = out;
    for (uint i = 0; i < length; ++i)
    {
        if ((i & 3) == 0 && i != 0)
        {
            const uint room = static_cast<uint>(out + out_size - cursor);
            cursor += bd_snprintf(cursor, room, " ");
        }
        const uint room = static_cast<uint>(out + out_size - cursor);
        if (bd_snprintf(cursor, room, "%02x", static_cast<unsigned>(buffer[i])) != 2) return 0;
        cursor += 2;
    }
    return static_cast<uint>(cursor - out);
}

uint SecurityInfo::to_string(const SecurityID& id, char* out, uint out_size) { return buffer_to_string(id.ab, 8, out, out_size); }
uint SecurityInfo::to_string(const SecurityKey& key, char* out, uint out_size) { return buffer_to_string(key.ab, 16, out, out_size); }
} // namespace online_demonware::bd
