// bdGetHostByName (recomp bdNet/bdNet_bdGetHostByName.cpp: 00944b40 constructor, 009448d0 destructor, 00944930 start, 00944c00 pump,
// 00944af0 cancelLookup, 00944a80 getAddressAt; run/quit are in the -win32 file).
#include "bd/core/get_host_by_name.hpp"

#include "bd/platform/platform_log.hpp"

#include <cstring>

namespace online_demonware::bd
{
GetHostByName::GetHostByName(uint thread_stack_size)
    : m_status(LookupStatus::Uninitialized), m_thread(nullptr), m_threadStackSize(thread_stack_size), m_numAddresses(0)
{
}

GetHostByName::~GetHostByName() { quit(); }

bool GetHostByName::start(const char* hostname, const GetHostByNameConfig& config)
{
    if (m_status.load() != LookupStatus::Uninitialized)
    {
        BD_LOG(LogType::Warning, "warn/", "gethostbyname", "Cannot start a host name lookup unless class is in the uninitialized state.");
        return false;
    }
    m_thread = new Thread(this, 0, m_threadStackSize);
    m_config.m_timeout = config.m_timeout;
    m_timer.reset();
    m_timer.start();
    config.sanity_check_config();
    m_numAddresses = 0;
    m_status = LookupStatus::Pending;
    const bool started = m_thread->start(hostname, static_cast<uint>(std::strlen(hostname) + 1));
    if (started)
    {
        BD_LOG(LogType::Info, "info/", "gethostbyname", "Lookup started for %s.", hostname);
    }
    else
    {
        m_status = LookupStatus::Error;
        BD_LOG(LogType::Error, "err/", "gethostbyname", "Failed to start host name lookup thread for %s.", hostname);
    }
    return started;
}

void GetHostByName::pump()
{
    if (m_status.load() == LookupStatus::Pending)
    {
        if (m_config.m_timeout < m_timer.get_elapsed_time_in_seconds())
        {
            BD_LOG(LogType::Error, "err/", "gethostbyname", "Lookup has timed out after %f seconds, cancelling thread.",
                static_cast<double>(m_config.m_timeout));
            cancel_lookup();
            m_status = LookupStatus::TimedOut;
        }
    }
    else
    {
        BD_LOG(LogType::Info, "info/", "gethostbyname", "Pumping class while no active lookup. This is perfectly safe but not necessary.");
    }
}

void GetHostByName::cancel_lookup()
{
    if (m_status.load() == LookupStatus::Pending)
    {
        stop(); // see the header: retail's folded no-argument call, mapped to the runnable stop request
        m_status = LookupStatus::Cancelled;
        return;
    }
    BD_LOG(LogType::Warning, "warn/", "gethostbyname", "No pending lookup to cancel");
}

InAddr GetHostByName::get_address_at(uint index) const
{
    InAddr result;
    if (index < m_numAddresses.load())
    {
        result = m_adresses[index];
        return result;
    }
    if (index < kMaxAddresses)
        BD_LOG(LogType::Warning, "warn/", "gethostbyname", "No address at index %u , blank bdInAddr returned", index);
    else
        BD_LOG(LogType::Warning, "warn/", "gethostbyname", "Address at index %u is outside the array , blank bdInAddr returned", index);
    return result;
}
} // namespace online_demonware::bd
