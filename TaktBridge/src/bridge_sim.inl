// bridge_sim.inl - simulator operations of the Bridge. Included inside class Bridge
// (TaktBridge.cpp); it uses the private state of the class.
//
// Rules implemented here:
//   - Applies only to a qualified Mosaic image (simulatorDeploy profile); otherwise every simulator.* is Unsupported.
//   - From IMosaicPlcControl only GetConnectionStatus, GetRun and SetRun are called, and only when the .PLC of the
//     active project says "simulator" (connection=3, mosaicplc=1). Nothing else ever touches that interface.
//   - 12.3.2 points 1-3 are checked before every mutation and again immediately before every SetRun.
//   - Dialogs: only D1-D4 of the closed list, only during this operation, only in the expected order, each once, at
//     least 400 ms after it appeared, with one posted BM_CLICK; check boxes are never changed. Anything unexpected
//     disarms the policy for the rest of the operation; a human has to answer.
//     The texts of D1/D2 come from the string resources of the running Mosaic.exe, those of D3/D4 from IECMan.dll
//     (Czech and English); a dialog must match one language completely (except the buttons of the Windows box D4).
//   - D3 "online changes" is clicked only in the verified state "will NOT be done online", once it stayed unchanged:
//     Send or Cancel. "Force online change" is never clicked and nothing asks for it. A successful online change was
//     never observed and is not implemented: any other state is left to a human.
//   - simulator.connect (decision of 26. 11.): the menu item is a toggle, used once and only when communication is
//     provably off. Mosaic connects with the settings it holds in memory, which may differ from the .PLC on disk
//     (verified). Before toggling the Bridge makes Mosaic write the file from memory ("Save all")
//     and proves that Mosaic really wrote it: an empty line appended to the .PLC must be gone.
//   - Mutations are never repeated.
//   - plc.deploy (Bridge 0.7.0) runs the same SetRun(TRUE) sequence against a physical PLC on the local Ethernet channel.
//     Instead of the simulator checks it requires the .PLC target (connection=2, mosaicplc=0, local channel, UDP, fixed
//     IPv4 and port) and the same target in Mosaic's memory (GetHowRealised=2, IsEthernetPlcRemoteChannelSelected=S_FALSE,
//     GetEthernetPlcParams(FALSE)) to equal the target the client sent, before the operation, again immediately before
//     SetRun and before every click. It never switches communication on and keeps no record of the loaded program.

// ---------------------------------------------------------------------------------------------
// Types
// ---------------------------------------------------------------------------------------------
struct SimDialog {
    int id = sim::DlgUnknown;
    int lang = -1;            // index into dialogTexts_: the language in which the whole dialog matched
    HWND hwnd = nullptr;
    std::string cls, caption, button, by, appearedAt, closedAt, note;
    ULONGLONG appearTick = 0, clickTick = 0;
    bool clicked = false, closed = false, confirmed = false;   // confirmed = clicked by the Bridge and then closed
    bool ineffective = false;   // did not close within 5 s after the click: a later close is not the Bridge's answer
    std::string langName;
    // D3 only: it is filled step by step and decided once it stays unchanged (sim::SettleOnlineDialog)
    bool settling = false, sendButton = false;
    bool handedOver = false;    // its Send opened D4 on top of it: the step is over although the window is still there
    bool declined = false;      // D5 only: the Bridge's click was "No"
    std::wstring signature;
    ULONGLONG stableTick = 0;
};

struct SimRun {
    bool active = false;
    std::string opId, kind, phase = "checking";
    int restart = -1, restartApplied = -1;
    int sent = -1, toggled = -1;              // -1 = null
    std::string programState = "unknown";
    // simulator.deploy (Z-70, Z-72)
    int method = -1;                          // 0 standard, 1 online; -1 = not a deploy
    std::string performed = "none";           // standard | none | unknown
    bool hasOnline = false, onlineEnabled = false;   // onlineChange is null unless online changes matter
    std::string verdict;                      // empty = null, "unavailable", "unrecognized"
    std::vector<std::string> reasons, messages;
    bool wasRunning = false, cancelOnline = false;
    bool replaceProgram = false;              // X-6: ifProgramNameDiffers=replace (D5 is answered "Yes")
    std::string nameCheck;                    // X-6: reason of D5 (programNameMismatch, actionNameMismatch); empty = not seen
    std::vector<SimDialog> dialogs;
    bool hasHr = false;
    HRESULT setRunHr = S_OK;
    bool hasAfter = false, afterRunKnown = false, afterRun = false;
    int afterStatus = -99;
    // dialog policy
    std::vector<sim::DialogId> expected;
    size_t next = 0;
    bool armed = false;
    std::string disarmReason;
    bool deviated = false;                    // disarmed for another reason than a dialog closed by someone else (Z-68)
    std::wstring plcPath;
    bool physical = false;                    // plc.deploy: the Ethernet target below instead of the simulator
    std::string targetIp;
    int targetPort = 0;
    std::vector<HWND> preexisting;
    // 3.9 during simulator operations: interaction only for a titled window selected for at least 1 s
    HWND candidate = nullptr;
    ULONGLONG candidateSince = 0;
    bool interHas = false;
    std::string interClass, interCaption;
    std::vector<DialogText> interTexts;
};

struct SimError {
    int code = 0;
    std::string msg, reason;
    std::vector<std::string> reasons;         // error.reasons of OnlineChangeUnavailable
    explicit operator bool() const { return code != 0; }
};

// The simulatorDeploy profile of Mosaic 2026.1(3) also covers IECMan.dll, which holds the texts of D3 and D4 (Z-71).
static constexpr const char* kIecManSha256 = "7db7364c22d4c86068d92502faefd90b844342a5af35ebdf761b34624cbd9dd8";

std::vector<sim::DialogTexts> dialogTexts_;   // loaded once in SimInit (UI thread), read only afterwards
std::vector<sim::OnlineTexts> onlineTexts_;   // loaded once on the UI thread while no watcher runs, read only afterwards
std::wstring iecManPath_;                     // the verified file
PlcControl plc_;   // only the allowed methods (mosaic_api.h)
PlcChannel cpm_;
bool simCapable_ = false;
DWORD commCookie_ = 0;
CRITICAL_SECTION simLock_;       // sim_ (UI thread and watcher thread)
CRITICAL_SECTION simPubLock_;    // keeps published JSON in order
SimRun sim_;
HANDLE watchThread_ = nullptr;
HANDLE watchStop_ = nullptr;
std::wstring simPolled_;           // .PLC whose status is polled (empty = none), for the log
bool connectPending_ = false;
ULONGLONG connectWaitedMs_ = 0, connectLastTick_ = 0;
std::string connectOpId_;

// ---------------------------------------------------------------------------------------------
// Setup
// ---------------------------------------------------------------------------------------------
void SimInit() {
    if (!qualified_) { Log("simulator: Mosaic image is not qualified (simulatorDeploy=false), simulator.* Unsupported"); return; }
    plc_.Open(server_);
    cpm_.Open(server_);
    wchar_t exe[MAX_PATH * 2] = L"";
    GetModuleFileNameW(nullptr, exe, MAX_PATH * 2);
    iecManPath_ = DirName(exe) + L"\\IECMan.dll";
    std::string iecSha;
    bool iecOk = Sha256File(iecManPath_, iecSha) && iecSha == kIecManSha256;
    Log("simulator: IECMan.dll sha256=%s qualified=%d", iecSha.c_str(), (int)iecOk);
    simCapable_ = plc_ && cpm_ && mx_ && pm_ && iecOk;
    Log("simulator: capable=%d plcControl=%p cpm=%p", (int)simCapable_, plc_.Address(), cpm_.Address());
    if (!iecOk) return;
    // 12.3.4: only a qualified image gets here, so these are the texts of the verified Mosaic.exe
    dialogTexts_ = sim::LoadDialogTexts(GetModuleHandleW(nullptr));
    std::string languages;
    for (auto& x : dialogTexts_) {
        languages += (languages.empty() ? "" : ",") + x.lang;
        std::string all;
        for (int i = 0; i < sim::TxCount; i++)
            all += (i ? "|" : "") + std::to_string(sim::kTextResourceIds[i]) + "='" + U8(x.t[i]) + "'";
        Log("simulator: dialog texts %s: %s", x.lang.c_str(), all.c_str());
    }
    Log("simulator: dialog texts loaded for [%s]%s", languages.c_str(),
        dialogTexts_.size() == sizeof(sim::kSupportedLanguages) / sizeof(sim::kSupportedLanguages[0])
            ? "" : " - dialogs of a missing language will not be recognised or confirmed");
    EnsureOnlineTexts();      // IECMan.dll may be loaded later than this plugin: tried again before a deploy
}

// Texts of D3/D4 from the loaded IECMan.dll, which must be the verified file. UI thread, no watcher running.
bool EnsureOnlineTexts() {
    if (!onlineTexts_.empty()) return true;
    HMODULE iec = GetModuleHandleW(L"IECMan.dll");
    wchar_t path[MAX_PATH * 2] = L"";
    if (!iec || !GetModuleFileNameW(iec, path, MAX_PATH * 2) || CanonicalPath(path) != CanonicalPath(iecManPath_)) {
        Log("simulator: IECMan.dll %s, texts of D3/D4 not loaded yet", iec ? "is loaded from another file" : "is not loaded");
        return false;
    }
    onlineTexts_ = sim::LoadOnlineTexts(iec);
    for (auto& x : onlineTexts_) {
        std::string all;
        for (int i = 0; i < sim::OxCount; i++)
            all += (i ? "|" : "") + std::to_string(sim::kOnlineTextResourceIds[i]) + "='" + U8(x.t[i]) + "'";
        Log("simulator: IECMan texts %s: %s", x.lang.c_str(), all.c_str());
    }
    Log("simulator: IECMan texts loaded for %zu language(s)", onlineTexts_.size());
    return !onlineTexts_.empty();
}

