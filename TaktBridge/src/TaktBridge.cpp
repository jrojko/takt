// TaktBridge.dll - thin in-process Mosaic plugin of Takt Automation.
//
// The Bridge only collects facts and applies results. It does not classify builds, hash artifacts or parse the project
// configuration.
// M1:
//   - plugin loader contract: embedded TYPELIB (first coclass = CLSID), DllGetClassObject, no registry;
//   - activation checks (3.1): Mosaic.exe SHA-256, non-elevated process, TaktBridge.json with hostPath;
//   - advise IXproCompilerEvents + IXproProjectEvents via IXproRegisterCentre.AdviseInterface, neutral callbacks (3.2);
//   - synchronous pre-build gate in OnStartCompiling (3.4): host "TaktAutomation.exe hook" in a Job Object
//     (KILL_ON_JOB_CLOSE), UI thread waits with WaitForMultipleObjects (no message pumping), hard timeout,
//     veto via bCanCompile = FALSE, always S_OK;
//   - applies the host result (8.4): veto, SendError messages with file/line, UpdateTextEditorFile(file, FALSE);
//   - instance conflict mutex Local\TaktAutomation.Group.<sha256> (3.7);
//   - memory/string rules (3.8): CP_ACP, CoTaskMemFree only when DidAlloc == 1;
//   - module pinned (GetModuleHandleEx PIN), log %LOCALAPPDATA%\TaktAutomation\logs\bridge-<date>-<pid>.log.
// M2:
//   - pipe \\.\pipe\TaktAutomation.v1.<instanceId>, JSON-RPC 2.0, one message per line, max 1 MiB, 4 connections,
//     DACL for the process user only (ch. 4);
//   - methods hello, instance.status, operation.get/cancel, build.get/list, project.open/select/close, build.start,
//     app.quit (4.4); mutation queue of capacity 1 executed on the UI thread by the dispatcher (3.3, 3.6);
//   - build facts (6.1) for API and GUI builds, last 32 kept in memory; GetCompileMessages once per build (3.5);
//   - phase afterBuild (post-build host) off the UI thread with the same job/deadline as the gate (3.5, 8.4);
//   - modal state tracking without the UI thread (3.9): disabled TMainForm, InternalGetWindowText.
// M4 (bridge_sim.inl, sim_logic.h, sim_win32.h, sim_resources.h):
//   - simulator.status/connect/deploy/run/halt for the simulator of a qualified Mosaic image only (ch. 12.3);
//   - closed dialog list D1-D4, phases and Operation.simulator, long SetRun without any deadline;
//   - projects with online changes enabled: send the whole program, or find out that an online change is not possible
//     and cancel it (method, ifOnlineUnavailable, error OnlineChangeUnavailable). "Force online change" is never clicked;
//   - E_PENDING of project calls while communication is on -> Busy/communicationOn (4.4).
// M5:
//   - GUI build boundary of X-2: facts of an allowed GUI build are recorded inside OnEndCompiling (artifact, .pch,
//     GetCompileMessages, GetProgramCompiledOK); only writerFree is waited for; OnEndCompiling of a vetoed nested start
//     belongs to the nested record (3.4, 3.5);
//   - IPC method editor.reload (4.4). The menu item "approve the project configuration" (7.3.1) was removed in 0.6.0:
//     the action host runs hooks only from configurations below the allowed folders of settings.json (D-093).
//
// Threads: the UI thread owns every COM call and all BuildRecord/ProjectCache data. Pipe threads answer from the
// snapshot (snap_), protected by snapLock_ which is held only while copying (no COM, no pipe I/O, no waits under it).
//
// Build: build.cmd (x86, /MT, Win32/COM only). MB_EMPTY_HASHLIST builds the test variant with an empty built-in
// hash list (acceptance criterion 1.8).
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <objbase.h>
#include <oleauto.h>
#include <bcrypt.h>
#include <rpc.h>
#include <shlobj.h>
#include <sddl.h>
#include <aclapi.h>
#include <stdio.h>
#include <stdarg.h>
#include <string>
#include <vector>
#include <deque>
#include <algorithm>
#include <new>
#include "mosaic_api.h"
#include "minijson.h"
#include "project_logic.h"
#include "sim_win32.h"

#define MB_VERSION_STR "0.8.1"
static const int kProtocolVersion = 1;

// ---------------------------------------------------------------------------------------------
// Built-in list of qualified Mosaic.exe hashes: Mosaic 2026.1(3)
// ---------------------------------------------------------------------------------------------
#ifdef MB_EMPTY_HASHLIST
static const char* const kBuiltinMosaicSha256[] = {nullptr};
static const char* const kBuiltinMosaicVersion[] = {nullptr};
#define MB_VARIANT " (test: empty hash list)"
#else
static const char* const kBuiltinMosaicSha256[] = {"51da6382ec0e86f91f3498d8d139c0f22b9d4ad50310ec38b922ed88e793b966", nullptr};
static const char* const kBuiltinMosaicVersion[] = {"2026.1(3)", nullptr};
#define MB_VARIANT ""
#endif

static const wchar_t kIntro[] = L"[TaktAutomation]";

// JSON-RPC application error codes (4.5)
enum ErrCode {
    E_PARSE = -32700, E_INVALID_REQUEST = -32600, E_METHOD = -32601, E_PARAMS = -32602, E_INTERNAL = -32603,
    E_BUSY = 1001, E_STALE = 1002, E_NOTFOUND = 1003, E_UNSUPPORTED = 1004, E_INTERACTION = 1005, E_GROUPOPEN = 1006,
    E_NOPROJECT = 1007, E_CLOSING = 1008, E_PERMISSION = 1009, E_PROTOCOL = 1010, E_ONLINE = 1011,
    E_PROGRAMNAME = 1012,
};
static const char* ErrName(int code) {
    switch (code) {
    case E_PARSE: return "ParseError"; case E_INVALID_REQUEST: return "InvalidRequest"; case E_METHOD: return "MethodNotFound";
    case E_PARAMS: return "InvalidParams"; case E_INTERNAL: return "InternalError";
    case E_BUSY: return "Busy"; case E_STALE: return "StaleProject"; case E_NOTFOUND: return "NotFound"; case E_UNSUPPORTED: return "Unsupported";
    case E_INTERACTION: return "InteractionRequired"; case E_GROUPOPEN: return "GroupOpen"; case E_NOPROJECT: return "NoProject";
    case E_CLOSING: return "Closing"; case E_PERMISSION: return "PermissionDenied"; case E_PROTOCOL: return "ProtocolMismatch";
    case E_ONLINE: return "OnlineChangeUnavailable";
    case E_PROGRAMNAME: return "ProgramNameMismatch";
    }
    return "Error";
}

// ---------------------------------------------------------------------------------------------
// Globals, time, strings
// ---------------------------------------------------------------------------------------------
static HMODULE g_module;
static CRITICAL_SECTION g_logLock;
static LARGE_INTEGER g_freq, g_t0;
static LONG g_objects;
static wchar_t g_logPath[MAX_PATH * 2];

struct Lock {
    CRITICAL_SECTION* c;
    explicit Lock(CRITICAL_SECTION* cs) : c(cs) { EnterCriticalSection(c); }
    ~Lock() { LeaveCriticalSection(c); }
    Lock(const Lock&) = delete;
    Lock& operator=(const Lock&) = delete;
};

static double Ms() { LARGE_INTEGER n; QueryPerformanceCounter(&n); return (n.QuadPart - g_t0.QuadPart) * 1000.0 / g_freq.QuadPart; }

static std::wstring Wide(const std::string& a, UINT cp) {
    if (a.empty()) return L"";
    int n = MultiByteToWideChar(cp, 0, a.data(), (int)a.size(), nullptr, 0);
    std::wstring w(n, 0);
    MultiByteToWideChar(cp, 0, a.data(), (int)a.size(), &w[0], n);
    return w;
}
static std::string Narrow(const std::wstring& w, UINT cp, bool* lossy = nullptr) {
    if (lossy) *lossy = false;
    if (w.empty()) return "";
    BOOL usedDefault = FALSE;
    DWORD flags = (cp == CP_UTF8) ? 0 : WC_NO_BEST_FIT_CHARS;
    BOOL* pud = (cp == CP_UTF8) ? nullptr : &usedDefault;
    int n = WideCharToMultiByte(cp, flags, w.data(), (int)w.size(), nullptr, 0, nullptr, pud);
    std::string a(n, 0);
    WideCharToMultiByte(cp, flags, w.data(), (int)w.size(), &a[0], n, nullptr, pud);
    if (lossy) *lossy = usedDefault != FALSE;
    return a;
}
static std::string U8(const std::wstring& w) { return Narrow(w, CP_UTF8); }
static std::wstring FromU8(const std::string& s) { return Wide(s, CP_UTF8); }
static std::wstring TrW(const char* text, std::initializer_list<std::wstring> values = {}) {
    return i18n::Format<std::wstring>(FromU8(i18n::Find(text)), values);
}
static LPSTR CoStr(const std::string& s) {
    LPSTR p = (LPSTR)CoTaskMemAlloc(s.size() + 1);
    if (p) memcpy(p, s.c_str(), s.size() + 1);
    return p;
}
static std::wstring StripSlash(std::wstring s) { while (s.size() > 3 && (s.back() == L'\\' || s.back() == L'/')) s.pop_back(); return s; }
static std::wstring DirName(const std::wstring& p) { size_t k = p.find_last_of(L"\\/"); return k == std::wstring::npos ? L"" : p.substr(0, k); }

static std::string IsoFromSystemTime(const SYSTEMTIME& st) {
    char b[40];
    sprintf_s(b, "%04d-%02d-%02dT%02d:%02d:%02d.%03dZ", st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond, st.wMilliseconds);
    return b;
}
static std::string NowIso() { SYSTEMTIME st; GetSystemTime(&st); return IsoFromSystemTime(st); }
static std::string HrHex(HRESULT hr) { char b[16]; sprintf_s(b, "0x%08lX", (unsigned long)hr); return b; }

static void Log(const char* fmt, ...) {
    char body[4096];
    va_list ap; va_start(ap, fmt); _vsnprintf_s(body, sizeof(body), _TRUNCATE, fmt, ap); va_end(ap);
    SYSTEMTIME st; GetLocalTime(&st);
    char line[4400];
    int n = _snprintf_s(line, sizeof(line), _TRUNCATE, "%04d-%02d-%02d %02d:%02d:%02d.%03d +%10.3fms tid=%5lu %s\r\n",
                        st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond, st.wMilliseconds, Ms(),
                        GetCurrentThreadId(), body);
    if (n < 0) n = (int)strlen(line);
    EnterCriticalSection(&g_logLock);
    if (g_logPath[0]) {
        HANDLE h = CreateFileW(g_logPath, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS, 0, nullptr);
        if (h != INVALID_HANDLE_VALUE) { DWORD w; WriteFile(h, line, (DWORD)n, &w, nullptr); CloseHandle(h); }
    }
    LeaveCriticalSection(&g_logLock);
}

static std::wstring LocalAppDataDir() {
    PWSTR p = nullptr;
    std::wstring r;
    if (SUCCEEDED(SHGetKnownFolderPath(FOLDERID_LocalAppData, 0, nullptr, &p)) && p) r = p;
    if (p) CoTaskMemFree(p);
    return r;
}

// Log directory, file bridge-<yyyymmdd>-<pid>.log; keep the newest 20 bridge logs.
static void InitLog() {
    std::wstring base = LocalAppDataDir();
    if (base.empty()) return;
    std::wstring dir = base + L"\\TaktAutomation";
    CreateDirectoryW(dir.c_str(), nullptr);
    dir += L"\\logs";
    CreateDirectoryW(dir.c_str(), nullptr);
    SYSTEMTIME st; GetLocalTime(&st);
    swprintf_s(g_logPath, L"%s\\bridge-%04d%02d%02d-%lu.log", dir.c_str(), st.wYear, st.wMonth, st.wDay, GetCurrentProcessId());
    // retention
    struct F { std::wstring name; ULONGLONG mt; };
    std::vector<F> files;
    WIN32_FIND_DATAW fd;
    HANDLE f = FindFirstFileW((dir + L"\\bridge-*.log").c_str(), &fd);
    if (f != INVALID_HANDLE_VALUE) {
        do {
            files.push_back({fd.cFileName, ((ULONGLONG)fd.ftLastWriteTime.dwHighDateTime << 32) | fd.ftLastWriteTime.dwLowDateTime});
        } while (FindNextFileW(f, &fd));
        FindClose(f);
    }
    if (files.size() > 19) {
        std::sort(files.begin(), files.end(), [](const F& a, const F& b) { return a.mt > b.mt; });
        for (size_t i = 19; i < files.size(); i++) DeleteFileW((dir + L"\\" + files[i].name).c_str());
    }
}

// ---------------------------------------------------------------------------------------------
// Hashing, files, misc Win32
// ---------------------------------------------------------------------------------------------
static std::string HexBytes(const BYTE* d, size_t n) {
    static const char* hx = "0123456789abcdef";
    std::string s; s.reserve(n * 2);
    for (size_t i = 0; i < n; i++) { s += hx[d[i] >> 4]; s += hx[d[i] & 15]; }
    return s;
}
static bool Sha256(const void* data, size_t len, std::string& out, HANDLE file = INVALID_HANDLE_VALUE) {
    BCRYPT_ALG_HANDLE alg = nullptr; BCRYPT_HASH_HANDLE h = nullptr; bool ok = false;
    if (BCryptOpenAlgorithmProvider(&alg, BCRYPT_SHA256_ALGORITHM, nullptr, 0) != 0) return false;
    if (BCryptCreateHash(alg, &h, nullptr, 0, nullptr, 0, 0) == 0) {
        ok = true;
        if (file != INVALID_HANDLE_VALUE) {
            std::vector<BYTE> buf(1 << 16); DWORD r = 0;
            while (ok) {
                if (!ReadFile(file, buf.data(), (DWORD)buf.size(), &r, nullptr)) { ok = false; break; }
                if (!r) break;
                ok = BCryptHashData(h, buf.data(), r, 0) == 0;
            }
        } else if (len) {
            ok = BCryptHashData(h, (PUCHAR)data, (ULONG)len, 0) == 0;
        }
        BYTE dig[32];
        if (ok && BCryptFinishHash(h, dig, 32, 0) == 0) out = HexBytes(dig, 32); else ok = false;
        BCryptDestroyHash(h);
    }
    BCryptCloseAlgorithmProvider(alg, 0);
    return ok;
}
static bool Sha256File(const std::wstring& path, std::string& out) {
    HANDLE f = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, FILE_FLAG_SEQUENTIAL_SCAN, nullptr);
    if (f == INVALID_HANDLE_VALUE) return false;
    bool ok = Sha256(nullptr, 0, out, f);
    CloseHandle(f);
    return ok;
}
static bool ReadFileBytes(const std::wstring& path, std::string& out, size_t maxBytes) {
    HANDLE f = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
    if (f == INVALID_HANDLE_VALUE) return false;
    LARGE_INTEGER sz; bool ok = GetFileSizeEx(f, &sz) && sz.QuadPart <= (LONGLONG)maxBytes;
    if (ok) {
        out.resize((size_t)sz.QuadPart);
        DWORD r = 0;
        ok = sz.QuadPart == 0 || (ReadFile(f, &out[0], (DWORD)sz.QuadPart, &r, nullptr) && r == (DWORD)sz.QuadPart);
    }
    CloseHandle(f);
    return ok;
}
static bool WriteFileAtomic(const std::wstring& path, const std::string& data) {
    std::wstring tmp = path + L".tmp";
    HANDLE f = CreateFileW(tmp.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, 0, nullptr);
    if (f == INVALID_HANDLE_VALUE) return false;
    DWORD w = 0;
    bool ok = WriteFile(f, data.data(), (DWORD)data.size(), &w, nullptr) && w == data.size();
    CloseHandle(f);
    return ok && MoveFileExW(tmp.c_str(), path.c_str(), MOVEFILE_REPLACE_EXISTING);
}
static bool IsAbsolutePath(const std::wstring& p) {
    return (p.size() >= 3 && iswalpha(p[0]) && p[1] == L':' && (p[2] == L'\\' || p[2] == L'/')) ||
           (p.size() >= 2 && p[0] == L'\\' && p[1] == L'\\');
}
static bool FileExists(const std::wstring& p) {
    DWORD a = GetFileAttributesW(p.c_str());
    return a != INVALID_FILE_ATTRIBUTES && !(a & FILE_ATTRIBUTE_DIRECTORY);
}
static void DeleteTree(const std::wstring& dir, int depth = 0) {
    if (dir.size() < 4 || depth > 4) return;
    WIN32_FIND_DATAW fd;
    HANDLE f = FindFirstFileW((dir + L"\\*").c_str(), &fd);
    if (f != INVALID_HANDLE_VALUE) {
        do {
            std::wstring n = fd.cFileName;
            if (n == L"." || n == L"..") continue;
            std::wstring p = dir + L"\\" + n;
            if ((fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) && !(fd.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT)) DeleteTree(p, depth + 1);
            else if (fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) RemoveDirectoryW(p.c_str());
            else DeleteFileW(p.c_str());
        } while (FindNextFileW(f, &fd));
        FindClose(f);
    }
    RemoveDirectoryW(dir.c_str());
}
static std::string NewUuid() {
    UUID u; UuidCreate(&u);
    RPC_CSTR s = nullptr; std::string r;
    if (UuidToStringA(&u, &s) == RPC_S_OK && s) { r = (char*)s; RpcStringFreeA(&s); }
    return r;
}
static bool ProcessElevated() {
    HANDLE tok = nullptr; TOKEN_ELEVATION el = {}; DWORD n = 0; bool r = false;
    if (OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &tok)) {
        if (GetTokenInformation(tok, TokenElevation, &el, sizeof(el), &n)) r = el.TokenIsElevated != 0;
        CloseHandle(tok);
    }
    return r;
}
// String SID of the process user (pipe DACL, 4.1).
static std::wstring ProcessUserSid() {
    HANDLE tok = nullptr; std::wstring r;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &tok)) return r;
    DWORD n = 0;
    GetTokenInformation(tok, TokenUser, nullptr, 0, &n);
    std::vector<BYTE> buf(n ? n : 1);
    if (n && GetTokenInformation(tok, TokenUser, buf.data(), n, &n)) {
        LPWSTR s = nullptr;
        if (ConvertSidToStringSidW(((TOKEN_USER*)buf.data())->User.Sid, &s) && s) { r = s; LocalFree(s); }
    }
    CloseHandle(tok);
    return r;
}
// Canonical group path for the conflict mutex (3.7): full path, long form, invariant upper case; hashed as UTF-8.
static std::wstring CanonicalPath(const std::wstring& p) {
    wchar_t full[2048]; DWORD n = GetFullPathNameW(p.c_str(), 2048, full, nullptr);
    std::wstring r = (n && n < 2048) ? std::wstring(full, n) : p;
    wchar_t lng[2048]; n = GetLongPathNameW(r.c_str(), lng, 2048);
    if (n && n < 2048) r.assign(lng, n);
    if (!r.empty()) {
        int m = LCMapStringEx(LOCALE_NAME_INVARIANT, LCMAP_UPPERCASE, r.c_str(), (int)r.size(), nullptr, 0, nullptr, nullptr, 0);
        if (m > 0) {
            std::wstring u(m, 0);
            LCMapStringEx(LOCALE_NAME_INVARIANT, LCMAP_UPPERCASE, r.c_str(), (int)r.size(), &u[0], m, nullptr, nullptr, 0);
            r = u;
        }
    }
    return r;
}
static bool SameName(const std::wstring& a, const std::wstring& b) {
    return CompareStringOrdinal(a.c_str(), (int)a.size(), b.c_str(), (int)b.size(), TRUE) == CSTR_EQUAL;
}

// Host strings (3.8): copy, then CoTaskMemFree only when DidAlloc == 1; otherwise count unfreed bytes.
static size_t g_leakedBytes;
static const size_t kLeakLimit = 4u * 1024 * 1024;
static std::string TakeHostString(LPSTR p) {
    if (!p) return "";
    std::string s = p;
    IMalloc* m = nullptr;
    int da = -1;
    if (SUCCEEDED(CoGetMalloc(1, &m)) && m) { da = m->DidAlloc(p); m->Release(); }
    if (da == 1) CoTaskMemFree(p);
    else {
        g_leakedBytes += s.size() + 1;
        Log("warning: host string not freed (DidAlloc=%d), unfreed total %zu B", da, g_leakedBytes);
    }
    return s;
}

