// bdRemoteTask (chunk C4; recomp bdLobby/bdLobby_bdRemoteTask.cpp: 0092a180 bdRemoteTask, 0092a210 ~bdRemoteTask, 0092a110 cancelTask,
// 0092a610 deserializeTaskReply, 0092a330 getByteResults, 0092a130 getErrorCode, 0092a290 getStatus, 0092a120 getTransactionID,
// 0092a4c0 handleAsyncTaskReply, 0092a360 handleTaskReply, 0092a140 setTaskResult, 0092a160 setTaskResultList, 0092a7f0 start,
// 0092a840 stop).
//
// One pending remote task: the caller registers where the results go (setTaskResult / setTaskResultList), the RemoteTaskManager starts it
// through the dispatcher and the lobby pump fills it from the reply. Retail vtable: 0 dtor, 1 getStatus, 2 handleAsyncTaskReply,
// 3 start, 4 deserializeTaskReply (virtual here for the same reason: the service classes subclass it for custom results).
#pragma once

#include "bd/core/byte_buffer.hpp"
#include "bd/core/referencable.hpp"
#include "bd/core/stopwatch.hpp"
#include "bd/core/types.hpp"
#include "bd/lobby/lobby_error_code.hpp"
#include "bd/lobby/task_result.hpp"
#include "bd/lobby/task_status.hpp"

namespace online_demonware::bd
{
// bdTaskResultProcessor: optional post processing of a deserialised result array (vtable slot 1 process()). Return false to fail the task.
class TaskResultProcessor
{
public:
    virtual ~TaskResultProcessor() = default;
    virtual bool process(TaskResult* results, uint num_results) = 0;
};

class RemoteTask : public Referencable
{
public:
    RemoteTask();
    ~RemoteTask() override;

    // Retail slot 1. Times a pending task out (m_timeout > 0 and elapsed >= timeout -> TimedOut, byte results released, logged).
    virtual TaskStatus get_status();
    // Retail slot 2: the second (asynchronous) reply of a task whose first reply carried BD_ASYNCHRONOUS_ERROR.
    virtual void handle_async_task_reply(Reference<ByteBuffer> buffer);
    // Retail slot 3: starts the stopwatch, status Pending, drops the byte results.
    virtual void start(float timeout);
    // Retail slot 4: reads numResults [totalNumResults] and the result rows; see the .cpp.
    virtual bool deserialize_task_reply(Reference<ByteBuffer> buffer);

    // The first reply of the service (lobby message BD_LOBBY_SERVICE_TASK_REPLY): transaction id, error word, then the results.
    void handle_task_reply(Reference<ByteBuffer> buffer);
    // The task manager's bdRemoteTaskManager::handleTaskReply path: completes the task with the raw reply and the transaction id.
    void stop(Reference<ByteBuffer> results, ulong64 id);

    void cancel_task() { m_status = TaskStatus::Cancelled; }
    LobbyErrorCode get_error_code() const { return m_errorCode; }
    ulong64 get_transaction_id() const { return m_transactionID; }
    Reference<ByteBuffer> get_byte_results() const { return m_byteResults; }
    uint get_num_results() const { return m_numResults; }
    uint get_total_num_results() const { return m_totalNumResults; }

    // `result` points at an array of `num_results` subclass objects (stride = TaskResult::size_of()).
    void set_task_result(TaskResult* result, uint num_results)
    {
        m_taskResult = result;
        m_maxNumResults = num_results;
    }
    // `results` points at an array of `num_results` result pointers.
    void set_task_result_list(TaskResult** results, uint num_results)
    {
        m_taskResultList = results;
        m_maxNumResults = num_results;
    }
    void set_task_result_processor(TaskResultProcessor* processor) { m_taskResultProcessor = processor; }

    // Dispatcher glue (not retail): the manager sets these when it fails a task itself.
    void set_status(TaskStatus status) { m_status = status; }
    void set_error_code(LobbyErrorCode code) { m_errorCode = code; }

protected:
    Stopwatch m_timer;
    float m_timeout;
    TaskStatus m_status;
    Reference<ByteBuffer> m_byteResults;
    TaskResult* m_taskResult;
    TaskResult** m_taskResultList;
    uint m_numResults;
    uint m_maxNumResults;
    uint m_totalNumResults;
    ulong64 m_transactionID;
    LobbyErrorCode m_errorCode;
    TaskResultProcessor* m_taskResultProcessor;
};
} // namespace online_demonware::bd