// Communication state events only invalidate the record of the loaded program (switching communication off discards
// the program of the simulator). Failure to subscribe is not fatal: the 1 s snapshot also observes "off".
void SimAdvise() {
    if (!simCapable_) return;
    DWORD c = 0;
    const std::string iid = IidText(IID_IMosaicCommStateEvent);
    HRESULT hr = centre_->AdviseInterface((LPSTR)iid.c_str(), static_cast<IMosaicCommStateEvent*>(this), &c);
    Log("AdviseInterface(%s) hr=0x%08lx cookie=%lu", iid.c_str(), (unsigned long)hr, c);
    if (SUCCEEDED(hr)) commCookie_ = c;
    SetTimer(hwnd_, kTimerSimStatus, 1000, nullptr);
}

void SimRelease() {
    StopWatcher();
    if (centre_ && commCookie_) { centre_->Unadvise(commCookie_); commCookie_ = 0; }
    cpm_.Close();
    plc_.Close();
}

void ForgetDeploy(const char* why) {
    Lock l(&snapLock_);
    if (snap_.deploy.valid) Log("simulator: record of the loaded build %s dropped (%s)", snap_.deploy.buildId.c_str(), why);
    snap_.deploy = LastDeploy();
}

// ---------------------------------------------------------------------------------------------
// Files, state, verification (12.3.2)
// ---------------------------------------------------------------------------------------------
static std::wstring PlcPathOf(const ProjectCache& p) {
    return p.open && !p.projectDir.empty() && !p.projectName.empty() ? p.projectDir + L"\\" + p.projectName + L".PLC" : L"";
}
static bool ReadPlcSettings(const std::wstring& path, sim::PlcSettings& s, std::string* bytes = nullptr) {
    std::string text;
    if (path.empty() || !ReadFileBytes(path, text, 1024 * 1024)) return false;
    s = sim::ParsePlc(text);
    if (bytes) *bytes = text;
    return true;
}

SimError PermissionDenied(const std::string& reason, const std::string& msg) { return SimError{E_PERMISSION, msg, reason}; }

// Point 1. Never calls any COM method of IMosaicPlcControl (4.2).
SimError CheckPlcFile(sim::PlcSettings& s, std::string* bytes = nullptr) {
    std::wstring path = PlcPathOf(project_);
    if (!ReadPlcSettings(path, s, bytes))
        return PermissionDenied("simulatorNotVerified", Tr("{0} cannot be read.", {U8(path)}));
    if (!sim::IsSimulator(s))
        return PermissionDenied("simulatorNotVerified", Tr("The project has no simulated connection in {0}: connection={1}, mosaicplc={2} (required connection=3, mosaicplc=1).", {U8(path), (s.connection.one() ? s.connection.value : "?"), (s.mosaicplc.one() ? s.mosaicplc.value : "?")}));
    return {};
}

struct LiveState {
    HRESULT hr = E_FAIL;
    int mode = -99;
    bool ownersRead = false;
    std::vector<DWORD> owners;
    bool On() const { return hr == S_OK && (mode == 0 || mode == 1); }
    // Switched off: 2 with S_FALSE (after opening a project) or with E_FAIL (after switching off in the menu).
    bool Off() const { return mode == 2 && (hr == S_FALSE || hr == E_FAIL); }
    std::string Text() const {
        std::string o;
        for (DWORD p : owners) o += (o.empty() ? "" : ",") + std::to_string(p);
        return "GetConnectionStatus=" + std::to_string(mode) + " hr=" + HrHex(hr) + " udp61682=[" + o + "]" + (ownersRead ? "" : " (unreadable)");
    }
};
LiveState ReadLive() {
    LiveState s;
    uiDepth_++;
    s.hr = plc_.GetConnectionStatus(&s.mode);
    uiDepth_--;
    s.ownersRead = UdpPortOwners(kSimPort, s.owners);
    Log("simulator: IMosaicPlcControl::GetConnectionStatus -> %d hr=0x%08lx", s.mode, (unsigned long)s.hr);
    return s;
}

// Points 2 and 3. UI thread only, after point 1.
SimError CheckSimulatorLive(const char* when) {
    LiveState s = ReadLive();
    Log("simulator check (%s): %s", when, s.Text().c_str());
    DWORD me = GetCurrentProcessId();
    bool foreign = false;
    for (DWORD p : s.owners) if (p != me) foreign = true;
    if (!s.ownersRead) return PermissionDenied("simulatorNotVerified", Tr("The owner of UDP port 61682 cannot be determined."));
    if (foreign) return PermissionDenied("simulatorNotVerified", Tr("UDP port 61682 is held by another process than this Mosaic instance."));
    if (s.Off())
        return PermissionDenied("simulatorOff", Tr("Communication with the simulator is off: turn it on (simulator connect, or in Mosaic PLC > Communication On)."));
    if (!s.On()) return PermissionDenied("simulatorNotVerified", Tr("The state of the communication cannot be verified ({0}).", {s.Text()}));
    if (!OwnedOnlyBy(s.owners, me))
        return PermissionDenied("simulatorNotVerified", Tr("The simulator of this Mosaic instance does not listen on UDP port 61682."));
    return {};
}

// ---------------------------------------------------------------------------------------------
// plc.deploy: the physical target (Bridge 0.7.0)
// ---------------------------------------------------------------------------------------------
static bool SameTarget(const sim::EthernetTarget& t, const std::string& ip, int port) { return t.ok && t.ip == ip && t.port == port; }

// .PLC on disk: an Ethernet target equal to the one the client sent (the client checked it against its allow-list).
SimError CheckTargetFile(const OpRec& op, sim::PlcSettings& s) {
    if (!IsPhysicalKind(op.kind)) return CheckPlcFile(s);
    std::wstring path = PlcPathOf(project_);
    if (!ReadPlcSettings(path, s)) return PermissionDenied("targetNotVerified", Tr("{0} cannot be read.", {U8(path)}));
    sim::EthernetTarget t = sim::ReadEthernetTarget(s);
    if (!t.ok) return PermissionDenied("targetNotVerified", Tr("The target in {0} cannot be verified: {1}.", {U8(path), t.why}));
    if (!SameTarget(t, op.targetIp, op.targetPort))
        return PermissionDenied("targetMismatch", Tr("The project has the target {1}:{2} in {0}, {3}:{4} was requested.", {U8(path), t.ip, std::to_string(t.port), op.targetIp, std::to_string(op.targetPort)}));
    return {};
}

struct EthernetLive {
    HRESULT hrStatus = E_FAIL, hrHow = E_FAIL, hrRemote = E_FAIL, hrParams = E_FAIL;
    int mode = -99, how = -99, port = 0;
    std::string ip;
    std::string Text() const {
        return "GetConnectionStatus=" + std::to_string(mode) + " hr=" + HrHex(hrStatus) + " GetHowRealised=" + std::to_string(how) +
               " hr=" + HrHex(hrHow) + " IsEthernetPlcRemoteChannelSelected hr=" + HrHex(hrRemote) + " GetEthernetPlcParams(local)=" +
               ip + ":" + std::to_string(port) + " hr=" + HrHex(hrParams);
    }
};
// UI thread. Only reads of Mosaic's state; nothing is sent to the PLC by these calls themselves.
EthernetLive ReadEthernetLive() {
    EthernetLive s;
    BYTE addr = 0;
    LPSTR ip = nullptr, domain = nullptr;
    USHORT port = 0;
    int tout = 0, rep = 0;
    VARIANT_BOOL tcp = 0, conv = 0, one = 0;
    uiDepth_++;
    s.hrStatus = plc_.GetConnectionStatus(&s.mode);
    s.hrHow = cpm_.GetHowRealised(&s.how);
    s.hrRemote = plc_.IsEthernetPlcRemoteChannelSelected();
    s.hrParams = plc_.GetEthernetPlcParams(VARIANT_FALSE, &addr, &ip, &domain, &port, &tout, &tcp, &conv, &one, &rep);
    uiDepth_--;
    s.ip = TakeHostString(ip);
    TakeHostString(domain);
    s.port = port;
    if (SUCCEEDED(s.hrParams) && tcp != VARIANT_FALSE) s.hrParams = E_FAIL;   // the channel must be UDP, as in the .PLC
    return s;
}

// The physical counterpart of points 2 and 3: communication is on, through the local Ethernet channel, to the target.
SimError CheckTargetLive(const OpRec& op, const char* when) {
    if (!IsPhysicalKind(op.kind)) return CheckSimulatorLive(when);
    EthernetLive s = ReadEthernetLive();
    Log("plc check (%s): %s target=%s:%d", when, s.Text().c_str(), op.targetIp.c_str(), op.targetPort);
    if (s.mode == 2 && (s.hrStatus == S_FALSE || s.hrStatus == E_FAIL))
        return PermissionDenied("plcOff", Tr("Communication with the PLC is off in Mosaic: turn it on (PLC > Communication On). The Bridge does not turn it on."));
    if (s.hrStatus != S_OK || (s.mode != 0 && s.mode != 1))
        return PermissionDenied("targetNotVerified", Tr("The state of the communication with the PLC cannot be verified ({0}).", {s.Text()}));
    if (s.hrHow != S_OK || s.how != 2)
        return PermissionDenied("targetNotVerified", Tr("The open channel of Mosaic is not Ethernet (GetHowRealised={0}).", {std::to_string(s.how)}));
    if (s.hrRemote != S_FALSE)
        return PermissionDenied("targetNotVerified", Tr("Mosaic has no local Ethernet channel selected (IsEthernetPlcRemoteChannelSelected hr={0}).", {HrHex(s.hrRemote)}));
    if (s.hrParams != S_OK || s.ip != op.targetIp || s.port != op.targetPort)
        return PermissionDenied("targetMismatch", Tr("Mosaic has the target {0}:{1} in memory (hr={2}), {3}:{4} was requested.", {s.ip, std::to_string(s.port), HrHex(s.hrParams), op.targetIp, std::to_string(op.targetPort)}));
    return {};
}

