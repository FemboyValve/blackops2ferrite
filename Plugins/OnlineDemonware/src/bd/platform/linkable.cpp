// bdLinkable (recomp bdPlatform/bdPlatform_bdLinkable.cpp: 00948120 bdLinkable, 009481b0 ~bdLinkable, 00948180 find, 009481c0 link,
// 00948140 unlink). Provenance row: Docs/DemonwareProvenance.md.
#include "bd/platform/linkable.hpp"

namespace online_demonware::bd
{
Linkable::Linkable() : m_previous(nullptr), m_next(nullptr), m_headPtr(nullptr) {}

Linkable::~Linkable() { unlink(); }

void Linkable::unlink()
{
    if (m_previous != nullptr) m_previous->m_next = m_next;
    if (m_next != nullptr) m_next->m_previous = m_previous;
    if (m_headPtr != nullptr && *m_headPtr == this) *m_headPtr = m_next;
    m_previous = nullptr;
    m_next = nullptr;
    m_headPtr = nullptr;
}

void Linkable::link(Linkable** head)
{
    unlink();
    if (head == nullptr) return;
    Linkable* first = *head;
    m_previous = nullptr;
    m_next = first;
    if (first != nullptr) first->m_previous = this;
    *head = this;
    m_headPtr = head;
}

bool Linkable::find(Linkable* head, Linkable* needle)
{
    // Recomp note: the retail loop reads the next pointer through an ICF-folded [ecx+8] getter (named bdChunk::getType).
    for (Linkable* node = head; node != nullptr; node = node->m_next)
        if (node == needle) return true;
    return false;
}
} // namespace online_demonware::bd
