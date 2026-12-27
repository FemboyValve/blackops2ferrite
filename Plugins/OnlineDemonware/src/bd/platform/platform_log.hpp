// bdPlatformLog (chunk C1): log_message(), the bdLogSubscriber list and the host sink of the plugin.
//
// Retail registers no subscriber, so every Demonware message is discarded there. The plugin adds ONE non-retail hook,
// set_log_sink(), so the engine's log can receive the lines (the plugin module installs it). The recomp's "[bdlog]" mirror of
// the socket/dtls/NAT channels to the game log is a temporary diagnostic of the recomp and is NOT ported.
#pragma once

#include "bd/core/types.hpp"
#include "bd/platform/linkable.hpp"

namespace online_demonware::bd
{
// Formats into a 256 byte buffer like the retail bdLogMessage (longer lines are truncated with a "Message truncated." warning).
// `channel_prefix` is "info/", "warn/" or "err/"; `channel` e.g. "core/bytebuffer". Safe to call from any thread.
void log_message(LogType type, const char* channel_prefix, const char* channel, const char* file, const char* function,
    uint line, const char* format, ...);

// Convenience wrapper that fills file/function/line. The format string is always part of the variadic arguments (no __VA_OPT__ /
// ##__VA_ARGS__: portable to the traditional MSVC preprocessor, clang and gcc).
#define BD_LOG(type, prefix, channel, ...)     ::online_demonware::bd::log_message((type), (prefix), (channel), __FILE__, __func__, static_cast<::online_demonware::bd::uint>(__LINE__), __VA_ARGS__)

int bd_printf(const char* format, ...);
int bd_snprintf(char* buffer, uint size, const char* format, ...);

// Non-retail: receives every message that passed the retail path (before channel filtering), one formatted line, no newline.
using LogSink = void (*)(void* user, LogType type, const char* line);
void set_log_sink(LogSink sink, void* user);

// bdLogSubscriber: a node of the subscriber list; receives messages whose channel matches one of up to five registered channels.
class LogSubscriber : public Linkable
{
public:
    LogSubscriber();
    ~LogSubscriber() override;
    // Registers a channel name (the string must outlive the subscriber); the first call links the subscriber into the list.
    bool add_channel(const char* channel);
    void log_message(LogType type, const char* channel_name, const char* file, const char* function, uint line, const char* message);
    // Default action: prints "file(line): [WARNING: |ERROR: ]message" to stderr like bdLogSubscriber::publish.
    virtual void publish(LogType type, const char* channel_name, const char* file, const char* function, uint line, const char* message);

private:
    const char* m_channels[5];
};
} // namespace online_demonware::bd