// Answer of plc.status, built by a pipe thread from the .PLC on disk only (no COM, nothing sent to the PLC).
std::string PlcStatusJson() {
    ProjectCache pc;
    {
        Lock l(&snapLock_);
        pc = snap_.project;
    }
    sim::PlcSettings s;
    bool havePlc = ReadPlcSettings(PlcPathOf(pc), s);
    minijson::Writer w;
    w.obj();
    if (havePlc) {
        w.obj("plcFile");
        auto field = [&](const char* k, const sim::Setting& v, bool sectionOk) {
            char* end = nullptr;
            long x = v.one() && sectionOk && !v.value.empty() ? strtol(v.value.c_str(), &end, 10) : 0;
            if (v.one() && sectionOk && end && !*end) w.n(k, x); else w.null(k);
        };
        field("connection", s.connection, s.selectionOk);
        field("mosaicplc", s.mosaicplc, s.selectionOk);
        field("networksel", s.networksel, s.selectionOk);
        field("iptcp", s.iptcp, s.selectionOk);
        field("isdyn", s.isdyn, s.selectionOk);
        if (s.selectionOk && s.ipaddr.one()) w.s("ipaddr", sim::Unquote(s.ipaddr.value)); else w.null("ipaddr");
        field("altport", s.altport, s.selectionOk);
        field("udpport", s.udpport, s.selectionOk);
        field("askrst", s.askrst, s.wusbOk);
        field("genrst", s.genrst, s.wusbOk);
        field("onlinechngs", s.onlinechngs, s.wusbOk);
        field("autofiletransfer", s.autofiletransfer, s.filesystemOk);
        w.end();
        sim::EthernetTarget t = sim::ReadEthernetTarget(s);
        if (t.ok) { w.obj("target").s("address", t.ip).n("port", t.port).end(); w.null("targetProblem"); }
        else { w.null("target").s("targetProblem", t.why); }
    } else {
        w.null("plcFile").null("target").s("targetProblem", pc.open ? Tr("the .PLC file cannot be read") : Tr("no project is open"));
    }
    w.end();
    return w.out;
}

// ---------------------------------------------------------------------------------------------
// Status snapshot (12.3.1): UI thread refreshes once a second and around every operation
// ---------------------------------------------------------------------------------------------
void RefreshSimStatus() {
    if (!simCapable_ || state_ != BState::Active) return;
    sim::PlcSettings s;
    if (!project_.open || CheckPlcFile(s)) {
        // not a simulator project: IMosaicPlcControl is not called at all
        if (!simPolled_.empty()) {
            Log("simulator: status polling through IMosaicPlcControl stopped");
            simPolled_.clear();
        }
        Lock l(&snapLock_);
        snap_.simStatus = SimStatusSnapshot();
        snap_.simStatus.statusAt = NowIso();
        return;
    }
    if (simPolled_ != PlcPathOf(project_)) {
        simPolled_ = PlcPathOf(project_);
        Log("simulator: status polling through IMosaicPlcControl started (%s says simulator)", U8(simPolled_).c_str());
    }
    int mode = -99;
    VARIANT_BOOL run = VARIANT_FALSE;
    uiDepth_++;
    HRESULT h1 = plc_.GetConnectionStatus(&mode);
    HRESULT h2 = plc_.GetRun(&run);
    uiDepth_--;
    SimStatusSnapshot n;
    LiveState ls;
    ls.hr = h1;
    ls.mode = mode;
    n.communication = ls.Off() ? "off" : ls.On() ? "on" : "unknown";
    n.hasStatus = true;
    n.connectionStatus = mode;
    n.hasRun = SUCCEEDED(h2) && ls.On();
    n.run = run != VARIANT_FALSE;
    n.statusAt = NowIso();
    {
        Lock l(&snapLock_);
        snap_.simStatus = n;
    }
    if (n.communication == "off") ForgetDeploy("communication is off");
}

void SimStatusTick() {
    HWND main = FindMainWindow(uiTid_);
    bool saveRecent = saveCtlTick_ && GetTickCount64() - saveCtlTick_ < 2000;
    if (uiDepth_ != 0 || building_ || saveRecent || !finalizingId_.empty() || connectPending_ || !main || !IsWindowEnabled(main) || ComputeModal(uiTid_).modal) return;
    RefreshSimStatus();
}

// Answer of simulator.status, built by a pipe thread: the snapshot plus .PLC and port owners read now.
std::string SimStatusJson() {
    ProjectCache pc;
    SimStatusSnapshot st;
    LastDeploy ld;
    int since;
    DWORD me = GetCurrentProcessId();
    {
        Lock l(&snapLock_);
        pc = snap_.project;
        st = snap_.simStatus;
        ld = snap_.deploy;
        since = snap_.buildsSinceDeploy;
    }
    sim::PlcSettings s;
    bool havePlc = ReadPlcSettings(PlcPathOf(pc), s);
    std::vector<DWORD> owners;
    bool ownersOk = UdpPortOwners(kSimPort, owners);
    bool verified = havePlc && sim::IsSimulator(s) && ownersOk && OwnedOnlyBy(owners, me) && st.communication == "on";
    minijson::Writer w;
    w.obj().s("communication", st.communication);
    if (st.hasStatus) w.n("connectionStatus", st.connectionStatus); else w.null("connectionStatus");
    if (st.hasRun) w.b("run", st.run); else w.null("run");
    w.so("statusAt", st.statusAt);
    if (havePlc) {
        w.obj("plcFile");
        auto field = [&](const char* k, const sim::Setting& v, bool sectionOk) {
            char* end = nullptr;
            long x = v.one() && sectionOk && !v.value.empty() ? strtol(v.value.c_str(), &end, 10) : 0;
            if (v.one() && sectionOk && end && !*end) w.n(k, x); else w.null(k);
        };
        field("connection", s.connection, s.selectionOk);
        field("mosaicplc", s.mosaicplc, s.selectionOk);
        field("askrst", s.askrst, s.wusbOk);
        field("genrst", s.genrst, s.wusbOk);
        field("onlinechngs", s.onlinechngs, s.wusbOk);
        w.end();
    } else w.null("plcFile");
    w.arr("portOwners");
    for (DWORD p : owners) w.n(nullptr, p);
    w.endArr().b("simulatorVerified", verified);
    if (ld.valid && pc.open && ld.epoch == pc.epoch) {
        w.obj("lastDeploy").s("buildId", ld.buildId).s("operationId", ld.operationId).s("restart", ld.restart).s("completedAt", ld.completedAt).end();
    } else w.null("lastDeploy");
    w.n("buildsSinceDeploy", since).end();
    return w.out;
}

// ---------------------------------------------------------------------------------------------
// Operation state (Operation.simulator, 12.3.5) and publication to readers
// ---------------------------------------------------------------------------------------------
static std::string SimJson(const SimRun& r) {
    minijson::Writer w;
    w.obj().s("phase", r.phase);
    if (const char* rn = sim::RestartName(r.restart)) w.s("restart", rn); else w.null("restart");
    if (const char* ra = sim::RestartName(r.restartApplied)) w.s("restartApplied", ra); else w.null("restartApplied");
    if (r.sent >= 0) w.b("sent", r.sent == 1); else w.null("sent");
    w.s("programState", r.programState);
    if (r.kind == "simulator.deploy" || r.kind == "plc.deploy") {
        if (r.method >= 0) w.s("method", r.method == 1 ? "online" : "standard"); else w.null("method");
        w.s("performed", r.performed);
        if (r.hasOnline) {
            w.obj("onlineChange").b("enabledInProject", r.onlineEnabled);
            if (r.verdict.empty()) w.null("verdict"); else w.s("verdict", r.verdict);
            w.arr("reasons");
            for (auto& x : r.reasons) w.s(nullptr, x);
            w.endArr().arr("messages");
            for (auto& x : r.messages) w.s(nullptr, x);
            w.endArr().end();
        } else w.null("onlineChange");
        // X-6: D5 "program names verification" and the Bridge's answer ("no" = nothing sent, "yes" = replaced)
        if (!r.nameCheck.empty()) {
            std::string answer;
            for (auto& d : r.dialogs) if (d.id == sim::DlgD5 && d.clicked) answer = d.declined ? "no" : "yes";
            w.obj("nameCheck").s("reason", r.nameCheck).so("answer", answer).end();
        } else w.null("nameCheck");
    }
    w.arr("dialogs");
    for (auto& d : r.dialogs) {
        w.obj();
        if (const char* n = sim::DialogName(d.id)) w.s("id", n); else w.null("id");
        w.s("windowClass", d.cls).s("caption", d.caption).so("button", d.button).so("by", d.by).s("appearedAt", d.appearedAt).so("closedAt", d.closedAt);
        w.end();
    }
    w.endArr();
    if (r.hasHr) w.s("setRunHr", HrHex(r.setRunHr)); else w.null("setRunHr");
    if (r.hasAfter) {
        w.obj("statusAfter");
        if (r.afterStatus != -99) w.n("connectionStatus", r.afterStatus); else w.null("connectionStatus");
        if (r.afterRunKnown) w.b("run", r.afterRun); else w.null("run");
        w.end();
    } else w.null("statusAfter");
    if (r.kind == "simulator.connect") { if (r.toggled >= 0) w.b("toggled", r.toggled == 1); else w.null("toggled"); }
    w.end();
    return w.out;
}

void SimPublish() {
    Lock p(&simPubLock_);
    std::string json, opId, cls, caption;
    bool active, has;
    std::vector<DialogText> texts;
    {
        Lock l(&simLock_);
        if (sim_.opId.empty()) return;
        json = SimJson(sim_);
        opId = sim_.opId;
        active = sim_.active;
        has = sim_.interHas;
        cls = sim_.interClass;
        caption = sim_.interCaption;
        texts = sim_.interTexts;
    }
    Lock l(&snapLock_);
    if (OpRec* o = FindOpLocked(opId)) o->simJson = json;
    snap_.simActiveOp = active ? opId : "";
    snap_.simInterHas = active && has;
    snap_.simInterClass = cls;
    snap_.simInterCaption = caption;
    snap_.simInterTexts = texts;
}

void SimBegin(const OpRec& op) {
    {
        Lock l(&simLock_);
        sim_ = SimRun();
        sim_.active = true;
        sim_.opId = op.id;
        sim_.kind = op.kind;
        sim_.restart = op.restart;
        sim_.method = op.method;
        sim_.plcPath = PlcPathOf(project_);
        sim_.physical = IsPhysicalKind(op.kind);
        sim_.targetIp = op.targetIp;
        sim_.targetPort = op.targetPort;
    }
    SimPublish();
}
void SimPhase(const char* phase) {
    {
        Lock l(&simLock_);
        sim_.phase = phase;
    }
    Log("sim op=%s phase=%s", sim_.opId.c_str(), phase);
    SimPublish();
}

