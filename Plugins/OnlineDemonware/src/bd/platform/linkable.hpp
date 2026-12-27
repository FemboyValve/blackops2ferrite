// bdLinkable: intrusive doubly linked list node (chunk C1). Used by the log subscriber list; others may use it as well.
#pragma once

namespace online_demonware::bd
{
class Linkable
{
public:
    Linkable();
    virtual ~Linkable();
    Linkable(const Linkable&) = delete;
    Linkable& operator=(const Linkable&) = delete;

    // Removes this node from the list it is in (no-op when not linked); clears head pointer when this was the head.
    void unlink();
    // Links this node at the front of the list whose head pointer is `head` (unlinking it from any other list first).
    void link(Linkable** head);
    // True when `needle` is in the list starting at `head`.
    static bool find(Linkable* head, Linkable* needle);

    Linkable* get_next() const { return m_next; }
    Linkable* get_previous() const { return m_previous; }

protected:
    Linkable* m_previous;
    Linkable* m_next;
    Linkable** m_headPtr;
};
} // namespace online_demonware::bd
