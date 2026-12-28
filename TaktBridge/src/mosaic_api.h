// mosaic_api.h - the COM interfaces of Mosaic used by TaktBridge. The declarations are not in the repository: the compiler
// makes them during the build from the type library in the installed Mosaic.exe (build.cmd gives its folder and checks
// that its version is known). They stay in out\obj and must not be committed.
#pragma once
#include <windows.h>
#include <oleauto.h>
#include <string>
// raw_native_types: strings are LPSTR in the process code page (CP_ACP), flags VARIANT_BOOL, no wrapper classes.
// The library defines its own names of common Windows types; the namespace keeps them apart.
#pragma warning(push)
#pragma warning(disable : 4192 4278)   // its _FILETIME is left out; it has methods named as macros of windows.h (GetMessage)
#import "Mosaic.exe" raw_interfaces_only raw_native_types named_guids rename_namespace("MosaicTlb")
#pragma warning(pop)

using MosaicTlb::IXproPlugin;
using MosaicTlb::IXproCompilerEvents;
using MosaicTlb::IXproCompileServices;
using MosaicTlb::IXproProjectEvents;
using MosaicTlb::IXproRegisterCentre;
using MosaicTlb::IXproCompiler;
using MosaicTlb::IXproProjectManager;
using MosaicTlb::IXproTextEditor;
using MosaicTlb::IMxControlPrjMngr;
using MosaicTlb::IXproMessages;
using MosaicTlb::IMosaicCommStateEvent;

using MosaicTlb::IID_IXproPlugin;
using MosaicTlb::IID_IXproCompilerEvents;
using MosaicTlb::IID_IXproCompileServices;
using MosaicTlb::IID_IXproProjectEvents;
using MosaicTlb::IID_IXproRegisterCentre;
using MosaicTlb::IID_IXproCompiler;
using MosaicTlb::IID_IXproProjectManager;
using MosaicTlb::IID_IXproTextEditor;
using MosaicTlb::IID_IMxControlPrjMngr;
using MosaicTlb::IID_IXproMessages;
using MosaicTlb::IID_IMosaicCommStateEvent;

// AdviseInterface takes the IID as a string
inline std::string IidText(REFIID iid) {
    wchar_t w[40] = L"";
    std::string s;
    for (int i = 0, n = StringFromGUID2(iid, w, 40); i + 1 < n; i++) s += (char)w[i];
    return s;
}

// The two interfaces that can control a PLC are used only through these classes. They offer just the methods that the
// Bridge is allowed to call (12.3.1); do not use MosaicTlb::IMosaicPlcControl or MosaicTlb::IXproCpm anywhere else.
template <class T> class RestrictedApi {
public:
    RestrictedApi() = default;
    RestrictedApi(const RestrictedApi&) = delete;
    RestrictedApi& operator=(const RestrictedApi&) = delete;
    void Open(IUnknown* server) { Close(); server->QueryInterface(__uuidof(T), (void**)&p_); }
    void Close() { if (p_) { p_->Release(); p_ = nullptr; } }
    explicit operator bool() const { return p_ != nullptr; }
    const void* Address() const { return p_; }   // for the log
protected:
    T* p_ = nullptr;
};
class PlcControl : public RestrictedApi<MosaicTlb::IMosaicPlcControl> {
public:
    // -1 error, 0 HALT, 1 RUN, 2 no communication
    HRESULT GetConnectionStatus(int* mode) {
        auto value = static_cast<MosaicTlb::tagEnumPlcMode>(*mode);
        HRESULT hr = p_->GetConnectionStatus(&value);
        *mode = static_cast<int>(value);
        return hr;
    }
    HRESULT SetRun(VARIANT_BOOL run) { return p_->SetRun(run); }
    HRESULT GetRun(VARIANT_BOOL* running) { return p_->GetRun(running); }
    // plc.deploy (Bridge 0.7.0): the address Mosaic holds in memory for the Ethernet channel; read only (verified values:
    // local = ipaddr of the .PLC, remote = ipaddr2). Strings are host strings (3.8).
    HRESULT GetEthernetPlcParams(VARIANT_BOOL remote, BYTE* plcAddress, LPSTR* ip, LPSTR* domain, USHORT* port, int* timeout, VARIANT_BOOL* tcp,
                                 VARIANT_BOOL* serLineConverter, VARIANT_BOOL* oneMessagePerPacket, int* repeating) {
        return p_->GetEthernetPlcParams(remote, plcAddress, ip, domain, port, timeout, tcp, serLineConverter, oneMessagePerPacket, repeating);
    }
    HRESULT IsEthernetPlcRemoteChannelSelected() { return p_->IsEthernetPlcRemoteChannelSelected(); }   // S_FALSE = the local channel (X4)
};
class PlcChannel : public RestrictedApi<MosaicTlb::IXproCpm> {
public:
    // The connection kind of the open channel: -1 none (communication off), 2 Ethernet, 3 simulator
    HRESULT GetHowRealised(int* connection) {
        auto value = static_cast<MosaicTlb::tagEnumPlcConnection>(*connection);
        HRESULT hr = p_->GetHowRealised(&value);
        *connection = static_cast<int>(value);
        return hr;
    }
};
