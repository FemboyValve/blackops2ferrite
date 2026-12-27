// bdRemoteTask. Recomp: bdLobby/bdLobby_bdRemoteTask.cpp (see remote_task.hpp for the function addresses).
#include "bd/lobby/remote_task.hpp"

#include "bd/platform/platform_log.hpp"

namespace online_demonware::bd
{
namespace
{
constexpr const char* kChannel = "remote task";
}

RemoteTask::RemoteTask()
    : m_timeout(0.0f), m_status(TaskStatus::Empty), m_taskResult(nullptr), m_taskResultList(nullptr), m_numResults(0), m_maxNumResults(0),
      m_totalNumResults(0), m_transactionID(0), m_errorCode(LobbyErrorCode::NoError), m_taskResultProcessor(nullptr)
{
    m_timer.reset(); // 0092a180
}

RemoteTask::~RemoteTask() = default; // the byte results Reference releases itself (0092a210)

TaskStatus RemoteTask::get_status()
{
    if (m_status == TaskStatus::Pending && m_timeout > 0.0f)
    {
        const float elapsed = m_timer.get_elapsed_time_in_seconds();
        if (m_timeout <= elapsed) // retail: (timeout < elapsed) != (timeout == elapsed)  ->  elapsed >= timeout
        {
            m_status = TaskStatus::TimedOut;
            m_byteResults.reset();
            BD_LOG(LogType::Info, "info/", kChannel, "Remote task timed out after %.3fs.", static_cast<double>(m_timeout));
        }
    }
    return m_status;
}

void RemoteTask::start(float timeout)
{
    m_timer.start();
    m_timeout = timeout;
    m_status = TaskStatus::Pending;
    m_byteResults.reset();
}

void RemoteTask::stop(Reference<ByteBuffer> results, ulong64 id)
{
    m_status = TaskStatus::Done;
    m_byteResults = results;
    m_transactionID = id;
}

bool RemoteTask::deserialize_task_reply(Reference<ByteBuffer> buffer)
{
    // 0092a610. numResults, then (when > 0) totalNumResults and the rows; every path ends in the optional result processor.
    uint processed = 0;
    const auto fail = [this]
    {
        BD_LOG(LogType::Error, "err/", kChannel, "Failed to deserialize task results (transaction ID: %llu)!",
            static_cast<unsigned long long>(m_transactionID));
        return false;
    };
    const auto run_processor = [&](uint count) { return m_taskResultProcessor->process(m_taskResult, count) ? true : fail(); };
    if (!buffer->read_uint32(&m_numResults)) return fail();
    if (m_numResults == 0)
    {
        if (m_taskResultProcessor != nullptr) return run_processor(0);
        return true;
    }
    if (!buffer->read_uint32(&m_totalNumResults)) return fail();
    if (m_taskResult != nullptr)
    {
        const uint stride = m_taskResult->size_of();
        processed = m_numResults < m_maxNumResults ? m_numResults : m_maxNumResults;
        uchar* row = reinterpret_cast<uchar*>(m_taskResult);
        for (uint i = 0; i < processed; ++i)
        {
            reinterpret_cast<TaskResult*>(row)->deserialize(buffer); // retail ignores the per row result here
            row += stride;
        }
        if (m_taskResultProcessor != nullptr) return run_processor(processed);
        return true;
    }
    if (m_taskResultList != nullptr)
    {
        processed = m_numResults < m_maxNumResults ? m_numResults : m_maxNumResults;
        for (uint i = 0; i < processed; ++i) m_taskResultList[i]->deserialize(buffer);
        return true;
    }
    BD_LOG(LogType::Warning, "warn/", kChannel, "Received task result but have nowhere to deserialize to (transaction ID: %llu).",
        static_cast<unsigned long long>(m_transactionID));
    return true;
}

void RemoteTask::handle_task_reply(Reference<ByteBuffer> buffer)
{
    // 0092a360
    uint code = static_cast<uint>(LobbyErrorCode::HandleTaskFailed);
    if (buffer->read_uint64(&m_transactionID))
    {
        BD_LOG(LogType::Info, "info/", kChannel, "Received task reply.");
        if (buffer->read_uint32(&code))
        {
            if (code == static_cast<uint>(LobbyErrorCode::NoError))
            {
                m_errorCode = LobbyErrorCode::NoError;
                uchar num_result_sets = 0;
                if (buffer->read_ubyte8(&num_result_sets)) deserialize_task_reply(buffer);
                m_status = TaskStatus::Done;
            }
            else if (code != static_cast<uint>(LobbyErrorCode::AsynchronousError))
            {
                m_errorCode = static_cast<LobbyErrorCode>(code);
                m_status = TaskStatus::Failed;
            }
            // BD_ASYNCHRONOUS_ERROR: the task stays pending until the asynchronous reply arrives.
            return;
        }
    }
    m_errorCode = LobbyErrorCode::HandleTaskFailed;
    m_status = TaskStatus::Failed;
    BD_LOG(LogType::Error, "err/", kChannel, "Failed to deserialize task result!");
}

void RemoteTask::handle_async_task_reply(Reference<ByteBuffer> buffer)
{
    // 0092a4c0
    uint code = static_cast<uint>(LobbyErrorCode::HandleTaskFailed);
    BD_LOG(LogType::Info, "info/", kChannel, "Received asynchronous task reply (transaction ID: %llu).",
        static_cast<unsigned long long>(m_transactionID));
    if (buffer->read_uint32(&code))
    {
        if (code == static_cast<uint>(LobbyErrorCode::NoError))
        {
            m_errorCode = LobbyErrorCode::NoError;
            deserialize_task_reply(buffer);
            m_status = TaskStatus::Done;
            return;
        }
        m_status = TaskStatus::Failed;
        if (code != static_cast<uint>(LobbyErrorCode::AsynchronousError))
        {
            m_errorCode = static_cast<LobbyErrorCode>(code);
            return;
        }
        BD_LOG(LogType::Error, "err/", kChannel,
            "Received BD_ASYNCHRONOUS_ERROR in asynchronous reply (transaction ID: %llu).  This should never happen!",
            static_cast<unsigned long long>(m_transactionID));
    }
    else
    {
        m_status = TaskStatus::Failed;
        BD_LOG(LogType::Error, "err/", kChannel, "Failed to deserialize asynchronous task result (transaction ID: %llu)!",
            static_cast<unsigned long long>(m_transactionID));
    }
    m_errorCode = LobbyErrorCode::HandleTaskFailed;
}
} // namespace online_demonware::bd
