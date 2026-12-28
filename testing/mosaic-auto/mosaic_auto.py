"""Control of the Mosaic GUI (Teco) to compile a project and run it in the simulator.

Steps: start Mosaic (without the key or by the tscon technique) -> open the project through the dialog
"Skupiny projektů" (Project groups) -> Přeložit vše (Build all) -> save the panel Zprávy 1 (Messages 1)
to a file -> Ctrl+F9 (upload and run, only when the project has the simulator "Mosaic PLC" turned on).

The script works only with the Czech user interface of Mosaic, because it finds windows, tabs and buttons
by their Czech texts.

Mosaic is a 32-bit VCL application; everything goes through Win32 messages (WM_COMMAND, BM_CLICK,
LVM_/TVM_ with memory in the target process), so the window need not be in the foreground.
The IDs of menu commands are computed from the form TMAINFORM stored in Mosaic.exe (VCL assigns
them one after another in the order of the items) and verified against the real menu.

Return codes: 0 OK, 1 compilation errors, 2 the automation failed, 3 the project is not in the simulator,
4 the program does not run after the start.
"""
from __future__ import annotations

import argparse
import ctypes
import json
import os
import shutil
import struct
import subprocess
import sys
import time
from ctypes import wintypes as W

import psutil
import win32api
import win32con
import win32gui
import win32process

DEFAULT_EXE = r"C:\Program Files (x86)\Teco\Mosaic 2026.1\Application\Mosaic.exe"
user32 = ctypes.WinDLL("user32", use_last_error=True)
k32 = ctypes.WinDLL("kernel32", use_last_error=True)
k32.VirtualAllocEx.restype = ctypes.c_void_p
k32.VirtualAllocEx.argtypes = [W.HANDLE, ctypes.c_void_p, ctypes.c_size_t, W.DWORD, W.DWORD]
k32.VirtualFreeEx.argtypes = [W.HANDLE, ctypes.c_void_p, ctypes.c_size_t, W.DWORD]
k32.WriteProcessMemory.argtypes = [W.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t, ctypes.c_void_p]
k32.ReadProcessMemory.argtypes = [W.HANDLE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_size_t, ctypes.c_void_p]
k32.OpenProcess.restype = W.HANDLE
user32.SendMessageW.restype = ctypes.c_ssize_t
user32.SendMessageW.argtypes = [W.HWND, W.UINT, W.WPARAM, W.LPARAM]


class AutomationError(Exception):
    pass


def log(msg: str) -> None:
    print(f"[{time.strftime('%H:%M:%S')}] {msg}", flush=True)


# --------------------------------------------------------------------------- DFM / menu IDs

def _dfm_menu_ids(exe: str) -> dict[str, int]:
    """Returns {name of TMenuItem: order} for the main menu from the DFM TMAINFORM (order from 0)."""
    h = win32api.LoadLibraryEx(exe, 0, win32con.LOAD_LIBRARY_AS_DATAFILE)
    try:
        data = win32api.LoadResource(h, win32con.RT_RCDATA, "TMAINFORM")
    finally:
        win32api.FreeLibrary(h)
    b = bytes(data)
    if b[:4] != b"TPF0":
        raise AutomationError("TMAINFORM is not a binary DFM")
    p = 4
    names: list[tuple[str, str, int]] = []  # (class, name, depth)

    def u8():
        nonlocal p
        v = b[p]; p += 1; return v

    def take(n):
        nonlocal p
        v = b[p:p + n]; p += n; return v

    def ss():
        return take(u8()).decode("cp1250")

    def i32():
        return struct.unpack("<i", take(4))[0]

    def value(t=None):
        t = u8() if t is None else t
        if t == 1:
            while b[p] != 0:
                value()
            u8()
        elif t == 2: take(1)
        elif t == 3: take(2)
        elif t == 4: take(4)
        elif t == 5: take(10)
        elif t in (6, 7): ss()
        elif t in (10, 12, 20): take(i32())
        elif t == 11:
            while ss():
                pass
        elif t == 14:
            while b[p] != 0:
                if b[p] in (2, 3, 4):
                    value()
                assert u8() == 1
                props()
            u8()
        elif t == 15: take(4)
        elif t in (16, 17, 19): take(8)
        elif t == 18: take(i32() * 2)
        elif t in (0, 8, 9, 13): pass
        else:
            raise AutomationError(f"DFM: unknown type {t}")

    def props():
        while True:
            n = ss()
            if not n:
                return
            value()

    def obj(depth):
        f = b[p]
        if f & 0xF0 == 0xF0:
            u8()
            if f & 2:
                value()
        cls, name = ss(), ss()
        names.append((cls, name, depth))
        props()
        while b[p] != 0:
            obj(depth + 1)
        u8()

    obj(0)
    # items of the main menu = TMenuItem after the object MainMenu, as long as they are deeper than it
    out: dict[str, int] = {}
    start = next(i for i, (c, n, d) in enumerate(names) if c == "TMainMenu")
    mdepth = names[start][2]
    k = 0
    for c, n, d in names[start + 1:]:
        if d <= mdepth:
            break
        if c == "TMenuItem":
            out[n or f"#{k}"] = k
            k += 1
    return out


