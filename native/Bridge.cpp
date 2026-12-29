// SPDX-License-Identifier: GPL-3.0-or-later
// Only an explicitly identified local receiver may arm this experimental bridge.
#include <wrl/client.h>
#include <d3d11.h>
#include <dxgi.h>
#include <cstring>
#include <memory>
#include <vector>
#include "SpoutDX.h"

using Microsoft::WRL::ComPtr;
using Id = unsigned long long;
static Id id(LUID v) {return (Id(static_cast<unsigned>(v.HighPart))<<32)|v.LowPart;}
static constexpr char target[] = "Nebula Fly LIVE";
enum Result { Ok, MissingReceiver, UnknownAdapter, DeviceMismatch, NameConflict, NativeFailure };
struct Channel {
    HANDLE claim{};
    std::unique_ptr<spoutDX> sender;
    unsigned w{},h{};
    ~Channel(){sender.reset(); if(claim)CloseHandle(claim);}
};

extern "C" __declspec(dllexport) Channel* __cdecl Open33(const char* name, Id expected, unsigned width,
    unsigned height, Id* actual, int* result) {
    if(!actual || !result)return nullptr;
    *actual=0; *result=NativeFailure;
    if(!name || strcmp(name,target)!=0 || (width!=1440 && width!=1920) || height!=1080)return nullptr;
    if(!expected){*result=MissingReceiver;return nullptr;}
    try {
        ComPtr<IDXGIFactory> factory;
        if(FAILED(CreateDXGIFactory(IID_PPV_ARGS(&factory))))return nullptr;
        int index=-1;
        for(UINT i=0;;i++){
            ComPtr<IDXGIAdapter> gpu;
            HRESULT hr=factory->EnumAdapters(i,&gpu);
            if(hr==DXGI_ERROR_NOT_FOUND)break;
            DXGI_ADAPTER_DESC d{};
            if(FAILED(hr)||FAILED(gpu->GetDesc(&d)))return nullptr;
            if(id(d.AdapterLuid)==expected){
                if(index>=0){*result=UnknownAdapter;return nullptr;}
                index=static_cast<int>(i);
            }
        }
        if(index<0){*result=UnknownAdapter;return nullptr;}
        auto p=std::make_unique<Channel>();
        p->claim=CreateMutexW(nullptr,FALSE,L"Local\\NebulaFlyLiveSpoutClaim33");
        if(!p->claim || GetLastError()==ERROR_ALREADY_EXISTS){*result=NameConflict;return nullptr;}
        auto other=OpenFileMappingA(FILE_MAP_READ,FALSE,name);
        if(other || GetLastError()!=ERROR_FILE_NOT_FOUND){
            if(other)CloseHandle(other);
            *result=NameConflict;return nullptr;
        }
        p->sender=std::make_unique<spoutDX>();
        auto& s=*p->sender;
        if(!s.SetAdapter(index) || !s.OpenDirectX11()){*result=DeviceMismatch;return nullptr;}
        ComPtr<IDXGIDevice> dx;
        ComPtr<IDXGIAdapter> used;
        DXGI_ADAPTER_DESC d{};
        auto dev=s.GetDX11Device();
        if(!dev || FAILED(dev->QueryInterface(IID_PPV_ARGS(&dx))) ||
           FAILED(dx->GetAdapter(&used)) || FAILED(used->GetDesc(&d)))return nullptr;
        *actual=id(d.AdapterLuid);
        if(*actual!=expected){*result=DeviceMismatch;return nullptr;}
        if(!s.SetSenderName(name) || strcmp(s.GetName(),name)){*result=NameConflict;return nullptr;}
        // Registration can race another sender. Publish only black until the actual name is known.
        std::vector<unsigned> black(size_t(width)*height,0xff000000U);
        if(!s.SendImage(reinterpret_cast<unsigned char*>(black.data()),width,height,width*4))return nullptr;
        if(strcmp(s.GetName(),name)){*result=NameConflict;return nullptr;}
        p->w=width; p->h=height; *result=Ok;
        return p.release();
    }catch(...){return nullptr;}
}
extern "C" __declspec(dllexport) int __cdecl NebulaSpoutSend(Channel* p,const unsigned char* b,
    unsigned w,unsigned h,unsigned pitch) {
    if(!p || !b || p->w!=w || p->h!=h || pitch!=4*w)return 0;
    try{return !strcmp(p->sender->GetName(),target) && p->sender->SendImage(b,w,h,pitch);}
    catch(...){return 0;}
}
extern "C" __declspec(dllexport) void __cdecl NebulaSpoutClose(Channel* p){delete p;}
