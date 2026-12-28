// sim_win32.h - Win32 helpers of the simulator operations: UDP port owners, reading dialog windows,
// resolving the runtime main menu. No COM here. winsock2.h must be included before windows.h.
#pragma once
#include "sim_resources.h"
#include <iphlpapi.h>

static const USHORT kSimPort = 61682;

// 12.3.2 point 2: owners of UDP port 61682 on IPv4 and IPv6. false = the table could not be read (never "no owner").
static bool UdpPortOwners(USHORT port, std::vector<DWORD>& pids) {
    pids.clear();
    for (int pass = 0; pass < 2; pass++) {
        ULONG family = pass == 0 ? AF_INET : AF_INET6;
        std::vector<BYTE> buf;
        ULONG size = 0, rc = ERROR_INSUFFICIENT_BUFFER;
        for (int attempt = 0; attempt < 5 && rc == ERROR_INSUFFICIENT_BUFFER; attempt++) {
            buf.resize(size ? size + 4096 : 16 * 1024);
            size = (ULONG)buf.size();
            rc = GetExtendedUdpTable(buf.data(), &size, FALSE, family, UDP_TABLE_OWNER_PID, 0);
        }
        if (rc != NO_ERROR) return false;
        if (family == AF_INET) {
            auto* t = (MIB_UDPTABLE_OWNER_PID*)buf.data();
            for (DWORD i = 0; i < t->dwNumEntries; i++)
                if (ntohs((u_short)t->table[i].dwLocalPort) == port) pids.push_back(t->table[i].dwOwningPid);
        } else {
            auto* t = (MIB_UDP6TABLE_OWNER_PID*)buf.data();
            for (DWORD i = 0; i < t->dwNumEntries; i++)
                if (ntohs((u_short)t->table[i].dwLocalPort) == port) pids.push_back(t->table[i].dwOwningPid);
        }
    }
    std::sort(pids.begin(), pids.end());
    pids.erase(std::unique(pids.begin(), pids.end()), pids.end());
    return true;
}
static bool OwnedOnlyBy(const std::vector<DWORD>& pids, DWORD pid) { return pids.size() == 1 && pids[0] == pid; }

struct ChildWindow { HWND hwnd; std::wstring cls, text; int left, top; DWORD style; bool enabled; int ctrlId; };
static BOOL CALLBACK SimEnumChildCb(HWND h, LPARAM l) { ((std::vector<HWND>*)l)->push_back(h); return TRUE; }

// Children of a dialog, read without sending messages (GetClassName, InternalGetWindowText, GetWindowRect).
static std::vector<ChildWindow> ReadChildren(HWND dialog) {
    std::vector<HWND> v;
    EnumChildWindows(dialog, SimEnumChildCb, (LPARAM)&v);
    std::vector<ChildWindow> out;
    for (HWND h : v) {
        if (!IsWindowVisible(h)) continue;
        wchar_t c[256] = L"", t[512] = L"";
        int nc = GetClassNameW(h, c, 256), nt = InternalGetWindowText(h, t, 512);
        RECT r = {};
        GetWindowRect(h, &r);
        out.push_back({h, std::wstring(c, nc > 0 ? nc : 0), std::wstring(t, nt > 0 ? nt : 0), r.left, r.top, (DWORD)GetWindowLongW(h, GWL_STYLE),
                       IsWindowEnabled(h) != FALSE, GetDlgCtrlID(h)});
    }
    return out;
}
static bool IsCheckLike(const ChildWindow& c) {
    if (c.cls.find(L"CheckBox") != std::wstring::npos || c.cls.find(L"RadioButton") != std::wstring::npos) return true;
    if (_wcsicmp(c.cls.c_str(), L"Button") == 0) {
        DWORD t = c.style & BS_TYPEMASK;
        return t == BS_CHECKBOX || t == BS_AUTOCHECKBOX || t == BS_3STATE || t == BS_AUTO3STATE || t == BS_RADIOBUTTON || t == BS_AUTORADIOBUTTON;
    }
    return false;
}
static sim::DialogDesc DescribeDialog(const std::wstring& cls, const std::wstring& caption, const std::vector<ChildWindow>& kids) {
    sim::DialogDesc d;
    d.cls = cls;
    d.caption = caption;
    for (auto& k : kids) {
        if (IsCheckLike(k)) d.checks.push_back({k.text, k.left, k.top, k.enabled});
        else if (k.cls == L"TButton") d.buttons.push_back({k.text, k.left, k.top, k.enabled});
        else if (_wcsicmp(k.cls.c_str(), L"Button") == 0) {
            DWORD t = k.style & BS_TYPEMASK;
            if (t == BS_PUSHBUTTON || t == BS_DEFPUSHBUTTON) d.winButtons.push_back({k.text, k.left, k.top, k.enabled, k.ctrlId});
        } else if (k.cls == L"TPanel") { if (!k.text.empty()) d.panels.push_back(k.text); }
        else if (_wcsicmp(k.cls.c_str(), L"Static") == 0) { if (!k.text.empty()) d.statics.push_back(k.text); }
        else if (k.cls == L"TStaticText") { if (!k.text.empty()) d.staticTexts.push_back(k.text); }
    }
    return d;
}

