// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2026 Geovanni Lima
// Independent Windows implementation for the SpoutSharedMemory.h contract.
// Ownership is confined to the SDK lifecycle. Each successful lock (including
// recursive acquisition) is matched by one Windows mutex release.
#include "SpoutSharedMemory.h"
#include <memory>
#include <cstdlib>
#include <cstring>

namespace {
struct MappingParts {
    HANDLE mapping=nullptr, guard=nullptr;
    char *view=nullptr, *label=nullptr;
    ~MappingParts() {
        if (view) UnmapViewOfFile(view);
        if (guard) CloseHandle(guard);
        if (mapping) CloseHandle(mapping);
        free(label);
    }
};
SpoutCreateResult attach(const char* name,int bytes, HANDLE& map,HANDLE& guard,char*& view,char*& label) {
    if (!name || !*name) return SPOUT_CREATE_FAILED;
    if (map) return label && !strcmp(label,name) ? SPOUT_ALREADY_CREATED : SPOUT_CREATE_FAILED;
    const std::string key=std::string(name)+"_mutex";
    MappingParts pending;
    pending.label=_strdup(name);
    if (!pending.label) return SPOUT_CREATE_FAILED;
    constexpr DWORD access=FILE_MAP_READ|FILE_MAP_WRITE;
    pending.mapping=bytes ? CreateFileMappingA(INVALID_HANDLE_VALUE,nullptr,PAGE_READWRITE,0,bytes,name)
                          : OpenFileMappingA(access,FALSE,name);
    if (!pending.mapping) return SPOUT_CREATE_FAILED;
    const bool existed=!bytes || GetLastError()==ERROR_ALREADY_EXISTS;
    pending.guard=CreateMutexA(nullptr,FALSE,key.c_str());
    if (!pending.guard) return SPOUT_CREATE_FAILED;
    pending.view=static_cast<char*>(MapViewOfFile(pending.mapping,access,0,0,bytes));
    if (!pending.view) return SPOUT_CREATE_FAILED;
    std::swap(map,pending.mapping);
    std::swap(guard,pending.guard);
    std::swap(view,pending.view);
    std::swap(label,pending.label);
    return existed ? SPOUT_ALREADY_EXISTS : SPOUT_CREATE_SUCCESS;
}
}
SpoutSharedMemory::SpoutSharedMemory():m_pBuffer(nullptr),m_hMap(nullptr),m_hMutex(nullptr),
    m_lockCount(0),m_pName(nullptr),m_size(0) {}
SpoutSharedMemory::~SpoutSharedMemory(){Close();}
SpoutCreateResult SpoutSharedMemory::Create(const char* name,int size) {
    if (size<=0 || (m_hMap && size!=m_size)) return SPOUT_CREATE_FAILED;
    auto result=attach(name,size,m_hMap,m_hMutex,m_pBuffer,m_pName);
    if (result!=SPOUT_CREATE_FAILED) m_size=size;
    return result;
}
bool SpoutSharedMemory::Open(const char* name) {
    return attach(name,0,m_hMap,m_hMutex,m_pBuffer,m_pName)!=SPOUT_CREATE_FAILED;
}
char* SpoutSharedMemory::Lock() {
    if (!m_hMutex) return nullptr;
    auto state=WaitForSingleObject(m_hMutex,67);
    if (state!=WAIT_OBJECT_0) {
        if (state==WAIT_ABANDONED) ReleaseMutex(m_hMutex);
        return nullptr;
    }
    ++m_lockCount;
    return m_pBuffer;
}
void SpoutSharedMemory::Unlock() {
    if (!m_hMutex || !m_lockCount) return;
    --m_lockCount;
    if (!ReleaseMutex(m_hMutex)) ++m_lockCount;
}
void SpoutSharedMemory::Close() {
    while (m_lockCount>0 && ReleaseMutex(m_hMutex)) --m_lockCount;
    if (m_pBuffer) UnmapViewOfFile(m_pBuffer);
    if (m_hMap) CloseHandle(m_hMap);
    if (m_hMutex) CloseHandle(m_hMutex);
    free(m_pName);
    m_lockCount=m_size=0;
    m_hMap=m_hMutex=nullptr;
    m_pBuffer=m_pName=nullptr;
}
int SpoutSharedMemory::Size(){return m_size;}
const char* SpoutSharedMemory::Name(){return m_pName;}
void SpoutSharedMemory::Debug(){SpoutLog("Shared memory %d bytes",m_size);}