def _runtime_menu_ids(hmenu) -> list[int]:
    class MII(ctypes.Structure):
        _fields_ = [("cbSize", W.UINT), ("fMask", W.UINT), ("fType", W.UINT), ("fState", W.UINT),
                    ("wID", W.UINT), ("hSubMenu", W.HMENU), ("hbmpChecked", W.HBITMAP),
                    ("hbmpUnchecked", W.HBITMAP), ("dwItemData", ctypes.c_size_t),
                    ("dwTypeData", W.LPWSTR), ("cch", W.UINT), ("hbmpItem", W.HBITMAP)]
    ids = []
    for i in range(win32gui.GetMenuItemCount(hmenu)):
        mi = MII(); mi.cbSize = ctypes.sizeof(MII); mi.fMask = 0x2 | 0x4  # MIIM_ID | MIIM_SUBMENU
        user32.GetMenuItemInfoW(W.HMENU(hmenu), i, True, ctypes.byref(mi))
        ids.append(mi.wID)
        if mi.hSubMenu:
            ids.extend(_runtime_menu_ids(mi.hSubMenu))
    return ids


class MenuCommands:
    NEEDED = ["PrjMngrMnu", "FileMenu", "Project_OpenProject", "Program_BuildAll",
              "View_Messages1", "Control_Run", "File_CloseProject"]

    def __init__(self, exe: str, main_hwnd: int):
        order = _dfm_menu_ids(exe)
        missing = [n for n in self.NEEDED if n not in order]
        if missing:
            raise AutomationError(f"The DFM lacks the menu items {missing} (another version of Mosaic?)")
        hm = win32gui.GetMenu(main_hwnd)
        runtime = _runtime_menu_ids(hm)
        offset = runtime[0] - order["PrjMngrMnu"]
        # check: a few known items must really be in the menu
        for n in ("FileMenu", "Program_BuildAll", "Control_Run"):
            if order[n] + offset not in runtime:
                raise AutomationError(f"The menu IDs do not match ({n}); commands cannot be sent safely")
        self.ids = {n: v + offset for n, v in order.items()}

    def __getitem__(self, name: str) -> int:
        return self.ids[name]


# --------------------------------------------------------------------------- Win32 helpers

class RemoteMem:
    def __init__(self, hwnd: int, size: int = 8192):
        pid = win32process.GetWindowThreadProcessId(hwnd)[1]
        self.hp = k32.OpenProcess(0x1F0FFF, False, pid)
        if not self.hp:
            raise AutomationError("OpenProcess failed")
        self.addr = k32.VirtualAllocEx(self.hp, None, size, 0x3000, 4)

    def write(self, off: int, data: bytes):
        k32.WriteProcessMemory(self.hp, self.addr + off, data, len(data), None)

    def read(self, off: int, n: int) -> bytes:
        buf = ctypes.create_string_buffer(n)
        k32.ReadProcessMemory(self.hp, self.addr + off, buf, n, None)
        return buf.raw

    def __enter__(self):
        return self

    def __exit__(self, *a):
        k32.VirtualFreeEx(self.hp, self.addr, 0, 0x8000)
        k32.CloseHandle(self.hp)


def send(h, msg, wp=0, lp=0):
    return user32.SendMessageW(h, msg, wp, lp)


def children(parent: int, cls: str | None = None, visible: bool = True) -> list[int]:
    out: list[int] = []

    def cb(h, _):
        if (cls is None or win32gui.GetClassName(h) == cls) and (not visible or win32gui.IsWindowVisible(h)):
            out.append(h)
    try:
        win32gui.EnumChildWindows(parent, cb, None)
    except win32gui.error:
        pass
    return out


def child_by_text(parent: int, cls: str, text: str) -> int:
    for h in children(parent, cls):
        if win32gui.GetWindowText(h).replace("&", "") == text.replace("&", ""):
            return h
    raise AutomationError(f"Not found: {cls} '{text}'")


def click(btn: int):
    win32gui.PostMessage(btn, win32con.BM_CLICK, 0, 0)


def lb_items(h: int) -> list[str]:
    out = []
    for i in range(send(h, win32con.LB_GETCOUNT)):
        n = send(h, win32con.LB_GETTEXTLEN, i)
        buf = ctypes.create_unicode_buffer(n + 2)
        user32.SendMessageW(h, win32con.LB_GETTEXT, i, ctypes.addressof(buf))
        out.append(buf.value)
    return out


def lv_rows(h: int) -> list[list[str]]:
    hdr = send(h, 0x101F)  # LVM_GETHEADER
    cols = max(1, send(hdr, 0x1200)) if hdr else 1
    rows = []
    with RemoteMem(h) as m:
        for i in range(send(h, 0x1004)):  # LVM_GETITEMCOUNT
            row = []
            for s in range(cols):
                m.write(0, struct.pack("<IiiIIIiiIi", 1, i, s, 0, 0, m.addr + 512, 1000, 0, 0, 0) + b"\0" * 20)
                n = send(h, 0x1073, i, m.addr)  # LVM_GETITEMTEXTW
                row.append(m.read(512, n * 2).decode("utf-16le"))
            rows.append(row)
    return rows


