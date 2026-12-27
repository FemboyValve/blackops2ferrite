// bdGetHostByName (chunk C1; the recomp keeps it in bdNet): asynchronous DNS lookup on a worker thread with a timeout.
// The bdNet singleton (chunk C3a) owns one. Typical use: start("host", config); poll pump() and get_status(); read get_address_at(i)
// when the status is Succeeded; quit() before destruction (the destructor calls it).
//
// Decisions (see the .cpp): cancel_lookup() requests the worker's runnable to stop (retail called a folded no-argument function
// that Ghidra misnamed Recorder_GotoTime_f); the thread debug name call (misnamed veh_gjk_slide_move_input_t::custom_process) is dropped.
#pragma once

#include "bd/core/get_host_by_name_config.hpp"
#include "bd/core/runnable.hpp"
#include "bd/core/stopwatch.hpp"
#include "bd/core/thread.hpp"
#include "bd/core/types.hpp"
#include "bd/platform/in_addr.hpp"

#include <atomic>

namespace online_demonware::bd
{
class GetHostByName : public Runnable
{
public:
    static constexpr uint kMaxAddresses = 4;

    explicit GetHostByName(uint thread_stack_size = 0);
    ~GetHostByName() override;

    // False (logged) unless the status is Uninitialized. Status becomes Pending, or Error when the thread could not start.
    bool start(const char* hostname, const GetHostByNameConfig& config);
    // Times out a pending lookup (status TimedOut, thread asked to stop); logs when called without a pending lookup.
    void pump();
    void cancel_lookup();
    // Cancels, joins and frees the thread; status back to Uninitialized.
    void quit();

    LookupStatus get_status() const { return m_status.load(); }
    uint get_num_addresses() const { return m_numAddresses; }
    // A blank (invalid) InAddr is returned (and a warning logged) when the index is out of range.
    InAddr get_address_at(uint index) const;

    // Runnable: the worker body (win32 file in the recomp). Resolves the name and sets Succeeded / Failed.
    uint run(void* args) override;

private:
    Stopwatch m_timer;
    std::atomic<LookupStatus> m_status;
    Thread* m_thread;
    GetHostByNameConfig m_config;
    InAddr m_adresses[kMaxAddresses];
    uint m_threadStackSize;
    std::atomic<uint> m_numAddresses;
};
} // namespace online_demonware::bd