// The message list of D3 (Z-71): every line of the TListBox on the TTabSheet with the "Messages" text, read without any
// click, also while the list is hidden (the collapsed dialog). false = the list was not found or not read completely.
static bool ReadOnlineMessages(HWND dialog, const std::vector<sim::OnlineTexts>& online, std::vector<std::wstring>& lines) {
    lines.clear();
    std::vector<HWND> all;
    EnumChildWindows(dialog, SimEnumChildCb, (LPARAM)&all);
    HWND list = nullptr;
    int found = 0;
    for (HWND h : all) {
        wchar_t c[64] = L"";
        GetClassNameW(h, c, 64);
        if (wcscmp(c, L"TListBox") != 0) continue;
        HWND parent = GetParent(h);
        wchar_t pc[64] = L"", pt[128] = L"";
        GetClassNameW(parent, pc, 64);
        InternalGetWindowText(parent, pt, 128);
        if (wcscmp(pc, L"TTabSheet") != 0) continue;
        for (auto& x : online)
            if (x.t[sim::OxMessagesTab] == pt) { list = h; found++; break; }
    }
    if (found != 1) return false;
    auto send = [list](UINT m, WPARAM w, LPARAM l, LRESULT& out) {
        DWORD_PTR r = 0;
        if (!SendMessageTimeoutW(list, m, w, l, SMTO_ABORTIFHUNG | SMTO_BLOCK, 300, &r)) return false;
        out = (LRESULT)r;
        return true;
    };
    LRESULT n = 0;
    if (!send(LB_GETCOUNT, 0, 0, n) || n < 0) return false;
    bool complete = n <= 200;
    for (LRESULT i = 0; i < n && i < 200; i++) {
        LRESULT len = 0, got = 0;
        if (!send(LB_GETTEXTLEN, (WPARAM)i, 0, len) || len < 0 || len > 4000) return false;
        std::vector<wchar_t> buf((size_t)len * 2 + 2, L'\0');
        if (!send(LB_GETTEXT, (WPARAM)i, (LPARAM)buf.data(), got) || got < 0) return false;
        buf.back() = L'\0';
        lines.push_back(buf.data());
    }
    return complete;
}
// Check boxes are never changed (4.10). true only when every check box reports "unchecked" (BM_GETCHECK = 0); a box
// that does not answer within 300 ms counts as unknown, i.e. not confirmable.
static bool AllUnchecked(const std::vector<ChildWindow>& kids, std::string& why) {
    for (auto& k : kids) {
        if (!IsCheckLike(k)) continue;
        DWORD_PTR r = 0;
        if (!SendMessageTimeoutW(k.hwnd, BM_GETCHECK, 0, 0, SMTO_ABORTIFHUNG | SMTO_BLOCK, 300, &r)) { why = "check box state unknown"; return false; }
        if (r != BST_UNCHECKED) { why = "a check box is checked"; return false; }
    }
    return true;
}

// Runtime menu tree (ids, separators, submenus). Works from the UI thread without sending messages to other threads.
static std::vector<sim::RtItem> ReadMenu(HMENU menu, int depth = 0) {
    std::vector<sim::RtItem> out;
    if (!menu || depth > 3) return out;
    int n = GetMenuItemCount(menu);
    for (int i = 0; i < n; i++) {
        MENUITEMINFOW mi = {};
        mi.cbSize = sizeof(mi);
        mi.fMask = MIIM_ID | MIIM_FTYPE | MIIM_SUBMENU;
        if (!GetMenuItemInfoW(menu, (UINT)i, TRUE, &mi)) continue;
        sim::RtItem it;
        it.id = mi.wID;
        it.separator = (mi.fType & MFT_SEPARATOR) != 0;
        it.hasSubmenu = mi.hSubMenu != nullptr;
        if (mi.hSubMenu) it.children = ReadMenu(mi.hSubMenu, depth + 1);
        out.push_back(it);
    }
    return out;
}