def lv_select(h: int, index: int):
    with RemoteMem(h) as m:
        # first clear the selection of all items: if the target item is already selected, the change would not come
        # (LVN_ITEMCHANGED) and the dialog would not load the projects of the group
        m.write(0, struct.pack("<IiiIIIiiIi", 8, -1, 0, 0, 3, 0, 0, 0, 0, 0) + b"\0" * 20)
        send(h, 0x102B, 0xFFFFFFFF, m.addr)
        m.write(0, struct.pack("<IiiIIIiiIi", 8, index, 0, 3, 3, 0, 0, 0, 0, 0) + b"\0" * 20)
        send(h, 0x102B, index, m.addr)  # LVM_SETITEMSTATE (selected|focused)
        send(h, 0x1013, index, 0)       # LVM_ENSUREVISIBLE


class Tree:
    def __init__(self, h: int):
        self.h = h

    def nxt(self, code: int, item: int = 0) -> int:
        return send(self.h, 0x110A, code, item) & 0xFFFFFFFF  # TVM_GETNEXTITEM

    def text(self, item: int) -> str:
        with RemoteMem(self.h) as m:
            m.write(0, struct.pack("<IIIIIiiiii", 1, item, 0, 0, m.addr + 256, 1000, 0, 0, 0, 0))
            send(self.h, 0x113E, 0, m.addr)  # TVM_GETITEMW
            return m.read(256, 2000).decode("utf-16le").split("\0")[0]

    def siblings(self, first: int) -> list[int]:
        out = []
        while first:
            out.append(first); first = self.nxt(1, first)
        return out

    def select_path(self, path: str):
        parts = [p for p in os.path.abspath(path).split("\\") if p]
        drive = parts[0].rstrip(":").upper()
        roots = self.siblings(self.nxt(0))
        cur = next((r for r in roots if f"({drive}:)" in self.text(r).upper()), 0)
        if not cur:
            raise AutomationError(f"The tree of the dialog has no drive {drive}:")
        for part in parts[1:]:
            send(self.h, 0x1102, 2, cur)  # TVM_EXPAND
            match = 0
            for _ in range(20):
                match = next((c for c in self.siblings(self.nxt(4, cur)) if self.text(c).lower() == part.lower()), 0)
                if match:
                    break
                time.sleep(0.2)
            if not match:
                raise AutomationError(f"Folder '{part}' not found in the tree ({path})")
            cur = match
        send(self.h, 0x110B, 9, cur)  # TVM_SELECTITEM / TVGN_CARET -> OnChange


def wait_for(fn, timeout: float, what: str, interval: float = 0.25):
    t0 = time.time()
    while time.time() - t0 < timeout:
        r = fn()
        if r:
            return r
        time.sleep(interval)
    raise AutomationError(f"Timed out: {what}")


# --------------------------------------------------------------------------- Mosaic

