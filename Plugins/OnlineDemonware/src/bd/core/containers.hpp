// bdContainers (chunk C1, NOT a recomp class file: the recomp only holds template instantiations such as bdArray<bdAddr>,
// bdLinkedList<bdPendingBufferTransfer>, bdQueue<...>, bdHashMap<ulong64, Reference<RemoteTask>, HashingClass>).
//
// Thin std-backed versions with the Demonware method names in snake_case so the other chunks can transliterate their instantiations.
// Semantics kept: Array/FastArray = growable array with size()/capacity(); LinkedList = ordered list with insert_after / remove_at;
// Queue = FIFO; HashMap = unique key -> value map hashed through `Hasher::get_hash(key)` (bdHashingClass / bdEndpointHashingClass)
// and compared with the key's operator==. The recomp's pointer-hashed maps (keyed by the bdCommonAddr POINTER) are NOT reproduced:
// key them by value (Endpoint::get_hash, CommonAddr hash) as documented in Docs/DemonwarePort.md section 7.
#pragma once

#include "bd/core/types.hpp"

#include <algorithm>
#include <cstddef>
#include <deque>
#include <functional>
#include <iterator>
#include <list>
#include <unordered_map>
#include <utility>
#include <vector>

namespace online_demonware::bd
{
template <class T>
class Array
{
public:
    Array() = default;
    uint size() const { return static_cast<uint>(m_items.size()); }
    uint capacity() const { return static_cast<uint>(m_items.capacity()); }
    bool empty() const { return m_items.empty(); }
    void reserve(uint capacity) { m_items.reserve(capacity); }
    void push_back(const T& value) { m_items.push_back(value); }
    void clear() { m_items.clear(); }
    void remove_at(uint index) { if (index < m_items.size()) m_items.erase(m_items.begin() + index); }
    T& operator[](uint index) { return m_items[index]; }
    const T& operator[](uint index) const { return m_items[index]; }
    T* data() { return m_items.data(); }
    const T* data() const { return m_items.data(); }
    typename std::vector<T>::iterator begin() { return m_items.begin(); }
    typename std::vector<T>::iterator end() { return m_items.end(); }
    typename std::vector<T>::const_iterator begin() const { return m_items.begin(); }
    typename std::vector<T>::const_iterator end() const { return m_items.end(); }

private:
    std::vector<T> m_items;
};

template <class T>
using FastArray = Array<T>; // bdFastArray: same API (retail skips element construction; irrelevant for std::vector)

template <class T>
class LinkedList
{
public:
    using iterator = typename std::list<T>::iterator;
    using const_iterator = typename std::list<T>::const_iterator;
    uint size() const { return static_cast<uint>(m_items.size()); }
    bool empty() const { return m_items.empty(); }
    void clear() { m_items.clear(); }
    void push_back(const T& value) { m_items.push_back(value); }
    void push_front(const T& value) { m_items.push_front(value); }
    iterator insert_after(iterator position, const T& value) { return m_items.insert(position == m_items.end() ? position : std::next(position), value); }
    iterator remove_at(iterator position) { return m_items.erase(position); }
    T& front() { return m_items.front(); }
    T& back() { return m_items.back(); }
    iterator begin() { return m_items.begin(); }
    iterator end() { return m_items.end(); }
    const_iterator begin() const { return m_items.begin(); }
    const_iterator end() const { return m_items.end(); }

private:
    std::list<T> m_items;
};

template <class T>
class Queue
{
public:
    uint size() const { return static_cast<uint>(m_items.size()); }
    bool empty() const { return m_items.empty(); }
    void clear() { m_items.clear(); }
    void enqueue(const T& value) { m_items.push_back(value); }
    T& front() { return m_items.front(); }
    void dequeue() { m_items.pop_front(); }
    typename std::deque<T>::iterator begin() { return m_items.begin(); }
    typename std::deque<T>::iterator end() { return m_items.end(); }

private:
    std::deque<T> m_items;
};

// bdHashingClass: hashes integral keys by value.
template <class K>
struct HashingClass
{
    static uint get_hash(const K& key) { return static_cast<uint>(std::hash<K>{}(key)); }
};

template <class K, class V, class Hasher = HashingClass<K>>
class HashMap
{
    struct Adapter
    {
        std::size_t operator()(const K& key) const { return Hasher::get_hash(key); }
    };

public:
    using Map = std::unordered_map<K, V, Adapter>;
    uint size() const { return static_cast<uint>(m_map.size()); }
    bool empty() const { return m_map.empty(); }
    void clear() { m_map.clear(); }
    // put(): inserts or replaces; returns true.
    bool put(const K& key, const V& value)
    {
        m_map[key] = value;
        return true;
    }
    // get(): copies the value out; false when the key is absent.
    bool get(const K& key, V* value) const
    {
        const auto it = m_map.find(key);
        if (it == m_map.end()) return false;
        if (value != nullptr) *value = it->second;
        return true;
    }
    V* find(const K& key)
    {
        const auto it = m_map.find(key);
        return it == m_map.end() ? nullptr : &it->second;
    }
    bool contains(const K& key) const { return m_map.find(key) != m_map.end(); }
    bool remove(const K& key) { return m_map.erase(key) != 0; }
    typename Map::iterator begin() { return m_map.begin(); }
    typename Map::iterator end() { return m_map.end(); }
    typename Map::const_iterator begin() const { return m_map.begin(); }
    typename Map::const_iterator end() const { return m_map.end(); }

private:
    Map m_map;
};
} // namespace online_demonware::bd
