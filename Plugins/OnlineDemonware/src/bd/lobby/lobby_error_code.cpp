// lobby_error_code_to_string (recomp dw/dwUtils.cpp 00536860 dwLobbyErrorCodeToString: a linear search of the lookup table, "Unknown bdLobbyErrorCode"
// when the value is not in it). The table is the generated list of lobby_error_code.hpp.
#include "bd/lobby/lobby_error_code.hpp"

namespace online_demonware::bd
{
const char* lobby_error_code_to_string(LobbyErrorCode code)
{
    struct Entry
    {
        uint value;
        const char* text;
    };
    static const Entry kTable[] = {
#define OD_LOBBY_ERROR_ROW(name, value, text) {value, text},
        OD_LOBBY_ERROR_CODES(OD_LOBBY_ERROR_ROW)
#undef OD_LOBBY_ERROR_ROW
    };
    for (const Entry& entry : kTable)
        if (entry.value == static_cast<uint>(code)) return entry.text;
    return "Unknown bdLobbyErrorCode";
}
} // namespace online_demonware::bd