class Mosaic:
    def __init__(self, exe: str):
        self.exe = exe
        self.pid: int | None = None
        self.main = 0
        self.cmd: MenuCommands | None = None

    # ---- windows of the process
    def proc_windows(self) -> list[tuple[int, str, str]]:
        out = []

        def cb(h, _):
            if win32gui.IsWindowVisible(h) and win32process.GetWindowThreadProcessId(h)[1] == self.pid:
                out.append((h, win32gui.GetClassName(h), win32gui.GetWindowText(h)))
        win32gui.EnumWindows(cb, None)
        return out

    def dialogs(self) -> list[tuple[int, str, str]]:
        return [w for w in self.proc_windows()
                if w[1] not in ("TMainForm", "TApplication", "TMxModalCatcherForm", "tooltips_class32", "THintWindow")]

    def modal_dialogs(self) -> list[tuple[int, str, str]]:
        """Windows that block the main window (modal). Modeless panels (the project manager…) are ignored."""
        if self.main and win32gui.IsWindowEnabled(self.main):
            return []
        return [d for d in self.dialogs() if d[1] not in ("TMxPrjMngrForm", "#32768")]

    shot_dir: str | None = None

    def describe(self, h: int) -> str:
        """Description of a window for an error message; also saves its screenshot (VCL labels are not windows)."""
        if self.shot_dir:
            try:
                path = os.path.join(self.shot_dir, f"mosaic_dialog_{time.strftime('%H%M%S')}.png")
                capture_window(h, path)
                log(f"Screenshot of the window: {path}")
            except Exception as e:  # the screenshot is only an aid
                log(f"The screenshot of the window failed: {e}")
        texts = [win32gui.GetWindowText(c) for c in children(h)]
        return f"{win32gui.GetClassName(h)} '{win32gui.GetWindowText(h)}': " + " | ".join(t for t in texts if t)

    def idle(self, timeout: float = 60) -> None:
        def ok():
            try:
                win32gui.SendMessageTimeout(self.main, 0, 0, 0, win32con.SMTO_ABORTIFHUNG, 1000)
                return True
            except Exception:
                return False
        wait_for(ok, timeout, "Mosaic nereaguje")

    def command(self, name: str):
        log(f"Menu command {name} (ID {self.cmd[name]})")
        win32gui.PostMessage(self.main, win32con.WM_COMMAND, self.cmd[name], 0)

    # ---- start
    @staticmethod
    def running_pids() -> list[int]:
        my_session = win32api_session(os.getpid())
        return [p.pid for p in psutil.process_iter(["name", "pid"])
                if (p.info["name"] or "").lower() == "mosaic.exe" and win32api_session(p.pid) == my_session]

    def attach_or_start(self, mode: str, start_timeout: float):
        procs = [psutil.Process(pid) for pid in self.running_pids()]
        attached = bool(procs)
        if procs:
            self.pid = procs[0].pid
            log(f"Connected to a running Mosaic (PID {self.pid})")
        else:
            if mode == "console":
                to_console()
            log(f"Starting {self.exe}")
            p = subprocess.Popen([self.exe], cwd=os.path.dirname(self.exe))
            self.pid = p.pid
        t0 = time.time()
        while time.time() - t0 < start_timeout:
            for h, cls, title in self.proc_windows():
                if cls == "TAboutBox":
                    # on a start without the hardware key: a notice in the window "O programu" (About) -> OK
                    log("Confirming the initial window / the notice that the key was not found")
                    click(child_by_text(h, "TButton", "OK"))
            mains = [h for h, cls, _ in self.proc_windows() if cls == "TMainForm"]
            if mains and not any(d[1] == "TAboutBox" for d in self.proc_windows()):
                self.main = mains[0]
                dlg = self.modal_dialogs()
                if any(d[1] == "TSelectProjectDlg" for d in dlg) or attached:
                    break  # when connected to a running Mosaic, the caller judges the open windows
                if dlg:
                    raise AutomationError("Unexpected window after the start: " + self.describe(dlg[0][0]))
                if attached or self.current_project()[0] or time.time() - t0 > 20:
                    break  # after a fresh start we wait a while for the initial dialog Otevřít projekt (Open project)
            time.sleep(0.5)
        if not self.main:
            raise AutomationError("Mosaic did not start")
        self.idle()
        self.cmd = MenuCommands(self.exe, self.main)

    # ---- project
    def current_project(self) -> tuple[str, str]:
        t = win32gui.GetWindowText(self.main)
        if " - " not in t or ": " not in t:
            return "", ""
        rest = t.split(" - ", 1)[1]
        grp, prj = rest.rsplit(": ", 1)
        return grp, prj

    def close_project(self, group: str | None = None):
        """Closes the open project group (Soubor › Zavřít projekt) so that its files can be overwritten.
        With group it closes only when exactly this group is open."""
        g, p = self.current_project()
        if not g:
            log("No project is open")
            return
        if group and g.lower() != os.path.abspath(group).lower():
            log(f"Another group is open ({g}), not closing it")
            return
        def confirm_dialog():
            for h, cls, title in self.modal_dialogs():
                texts = [win32gui.GetWindowText(c) for c in children(h)]
                if cls == "#32770" and any("zavřít vše včetně projektu" in t for t in texts):
                    return h
            return 0

        if not confirm_dialog():
            self.command("File_CloseProject")

        def closed():
            h = confirm_dialog()
            if h:
                log("Question 'Skutečně zavřít vše včetně projektu?' -> Yes")
                click(child_by_text(h, "Button", "Ano"))
                time.sleep(0.5)
                return False
            dl = self.modal_dialogs()
            if dl:
                raise AutomationError("Unexpected window while closing the project: " + self.describe(dl[0][0]))
            return not self.current_project()[0]
        wait_for(closed, 60, "closing the project")
        self.idle()
        log(f"Closed: {g}")

    def open_project(self, group: str, project: str | None):
        group = os.path.abspath(group)
        if not group.lower().endswith(".mpr"):
            raise AutomationError("--group must be the .mpr file of a project group")
        if not os.path.exists(group):
            raise AutomationError(f"The group does not exist: {group}")
        cg, cp = self.current_project()
        if cg.lower() == group.lower() and (project is None or cp.lower() == project.lower()):
            log(f"The project is already open: {cg}: {cp}")
            return
        dlg = next((d[0] for d in self.dialogs() if d[1] == "TSelectProjectDlg"), 0)
        if not dlg:
            self.command("Project_OpenProject")
            dlg = wait_for(lambda: next((d[0] for d in self.dialogs() if d[1] == "TSelectProjectDlg"), 0),
                           20, "the dialog Otevřít projekt")
        time.sleep(0.5)
        # the tab "Skupiny projektů" (Project groups)
        pc = children(dlg, "TPageControl")[0]
        for i in range(send(pc, 0x1304)):  # TCM_GETITEMCOUNT
            send(pc, 0x1330, i)            # TCM_SETCURFOCUS (VCL switches the page)
            time.sleep(0.3)
            if children(dlg, "TMxDirectoryTreeView"):
                break
        trees = children(dlg, "TMxDirectoryTreeView")
        if not trees:
            raise AutomationError("The tab 'Skupiny projektů' was not found")
        log(f"Tree: {os.path.dirname(group)}")
        Tree(trees[0]).select_path(os.path.dirname(group))
        gname = os.path.splitext(os.path.basename(group))[0]
        lv = children(dlg, "TListView")[0]
        rows = wait_for(lambda: (lambda r: r if any(x[0].lower() == gname.lower() for x in r) else None)(lv_rows(lv)),
                        10, f"skupina {gname} v seznamu")
        lv_select(lv, [x[0].lower() for x in rows].index(gname.lower()))
        lb = children(dlg, "TListBox")[0]
        items = wait_for(lambda: lb_items(lb), 10, "the list of projects of the group")
        if project:
            low = [x.lower() for x in items]
            if project.lower() not in low:
                raise AutomationError(f"Project '{project}' is not in the group (it has: {items})")
            idx = low.index(project.lower())
            send(lb, win32con.LB_SETCURSEL, idx)
            win32gui.SendMessage(win32gui.GetParent(lb), win32con.WM_COMMAND,
                                 (1 << 16) | (win32gui.GetDlgCtrlID(lb) & 0xFFFF), lb)  # LBN_SELCHANGE
        sel = send(lb, win32con.LB_GETCURSEL)
        log(f"Group {gname}, project {items[sel] if sel >= 0 else '?'}")
        click(child_by_text(dlg, "TButton", "OK"))

        def opened():
            for h, cls, title in self.modal_dialogs():
                if cls not in ("TSelectProjectDlg", "TMxScanPouInterfacesDlg"):
                    raise AutomationError("Unexpected window while opening: " + self.describe(h))
            g, p = self.current_project()
            return g.lower() == group.lower() and (project is None or p.lower() == project.lower())
        wait_for(opened, 120, "opening the project")
        self.idle()
        log(f"Opened: {win32gui.GetWindowText(self.main)}")

    def project_plc_file(self) -> str:
        g, p = self.current_project()
        d = os.path.join(os.path.splitext(g)[0], p)
        for f in os.listdir(d):
            if f.lower() == p.lower() + ".plc":
                return os.path.join(d, f)
        raise AutomationError(f"{p}.plc not found in {d}")

    def simulator_settings(self) -> dict:
        txt = open(self.project_plc_file(), encoding="cp1250", errors="replace").read()
        vals = {}
        for line in txt.splitlines():
            if "=" in line:
                k, v = line.split("=", 1)
                vals.setdefault(k.strip().lower(), v.strip().strip('"'))
        return vals

    # ---- messages
    def messages_listbox(self, show: bool = True) -> int:
        def find():
            for h in children(self.main, "TxMessagesForm", visible=False):
                if win32gui.GetWindowText(h) == "Zprávy 1":
                    lbs = children(h, "TxListBox", visible=False)
                    if lbs:
                        return lbs[0]
            return 0
        lb = find()
        if not lb:
            raise AutomationError("The panel Zprávy 1 was not found")
        if show and not win32gui.IsWindowVisible(lb):
            log("Showing the panel Zprávy 1")
            self.command("View_Messages1")
            wait_for(lambda: win32gui.IsWindowVisible(lb), 10, "showing the panel Zprávy 1")
        return lb

    def _popup(self, lb: int, caption_prefix: str):
        l, t, r, b = win32gui.GetWindowRect(lb)
        x, y = l + 30, t + 8
        win32gui.PostMessage(lb, win32con.WM_CONTEXTMENU, lb, ((y & 0xFFFF) << 16) | (x & 0xFFFF))
        menu = wait_for(lambda: next((h for h in [win32gui.FindWindow("#32768", None)]
                                      if h and win32gui.IsWindowVisible(h)), 0), 10, "the context menu of messages")
        hm = send(menu, 0x1E1)  # MN_GETHMENU
        for i in range(win32gui.GetMenuItemCount(hm)):
            s = ctypes.create_unicode_buffer(256)
            user32.GetMenuStringW(W.HMENU(hm), i, s, 256, 0x400)
            if s.value.replace("&", "").startswith(caption_prefix):
                send(menu, 0x1E5, i)  # MN_SELECTITEM
                win32gui.PostMessage(menu, win32con.WM_KEYDOWN, win32con.VK_RETURN, 0)
                win32gui.PostMessage(menu, win32con.WM_KEYUP, win32con.VK_RETURN, 0)
                return
        win32gui.PostMessage(menu, win32con.WM_KEYDOWN, win32con.VK_ESCAPE, 0)
        raise AutomationError(f"The context menu lacks '{caption_prefix}'")

    def clear_messages(self):
        lb = self.messages_listbox()
        if send(lb, win32con.LB_GETCOUNT):
            self._popup(lb, "Vymazat zprávy")
            wait_for(lambda: send(lb, win32con.LB_GETCOUNT) == 0, 5, "clearing the messages")

    def save_messages(self, path: str) -> list[str]:
        path = os.path.abspath(path)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        if os.path.exists(path):
            os.remove(path)
        lb = self.messages_listbox()
        items = lb_items(lb)
        # The dialog "Uložit jako" (Save as) switches the working directory of Mosaic to the target folder, which then cannot be deleted
        # (for example the output folder of a test). Mosaic therefore saves to a temporary folder of its own and the file is moved.
        tmp_dir = os.path.join(os.environ.get("TEMP", os.path.dirname(path)), "MosaicAuto")
        os.makedirs(tmp_dir, exist_ok=True)
        tmp = os.path.join(tmp_dir, f"zpravy_{os.getpid()}.txt")
        if os.path.exists(tmp):
            os.remove(tmp)
        self._popup(lb, "Uložit do souboru")
        dlg = wait_for(lambda: next((d[0] for d in self.dialogs() if d[1] == "#32770"), 0), 10, "the dialog Uložit jako")
        edit = win32gui.GetDlgItem(dlg, 1152) or win32gui.GetDlgItem(dlg, 1148)
        win32gui.SendMessage(edit, win32con.WM_SETTEXT, 0, tmp)
        win32gui.PostMessage(dlg, win32con.WM_COMMAND, 1, win32gui.GetDlgItem(dlg, 1))
        try:
            wait_for(lambda: os.path.exists(tmp) and not win32gui.IsWindow(dlg), 10, "saving the file of messages")
            time.sleep(0.2)
            shutil.move(tmp, path)  # may go across drives (TEMP on C:, the target elsewhere)
        except AutomationError:
            # fallback: write the content of the list directly
            if win32gui.IsWindow(dlg):
                win32gui.PostMessage(dlg, win32con.WM_COMMAND, 2, 0)
            log("Saving through Mosaic failed, writing the content of the message list directly")
            with open(path, "w", encoding="cp1250", errors="replace", newline="\r\n") as f:
                f.write("\n".join(items) + "\n")
        log(f"Messages saved: {path} ({len(items)} lines)")
        return items

    # ---- compilation
    def build_all(self, timeout: float) -> dict:
        self.command("Program_BuildAll")
        cf = wait_for(lambda: next((d[0] for d in self.dialogs() if d[1] == "TCompilerForm"), 0) or
                      self._unexpected(("TCompilerForm",)), 30, "the start of the compilation")
        info: dict = {}

        seen = {"visible": False}

        def finished():
            self._unexpected(("TCompilerForm",))
            if not win32gui.IsWindowVisible(cf):
                # a hidden window from the last compilation does not mean finished yet - only one closed after it was shown
                return seen["visible"]
            seen["visible"] = True
            info.clear()
            info.update(_compiler_info([win32gui.GetWindowText(c) for c in children(cf)]))
            # the button is "Storno" (Cancel) during the compilation and "OK" after it; but "OK" is there also for a while before
            # the start (the window from the last time), so it is finished only with the state "Přeloženo: …" (without it the result was 0 bytes)
            return bool(info.get("status")) and any(
                win32gui.GetWindowText(b).replace("&", "") == "OK" for b in children(cf, "TButton"))
        wait_for(finished, timeout, "the end of the compilation", 0.3)
        if win32gui.IsWindowVisible(cf):
            info.update(_compiler_info([win32gui.GetWindowText(c) for c in children(cf)]))
            click(child_by_text(cf, "TButton", "OK"))
            wait_for(lambda: not win32gui.IsWindowVisible(cf), 10, "closing the window Překlad")
        self.idle()
        log(f"Compilation: {info}")
        return info

    def _unexpected(self, allowed=()):
        for h, cls, title in self.modal_dialogs():
            if cls not in allowed:
                raise AutomationError("Unexpected window: " + self.describe(h))
        return 0

    # ---- run
    def run(self, restart: str, timeout: float):
        self.command("Control_Run")
        btn_text = {"cold": "Studený", "warm": "Teplý", "none": "Bez restartu"}[restart]
        t0 = time.time()
        quiet_since = None
        while time.time() - t0 < timeout:
            dl = self.modal_dialogs()
            if not dl:
                quiet_since = quiet_since or time.time()
                if time.time() - quiet_since > 3:
                    break
            else:
                quiet_since = None
            for h, cls, title in dl:
                if cls == "TMxPlcRestartTypeDlg":
                    log(f"Restart PLC: {btn_text}")
                    click(child_by_text(h, "TButton", btn_text))
                    time.sleep(0.5)
                elif cls == "TMxAskPlcAndStayAliveConnect" and title == "Nastavit režim RUN":
                    # "Kód programu dosud nevyslán. Vyslat?" (the code was not sent yet, send it?) -> Yes
                    log("Question 'Nastavit režim RUN' (send the code?) -> Yes")
                    click(child_by_text(h, "TButton", "Ano"))
                    time.sleep(0.5)
                elif cls == "TFormOnlineStatus1":
                    # "Online změny" (Online changes): an online change is not possible / not wanted -> Vyslat (Send: the whole program + restart);
                    # "Vynutit online změnu" (Force online change) is never chosen
                    log("Dialog 'Online změny' -> Vyslat (without an online change)")
                    click(child_by_text(h, "TButton", "Vyslat"))
                    time.sleep(0.5)
                elif cls in ("TCompilerForm", "TMxPlcCommunResult", "TNewUpdatesNotifyForm"):
                    pass   # TNewUpdatesNotifyForm: short notice about Mosaic updates, closes by itself
                else:
                    # A short-lived window around the restart dialog may vanish while it is listed; only one that stays is unexpected.
                    log(f"Window during the start: {cls} '{title}'")
                    time.sleep(0.5)
                    if not win32gui.IsWindow(h) or not win32gui.IsWindowVisible(h):
                        continue
                    raise AutomationError("Unexpected window during the start: " + self.describe(h))
            time.sleep(0.3)
        self.idle()