void SimFinish(const char* result, const SimError& err = SimError()) {
    StopWatcher();
    std::string opId;
    ModalInfo mi;
    {
        Lock l(&simLock_);
        sim_.phase = "completed";
        sim_.active = false;
        opId = sim_.opId;
        mi.has = sim_.interHas;
        mi.cls = sim_.interClass;
        mi.caption = sim_.interCaption;
        mi.texts = sim_.interTexts;
        sim_.interHas = false;
    }
    SimPublish();
    Log("sim op=%s result=%s %s %s", opId.c_str(), result, err.code ? ErrName(err.code) : "-", err.msg.c_str());
    CompleteOp(opId, result, err.code, err.msg, err.reason, &mi, err.reasons);
}

// ---------------------------------------------------------------------------------------------
// Watcher thread: dialog records, closed-list policy, stable interaction
// ---------------------------------------------------------------------------------------------
// Called on the UI thread before SetRun / a menu command; windows already visible are not part of the operation.
void StartWatcher(const std::vector<sim::DialogId>& expected, bool armed) {
    StopWatcher();
    {
        Lock l(&simLock_);
        sim_.expected = expected;
        sim_.next = 0;
        sim_.armed = armed && !expected.empty();
        sim_.disarmReason.clear();
        sim_.deviated = false;
        sim_.preexisting.clear();
        for (HWND h : ThreadWindows(uiTid_)) if (IsWindowVisible(h)) sim_.preexisting.push_back(h);
        sim_.candidate = nullptr;
        sim_.interHas = false;
    }
    if (!watchStop_) watchStop_ = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    ResetEvent(watchStop_);
    AddRef();
    watchThread_ = CreateThread(nullptr, 0, WatchThreadProc, this, 0, nullptr);
    if (!watchThread_) {
        Release();
        Lock l(&simLock_);
        sim_.armed = false;
        sim_.disarmReason = "watcher thread not started";
        Log("sim: watcher thread not started, no dialog will be confirmed");
    }
}

void StopWatcher() {
    if (!watchThread_) return;
    {
        Lock l(&simLock_);
        sim_.armed = false;
    }
    SetEvent(watchStop_);
    // BM_GETCHECK of the watcher is sent with a 300 ms timeout, so this cannot deadlock for long.
    if (WaitForSingleObject(watchThread_, 3000) != WAIT_OBJECT_0) Log("sim: watcher thread did not stop in time");
    CloseHandle(watchThread_);
    watchThread_ = nullptr;
    WatchTick();   // record dialogs closed since the last pass (policy is disarmed)
}

static DWORD WINAPI WatchThreadProc(void* p) {
    Bridge* br = (Bridge*)p;
    try {
        while (WaitForSingleObject(br->watchStop_, 50) == WAIT_TIMEOUT) br->WatchTick();
    } catch (...) { Log("sim watcher: exception"); }
    br->Release();
    return 0;
}

void Disarm(const std::string& why, bool closedByOther = false) {     // simLock_ held
    if (!closedByOther) sim_.deviated = true;
    if (!sim_.armed && !sim_.disarmReason.empty()) return;
    sim_.armed = false;
    sim_.disarmReason = why;
    Log("sim op=%s dialogs are no longer confirmed: %s", sim_.opId.c_str(), why.c_str());
}

struct SimClick {
    HWND dialog;
    sim::DialogId id;
    int lang, restart;
    std::wstring plcPath, signature;
    bool cancelOnline, d4Allowed, replaceProgram;
    bool physical;
    std::string targetIp;
    int targetPort;
};

static sim::SeenDialog SeenOf(const SimDialog& d) {
    return {d.id, d.clicked, d.closed, d.confirmed, d.sendButton, d.handedOver, d.declined};
}
std::vector<sim::SeenDialog> SeenDialogs() {     // simLock_ held
    std::vector<sim::SeenDialog> v;
    for (auto& d : sim_.dialogs) v.push_back(SeenOf(d));
    return v;
}
// D3 that handed over and whose D4 was not answered by the Bridge's click was finally closed by someone else.
bool WarningAnsweredByBridge() {                  // simLock_ held
    for (auto& d : sim_.dialogs) if (d.id == sim::DlgD4) return d.clicked && !d.ineffective;
    return false;
}

static std::string Joined(std::vector<sim::ChildText> v) {
    std::string o;
    for (auto& b : sim::VisualOrder(v)) o += (o.empty() ? "" : "|") + U8(b);
    return o;
}

void WatchTick() {
    bool changed = false;
    std::vector<SimClick> clicks;
    std::vector<std::pair<HWND, std::wstring>> decide;   // D3 windows that stayed unchanged long enough
    {
        Lock l(&simLock_);
        if (!sim_.active) return;
        ULONGLONG now = GetTickCount64();
        HWND main = FindMainWindow(uiTid_);
        // closed dialogs
        for (auto& d : sim_.dialogs) {
            if (d.closed || (IsWindow(d.hwnd) && IsWindowVisible(d.hwnd))) continue;
            d.closed = true;
            d.settling = false;
            d.closedAt = NowIso();
            d.confirmed = d.clicked && !d.ineffective && (!d.handedOver || WarningAnsweredByBridge());
            d.by = d.confirmed ? "bridge" : "human";
            changed = true;
            Log("sim op=%s dialog closed id=%s class=%s by=%s", sim_.opId.c_str(), sim::DialogName(d.id) ? sim::DialogName(d.id) : "-",
                d.cls.c_str(), d.by.c_str());
            if (d.confirmed && d.handedOver) {}       // the step was counted when D4 appeared
            else if (d.confirmed) {
                sim_.next++;
                const char* phase = sim::PhaseAfterConfirm(sim_.expected, sim_.next, d.id, sim_.cancelOnline, sim_.replaceProgram);
                if (phase && (sim_.phase == "confirming" || sim_.phase == "onlineDecision") && sim_.phase != phase) {
                    sim_.phase = phase;
                    Log("sim op=%s phase=%s", sim_.opId.c_str(), phase);
                }
            } else Disarm("a dialog was closed by someone else", true);
        }
        // new dialogs: visible top-level windows of the UI thread with a title bar, except the transient ones
        for (HWND h : ThreadWindows(uiTid_)) {
            if (h == main || !IsWindowVisible(h) || (GetWindowLongW(h, GWL_STYLE) & WS_CAPTION) != WS_CAPTION) continue;
            if (std::find(sim_.preexisting.begin(), sim_.preexisting.end(), h) != sim_.preexisting.end()) continue;
            bool known = false;
            for (auto& d : sim_.dialogs) if (d.hwnd == h && !d.closed) known = true;
            std::wstring cls = ClassOf(h);
            if (known || sim::IsTransientClass(cls)) continue;
            std::wstring caption = TextOf(h);
            sim::DialogDesc desc = DescribeDialog(cls, caption, ReadChildren(h));
            SimDialog d;
            d.hwnd = h;
            if (cls == sim::kOnlineDialogClass) d.settling = true;   // its first appearance proves nothing
            else {
                sim::DialogMatch match = sim::ClassifyDialog(desc, dialogTexts_, onlineTexts_);
                d.id = match.id;
                d.lang = match.lang;
                if (d.lang >= 0) d.langName = d.id == sim::DlgD4 ? onlineTexts_[d.lang].lang : dialogTexts_[d.lang].lang;
            }
            d.cls = U8(cls);
            d.caption = U8(caption);
            d.appearedAt = NowIso();
            d.appearTick = now;
            std::string buttons = Joined(cls == L"#32770" ? desc.winButtons : desc.buttons);
            std::string checks;
            for (auto& c : desc.checks) checks += (checks.empty() ? "" : "|") + U8(c.text);
            Log("sim op=%s dialog appeared id=%s lang=%s class=%s caption='%s' buttons=[%s] checkboxes=[%s]%s", sim_.opId.c_str(),
                sim::DialogName(d.id) ? sim::DialogName(d.id) : "-", d.langName.empty() ? "-" : d.langName.c_str(),
                d.cls.c_str(), d.caption.c_str(), buttons.c_str(), checks.c_str(), d.settling ? " (waiting until it stays unchanged)" : "");
            // X-6: D5 is optional; right after the Bridge's own D1 it joins the expected sequence (with "No" it ends it)
            if (d.id == sim::DlgD5 && sim_.armed && sim::AcceptNameCheck(sim_.expected, sim_.next, sim_.replaceProgram)) {
                if (const char* why = sim::NameCheckReason(desc, dialogTexts_[d.lang])) sim_.nameCheck = why;
                Log("sim op=%s program names verification after D1: %s, the Bridge answers %s", sim_.opId.c_str(),
                    sim_.nameCheck.c_str(), sim_.replaceProgram ? "Yes (ifProgramNameDiffers=replace)" : "No");
            }
            for (auto& p : sim_.dialogs) {
                if (!sim::HandsOverToD4(sim_.expected, sim_.next, SeenOf(p), d.id)) continue;
                p.handedOver = true;
                sim_.next++;
                Log("sim op=%s the HALT warning opened on top of D3 after the Bridge's Send", sim_.opId.c_str());
                break;
            }
            sim_.dialogs.push_back(d);
            changed = true;
        }
        // D3 settles: nothing is decided while it changes or while Send is disabled
        for (auto& d : sim_.dialogs) {
            if (d.closed || !d.settling) continue;
            sim::DialogDesc desc = DescribeDialog(sim::kOnlineDialogClass, TextOf(d.hwnd), ReadChildren(d.hwnd));
            std::wstring signature = sim::DialogSignature(desc);
            if (signature != d.signature) {
                d.signature = signature;
                d.stableTick = now;
                continue;
            }
            sim::DialogMatch match = sim::ClassifyDialog(desc, dialogTexts_, onlineTexts_);
            if (sim::SettleOnlineDialog(desc, match, now - d.stableTick, onlineTexts_) != sim::SettleWait)
                decide.push_back({d.hwnd, signature});
        }
        // policy
        if (sim_.armed) {
            int open = 0;
            for (auto& d : sim_.dialogs) {
                if (d.closed || d.handedOver) continue;
                open++;
                // an undecided D3 is waited for only where D3 is the next expected dialog
                bool expectedNow = sim_.next < sim_.expected.size() &&
                                   (d.settling ? sim_.expected[sim_.next] == sim::DlgD3 : d.id == sim_.expected[sim_.next]);
                if (!expectedNow) { Disarm(d.id == sim::DlgUnknown ? "dialog outside the closed list: " + d.cls : "dialog out of the expected order: " + d.cls); break; }
                if (d.clicked && now - d.clickTick > 5000) { d.ineffective = true; Disarm("dialog did not close within 5 s after the click"); break; }
            }
            if (sim_.armed && open == 1) {
                for (auto& d : sim_.dialogs) {
                    if (d.closed || d.handedOver || d.clicked || d.settling || now - d.appearTick < 400 || !IsWindowEnabled(d.hwnd)) continue;
                    clicks.push_back({d.hwnd, (sim::DialogId)d.id, d.lang, sim_.restart, sim_.plcPath, d.signature, sim_.cancelOnline,
                                      sim::MayClickD4(SeenDialogs(), sim_.wasRunning), sim_.replaceProgram,
                                      sim_.physical, sim_.targetIp, sim_.targetPort});
                }
            }
        }
        // 3.9 during simulator operations: the same titled window for at least 1 s
        ModalInfo m = ComputeModal(uiTid_);
        HWND cand = m.modal && m.has ? m.hwnd : nullptr;
        if (cand != sim_.candidate) { sim_.candidate = cand; sim_.candidateSince = now; }
        bool has = cand && now - sim_.candidateSince >= 1000;
        std::string cls = has ? m.cls : "", caption = has ? m.caption : "";
        std::vector<DialogText> texts = has ? m.texts : std::vector<DialogText>();
        auto sameTexts = [](const std::vector<DialogText>& a, const std::vector<DialogText>& b) {
            if (a.size() != b.size()) return false;
            for (size_t i = 0; i < a.size(); i++) if (a[i].cls != b[i].cls || a[i].text != b[i].text) return false;
            return true;
        };
        if (has != sim_.interHas || cls != sim_.interClass || caption != sim_.interCaption || !sameTexts(texts, sim_.interTexts)) {
            sim_.interHas = has;
            sim_.interClass = cls;
            sim_.interCaption = caption;
            sim_.interTexts = texts;
            changed = true;
            if (has) Log("sim op=%s interaction class=%s caption='%s'", sim_.opId.c_str(), cls.c_str(), caption.c_str());
        }
    }
    for (auto& c : clicks) ConfirmDialog(c);
    for (auto& d : decide) DecideOnlineDialog(d.first, d.second);
    if (changed) SimPublish();
}