struct FileState { bool exists = false, measured = false; ULONGLONG size = 0, mtime = 0; int writerFree = -1; };
static FileState GetFileState(const std::wstring& path, bool checkWriter) {
    FileState s;
    s.measured = true;
    WIN32_FILE_ATTRIBUTE_DATA fa;
    if (path.empty() || !GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &fa)) { if (checkWriter) s.writerFree = 0; return s; }
    s.exists = true;
    s.size = ((ULONGLONG)fa.nFileSizeHigh << 32) | fa.nFileSizeLow;
    s.mtime = ((ULONGLONG)fa.ftLastWriteTime.dwHighDateTime << 32) | fa.ftLastWriteTime.dwLowDateTime;
    if (checkWriter) {
        // writerFree (3.5): opening with read-only sharing succeeds only when nobody has the file open for writing
        HANDLE h = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
        s.writerFree = h != INVALID_HANDLE_VALUE;
        if (h != INVALID_HANDLE_VALUE) {
            // size and time as of the moment when nobody can write (a writer may have finished after the query above)
            BY_HANDLE_FILE_INFORMATION bi;
            if (GetFileInformationByHandle(h, &bi)) {
                s.size = ((ULONGLONG)bi.nFileSizeHigh << 32) | bi.nFileSizeLow;
                s.mtime = ((ULONGLONG)bi.ftLastWriteTime.dwHighDateTime << 32) | bi.ftLastWriteTime.dwLowDateTime;
            }
            CloseHandle(h);
        }
    }
    return s;
}
// State of <project>.pch (3.5, Z-59). A directory in its place is not a written .pch. The content is not read.
static FileState GetPchState(const std::wstring& path) {
    DWORD a = path.empty() ? INVALID_FILE_ATTRIBUTES : GetFileAttributesW(path.c_str());
    if (a != INVALID_FILE_ATTRIBUTES && (a & FILE_ATTRIBUTE_DIRECTORY)) { FileState s; s.measured = true; return s; }
    return GetFileState(path, false);
}
static std::string FileStateText(const FileState& s) {
    if (!s.exists) return "{exists:false}";
    char b[128];
    sprintf_s(b, "{exists:true,size:%llu,mtime:%llu%s}", s.size, s.mtime,
              s.writerFree < 0 ? "" : (s.writerFree ? ",writerFree:true" : ",writerFree:false"));
    return b;
}
// ---------------------------------------------------------------------------------------------
// Windows of the UI thread (3.3 main window, 3.9 modal state). Safe from any thread: no messages are sent.
// ---------------------------------------------------------------------------------------------
static BOOL CALLBACK EnumThreadCb(HWND h, LPARAM l) { ((std::vector<HWND>*)l)->push_back(h); return TRUE; }
static std::wstring ClassOf(HWND h) { wchar_t b[256]; int n = GetClassNameW(h, b, 256); return n > 0 ? std::wstring(b, n) : L""; }
static std::wstring TextOf(HWND h) { wchar_t b[512]; int n = InternalGetWindowText(h, b, 512); return n > 0 ? std::wstring(b, n) : L""; }
static std::vector<HWND> ThreadWindows(DWORD tid) { std::vector<HWND> v; if (tid) EnumThreadWindows(tid, EnumThreadCb, (LPARAM)&v); return v; }
static HWND FindMainWindow(DWORD tid) {
    for (HWND h : ThreadWindows(tid)) if (ClassOf(h) == L"TMainForm") return h;
    return nullptr;
}

// Texts of the windowed children of a dialog (class + text, reading order), read with InternalGetWindowText: no message is
// sent. VCL TLabel has no window, so its text is not among them. At most kMaxDialogTexts entries of 1023 characters.
struct DialogText { std::string cls, text; };
static const size_t kMaxDialogTexts = 32;
static BOOL CALLBACK EnumDialogChildCb(HWND h, LPARAM l) { ((std::vector<HWND>*)l)->push_back(h); return TRUE; }
static std::vector<DialogText> ReadDialogTexts(HWND dialog) {
    struct Item { LONG top, left; DialogText t; };
    std::vector<HWND> kids;
    if (dialog) EnumChildWindows(dialog, EnumDialogChildCb, (LPARAM)&kids);
    std::vector<Item> items;
    for (HWND h : kids) {
        if (!IsWindowVisible(h)) continue;
        wchar_t c[256] = L"", t[1024] = L"";
        int nc = GetClassNameW(h, c, 256), nt = InternalGetWindowText(h, t, 1024);
        if (nt <= 0) continue;
        RECT r = {};
        GetWindowRect(h, &r);
        items.push_back({r.top, r.left, {U8(std::wstring(c, nc > 0 ? nc : 0)), U8(std::wstring(t, nt))}});
    }
    std::stable_sort(items.begin(), items.end(), [](const Item& a, const Item& b) { return a.top != b.top ? a.top < b.top : a.left < b.left; });
    std::vector<DialogText> out;
    for (auto& i : items) { if (out.size() == kMaxDialogTexts) break; out.push_back(i.t); }
    return out;
}

struct ModalInfo { bool modal = false, has = false; HWND hwnd = nullptr; std::string cls, caption; std::vector<DialogText> texts; };
static ModalInfo ComputeModal(DWORD tid) {
    ModalInfo m;
    std::vector<HWND> v = ThreadWindows(tid);
    HWND main = nullptr;
    for (HWND h : v) if (ClassOf(h) == L"TMainForm") { main = h; break; }
    if (!main) return m;
    if (IsWindowEnabled(main)) {
        // A dialog owned by another window of the thread disables only its owner (e.g. MessageBox "Chyba" owned by the
        // hidden TMxPrjMngrForm while a project is opened): the main window stays enabled, Mosaic still waits.
        for (HWND h : v) {
            if (h == main || !IsWindowVisible(h) || !IsWindowEnabled(h) || (GetWindowLongW(h, GWL_STYLE) & WS_CAPTION) != WS_CAPTION) continue;
            HWND owner = GetWindow(h, GW_OWNER);
            if (!owner || owner == h || IsWindowEnabled(owner) || GetWindowThreadProcessId(owner, nullptr) != tid) continue;
            // progress windows that disable their owner are no interaction: the build window "Překlad" (TCompilerForm)
            std::wstring cls = ClassOf(h);
            if (cls == L"TCompilerForm" || sim::IsTransientClass(cls)) continue;
            m.modal = m.has = true;
            m.hwnd = h;
            m.cls = U8(ClassOf(h));
            m.caption = U8(TextOf(h));
            m.texts = ReadDialogTexts(h);
            return m;
        }
        return m;
    }
    m.modal = true;
    // Which window is the dialog: a visible, enabled window of the UI thread other than the main window. A non-modal
    // notification (TNewUpdatesNotifyForm, a captionless popup) can appear together with the dialog, be higher in the
    // z-order and even be the active window, so candidates are ranked: active window with a title bar, any window with
    // a title bar (z-order), then the same without the title-bar condition. Only thread state is read, no message is sent.
    auto candidate = [&](HWND h) { return h && h != main && IsWindowVisible(h) && IsWindowEnabled(h) &&
                                          GetWindowThreadProcessId(h, nullptr) == tid && ClassOf(h) != L"TApplication" &&
                                          ClassOf(h) != L"TCompilerForm"; };   // build progress, not an interaction
    auto titled = [](HWND h) { return (GetWindowLongW(h, GWL_STYLE) & WS_CAPTION) == WS_CAPTION; };
    GUITHREADINFO gti{ sizeof(gti) };
    HWND active = GetGUIThreadInfo(tid, &gti) && candidate(gti.hwndActive) ? gti.hwndActive : nullptr;
    HWND pick = nullptr;
    if (active && titled(active)) pick = active;
    for (HWND h : v) if (!pick && candidate(h) && titled(h)) pick = h;
    if (!pick) pick = active;
    for (HWND h : v) if (!pick && candidate(h)) pick = h;
    // a winner without a title bar is a transient state (e.g. TMxModalCatcherForm): modal, but no interaction (X-4)
    if (pick && titled(pick)) {
        m.has = true;
        m.hwnd = pick;
        m.cls = U8(ClassOf(pick));
        m.caption = U8(TextOf(pick));
        m.texts = ReadDialogTexts(pick);
    }
    return m;
}

static void WriteInteraction(minijson::Writer& w, const char* key, bool has, const std::string& cls, const std::string& caption,
                             const std::vector<DialogText>& texts) {
    if (!has) { w.null(key); return; }
    w.obj(key).s("windowClass", cls).s("caption", caption).arr("texts");
    for (auto& t : texts) w.obj().s("windowClass", t.cls).s("text", t.text).end();
    w.endArr().end();
}

// ---------------------------------------------------------------------------------------------
// Bridge configuration TaktBridge.json (next to the DLL)
// ---------------------------------------------------------------------------------------------
struct BridgeConfig {
    bool valid = false;
    std::string error;
    std::wstring hostPath;
    std::vector<std::string> accepted;
    DWORD gateHardTimeoutMs = 300000;
};
// Language of the texts for the user; the same rule as in TaktAutomation (Texts.cs).
static void ChooseLanguage() {
    char variable[16] = "";
    DWORD n = GetEnvironmentVariableA("TAKT_AUTOMATION_LANGUAGE", variable, (DWORD)sizeof variable);
    if (n >= sizeof variable) variable[0] = 0;
    std::string text, setting;
    minijson::Value v;
    if (ReadFileBytes(LocalAppDataDir() + L"\\TaktAutomation\\settings.json", text, 1024 * 1024) &&
        minijson::Parser::Parse(text, v) && v.isObject()) setting = v.getString("language");
    i18n::Czech() = i18n::ChooseCzech(variable, setting, GetUserDefaultUILanguage());
    Log("language=%s", i18n::Czech() ? "cs" : "en");
}

static BridgeConfig LoadBridgeConfig(const std::wstring& path) {
    BridgeConfig c;
    std::string text;
    if (!ReadFileBytes(path, text, 64 * 1024)) { c.error = "TaktBridge.json missing or unreadable"; return c; }
    minijson::Value v;
    if (!minijson::Parser::Parse(text, v) || !v.isObject()) { c.error = "TaktBridge.json is not valid JSON"; return c; }
    if (v.getNumber("schemaVersion", 0) != 1) { c.error = "TaktBridge.json: schemaVersion must be 1"; return c; }
    if (const minijson::Value* a = v.get("acceptedMosaicSha256")) {
        if (!a->isArray()) { c.error = "TaktBridge.json: acceptedMosaicSha256 must be an array"; return c; }
        for (auto& x : a->arr) {
            if (!x.isString()) continue;
            std::string h = x.str;
            for (auto& ch : h) ch = (char)tolower((unsigned char)ch);
            c.accepted.push_back(h);
        }
    }
    double t = v.getNumber("gateHardTimeoutMs", 300000);
    if (t < 1000 || t > 3600000) { c.error = "TaktBridge.json: gateHardTimeoutMs out of range 1000..3600000"; return c; }
    c.gateHardTimeoutMs = (DWORD)t;
    std::wstring hp = FromU8(v.getString("hostPath"));
    if (hp.empty() || hp.find(L'"') != std::wstring::npos) { c.error = "TaktBridge.json: hostPath missing or invalid"; return c; }
    wchar_t full[2048]; DWORD n = GetFullPathNameW(hp.c_str(), 2048, full, nullptr);
    if (!n || n >= 2048 || !IsAbsolutePath(hp)) { c.error = "TaktBridge.json: hostPath must be an absolute path"; return c; }
    if (!FileExists(full)) { c.error = "TaktBridge.json: hostPath does not exist"; c.hostPath = full; return c; }
    c.hostPath = full;
    c.valid = true;
    return c;
}

// ---------------------------------------------------------------------------------------------
// Host process in a Job Object (gate 3.4 steps 8-11, post-build 3.5). Waits without pumping messages.
// ---------------------------------------------------------------------------------------------
enum class HostWait { Exited, Timeout, Cancelled, StartFailed };
struct HostRun { HostWait wait = HostWait::StartFailed; DWORD exitCode = (DWORD)-1, error = 0; double spawnMs = 0, totalMs = 0; };

static HostRun RunHostProcess(const std::wstring& hostPath, const std::wstring& args, const std::wstring& dir,
                              DWORD deadlineMs, const HANDLE* cancels, int nCancels) {
    HostRun r;
    double th = Ms();
    std::wstring cmd = L"\"" + hostPath + L"\" " + args;
    std::vector<wchar_t> cmdBuf(cmd.begin(), cmd.end());
    cmdBuf.push_back(0);
    STARTUPINFOW si = {}; si.cb = sizeof(si);
    PROCESS_INFORMATION pi = {};
    if (!CreateProcessW(hostPath.c_str(), cmdBuf.data(), nullptr, nullptr, FALSE, CREATE_SUSPENDED | CREATE_NO_WINDOW,
                        nullptr, dir.c_str(), &si, &pi)) {
        r.error = GetLastError();
        r.totalMs = Ms() - th;
        return r;
    }
    HANDLE job = CreateJobObjectW(nullptr, nullptr);
    bool jobOk = false;
    if (job) {
        JOBOBJECT_EXTENDED_LIMIT_INFORMATION li = {};
        li.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
        jobOk = SetInformationJobObject(job, JobObjectExtendedLimitInformation, &li, sizeof(li)) &&
                AssignProcessToJobObject(job, pi.hProcess);
    }
    if (!jobOk) {
        r.error = GetLastError();
        TerminateProcess(pi.hProcess, 1);
        WaitForSingleObject(pi.hProcess, 5000);
        CloseHandle(pi.hThread); CloseHandle(pi.hProcess);
        if (job) CloseHandle(job);
        Log("job object setup failed err=%lu", r.error);
        r.totalMs = Ms() - th;
        return r;
    }
    ResumeThread(pi.hThread);
    CloseHandle(pi.hThread);
    r.spawnMs = Ms() - th;
    HANDLE hs[4] = {pi.hProcess, nullptr, nullptr, nullptr};
    int n = 1;
    for (int i = 0; i < nCancels && n < 4; i++) if (cancels[i]) hs[n++] = cancels[i];
    DWORD elapsed = (DWORD)(Ms() - th);
    DWORD remaining = elapsed >= deadlineMs ? 0 : deadlineMs - elapsed;
    DWORD wr = WaitForMultipleObjects(n, hs, FALSE, remaining);
    if (wr == WAIT_OBJECT_0) { GetExitCodeProcess(pi.hProcess, &r.exitCode); r.wait = HostWait::Exited; }
    else if (wr == WAIT_TIMEOUT) r.wait = HostWait::Timeout;
    else r.wait = HostWait::Cancelled;
    // always terminate and close the job (kills processes left behind by tools)
    TerminateJobObject(job, 1);
    CloseHandle(job);
    CloseHandle(pi.hProcess);
    r.totalMs = Ms() - th;
    return r;
}

static std::wstring PhaseTempDir(const std::string& buildId) {
    wchar_t tmp[MAX_PATH + 1];
    DWORD tn = GetTempPathW(MAX_PATH + 1, tmp);
    std::wstring dir = std::wstring(tmp, tn) + L"TaktAutomation";
    CreateDirectoryW(dir.c_str(), nullptr);
    dir += L"\\" + FromU8(buildId);
    CreateDirectoryW(dir.c_str(), nullptr);
    return dir;
}

// ---------------------------------------------------------------------------------------------
// Build records (facts 6.1), operations (4.3), snapshot
// ---------------------------------------------------------------------------------------------
struct Message { bool isError = true; std::wstring file; std::wstring text; int line = 0, col = 0; };

struct FrontendInput { std::wstring path; bool compiled = false, keptOnly = false; };   // keptOnly: asked only through CompileString

struct BuildRecord {
    std::string buildId, origin = "gui", mode, operationId, startedAt, endedAt, phase = "gate";
    std::wstring groupPath, groupDir, projectName, projectDir;
    int epochAtStart = 0, epochAtEnd = 0;
    bool gateRan = false;
    std::string decision = "allow", reason = "ok";
    long hostExitCode = -1;            // exit code of the gate host; meaningful only when hostExitKnown
    bool hostExitKnown = false;
    std::string gateResultJson;        // compact JSON of the host result, unchanged (6.1)
    std::vector<FrontendInput> frontendSources; // first file carries the project's xPRO
    std::string frontendXpro;           // Windows-1250 snapshot for this build only
    double gateMs = 0, hostMs = 0, applyMs = 0;
    bool cbStart = false, cbLink = false, cbEnd = false;
    bool compileRan = false;
    HRESULT compileHr = S_OK;
    int warnings = 0, errors = 0;
    std::wstring artifactPath;
    FileState before, after;
    int attempts = 0;
    std::wstring pchPath;              // <project>.pch (Z-59)
    FileState pchBefore, pchAfter;     // pchAfter is measured only for an allowed GUI build
    int programCompiledOk = -1;        // GetProgramCompiledOK in OnEndCompiling of an allowed GUI build; -1 = null
    long codeBytes = -1;               // "Kód" in the result of the compile window at OnEndCompiling; -1 = null
    bool msgCollected = false, msgAvailable = false, msgTruncated = false;
    std::string msgRaw;                // UTF-8
    bool postRan = false, postExitKnown = false;
    long postExitCode = -1;
    std::string postResultJson, postError;
    std::wstring tempDir;
    int messagesSent = 0, reloads = 0;
};

struct OpRec {
    std::string id, kind, state = "queued", result, buildId, acceptedAt, startedAt, completedAt;
    int errCode = 0;
    std::string errMsg, errReason;
    std::vector<std::string> errReasons;    // error.reasons of OnlineChangeUnavailable
    bool hasInteraction = false;
    std::string interClass, interCaption;
    std::vector<DialogText> interTexts;
    ULONGLONG acceptedTick = 0;
    // parameters
    std::wstring groupPath, projectName;
    std::vector<std::wstring> changed;
    bool fullBuild = false;                 // build.start mode "full": the menu command "Přeložit vše" (Program_BuildAll)
    // simulator operations (12.3)
    int restart = -1;                       // sim::Restart
    bool runAfter = true;
    int method = -1;                        // simulator.deploy: 0 standard, 1 online (Z-70)
    int ifOnlineUnavailable = -1;           // method online: 0 fail, 1 standard
    int ifProgramNameDiffers = 0;           // X-6: D5 "program names verification": 0 fail (answer No), 1 replace (Yes)
    std::wstring artifactPath;
    ULONGLONG artifactSize = 0, artifactMtime = 0;
    std::string simJson;                    // Operation.simulator, published by the UI and watcher threads
    std::string targetIp;                   // plc.deploy: the physical target the client checked against its allow-list
    int targetPort = 0;
};
// plc.deploy (Bridge 0.7.0) is a simulator-like operation against a physical PLC: same sequence, same Operation.simulator
static bool IsPhysicalKind(const std::string& k) { return k.rfind("plc.", 0) == 0; }
static bool IsSimKind(const std::string& k) { return k.rfind("simulator.", 0) == 0 || IsPhysicalKind(k); }

struct SimStatusSnapshot {
    std::string communication = "unknown", statusAt;
    bool hasStatus = false, hasRun = false, run = false;
    int connectionStatus = 0;
};
struct LastDeploy {
    bool valid = false;
    std::string buildId, operationId, restart, completedAt;
    int epoch = 0;
};

enum class BState { Inactive, Active, Closing };

struct ProjectCache {
    bool open = false;
    std::wstring groupPath, groupDir, projectName, projectDir, projectFile;  // dirs without trailing backslash
    int epoch = 0;
};

struct PostDone {
    std::string buildId;
    bool exitKnown = false;
    long exitCode = -1;
    std::string resultJson, error;
    std::vector<Message> msgs;
};

// Everything the pipe threads may read or change; guarded by snapLock_ (held only while copying).
struct Snapshot {
    bool closing = false;
    ProjectCache project;
    bool conflict = false;
    std::deque<OpRec> ops;                                 // last 32 operations
    std::string pendingOpId, activeOpId;                   // queue of capacity 1 + running mutation
    std::deque<std::pair<std::string, std::string>> facts; // buildId -> facts JSON, last 32
    std::string activeBuildId, activeBuildPhase;
    bool postBuildRunning = false;
    std::deque<PostDone> postDone;                         // results of finished post-build hosts for the UI thread
    // simulator (M4)
    SimStatusSnapshot simStatus;
    LastDeploy deploy;
    int buildsSinceDeploy = 0;
    std::string simActiveOp, simInterClass, simInterCaption;
    std::vector<DialogText> simInterTexts;
    bool simInterHas = false;
};

class Bridge;
static Bridge* g_bridge;
static const UINT WM_MB_DISPATCH = WM_APP + 0x4D42;
static const UINT WM_MB_POSTBUILD = WM_APP + 0x4D43;
static const UINT WM_MB_FINALIZE = WM_APP + 0x4D45;
static const int kFinalizeMaxAttempts = 51;   // 1 in OnEndCompiling + at most 50 waits of 200 ms for writerFree (3.5)
static const UINT_PTR kTimerMutation = 1, kTimerFinalize = 2, kTimerPostApply = 3, kTimerSimStatus = 4, kTimerSimConnect = 5;
static const int kPipeInstances = 4;
static const size_t kMaxMessage = 1024 * 1024;
static const size_t kMaxCompilerMessages = 256 * 1024;