def _compiler_info(texts: list[str]) -> dict:
    def after(label):
        for i, t in enumerate(texts):
            if t.rstrip(":") == label and i + 1 < len(texts):
                return texts[i + 1]
        return None
    out = {}
    for k, lab in (("errors", "Chyby"), ("warnings", "Hlášení"), ("code_bytes", "Kód"), ("lines", "Celkem řádků")):
        v = after(lab)
        if v is not None and v.strip().isdigit():
            out[k] = int(v)
    st = after("Přeloženo")
    if st:
        out["status"] = st
    return out


def capture_window(h: int, path: str):
    import win32ui
    from PIL import Image
    l, t, r, b = win32gui.GetWindowRect(h)
    w, hh = r - l, b - t
    hdc = win32gui.GetWindowDC(h)
    dc = win32ui.CreateDCFromHandle(hdc)
    mdc = dc.CreateCompatibleDC()
    bmp = win32ui.CreateBitmap()
    bmp.CreateCompatibleBitmap(dc, w, hh)
    mdc.SelectObject(bmp)
    user32.PrintWindow(W.HWND(h), W.HDC(mdc.GetSafeHdc()), 2)
    info = bmp.GetInfo()
    Image.frombuffer("RGB", (info["bmWidth"], info["bmHeight"]), bmp.GetBitmapBits(True),
                     "raw", "BGRX", 0, 1).save(path)
    mdc.DeleteDC(); dc.DeleteDC(); win32gui.ReleaseDC(h, hdc)
    win32gui.DeleteObject(bmp.GetHandle())


