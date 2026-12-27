// bdGetHostByName-win32 (recomp bdNet/bdNet_bdGetHostByName-win32.cpp: 00944d60 quit, 00944cf0 run).
#include "bd/core/get_host_by_name_win32.hpp"

#include "bd/platform/platform_log.hpp"
#include "bd/platform/platform_socket_win32.hpp"

namespace online_demonware::bd
{
uint GetHostByName::run(void* args)
{
    if (m_status.load() == LookupStatus::Pending)
    {
        const uint count = PlatformSocket::get_host_by_name(static_cast<const char*>(args), m_adresses, kMaxAddresses, 0);
        m_numAddresses = count;
        // Retail: status = BD_LOOKUP_FAILED - (count != 0)  ->  Succeeded when at least one address was found.
        // A lookup that was cancelled or timed out meanwhile keeps that status.
        LookupStatus expected = LookupStatus::Pending;
        m_status.compare_exchange_strong(expected, count != 0 ? LookupStatus::Succeeded : LookupStatus::Failed);
        return 0;
    }
    BD_LOG(LogType::Warning, "warn/", "gethostbyname", "Host name lookup thread cannot be started unless a request is pending.");
    return 0;
}

void GetHostByName::quit()
{
    if (m_status.load() == LookupStatus::Uninitialized) return;
    if (m_status.load() == LookupStatus::Pending) cancel_lookup();
    if (m_thread != nullptr)
    {
        m_thread->join();
        m_thread->cleanup();
        delete m_thread;
        m_thread = nullptr;
        m_status = LookupStatus::Uninitialized;
        return;
    }
    BD_LOG(LogType::Error, "err/", "gethostbyname", "Thread pointer already null during quit, this is unexpected.");
    m_status = LookupStatus::Uninitialized;
}
} // namespace online_demonware::bd