// ---------------------------------------------------------------------------------------------
// The plugin object
// ---------------------------------------------------------------------------------------------
class Bridge : public IXproPlugin, public IXproCompilerEvents, public IXproProjectEvents, public IMosaicCommStateEvent {
    LONG ref_ = 1;
    BState state_ = BState::Inactive;
    std::string inactiveReason_ = "not installed";
    DWORD uiTid_ = 0;
    std::string instanceId_, mosaicSha256_, mosaicVersion_, instanceInfoJson_;
    bool qualified_ = false;
    BridgeConfig cfg_;
    std::string descAcp_ = "Takt Bridge " MB_VERSION_STR;
    IUnknown* server_ = nullptr;
    IXproRegisterCentre* centre_ = nullptr;
    IXproCompiler* compiler_ = nullptr;
    IXproProjectManager* pm_ = nullptr;
    IMxControlPrjMngr* mx_ = nullptr;
    IXproTextEditor* te_ = nullptr;
    IXproMessages* messages_ = nullptr;
    std::deque<std::string> nestedEnds_;  // vetoed nested starts whose OnEndCompiling has not arrived yet (3.4/1)
    DWORD cookies_[2] = {};
    int nCookies_ = 0;
    HWND hwnd_ = nullptr;             // dispatcher (message-only window, 3.1 step 7)
    HANDLE cancel_ = nullptr;         // closing: cancels a running gate / post-build (manual reset)
    HANDLE gateCancel_ = nullptr;     // operation.cancel of the running gate (manual reset, reset at each gate)
    int uiDepth_ = 0;
    bool building_ = false;           // from OnStartCompiling (allowed) to the end of phase finalizing (3.3)
    ULONGLONG saveCtlTick_ = 0;
    std::string groupArgAcp_;         // last non-empty OnGroupChanged argument
    ProjectCache project_;
    HANDLE mutex_ = nullptr;
    std::wstring mutexCanon_;
    bool conflict_ = false;
    std::deque<BuildRecord> history_; // last 32 builds (UI thread)
    std::string currentId_;           // build waiting for OnEndCompiling
    std::string finalizingId_;        // GUI build being finalized by the dispatcher
    std::string activeBuildId_;       // build between gate and done
    std::string postBuildId_;         // build in phase postBuild
    std::string apiMode_ = "standard";    // mode of the API build in progress: standard (Compile) or full (Program_BuildAll)
    std::string apiBuildId_, apiOpId_;// API build context (3.6 step 3)
    bool apiTaken_ = false;
    // pipe
    CRITICAL_SECTION snapLock_;
    Snapshot snap_;
    HANDLE stop_ = nullptr;           // manual reset: pipe threads stop
    std::vector<HANDLE> pipeThreads_;
    std::wstring pipeName_;

public:
    Bridge() {
        InterlockedIncrement(&g_objects);
        InitializeCriticalSection(&snapLock_);
        InitializeCriticalSection(&simLock_);
        InitializeCriticalSection(&simPubLock_);
    }
    ~Bridge() {
        DeleteCriticalSection(&simPubLock_);
        DeleteCriticalSection(&simLock_);
        DeleteCriticalSection(&snapLock_);
        InterlockedDecrement(&g_objects);
    }

    // ---- IUnknown
    HRESULT __stdcall QueryInterface(REFIID iid, void** pp) override {
        if (!pp) return E_POINTER;
        *pp = nullptr;
        if (iid == IID_IUnknown || iid == IID_IXproPlugin) *pp = static_cast<IXproPlugin*>(this);
        else if (iid == IID_IXproCompilerEvents) *pp = static_cast<IXproCompilerEvents*>(this);
        else if (iid == IID_IXproProjectEvents) *pp = static_cast<IXproProjectEvents*>(this);
        else if (iid == IID_IMosaicCommStateEvent) *pp = static_cast<IMosaicCommStateEvent*>(this);
        if (!*pp) return E_NOINTERFACE;
        AddRef();
        return S_OK;
    }
    ULONG __stdcall AddRef() override { return InterlockedIncrement(&ref_); }
    ULONG __stdcall Release() override { LONG r = InterlockedDecrement(&ref_); if (!r) delete this; return r; }

    // ---- IXproPlugin
    HRESULT __stdcall InstallPlugin(IUnknown* server, DWORD) override {
        try { Install(server); }
        catch (...) { Log("InstallPlugin: exception, Bridge inactive"); Deactivate("exception"); }
        return S_OK;
    }
    HRESULT __stdcall UninstallPlugin() override {
        try {
            Log("UninstallPlugin state=%s builds=%zu", StateName(), history_.size());
            state_ = BState::Closing;
            SetClosing();
            if (cancel_) SetEvent(cancel_);
            StopPipe();
            ReleaseAll();
            Log("UninstallPlugin done");
        } catch (...) { Log("UninstallPlugin: exception"); }
        return S_OK;
    }
    HRESULT __stdcall GetUsedMosaicVersion(DWORD* v) override { if (v) *v = 0x19010000; return S_OK; }
    HRESULT __stdcall GetPluginDescription(LPSTR* d, int* bit) override {
        if (d) *d = CoStr(descAcp_);
        if (bit) *bit = -1;
        return S_OK;
    }
    HRESULT __stdcall GetOEMClass(GUID* g) override { if (g) *g = GUID_NULL; return S_OK; }

    // ---- IXproCompilerEvents
    HRESULT __stdcall OnStartCompiling(VARIANT_BOOL* can) override {
        uiDepth_++;
        StartCodeWatch();
        try { if (can) Gate(can); }
        catch (...) { Log("OnStartCompiling: exception, bCanCompile left as is"); }
        uiDepth_--;
        return S_OK;
    }
    HRESULT __stdcall OnEndCompiling(int* result) override {
        uiDepth_++;
        try { EndCompiling(result ? *result : -999); }
        catch (...) { Log("OnEndCompiling: exception"); }
        uiDepth_--;
        return S_OK;  // *iCompileResult unchanged
    }
    HRESULT __stdcall CompileFile(IUnknown* services, LPSTR file, LPSTR* source, LPSTR* header, LPSTR,
                                  VARIANT_BOOL declarationsOnly, int* result) override {
        if (source) *source = nullptr;
        if (header) *header = CoStr("");
        if (result) *result = 1;
        try {
            if (source && header && *header && result && file && declarationsOnly == VARIANT_FALSE &&
                TaktSource("CompileFile", file, source)) {
                *result = 0;
                return S_OK;
            }
            ReportFrontendError(services, file, declarationsOnly != VARIANT_FALSE
                ? "Takt does not support a declaration-only compile."
                : "No xPRO for this Takt source in the current build. Check the taktFrontend hook.");
        } catch (...) { Log("Takt CompileFile: exception"); }
        if (source) *source = CoStr("");
        return S_OK;
    }
    // From the second standard build in a Mosaic session on, Mosaic asks for every .takt source through CompileString
    // with the path of the source instead of its text (Dum, 2026.1): a path of a Takt source of the current build gets
    // the same xPRO as CompileFile, anything else stays an error.
    HRESULT __stdcall CompileString(IUnknown* services, LPSTR src, LPSTR* out, VARIANT_BOOL declOnly, int* result) override {
        if (out) *out = nullptr;
        if (result) *result = 1;
        try {
            if (out && result && src && declOnly == VARIANT_FALSE && TaktSource("CompileString", src, out)) {
                *result = 0;
                return S_OK;
            }
            Log("Takt CompileString refused: declOnly=%d len=%zu", (int)(declOnly != VARIANT_FALSE), src ? strlen(src) : (size_t)0);
        } catch (...) { Log("Takt CompileString: exception"); }
        if (out) *out = CoStr("");
        ReportFrontendError(services, nullptr, "Compile the Takt source in its Mosaic project.");
        return S_OK;
    }
    // xPRO of one Takt source of the current allowed build: the whole program for the anchor (first source), a comment for
    // the others. <file> is a path in the code page of Mosaic; false when it is not one of the build's sources.
    bool TaktSource(const char* how, LPSTR file, LPSTR* out) {
        auto* build = Find(currentId_);
        if (!build || build->decision != "allow" || build->frontendXpro.empty()) return false;
        if (strlen(file) > 1024) return false;
        std::wstring path = Wide(file, CP_ACP);
        if (!IsAbsolutePath(path)) return false;
        const auto filePath = CanonicalPath(path);
        auto& inputs = build->frontendSources;
        const auto input = std::find_if(inputs.begin(), inputs.end(), [&](const auto& item) { return item.path == filePath; });
        if (input == inputs.end()) return false;
        const bool anchor = input == inputs.begin();
        *out = anchor ? CoStr(build->frontendXpro) : CoStr(prj::kTaktSourceComment);
        if (!*out) return false;
        input->keptOnly = strcmp(how, "CompileFile") != 0 && (!input->compiled || input->keptOnly);
        input->compiled = true;
        Log("Takt %s buildId=%s source=%s xPRO=%zu B", how, build->buildId.c_str(), file, anchor ? build->frontendXpro.size() : 0);
        return true;
    }
    HRESULT __stdcall GetFileExtension(int* next, LPSTR* ext) override {
        if (ext) *ext = nullptr;
        if (!next || !ext || *next != 0) return E_INVALIDARG;
        *ext = CoStr(".takt");
        *next = 1;
        return S_OK;
    }

    static void ReportFrontendError(IUnknown* services, LPSTR file, LPCSTR text) noexcept {
        IXproCompileServices* compiler = nullptr;
        if (services && SUCCEEDED(services->QueryInterface(IID_IXproCompileServices, (void**)&compiler)) && compiler) {
            compiler->SendError(VARIANT_TRUE, file ? file : (LPSTR)"", (LPSTR)"[Takt]", (LPSTR)text, 1, 1);
            compiler->Release();
        }
    }
    HRESULT __stdcall OnLinkingExtendedProgMap(VARIANT_BOOL, MosaicTlb::EnumExtendedProgMapId*, BYTE** data, int* len, int* result) override {
        if (data) *data = nullptr;
        if (len) *len = 0;
        if (result) *result = 0;
        try {
            if (BuildRecord* b = Find(currentId_)) {
                b->cbLink = true;
                // a source asked only through CompileString is linked from its .mas: without the current xPRO there the
                // program would keep the code of an earlier build
                for (auto& input : b->frontendSources)
                    if (input.compiled && input.keptOnly && !CheckMas(*b, input, false)) input.compiled = false;
                if (const auto* missing = FrontendMissing(*b)) {
                    if (result) *result = 1;
                    Send({true, missing->path, TrW("Mosaic did not request the source from the current Takt build. Run Build all."), 1, 1});
                }
            }
        } catch (...) {}
        return S_OK;
    }
    HRESULT __stdcall OnLibraryInsertXml(DWORD, int* err) override { if (err) *err = 0; return S_OK; }

    // The .mas files of the .takt sources in Sysgen, compared with the xPRO of this build (project_logic.h). With <expire> the
    // stale ones get a time before their source, so that Mosaic compiles it again; no source is touched and nothing is
    // deleted. Returns whether some .mas has the current xPRO.
    static bool CheckMas(const BuildRecord& b, const FrontendInput& input, bool expire) {
        const std::wstring dir = b.projectDir + L"\\Sysgen\\";
        const auto slash = input.path.find_last_of(L'\\');
        std::wstring stem = input.path.substr(slash == std::wstring::npos ? 0 : slash + 1);
        stem.resize(std::min(stem.size(), stem.find_last_of(L'.')));
        const std::string comment = prj::kTaktSourceComment;
        const std::string& xpro = &input == &b.frontendSources.front() ? b.frontendXpro : comment;
        bool current = false;
        WIN32_FIND_DATAW fd;
        HANDLE find = FindFirstFileW((dir + stem + L"$*.mas").c_str(), &fd);
        if (find == INVALID_HANDLE_VALUE) return false;
        do {
            std::wstring name = fd.cFileName;
            CharUpperBuffW(&name[0], (DWORD)name.size());
            if ((fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) || !prj::IsMasOf(name, stem)) continue;
            std::string text;
            if (!ReadFileBytes(dir + fd.cFileName, text, 32 * 1024 * 1024)) continue;
            const auto state = prj::MasState(text, xpro);
            if (state == prj::Mas::Current) current = true;
            if (state != prj::Mas::Stale || !expire) continue;
            WIN32_FILE_ATTRIBUTE_DATA source{};
            bool ok = GetFileAttributesExW(input.path.c_str(), GetFileExInfoStandard, &source) != FALSE;
            if (ok) {
                // always another time than now, and before the source
                const FILETIME& older = CompareFileTime(&fd.ftLastWriteTime, &source.ftLastWriteTime) < 0 ? fd.ftLastWriteTime : source.ftLastWriteTime;
                ULARGE_INTEGER t{{older.dwLowDateTime, older.dwHighDateTime}};
                t.QuadPart -= 10 * 10000000ull;   // 10 s: more than the resolution of any file system
                const FILETIME before{t.LowPart, t.HighPart};
                HANDLE f = CreateFileW((dir + fd.cFileName).c_str(), FILE_WRITE_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr);
                ok = f != INVALID_HANDLE_VALUE && SetFileTime(f, nullptr, nullptr, &before);
                if (f != INVALID_HANDLE_VALUE) CloseHandle(f);
            }
            Log("Takt stale %s buildId=%s expired=%d", U8(fd.cFileName).c_str(), b.buildId.c_str(), (int)ok);
        } while (FindNextFileW(find, &fd));
        FindClose(find);
        return current;
    }

    static const FrontendInput* FrontendMissing(const BuildRecord& build) {
        if (!build.cbLink) return nullptr;
        const auto& inputs = build.frontendSources;
        const auto missing = std::find_if(inputs.begin(), inputs.end(), [](const auto& input) { return !input.compiled; });
        return missing == inputs.end() ? nullptr : &*missing;
    }

    // ---- IXproProjectEvents
    HRESULT __stdcall OnGroupChanged(LPSTR g) override {
        uiDepth_++;
        try {
            groupArgAcp_ = g ? g : "";
            Log("OnGroupChanged '%s'", U8(Wide(groupArgAcp_, CP_ACP)).c_str());
            Refresh("OnGroupChanged");
        } catch (...) { Log("OnGroupChanged: exception"); }
        uiDepth_--;
        return S_OK;
    }
    HRESULT __stdcall OnOpenControler(LPSTR, DWORD) override { return S_OK; }
    HRESULT __stdcall OnNewControler(LPSTR) override { return S_OK; }
    HRESULT __stdcall OnCanRemoveControler(LPSTR, VARIANT_BOOL* c) override { if (c) *c = VARIANT_TRUE; return S_OK; }
    HRESULT __stdcall OnRemoveControler(LPSTR) override { return S_OK; }
    HRESULT __stdcall OnCanCloseControler(VARIANT_BOOL* c) override { if (c) *c = VARIANT_TRUE; return S_OK; }
    HRESULT __stdcall OnCloseControler() override { return Safe("OnCloseControler"); }
    HRESULT __stdcall OnSaveControler(DWORD) override { saveCtlTick_ = GetTickCount64(); return S_OK; }
    HRESULT __stdcall OnFileListChanged() override { return S_OK; }
    HRESULT __stdcall OnLoadProject(DWORD) override { return S_OK; }
    HRESULT __stdcall OnSaveProject(DWORD) override { return S_OK; }
    HRESULT __stdcall OnProjectOpened(MosaicTlb::tagEnumCpmType) override { return Safe("OnProjectOpened"); }
    HRESULT __stdcall OnProject_StartOfClosingProject() override { return S_OK; }
    HRESULT __stdcall OnProject_EndOfClosingProject() override { return Safe("OnProject_EndOfClosingProject"); }
    HRESULT __stdcall OnProject_Rollcall(DWORD, DWORD, DWORD*, DWORD*) override { return S_OK; }
    HRESULT __stdcall OnProject_CreateFilesForNewControler(VARIANT_BOOL) override { return S_OK; }
    HRESULT __stdcall OnProject_ApplicationIsClosing(VARIANT_BOOL em) override {
        try {
            Log("OnProject_ApplicationIsClosing emergency=%d", (int)em);
            if (state_ == BState::Active) { state_ = BState::Closing; SetClosing(); }
        } catch (...) {}
        return S_OK;
    }
    HRESULT __stdcall OnProject_LibrariesUpdated(LPSTR) override { return S_OK; }

    // ---- IMosaicCommStateEvent (M4): only observed; switching off discards the program of the simulator
    HRESULT __stdcall OnCommunOnOff(VARIANT_BOOL on, MosaicTlb::tagMxBasicPlcInfo*) override {
        try {
            Log("OnCommunOnOff on=%d", (int)(on != VARIANT_FALSE));
            if (on == VARIANT_FALSE) ForgetDeploy("communication switched off");
        } catch (...) {}
        return S_OK;
    }
    HRESULT __stdcall OnCommunChanged(VARIANT_BOOL start, MosaicTlb::tagMxBasicPlcInfo*) override {
        try { Log("OnCommunChanged start=%d", (int)(start != VARIANT_FALSE)); } catch (...) {}
        return S_OK;
    }
    HRESULT __stdcall OnCommunTry() override { return S_OK; }

    // ---- dispatcher window procedure (UI thread)
    void OnWindowMessage(UINT m, WPARAM w) {
        try {
            if (m == WM_MB_DISPATCH || (m == WM_TIMER && w == kTimerMutation)) PumpMutation();
            else if (m == WM_TIMER && w == kTimerFinalize) FinalizeTick(true);
            else if (m == WM_MB_FINALIZE) FinalizeTick(false);
            else if (m == WM_MB_POSTBUILD || (m == WM_TIMER && w == kTimerPostApply)) ApplyPostBuild();
            else if (m == WM_TIMER && w == kTimerSimStatus) SimStatusTick();
            else if (m == WM_TIMER && w == kTimerSimConnect) ConnectTick();
        } catch (...) { Log("dispatcher: exception (message 0x%x)", m); }
    }

    // ---- pipe thread entry
    void PipeThread(HANDLE pipe, int index);

private:
    const char* StateName() const { return state_ == BState::Active ? "active" : state_ == BState::Closing ? "closing" : "inactive"; }

    HRESULT Safe(const char* what) {
        uiDepth_++;
        try { Refresh(what); }
        catch (...) { Log("%s: exception", what); }
        uiDepth_--;
        return S_OK;
    }

    BuildRecord* Find(const std::string& id) {
        if (id.empty()) return nullptr;
        for (auto it = history_.rbegin(); it != history_.rend(); ++it) if (it->buildId == id) return &*it;
        return nullptr;
    }

    // ---------------------------------------------------------------------------------------------
    // Activation (3.1)
    // ---------------------------------------------------------------------------------------------
    void Install(IUnknown* server) {
        uiTid_ = GetCurrentThreadId();
        HMODULE pinned = nullptr;
        BOOL pin = GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN, (LPCWSTR)&g_module, &pinned);
        InitLog();
        ChooseLanguage();
        instanceId_ = NewUuid();
        wchar_t exe[MAX_PATH * 2] = L"";
        GetModuleFileNameW(nullptr, exe, MAX_PATH * 2);
        wchar_t dll[MAX_PATH * 2] = L"";
        GetModuleFileNameW(g_module, dll, MAX_PATH * 2);
        Log("InstallPlugin bridge=%s%s pid=%lu uiTid=%lu instanceId=%s pinned=%d acp=%u", MB_VERSION_STR, MB_VARIANT,
            GetCurrentProcessId(), uiTid_, instanceId_.c_str(), (int)pin, GetACP());
        Log("mosaic=%s dll=%s", U8(exe).c_str(), U8(dll).c_str());