def win32api_session(pid: int) -> int:
    sid = W.DWORD()
    k32.ProcessIdToSessionId(pid, ctypes.byref(sid))
    return sid.value


def to_console():
    """The technique from Mosaic.ps1: hand the RDP session over to the console so that Mosaic sees the hardware key."""
    sid = win32api_session(os.getpid())
    if win32api_session_name(sid).lower() == "console":
        log("The session is already on the console, tscon is not needed")
        return
    tscon = os.path.join(os.environ["WINDIR"], "System32", "tscon.exe")
    log(f"tscon {sid} /dest:console (RDP will disconnect)")
    r = subprocess.run([tscon, str(sid), "/dest:console"], capture_output=True)
    if r.returncode != 0:
        # tscon needs administrator rights -> run it elevated (the user confirms the UAC question)
        log("tscon needs administrator rights - confirm the UAC question")
        from win32com.shell import shell, shellcon
        info = shell.ShellExecuteEx(fMask=shellcon.SEE_MASK_NOCLOSEPROCESS, lpVerb="runas", lpFile=tscon,
                                    lpParameters=f"{sid} /dest:console", nShow=win32con.SW_HIDE)
        hproc = info["hProcess"]
        import win32event
        win32event.WaitForSingleObject(hproc, 120000)
        rc = win32process.GetExitCodeProcess(hproc)
        if rc != 0:
            raise AutomationError(f"Handing the session over to the console failed (tscon, code {rc})")
    time.sleep(3)