// D3 stayed unchanged: read the message list (no click), then decide whether it is the verified state "will NOT be done
// online". Anything else disarms the policy and is left to a human. Called without simLock_ (messages are sent).
void DecideOnlineDialog(HWND dialog, const std::wstring& signature) {
    std::vector<std::wstring> lines;
    bool complete = ReadOnlineMessages(dialog, onlineTexts_, lines);
    sim::DialogDesc desc = DescribeDialog(ClassOf(dialog), TextOf(dialog), ReadChildren(dialog));
    bool decided = false;
    {
        Lock l(&simLock_);
        for (auto& d : sim_.dialogs) {
            if (d.hwnd != dialog || d.closed || !d.settling) continue;
            if (sim::DialogSignature(desc) != signature) break;      // it changed meanwhile: settles again
            sim::DialogMatch match = sim::ClassifyDialog(desc, dialogTexts_, onlineTexts_);
            d.settling = false;
            d.caption = U8(desc.caption);
            std::string panels;
            for (auto& p : desc.panels) panels += (panels.empty() ? "" : "|") + U8(p);
            std::vector<std::string> reasons, messages;
            for (auto& line : lines) messages.push_back(U8(line));
            if (match.id == sim::DlgD3) {
                d.id = sim::DlgD3;
                d.lang = match.lang;
                d.langName = onlineTexts_[match.lang].lang;
                reasons = sim::OnlineReasons(lines, onlineTexts_[match.lang]);
            }
            std::string joined;
            for (auto& r : reasons) joined += (joined.empty() ? "" : ",") + r;
            Log("sim op=%s online dialog decided after %llu ms: %s lang=%s caption='%s' buttons=[%s] reasons=[%s] messagesComplete=%d panels=[%s]",
                sim_.opId.c_str(), GetTickCount64() - d.appearTick,
                d.id == sim::DlgD3 ? "D3, the change will NOT be done online" : "state not recognised",
                d.langName.empty() ? "-" : d.langName.c_str(), d.caption.c_str(), Joined(desc.buttons).c_str(), joined.c_str(),
                (int)complete, panels.c_str());
            for (auto& m : messages) Log("sim op=%s online message: %s", sim_.opId.c_str(), m.c_str());
            if (sim_.hasOnline) {
                sim_.verdict = d.id == sim::DlgD3 ? "unavailable" : "unrecognized";
                sim_.reasons = reasons;
                sim_.messages = messages;
            }
            if (d.id != sim::DlgD3) Disarm("dialog outside the closed list: " + d.cls + " in a state that is not recognised");
            decided = true;
        }
    }
    if (decided) SimPublish();
}

// One posted confirmation of a listed dialog. Re-verifies the dialog, its check boxes and the simulator.
void ConfirmDialog(const SimClick& c) {
    std::vector<ChildWindow> kids = ReadChildren(c.dialog);
    std::wstring cls = ClassOf(c.dialog), caption = TextOf(c.dialog);
    std::string why;
    sim::PlcSettings s;
    std::vector<DWORD> owners;
    HWND button = nullptr;
    std::wstring buttonText;
    int hits = 0;
    if (c.id == sim::DlgD4) {
        // the buttons of the Windows message box come from Windows: only the control id IDYES identifies "yes"
        for (auto& k : kids)
            if (_wcsicmp(k.cls.c_str(), L"Button") == 0 && !IsCheckLike(k) && k.ctrlId == sim::kD4YesControlId && IsWindowEnabled(k.hwnd)) {
                button = k.hwnd;
                buttonText = k.text;
                hits++;
            }
    } else {
        const wchar_t* target = nullptr;
        if (c.id == sim::DlgD3) {
            if (c.lang >= 0 && c.lang < (int)onlineTexts_.size()) target = sim::OnlineButtonFor(onlineTexts_[c.lang], c.cancelOnline);
        } else if (c.lang >= 0 && c.lang < (int)dialogTexts_.size()) target = sim::ButtonFor(dialogTexts_[c.lang], c.id, c.restart, c.replaceProgram);
        for (auto& k : kids)
            if (target && k.cls == L"TButton" && k.text == target && IsWindowEnabled(k.hwnd)) {
                button = k.hwnd;
                buttonText = k.text;
                hits++;
            }
    }
    sim::DialogDesc desc = DescribeDialog(cls, caption, kids);
    sim::DialogMatch match = sim::ClassifyDialog(desc, dialogTexts_, onlineTexts_);
    if (match.id != c.id || match.lang != c.lang || (c.id == sim::DlgD3 && sim::DialogSignature(desc) != c.signature)) why = "the dialog changed";
    else if (!AllUnchecked(kids, why)) {}
    else if (!ReadPlcSettings(c.plcPath, s)) why = ".PLC cannot be read";
    else if (!c.physical && !sim::IsSimulator(s)) why = ".PLC no longer says simulator";
    else if (c.physical && !SameTarget(sim::ReadEthernetTarget(s), c.targetIp, c.targetPort)) why = ".PLC no longer names the target";
    else if (c.id == sim::DlgD3 && sim::ReadOnlineChanges(s) != 1) why = ".PLC no longer says that online changes are enabled";
    else if (c.id == sim::DlgD4 && !c.d4Allowed) why = "HALT warning without the Bridge's own Send from RUN";
    else if (!c.physical && (!UdpPortOwners(kSimPort, owners) || !OwnedOnlyBy(owners, GetCurrentProcessId()))) why = "UDP 61682 is not owned only by this Mosaic";
    else if (hits != 1) why = "button not found exactly once";
    else if (sim::IsForceButton(buttonText, onlineTexts_)) why = "forcing an online change is never clicked";
    Lock l(&simLock_);
    for (auto& d : sim_.dialogs) {
        if (d.hwnd != c.dialog || d.closed || d.clicked) continue;
        if (!sim_.armed) return;
        if (!why.empty()) { Disarm(why); d.note = why; return; }
        BOOL posted = PostMessageW(button, BM_CLICK, 0, 0);
        d.clicked = true;
        d.clickTick = GetTickCount64();
        d.button = U8(buttonText);
        d.sendButton = c.id == sim::DlgD3 && !c.cancelOnline;
        d.declined = c.id == sim::DlgD5 && !c.replaceProgram;
        Log("sim op=%s confirm id=%s lang=%s button='%s' controlId=%d posted=%d afterMs=%llu checkboxesUnchecked=1",
            sim_.opId.c_str(), sim::DialogName(c.id), d.langName.c_str(), d.button.c_str(), GetDlgCtrlID(button),
            (int)posted, d.clickTick - d.appearTick);
        if (!posted) Disarm("PostMessage failed");
    }
}

// ---------------------------------------------------------------------------------------------
// SetRun
// ---------------------------------------------------------------------------------------------
HRESULT CallSetRun(bool run, const char* purpose) {
    Log("sim op=%s SetRun(%s) called (%s)", sim_.opId.c_str(), run ? "TRUE" : "FALSE", purpose);
    double t0 = Ms();
    uiDepth_++;
    HRESULT hr = plc_.SetRun(run ? VARIANT_TRUE : VARIANT_FALSE);
    uiDepth_--;
    Log("sim op=%s SetRun(%s) returned hr=0x%08lx ms=%.0f", sim_.opId.c_str(), run ? "TRUE" : "FALSE", (unsigned long)hr, Ms() - t0);
    return hr;
}

void ReadStatusAfter() {
    int mode = -99;
    VARIANT_BOOL run = VARIANT_FALSE;
    uiDepth_++;
    HRESULT h1 = plc_.GetConnectionStatus(&mode);
    HRESULT h2 = plc_.GetRun(&run);
    uiDepth_--;
    Log("sim op=%s statusAfter GetConnectionStatus=%d hr=0x%08lx GetRun=%d hr=0x%08lx", sim_.opId.c_str(), mode,
        (unsigned long)h1, (int)(run != VARIANT_FALSE), (unsigned long)h2);
    Lock l(&simLock_);
    sim_.hasAfter = true;
    // "off" comes with E_FAIL after it was switched off, and a dead simulator may answer -1: both are facts
    sim_.afterStatus = SUCCEEDED(h1) || mode == 2 || mode == -1 ? mode : -99;
    sim_.afterRunKnown = SUCCEEDED(h2);
    sim_.afterRun = run != VARIANT_FALSE;
}
bool AfterIs(bool running) {
    Lock l(&simLock_);
    return sim_.afterStatus == (running ? 1 : 0) && sim_.afterRunKnown && sim_.afterRun == running;
}

