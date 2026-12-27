// dwRecordEvent glue. Recomp: dw/dwRecordEvent.cpp. The task starts in bdEventLog through the allowlist RemoteTaskDispatcher (Telemetry / Refused).
#include "bd/dw/dw_record_event.hpp"

#include "bd/dw/dw_utils.hpp"
#include "bd/platform/platform_log.hpp"

#include <cstdio>
#include <cstring>

namespace online_demonware::bd
{
Reference<RemoteTask> dw_record_event_mixed(uint controller_index, uint category, bool is_binary, const uchar* event_desc, uint length)
{
    LobbyService* lobby = dw_get_lobby(controller_index);
    EventLog* event_log = lobby != nullptr ? lobby->get_service<EventLog>("bdLobbyService::getEventLog") : nullptr;
    if (event_log == nullptr) return Reference<RemoteTask>();
    EventInfo info;
    info.m_isBinary = is_binary;
    info.m_category = category;
    info.m_eventDesc = const_cast<uchar*>(event_desc);
    info.m_length = length;
    return event_log->record_events_mixed(&info, 1, nullptr);
}

Reference<RemoteTask> dw_record_event_string(uint controller_index, uint category, const char* event)
{
    const uint length = event != nullptr ? static_cast<uint>(std::strlen(event)) + 1 : 0;
    return dw_record_event_mixed(controller_index, category, false, reinterpret_cast<const uchar*>(event), length);
}

Reference<RemoteTask> dw_record_event_format(uint controller_index, uint category, const char* format, ...)
{
    char text[0x800];
    va_list args;
    va_start(args, format);
    std::vsnprintf(text, sizeof(text), format, args);
    va_end(args);
    text[sizeof(text) - 1] = '\0';
    return dw_record_event_mixed(controller_index, category, false, reinterpret_cast<const uchar*>(text), static_cast<uint>(std::strlen(text)) + 1);
}
} // namespace online_demonware::bd
