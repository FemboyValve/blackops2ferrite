// bdSequenceNumberStore (recomp bdCore/bdCore_bdSequenceNumberStore.cpp: 009d17b0 constructor, 009d17d0 check, 009d1880 getLastSequenceNumber).
#include "bd/core/sequence_number_store.hpp"

namespace online_demonware::bd
{
SequenceStatus SequenceNumberStore::check(const SequenceNumber& this_seq)
{
    if (this_seq > m_lastSeq)
    {
        const uint delta = static_cast<uint>((this_seq - m_lastSeq).get_value());
        if (delta < 0x20)
        {
            m_bitmap = (m_bitmap << (delta & 0x1f)) | 1u;
            m_lastSeq = this_seq;
            return SequenceStatus::ValidLarger;
        }
        m_lastSeq = this_seq;
        m_bitmap = 1;
        return SequenceStatus::ValidMuchLarger;
    }
    const uint delta = static_cast<uint>((m_lastSeq - this_seq).get_value());
    if (delta > 0x1f) return SequenceStatus::InvalidSmaller;
    const uint bit = 1u << (delta & 0x1f);
    if ((m_bitmap & bit) != 0) return SequenceStatus::InvalidDuplicate;
    m_bitmap |= bit;
    return SequenceStatus::ValidSmaller;
}
} // namespace online_demonware::bd