// Z-72: after SetRun the communication is off or in error (e.g. the simulator died). Nothing is known about the program
// then, whatever else happened; the error windows of Mosaic are never answered. true = the operation was finished.
bool FinishIfCommunicationLost() {
    int mode;
    bool physical;
    {
        Lock l(&simLock_);
        mode = sim_.afterStatus;
        if (!sim::CommunicationLost(mode)) return false;
        sim_.programState = "unknown";
        if (sim_.kind == "simulator.deploy" || sim_.kind == "plc.deploy") sim_.performed = "unknown";
        physical = sim_.physical;
    }
    if (!physical) ForgetDeploy("communication with the simulator was lost");
    RefreshSimStatus();
    SimFinish("failed", {E_INTERNAL, Tr("{0} was lost during the operation (GetConnectionStatus={1}); the state of the program in the PLC is unknown.", {std::string(physical ? Tr("Communication with the PLC") : Tr("Communication with the simulator")), std::to_string(mode)}), "communicationLost"});
    return true;
}

SimError ProjectExpected(const OpRec& op) {
    if (!project_.open) return {E_NOPROJECT, Tr("No project is open."), ""};
    if (!op.groupPath.empty() && !ProjectMatches(op.groupPath, op.projectName))
        return {E_STALE, Tr("The open project does not match expected ({0}, {1}).", {U8(project_.groupPath), U8(project_.projectName)}), ""};
    return {};
}

// 12.3.3 points 2-4 on the Bridge side: the last build of this instance, unchanged epoch, unchanged artifact.
SimError CheckDeployedBuild(const OpRec& op) {
    if (history_.empty() || history_.back().buildId != op.buildId)
        return {E_STALE, Tr("The build {0} is not the last build of this instance. Only the last build can be deployed (build again).", {op.buildId}), ""};
    const BuildRecord& b = history_.back();
    if (b.phase != "done" && b.phase != "postBuild") return {E_BUSY, Tr("The build has not finished yet."), "build"};
    if (CanonicalPath(b.groupPath) != CanonicalPath(project_.groupPath) || !SameName(b.projectName, project_.projectName))
        return {E_STALE, Tr("The last build belongs to another project."), ""};
    if (b.epochAtStart != project_.epoch || b.epochAtEnd != project_.epoch)
        return {E_STALE, Tr("The project has been reopened or switched since the build (projectEpoch). Build again."), ""};
    sim::DeployBuildFacts facts;
    facts.api = b.origin == "api";
    facts.allowed = b.decision == "allow";
    facts.link = b.cbLink;
    facts.end = b.cbEnd;
    facts.compileOk = b.compileHr == S_OK && b.errors == 0;
    facts.programCompiledOk = b.programCompiledOk;
    std::string refusal = sim::DeployBuildRefusal(sim::CheckDeployBuildFacts(facts));
    if (!refusal.empty()) {
        Log("sim op=%s buildId=%s refused: origin=%s decision=%s link=%d end=%d programCompiledOk=%d", op.id.c_str(), b.buildId.c_str(),
            b.origin.c_str(), b.decision.c_str(), (int)b.cbLink, (int)b.cbEnd, b.programCompiledOk);
        return {E_STALE, refusal, ""};
    }
    if (CanonicalPath(op.artifactPath) != CanonicalPath(b.artifactPath))
        return PermissionDenied("artifactMismatch", Tr("The artifact does not match the build {0}.", {op.buildId}));
    FileState now = GetFileState(b.artifactPath, true);
    if (!now.exists || now.size != op.artifactSize || now.mtime != op.artifactMtime || now.size != b.after.size || now.mtime != b.after.mtime)
        return PermissionDenied("artifactMismatch", Tr("The file {0} has changed since the build (size or write time).", {U8(b.artifactPath)}));
    return {};
}