def win32api_session_name(sid: int) -> str:
    import win32ts
    try:
        return win32ts.WTSQuerySessionInformation(None, sid, win32ts.WTSWinStationName) or ""
    except Exception:
        return ""


def plc_mode(exe: str, address: str) -> str:
    vsc = os.path.join(os.path.dirname(exe), "VSC2M.exe")
    r = subprocess.run([vsc, address, "getsw"], capture_output=True, text=True, timeout=30)
    for line in (r.stdout + r.stderr).splitlines():
        if line.startswith("PLC mode is"):
            return line.split("is", 1)[1].strip(" .")
    return "?"


def plc_ident(exe: str, address: str) -> str:
    """The answer to EPSNET ident (the simulator Mosaic PLC returns for example 'Sim   K'); empty = no answer."""
    vsc = os.path.join(os.path.dirname(exe), "VSC2M.exe")
    try:
        r = subprocess.run([vsc, address, "ident"], capture_output=True, text=True, timeout=30)
    except subprocess.TimeoutExpired:
        return ""
    out = (r.stdout + r.stderr)
    for line in out.splitlines():
        if "sim" in line.lower():
            return line.strip()
    return out.strip().splitlines()[-1] if r.returncode == 0 and out.strip() else ""


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description="Control of the Mosaic GUI (Czech interface): open a project, build all, save the messages, Ctrl+F9.")
    ap.add_argument("--group", help="the .mpr file of the project group (required except for --close)")
    ap.add_argument("--close", action="store_true",
                    help="only close the open group (with --group only this one); does not start Mosaic when it is not running")
    ap.add_argument("--project", help="the project in the group (default: the active project of the group)")
    ap.add_argument("--messages", help="where to save the content of the panel Zprávy 1 (default: <project>\\Messages.txt)")
    ap.add_argument("--run", action="store_true", help="upload and run (Ctrl+F9) after a compilation without errors, only in the simulator")
    ap.add_argument("--restart", choices=["cold", "warm", "none"], default="cold", help="the kind of restart at the start")
    ap.add_argument("--start-mode", choices=["nokey", "console"], default="nokey",
                    help="nokey = start without the hardware key (confirms the notice); console = the tscon technique from Mosaic.ps1")
    ap.add_argument("--no-build", action="store_true", help="do not compile (only open / run)")
    ap.add_argument("--keep-messages", action="store_true", help="do not clear the panel Zprávy 1 before the compilation")
    ap.add_argument("--build-timeout", type=float, default=900)
    ap.add_argument("--exe", default=DEFAULT_EXE)
    ap.add_argument("--json", help="write a summary of the result to a JSON file")
    a = ap.parse_args(argv)
    if not a.close and not a.group:
        ap.error("--group is required")

    result: dict = {"ok": False}
    code = 2
    if a.close:
        try:
            if not Mosaic.running_pids():
                log("Mosaic is not running, there is nothing to close")
                return 0
            m = Mosaic(a.exe)
            m.shot_dir = os.path.dirname(os.path.abspath(a.json or "x"))
            m.attach_or_start(a.start_mode, 120)
            m.close_project(a.group)
            return 0
        except AutomationError as e:
            log(f"ERROR: {e}")
            return 2
    try:
        m = Mosaic(a.exe)
        m.shot_dir = os.path.dirname(os.path.abspath(a.json or a.messages or "x"))
        m.attach_or_start(a.start_mode, 120)
        left = [d for d in m.modal_dialogs() if d[1] != "TSelectProjectDlg"]
        if left:
            raise AutomationError("A window is open in Mosaic: " + m.describe(left[0][0]))
        m.open_project(a.group, a.project)
        g, p = m.current_project()
        result.update(group=g, project=p)
        sim = m.simulator_settings()
        # the connection "Simulovaný" (Simulated, connection=3) + the option "Mosaic PLC" (mosaicplc=1)
        is_sim = sim.get("mosaicplc") == "1" and sim.get("connection") == "3"
        result["simulator"] = is_sim
        log(f"Simulator (Mosaic PLC): {'YES' if is_sim else 'NO - connection=' + sim.get('connection', '?') + ', mosaicplc=' + sim.get('mosaicplc', '?') + ', ' + sim.get('ipaddr', '?')}")
        code = 0
        if not a.no_build:
            if not a.keep_messages:
                m.clear_messages()
            info = m.build_all(a.build_timeout)
            result["build"] = info
            msg_path = a.messages or os.path.join(os.path.dirname(m.project_plc_file()), "Messages.txt")
            result["messages"] = m.save_messages(msg_path)
            result["messages_file"] = os.path.abspath(msg_path)
            if info.get("errors", 0) > 0 or (info.get("status") and "Bez chyb" not in info["status"]):
                code = 1
        if a.run and code == 0:
            addr = f"127.0.0.1:{sim.get('udpport') or 61682}"  # the simulator Mosaic PLC
            ident = plc_ident(a.exe, addr) if is_sim else ""
            result["sim_ident"] = ident
            if not is_sim:
                log("The project is NOT switched to the simulator - Ctrl+F9 will not be done")
                code = 3
            elif "sim" not in ident.lower():
                log(f"The simulator at {addr} does not answer as a simulator ({ident or 'no answer'}) - Ctrl+F9 will not be done")
                code = 3
            else:
                log(f"Simulator at {addr}: {ident}")
                m.run(a.restart, 120)
                mode = plc_mode(a.exe, addr)
                result["plc_mode"] = mode
                log(f"Mode of the simulator ({addr}): {mode}")
                if mode.upper() != "RUN":
                    code = 4
        result["ok"] = code == 0
    except AutomationError as e:
        log(f"ERROR: {e}")
        result["error"] = str(e)
        code = 2
    except Exception as e:  # an unexpected error of the tool: code 2, not 1 (= compilation errors)
        import traceback
        traceback.print_exc()
        result["error"] = f"{type(e).__name__}: {e}"
        code = 2
    result["exit_code"] = code
    if a.json:
        with open(a.json, "w", encoding="utf-8") as f:
            json.dump(result, f, ensure_ascii=False, indent=2)
    return code


if __name__ == "__main__":
    sys.exit(main())
