// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright 2026 Geovanni Lima
// Sender-only implementation of the subset declared by SpoutUtils.h.
// No SDK logging backend, shell UI, registry mutation or module lookup by name.
#include "SpoutCommon.h"
#include <chrono>
#include <cstdarg>
#include <cstdio>
#include <string>
extern "C" IMAGE_DOS_HEADER __ImageBase;
namespace {
using Clock = std::chrono::steady_clock;
thread_local Clock::time_point started;
void trace(const char* severity, const char* format, va_list arguments) {
    if (!format) return;
    char message[2048]{};
    vsnprintf(message, sizeof(message), format, arguments);
    OutputDebugStringA(severity);
    OutputDebugStringA(message);
    OutputDebugStringA("\n");
}
}
namespace spoututils {
#define NEBULA_LOG(method, label) \
void method(const char* format, ...) { \
    va_list args; va_start(args, format); trace(label, format, args); va_end(args); \
}
NEBULA_LOG(SpoutLog,"Spout: ")
NEBULA_LOG(SpoutLogNotice,"Spout notice: ")
NEBULA_LOG(SpoutLogWarning,"Spout warning: ")
NEBULA_LOG(SpoutLogError,"Spout error: ")
NEBULA_LOG(SpoutLogFatal,"Spout fatal: ")
#undef NEBULA_LOG

std::string GetExeName() {
    // The SDK calls this for the sender module, which can differ from the host.
    char path[32768];
    const auto length = GetModuleFileNameA(reinterpret_cast<HMODULE>(&__ImageBase), path, sizeof path);
    if (!length || length >= sizeof path) return {};
    std::string stem(path,length);
    stem.erase(0,stem.find_last_of("\\/")+1);
    const auto dot = stem.rfind('.');
    return stem.substr(0,dot);
}

bool ReadDwordFromRegistry(HKEY key,const char* path,const char* field,DWORD* out) {
    if (!key || !path || !field || !out) return false;
    DWORD value=0, size=sizeof value;
    if (RegGetValueA(key,path,field,RRF_RT_REG_DWORD,nullptr,&value,&size)!=ERROR_SUCCESS) return false;
    *out=value;
    return true;
}
bool ReadPathFromRegistry(HKEY key,const char* path,const char* field,char* out,DWORD size) {
    return key && path && field && out && size &&
        RegGetValueA(key,path,field,RRF_RT_REG_SZ|RRF_ZEROONFAILURE,nullptr,out,&size)==ERROR_SUCCESS;
}
// Deny all changes, including deletion. The sender must remain usable without registry writes.
bool RemovePathFromRegistry(HKEY,const char*,const char*) {return false;}
bool WriteDwordToRegistry(HKEY,const char*,const char*,DWORD) {return false;}
bool WritePathToRegistry(HKEY,const char*,const char*,const char*) {return false;}
bool WriteBinaryToRegistry(HKEY,const char*,const char*,const unsigned char*,DWORD) {return false;}

double GetRefreshRate() {
    DEVMODEW mode{};
    mode.dmSize=sizeof mode;
    if (EnumDisplaySettingsW(nullptr,ENUM_CURRENT_SETTINGS,&mode) && mode.dmDisplayFrequency>1)
        return mode.dmDisplayFrequency;
    return 60.0;
}
void StartTiming() {started=Clock::now();}
double EndTiming(bool microseconds,bool print) {
    const double ms=std::chrono::duration<double,std::milli>(Clock::now()-started).count();
    if (print) SpoutLog("Elapsed %.3f ms",ms);
    return microseconds ? ms*1000.0 : ms;
}
}
