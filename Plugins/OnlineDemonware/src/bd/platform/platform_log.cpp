// bdPlatformLog (recomp bdPlatform/bdPlatform_bdPlatformLog.cpp: 00947770 bdLogMessage, 009476c0 bdPrintf, 009475b0 bdLogSubscriber,
// 009475f0 addChannel, 00947650 logMessage, 00947710 publish; bdSnprintf is 00925ac0 in bdCore_bdAddr.cpp).
// recomp-only: left out: the three marked "[bdlog]" lines of bdLogMessage (mirror of the socket/dtls/NAT channels into the game log).
#include "bd/platform/platform_log.hpp"

#include "bd/platform/platform_string.hpp"

#include <cstdarg>
#include <cstdio>
#include <cstring>

namespace online_demonware::bd
{
namespace
{
Linkable* g_logSubscriberList = nullptr;
LogSink g_sink = nullptr;
void* g_sinkUser = nullptr;
} // namespace

int bd_snprintf(char* buffer, uint size, const char* format, ...)
{
    // Retail: _vscprintf(format) is returned (the length that would have been written); _vsnprintf_s truncates the buffer.
    va_list args;
    va_start(args, format);
    va_list count_args;
    va_copy(count_args, args);
    const int wanted = std::vsnprintf(nullptr, 0, format, count_args);
    va_end(count_args);
    if (buffer != nullptr && size != 0) std::vsnprintf(buffer, size, format, args);
    va_end(args);
    return wanted;
}

int bd_printf(const char* format, ...)
{
    va_list args;
    va_start(args, format);
    const int written = std::vfprintf(stderr, format, args);
    va_end(args);
    return written;
}

void set_log_sink(LogSink sink, void* user)
{
    g_sink = sink;
    g_sinkUser = user;
}

void log_message(LogType type, const char* channel_prefix, const char* channel, const char* file, const char* function, uint line,
    const char* format, ...)
{
    if (format == nullptr) return;
    if (g_logSubscriberList == nullptr && g_sink == nullptr) return;

    char message[256];
    std::memset(message, 0, sizeof(message));
    va_list args;
    va_start(args, format);
    va_list count_args;
    va_copy(count_args, args);
    const int wanted = std::vsnprintf(nullptr, 0, format, count_args);
    va_end(count_args);
    std::vsnprintf(message, sizeof(message), format, args);
    va_end(args);
    const bool truncated = wanted >= static_cast<int>(sizeof(message));

    if (g_sink != nullptr) g_sink(g_sinkUser, type, message);
    if (g_logSubscriberList == nullptr) return;

    if (truncated)
        log_message(LogType::Warning, "warn/", "bdPlatformLog", __FILE__, "log_message", __LINE__, "Message truncated.");

    char channel_name[256];
    const char* subscriber_channel = channel_prefix;
    if (channel_prefix != nullptr && channel != nullptr)
    {
        const int needed = bd_snprintf(channel_name, sizeof(channel_name), "%s%s", channel_prefix, channel);
        if (needed >= static_cast<int>(sizeof(channel_name)))
            log_message(LogType::Warning, "warn/", "bdPlatformLog", __FILE__, "log_message", __LINE__, "Channel name truncated: %s%s",
                channel_prefix, channel);
        subscriber_channel = channel_name;
    }
    for (Linkable* node = g_logSubscriberList; node != nullptr; node = node->get_next())
        static_cast<LogSubscriber*>(node)->log_message(type, subscriber_channel, file, function, line, message);
}

LogSubscriber::LogSubscriber() : m_channels{} {}

LogSubscriber::~LogSubscriber() = default;

bool LogSubscriber::add_channel(const char* channel)
{
    bool added = false;
    for (uint i = 0; i < 5 && !added; ++i)
    {
        if (m_channels[i] == nullptr)
        {
            m_channels[i] = channel;
            added = true;
        }
    }
    if (!added) return false;
    if (!Linkable::find(g_logSubscriberList, this)) link(&g_logSubscriberList);
    return true;
}

void LogSubscriber::log_message(
    LogType type, const char* channel_name, const char* file, const char* function, uint line, const char* message)
{
    for (const char* registered : m_channels)
        if (registered != nullptr && delim_substr(channel_name, registered, "\\/"))
            publish(type, channel_name, file, function, line, message);
}

void LogSubscriber::publish(
    LogType type, const char* /*channel_name*/, const char* file, const char* /*function*/, uint line, const char* message)
{
    const char* decoration = " ";
    if (type == LogType::Warning) decoration = " WARNING: ";
    else if (type == LogType::Error) decoration = " ERROR: ";
    const char* name = file != nullptr ? file : "";
    const char* slash = std::strrchr(name, '\\');
    if (slash == nullptr) slash = std::strrchr(name, '/');
    if (slash != nullptr) name = slash + 1;
    bd_printf("%s(%u):%s%s\n", name, line, decoration, message);
}
} // namespace online_demonware::bd