        // 2. Mosaic.exe hash (built-in list or acceptedMosaicSha256 from TaktBridge.json)
        double t0 = Ms();
        if (!Sha256File(exe, mosaicSha256_)) { Deactivate("cannot hash Mosaic.exe"); return; }
        cfg_ = LoadBridgeConfig(DirName(dll) + L"\\TaktBridge.json");
        bool builtin = false, accepted = false;
        for (int i = 0; kBuiltinMosaicSha256[i]; i++)
            if (mosaicSha256_ == kBuiltinMosaicSha256[i]) { builtin = true; mosaicVersion_ = kBuiltinMosaicVersion[i]; }
        for (auto& h : cfg_.accepted) if (h == mosaicSha256_) accepted = true;
        qualified_ = builtin;
        Log("mosaicSha256=%s builtin=%d accepted=%d hashMs=%.1f", mosaicSha256_.c_str(), (int)builtin, (int)accepted, Ms() - t0);
        if (!builtin && !accepted) { Deactivate("unknown Mosaic.exe hash"); return; }
        if (mosaicVersion_.empty()) mosaicVersion_ = FileVersion(exe);
        // 3. not elevated
        if (ProcessElevated()) { Deactivate("Mosaic runs elevated"); return; }
        // 4. TaktBridge.json
        if (!cfg_.valid) { Deactivate(cfg_.error); return; }
        Log("config hostPath=%s gateHardTimeoutMs=%lu", U8(cfg_.hostPath).c_str(), cfg_.gateHardTimeoutMs);
        if (!server) { Deactivate("no server object"); return; }
        // 5. services
        server_ = server; server_->AddRef();
        server_->QueryInterface(IID_IXproRegisterCentre, (void**)&centre_);
        server_->QueryInterface(IID_IXproCompiler, (void**)&compiler_);
        server_->QueryInterface(IID_IXproProjectManager, (void**)&pm_);
        server_->QueryInterface(IID_IMxControlPrjMngr, (void**)&mx_);
        server_->QueryInterface(IID_IXproTextEditor, (void**)&te_);
        server_->QueryInterface(IID_IXproMessages, (void**)&messages_);
        Log("services centre=%p compiler=%p pm=%p mxPrjMngr=%p te=%p messages=%p", centre_, compiler_, pm_, mx_, te_, messages_);
        if (!centre_ || !compiler_ || !pm_ || !te_) { ReleaseAll(); Deactivate("required Mosaic interface missing"); return; }
        SimInit();
        compilerTexts_ = sim::LoadCompilerTexts(GetModuleHandleW(nullptr));
        Log("compile window texts loaded for %zu language(s)", compilerTexts_.size());
        // 6. advise
        const std::string iids[2] = {IidText(IID_IXproCompilerEvents), IidText(IID_IXproProjectEvents)};
        IUnknown* sinks[2] = {static_cast<IXproCompilerEvents*>(this), static_cast<IXproProjectEvents*>(this)};
        for (int i = 0; i < 2; i++) {
            DWORD c = 0;
            HRESULT hr = centre_->AdviseInterface((LPSTR)iids[i].c_str(), sinks[i], &c);
            Log("AdviseInterface(%s) hr=0x%08lx cookie=%lu", iids[i].c_str(), (unsigned long)hr, c);
            if (FAILED(hr)) { ReleaseAll(); Deactivate("AdviseInterface failed"); return; }
            cookies_[nCookies_++] = c;
        }
        // 7. dispatcher window
        WNDCLASSW wc = {};
        wc.lpfnWndProc = WndProc; wc.hInstance = g_module; wc.lpszClassName = L"TaktBridgeDispatcher";
        RegisterClassW(&wc);
        hwnd_ = CreateWindowExW(0, wc.lpszClassName, L"", 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, g_module, nullptr);
        cancel_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        gateCancel_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        stop_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        BuildInstanceInfo(exe);
        state_ = BState::Active;
        Log("state=active dispatcher=%p", hwnd_);
        SimAdvise();
        // 8. pipe (ch. 4)
        StartPipe();
    }

    static std::string FileVersion(const wchar_t* exe) {
        DWORD h = 0, n = GetFileVersionInfoSizeW(exe, &h);
        if (!n) return "";
        std::vector<BYTE> buf(n);
        VS_FIXEDFILEINFO* fi = nullptr; UINT len = 0;
        if (!GetFileVersionInfoW(exe, 0, n, buf.data()) || !VerQueryValueW(buf.data(), L"\\", (void**)&fi, &len) || !fi) return "";
        char b[64];
        sprintf_s(b, "%u.%u.%u.%u", HIWORD(fi->dwFileVersionMS), LOWORD(fi->dwFileVersionMS), HIWORD(fi->dwFileVersionLS), LOWORD(fi->dwFileVersionLS));
        return b;
    }

    void BuildInstanceInfo(const wchar_t* exe) {
        FILETIME c, e, k, u;
        std::string start;
        if (GetProcessTimes(GetCurrentProcess(), &c, &e, &k, &u)) {
            SYSTEMTIME st; FileTimeToSystemTime(&c, &st);
            start = IsoFromSystemTime(st);
        }
        DWORD session = 0;
        ProcessIdToSessionId(GetCurrentProcessId(), &session);
        minijson::Writer w;
        w.obj().s("instanceId", instanceId_).n("pid", GetCurrentProcessId()).s("processStartTime", start).n("sessionId", session)
            .s("mosaicPath", U8(exe)).s("mosaicVersion", mosaicVersion_).s("mosaicSha256", mosaicSha256_).b("qualified", qualified_)
            .s("bridgeVersion", MB_VERSION_STR).n("protocolVersion", kProtocolVersion).n("codePage", GetACP())
            .arr("capabilities").s(nullptr, "project").s(nullptr, "build").s(nullptr, "build.full").s(nullptr, "build.checkedReload").s(nullptr, "build.afterSuccessfulBuild").s(nullptr, "editor.reload");
        // "simulator.deployMethod": a client must not send simulator.deploy with a method to a Bridge without it, which
        // would ignore the parameter and could stop the PLC with a standard send although only an online change was wanted
        // "simulator.programNameCheck" (X-6): the Bridge answers D5 by ifProgramNameDiffers; an older one leaves it to a person
        if (simCapable_) w.s(nullptr, "simulator").s(nullptr, "simulator.deployMethod").s(nullptr, "simulator.programNameCheck");
        // "plc.deploy" (0.7.0): plc.status and plc.deploy to a physical PLC on the local Ethernet channel
        if (simCapable_) w.s(nullptr, "plc.deploy");
        w.endArr().end();
        instanceInfoJson_ = w.out;
    }

    void Deactivate(const std::string& reason) {
        state_ = BState::Inactive;
        inactiveReason_ = reason;
        descAcp_ = Narrow(TrW("{0} (inactive)", {std::wstring(L"Takt Bridge " MB_VERSION_STR)}), CP_ACP);
        Log("state=inactive reason=%s (no subscriptions, nothing will be started)", reason.c_str());
    }

    void ReleaseAll() {
        StopCodeWatch();
        SimRelease();
        for (int i = 0; centre_ && i < nCookies_; i++) {
            HRESULT hr = centre_->Unadvise(cookies_[i]);
            Log("Unadvise(%lu) hr=0x%08lx", cookies_[i], (unsigned long)hr);
        }
        nCookies_ = 0;
        if (hwnd_) { DestroyWindow(hwnd_); hwnd_ = nullptr; }
        if (mutex_) { CloseHandle(mutex_); mutex_ = nullptr; mutexCanon_.clear(); }
        IUnknown** ps[] = {(IUnknown**)&te_, (IUnknown**)&mx_, (IUnknown**)&messages_, (IUnknown**)&pm_, (IUnknown**)&compiler_, (IUnknown**)&centre_, &server_};
        for (auto p : ps) if (*p) { (*p)->Release(); *p = nullptr; }
        // events stay open: pipe/post-build threads that outlive UninstallPlugin may still wait on them
    }

    static LRESULT CALLBACK WndProc(HWND h, UINT m, WPARAM w, LPARAM l) {
        if ((m == WM_MB_DISPATCH || m == WM_MB_POSTBUILD || m == WM_MB_FINALIZE || m == WM_TIMER) && g_bridge) {
            g_bridge->OnWindowMessage(m, w);
            return 0;
        }
        return DefWindowProcW(h, m, w, l);
    }

    // ---------------------------------------------------------------------------------------------
    // Project cache and conflict mutex (3.2, 3.7)
    // ---------------------------------------------------------------------------------------------
    std::wstring PmString(HRESULT (__stdcall IXproProjectManager::*fn)(LPSTR*)) {
        LPSTR p = nullptr;
        HRESULT hr = (pm_->*fn)(&p);
        std::string s = TakeHostString(p);
        return SUCCEEDED(hr) ? Wide(s, CP_ACP) : L"";
    }

    void Refresh(const char* why) {
        if (state_ == BState::Inactive || !pm_) return;
        ProjectCache n;
        n.epoch = project_.epoch + 1;
        if (!groupArgAcp_.empty()) {
            n.groupPath = Wide(groupArgAcp_, CP_ACP);
            n.groupDir = StripSlash(PmString(&IXproProjectManager::GetGroupDir));
            n.projectName = PmString(&IXproProjectManager::GetCurProjectName);
            n.projectDir = StripSlash(PmString(&IXproProjectManager::GetCurProjectDir));
            n.projectFile = PmString(&IXproProjectManager::GetCurProjectFile);
            n.open = !n.groupDir.empty();
        }
        project_ = n;
        if (!project_.open && finalizingId_.empty()) building_ = false;
        Log("project (%s) epoch=%d open=%d group=%s groupDir=%s project=%s projectDir=%s", why, project_.epoch, (int)project_.open,
            U8(project_.groupPath).c_str(), U8(project_.groupDir).c_str(), U8(project_.projectName).c_str(), U8(project_.projectDir).c_str());
        UpdateConflictMutex();
        Lock l(&snapLock_);
        snap_.project = project_;
        snap_.conflict = conflict_;
    }

    void UpdateConflictMutex() {
        std::wstring canon = project_.open ? CanonicalPath(project_.groupPath) : L"";
        if (canon == mutexCanon_) return;
        if (mutex_) { CloseHandle(mutex_); mutex_ = nullptr; Log("conflict mutex released"); }
        conflict_ = false;
        mutexCanon_ = canon;
        if (canon.empty()) return;
        std::string u = U8(canon), hex;
        Sha256(u.data(), u.size(), hex);
        std::wstring name = L"Local\\TaktAutomation.Group." + FromU8(hex);
        SetLastError(0);
        mutex_ = CreateMutexW(nullptr, FALSE, name.c_str());
        DWORD err = GetLastError();
        if (!mutex_) Log("conflict mutex %s: CreateMutex failed err=%lu (conflict not detected)", U8(name).c_str(), err);
        else if (err == ERROR_ALREADY_EXISTS) {
            conflict_ = true;
            Log("conflict mutex %s: ALREADY EXISTS -> conflict=true (builds in this instance are vetoed)", U8(name).c_str());
        } else Log("conflict mutex %s: created (first owner)", U8(name).c_str());
    }

    // ---------------------------------------------------------------------------------------------
    // Messages to the Mosaic message panel
    // ---------------------------------------------------------------------------------------------
    // SendError distinguishes only error/warning; info goes as warning (3.4/12). Paths not representable in CP_ACP
    // are not passed: the message is sent without file (3.8).
    void Send(const Message& m) {
        if (!compiler_) return;
        bool lossy = false;
        std::string file;
        if (!m.file.empty()) {
            file = Narrow(m.file, CP_ACP, &lossy);
            if (lossy) file.clear();
        }
        std::string text = Narrow(m.text, CP_ACP);
        std::string intro = Narrow(kIntro, CP_ACP);
        HRESULT hr = compiler_->SendError(m.isError ? VARIANT_TRUE : VARIANT_FALSE, (LPSTR)file.c_str(), (LPSTR)intro.c_str(),
                                          (LPSTR)text.c_str(), file.empty() ? 0 : m.line, file.empty() ? 0 : m.col);
        if (FAILED(hr)) Log("SendError hr=0x%08lx", (unsigned long)hr);
        if (lossy) Log("message file not representable in CP_ACP, sent without file: %s", U8(m.file).c_str());
    }
    void SendBridge(bool isError, const std::wstring& text) { Message m; m.isError = isError; m.text = text; Send(m); }

    static std::wstring ReasonText(const std::string& reason, const BuildRecord& b, DWORD hardMs) {
        if (reason == "timeout")
            return TrW("The gate before the compilation did not finish within {0} ms (gateHardTimeoutMs). The build was stopped.", {std::to_wstring(hardMs)});
        else if (reason == "hostStartFailed")
            return TrW("The TaktAutomation action host cannot be started (error {0}). The build was stopped.", {std::to_wstring(b.hostExitCode)});
        else if (reason == "hostProtocolError")
            return TrW("The TaktAutomation action host ended with code {0} without a valid result. The build was stopped.", {std::to_wstring(b.hostExitCode)});
        else if (reason == "cancelled")
            return TrW("The gate before the compilation was cancelled. The build was stopped.");
        else if (reason == "nestedBuild")
            return TrW("Build refused: the previous build is still running.");
        else if (reason == "projectConflict")
            return TrW("Build refused: another Mosaic instance has this project group open. Close it and open the group again.");
        else if (reason == "postBuildRunning")
            return TrW("Build refused: the phase after the previous build (afterBuild) is still running.");
        else
            return TrW("The build was stopped by the gate before the compilation (reason {0}).", {FromU8(reason)});
    }

    static std::wstring ConfigPath(const std::wstring& groupPath) { return DirName(groupPath) + L"\\takt.automation.json"; }
    static std::wstring ProjectConfigPath(const std::wstring& projectDir) { return projectDir + L"\\takt.automation.json"; }
    // a configuration of the group or of the project: the host decides which apply and whether they lie in an allowed folder
    static bool HasConfig(const std::wstring& groupPath, const std::wstring& projectDir) {
        return FileExists(ConfigPath(groupPath)) || (!projectDir.empty() && FileExists(ProjectConfigPath(projectDir)));
    }

    // ---------------------------------------------------------------------------------------------
    // Gate OnStartCompiling (3.4)
    // ---------------------------------------------------------------------------------------------
    void Gate(VARIANT_BOOL* can) {
        if (state_ == BState::Inactive) return;
        double t0 = Ms();
        BuildRecord b;
        b.buildId = NewUuid();
        b.startedAt = NowIso();
        b.cbStart = true;
        b.epochAtStart = project_.epoch;
        b.groupPath = project_.groupPath; b.groupDir = project_.groupDir;
        b.projectName = project_.projectName; b.projectDir = project_.projectDir;
        {
            Lock l(&snapLock_);
            snap_.buildsSinceDeploy++;
        }
        // 1. nested start: separate record, veto, running build unchanged
        if (building_) {
            b.decision = "deny"; b.reason = "nestedBuild"; b.phase = "done"; b.endedAt = NowIso();
            *can = VARIANT_FALSE;
            SendBridge(true, ReasonText(b.reason, b, cfg_.gateHardTimeoutMs));
            b.gateMs = Ms() - t0;
            b.messagesSent = 1;
            LogGate(b, 0, 0);
            Remember(b);
            nestedEnds_.push_back(b.buildId);   // Mosaic calls OnEndCompiling for this start too (3.4/1)
            Publish(history_.back());
            return;
        }
        if (!nestedEnds_.empty()) {   // not expected: the end of a vetoed start comes within milliseconds
            Log("gate: %zu OnEndCompiling of vetoed nested starts never arrived, forgotten", nestedEnds_.size());
            nestedEnds_.clear();
        }
        // 3. API build context: take over buildId, origin = api
        if (!apiBuildId_.empty() && !apiTaken_) {
            b.buildId = apiBuildId_; b.origin = "api"; b.mode = apiMode_; b.operationId = apiOpId_;
            apiTaken_ = true;
        }
        // 4. artifact baseline
        if (project_.open && !project_.projectDir.empty())
            b.artifactPath = project_.projectDir + L"\\" + project_.projectName + L".prg";
        b.before = GetFileState(b.artifactPath, false);
        if (project_.open && !project_.projectDir.empty()) {
            b.pchPath = project_.projectDir + L"\\" + project_.projectName + L".pch";
            b.pchBefore = GetPchState(b.pchPath);
        }
        Remember(b);
        currentId_ = b.buildId;
        activeBuildId_ = b.buildId;
        Publish(history_.back());   // phase gate is visible to readers (operation.cancel, build.get)
        BuildRecord& r = history_.back();

        std::vector<Message> msgs;
        std::vector<std::wstring> reload;
        if (*can == 0) {
            // 2. already vetoed by Mosaic or another plugin: keep FALSE, hooks not run
            r.decision = "deny"; r.reason = "hostVeto";
        } else if (conflict_) {
            // 5.
            r.decision = "deny"; r.reason = "projectConflict";
        } else if (!postBuildId_.empty()) {
            // 6.
            r.decision = "deny"; r.reason = "postBuildRunning";
        } else if (!project_.open) {
            r.decision = "allow"; r.reason = "ok";
        } else if (!HasConfig(project_.groupPath, project_.projectDir)) {
            // 7. no configuration: allow, gate.ran = false
            r.decision = "allow"; r.reason = "ok";
        } else {
            RunGateHost(r, msgs, reload);   // 8.-11.
        }
        // 12. messages and reload, 13. every veto leaves an error message
        double ta = Ms();
        int errors = 0;
        for (auto& m : msgs) { Send(m); r.messagesSent++; if (m.isError) errors++; }
        for (auto& f : reload) {
            bool lossy = false;
            std::string a = Narrow(f, CP_ACP, &lossy);
            if (lossy) {
                SendBridge(false, TrW("The file cannot be reloaded in the editor (the path cannot be represented in the code page): {0}", {f}));
                r.messagesSent++;
                continue;
            }
            HRESULT hr = te_->UpdateTextEditorFile((LPSTR)a.c_str(), VARIANT_FALSE);
            r.reloads++;
            Log("UpdateTextEditorFile(%s) hr=0x%08lx", U8(f).c_str(), (unsigned long)hr);
        }
        if (r.decision == "deny" && errors == 0 && r.reason != "hostVeto") {
            SendBridge(true, ReasonText(r.reason, r, cfg_.gateHardTimeoutMs));
            r.messagesSent++;
        }
        r.applyMs = Ms() - ta;
        // 14.
        if (r.decision == "deny") *can = VARIANT_FALSE;
        r.gateMs = Ms() - t0;
        building_ = r.decision == "allow";
        if (building_) r.phase = "compiling";
        LogGate(r, (int)msgs.size(), (int)reload.size());
        Publish(r);
    }

    void LogGate(const BuildRecord& b, int nMsgs, int nReload) {
        // field order kept from M1 (log parsers of the M1 acceptance runs); origin is appended
        Log("gate buildId=%s decision=%s reason=%s ran=%s hostExit=%ld gateMs=%.1f hostMs=%.1f applyMs=%.1f messages=%d hostMessages=%d reload=%d origin=%s artifactBefore=%s",
            b.buildId.c_str(), b.decision.c_str(), b.reason.c_str(), b.gateRan ? "true" : "false", b.hostExitCode,
            b.gateMs, b.hostMs, b.applyMs, b.messagesSent, nMsgs, nReload, b.origin.c_str(), FileStateText(b.before).c_str());
    }

    void Remember(const BuildRecord& b) {
        if (history_.size() >= 32) history_.pop_front();
        history_.push_back(b);
    }

    void WriteRequest(minijson::Writer& w, const BuildRecord& b, const char* phase, const std::wstring& resPath, const std::string& factsJson) {
        w.obj().n("schemaVersion", 1).s("phase", phase).s("buildId", b.buildId).s("origin", b.origin)
            .s("instanceId", instanceId_).s("mosaicSha256", mosaicSha256_).n("codePage", GetACP())
            .s("groupPath", U8(b.groupPath)).s("groupDir", U8(b.groupDir))
            .s("projectName", U8(b.projectName)).s("projectDir", U8(b.projectDir))
            .n("deadlineMs", cfg_.gateHardTimeoutMs).raw("facts", factsJson).s("resultFile", U8(resPath)).end();
    }

    // 8.-11.: request file, host in a job, wait without pumping, evaluate exit code and result file.
    void RunGateHost(BuildRecord& b, std::vector<Message>& msgs, std::vector<std::wstring>& reload) {
        b.gateRan = true;
        double th = Ms();
        std::wstring dir = PhaseTempDir(b.buildId);
        b.tempDir = dir;
        std::wstring reqPath = dir + L"\\beforeCompile-request.json";
        std::wstring resPath = dir + L"\\beforeCompile-result.json";
        minijson::Writer w;
        WriteRequest(w, b, "beforeCompile", resPath, "");
        if (!WriteFileAtomic(reqPath, w.out)) {
            b.decision = "deny"; b.reason = "hostStartFailed"; b.hostExitCode = (long)GetLastError();
            Log("cannot write request %s err=%ld", U8(reqPath).c_str(), b.hostExitCode);
            b.hostMs = Ms() - th;
            return;
        }
        ResetEvent(gateCancel_);
        HANDLE cancels[2] = {cancel_, b.origin == "api" ? gateCancel_ : nullptr};
        HostRun hr = RunHostProcess(cfg_.hostPath, L"hook --request \"" + reqPath + L"\"", dir, cfg_.gateHardTimeoutMs, cancels, 2);
        b.hostMs = Ms() - th;
        if (hr.wait == HostWait::StartFailed) {
            b.decision = "deny"; b.reason = "hostStartFailed"; b.hostExitCode = (long)hr.error;
            Log("CreateProcess(%s) failed err=%lu", U8(cfg_.hostPath).c_str(), hr.error);
            return;
        }
        if (hr.wait == HostWait::Timeout) { b.decision = "deny"; b.reason = "timeout"; Log("host timeout after %.0f ms", b.hostMs); return; }
        if (hr.wait == HostWait::Cancelled) { b.decision = "deny"; b.reason = "cancelled"; Log("gate cancelled"); return; }
        DWORD code = hr.exitCode;
        b.hostExitCode = (long)code;
        b.hostExitKnown = true;
        Log("host exit=%lu spawnMs=%.1f hostMs=%.1f", code, hr.spawnMs, b.hostMs);

        // 10. evaluation
        if (code != 0 && code != 1) { b.decision = "deny"; b.reason = "hostProtocolError"; return; }
        std::string text;
        minijson::Value v;
        if (!ReadFileBytes(resPath, text, 4 * 1024 * 1024) || !minijson::Parser::Parse(text, v) || !v.isObject() ||
            v.getNumber("schemaVersion", 0) != 1) {
            b.decision = "deny"; b.reason = "hostProtocolError";
            Log("result missing or invalid: %s", U8(resPath).c_str());
            return;
        }
        std::string decision = v.getString("decision"), reason = v.getString("reason");
        if ((code == 0 && decision != "allow") || (code == 1 && decision != "deny") || reason.empty() || reason.size() > 64) {
            b.decision = "deny"; b.reason = "hostProtocolError";
            Log("result inconsistent with exit code: decision=%s reason=%s", decision.c_str(), reason.c_str());
            return;
        }
        b.decision = decision;
        b.reason = reason;
        b.gateResultJson = minijson::Serialize(v);
        ParseMessages(v, msgs, 600);
        const auto* frontend = v.get("frontend");
        if (decision == "allow" && frontend) {
            const auto* sources = frontend->get("sources");
            const auto xproPath = FromU8(frontend->getString("xpro"));
            if (sources && sources->isArray()) for (const auto& item : sources->arr) {
                const auto source = item.isString() ? FromU8(item.str) : L"";
                if (!IsAbsolutePath(source)) { b.frontendSources.clear(); break; }
                b.frontendSources.push_back({CanonicalPath(source)});
            }
            if (b.frontendSources.empty() || !IsAbsolutePath(xproPath) ||
                !ReadFileBytes(xproPath, b.frontendXpro, 16 * 1024 * 1024) || b.frontendXpro.empty() ||
                b.frontendXpro.find('\0') != std::string::npos) {
                b.frontendXpro.clear();
                b.decision = "deny";
                b.reason = "hostProtocolError";
                msgs.push_back({true, L"", TrW("Invalid xPRO output of the taktFrontend hook."), 0, 0});
                return;
            }
            for (const auto& input : b.frontendSources) CheckMas(b, input, true);
        }
        if (const minijson::Value* rl = v.get("reload")) {
            if (rl->isArray()) for (auto& x : rl->arr) {
                if (!x.isString() || reload.size() >= 1000) continue;
                std::wstring p = FromU8(x.str);
                if (IsAbsolutePath(p)) reload.push_back(p);
            }
        }
    }

    static void ParseMessages(const minijson::Value& v, std::vector<Message>& msgs, size_t max) {
        const minijson::Value* ms = v.get("messages");
        if (!ms || !ms->isArray()) return;
        for (auto& m : ms->arr) {
            if (!m.isObject() || msgs.size() >= max) continue;
            Message x;
            x.isError = m.getString("severity", "error") == "error";
            x.text = FromU8(m.getString("text"));
            x.file = FromU8(m.getString("file"));
            if (!x.file.empty() && !IsAbsolutePath(x.file)) x.file.clear();
            x.line = std::max(0, (int)m.getNumber("line", 0));
            x.col = std::max(0, (int)m.getNumber("column", 0));
            msgs.push_back(x);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // OnEndCompiling and completion (3.5)
    // ---------------------------------------------------------------------------------------------
    // Code size from the compile window "Překlad" of the UI thread. Mosaic shows the final value together with the result
    // only for a moment and resets the window before OnEndCompiling (also in an API build). An in-context WinEvent hook
    // (synchronous, on the UI thread) reads the window whenever one of its texts changes, from OnStartCompiling until
    // OnEndCompiling; the last complete result seen is the build's code size.
    std::vector<sim::CompilerTexts> compilerTexts_;   // loaded once at activation (UI thread)
    HWINEVENTHOOK codeHook_ = nullptr;
    long codeSeen_ = -1;
    bool okPressed_ = false;                          // full build: the OK of the finished compile window was pressed
    static BOOL CALLBACK ButtonCb(HWND h, LPARAM l) {
        if (ClassOf(h) == L"TButton" && IsWindowVisible(h)) ((std::vector<HWND>*)l)->push_back(h);
        return TRUE;
    }
    static void CALLBACK CodeWinEvent(HWINEVENTHOOK, DWORD, HWND h, LONG idObject, LONG, DWORD, DWORD) {
        if (!g_bridge || idObject != OBJID_WINDOW || !h) return;
        HWND root = GetAncestor(h, GA_ROOT);
        if (!root || ClassOf(root) != L"TCompilerForm") return;
        std::vector<sim::LabelText> labels;
        EnumChildWindows(root, LabelCb, (LPARAM)&labels);
        long code = sim::CompilerCodeBytes(labels, g_bridge->compilerTexts_);
        if (code >= 0) g_bridge->codeSeen_ = code;
        // full build (menu command): the finished window waits for OK and the command does not return before it is
        // pressed; the API build presses it like a person would, once, only for its single enabled button "OK"
        if (g_bridge->apiMode_ == "full" && !g_bridge->apiBuildId_.empty() && !g_bridge->okPressed_) {
            std::vector<HWND> buttons;
            EnumChildWindows(root, ButtonCb, (LPARAM)&buttons);
            if (buttons.size() == 1 && IsWindowEnabled(buttons[0])) {
                wchar_t t[64] = L"";
                int n = InternalGetWindowText(buttons[0], t, 64);
                if (sim::CompilerWaitsForOk(labels, std::wstring(t, n > 0 ? n : 0), g_bridge->compilerTexts_)) {
                    g_bridge->okPressed_ = true;
                    PostMessageW(buttons[0], BM_CLICK, 0, 0);
                    Log("compile window: result shown, OK pressed (full build, codeBytes=%ld)", code);
                }
            }
        }
    }
    void StartCodeWatch() {
        if (codeHook_ || compilerTexts_.empty()) return;
        codeSeen_ = -1;
        okPressed_ = false;
        codeHook_ = SetWinEventHook(EVENT_OBJECT_NAMECHANGE, EVENT_OBJECT_NAMECHANGE, g_module, CodeWinEvent,
                                    GetCurrentProcessId(), GetCurrentThreadId(), WINEVENT_INCONTEXT);
        if (!codeHook_) Log("compile window: SetWinEventHook failed (%lu)", GetLastError());
    }
    long StopCodeWatch() {
        if (codeHook_) { UnhookWinEvent(codeHook_); codeHook_ = nullptr; }
        long code = codeSeen_;
        codeSeen_ = -1;
        return code;
    }
    static BOOL CALLBACK CompilerFormCb(HWND h, LPARAM l) {
        if (ClassOf(h) == L"TCompilerForm") ((std::vector<HWND>*)l)->push_back(h);
        return TRUE;
    }
    static BOOL CALLBACK LabelCb(HWND h, LPARAM l) {
        wchar_t t[128] = L"";
        int n = InternalGetWindowText(h, t, 128);
        RECT r = {};
        GetWindowRect(h, &r);
        ((std::vector<sim::LabelText>*)l)->push_back({std::wstring(t, n > 0 ? n : 0), (int)r.left, (int)r.top, (int)r.bottom});
        return TRUE;
    }
    long ReadCompilerCodeBytes() {
        long seen = StopCodeWatch();
        if (seen >= 0) { Log("compile window: codeBytes=%ld", seen); return seen; }
        std::vector<HWND> forms;
        EnumThreadWindows(GetCurrentThreadId(), CompilerFormCb, (LPARAM)&forms);
        for (HWND f : forms) {
            std::vector<sim::LabelText> labels;
            EnumChildWindows(f, LabelCb, (LPARAM)&labels);
            long code = sim::CompilerCodeBytes(labels, compilerTexts_);
            if (code >= 0) { Log("compile window: codeBytes=%ld", code); return code; }
            std::string all;
            for (auto& l : labels) if (!l.text.empty()) all += (all.empty() ? "" : " | ") + U8(l.text);
            Log("compile window: no code size (%s)", all.c_str());
        }
        if (forms.empty()) Log("compile window: not found");
        return -1;
    }

    void EndCompiling(int resultIn) {
        // 3.4/1: the nearest OnEndCompiling after a vetoed nested start belongs to that start and changes nothing else
        if (!nestedEnds_.empty()) {
            std::string id = nestedEnds_.front();
            nestedEnds_.pop_front();
            if (BuildRecord* n = Find(id)) { n->cbEnd = true; Publish(*n); }
            Log("OnEndCompiling of the vetoed nested start buildId=%s (running build unchanged: current=%s finalizing=%s building=%d)",
                id.c_str(), currentId_.c_str(), finalizingId_.c_str(), (int)building_);
            return;
        }
        BuildRecord* b = Find(currentId_);
        currentId_.clear();
        if (!b) {
            StopCodeWatch();
            Log("OnEndCompiling without a known start: ignored (finalizing=%s building=%d)", finalizingId_.c_str(), (int)building_);
            return;
        }
        b->cbEnd = true;
        std::string{}.swap(b->frontendXpro);
        b->codeBytes = ReadCompilerCodeBytes();
        Log("OnEndCompiling buildId=%s origin=%s decision=%s link=%d resultIn=%d", b->buildId.c_str(), b->origin.c_str(),
            b->decision.c_str(), (int)b->cbLink, resultIn);
        if (b->origin == "api") { Publish(*b); return; }   // finished after Compile returns (ExecBuild)
        if (b->decision == "deny") {
            // vetoed GUI build: complete immediately, without waiting for the artifact
            b->after = GetFileState(b->artifactPath, true);
            b->attempts = 1;
            finalizingId_ = b->buildId;
            RequestFinalize();   // GetCompileMessages outside the callback
            return;
        }
        // allowed GUI build (X-2): everything that a later build could change is recorded inside this callback. Mosaic
        // has written and closed the .prg and the .pch before it, so a later write never belongs to this build.
        b->phase = "finalizing";
        b->after = GetFileState(b->artifactPath, true);
        b->attempts = 1;
        b->pchAfter = GetPchState(b->pchPath);
        CollectCompilerMessages(*b);   // SendError of the next vetoed start would replace the whole text
        if (compiler_) {
            VARIANT_BOOL ok = VARIANT_FALSE;
            HRESULT hr = compiler_->GetProgramCompiledOK(&ok);
            if (SUCCEEDED(hr)) b->programCompiledOk = ok != VARIANT_FALSE ? 1 : 0;
            else Log("GetProgramCompiledOK hr=0x%08lx", (unsigned long)hr);
        }
        if (FrontendMissing(*b)) b->programCompiledOk = 0;
        Log("OnEndCompiling buildId=%s recorded artifactAfter=%s", b->buildId.c_str(), FileStateText(b->after).c_str());
        Log("OnEndCompiling buildId=%s recorded pchBefore=%s pchAfter=%s programCompiledOk=%d compilerMessages=%zuB",
            b->buildId.c_str(), FileStateText(b->pchBefore).c_str(), FileStateText(b->pchAfter).c_str(), b->programCompiledOk,
            b->msgRaw.size());
        finalizingId_ = b->buildId;
        Publish(*b);
        RequestFinalize();
    }

    // Completion by the dispatcher without delay; the timer is only a fallback and the wait for writerFree.
    void RequestFinalize() {
        if (!hwnd_ || !PostMessageW(hwnd_, WM_MB_FINALIZE, 0, 0)) SetTimer(hwnd_, kTimerFinalize, 200, nullptr);
    }

    // 3.5: only a new .prg of a linked build that another writer still holds is waited for.
    static bool WaitsForWriter(const BuildRecord& b) {
        return b.origin == "gui" && b.decision != "deny" && b.cbLink && b.after.exists && b.after.writerFree == 0 &&
               (!b.before.exists || b.after.mtime != b.before.mtime);
    }

    void FinalizeTick(bool fromTimer) {
        BuildRecord* b = Find(finalizingId_);
        if (!b) {
            KillTimer(hwnd_, kTimerFinalize);
            if (!finalizingId_.empty()) { finalizingId_.clear(); building_ = false; }
            return;
        }
        if (uiDepth_ > 0) { SetTimer(hwnd_, kTimerFinalize, 200, nullptr); return; }  // retry
        if (WaitsForWriter(*b) && b->attempts < kFinalizeMaxAttempts) {
            if (!fromTimer) { SetTimer(hwnd_, kTimerFinalize, 200, nullptr); return; }
            // size and mtime stay those of OnEndCompiling; any difference ends the wait with writerFree = false
            FileState now = GetFileState(b->artifactPath, true);
            b->attempts++;
            bool same = now.exists && now.size == b->after.size && now.mtime == b->after.mtime;
            if (same && now.writerFree == 1) b->after.writerFree = 1;
            else if (same && b->attempts < kFinalizeMaxAttempts) return;
            else Log("build buildId=%s: wait for writerFree ended without it (attempts=%d now=%s)", b->buildId.c_str(), b->attempts,
                     FileStateText(now).c_str());
        }
        KillTimer(hwnd_, kTimerFinalize);
        finalizingId_.clear();
        Finalize(*b);
    }

    void CollectCompilerMessages(BuildRecord& b) {
        if (b.msgCollected) return;
        b.msgCollected = true;
        if (g_leakedBytes > kLeakLimit) {
            b.msgAvailable = false;
            Log("warning: unfreed host strings %zu B > 4 MiB, GetCompileMessages not called", g_leakedBytes);
            return;
        }
        LPSTR p = nullptr;
        uiDepth_++;
        HRESULT hr = compiler_->GetCompileMessages(&p);
        uiDepth_--;
        std::string acp = TakeHostString(p);
        if (FAILED(hr)) { b.msgAvailable = false; Log("GetCompileMessages hr=0x%08lx", (unsigned long)hr); return; }
        std::string u = U8(Wide(acp, CP_ACP));
        if (u.size() > kMaxCompilerMessages) {
            size_t k = kMaxCompilerMessages;
            while (k > 0 && ((unsigned char)u[k] & 0xC0) == 0x80) k--;
            u.resize(k);
            b.msgTruncated = true;
        }
        b.msgRaw = u;
        b.msgAvailable = true;
    }

    // Completion of both build types: compiler messages, then post-build or done.
    void Finalize(BuildRecord& b) {
        CollectCompilerMessages(b);
        b.epochAtEnd = project_.epoch;
        if (activeBuildId_ == b.buildId || activeBuildId_.empty()) building_ = false;
        Log("build finalized buildId=%s origin=%s decision=%s reason=%s link=%d end=%d attempts=%d epoch=%d/%d artifactAfter=%s compilerMessages=%zuB",
            b.buildId.c_str(), b.origin.c_str(), b.decision.c_str(), b.reason.c_str(), (int)b.cbLink, (int)b.cbEnd, b.attempts,
            b.epochAtStart, b.epochAtEnd, FileStateText(b.after).c_str(), b.msgRaw.size());
        if (b.decision == "allow" && state_ == BState::Active && !b.groupPath.empty() && HasConfig(b.groupPath, b.projectDir))
            StartPostBuild(b);
        else
            Done(b);
    }

    void Done(BuildRecord& b) {
        b.phase = "done";
        if (b.endedAt.empty()) b.endedAt = NowIso();
        if (activeBuildId_ == b.buildId) activeBuildId_.clear();
        if (!b.tempDir.empty()) { DeleteTree(b.tempDir); b.tempDir.clear(); }
        Log("build done buildId=%s origin=%s decision=%s reason=%s link=%d post=%d postExit=%ld", b.buildId.c_str(), b.origin.c_str(),
            b.decision.c_str(), b.reason.c_str(), (int)b.cbLink, (int)b.postRan, b.postExitCode);
        Publish(b);
        if (!b.operationId.empty()) CompleteOp(b.operationId, "ok", 0, "", "");
    }

    // ---------------------------------------------------------------------------------------------
    // Phase afterBuild (3.5, 8.4): host off the UI thread, same job rules and deadline as the gate
    // ---------------------------------------------------------------------------------------------
    struct PostJob { Bridge* br; std::wstring host, args, dir, resPath; DWORD deadline; std::string buildId; HANDLE cancel; };

    void StartPostBuild(BuildRecord& b) {
        b.phase = "postBuild";
        b.postRan = true;
        postBuildId_ = b.buildId;
        if (b.tempDir.empty()) b.tempDir = PhaseTempDir(b.buildId);
        std::wstring reqPath = b.tempDir + L"\\afterBuild-request.json";
        std::wstring resPath = b.tempDir + L"\\afterBuild-result.json";
        minijson::Writer w;
        WriteRequest(w, b, "afterBuild", resPath, FactsJson(b));
        {
            Lock l(&snapLock_);
            snap_.postBuildRunning = true;
        }
        Publish(b);
        if (!WriteFileAtomic(reqPath, w.out)) {
            PostDone d; d.buildId = b.buildId; d.error = "requestWriteFailed";
            Log("post-build: cannot write request %s", U8(reqPath).c_str());
            QueuePostDone(d);
            return;
        }
        PostJob* j = new (std::nothrow) PostJob{this, cfg_.hostPath, L"hook --request \"" + reqPath + L"\"", b.tempDir, resPath,
                                                cfg_.gateHardTimeoutMs, b.buildId, cancel_};
        if (!j) { PostDone d; d.buildId = b.buildId; d.error = "hostStartFailed"; QueuePostDone(d); return; }
        AddRef();
        HANDLE t = CreateThread(nullptr, 0, PostThread, j, 0, nullptr);
        if (!t) {
            Release(); delete j;
            PostDone d; d.buildId = b.buildId; d.error = "hostStartFailed"; QueuePostDone(d);
            return;
        }
        CloseHandle(t);
        Log("post-build started buildId=%s", b.buildId.c_str());
    }

    static DWORD WINAPI PostThread(void* p) {
        PostJob* j = (PostJob*)p;
        Bridge* br = j->br;
        try {
            PostDone d; d.buildId = j->buildId;
            HostRun r = RunHostProcess(j->host, j->args, j->dir, j->deadline, &j->cancel, 1);
            if (r.wait == HostWait::StartFailed) d.error = "hostStartFailed";
            else if (r.wait == HostWait::Timeout) d.error = "timeout";
            else if (r.wait == HostWait::Cancelled) d.error = "cancelled";
            else {
                d.exitKnown = true;
                d.exitCode = (long)r.exitCode;
                std::string text;
                minijson::Value v;
                if (r.exitCode == 0 && ReadFileBytes(j->resPath, text, 4 * 1024 * 1024) && minijson::Parser::Parse(text, v) && v.isObject() &&
                    v.getNumber("schemaVersion", 0) == 1) {
                    d.resultJson = minijson::Serialize(v);
                    ParseMessages(v, d.msgs, 600);
                } else d.error = "hostProtocolError";
            }
            Log("post-build host buildId=%s exit=%ld error=%s hostMs=%.1f", d.buildId.c_str(), d.exitCode, d.error.c_str(), r.totalMs);
            br->QueuePostDone(d);
        } catch (...) { Log("post-build thread: exception"); }
        delete j;
        br->Release();
        return 0;
    }

    void QueuePostDone(const PostDone& d) {
        {
            Lock l(&snapLock_);
            snap_.postDone.push_back(d);
        }
        if (hwnd_) PostMessageW(hwnd_, WM_MB_POSTBUILD, 0, 0);
    }

    void ApplyPostBuild() {
        if (uiDepth_ > 0) { SetTimer(hwnd_, kTimerPostApply, 200, nullptr); return; }
        KillTimer(hwnd_, kTimerPostApply);
        for (;;) {
            PostDone d;
            {
                Lock l(&snapLock_);
                if (snap_.postDone.empty()) return;
                d = snap_.postDone.front();
                snap_.postDone.pop_front();
            }
            BuildRecord* b = Find(d.buildId);
            if (postBuildId_ == d.buildId) postBuildId_.clear();
            {
                Lock l(&snapLock_);
                snap_.postBuildRunning = !postBuildId_.empty();
            }
            if (!b) continue;
            b->postExitKnown = d.exitKnown;
            b->postExitCode = d.exitCode;
            b->postResultJson = d.resultJson;
            b->postError = d.error;
            // messages of the phase go to the message panel via IXproMessages.AddMessage(0, ...) (3.5)
            if (messages_ && state_ == BState::Active) {
                std::string intro = Narrow(kIntro, CP_ACP);
                for (auto& m : d.msgs) {
                    bool lossy = false;
                    std::string file = m.file.empty() ? "" : Narrow(m.file, CP_ACP, &lossy);
                    if (lossy) file.clear();
                    std::string text = Narrow(m.text, CP_ACP);
                    uiDepth_++;
                    HRESULT hr = messages_->AddMessage(0, (LPSTR)file.c_str(), (LPSTR)intro.c_str(), (LPSTR)text.c_str(),
                                                       file.empty() ? 0 : m.line, file.empty() ? 0 : m.col,
                                                       file.empty() ? VARIANT_FALSE : VARIANT_TRUE, 0);
                    uiDepth_--;
                    if (FAILED(hr)) Log("AddMessage hr=0x%08lx", (unsigned long)hr);
                }
                if (!d.error.empty()) {
                    std::string t = Narrow(TrW("The phase after the build (afterBuild) failed: "), CP_ACP) + d.error;
                    uiDepth_++;
                    messages_->AddMessage(0, (LPSTR)"", (LPSTR)intro.c_str(), (LPSTR)t.c_str(), 0, 0, VARIANT_FALSE, 0);
                    uiDepth_--;
                }
            }
            Done(*b);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Facts JSON (6.1) and snapshot publishing
    // ---------------------------------------------------------------------------------------------
    static void WriteFileState(minijson::Writer& w, const char* key, const FileState& s, bool withWriter) {
        if (!s.measured) { w.null(key); return; }
        w.obj(key).b("exists", s.exists).n("size", (long long)s.size).s("mtime", std::to_string(s.mtime));
        if (withWriter) w.b("writerFree", s.writerFree == 1);
        w.end();
    }

    std::string FactsJson(const BuildRecord& b) const {
        minijson::Writer w;
        w.obj().s("buildId", b.buildId).s("origin", b.origin).so("mode", b.mode).so("operationId", b.operationId)
            .s("startedAt", b.startedAt).so("endedAt", b.endedAt).s("phase", b.phase);
        w.obj("project").s("groupPath", U8(b.groupPath)).s("groupDir", U8(b.groupDir)).s("projectName", U8(b.projectName))
            .s("projectDir", U8(b.projectDir)).n("epochAtStart", b.epochAtStart).n("epochAtEnd", b.epochAtEnd).end();
        w.obj("gate").b("ran", b.gateRan).s("decision", b.decision).s("reason", b.reason);
        if (b.hostExitKnown) w.n("hostExitCode", b.hostExitCode); else w.null("hostExitCode");
        w.n("durationMs", (long long)(b.gateMs + 0.5)).raw("result", b.gateResultJson).end();
        w.obj("callbacks").b("start", b.cbStart).b("link", b.cbLink).b("end", b.cbEnd).end();
        if (b.origin == "api" && b.compileRan)
            w.obj("compile").s("hresult", HrHex(b.compileHr)).n("warnings", b.warnings).n("errors", b.errors).end();
        else w.null("compile");
        w.obj("artifact").s("path", U8(b.artifactPath));
        WriteFileState(w, "before", b.before, false);
        WriteFileState(w, "after", b.after, true);
        w.n("attempts", b.attempts).end();
        if (b.programCompiledOk < 0) w.null("programCompiledOk"); else w.b("programCompiledOk", b.programCompiledOk == 1);
        if (b.codeBytes < 0) w.null("codeBytes"); else w.n("codeBytes", (long long)b.codeBytes);
        if (!b.pchAfter.measured) w.null("pch");
        else {
            w.obj("pch").s("path", U8(b.pchPath));
            WriteFileState(w, "before", b.pchBefore, false);
            WriteFileState(w, "after", b.pchAfter, false);
            w.end();
        }
        w.obj("compilerMessages").b("available", b.msgAvailable).s("raw", b.msgRaw).b("truncated", b.msgTruncated).end();
        w.obj("postBuild").b("ran", b.postRan);
        if (b.postExitKnown) w.n("hostExitCode", b.postExitCode); else w.null("hostExitCode");
        w.raw("result", b.postResultJson).so("error", b.postError).end();
        w.end();
        return w.out;
    }

    void Publish(const BuildRecord& b) {
        std::string json = FactsJson(b);
        Lock l(&snapLock_);
        bool found = false;
        for (auto& f : snap_.facts) if (f.first == b.buildId) { f.second = json; found = true; break; }
        if (!found) {
            if (snap_.facts.size() >= 32) snap_.facts.pop_front();
            snap_.facts.emplace_back(b.buildId, json);
        }
        snap_.activeBuildId = activeBuildId_;
        snap_.activeBuildPhase.clear();
        if (!activeBuildId_.empty()) {
            if (activeBuildId_ == b.buildId) snap_.activeBuildPhase = b.phase;
            else if (const BuildRecord* a = const_cast<Bridge*>(this)->Find(activeBuildId_)) snap_.activeBuildPhase = a->phase;
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Operations (4.3, 5): created by pipe threads, executed and completed on the UI thread
    // ---------------------------------------------------------------------------------------------
    OpRec* FindOpLocked(const std::string& id) {
        for (auto& o : snap_.ops) if (o.id == id) return &o;
        return nullptr;
    }

    void CompleteOp(const std::string& id, const char* result, int errCode, const std::string& msg, const std::string& reason,
                    const ModalInfo* mi = nullptr, const std::vector<std::string>& reasons = std::vector<std::string>()) {
        Lock l(&snapLock_);
        OpRec* o = FindOpLocked(id);
        if (snap_.pendingOpId == id) snap_.pendingOpId.clear();
        if (snap_.activeOpId == id) snap_.activeOpId.clear();
        if (!o || o->state == "completed") return;
        o->state = "completed";
        o->result = result;
        o->completedAt = NowIso();
        o->errCode = errCode;
        o->errMsg = msg;
        o->errReason = reason;
        o->errReasons = reasons;
        if (mi && mi->has) { o->hasInteraction = true; o->interClass = mi->cls; o->interCaption = mi->caption; o->interTexts = mi->texts; }
        Log("op completed id=%s kind=%s result=%s error=%s %s", o->id.c_str(), o->kind.c_str(), result,
            errCode ? ErrName(errCode) : "-", msg.c_str());
    }

    void SetClosing() {
        std::string pending;
        {
            Lock l(&snapLock_);
            snap_.closing = true;
            pending = snap_.pendingOpId;
        }
        if (!pending.empty()) CompleteOp(pending, "failed", E_CLOSING, Tr("Mosaic is closing."), "");
    }

    // Dispatcher: runs the queued mutation only when the execution conditions of 3.3 hold; retries every 200 ms; after
    // 10 s fails without side effects (3.6).
    void PumpMutation() {
        OpRec op;
        {
            Lock l(&snapLock_);
            if (snap_.pendingOpId.empty()) { if (hwnd_) KillTimer(hwnd_, kTimerMutation); return; }
            if (OpRec* o = FindOpLocked(snap_.pendingOpId)) op = *o; else { snap_.pendingOpId.clear(); return; }
        }
        if (state_ != BState::Active) { CompleteOp(op.id, "failed", E_CLOSING, Tr("Mosaic is closing."), ""); return; }
        HWND main = FindMainWindow(uiTid_);
        // an owner-disabling dialog (ComputeModal) blocks a start even with the main window enabled
        bool mainEnabled = main && IsWindowEnabled(main) && !ComputeModal(uiTid_).modal;
        bool saveRecent = saveCtlTick_ && GetTickCount64() - saveCtlTick_ < 2000;
        bool ok = uiDepth_ == 0 && !building_ && !saveRecent && mainEnabled && finalizingId_.empty();
        if (!ok) {
            if (GetTickCount64() - op.acceptedTick >= 10000) {
                KillTimer(hwnd_, kTimerMutation);
                ModalInfo mi = ComputeModal(uiTid_);
                bool modal = !mainEnabled && uiDepth_ == 0 && !building_;
                const char* why = uiDepth_ > 0 ? "uiDepth" : building_ || !finalizingId_.empty() ? "build" : saveRecent ? "saveControler" : "modal";
                Log("op id=%s kind=%s not started within 10 s (%s, mainEnabled=%d interaction=%s '%s'): %s, %s",
                    op.id.c_str(), op.kind.c_str(), why, (int)mainEnabled, mi.cls.c_str(), mi.caption.c_str(),
                    modal ? "InteractionRequired" : "Busy", op.kind == "build" ? "Compile not called" : "no Mosaic call");
                if (modal) CompleteOp(op.id, "failed", E_INTERACTION, Tr("Mosaic is waiting for the user (modal window)."), "", &mi);
                else CompleteOp(op.id, "failed", E_BUSY, Tr("The conditions for the execution were not met within 10 s."), why, &mi);
            } else SetTimer(hwnd_, kTimerMutation, 200, nullptr);
            return;
        }
        KillTimer(hwnd_, kTimerMutation);
        {
            Lock l(&snapLock_);
            OpRec* o = FindOpLocked(op.id);
            if (!o || o->state != "queued") return;
            o->state = "running";
            o->startedAt = NowIso();
            snap_.pendingOpId.clear();
            snap_.activeOpId = op.id;
        }
        Log("op start id=%s kind=%s waitedMs=%llu", op.id.c_str(), op.kind.c_str(), GetTickCount64() - op.acceptedTick);
        if (op.kind == "build") ExecBuild(op);
        else if (op.kind == "project.open") ExecOpen(op);
        else if (op.kind == "project.select") ExecSelect(op);
        else if (op.kind == "project.close") ExecClose(op);
        else if (op.kind == "editor.reload") ExecReload(op);
        else if (op.kind == "app.quit") ExecQuit(op);
        else if (op.kind == "simulator.connect") ExecSimConnect(op);
        else if (op.kind == "simulator.deploy" || op.kind == "simulator.run" || op.kind == "plc.deploy") ExecSimRun(op);
        else if (op.kind == "simulator.halt") ExecSimHalt(op);
        else CompleteOp(op.id, "failed", E_INTERNAL, Tr("unknown kind of operation"), "");
    }

    bool ProjectMatches(const std::wstring& groupPath, const std::wstring& projectName) const {
        return project_.open && CanonicalPath(groupPath) == CanonicalPath(project_.groupPath) &&
               (projectName.empty() || SameName(projectName, project_.projectName));
    }

    // 3.6: API build on the UI thread
    // Command id of <item> in the top-level menu <menu> of the main window, verified against TMAINFORM of the running
    // Mosaic.exe (the same check as the simulator's menu commands, sim::ResolveMenuCommand).
    bool ResolveMainMenuCommand(HWND main, const std::string& menu, const std::vector<std::string>& required, const std::string& item,
                                unsigned& id, std::string& why) {
        HMODULE exe = GetModuleHandleW(nullptr);
        HRSRC res = FindResourceW(exe, L"TMAINFORM", MAKEINTRESOURCEW(10) /* RT_RCDATA */);
        HGLOBAL mem = res ? LoadResource(exe, res) : nullptr;
        const void* data = mem ? LockResource(mem) : nullptr;
        DWORD size = res ? SizeofResource(exe, res) : 0;
        std::vector<sim::DfmItem> dfm;
        if (!data || !sim::ParseDfmMenu((const unsigned char*)data, size, dfm)) { why = Tr("TMAINFORM cannot be read"); return false; }
        std::vector<sim::RtItem> top = ReadMenu(GetMenu(main));
        if (!sim::ResolveMenuCommand(dfm, top, "PrjMngrMnu", menu, required, item, id, why)) return false;
        Log("menu id %s=%u dfmItems=%zu", item.c_str(), id, dfm.size());
        return true;
    }

    // A COM call may dispatch messages. Check the target before the first reload and again after each call.
    bool CheckEditorTarget(const OpRec& op) {
        if (!project_.open) { CompleteOp(op.id, "failed", E_NOPROJECT, Tr("No project is open."), ""); return false; }
        if (!ProjectMatches(op.groupPath, op.projectName)) {
            CompleteOp(op.id, "failed", E_STALE, Tr("The open project does not match expected ({0}, {1}).", {U8(project_.groupPath), U8(project_.projectName)}), "");
            return false;
        }
        return true;
    }

    bool ReloadEditors(const OpRec& op) {
        if (!CheckEditorTarget(op)) return false;
        std::string failed;
        for (auto& f : op.changed) {
            std::string a = Narrow(f, CP_ACP);
            HRESULT hr = HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND);
            if (FileExists(f)) {
                uiDepth_++;
                hr = te_->UpdateTextEditorFile((LPSTR)a.c_str(), VARIANT_FALSE);
                uiDepth_--;
                if (!CheckEditorTarget(op)) return false;
            }
            Log("%s op=%s UpdateTextEditorFile(%s) hr=0x%08lx", op.kind.c_str(), op.id.c_str(), U8(f).c_str(), (unsigned long)hr);
            if (FAILED(hr)) failed += (failed.empty() ? "" : ", ") + U8(f) + " (" + HrHex(hr) + ")";
        }
        if (failed.empty()) return true;
        CompleteOp(op.id, "failed", E_INTERNAL, Tr("The files cannot be reloaded: {0}", {failed}), "editorReloadFailed");
        return false;
    }

    void ExecBuild(const OpRec& op) {
        if (!ReloadEditors(op)) return;
        // full build: the command id of "Přeložit vše", computed from TMAINFORM of the running Mosaic.exe and verified
        // against the whole runtime submenu Program (sim::ResolveMenuCommand); nothing is sent when it does not match
        unsigned buildAllId = 0;
        HWND main = nullptr;
        if (op.fullBuild) {
            std::string why;
            main = FindMainWindow(uiTid_);
            if (!main || !ResolveMainMenuCommand(main, "ProgramMenu", {"Program_BuildAll", "Program_Compile", "Program_SendCode"},
                                                 "Program_BuildAll", buildAllId, why)) {
                Log("build op=%s full: menu not verified: %s", op.id.c_str(), why.c_str());
                CompleteOp(op.id, "failed", E_UNSUPPORTED, Tr("The item \"Build all\" (Program_BuildAll) cannot be determined unambiguously in the Mosaic menu: {0}.", {why}), "menuNotVerified");
                return;
            }
        }
        if (!CheckEditorTarget(op)) return;
        // 3. API build context, 4. Compile (standard build = GUI Přeložit, X-3) or the menu command (full build)
        apiBuildId_ = op.buildId; apiOpId_ = op.id; apiTaken_ = false; apiMode_ = op.fullBuild ? "full" : "standard";
        int w = 0, e = 0;
        double t0 = Ms();
        HRESULT hr = S_OK;
        if (op.fullBuild) {
            // synchronous on the UI thread like Compile: the menu handler compiles before SendMessage returns
            Log("api build buildId=%s op=%s WM_COMMAND Program_BuildAll id=%u", op.buildId.c_str(), op.id.c_str(), buildAllId);
            uiDepth_++;
            SendMessageW(main, WM_COMMAND, MAKEWPARAM(buildAllId, 0), 0);
            // the command returns no counts: the result is GetProgramCompiledOK (S_FALSE and one error when it failed)
            VARIANT_BOOL ok = VARIANT_FALSE;
            HRESULT okHr = compiler_->GetProgramCompiledOK(&ok);
            uiDepth_--;
            if (FAILED(okHr)) hr = okHr;
            else if (ok == VARIANT_FALSE) { hr = S_FALSE; e = 1; }
            Log("api build buildId=%s full GetProgramCompiledOK hr=0x%08lx ok=%d", op.buildId.c_str(), (unsigned long)okHr, (int)(ok != VARIANT_FALSE));
            BuildRecord* fb = Find(op.buildId);
            if (fb && SUCCEEDED(okHr)) fb->programCompiledOk = ok != VARIANT_FALSE ? 1 : 0;
        } else {
            Log("api build buildId=%s op=%s Compile called", op.buildId.c_str(), op.id.c_str());
            uiDepth_++;
            hr = compiler_->Compile(&w, &e);
            uiDepth_--;
        }
        double ms = Ms() - t0;
        bool taken = apiTaken_;
        apiBuildId_.clear(); apiOpId_.clear(); apiTaken_ = false; apiMode_ = "standard";
        BuildRecord* b = Find(op.buildId);
        if (!b || !taken) {
            // Compile did not start a build (no OnStartCompiling): record facts without gate
            BuildRecord n;
            n.buildId = op.buildId; n.origin = "api"; n.mode = op.fullBuild ? "full" : "standard"; n.operationId = op.id;
            n.startedAt = NowIso();
            n.groupPath = project_.groupPath; n.groupDir = project_.groupDir; n.projectName = project_.projectName; n.projectDir = project_.projectDir;
            n.epochAtStart = project_.epoch;
            n.artifactPath = project_.projectDir + L"\\" + project_.projectName + L".prg";
            n.before.measured = false;
            Remember(n);
            b = &history_.back();
        }
        if (currentId_ == b->buildId) currentId_.clear();
        // 5. facts: hresult, counts, artifact state once (attempts = 1), writerFree (X-1: ready after Compile)
        b->compileRan = true;
        b->compileHr = hr;
        b->warnings = w;
        b->errors = FrontendMissing(*b) ? std::max(1, e) : e;
        b->after = GetFileState(b->artifactPath, true);
        b->attempts = 1;
        if (b->phase == "compiling") b->phase = "finalizing";
        Log("api build buildId=%s Compile hr=0x%08lx warnings=%d errors=%d compileMs=%.1f link=%d end=%d artifactAfter=%s",
            b->buildId.c_str(), (unsigned long)hr, w, e, ms, (int)b->cbLink, (int)b->cbEnd, FileStateText(b->after).c_str());
        Finalize(*b);
    }

    // editor.reload (4.4): the editors take over the content of the files on disk, without asking (as changedFiles of
    // build.start). Unsaved changes in such an editor are lost; COM offers no way to detect them. Nothing is written.
    void ExecReload(const OpRec& op) {
        if (ReloadEditors(op)) CompleteOp(op.id, "ok", 0, "", "");
    }

    void ExecOpen(const OpRec& op) {
        if (project_.open) {
            if (CanonicalPath(op.groupPath) != CanonicalPath(project_.groupPath)) {
                CompleteOp(op.id, "failed", E_GROUPOPEN, Tr("Another project group is open: {0}", {U8(project_.groupPath)}), "");
                return;
            }
            // same group already open: only select the project when requested
            if (op.projectName.empty() || SameName(op.projectName, project_.projectName)) { CompleteOp(op.id, "ok", 0, "", ""); return; }
            SelectProject(op);
            return;
        }
        if (!mx_) { CompleteOp(op.id, "failed", E_UNSUPPORTED, Tr("IMxControlPrjMngr is not available."), ""); return; }
        std::wstring plc = PlcOfGroupFile(op.groupPath, op.projectName);
        std::wstring shownName = op.projectName;
        if (shownName.empty() && !plc.empty()) {
            size_t a = plc.find_last_of(L"\\/"), b = plc.find_last_of(L'.');
            shownName = plc.substr(a == std::wstring::npos ? 0 : a + 1, b == std::wstring::npos || b < a + 1 ? std::wstring::npos : b - a - 1);
        }
        if (IoConfigRefused(op, plc, shownName)) return;
        std::string acp = Narrow(op.groupPath, CP_ACP);
        int ix = -1;
        uiDepth_++;
        HRESULT hr = mx_->LoadGroupFile((LPSTR)acp.c_str(), &ix);
        uiDepth_--;
        Log("project.open op=%s LoadGroupFile(%s) hr=0x%08lx activeIx=%d", op.id.c_str(), U8(op.groupPath).c_str(), (unsigned long)hr, ix);
        if (hr == E_PENDING) { CommunicationOn(op.id); return; }
        if (FAILED(hr)) { CompleteOp(op.id, "failed", E_INTERNAL, Tr("LoadGroupFile failed ({0}).", {HrHex(hr)}), ""); return; }
        if (!op.projectName.empty()) {
            std::string name = Narrow(op.projectName, CP_ACP);
            int nix = -1;
            uiDepth_++;
            HRESULT h2 = pm_->GetNameIx((LPSTR)name.c_str(), &nix);
            uiDepth_--;
            Log("project.open op=%s GetNameIx(%s) hr=0x%08lx ix=%d", op.id.c_str(), U8(op.projectName).c_str(), (unsigned long)h2, nix);
            if (FAILED(h2) || nix < 0) {
                EnsureGroupRefreshed(acp);
                CompleteOp(op.id, "failed", E_NOTFOUND, Tr("The project {0} is not in the group.", {U8(op.projectName)}), "");
                return;
            }
            ix = nix;
        }
        if (ix >= 0) {
            // read before SetCurProject: when Mosaic refuses the project it closes the group
            int iocfg = IoCfgOfFile(plc.empty() ? ProjectFileAt(ix) : plc);
            uiDepth_++;
            HRESULT h3 = mx_->SetCurProject(ix, VARIANT_FALSE);   // EnableCommunication = FALSE (4.4, 12.2)
            uiDepth_--;
            Log("project.open op=%s SetCurProject(%d, FALSE) hr=0x%08lx", op.id.c_str(), ix, (unsigned long)h3);
            if (h3 == E_PENDING) { EnsureGroupRefreshed(acp); CommunicationOn(op.id); return; }
            if (FAILED(h3)) {
                EnsureGroupRefreshed(acp);
                CompleteOp(op.id, "failed", E_INTERNAL, prj::OpenFailedMessage(U8(shownName), HrHex(h3), iocfg), "openFailed");
                return;
            }
        }
        EnsureGroupRefreshed(acp);
        if (project_.open && CanonicalPath(op.groupPath) == CanonicalPath(project_.groupPath) &&
            (op.projectName.empty() || SameName(op.projectName, project_.projectName)))
            CompleteOp(op.id, "ok", 0, "", "");
        else
            CompleteOp(op.id, "failed", E_INTERNAL, Tr("The group was not opened (project: {0}).", {U8(project_.projectName)}), "");
    }

    // IO configuration mode of this Mosaic process: 1 IOConfigurator, 0 SelectPlc, -1 unknown.
    // Read only on the qualified image, from two bytes of its data section: the current mode (VA 0xAC8C69) and the flag
    // "every project is IOConfigurator" (VA 0xAC8C6A). TMainForm::DoOpenProject compares them with [ioconfig] iocfg.
    static constexpr DWORD kRvaIoCfgMode = 0x6C8C69, kRvaIoCfgForce = 0x6C8C6A;
    int IoConfigMode(int* force = nullptr) const {
        if (force) *force = -1;
        if (!qualified_) return -1;
        const BYTE* base = (const BYTE*)GetModuleHandleW(nullptr);
        if (!base) return -1;
        MEMORY_BASIC_INFORMATION mbi = {};
        const BYTE* at = base + kRvaIoCfgMode;
        if (!VirtualQuery(at, &mbi, sizeof(mbi)) || mbi.State != MEM_COMMIT || mbi.AllocationBase != base ||
            !(mbi.Protect & (PAGE_READWRITE | PAGE_READONLY | PAGE_WRITECOPY)) || (mbi.Protect & PAGE_GUARD) ||
            (const BYTE*)mbi.BaseAddress + mbi.RegionSize < base + kRvaIoCfgForce + 1) return -1;
        BYTE m = at[0], f = base[kRvaIoCfgForce];
        if (m > 1 || f > 1) return -1;
        if (force) *force = f;
        return m;
    }

    // [ioconfig] iocfg of a .PLC (prj::IoCfgOfPlc), -1 when it cannot be read.
    static int IoCfgOfFile(const std::wstring& plc) {
        std::string text;
        if (plc.empty() || !ReadFileBytes(plc, text, 1024 * 1024)) return -1;
        return prj::IoCfgOfPlc(text);
    }

    // .PLC of a project of a group file that is not open yet; "" when the group file does not name it or the file does
    // not exist. Relative entries are relative to the group directory, <dir of .mpr>\<name of .mpr> (GetGroupDir).
    static std::wstring PlcOfGroupFile(const std::wstring& group, const std::wstring& project) {
        std::string mpr;
        if (!ReadFileBytes(group, mpr, 1024 * 1024)) return L"";
        std::string rel = prj::PlcOfGroupProject(mpr, Narrow(project, CP_ACP));
        if (rel.empty()) return L"";
        std::wstring r = Wide(rel, CP_ACP);
        if (!IsAbsolutePath(r)) {
            size_t slash = group.find_last_of(L"\\/"), dot = group.find_last_of(L'.');
            std::wstring stem = dot != std::wstring::npos && (slash == std::wstring::npos || dot > slash) ? group.substr(0, dot) : group;
            r = stem + L"\\" + r;
        }
        return FileExists(r) ? r : L"";
    }

    std::wstring ProjectFileAt(int ix) {
        LPSTR p = nullptr;
        uiDepth_++;
        HRESULT hr = pm_ ? pm_->GetProjectFile(ix, &p) : E_NOINTERFACE;
        uiDepth_--;
        std::string s = TakeHostString(p);
        return SUCCEEDED(hr) ? Wide(s, CP_ACP) : L"";
    }

    // Refuses project.open / project.select before Mosaic is asked, when the project needs the other IO configuration
    // mode than this process has: SetCurProject would show the MessageBox "Cannot open project", wait for the user and
    // close the group. Unknown mode or unreadable .PLC: no decision, Mosaic decides.
    bool IoConfigRefused(const OpRec& op, const std::wstring& plc, const std::wstring& project) {
        int force = -1, mode = IoConfigMode(&force);
        int iocfg = IoCfgOfFile(plc);
        Log("%s op=%s ioconfig plc=%s iocfg=%d mode=%d force=%d", op.kind.c_str(), op.id.c_str(), U8(plc).c_str(), iocfg, mode, force);
        if (mode < 0 || iocfg < 0) return false;
        int need = prj::RequiredMode(iocfg, force);
        if (need == mode) return false;
        CompleteOp(op.id, "failed", E_INTERACTION, prj::IoConfigConflictMessage(U8(project), need, mode), "ioConfigMode");
        return true;
    }

    // The project cache follows Mosaic events; refresh explicitly when an expected event did not arrive.
    void EnsureGroupRefreshed(const std::string& groupAcp) {
        bool stale = !project_.open || CanonicalPath(Wide(groupAcp, CP_ACP)) != CanonicalPath(project_.groupPath);
        if (!stale && pm_) {
            std::wstring cur = PmString(&IXproProjectManager::GetCurProjectName);
            stale = !SameName(cur, project_.projectName);
        }
        if (stale) {
            if (groupArgAcp_.empty()) groupArgAcp_ = groupAcp;
            Refresh("mutation");
        }
    }

    void SelectProject(const OpRec& op) {
        std::string name = Narrow(op.projectName, CP_ACP);
        int ix = -1;
        uiDepth_++;
        HRESULT hr = pm_->GetNameIx((LPSTR)name.c_str(), &ix);
        uiDepth_--;
        if (FAILED(hr) || ix < 0) { CompleteOp(op.id, "failed", E_NOTFOUND, Tr("The project {0} is not in the group.", {U8(op.projectName)}), ""); return; }
        std::wstring plc = ProjectFileAt(ix);
        if (IoConfigRefused(op, plc, op.projectName)) return;
        uiDepth_++;
        HRESULT h2 = mx_ ? mx_->SetCurProject(ix, VARIANT_FALSE) : E_NOINTERFACE;   // EnableCommunication = FALSE
        uiDepth_--;
        Log("%s op=%s SetCurProject(%d, FALSE) hr=0x%08lx", op.kind.c_str(), op.id.c_str(), ix, (unsigned long)h2);
        if (h2 == E_PENDING) { CommunicationOn(op.id); return; }
        if (FAILED(h2)) {
            EnsureGroupRefreshed(Narrow(project_.groupPath, CP_ACP));
            CompleteOp(op.id, "failed", E_INTERNAL, prj::OpenFailedMessage(U8(op.projectName), HrHex(h2), IoCfgOfFile(plc)), "openFailed");
            return;
        }
        EnsureGroupRefreshed(Narrow(project_.groupPath, CP_ACP));
        if (SameName(project_.projectName, op.projectName)) CompleteOp(op.id, "ok", 0, "", "");
        else CompleteOp(op.id, "failed", E_INTERNAL, Tr("The active project is {0}.", {U8(project_.projectName)}), "");
    }

    void ExecSelect(const OpRec& op) {
        if (!project_.open) { CompleteOp(op.id, "failed", E_NOPROJECT, Tr("No project is open."), ""); return; }
        SelectProject(op);
    }

    // Mosaic refuses LoadGroupFile, SetCurProject and CloseGroupFile with E_PENDING while communication is on (4.4).
    void CommunicationOn(const std::string& opId) {
        CompleteOp(opId, "failed", E_BUSY, Tr("Communication with the PLC is on, the project cannot be changed: turn it off (in Mosaic PLC > Communication Off)."),
                   "communicationOn");
    }

    void ExecClose(const OpRec& op) {
        if (!project_.open) { CompleteOp(op.id, "ok", 0, "", ""); return; }
        if (!mx_) { CompleteOp(op.id, "failed", E_UNSUPPORTED, Tr("IMxControlPrjMngr is not available."), ""); return; }
        VARIANT_BOOL closed = VARIANT_FALSE;
        uiDepth_++;
        HRESULT hr = mx_->CloseGroupFile(VARIANT_FALSE, &closed);   // a Mosaic question appears as interaction, not confirmed
        uiDepth_--;
        Log("project.close op=%s CloseGroupFile(FALSE) hr=0x%08lx closed=%d", op.id.c_str(), (unsigned long)hr, (int)closed);
        if (hr == E_PENDING) { CommunicationOn(op.id); return; }
        if (SUCCEEDED(hr) && closed) {
            if (project_.open) { groupArgAcp_.clear(); Refresh("project.close"); }
            CompleteOp(op.id, "ok", 0, "", "");
        } else {
            CompleteOp(op.id, "failed", E_INTERACTION, Tr("Mosaic did not close the group ({0}).", {HrHex(hr)}), "");
        }
    }

    void ExecQuit(const OpRec& op) {
        HWND main = FindMainWindow(uiTid_);
        if (!main) { CompleteOp(op.id, "failed", E_INTERNAL, Tr("The main window was not found."), ""); return; }
        BOOL ok = PostMessageW(main, WM_CLOSE, 0, 0);   // like a user closing the window (ch. 16)
        Log("app.quit op=%s PostMessage(WM_CLOSE) ok=%d", op.id.c_str(), (int)ok);
        if (ok) CompleteOp(op.id, "ok", 0, "", ""); else CompleteOp(op.id, "failed", E_INTERNAL, Tr("PostMessage failed."), "");
    }

    // ---------------------------------------------------------------------------------------------
    // Pipe server (4.1)
    // ---------------------------------------------------------------------------------------------
    struct PipeArg { Bridge* br; HANDLE pipe; int index; };

    void StartPipe() {
        pipeName_ = L"\\\\.\\pipe\\TaktAutomation.v1." + FromU8(instanceId_);
        std::wstring sid = ProcessUserSid();
        if (sid.empty()) { Log("pipe: cannot get user SID, no pipe"); return; }
        // Creation needs FILE_CREATE_PIPE_INSTANCE (0x4) for the further instances; once all kPipeInstances exist (= the
        // instance limit), the DACL is replaced by one without it: read/write for the process user only.
        std::wstring sddlCreate = L"D:P(A;;0x0012019F;;;" + sid + L")";
        std::wstring sddlFinal = L"D:P(A;;0x0012019B;;;" + sid + L")";
        PSECURITY_DESCRIPTOR sd = nullptr;
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddlCreate.c_str(), SDDL_REVISION_1, &sd, nullptr)) {
            Log("pipe: security descriptor failed err=%lu, no pipe", GetLastError());
            return;
        }
        SECURITY_ATTRIBUTES sa = {sizeof(sa), sd, FALSE};
        std::vector<HANDLE> pipes;
        for (int i = 0; i < kPipeInstances; i++) {
            DWORD mode = PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED | (i == 0 ? FILE_FLAG_FIRST_PIPE_INSTANCE | WRITE_DAC : 0);
            HANDLE h = CreateNamedPipeW(pipeName_.c_str(), mode, PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
                                        kPipeInstances, 64 * 1024, 64 * 1024, 0, &sa);
            if (h == INVALID_HANDLE_VALUE) { Log("pipe: CreateNamedPipe #%d failed err=%lu", i, GetLastError()); break; }
            pipes.push_back(h);
        }
        LocalFree(sd);
        if (pipes.empty()) return;
        PSECURITY_DESCRIPTOR fsd = nullptr;
        if (ConvertStringSecurityDescriptorToSecurityDescriptorW(sddlFinal.c_str(), SDDL_REVISION_1, &fsd, nullptr)) {
            BOOL present = FALSE, def = FALSE; PACL dacl = nullptr;
            GetSecurityDescriptorDacl(fsd, &present, &dacl, &def);
            DWORD err = SetSecurityInfo(pipes[0], SE_KERNEL_OBJECT, DACL_SECURITY_INFORMATION | PROTECTED_DACL_SECURITY_INFORMATION,
                                        nullptr, nullptr, dacl, nullptr);
            Log("pipe: final DACL (no FILE_CREATE_PIPE_INSTANCE) err=%lu", err);
            LocalFree(fsd);
        }
        for (size_t i = 0; i < pipes.size(); i++) {
            PipeArg* a = new (std::nothrow) PipeArg{this, pipes[i], (int)i};
            if (!a) { CloseHandle(pipes[i]); continue; }
            AddRef();
            HANDLE t = CreateThread(nullptr, 0, PipeThreadProc, a, 0, nullptr);
            if (!t) { Release(); CloseHandle(pipes[i]); delete a; continue; }
            pipeThreads_.push_back(t);
        }
        Log("pipe %s instances=%zu threads=%zu", U8(pipeName_).c_str(), pipes.size(), pipeThreads_.size());
    }

    void StopPipe() {
        if (stop_) SetEvent(stop_);
        if (!pipeThreads_.empty()) {
            DWORD r = WaitForMultipleObjects((DWORD)pipeThreads_.size(), pipeThreads_.data(), TRUE, 500);
            Log("pipe stopped wait=%lu", r);
            for (HANDLE t : pipeThreads_) CloseHandle(t);
            pipeThreads_.clear();
        }
    }

    static DWORD WINAPI PipeThreadProc(void* p) {
        PipeArg* a = (PipeArg*)p;
        Bridge* br = a->br;
        try { br->PipeThread(a->pipe, a->index); } catch (...) { Log("pipe thread: exception"); }
        CloseHandle(a->pipe);
        delete a;
        br->Release();
        return 0;
    }

    // Overlapped I/O helper: waits for completion or stop; false on error/stop/timeout.
    bool WaitIo(HANDLE pipe, OVERLAPPED& ov, BOOL started, DWORD& bytes, DWORD timeoutMs) {
        if (!started && GetLastError() != ERROR_IO_PENDING) return false;
        HANDLE hs[2] = {ov.hEvent, stop_};
        DWORD w = WaitForMultipleObjects(2, hs, FALSE, timeoutMs);
        if (w != WAIT_OBJECT_0) { CancelIoEx(pipe, &ov); GetOverlappedResult(pipe, &ov, &bytes, TRUE); return false; }
        return GetOverlappedResult(pipe, &ov, &bytes, FALSE) != FALSE;
    }

    bool WriteLine(HANDLE pipe, HANDLE ev, std::string s) {
        s += '\n';
        size_t off = 0;
        while (off < s.size()) {
            OVERLAPPED ov = {}; ov.hEvent = ev; ResetEvent(ev);
            DWORD n = 0;
            BOOL ok = WriteFile(pipe, s.data() + off, (DWORD)std::min<size_t>(s.size() - off, 64 * 1024), nullptr, &ov);
            if (!WaitIo(pipe, ov, ok, n, 10000) || n == 0) return false;
            off += n;
        }
        return true;
    }

    void ServeClient(HANDLE pipe, HANDLE ev, int index) {
        std::string acc;
        std::vector<char> buf(64 * 1024);
        std::string client;
        for (;;) {
            OVERLAPPED ov = {}; ov.hEvent = ev; ResetEvent(ev);
            DWORD n = 0;
            BOOL ok = ReadFile(pipe, buf.data(), (DWORD)buf.size(), nullptr, &ov);
            if (!WaitIo(pipe, ov, ok, n, INFINITE) || n == 0) return;
            acc.append(buf.data(), n);
            size_t start = 0;
            for (;;) {
                size_t nl = acc.find('\n', start);
                if (nl == std::string::npos) break;
                std::string line = acc.substr(start, nl - start);
                start = nl + 1;
                if (!line.empty() && line.back() == '\r') line.pop_back();
                if (line.empty()) continue;
                if (line.size() > kMaxMessage) {
                    WriteLine(pipe, ev, ErrorResponse("null", E_INVALID_REQUEST, Tr("The message is larger than 1 MiB."), ""));
                    Log("pipe #%d: message over 1 MiB, connection closed", index);
                    return;
                }
                std::string resp = HandleRequest(line, client);
                if (!resp.empty() && !WriteLine(pipe, ev, resp)) return;
            }
            acc.erase(0, start);
            if (acc.size() > kMaxMessage) {
                WriteLine(pipe, ev, ErrorResponse("null", E_INVALID_REQUEST, Tr("The message is larger than 1 MiB."), ""));
                Log("pipe #%d: message over 1 MiB without end of line, connection closed", index);
                return;
            }
        }
    }

    // ---------------------------------------------------------------------------------------------
    // JSON-RPC 2.0 (4.4, 4.5) - pipe threads, answered from the snapshot
    // ---------------------------------------------------------------------------------------------
    static std::string ErrorResponse(const std::string& id, int code, const std::string& msg, const std::string& reason) {
        minijson::Writer w;
        w.obj().s("jsonrpc", "2.0").raw("id", id);
        w.obj("error").n("code", code).s("message", msg);
        w.obj("data").s("name", ErrName(code));
        if (!reason.empty()) w.s("reason", reason);
        w.end().end().end();
        return w.out;
    }
    static std::string ResultResponse(const std::string& id, const std::string& resultJson) {
        minijson::Writer w;
        w.obj().s("jsonrpc", "2.0").raw("id", id).raw("result", resultJson).end();
        return w.out;
    }

    struct RpcError { int code; std::string msg, reason; };

    std::string HandleRequest(const std::string& line, std::string& client) {
        minijson::Value req;
        if (!minijson::Parser::Parse(line, req)) return ErrorResponse("null", E_PARSE, Tr("Invalid JSON."), "");
        if (!req.isObject()) return ErrorResponse("null", E_INVALID_REQUEST, Tr("The request must be an object (V1 does not use batches)."), "");
        const minijson::Value* idv = req.get("id");
        bool notification = idv == nullptr;
        std::string id = idv ? minijson::Serialize(*idv) : "null";
        if (idv && !(idv->isString() || idv->isNumber() || idv->isNull())) return ErrorResponse("null", E_INVALID_REQUEST, Tr("Invalid id."), "");
        if (req.getString("jsonrpc") != "2.0") return notification ? "" : ErrorResponse(id, E_INVALID_REQUEST, Tr("jsonrpc must be \"2.0\"."), "");
        const minijson::Value* mv = req.get("method");
        if (!mv || !mv->isString()) return notification ? "" : ErrorResponse(id, E_INVALID_REQUEST, Tr("method is missing."), "");
        if (notification) return "";   // notifications are not used in V1 (4.1)
        static const minijson::Value empty = [] { minijson::Value v; v.type = minijson::Type::Object; return v; }();
        const minijson::Value* params = req.get("params");
        if (params && params->isNull()) params = nullptr;
        if (params && !params->isObject()) return ErrorResponse(id, E_PARAMS, Tr("params must be an object."), "");
        const minijson::Value& p = params ? *params : empty;
        std::string result;
        RpcError err = {0, "", ""};
        const std::string& m = mv->str;
        try {
            if (m == "hello") err = Hello(p, client, result);
            else if (m == "instance.status") result = StatusJson();
            else if (m == "operation.get") err = OperationGet(p, result);
            else if (m == "operation.cancel") err = OperationCancel(p, result);
            else if (m == "build.get") err = BuildGet(p, result);
            else if (m == "build.list") err = BuildList(p, result);
            else if (m == "simulator.status") {
                if (!simCapable_) err = {E_UNSUPPORTED, Tr("The simulator is not supported for this Mosaic instance."), ""};
                else result = SimStatusJson();
            }
            else if (m == "plc.status") {
                if (!simCapable_) err = {E_UNSUPPORTED, Tr("The upload to a PLC is not supported for this Mosaic instance."), ""};
                else result = PlcStatusJson();
            }
            else if (m == "project.open" || m == "project.select" || m == "project.close" || m == "build.start" || m == "app.quit" ||
                     m == "editor.reload" ||
                     m == "simulator.connect" || m == "simulator.deploy" || m == "simulator.run" || m == "simulator.halt" ||
                     m == "plc.deploy")
                err = AcceptMutation(m, p, result);
            else err = {E_METHOD, Tr("Unknown method {0}.", {m}), ""};
        } catch (...) {
            err = {E_INTERNAL, Tr("Internal error of the Bridge."), ""};
        }
        if (err.code) {
            if (err.code != E_METHOD) Log("rpc %s -> error %s %s", m.c_str(), ErrName(err.code), err.msg.c_str());
            return ErrorResponse(id, err.code, err.msg, err.reason);
        }
        return ResultResponse(id, result);
    }

    RpcError Hello(const minijson::Value& p, std::string& client, std::string& result) {
        const minijson::Value* c = p.get("client");
        std::string name = c ? c->getString("name") : "", ver = c ? c->getString("version") : "";
        int pv = (int)p.getNumber("protocolVersion", -1);
        if (client.empty() || client != name + "/" + ver) {
            client = name + "/" + ver;
            Log("rpc hello client=%s protocolVersion=%d", client.c_str(), pv);
        }
        if (pv != kProtocolVersion) return {E_PROTOCOL, Tr("The Bridge supports protocol version 1."), ""};
        result = instanceInfoJson_;
        return {0, "", ""};
    }

    static void WriteProject(minijson::Writer& w, const char* key, const ProjectCache& pc, bool conflict) {
        if (!pc.open) { w.null(key); return; }
        w.obj(key).s("groupPath", U8(pc.groupPath)).s("groupDir", U8(pc.groupDir)).s("projectName", U8(pc.projectName))
            .s("projectDir", U8(pc.projectDir)).s("projectFile", U8(pc.projectFile)).n("projectEpoch", pc.epoch).b("conflict", conflict).end();
    }

    std::string StatusJson() {
        ModalInfo mi = ComputeModal(uiTid_);
        ProjectCache pc; bool conflict, closing, post; std::string activeOp, pendingOp, activeBuild;
        {
            Lock l(&snapLock_);
            pc = snap_.project; conflict = snap_.conflict; closing = snap_.closing; post = snap_.postBuildRunning;
            activeOp = snap_.activeOpId; pendingOp = snap_.pendingOpId; activeBuild = snap_.activeBuildId;
            if (!snap_.simActiveOp.empty()) {   // 3.9 during simulator operations: stable titled windows only
                mi.has = snap_.simInterHas; mi.cls = snap_.simInterClass; mi.caption = snap_.simInterCaption; mi.texts = snap_.simInterTexts;
            }
        }
        const char* state = closing ? "closing" : (!activeOp.empty() || !pendingOp.empty() || !activeBuild.empty() || post) ? "busy" : "idle";
        minijson::Writer w;
        w.obj().s("state", state).b("modal", mi.modal);
        WriteInteraction(w, "interaction", mi.modal && mi.has, mi.cls, mi.caption, mi.texts);
        WriteProject(w, "project", pc, conflict);
        w.so("activeOperationId", !activeOp.empty() ? activeOp : pendingOp).so("activeBuildId", activeBuild);
        w.so("ioConfigMode", prj::ModeJson(IoConfigMode())).end();
        return w.out;
    }

    static std::string OpJson(const OpRec& o, const ModalInfo& live) {
        minijson::Writer w;
        w.obj().s("operationId", o.id).s("kind", o.kind).s("state", o.state).so("result", o.result);
        if (o.errCode) {
            w.obj("error").n("code", o.errCode).s("name", ErrName(o.errCode)).s("message", o.errMsg);
            if (!o.errReason.empty()) w.s("reason", o.errReason);
            if (!o.errReasons.empty()) {
                w.arr("reasons");
                for (auto& r : o.errReasons) w.s(nullptr, r);
                w.endArr();
            }
            w.end();
        } else w.null("error");
        w.so("buildId", o.buildId).s("acceptedAt", o.acceptedAt).so("startedAt", o.startedAt).so("completedAt", o.completedAt);
        if (o.state != "completed") WriteInteraction(w, "interaction", live.modal && live.has, live.cls, live.caption, live.texts);
        else WriteInteraction(w, "interaction", o.hasInteraction, o.interClass, o.interCaption, o.interTexts);
        if (IsSimKind(o.kind)) w.raw("simulator", o.simJson); else w.null("simulator");
        w.end();
        return w.out;
    }

    RpcError OperationGet(const minijson::Value& p, std::string& result) {
        std::string id = p.getString("operationId");
        if (id.empty()) return {E_PARAMS, Tr("operationId is missing."), ""};
        OpRec o;
        {
            Lock l(&snapLock_);
            OpRec* f = FindOpLocked(id);
            if (!f) return {E_NOTFOUND, Tr("The operation {0} is not known.", {id}), ""};
            o = *f;
        }
        ModalInfo mi;
        if (o.state != "completed") {
            mi = ComputeModal(uiTid_);
            Lock l(&snapLock_);
            if (snap_.simActiveOp == o.id) {
                mi.has = snap_.simInterHas; mi.cls = snap_.simInterClass; mi.caption = snap_.simInterCaption; mi.texts = snap_.simInterTexts;
            }
        }
        result = OpJson(o, mi);
        return {0, "", ""};
    }

    RpcError OperationCancel(const minijson::Value& p, std::string& result) {
        std::string id = p.getString("operationId");
        if (id.empty()) return {E_PARAMS, Tr("operationId is missing."), ""};
        const char* effect = "none";
        bool removed = false;
        {
            Lock l(&snapLock_);
            OpRec* o = FindOpLocked(id);
            if (!o) return {E_NOTFOUND, Tr("The operation {0} is not known.", {id}), ""};
            if (o->state == "queued" && snap_.pendingOpId == id) {
                removed = true;
                effect = "removedFromQueue";
            } else if (o->state == "running" && o->kind == "build" && snap_.activeBuildId == o->buildId && snap_.activeBuildPhase == "gate") {
                SetEvent(gateCancel_);
                effect = "gateTerminated";
            }
        }
        if (removed) CompleteOp(id, "cancelled", 0, "", "");
        Log("rpc operation.cancel id=%s effect=%s", id.c_str(), effect);
        minijson::Writer w;
        w.obj().s("effect", effect).end();
        result = w.out;
        return {0, "", ""};
    }

    RpcError BuildGet(const minijson::Value& p, std::string& result) {
        std::string id = p.getString("buildId");
        if (id.empty()) return {E_PARAMS, Tr("buildId is missing."), ""};
        Lock l(&snapLock_);
        for (auto& f : snap_.facts) if (f.first == id) { result = f.second; return {0, "", ""}; }
        return {E_NOTFOUND, Tr("The build {0} is not known (the Bridge keeps the last 32).", {id}), ""};
    }

    RpcError BuildList(const minijson::Value& p, std::string& result) {
        const minijson::Value* lv = p.get("limit");
        int limit = 32;
        if (lv) {
            if (!lv->isNumber() || lv->num < 1 || lv->num > 32 || lv->num != (int)lv->num) return {E_PARAMS, Tr("limit must be an integer 1..32."), ""};
            limit = (int)lv->num;
        }
        std::string out = "[";
        Lock l(&snapLock_);
        int n = 0;
        for (auto it = snap_.facts.rbegin(); it != snap_.facts.rend() && n < limit; ++it, ++n) {
            if (n) out += ',';
            out += it->second;
        }
        out += ']';
        result = out;
        return {0, "", ""};
    }

    static bool ParsePath(const minijson::Value& v, const char* key, std::wstring& out, bool required, RpcError& err) {
        const minijson::Value* x = v.get(key);
        if (!x || x->isNull()) { if (required) err = {E_PARAMS, Tr("{0} is missing.", {key}), ""}; return !required; }
        if (!x->isString() || x->str.empty()) { err = {E_PARAMS, Tr("{0} must be a non-empty string.", {std::string(key)}), ""}; return false; }
        out = FromU8(x->str);
        return true;
    }

    // Parameters of the simulator mutations (12.3.1). restart has no default; the Bridge never chooses it.
    static RpcError ParseSimParams(const std::string& method, const minijson::Value& p, OpRec& op) {
        RpcError err = {0, "", ""};
        const minijson::Value* ex = p.get("expected");
        if (ex && !ex->isNull()) {
            if (!ex->isObject()) return {E_PARAMS, Tr("expected must be an object {groupPath, projectName}."), ""};
            if (!ParsePath(*ex, "groupPath", op.groupPath, true, err)) return err;
            if (!ParsePath(*ex, "projectName", op.projectName, true, err)) return err;
        } else if (method == "simulator.deploy" || method == "plc.deploy") return {E_PARAMS, Tr("expected {groupPath, projectName} is missing."), ""};
        bool deployLike = method == "simulator.deploy" || method == "plc.deploy";
        if (deployLike || method == "simulator.run") {
            const minijson::Value* r = p.get("restart");
            if (!r || !r->isString() || sim::RestartFromName(r->str) == sim::RestartNone_)
                return {E_PARAMS, Tr("restart is required: cold, warm or none."), ""};
            op.restart = sim::RestartFromName(r->str);
        }
        if (deployLike) {
            const minijson::Value* id = p.get("buildId");
            if (!id || !id->isString() || id->str.empty() || id->str.size() > 64) return {E_PARAMS, Tr("buildId is missing."), ""};
            op.buildId = id->str;
            const minijson::Value* run = p.get("run");
            if (!run || run->type != minijson::Type::Bool) return {E_PARAMS, Tr("run must be true or false."), ""};
            op.runAfter = run->b;
            // Z-70: neither has a default; "online" never falls back to a standard send on its own
            const minijson::Value* m = p.get("method");
            if (!m || !m->isString() || (m->str != "standard" && m->str != "online"))
                return {E_PARAMS, Tr("method is required: standard or online."), ""};
            op.method = m->str == "online" ? 1 : 0;
            // an online change of a physical PLC was never qualified: only the whole program is sent
            if (method == "plc.deploy" && op.method != 0) return {E_PARAMS, Tr("Only method=standard can be uploaded to a physical PLC."), ""};
            const minijson::Value* u = p.get("ifOnlineUnavailable");
            bool hasU = u && !u->isNull();
            if (op.method == 1) {
                if (!hasU || !u->isString() || (u->str != "fail" && u->str != "standard"))
                    return {E_PARAMS, Tr("ifOnlineUnavailable is required with method=online: fail or standard."), ""};
                op.ifOnlineUnavailable = u->str == "standard" ? 1 : 0;
                if (!op.runAfter) return {E_PARAMS, Tr("run=false can be used only with method=standard."), ""};
            } else if (hasU) return {E_PARAMS, Tr("ifOnlineUnavailable can be used only with method=online."), ""};
            // X-6: optional, default fail. The Bridge never replaces a program of another name unless asked to.
            const minijson::Value* n = p.get("ifProgramNameDiffers");
            if (n && !n->isNull()) {
                if (!n->isString() || (n->str != "fail" && n->str != "replace"))
                    return {E_PARAMS, Tr("ifProgramNameDiffers must be fail or replace."), ""};
                op.ifProgramNameDiffers = n->str == "replace" ? 1 : 0;
            }
            const minijson::Value* a = p.get("artifact");
            if (!a || !a->isObject()) return {E_PARAMS, Tr("artifact {path, size, mtime} is missing."), ""};
            if (!ParsePath(*a, "path", op.artifactPath, true, err)) return err;
            const minijson::Value* size = a->get("size");
            const minijson::Value* mtime = a->get("mtime");
            if (!size || !size->isNumber() || size->num < 0 || size->num > 1e12) return {E_PARAMS, Tr("artifact.size must be a non-negative number."), ""};
            op.artifactSize = (ULONGLONG)size->num;
            char* end = nullptr;
            if (!mtime || !mtime->isString() || mtime->str.empty()) return {E_PARAMS, Tr("artifact.mtime must be FILETIME as a string."), ""};
            op.artifactMtime = _strtoui64(mtime->str.c_str(), &end, 10);
            if (!end || *end) return {E_PARAMS, Tr("artifact.mtime must be FILETIME as a string."), ""};
        }
        if (method == "plc.deploy") {
            // the target the client verified (allow-list, .PLC, IDENT); the Bridge compares it with the .PLC and Mosaic's memory
            const minijson::Value* t = p.get("target");
            if (!t || !t->isObject()) return {E_PARAMS, Tr("target {address, port} is missing."), ""};
            std::string ip;
            if (!sim::ParseIpv4(t->getString("address"), ip)) return {E_PARAMS, Tr("target.address must be an IPv4 address."), ""};
            const minijson::Value* port = t->get("port");
            if (!port || !port->isNumber() || port->num < 1 || port->num > 65535 || port->num != (int)port->num)
                return {E_PARAMS, Tr("target.port must be an integer 1..65535."), ""};
            op.targetIp = ip;
            op.targetPort = (int)port->num;
        }
        return {0, "", ""};
    }

    // Absolute paths representable in the code page of Mosaic (3.8).
    static RpcError ParseFileList(const minijson::Value& a, const char* name, std::vector<std::wstring>& out) {
        std::string n = name;
        for (auto& f : a.arr) {
            if (!f.isString()) return {E_PARAMS, Tr("{0} must contain strings.", {n}), ""};
            std::wstring w = FromU8(f.str);
            if (!IsAbsolutePath(w)) return {E_PARAMS, Tr("{0}: the path must be absolute: {1}", {n, f.str}), ""};
            bool lossy = false; Narrow(w, CP_ACP, &lossy);
            if (lossy) return {E_PARAMS, Tr("{0}: the path cannot be represented in the code page of Mosaic: {1}", {n, f.str}), ""};
            // Reject a missing file even for --no-wait. ReloadEditors checks again when the UI takes the request.
            if (!FileExists(w)) return {E_PARAMS, Tr("{0}: the file does not exist: {1}", {n, f.str}), ""};
            out.push_back(w);
        }
        return {0, "", ""};
    }

    // Mutations (3.6): queue of capacity 1; Busy when occupied or while a build/post-build runs.
    RpcError AcceptMutation(const std::string& method, const minijson::Value& p, std::string& result) {
        OpRec op;
        op.kind = method == "build.start" ? "build" : method;
        RpcError err = {0, "", ""};
        if (IsSimKind(method)) {
            if (!simCapable_) return {E_UNSUPPORTED, Tr("The simulator is not supported for this Mosaic instance."), ""};
            err = ParseSimParams(method, p, op);
            if (err.code) return err;
        } else if (method == "project.open") {
            if (!ParsePath(p, "groupPath", op.groupPath, true, err)) return err;
            if (!ParsePath(p, "projectName", op.projectName, false, err)) return err;
            if (!IsAbsolutePath(op.groupPath)) return {E_PARAMS, Tr("groupPath must be an absolute path."), ""};
            bool lossy = false; Narrow(op.groupPath, CP_ACP, &lossy);
            if (lossy) return {E_PARAMS, Tr("groupPath cannot be represented in the code page of Mosaic."), ""};
            if (!FileExists(op.groupPath)) return {E_PARAMS, Tr("The project group file does not exist: {0}", {U8(op.groupPath)}), ""};
        } else if (method == "project.select") {
            if (!ParsePath(p, "projectName", op.projectName, true, err)) return err;
        } else if (method == "editor.reload") {
            const minijson::Value* ex = p.get("expected");
            if (!ex || !ex->isObject()) return {E_PARAMS, Tr("expected {groupPath, projectName} is missing."), ""};
            if (!ParsePath(*ex, "groupPath", op.groupPath, true, err)) return err;
            if (!ParsePath(*ex, "projectName", op.projectName, true, err)) return err;
            const minijson::Value* fs = p.get("files");
            if (!fs || !fs->isArray() || fs->arr.empty() || fs->arr.size() > 1000)
                return {E_PARAMS, Tr("files must be a non-empty array (at most 1000 paths)."), ""};
            err = ParseFileList(*fs, "files", op.changed);
            if (err.code) return err;
        } else if (method == "build.start") {
            const minijson::Value* ex = p.get("expected");
            if (!ex || !ex->isObject()) return {E_PARAMS, Tr("expected {groupPath, projectName} is missing."), ""};
            if (!ParsePath(*ex, "groupPath", op.groupPath, true, err)) return err;
            if (!ParsePath(*ex, "projectName", op.projectName, true, err)) return err;
            const minijson::Value* md = p.get("mode");
            if (md && !md->isNull()) {
                if (!md->isString() || (md->str != "standard" && md->str != "full"))
                    return {E_PARAMS, Tr("mode must be \"standard\" or \"full\"."), ""};
                op.fullBuild = md->str == "full";
            }
            if (const minijson::Value* ch = p.get("changedFiles")) {
                if (!ch->isNull()) {
                    if (!ch->isArray() || ch->arr.size() > 1000) return {E_PARAMS, Tr("changedFiles must be an array (at most 1000 paths)."), ""};
                    err = ParseFileList(*ch, "changedFiles", op.changed);
                    if (err.code) return err;
                }
            }
        }
        {
            Lock l(&snapLock_);
            if (snap_.closing) return {E_CLOSING, Tr("Mosaic is closing."), ""};
            if (!snap_.pendingOpId.empty() || !snap_.activeOpId.empty()) return {E_BUSY, Tr("Another mutation is running."), "mutation"};
            if (!snap_.activeBuildId.empty() || snap_.postBuildRunning)
                return {E_BUSY, snap_.postBuildRunning ? Tr("The phase after the build is running.") : Tr("A build is running."), snap_.postBuildRunning ? "postBuild" : "build"};
            const ProjectCache& pc = snap_.project;
            if (method == "project.open" && pc.open && CanonicalPath(op.groupPath) != CanonicalPath(pc.groupPath))
                return {E_GROUPOPEN, Tr("Another project group is open: {0}", {U8(pc.groupPath)}), ""};
            if ((method == "project.select" || method == "build.start" || method == "editor.reload" || IsSimKind(method)) && !pc.open)
                return {E_NOPROJECT, Tr("No project is open."), ""};
            if ((method == "build.start" || method == "editor.reload") && (CanonicalPath(op.groupPath) != CanonicalPath(pc.groupPath) || !SameName(op.projectName, pc.projectName)))
                return {E_STALE, Tr("The open project is {0} / {1}.", {U8(pc.groupPath), U8(pc.projectName)}), ""};
            op.id = NewUuid();
            if (op.kind == "build") op.buildId = NewUuid();
            if (IsSimKind(op.kind)) {
                SimRun queued;
                queued.kind = op.kind;
                queued.phase = "queued";
                queued.restart = op.restart;
                queued.method = op.method;
                op.simJson = SimJson(queued);
            }
            op.acceptedAt = NowIso();
            op.acceptedTick = GetTickCount64();
            if (snap_.ops.size() >= 32) {
                // drop the oldest completed operation (pending/active ones are never dropped)
                for (auto it = snap_.ops.begin(); it != snap_.ops.end(); ++it)
                    if (it->state == "completed") { snap_.ops.erase(it); break; }
            }
            snap_.ops.push_back(op);
            snap_.pendingOpId = op.id;
        }
        Log("op accepted id=%s kind=%s buildId=%s group=%s project=%s changed=%zu", op.id.c_str(), op.kind.c_str(), op.buildId.c_str(),
            U8(op.groupPath).c_str(), U8(op.projectName).c_str(), op.changed.size());
        if (hwnd_) PostMessageW(hwnd_, WM_MB_DISPATCH, 0, 0);
        minijson::Writer w;
        w.obj().s("operationId", op.id);
        if (op.kind == "build") w.s("buildId", op.buildId);
        w.end();
        result = w.out;
        return {0, "", ""};
    }

#include "bridge_sim.inl"
};

void Bridge::PipeThread(HANDLE pipe, int index) {
    HANDLE ev = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    if (!ev) return;
    for (;;) {
        if (WaitForSingleObject(stop_, 0) == WAIT_OBJECT_0) break;
        OVERLAPPED ov = {}; ov.hEvent = ev; ResetEvent(ev);
        BOOL ok = ConnectNamedPipe(pipe, &ov);
        DWORD err = ok ? 0 : GetLastError();
        bool connected = false;
        if (ok || err == ERROR_PIPE_CONNECTED) connected = true;
        else if (err == ERROR_IO_PENDING) {
            HANDLE hs[2] = {ev, stop_};
            DWORD w = WaitForMultipleObjects(2, hs, FALSE, INFINITE);
            DWORD n = 0;
            if (w != WAIT_OBJECT_0) { CancelIoEx(pipe, &ov); GetOverlappedResult(pipe, &ov, &n, TRUE); break; }
            connected = GetOverlappedResult(pipe, &ov, &n, FALSE) != FALSE;
        } else {
            Log("pipe #%d: ConnectNamedPipe err=%lu", index, err);
            Sleep(100);
        }
        if (connected) {
            ServeClient(pipe, ev, index);
            FlushFileBuffers(pipe);
        }
        DisconnectNamedPipe(pipe);
    }
    CloseHandle(ev);
}

// ---------------------------------------------------------------------------------------------
// Class factory and exports (the contract of the Mosaic plugin loader)
// ---------------------------------------------------------------------------------------------
// coclass TaktBridge in TaktBridge.idl (first coclass of the embedded TYPELIB)
static const CLSID CLSID_TaktBridge = {0x23e28c48, 0x5cd7, 0x4115, {0xb3, 0xa4, 0xba, 0x8d, 0xc0, 0x99, 0x6e, 0x10}};

class Factory : public IClassFactory {
public:
    HRESULT __stdcall QueryInterface(REFIID iid, void** pp) override {
        if (!pp) return E_POINTER;
        if (iid == IID_IUnknown || iid == IID_IClassFactory) { *pp = this; return S_OK; }
        *pp = nullptr;
        return E_NOINTERFACE;
    }
    ULONG __stdcall AddRef() override { return 2; }
    ULONG __stdcall Release() override { return 1; }
    HRESULT __stdcall CreateInstance(IUnknown* outer, REFIID iid, void** pp) override {
        if (!pp) return E_POINTER;
        *pp = nullptr;
        if (outer) return CLASS_E_NOAGGREGATION;
        Bridge* b = new (std::nothrow) Bridge();
        if (!b) return E_OUTOFMEMORY;
        HRESULT hr = b->QueryInterface(iid, pp);
        if (SUCCEEDED(hr)) g_bridge = b;
        b->Release();
        return hr;
    }
    HRESULT __stdcall LockServer(BOOL) override { return S_OK; }
};
static Factory g_factory;

extern "C" HRESULT __stdcall DllGetClassObject(REFCLSID clsid, REFIID iid, void** pp) {
    if (!pp) return E_POINTER;
    *pp = nullptr;
    if (clsid != CLSID_TaktBridge) return CLASS_E_CLASSNOTAVAILABLE;
    return g_factory.QueryInterface(iid, pp);
}
extern "C" HRESULT __stdcall DllCanUnloadNow() { return g_objects == 0 ? S_OK : S_FALSE; }

BOOL WINAPI DllMain(HINSTANCE h, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_module = h;
        DisableThreadLibraryCalls(h);
        InitializeCriticalSection(&g_logLock);
        QueryPerformanceFrequency(&g_freq);
        QueryPerformanceCounter(&g_t0);
    }
    return TRUE;
}
