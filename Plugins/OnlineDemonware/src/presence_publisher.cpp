#include "presence_publisher.hpp"

#include "bd/lobby/lobby_error_code.hpp"
#include "bd/lobby/task_status.hpp"

#include <algorithm>

namespace online_demonware
{
bool PresencePublisher::publish(uint64_t request, const uint8_t* data, uint32_t size, uint64_t now_us)
{
    if (!start_ || data == nullptr || size == 0 || size > kMaxBytes) return false;
    auto op = std::make_unique<Operation>();
    op->request = request;
    op->started_us = now_us;
    op->task = start_(data, size);
    if (!op->task) return false;
    operations_.push_back(std::move(op));
    return true;
}

bool PresencePublisher::finished(Operation& op, uint64_t now_us, PresencePublishResult& out) const
{
    out = PresencePublishResult{};
    out.request = op.request;
    const bd::TaskStatus status = op.task->get_status();
    if (status == bd::TaskStatus::Pending)
    {
        if ((now_us - op.started_us) / 1000ull <= timeout_ms_) return false;
        op.task->cancel_task();
        out.outcome = PresencePublishOutcome::Timeout;
        out.message = "the presence publish timed out";
        return true;
    }
    const bd::LobbyErrorCode error = op.task->get_error_code();
    if (status == bd::TaskStatus::TimedOut)
    {
        out.outcome = PresencePublishOutcome::Timeout;
        out.message = "the presence publish timed out";
        return true;
    }
    if (status != bd::TaskStatus::Done || error != bd::LobbyErrorCode::NoError)
    {
        out.outcome = PresencePublishOutcome::Failed;
        out.platform_code = static_cast<int64_t>(error);
        out.message = bd::lobby_error_code_to_string(error);
        return true;
    }
    out.outcome = PresencePublishOutcome::Ok;
    return true;
}

void PresencePublisher::pump(uint64_t now_us, std::vector<PresencePublishResult>& done)
{
    for (auto it = operations_.begin(); it != operations_.end();)
    {
        PresencePublishResult result;
        if (finished(**it, now_us, result))
        {
            done.push_back(std::move(result));
            it = operations_.erase(it); // the task owns no caller memory: nothing to keep alive
        }
        else
            ++it;
    }
}

void PresencePublisher::cancel(uint64_t request)
{
    for (auto it = operations_.begin(); it != operations_.end(); ++it)
        if ((*it)->request == request)
        {
            (*it)->task->cancel_task();
            operations_.erase(it);
            return;
        }
}

void PresencePublisher::shutdown() { operations_.clear(); }
} // namespace online_demonware
