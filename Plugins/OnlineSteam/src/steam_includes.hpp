// The vendored Steamworks SDK headers (Thirdparty/steamworks-1.63/include). Only types, enums, constants and the declarations
// of the flat C API are used from them; the functions themselves are resolved at runtime (steam_loader.hpp), so the plugin
// has no import library and loads without Steam being installed.
#pragma once

#if defined(_MSC_VER)
#pragma warning(push, 0)
#endif
#include <steam/steam_api.h>
#include <steam/steam_gameserver.h>
#include <steam/steam_api_flat.h>
#include <steam/isteamnetworkingutils.h>
#if defined(_MSC_VER)
#pragma warning(pop)
#endif