// ---------------------------------------------------------------------------------------------
// simulator.deploy and simulator.run (12.3.5)
// ---------------------------------------------------------------------------------------------
void ExecSimRun(const OpRec& op) {
    bool physical = IsPhysicalKind(op.kind);   // plc.deploy: a physical PLC, always a sending deploy
    bool deploy = op.kind == "simulator.deploy" || physical;
    SimBegin(op);
    if (SimError e = ProjectExpected(op)) { SimFinish("failed", e); return; }
    RefreshSimStatus();
    sim::PlcSettings plc;
    if (SimError e = CheckTargetFile(op, plc)) { SimFinish("failed", e); return; }
    sim::RestartSettings rs = sim::ReadRestartSettings(plc);
    if (!rs.valid) {
        SimFinish("failed", PermissionDenied(physical ? "targetNotVerified" : "simulatorNotVerified", Tr("askrst/genrst is missing or invalid in [plcwusb].")));
        return;
    }
    if (!rs.ask && rs.genrst != op.restart) {
        SimFinish("failed", PermissionDenied("restartFixedByProject", Tr("The project suppresses the question about the restart (askrst=0) with the type {0}; the requested type {1} cannot be chosen.", {sim::RestartName(rs.genrst), sim::RestartName(op.restart)})));
        return;
    }
    // Z-70: whether a send also shows the online change dialog; the setting is only read, never changed
    int onlineSetting = sim::ReadOnlineChanges(plc);
    if (deploy) {
        if (onlineSetting < 0) {
            SimFinish("failed", PermissionDenied(physical ? "targetNotVerified" : "simulatorNotVerified", Tr("onlinechngs is missing or invalid in [plcwusb].")));
            return;
        }
        // Bridge 0.7.1: with online changes on, Mosaic would offer an online change instead of the whole program
        if (physical && !sim::PhysicalDeployAllowed(onlineSetting)) {
            SimFinish("failed", PermissionDenied("onlineChangesEnabled", Tr("The project has online changes enabled in its .PLC (onlinechngs=1); plc.deploy requires onlinechngs=0.")));
            return;
        }
        Lock l(&simLock_);
        sim_.hasOnline = onlineSetting == 1 || op.method == 1;
        sim_.onlineEnabled = onlineSetting == 1;
    }
    // 12.3.2 points 2-3 come before the build binding, so that a switched-off communication is reported as such (4.5);
    // an observed "off" also drops the record of the loaded program.
    if (SimError e = CheckTargetLive(op, "checking")) { RefreshSimStatus(); SimFinish("failed", e); return; }
    LastDeploy ld;
    int since;
    {
        Lock l(&snapLock_);
        ld = snap_.deploy;
        since = snap_.buildsSinceDeploy;
    }
    // the Bridge keeps no record of the program of a physical PLC: every plc.deploy sends
    bool loaded = !physical && ld.valid && ld.epoch == project_.epoch && since == 0;
    bool alreadyLoaded = deploy && loaded && ld.buildId == op.buildId;
    if (deploy) {
        if (SimError e = CheckDeployedBuild(op)) { SimFinish("failed", e); return; }
    } else if (!loaded) {
        SimFinish("failed", {E_STALE, Tr("The last build is not loaded (use simulator deploy)."), ""});
        return;
    }
    bool sends = deploy && !alreadyLoaded;
    VARIANT_BOOL runningBefore = VARIANT_FALSE;
    uiDepth_++;
    HRESULT hrb = plc_.GetRun(&runningBefore);
    int modeBefore = -99;
    HRESULT hsb = plc_.GetConnectionStatus(&modeBefore);
    uiDepth_--;
    if (FAILED(hrb) || hsb != S_OK || (modeBefore != 0 && modeBefore != 1)) {
        SimFinish("failed", PermissionDenied(physical ? "targetNotVerified" : "simulatorNotVerified",
                                             physical ? Tr("The state of the PLC cannot be read.") : Tr("The state of the simulator cannot be read.")));
        return;
    }
    bool wasRunning = modeBefore == 1 && runningBefore != VARIANT_FALSE;
    // Z-70: an online change was asked for, the project does not allow one and no standard send was permitted instead
    if (sends && op.method == 1 && onlineSetting == 0 && op.ifOnlineUnavailable == 0) {
        Log("sim op=%s online changes are disabled in the project (onlinechngs=0): SetRun is not called", op.id.c_str());
        {
            Lock l(&simLock_);
            sim_.verdict = "unavailable";
            sim_.reasons = {"disabledInProject"};
            sim_.programState = "old";
            sim_.sent = 0;
        }
        RefreshSimStatus();
        SimFinish("failed", {E_ONLINE, Tr("The online change cannot be made: the project does not allow it (onlinechngs=0). Nothing was uploaded."), "",
                             {"disabledInProject"}});
        return;
    }
    bool onlineDialog = sends && onlineSetting == 1;
    bool cancelOnline = onlineDialog && op.method == 1 && op.ifOnlineUnavailable == 0;
    if (onlineDialog && !EnsureOnlineTexts()) {
        SimFinish("failed", PermissionDenied(physical ? "targetNotVerified" : "simulatorNotVerified", Tr("The texts of the online change dialog cannot be read from IECMan.dll.")));
        return;
    }
    std::vector<sim::DialogId> expected = sim::ExpectedSequence(sends, wasRunning, rs.ask, onlineDialog, cancelOnline);
    std::string seq;
    for (auto d : expected) seq += (seq.empty() ? "" : ",") + std::string(sim::DialogName(d));
    if (physical) Log("sim op=%s physical target %s:%d", op.id.c_str(), op.targetIp.c_str(), op.targetPort);
    Log("sim op=%s %s restart=%s buildId=%s sends=%d wasRunning=%d askrst=%d genrst=%d onlinechngs=%d method=%d ifOnlineUnavailable=%d ifProgramNameDiffers=%d expectedDialogs=[%s] runAfter=%d",
        op.id.c_str(), op.kind.c_str(), sim::RestartName(op.restart), op.buildId.c_str(), (int)sends, (int)wasRunning, (int)rs.ask, rs.genrst,
        onlineSetting, op.method, op.ifOnlineUnavailable, op.ifProgramNameDiffers, seq.c_str(), (int)op.runAfter);
    // 12.3.2: once more immediately before SetRun
    sim::PlcSettings again;
    if (SimError e = CheckTargetFile(op, again)) { SimFinish("failed", e); return; }
    if (deploy && sim::ReadOnlineChanges(again) != onlineSetting) {
        SimFinish("failed", PermissionDenied(physical ? "targetNotVerified" : "simulatorNotVerified", Tr("The setting onlinechngs changed during the checks.")));
        return;
    }
    if (SimError e = CheckTargetLive(op, "before SetRun")) { SimFinish("failed", e); return; }
    {
        Lock l(&simLock_);
        sim_.wasRunning = wasRunning;
        sim_.cancelOnline = cancelOnline;
        sim_.replaceProgram = op.ifProgramNameDiffers == 1;
        sim_.performed = sends ? "unknown" : "none";
    }
    StartWatcher(expected, true);
    SimPhase(expected.empty() ? "transferring" : "confirming");
    HRESULT hr = CallSetRun(true, op.kind.c_str());
    StopWatcher();
    {
        Lock l(&simLock_);
        sim_.hasHr = true;
        sim_.setRunHr = hr;
    }
    SimPhase("verifying");
    ReadStatusAfter();

    // evaluation (sim::EvaluateRun, from the recorded facts only)
    sim::RunFacts facts;
    facts.sends = sends;
    facts.cancelOnline = cancelOnline;
    facts.askRestart = rs.ask;
    facts.wasRunning = wasRunning;
    facts.setRunOk = hr == S_OK;
    facts.setRunSucceeded = SUCCEEDED(hr);
    std::string disarm, nameCheck, nameCaption;
    std::vector<std::string> reasons;
    {
        Lock l(&simLock_);
        facts.seen = SeenDialogs();
        facts.expected = sim_.expected;       // D5 joins the sequence only when it appears (X-6)
        disarm = sim_.disarmReason;
        facts.disarmed = !disarm.empty();
        facts.deviated = sim_.deviated;
        facts.statusAfter = sim_.afterStatus;
        facts.runAfterKnown = sim_.afterRunKnown;
        facts.runAfter = sim_.afterRun;
        reasons = sim_.reasons;
        nameCheck = sim_.nameCheck;
        for (auto& d : sim_.dialogs) if (d.id == sim::DlgD5) nameCaption = d.caption;
    }
    sim::RunVerdict v = sim::EvaluateRun(facts);
    {
        Lock l(&simLock_);
        sim_.sent = v.sent;
        sim_.programState = v.programState;
        sim_.performed = v.performed;
        sim_.restartApplied = v.restarted ? (v.d2Confirmed ? op.restart : rs.genrst) : -1;
    }
    Log("sim op=%s evaluated result=%s performed=%s programState=%s lastDeploy=%s", op.id.c_str(), v.result, v.performed, v.programState,
        v.loadedNow ? "recorded" : v.forgetDeploy ? "dropped" : "unchanged");
    // lastDeploy: as soon as the send is verified (even when the restart question was cancelled). With an unknown program
    // state the previous record goes too: a human may have sent another program.
    if (v.forgetDeploy && !physical) {
        Log("sim op=%s program state unknown (hr=0x%08lx%s%s)", op.id.c_str(), (unsigned long)hr, disarm.empty() ? "" : " ", disarm.c_str());
        ForgetDeploy("the program in the PLC is unknown");
    }
    if (v.loadedNow && !physical) {
        Lock l(&snapLock_);
        snap_.deploy.valid = true;
        snap_.deploy.buildId = op.buildId;
        snap_.deploy.operationId = op.id;
        snap_.deploy.restart = sim::RestartName(op.restart);
        snap_.deploy.completedAt = NowIso();
        snap_.deploy.epoch = project_.epoch;
        snap_.buildsSinceDeploy = 0;
        Log("sim op=%s lastDeploy buildId=%s", op.id.c_str(), op.buildId.c_str());
    }
    if (v.error == sim::RunCommunicationLost) {
        FinishIfCommunicationLost();
        return;
    }
    RefreshSimStatus();
    if (v.error == sim::RunOnlineUnavailable) {
        std::string list;
        for (auto& r : reasons) list += (list.empty() ? "" : ", ") + r;
        SimFinish("failed", {E_ONLINE, Tr("The online change cannot be made ({0}). The Bridge cancelled it and the state of the PLC has not changed.", {list}), "", reasons});
        return;
    }
    if (v.error == sim::RunProgramNameMismatch) {
        SimFinish("failed", {E_PROGRAMNAME, Tr("{0} in the PLC differs from the uploaded program (Mosaic dialog \"{1}\"). The Bridge answered No, nothing was uploaded and the state of the PLC has not changed.", {std::string(nameCheck == "actionNameMismatch" ? Tr("The action name") : Tr("The program name")), nameCaption}), "",
                             {nameCheck.empty() ? std::string("programNameMismatch") : nameCheck}});
        return;
    }
    if (v.error == sim::RunNotSent) {
        SimFinish("failed", {E_STALE, Tr("Mosaic did not send the program (the question about sending did not appear)."), ""});
        return;
    }
    if (std::string(v.result) == "cancelled") { SimFinish("cancelled"); return; }
    if (std::string(v.result) != "ok") {
        std::string what = !v.allConfirmed ? Tr("the expected dialog did not appear or was not confirmed{0}", {(disarm.empty() ? "" : " (" + disarm + ")")})
                           : cancelOnline ? Tr("the state after the online change was cancelled does not match the state before the operation")
                           : !v.statusRun ? Tr("SetRun or the state after it does not match (hr={0})", {HrHex(hr)})
                                          : Tr("an unexpected window or another deviation appeared during the upload{0}", {(disarm.empty() ? "" : " (" + disarm + ")")});
        SimFinish("failed", {E_INTERNAL, Tr("The upload could not be verified: {0}.", {what}), "unverified"});
        return;
    }
    if (!op.runAfter) {
        SimPhase("halting");
        sim::PlcSettings p3;
        if (SimError e = CheckTargetFile(op, p3)) { SimFinish("failed", e); return; }
        if (SimError e = CheckTargetLive(op, "before SetRun(FALSE)")) { SimFinish("failed", e); return; }
        StartWatcher({}, false);
        HRESULT h2 = CallSetRun(false, "run=false");
        StopWatcher();
        SimPhase("verifying");
        ReadStatusAfter();
        if (FinishIfCommunicationLost()) return;
        RefreshSimStatus();
        if (!AfterIs(false)) {
            SimFinish("failed", {E_INTERNAL, std::string(physical ? Tr("The PLC is not in HALT after SetRun(FALSE)") : Tr("The simulator is not in HALT after SetRun(FALSE)")) +
                                             " (hr=" + HrHex(h2) + ").", "unverified"});
            return;
        }
    }
    SimFinish("ok");
}

void ExecSimHalt(const OpRec& op) {
    SimBegin(op);
    if (SimError e = ProjectExpected(op)) { SimFinish("failed", e); return; }
    RefreshSimStatus();
    sim::PlcSettings plc;
    if (SimError e = CheckPlcFile(plc)) { SimFinish("failed", e); return; }
    if (SimError e = CheckSimulatorLive("checking")) { SimFinish("failed", e); return; }
    {
        Lock l(&simLock_);
        sim_.programState = "old";
    }
    StartWatcher({}, false);
    SimPhase("transferring");
    HRESULT hr = CallSetRun(false, "halt");
    StopWatcher();
    {
        Lock l(&simLock_);
        sim_.hasHr = true;
        sim_.setRunHr = hr;
    }
    SimPhase("verifying");
    ReadStatusAfter();
    if (FinishIfCommunicationLost()) return;
    RefreshSimStatus();
    if (AfterIs(false)) SimFinish("ok");
    else {
        bool human = false;
        {
            Lock l(&simLock_);
            for (auto& d : sim_.dialogs) if (d.closed) human = true;
        }
        if (human) SimFinish("cancelled");
        else SimFinish("failed", {E_INTERNAL, Tr("The simulator is not in HALT after SetRun(FALSE) (hr={0}).", {HrHex(hr)}), "unverified"});
    }
}

// ---------------------------------------------------------------------------------------------
// simulator.connect
// ---------------------------------------------------------------------------------------------
// Command ids of "Save all" and "Communication on/off", verified against the whole submenu structure (sim_logic.h).
SimError ResolveMenuIds(unsigned& saveAll, unsigned& toggle) {
    HMODULE exe = GetModuleHandleW(nullptr);
    HRSRC res = FindResourceW(exe, L"TMAINFORM", MAKEINTRESOURCEW(10) /* RT_RCDATA */);
    HGLOBAL mem = res ? LoadResource(exe, res) : nullptr;
    const void* data = mem ? LockResource(mem) : nullptr;
    DWORD size = res ? SizeofResource(exe, res) : 0;
    std::vector<sim::DfmItem> dfm;
    if (!data || !sim::ParseDfmMenu((const unsigned char*)data, size, dfm))
        return PermissionDenied("simulatorNotVerified", Tr("The Mosaic menu cannot be read (TMAINFORM)."));
    HWND main = FindMainWindow(uiTid_);
    std::vector<sim::RtItem> top = main ? ReadMenu(GetMenu(main)) : std::vector<sim::RtItem>();
    std::string err;
    if (!sim::ResolveMenuCommand(dfm, top, "PrjMngrMnu", "FileMenu", {"File_SaveAs", "File_SaveAll", "File_CloseProject"}, "File_SaveAll", saveAll, err) ||
        !sim::ResolveMenuCommand(dfm, top, "PrjMngrMnu", "ControlMenu", {"Control_Halt", "Control_Run", "Control_CommunicationOnOff"},
                                 "Control_CommunicationOnOff", toggle, err))
        return PermissionDenied("simulatorNotVerified", Tr("The menu items cannot be determined unambiguously: {0}.", {err}));
    Log("connect: menu ids File_SaveAll=%u Control_CommunicationOnOff=%u dfmItems=%zu", saveAll, toggle, dfm.size());
    return {};
}

