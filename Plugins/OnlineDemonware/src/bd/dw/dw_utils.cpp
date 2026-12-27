// dwUtils. Recomp: dw/dwUtils.cpp (function addresses in dw_utils.hpp).
#include "bd/dw/dw_utils.hpp"

#include "bd/platform/platform_log.hpp"

#include <cstring>
#include <mutex>

namespace online_demonware::bd
{
namespace
{
struct DwState
{
    std::mutex mutex;
    std::unique_ptr<AuthService> auth_service;
    std::unique_ptr<LobbyService> lobbies[kMaxControllers];
    LobbyEventHandler* handlers[kMaxControllers] = {};
    LocalCommonAddrProvider common_addr_provider = nullptr;
    void* common_addr_user = nullptr;
};

DwState& state()
{
    static DwState instance;
    return instance;
}

LobbyService* ensure_lobby(DwState& s, uint controller_index, LobbyEventHandler* handler)
{
    if (!s.lobbies[controller_index])
    {
        s.lobbies[controller_index] = std::make_unique<LobbyService>();
        if (handler != nullptr) s.handlers[controller_index] = handler;
        s.lobbies[controller_index]->register_event_handler(s.handlers[controller_index]);
        BD_LOG(LogType::Warning, "warn/", "dw", "Initialized Messaging for controller %u.", controller_index);
    }
    return s.lobbies[controller_index].get();
}
} // namespace

uint bd_strlcpy(char* destination, const char* source, uint size)
{
    // 00536520
    const uint length = static_cast<uint>(std::strlen(source));
    if (size != 0 && destination != nullptr)
    {
        const uint copy = length < size - 1 ? length : size - 1;
        std::memcpy(destination, source, copy);
        destination[copy] = '\0';
    }
    return length;
}

const char* dw_lobby_error_code_to_string(LobbyErrorCode code) { return lobby_error_code_to_string(code); }

void dw_lobby_error_code_to_string(LobbyErrorCode code, char* buffer)
{
    // 00536890: the text is copied with a limit of 63 characters + NUL.
    const char* text = lobby_error_code_to_string(code);
    if (buffer == nullptr) return;
    uint length = static_cast<uint>(std::strlen(text));
    if (length > 0x3e) length = 0x3f;
    std::memcpy(buffer, text, length);
    buffer[length] = '\0';
}

AuthService* dw_get_auth_service(const InetAddr& auth_addr, uint title_id)
{
    // 005367c0: port 0xc02
    DwState& s = state();
    std::lock_guard<std::mutex> lock(s.mutex);
    if (!s.auth_service) s.auth_service = std::make_unique<AuthService>(title_id, Addr(auth_addr, AuthService::kDefaultAuthPort));
    return s.auth_service.get();
}

void dw_destroy_auth_service()
{
    DwState& s = state();
    std::lock_guard<std::mutex> lock(s.mutex);
    s.auth_service.reset();
}

LobbyService* dw_get_lobby(uint controller_index, LobbyEventHandler* event_handler)
{
    // 00536570
    if (controller_index >= kMaxControllers) return nullptr;
    DwState& s = state();
    std::lock_guard<std::mutex> lock(s.mutex);
    return ensure_lobby(s, controller_index, event_handler);
}

LobbyService* dw_create_lobby(uint controller_index, LobbyEventHandler* event_handler)
{
    // 005365e0: the old service is deleted first.
    if (controller_index >= kMaxControllers) return nullptr;
    DwState& s = state();
    std::lock_guard<std::mutex> lock(s.mutex);
    s.lobbies[controller_index].reset();
    return ensure_lobby(s, controller_index, event_handler);
}

void dw_destroy_lobbies()
{
    DwState& s = state();
    std::lock_guard<std::mutex> lock(s.mutex);
    for (auto& lobby : s.lobbies) lobby.reset();
}

void dw_set_local_common_addr_provider(LocalCommonAddrProvider provider, void* user)
{
    DwState& s = state();
    std::lock_guard<std::mutex> lock(s.mutex);
    s.common_addr_provider = provider;
    s.common_addr_user = user;
}

Reference<CommonAddr> dw_get_local_common_addr()
{
    LocalCommonAddrProvider provider;
    void* user;
    {
        DwState& s = state();
        std::lock_guard<std::mutex> lock(s.mutex);
        provider = s.common_addr_provider;
        user = s.common_addr_user;
    }
    return provider != nullptr ? provider(user) : Reference<CommonAddr>();
}

bool dw_get_local_public_in_addr(InAddr* address)
{
    // LiveStats_GetConsoleDetails (build 163 fix 7): hold the owned Reference while reading getInAddr() of the public address.
    const Reference<CommonAddr> local = dw_get_local_common_addr();
    if (!local) return false;
    const InetAddr& inet = local->get_public_addr().get_address();
    if (!inet.is_valid()) return false;
    *address = inet.get_in_addr();
    return true;
}

bool dw_get_local_public_address_u64(ulong64* internal_address)
{
    InAddr in_addr;
    if (!dw_get_local_public_in_addr(&in_addr)) return false;
    *internal_address = static_cast<ulong64>(in_addr.m_iaddr);
    return true;
}
} // namespace online_demonware::bd