// Communication is provably off: status "no communication", nobody owns UDP 61682, no open channel (GetHowRealised -1).
SimError CheckProvablyOff(const char* when) {
    LiveState s = ReadLive();
    int how = -99;
    uiDepth_++;
    HRESULT hh = cpm_.GetHowRealised(&how);
    uiDepth_--;
    Log("connect: state (%s): %s GetHowRealised=%d hr=0x%08lx", when, s.Text().c_str(), how, (unsigned long)hh);
    if (!(s.Off() && s.ownersRead && s.owners.empty() && hh == S_OK && how == -1))
        return PermissionDenied("simulatorNotVerified", Tr("The communication is not provably off ({0}, GetHowRealised={1}); the communication toggle is not used.", {s.Text(), std::to_string(how)}));
    return {};
}

// Verification after switching on (or of an already switched-on channel).
bool ConnectedSimulator(std::string& why) {
    LiveState s = ReadLive();
    int how = -99;
    uiDepth_++;
    HRESULT hh = cpm_.GetHowRealised(&how);
    uiDepth_--;
    sim::PlcSettings p;
    if (!s.On()) why = Tr("the communication is not on ({0})", {s.Text()});
    else if (!s.ownersRead || !OwnedOnlyBy(s.owners, GetCurrentProcessId())) why = Tr("UDP 61682 is not held only by this instance ({0})", {s.Text()});
    else if (hh != S_OK || how != 3) why = Tr("the connection is not the simulator (GetHowRealised={0})", {std::to_string(how)});
    else if (CheckPlcFile(p)) why = Tr("the .PLC does not say simulator");
    else { why.clear(); return true; }
    return false;
}

// Appends an empty line; the file is only ever changed by removing exactly that suffix again.
static bool AppendMarker(const std::wstring& path) {
    HANDLE f = CreateFileW(path.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
    if (f == INVALID_HANDLE_VALUE) return false;
    DWORD w = 0;
    bool ok = WriteFile(f, "\r\n", 2, &w, nullptr) && w == 2;
    CloseHandle(f);
    return ok;
}
static void RemoveMarker(const std::wstring& path, const std::string& original) {
    std::string now;
    if (!ReadFileBytes(path, now, 1024 * 1024) || now != original + "\r\n") return;
    HANDLE f = CreateFileW(path.c_str(), GENERIC_WRITE, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
    if (f == INVALID_HANDLE_VALUE) { Log("connect: cannot remove the appended empty line from %s", U8(path).c_str()); return; }
    LARGE_INTEGER end; end.QuadPart = (LONGLONG)original.size();
    bool ok = SetFilePointerEx(f, end, nullptr, FILE_BEGIN) && SetEndOfFile(f);
    CloseHandle(f);
    Log("connect: appended empty line removed again ok=%d", (int)ok);
}

void ExecSimConnect(const OpRec& op) {
    SimBegin(op);
    {
        Lock l(&simLock_);
        sim_.toggled = 0;
    }
    if (SimError e = ProjectExpected(op)) { SimFinish("failed", e); return; }
    RefreshSimStatus();
    // 1. .PLC on disk must say simulator - otherwise nothing is sent to Mosaic at all
    sim::PlcSettings before;
    std::string beforeBytes;
    if (SimError e = CheckPlcFile(before, &beforeBytes)) { Log("connect: refused before anything was sent to Mosaic"); SimFinish("failed", e); return; }
    LiveState live = ReadLive();
    if (live.mode == 0 || live.mode == 1) {
        std::string why;
        if (ConnectedSimulator(why)) {
            Log("connect: communication already on with this instance's simulator, toggle not sent");
            ReadStatusAfter();
            RefreshSimStatus();
            SimFinish("ok");
        } else SimFinish("failed", PermissionDenied("simulatorNotVerified", Tr("The communication is on, but the simulator cannot be verified: {0}.", {why})));
        return;
    }
    if (SimError e = CheckProvablyOff("before")) { Log("connect: refused before anything was sent to Mosaic"); SimFinish("failed", e); return; }
    // 2. everything needed must be available before anything is sent
    unsigned saveAll = 0, toggle = 0;
    if (SimError e = ResolveMenuIds(saveAll, toggle)) { SimFinish("failed", e); return; }
    std::wstring path = PlcPathOf(project_);
    HANDLE probe = CreateFileW(path.c_str(), GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr);
    if (probe == INVALID_HANDLE_VALUE) {
        DWORD err = GetLastError();
        Log("connect: .PLC not writable err=%lu, nothing sent to Mosaic", err);
        SimFinish("failed", PermissionDenied("simulatorNotVerified", Tr("The file {0} cannot be written (error {1}), the settings in the memory of Mosaic therefore cannot be verified.", {U8(path), std::to_string(err)})));
        return;
    }
    CloseHandle(probe);
    // 3. make Mosaic write the .PLC from its memory and prove that it did
    SimPhase("settings");
    if (!AppendMarker(path)) { SimFinish("failed", PermissionDenied("simulatorNotVerified", Tr("{0} cannot be written.", {U8(path)}))); return; }
    std::string marked;
    if (!ReadFileBytes(path, marked, 1024 * 1024) || marked != beforeBytes + "\r\n") {
        RemoveMarker(path, beforeBytes);
        SimFinish("failed", PermissionDenied("simulatorNotVerified", Tr("The file {0} changed during the verification.", {U8(path)})));
        return;
    }
    HWND main = FindMainWindow(uiTid_);
    StartWatcher({}, false);
    Log("sim op=%s connect: File_SaveAll sent (id=%u)", op.id.c_str(), saveAll);
    uiDepth_++;
    SendMessageW(main, WM_COMMAND, MAKEWPARAM(saveAll, 0), 0);
    uiDepth_--;
    StopWatcher();
    bool dialogs;
    {
        Lock l(&simLock_);
        dialogs = !sim_.dialogs.empty();
    }
    if (dialogs || !IsWindowEnabled(main)) {
        RemoveMarker(path, beforeBytes);
        SimFinish("failed", {E_INTERACTION, Tr("Mosaic showed a dialog while saving; the communication was not turned on."), ""});
        return;
    }
    sim::PlcSettings memory;
    std::string memoryBytes;
    if (!ReadPlcSettings(path, memory, &memoryBytes) || memoryBytes == marked) {
        RemoveMarker(path, beforeBytes);
        Log("connect: Mosaic did not rewrite the .PLC, memory cannot be verified, toggle not sent");
        SimFinish("failed", PermissionDenied("simulatorNotVerified",
                  Tr("Mosaic did not write the .PLC file, the settings in its memory therefore cannot be verified; the communication was not turned on.")));
        return;
    }
    Log("connect: Mosaic rewrote the .PLC from memory (connection=%s mosaicplc=%s sameSelection=%d)",
        memory.connection.one() ? memory.connection.value.c_str() : "?", memory.mosaicplc.one() ? memory.mosaicplc.value.c_str() : "?",
        (int)sim::SameSelectionExceptOpenChannel(before, memory));
    if (!sim::IsSimulator(memory)) {
        Log("connect: settings in memory are not a simulator, toggle not sent");
        SimFinish("failed", PermissionDenied("simulatorNotVerified",
                  Tr("The settings in the memory of Mosaic are not the simulator (Mosaic overwrote the .PLC with them); the communication was not turned on.")));
        return;
    }
    if (!sim::SameSelectionExceptOpenChannel(before, memory)) {
        Log("connect: [plcselection] in memory differed from disk, toggle not sent");
        SimFinish("failed", PermissionDenied("simulatorNotVerified",
                  Tr("The connection settings in the memory of Mosaic differed from the .PLC on disk (Mosaic overwrote the file); the communication was not turned on. Check the .PLC and try again.")));
        return;
    }
    // 4. state unchanged, then the toggle exactly once
    if (SimError e = ProjectExpected(op)) { SimFinish("failed", e); return; }
    if (SimError e = CheckProvablyOff("before toggle")) { SimFinish("failed", e); return; }
    sim::PlcSettings last;
    std::string lastBytes;
    if (CheckPlcFile(last, &lastBytes) || lastBytes != memoryBytes) {
        SimFinish("failed", PermissionDenied("simulatorNotVerified", Tr("The .PLC file changed during the verification; the communication was not turned on.")));
        return;
    }
    ForgetDeploy("communication is being switched on (empty simulator)");
    SimPhase("toggling");
    StartWatcher({}, false);
    {
        Lock l(&simLock_);
        sim_.toggled = 1;
    }
    Log("sim op=%s connect: Control_CommunicationOnOff sent once (id=%u)", op.id.c_str(), toggle);
    uiDepth_++;
    SendMessageW(main, WM_COMMAND, MAKEWPARAM(toggle, 0), 0);
    uiDepth_--;
    SimPhase("verifying");
    connectPending_ = true;
    connectOpId_ = op.id;
    connectWaitedMs_ = 0;
    connectLastTick_ = GetTickCount64();
    SetTimer(hwnd_, kTimerSimConnect, 200, nullptr);
}

// The channel opens asynchronously after the menu command. Time with a dialog open does not count; the dialog is only
// reported (interaction), never answered.
void ConnectTick() {
    if (!connectPending_) { KillTimer(hwnd_, kTimerSimConnect); return; }
    ULONGLONG now = GetTickCount64();
    HWND main = FindMainWindow(uiTid_);
    bool modal = !main || !IsWindowEnabled(main);
    if (!modal && uiDepth_ == 0) connectWaitedMs_ += now - connectLastTick_;
    connectLastTick_ = now;
    if (state_ != BState::Active) { connectPending_ = false; KillTimer(hwnd_, kTimerSimConnect); SimFinish("failed", {E_CLOSING, Tr("Mosaic is closing."), ""}); return; }
    if (modal || uiDepth_ != 0) return;
    std::string why;
    bool ok = ConnectedSimulator(why);
    if (!ok && connectWaitedMs_ < 15000) return;
    connectPending_ = false;
    KillTimer(hwnd_, kTimerSimConnect);
    StopWatcher();
    ReadStatusAfter();
    RefreshSimStatus();
    if (ok) {
        Log("connect: verified (communication on, simulator of this instance)");
        SimFinish("ok");
    } else {
        SimFinish("failed", PermissionDenied("simulatorNotVerified", Tr("The simulator cannot be verified after the communication was turned on: {0}.", {why})));
    }
}
