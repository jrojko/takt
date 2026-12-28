// sim_logic.h - pure decision logic of the simulator operations, without Mosaic and without COM.
// Everything here is unit tested by tests\sim_logic_tests.cpp (build.cmd runs it).
//
//   - <project>.PLC: [plcselection] connection/mosaicplc and [plcwusb] askrst/genrst/onlinechngs (12.3.2, 12.3.4);
//     any missing, repeated or unexpected value is "not a simulator" (fail closed);
//   - closed dialog list D1-D5 (12.3.4), defined by window class and string resource ids of Mosaic.exe (D1, D2, D5
//     "program names verification", X-6) and IECMan.dll (D3 "online changes", D4 HALT warning), in Czech or English,
//     and the expected sequence (12.3.5; D5 is optional and inserted when it appears after D1);
//   - the Bridge's own check of the facts of the build a deploy refers to (12.3.3);
//   - the evaluation of one SetRun(TRUE) from recorded facts (12.3.3, 12.3.5);
//   - main menu command ids: TMainMenu items of the TMAINFORM DFM resource matched against the runtime menu. The item
//     next to "Communication" is "Run", so the whole submenu structure is verified before any command is posted.
#pragma once
#include "i18n.h"
#include <string>
#include <vector>
#include <algorithm>
#include <cstring>
#include <cctype>
#include <cstdlib>

namespace sim {

// ---------------------------------------------------------------------------------------------
// <project>.PLC
// ---------------------------------------------------------------------------------------------
struct Setting {
    int count = 0;          // occurrences of the key inside its section
    std::string value;      // value of the first occurrence, trimmed
    bool one() const { return count == 1; }
};

struct PlcSettings {
    bool selectionOk = false;   // exactly one [plcselection] ... [/plcselection]
    bool wusbOk = false;        // exactly one [plcwusb] ... [/plcwusb]
    bool filesystemOk = false;  // exactly one [filesystem] ... [/filesystem]
    Setting connection, mosaicplc, askrst, genrst, onlinechngs;
    // plc.deploy (Bridge 0.7.0): the Ethernet channel of [plcselection] and the automatic transfer of SendRoot
    Setting networksel, ipaddr, iptcp, isdyn, altport, udpport, autofiletransfer;
    std::vector<std::string> selection;   // trimmed lines of [plcselection] (memory-versus-disk comparison)
};

inline std::string TrimAscii(const std::string& s) {
    size_t a = s.find_first_not_of(" \t\r\n"), b = s.find_last_not_of(" \t\r\n");
    return a == std::string::npos ? std::string() : s.substr(a, b - a + 1);
}
inline std::string LowerAscii(std::string s) {
    for (char& c : s) if (c >= 'A' && c <= 'Z') c = (char)(c - 'A' + 'a');
    return s;
}

inline PlcSettings ParsePlc(const std::string& bytes) {
    PlcSettings r;
    if (bytes.find('\0') != std::string::npos) return r;      // not the expected ANSI text
    int selStarts = 0, selEnds = 0, wusbStarts = 0, wusbEnds = 0, fsStarts = 0, fsEnds = 0;
    int section = 0;   // 0 = other, 1 = plcselection, 2 = plcwusb, 3 = filesystem
    size_t pos = 0;
    while (pos <= bytes.size()) {
        size_t nl = bytes.find('\n', pos);
        std::string line = TrimAscii(bytes.substr(pos, nl == std::string::npos ? std::string::npos : nl - pos));
        pos = nl == std::string::npos ? bytes.size() + 1 : nl + 1;
        if (line.empty()) continue;
        if (line[0] == '[') {
            std::string tag = LowerAscii(line);
            if (tag == "[plcselection]") { selStarts++; section = 1; }
            else if (tag == "[/plcselection]") { selEnds += section == 1 ? 1 : 100; section = 0; }
            else if (tag == "[plcwusb]") { wusbStarts++; section = 2; }
            else if (tag == "[/plcwusb]") { wusbEnds += section == 2 ? 1 : 100; section = 0; }
            else if (tag == "[filesystem]") { fsStarts++; section = 3; }
            else if (tag == "[/filesystem]") { fsEnds += section == 3 ? 1 : 100; section = 0; }
            else section = 0;
            continue;
        }
        if (!section) continue;
        if (section == 1) r.selection.push_back(line);
        size_t eq = line.find('=');
        if (eq == std::string::npos) continue;
        std::string key = LowerAscii(TrimAscii(line.substr(0, eq))), val = TrimAscii(line.substr(eq + 1));
        Setting* s = nullptr;
        if (section == 1 && key == "connection") s = &r.connection;
        else if (section == 1 && key == "mosaicplc") s = &r.mosaicplc;
        else if (section == 2 && key == "askrst") s = &r.askrst;
        else if (section == 2 && key == "genrst") s = &r.genrst;
        else if (section == 2 && key == "onlinechngs") s = &r.onlinechngs;
        else if (section == 1 && key == "networksel") s = &r.networksel;
        else if (section == 1 && key == "ipaddr") s = &r.ipaddr;
        else if (section == 1 && key == "iptcp") s = &r.iptcp;
        else if (section == 1 && key == "isdyn") s = &r.isdyn;
        else if (section == 1 && key == "altport") s = &r.altport;
        else if (section == 1 && key == "udpport") s = &r.udpport;
        else if (section == 3 && key == "autofiletransfer") s = &r.autofiletransfer;
        if (s && s->count++ == 0) s->value = val;
    }
    r.selectionOk = selStarts == 1 && selEnds == 1;
    r.wusbOk = wusbStarts == 1 && wusbEnds == 1;
    r.filesystemOk = fsStarts == 1 && fsEnds == 1;
    return r;
}

// 12.3.2 point 1: the only accepted configuration of a simulator.
inline bool IsSimulator(const PlcSettings& s) {
    return s.selectionOk && s.connection.one() && s.connection.value == "3" && s.mosaicplc.one() && s.mosaicplc.value == "1";
}

// ---------------------------------------------------------------------------------------------
// plc.deploy (Bridge 0.7.0): a physical PLC on the local Ethernet channel
// ---------------------------------------------------------------------------------------------
// The target a physical deploy may address: connection=2 (Ethernet) without the simulator, the local channel
// (networksel=1, the one GetEthernetPlcParams(FALSE) returns), UDP (iptcp=0), a fixed IPv4 address (isdyn=0) and the
// port: udpport when altport=1, else the EPSNET default 61682. Anything missing, repeated or different = no target.
struct EthernetTarget {
    bool ok = false;
    std::string ip;       // dotted IPv4 without the quotes of the .PLC
    int port = 0;
    std::string why;      // reason when !ok (Czech, for the error message)
};

// Strict dotted IPv4 "a.b.c.d" (no leading zeros, no spaces); out = the same text.
inline bool ParseIpv4(const std::string& s, std::string& out) {
    int parts = 0;
    size_t i = 0;
    while (parts < 4) {
        size_t start = i;
        int v = 0;
        while (i < s.size() && s[i] >= '0' && s[i] <= '9' && i - start < 3) v = v * 10 + (s[i++] - '0');
        if (i == start || (i - start > 1 && s[start] == '0') || v > 255) return false;
        parts++;
        if (parts < 4) { if (i >= s.size() || s[i] != '.') return false; i++; }
    }
    if (i != s.size()) return false;
    out = s;
    return true;
}

inline std::string Unquote(const std::string& v) {
    return v.size() >= 2 && v.front() == '"' && v.back() == '"' ? v.substr(1, v.size() - 2) : v;
}

inline EthernetTarget ReadEthernetTarget(const PlcSettings& s) {
    EthernetTarget t;
    auto is = [](const Setting& x, const char* v) { return x.one() && x.value == v; };
    if (!s.selectionOk) { t.why = Tr("the .PLC has no unambiguous section [plcselection]"); return t; }
    if (!is(s.connection, "2") || !is(s.mosaicplc, "0")) {
        t.why = Tr("the connection in the .PLC is not Ethernet (connection={0}, mosaicplc={1}; required connection=2, mosaicplc=0)", {(s.connection.one() ? s.connection.value : std::string("?")), (s.mosaicplc.one() ? s.mosaicplc.value : std::string("?"))});
        return t;
    }
    if (!is(s.networksel, "1")) { t.why = Tr("the local Ethernet channel is not selected in the .PLC (networksel=1)"); return t; }
    if (!is(s.iptcp, "0")) { t.why = Tr("the .PLC does not communicate over UDP (iptcp=0)"); return t; }
    if (!is(s.isdyn, "0")) { t.why = Tr("the .PLC has a dynamic address (isdyn=0 is required)"); return t; }
    std::string ip;
    if (!s.ipaddr.one() || !ParseIpv4(Unquote(s.ipaddr.value), ip)) { t.why = Tr("the .PLC has no valid IPv4 address (ipaddr)"); return t; }
    int port = 61682;
    if (is(s.altport, "1")) {
        char* end = nullptr;
        long p = s.udpport.one() ? strtol(s.udpport.value.c_str(), &end, 10) : 0;
        if (!s.udpport.one() || !end || *end || p < 1 || p > 65535) { t.why = Tr("the .PLC has no valid udpport"); return t; }
        port = (int)p;
    } else if (!is(s.altport, "0")) { t.why = Tr("the .PLC has no altport"); return t; }
    t.ok = true;
    t.ip = ip;
    t.port = port;
    return t;
}

// Automatic transfer of the files of SendRoot together with the program: 1 on, 0 off, -1 missing or anything else.
inline int ReadAutoFileTransfer(const PlcSettings& s) {
    if (!s.filesystemOk || !s.autofiletransfer.one() || (s.autofiletransfer.value != "0" && s.autofiletransfer.value != "1")) return -1;
    return s.autofiletransfer.value[0] - '0';
}

// [plcselection] equality ignoring "openchannel" (Mosaic stores there whether the channel is open right now).
inline bool SameSelectionExceptOpenChannel(const PlcSettings& a, const PlcSettings& b) {
    auto strip = [](const std::vector<std::string>& v) {
        std::vector<std::string> o;
        for (auto& l : v) {
            size_t eq = l.find('=');
            if (eq != std::string::npos && LowerAscii(TrimAscii(l.substr(0, eq))) == "openchannel") continue;
            o.push_back(l);
        }
        return o;
    };
    return strip(a.selection) == strip(b.selection);
}

// Restart types; the values equal genrst (X-4 7b: 0 cold, 1 warm, 2 without restart).
enum Restart { RestartNone_ = -1, Cold = 0, Warm = 1, NoRestart = 2 };
inline Restart RestartFromName(const std::string& s) {
    if (s == "cold") return Cold;
    if (s == "warm") return Warm;
    if (s == "none") return NoRestart;
    return RestartNone_;
}
inline const char* RestartName(int r) { return r == Cold ? "cold" : r == Warm ? "warm" : r == NoRestart ? "none" : nullptr; }

struct RestartSettings { bool valid = false; bool ask = true; int genrst = -1; };
inline RestartSettings ReadRestartSettings(const PlcSettings& s) {
    RestartSettings r;
    if (!s.wusbOk || !s.askrst.one() || !s.genrst.one()) return r;
    if (s.askrst.value != "0" && s.askrst.value != "1") return r;
    if (s.genrst.value != "0" && s.genrst.value != "1" && s.genrst.value != "2") return r;
    r.valid = true;
    r.ask = s.askrst.value == "1";
    r.genrst = s.genrst.value[0] - '0';
    return r;
}

// Project setting "Enable 'Online changes'" (Z-70): 0 or 1, -1 = missing or anything else (the sequence is unknown).
inline int ReadOnlineChanges(const PlcSettings& s) {
    if (!s.wusbOk || !s.onlinechngs.one() || (s.onlinechngs.value != "0" && s.onlinechngs.value != "1")) return -1;
    return s.onlinechngs.value[0] - '0';
}

// plc.deploy (Bridge 0.7.1) sends only the whole program: online changes must be off in the project.
inline bool PhysicalDeployAllowed(int onlineSetting) { return onlineSetting == 0; }

// ---------------------------------------------------------------------------------------------
// Closed dialog list (12.3.4)
// ---------------------------------------------------------------------------------------------
enum DialogId { DlgUnknown = 0, DlgD1 = 1, DlgD2 = 2, DlgD3 = 3, DlgD4 = 4, DlgD5 = 5 };
inline const char* DialogName(int d) {
    return d == DlgD1 ? "D1" : d == DlgD2 ? "D2" : d == DlgD3 ? "D3" : d == DlgD4 ? "D4" : d == DlgD5 ? "D5" : nullptr;
}
static const wchar_t* const kOnlineDialogClass = L"TFormOnlineStatus1";     // D3
static const wchar_t* const kNameCheckDialogClass = L"TMxPlcCheckProgNames"; // D5

// Texts of the listed dialogs are not part of the Bridge: they are the string resources (RT_STRING) of the running
// Mosaic.exe, identified by their ids, in each supported language (decision of 26. 11.: Czech and English).
// D5 "Program names verification" (X-6): its question is a TStaticText, the two names are TLabels (not windows).
enum TextId {
    TxD1Caption, TxYes, TxNo, TxCancel, TxD2Caption, TxCold, TxWarm, TxWithout, TxDontShow,
    TxD5Caption, TxD5Program, TxD5Action, TxCount
};
static const unsigned kTextResourceIds[TxCount] = {16800, 1208, 1209, 1204, 14600, 14601, 14602, 14603, 14604,
                                                   16600, 16601, 16602};

struct Language { const char* name; unsigned short langId; };   // LANGID with the neutral sublanguage, as in Mosaic.exe
static const Language kSupportedLanguages[] = {{"cs", 0x0005}, {"en", 0x0009}};

struct DialogTexts {
    std::string lang;
    std::wstring t[TxCount];
};

// Texts of D3 and D4 and of the reasons why an online change is not possible: string resources of IECMan.dll (Z-71).
// OxForce is only ever used to recognise the dialog: that button is never clicked (Z-69).
enum OnlineTextId {
    OxCaption, OxNotOnline, OxSend, OxCancel, OxDetails, OxForce, OxWarnCaption, OxWarnText, OxMessagesTab,
    OxNoLastMap, OxPlcMapMismatch, OxNotInRun, OxCount
};
static const unsigned kOnlineTextResourceIds[OxCount] = {6250, 6260, 6249, 2006, 6248, 6309, 2038, 6285, 6259, 6228, 6239, 6272};

struct OnlineTexts {
    std::string lang;
    std::wstring t[OxCount];
};

// One RT_STRING block (resource name id / 16 + 1) holds 16 strings, each a UTF-16 length followed by the characters.
// false = damaged block, or the string is missing or empty.
inline bool StringFromBlock(const unsigned char* data, size_t size, unsigned id, std::wstring& out) {
    size_t p = 0;
    for (unsigned i = 0; data && i <= id % 16; i++) {
        if (size - p < 2) return false;
        size_t chars = (size_t)data[p] | ((size_t)data[p + 1] << 8);
        p += 2;
        if (chars > (size - p) / 2) return false;
        if (i == id % 16) {
            out.clear();
            for (size_t k = 0; k < chars; k++) out.push_back((wchar_t)(data[p + 2 * k] | (data[p + 2 * k + 1] << 8)));
            return !out.empty() && out.find(L'\0') == std::wstring::npos;
        }
        p += 2 * chars;
    }
    return false;
}

// read(resourceId, langId, out) returns false when the string cannot be read. A language is used only when every text of
// the list can be read in it; there is no fallback to another language and no built-in copy of the texts.
template <class Texts, int N, class Read>
inline std::vector<Texts> LoadTexts(const unsigned (&ids)[N], const Language* languages, size_t count, Read read) {
    std::vector<Texts> out;
    for (size_t l = 0; l < count; l++) {
        Texts x;
        x.lang = languages[l].name;
        bool complete = true;
        for (int i = 0; i < N; i++)
            if (!read(ids[i], languages[l].langId, x.t[i]) || x.t[i].empty()) { complete = false; break; }
        if (complete) out.push_back(x);
    }
    return out;
}
template <class Read>
inline std::vector<DialogTexts> LoadDialogTexts(const Language* languages, size_t count, Read read) {
    return LoadTexts<DialogTexts>(kTextResourceIds, languages, count, read);
}
template <class Read>
inline std::vector<OnlineTexts> LoadOnlineTexts(const Language* languages, size_t count, Read read) {
    return LoadTexts<OnlineTexts>(kOnlineTextResourceIds, languages, count, read);
}

// Compile window "Překlad" (TCompilerForm): string resources of Mosaic.exe. After a compile it shows "Přeloženo:" with the
// result and "Kód: <n> bytů" with the size of the program code; during the compile the same field is only a running total
// (the final value comes last, only together with the result).
// After a compile started from the menu (Přeložit, Přeložit vše) the window stays open with the result and waits until its
// only button, "Storno" during the compile, says "OK" and is pressed; COM Compile closes it itself (X-1, X-3).
enum CompilerTextId { CxCode, CxDone, CxNoErrorsWarnings, CxNoErrors, CxWithErrors, CxOk, CxCount };
static const unsigned kCompilerTextResourceIds[CxCount] = {6306, 6310, 6312, 6313, 6311, 1202};

struct CompilerTexts {
    std::string lang;
    std::wstring t[CxCount];
};
template <class Read>
inline std::vector<CompilerTexts> LoadCompilerTexts(const Language* languages, size_t count, Read read) {
    return LoadTexts<CompilerTexts>(kCompilerTextResourceIds, languages, count, read);
}

struct LabelText {
    std::wstring text;
    int left = 0, top = 0, bottom = 0;
};

// Code size of a successful compile from the children of the compile window, -1 when the window does not show it: in one
// language the result is "Bez chyb." or "Bez chyb, s varováními.", and the value is the nearest number right of "Kód:" whose
// row overlaps that label (the value is the label right next to it, which must be a number). A failed compile
// ("S chybami.") or a running one (no result yet) gives -1.
inline long CompilerCodeBytes(const std::vector<LabelText>& labels, const std::vector<CompilerTexts>& texts) {
    for (auto& x : texts) {
        bool ok = false;
        const LabelText* code = nullptr;
        for (auto& l : labels) {
            if (l.text == x.t[CxNoErrors] || l.text == x.t[CxNoErrorsWarnings]) ok = true;
            if (l.text == x.t[CxCode]) code = &l;
        }
        if (!ok || !code) continue;
        const LabelText* value = nullptr;
        for (auto& l : labels)
            if (l.left > code->left && l.top < code->bottom && l.bottom > code->top && (!value || l.left < value->left)) value = &l;
        if (value && !value->text.empty() && value->text.size() <= 9 &&
            value->text.find_first_not_of(L"0123456789") == std::wstring::npos)
            return std::stol(value->text);
    }
    return -1;
}

// True when the compile window shows a final result (also "S chybami.") next to "Přeloženo:" and the button caption is
// "OK" of the same language: the compile is over and the window waits for a person.
inline bool CompilerWaitsForOk(const std::vector<LabelText>& labels, const std::wstring& button, const std::vector<CompilerTexts>& texts) {
    std::wstring caption;
    for (wchar_t c : button) if (c != L'&') caption += c;
    for (auto& x : texts) {
        if (x.t[CxOk].empty() || caption != x.t[CxOk]) continue;
        bool done = false, result = false;
        for (auto& l : labels) {
            if (l.text == x.t[CxDone]) done = true;
            if (l.text == x.t[CxNoErrors] || l.text == x.t[CxNoErrorsWarnings] || l.text == x.t[CxWithErrors]) result = true;
        }
        if (done && result) return true;
    }
    return false;
}

struct ChildText {
    std::wstring text;
    int left = 0, top = 0;
    bool enabled = true;
    int ctrlId = 0;                     // used only for the buttons of a Windows message box (D4)
};
struct DialogDesc {
    std::wstring cls, caption;
    std::vector<ChildText> buttons;     // visible children of class TButton
    std::vector<ChildText> checks;      // check boxes and radio buttons of any class
    std::vector<std::wstring> panels;   // non-empty texts of visible TPanel children (the status panel of D3)
    std::vector<ChildText> winButtons;  // visible push buttons of the Windows class "Button"
    std::vector<std::wstring> statics;  // non-empty texts of visible "Static" children
    std::vector<std::wstring> staticTexts;   // non-empty texts of visible VCL "TStaticText" children (the question of D5)
};

// Visual order: rows from the top, in a row from the left (the order in which the specification lists the buttons).
inline std::vector<std::wstring> VisualOrder(std::vector<ChildText> v) {
    std::sort(v.begin(), v.end(), [](const ChildText& a, const ChildText& b) {
        if (std::abs(a.top - b.top) > 8) return a.top < b.top;
        return a.left < b.left;
    });
    std::vector<std::wstring> o;
    for (auto& c : v) o.push_back(c.text);
    return o;
}

// A recognised dialog: its id and the language (index into the loaded texts) in which ALL of its texts match.
struct DialogMatch {
    DialogId id = DlgUnknown;
    int lang = -1;
};

inline DialogMatch ClassifyDialog(const DialogDesc& d, const std::vector<DialogTexts>& texts,
                                  const std::vector<OnlineTexts>& online = {}) {
    std::vector<std::wstring> b = VisualOrder(d.buttons);
    for (size_t l = 0; l < texts.size(); l++) {
        const std::wstring* t = texts[l].t;
        if (d.cls == L"TMxAskPlcAndStayAliveConnect" && d.caption == t[TxD1Caption] &&
            b == std::vector<std::wstring>{t[TxYes], t[TxNo], t[TxCancel]} && d.checks.empty())
            return {DlgD1, (int)l};
        if (d.cls == L"TMxPlcRestartTypeDlg" && d.caption == t[TxD2Caption] &&
            b == std::vector<std::wstring>{t[TxCold], t[TxWarm], t[TxWithout], t[TxCancel]} &&
            d.checks.size() == 1 && d.checks[0].text == t[TxDontShow])
            return {DlgD2, (int)l};
        // D5: the program (or action) name in the PLC differs from the one being sent (X-6). Seen after D1, before D3.
        if (d.cls == kNameCheckDialogClass && d.caption == t[TxD5Caption] &&
            b == std::vector<std::wstring>{t[TxYes], t[TxNo]} && d.checks.size() == 1 && d.checks[0].text == t[TxDontShow] &&
            d.staticTexts.size() == 1 && (d.staticTexts[0] == t[TxD5Program] || d.staticTexts[0] == t[TxD5Action]) &&
            d.panels.empty() && d.winButtons.empty() && d.statics.empty())
            return {DlgD5, (int)l};
    }
    for (size_t l = 0; l < online.size(); l++) {
        const std::wstring* t = online[l].t;
        // D3 only in the one state that was observed: the change will NOT be done online, Send enabled, not expanded.
        // Whether "Force online change" is there depends on the first reason found, not on the state of the PLC.
        if (d.cls == kOnlineDialogClass && d.caption == t[OxCaption] && d.checks.empty() && d.winButtons.empty() &&
            (b == std::vector<std::wstring>{t[OxForce], t[OxSend], t[OxCancel], t[OxDetails]} ||
             b == std::vector<std::wstring>{t[OxSend], t[OxCancel], t[OxDetails]}) &&
            std::count(d.panels.begin(), d.panels.end(), t[OxNotOnline]) == 1) {
            bool sendEnabled = false;
            for (auto& x : d.buttons) if (x.text == t[OxSend]) sendEnabled = x.enabled;
            if (sendEnabled) return {DlgD3, (int)l};
        }
        // D4: a Windows message box. Windows supplies its buttons in its own language, so they are identified by the
        // control ids IDYES (6) and IDNO (7), never by text.
        if (d.cls == L"#32770" && d.caption == t[OxWarnCaption] && d.buttons.empty() && d.checks.empty() &&
            d.statics == std::vector<std::wstring>{t[OxWarnText]} && d.winButtons.size() == 2 &&
            ((d.winButtons[0].ctrlId == 6 && d.winButtons[1].ctrlId == 7) ||
             (d.winButtons[0].ctrlId == 7 && d.winButtons[1].ctrlId == 6)))
            return {DlgD4, (int)l};
    }
    return {};
}

// Z-69: "Force online change" in any loaded language. The Bridge refuses to click such a button, whatever led to it.
inline bool IsForceButton(const std::wstring& text, const std::vector<OnlineTexts>& online) {
    for (auto& x : online) if (text == x.t[OxForce]) return true;
    return false;
}

// The only two buttons of D3 the Bridge may click: Send, or Cancel when the caller asked to fail without a send.
inline const wchar_t* OnlineButtonFor(const OnlineTexts& x, bool cancelOnline) {
    return x.t[cancelOnline ? OxCancel : OxSend].c_str();
}
static const int kD4YesControlId = 6;      // IDYES

// D3 is filled step by step (seen with an empty caption and without the force button at its first appearance) and Send
// is disabled while Mosaic computes. It is decided only once it stays unchanged: recognised after 400 ms, unrecognised
// only after 2 s, so that a half-built dialog is not given up too early. Nothing is clicked while undecided; an empty
// caption or a disabled Send waits without any limit.
enum SettleDecision { SettleWait, SettleRecognized, SettleUnrecognized };
static const unsigned long long kD3StableMs = 400, kD3UnrecognizedMs = 2000;
inline SettleDecision SettleOnlineDialog(const DialogDesc& d, const DialogMatch& match, unsigned long long stableMs,
                                         const std::vector<OnlineTexts>& online) {
    if (d.caption.empty()) return SettleWait;
    for (auto& x : online)
        for (auto& b : d.buttons) if (b.text == x.t[OxSend] && !b.enabled) return SettleWait;
    if (match.id == DlgD3) return stableMs >= kD3StableMs ? SettleRecognized : SettleWait;
    return stableMs >= kD3UnrecognizedMs ? SettleUnrecognized : SettleWait;
}

// Everything of D3 that must stay unchanged while it settles and until the click.
inline std::wstring DialogSignature(const DialogDesc& d) {
    std::wstring s = d.cls + L'\n' + d.caption;
    auto add = [&](const std::vector<ChildText>& v) {
        s += L"\n|";
        for (auto& c : v) s += L'\n' + c.text + (c.enabled ? L"+" : L"-") + std::to_wstring(c.left) + L"," + std::to_wstring(c.top);
    };
    add(d.buttons);
    add(d.checks);
    add(d.winButtons);
    s += L"\n|";
    for (auto& p : d.panels) s += L'\n' + p;
    return s;
}

// Why the online change is not possible (Z-71): exact lines of the message list of D3, for information only (the
// decision to click does not depend on it). No known line gives "other".
inline std::vector<std::string> OnlineReasons(const std::vector<std::wstring>& lines, const OnlineTexts& x) {
    std::vector<std::string> r;
    for (auto& l : lines) {
        const char* n = l == x.t[OxNoLastMap] ? "noLastMap" : l == x.t[OxPlcMapMismatch] ? "plcMapMismatch" :
                        l == x.t[OxNotInRun] ? "notInRun" : nullptr;
        if (n && std::find(r.begin(), r.end(), n) == r.end()) r.push_back(n);
    }
    if (r.empty()) r.push_back("other");
    return r;
}

// The text of the only button the Bridge may click in dialog d of language x. D5: "Yes" only when the caller allowed the
// program with another name to be replaced (ifProgramNameDiffers=replace), otherwise "No" (nothing is sent).
inline const wchar_t* ButtonFor(const DialogTexts& x, DialogId d, int restart, bool replaceProgram = false) {
    if (d == DlgD1) return x.t[TxYes].c_str();
    if (d == DlgD2)
        return restart == Cold ? x.t[TxCold].c_str() : restart == Warm ? x.t[TxWarm].c_str() :
               restart == NoRestart ? x.t[TxWithout].c_str() : nullptr;
    if (d == DlgD5) return x.t[replaceProgram ? TxYes : TxNo].c_str();
    return nullptr;
}

// Why D5 appeared, from its question (X-6): the program name, or the action name, in the PLC differs. nullptr = not D5.
inline const char* NameCheckReason(const DialogDesc& d, const DialogTexts& x) {
    if (d.staticTexts.size() != 1) return nullptr;
    if (d.staticTexts[0] == x.t[TxD5Program]) return "programNameMismatch";
    if (d.staticTexts[0] == x.t[TxD5Action]) return "actionNameMismatch";
    return nullptr;
}

// D5 is optional: Mosaic shows it only when the names differ (project setting checkprgname=1). It belongs right after the
// Bridge's own D1 of a send and before everything else; it is accepted there once, by inserting it into the expected
// sequence. With "No" (the default) nothing is sent and the sequence ends with D5. false = D5 is not accepted here
// (out of order: the policy is disarmed as for any other dialog).
inline bool AcceptNameCheck(std::vector<DialogId>& expected, size_t next, bool replaceProgram) {
    if (next != 1 || expected.empty() || expected[0] != DlgD1) return false;
    if (std::find(expected.begin(), expected.end(), DlgD5) != expected.end()) return false;
    if (!replaceProgram) expected.resize(1);
    expected.insert(expected.begin() + 1, DlgD5);
    return true;
}

// Windows that appear during SetRun and are not dialogs (12.3.4 "transient windows", 3.9). TNewUpdatesNotifyForm is the
// non-modal updater notification that Mosaic shows at any time.
inline bool IsTransientClass(const std::wstring& c) {
    return c == L"TMxModalCatcherForm" || c == L"TMxWaitForChannelDlg" || c == L"THintWindow" || c == L"TApplication" ||
           c == L"TNewUpdatesNotifyForm";
}

// Expected sequence (12.3.5). sends = a deploy of a build that is not loaded yet (D1 first); otherwise the operation is a
// plain run: while RUN nothing, from HALT only the restart question (unless askrst=0). onlineDialog = the project has
// online changes enabled, so a send also shows D3; cancelOnline = the Bridge answers D3 with Cancel and the sequence
// ends there. Sending the whole program from RUN is announced by the HALT warning D4.
inline std::vector<DialogId> ExpectedSequence(bool sends, bool wasRunning, bool askRestart, bool onlineDialog = false,
                                              bool cancelOnline = false) {
    std::vector<DialogId> v;
    if (sends) {
        v.push_back(DlgD1);
        if (onlineDialog) {
            v.push_back(DlgD3);
            if (cancelOnline) return v;
            if (wasRunning) v.push_back(DlgD4);
        }
        if (askRestart) v.push_back(DlgD2);
    } else if (!wasRunning && askRestart) {
        v.push_back(DlgD2);
    }
    return v;
}

// 12.3.6: the phase after the Bridge's click on dialog id closed it; next = index of the next expected dialog. nullptr =
// unchanged. "transferring" only after the click that really starts the transfer: D1; with online changes D3 Send, or
// D4 where it belongs to the sequence.
inline const char* PhaseAfterConfirm(const std::vector<DialogId>& expected, size_t next, int id, bool cancelOnline,
                                     bool replaceProgram = false) {
    int following = next < expected.size() ? expected[next] : DlgUnknown;
    if (id == DlgD1) return following == DlgD3 ? "onlineDecision" : "transferring";
    // D5 "Yes" continues as D1 would have; "No" changes nothing (the phase stays where D1 left it)
    if (id == DlgD5) return !replaceProgram ? nullptr : following == DlgD3 ? "onlineDecision" : "transferring";
    if (id == DlgD3) return cancelOnline || following == DlgD4 ? nullptr : "transferring";
    if (id == DlgD4) return "transferring";
    return nullptr;
}

// One dialog the watcher recorded during SetRun, in the order of appearance.
struct SeenDialog {
    int id = DlgUnknown;
    bool clicked = false, closed = false, confirmed = false;   // confirmed = clicked by the Bridge and then closed
    bool sendButton = false;                                   // D3 only: the Bridge's click was "Send"
    bool handedOver = false;                                   // D3 only: its Send opened D4 on top of it
    bool declined = false;                                     // D5 only: the Bridge's click was "No"
};

// X-6: the Bridge answered D5 with "No" and that answer took effect: nothing was sent, whatever followed.
inline bool NameCheckDeclined(const std::vector<SeenDialog>& seen) {
    for (auto& d : seen) if (d.id == DlgD5 && d.confirmed && d.declined) return true;
    return false;
}

// The HALT warning D4 is a message box ON TOP of D3: D3 stays visible (disabled) until D4 is answered (seen live). The
// step "D3" is therefore over when D4 appears after the Bridge's own Send, not when D3 closes. true = d3 hands over to
// the window just recognised as appearedId.
inline bool HandsOverToD4(const std::vector<DialogId>& expected, size_t next, const SeenDialog& d3, int appearedId) {
    return appearedId == DlgD4 && d3.id == DlgD3 && d3.clicked && d3.sendButton && !d3.closed && !d3.handedOver &&
           next + 1 < expected.size() && expected[next] == DlgD3 && expected[next + 1] == DlgD4;
}

// Z-71: D4 may be confirmed only after the Bridge's own "Send" in D3 and only when the PLC was in RUN before.
inline bool MayClickD4(const std::vector<SeenDialog>& seen, bool wasRunning) {
    if (!wasRunning) return false;
    for (auto& d : seen) if (d.id == DlgD3 && d.clicked && d.sendButton && (d.handedOver || d.confirmed)) return true;
    return false;
}

// 12.3.3 (Z-68): did a sending deploy stay in the verified sequence after the Bridge confirmed D1? Only then do D1 and a
// returned SetRun show that the new program is in the PLC: with online changes enabled another dialog stands between
// them, and SetRun returns S_OK even when it is cancelled and the old program keeps running.
//   seen             every dialog of the operation
//   otherDeviation   the dialog policy was disarmed for any reason other than a dialog closed by someone else (Z-45)
// The one tolerated difference is the restart question in its place, closed by someone else (Cancel there leaves the new
// program loaded, PLC in HALT). A restart question that never appeared is not a deviation here; 12.3.5 fails the
// operation as unverified. Any other expected dialog (D3, D4) that never appeared is a deviation (Z-72).
inline bool SentAsVerified(const std::vector<DialogId>& expected, const std::vector<SeenDialog>& seen, bool otherDeviation) {
    if (otherDeviation || expected.empty() || expected[0] != DlgD1 || seen.empty() || seen.size() > expected.size()) return false;
    for (size_t i = seen.size(); i < expected.size(); i++)
        if (expected[i] != DlgD2) return false;
    for (size_t i = 0; i < seen.size(); i++) {
        if (seen[i].id != expected[i]) return false;
        if (seen[i].confirmed) continue;
        if (expected[i] != DlgD2 || !seen[i].closed || seen[i].clicked) return false;
    }
    return true;
}

// ---------------------------------------------------------------------------------------------
// The build a deploy refers to (12.3.3): the Bridge's own facts only, .NET alone classifies the build
// ---------------------------------------------------------------------------------------------
struct DeployBuildFacts {
    bool api = false;                     // origin "api"; anything else is checked as a GUI build
    bool allowed = false;                 // the gate allowed it
    bool link = false, end = false;       // OnLinkingExtendedProgMap, OnEndCompiling
    bool compileOk = false;               // API build: Compile returned S_OK with 0 errors
    int programCompiledOk = -1;           // GUI build: GetProgramCompiledOK in OnEndCompiling; -1 = null (always on API)
};

enum DeployBuildCheck { DeployBuildOk, DeployBuildIncomplete, DeployBuildGuiNotCompiled };

// Z-65: both callbacks also run when a GUI compilation fails after the link (3.5), so a GUI build needs Mosaic's own
// "compiled" signal. false and null are refused alike.
inline DeployBuildCheck CheckDeployBuildFacts(const DeployBuildFacts& f) {
    if (!f.allowed || !f.link || !f.end || (f.api && !f.compileOk)) return DeployBuildIncomplete;
    if (!f.api && f.programCompiledOk != 1) return DeployBuildGuiNotCompiled;
    return DeployBuildOk;
}

// Message of the StaleProject refusal, empty when the build may be deployed.
inline std::string DeployBuildRefusal(DeployBuildCheck c) {
    switch (c) {
    case DeployBuildIncomplete: return Tr("The last build did not finish as a successful compilation.");
    case DeployBuildGuiNotCompiled:
        return Tr("Mosaic does not report the last compilation started from its window as successful (programCompiledOk is not true). Build again.");
    default: return "";
    }
}

// ---------------------------------------------------------------------------------------------
// Evaluation of one SetRun(TRUE) (12.3.3, 12.3.5), from recorded facts only
// ---------------------------------------------------------------------------------------------
struct RunFacts {
    bool sends = false;           // a deploy of a build that is not loaded yet
    bool cancelOnline = false;    // method online with ifOnlineUnavailable=fail, online changes enabled
    bool askRestart = true;
    bool wasRunning = false;      // state before SetRun (connection status 1, otherwise 0)
    std::vector<DialogId> expected;
    std::vector<SeenDialog> seen;
    bool deviated = false;        // disarmed for another reason than a dialog closed by someone else
    bool disarmed = false;        // disarmed for any reason
    bool setRunOk = false;        // hr == S_OK
    bool setRunSucceeded = false; // SUCCEEDED(hr)
    int statusAfter = -99;        // GetConnectionStatus after SetRun: -99 unreadable, -1 error, 0 HALT, 1 RUN, 2 off
    bool runAfterKnown = false, runAfter = false;
};

enum RunError { RunNoError, RunNotSent, RunUnverified, RunCommunicationLost, RunOnlineUnavailable, RunProgramNameMismatch };

struct RunVerdict {
    const char* result = "failed";         // ok | cancelled | failed
    RunError error = RunUnverified;        // of a failed result
    const char* performed = "unknown";     // standard | none | unknown ("online" is not implemented)
    const char* programState = "unknown";  // new | old | unknown
    int sent = -1;                         // -1 = null
    bool loadedNow = false;                // record the build as loaded (lastDeploy)
    bool forgetDeploy = false;             // drop the record, also a previous one
    bool restarted = false;
    bool d2Confirmed = false;
    bool allConfirmed = false, statusRun = false;
};

// Communication is gone: "off" or "error". The simulator may have died; its windows are never answered.
inline bool CommunicationLost(int statusAfter) { return statusAfter == 2 || statusAfter == -1; }

inline RunVerdict EvaluateRun(const RunFacts& f) {
    RunVerdict v;
    bool d1Appeared = false, d1Confirmed = false, anyHuman = false;
    size_t confirmed = 0;
    for (auto& d : f.seen) {
        if (d.id == DlgD1) d1Appeared = true;
        if (d.confirmed && d.id == DlgD1) d1Confirmed = true;
        if (d.confirmed && d.id == DlgD2) v.d2Confirmed = true;
        if (d.confirmed) confirmed++;
        if (d.closed && !d.confirmed) anyHuman = true;
    }
    v.allConfirmed = confirmed == f.expected.size();
    v.statusRun = f.setRunOk && f.statusAfter == 1 && f.runAfterKnown && f.runAfter;
    if (CommunicationLost(f.statusAfter)) {        // never "cancelled", also when a person closed the error windows
        v.error = RunCommunicationLost;
        v.sent = f.sends ? -1 : 0;
        v.forgetDeploy = true;
        return v;
    }
    // Z-68: D1 and a returned SetRun prove the send only when nothing left the verified sequence. X-6: the Bridge's own
    // "No" in D5 sends nothing, although every expected dialog was confirmed.
    bool nameDeclined = NameCheckDeclined(f.seen);
    v.loadedNow = f.sends && !f.cancelOnline && !nameDeclined && d1Confirmed && f.setRunSucceeded &&
                  SentAsVerified(f.expected, f.seen, f.deviated);
    // X-6: D1, then D5 answered "No" by the Bridge and nothing else. Seen live: SetRun returns S_OK, RUN stays RUN and
    // the program is not sent, so success is judged by the state before and after (as with the own Cancel in D3).
    if (f.sends && nameDeclined && !f.deviated && f.seen.size() == 2 && f.seen[0].id == DlgD1 && f.seen[0].confirmed &&
        f.seen[1].id == DlgD5 && f.statusAfter == (f.wasRunning ? 1 : 0) && f.runAfterKnown && f.runAfter == f.wasRunning) {
        v.error = RunProgramNameMismatch;
        v.performed = "none";
        v.programState = "old";
        v.sent = 0;
        return v;
    }
    v.restarted = v.d2Confirmed || (!f.askRestart && (v.loadedNow || (!f.sends && !f.wasRunning && v.statusRun)));
    if (!f.sends || (!v.loadedNow && !d1Appeared)) {
        v.performed = "none";
        v.programState = "old";
        v.sent = 0;
    } else if (v.loadedNow) {
        v.performed = "standard";
        v.programState = "new";
        v.sent = 1;
    }
    // Z-72: the Bridge's own Cancel in D3. SetRun returns S_OK from RUN and S_FALSE from HALT, so success is judged only
    // by the state before and after.
    // X-6: a D5 confirmed with "Yes" (ifProgramNameDiffers=replace) may stand between D1 and D3.
    size_t at = f.seen.size() == 3 && f.seen[1].id == DlgD5 && f.seen[1].confirmed && !f.seen[1].declined ? 2 : 1;
    bool ownCancel = f.sends && f.cancelOnline && !f.deviated && f.seen.size() == at + 1 && f.seen[0].id == DlgD1 &&
                     f.seen[0].confirmed && f.seen[at].id == DlgD3 && f.seen[at].confirmed && !f.seen[at].sendButton;
    if (ownCancel && f.statusAfter == (f.wasRunning ? 1 : 0) && f.runAfterKnown && f.runAfter == f.wasRunning) {
        v.error = RunOnlineUnavailable;
        v.performed = "none";
        v.programState = "old";
        v.sent = 0;
        return v;
    }
    v.forgetDeploy = f.sends && d1Appeared && !v.loadedNow;
    if (f.sends && !d1Appeared && !f.disarmed) {
        v.error = RunNotSent;
        return v;
    }
    // a send that left the sequence is never "ok", also when the Bridge had confirmed every expected dialog (askrst=0)
    if (v.allConfirmed && v.statusRun && (v.loadedNow || !f.sends)) {
        v.result = "ok";
        v.error = RunNoError;
    } else if (anyHuman) {
        v.result = "cancelled";
        v.error = RunNoError;
    }
    return v;
}

// ---------------------------------------------------------------------------------------------
// Main menu of Mosaic: TMenuItem objects of the TMainMenu in the TMAINFORM DFM resource
// ---------------------------------------------------------------------------------------------
struct DfmItem { std::string name, parent; bool separator = false; };

class DfmReader {
public:
    DfmReader(const unsigned char* d, size_t n) : d_(d), n_(n) {}
    struct Obj { std::string cls, name; int depth; std::string caption; };
    bool Parse(std::vector<Obj>& out) {
        if (n_ < 4 || memcmp(d_, "TPF0", 4) != 0) return false;
        p_ = 4;
        Object(out, 0);
        return ok_;
    }
private:
    const unsigned char* d_;
    size_t n_, p_ = 0;
    bool ok_ = true;
    int steps_ = 0;
    unsigned char U8() { if (p_ >= n_) { ok_ = false; return 0; } return d_[p_++]; }
    unsigned char Peek() { if (p_ >= n_) { ok_ = false; return 0; } return d_[p_]; }
    void Skip(size_t k) { if (k > n_ - p_) { ok_ = false; p_ = n_; } else p_ += k; }
    unsigned I32() { unsigned v = 0; for (int i = 0; i < 4; i++) v |= (unsigned)U8() << (8 * i); return v; }
    std::string Short() { size_t k = U8(); if (k > n_ - p_) { ok_ = false; p_ = n_; return ""; } std::string s((const char*)d_ + p_, k); p_ += k; return s; }
    void Value(std::string* captured, int depth) {
        if (!ok_ || depth > 40) { ok_ = false; return; }
        unsigned char t = U8();
        switch (t) {
        case 1: while (ok_ && Peek() != 0) Value(nullptr, depth + 1); U8(); break;
        case 2: Skip(1); break;
        case 3: Skip(2); break;
        case 4: case 15: Skip(4); break;
        case 5: Skip(10); break;
        case 6: { std::string s = Short(); if (captured) *captured = s; break; }
        case 7: Short(); break;
        case 10: case 12: case 20: Skip(I32()); break;
        case 11: while (ok_ && !Short().empty()) {} break;
        case 14:
            while (ok_ && Peek() != 0) {
                unsigned char f = Peek();
                if (f == 2 || f == 3 || f == 4) Value(nullptr, depth + 1);
                if (U8() != 1) { ok_ = false; return; }
                Properties(nullptr, depth + 1);
            }
            U8();
            break;
        case 16: case 17: case 19: case 21: Skip(8); break;
        case 18: Skip((size_t)I32() * 2); break;
        case 0: case 8: case 9: case 13: break;
        default: ok_ = false; break;
        }
    }
    void Properties(std::string* caption, int depth) {
        while (ok_) {
            std::string name = Short();
            if (name.empty()) return;
            Value(caption && name == "Caption" ? caption : nullptr, depth);
        }
    }
    void Object(std::vector<Obj>& out, int depth) {
        if (!ok_ || depth > 40 || ++steps_ > 100000) { ok_ = false; return; }
        unsigned char f = Peek();
        if ((f & 0xF0) == 0xF0) { U8(); if (f & 2) Value(nullptr, depth + 1); }
        Obj o;
        o.cls = Short();
        o.name = Short();
        o.depth = depth;
        size_t index = out.size();
        out.push_back(o);
        std::string caption;
        Properties(&caption, depth + 1);
        out[index].caption = caption;
        while (ok_ && Peek() != 0) Object(out, depth + 1);
        U8();
    }
};

// TMenuItem objects under the first TMainMenu, in DFM (= creation) order.
inline bool ParseDfmMenu(const unsigned char* data, size_t n, std::vector<DfmItem>& items) {
    std::vector<DfmReader::Obj> objs;
    DfmReader r(data, n);
    if (!r.Parse(objs)) return false;
    size_t start = 0;
    while (start < objs.size() && objs[start].cls != "TMainMenu") start++;
    if (start == objs.size()) return false;
    int menuDepth = objs[start].depth;
    std::vector<std::pair<int, std::string>> stack;
    items.clear();
    for (size_t i = start + 1; i < objs.size() && objs[i].depth > menuDepth; i++) {
        if (objs[i].cls != "TMenuItem") continue;
        while (!stack.empty() && stack.back().first >= objs[i].depth) stack.pop_back();
        DfmItem it;
        it.name = objs[i].name;
        it.parent = stack.empty() ? "" : stack.back().second;
        it.separator = objs[i].caption == "-";
        items.push_back(it);
        stack.push_back({objs[i].depth, it.name});
    }
    return !items.empty();
}

struct RtItem { unsigned id = 0; bool separator = false; bool hasSubmenu = false; std::vector<RtItem> children; };

inline int DfmIndex(const std::vector<DfmItem>& dfm, const std::string& name) {
    int found = -1;
    for (size_t i = 0; i < dfm.size(); i++)
        if (dfm[i].name == name) { if (found >= 0) return -2; found = (int)i; }
    return found;
}

// Command id of <item> in the top-level submenu <menu>. VCL assigns command ids in creation (DFM) order, so
// id = DFM index + offset; the offset comes from the first top-level item and is verified on the whole submenu: every
// runtime child whose id maps into the DFM range must be a DFM child of <menu> with the same separator flag, in DFM
// order, and every name in <required> must be present (in that order). Run-time added items (ids outside the DFM
// range) are tolerated.
inline bool ResolveMenuCommand(const std::vector<DfmItem>& dfm, const std::vector<RtItem>& top, const std::string& firstTop,
                               const std::string& menu, const std::vector<std::string>& required, const std::string& item,
                               unsigned& id, std::string& error) {
    int iFirst = DfmIndex(dfm, firstTop), iMenu = DfmIndex(dfm, menu), iItem = DfmIndex(dfm, item);
    if (iFirst < 0 || iMenu < 0 || iItem < 0) { error = "menu item missing in DFM"; return false; }
    if (top.empty() || top[0].id < (unsigned)iFirst) { error = "runtime main menu is empty or its first id is too small"; return false; }
    long offset = (long)top[0].id - iFirst;
    const RtItem* sub = nullptr;
    for (auto& t : top) if ((long)t.id == offset + iMenu) sub = &t;
    if (!sub || !sub->hasSubmenu) { error = "runtime menu " + menu + " not found"; return false; }
    int last = -1;
    size_t nextRequired = 0;
    int hits = 0;
    for (auto& c : sub->children) {
        long k = (long)c.id - offset;
        if (k < 0 || k >= (long)dfm.size()) continue;                      // added at run time
        const DfmItem& d = dfm[(size_t)k];
        if (d.parent != menu) { error = "runtime id " + std::to_string(c.id) + " maps to " + d.name + " which is not in " + menu; return false; }
        if (d.separator != c.separator) { error = "separator flag differs for " + d.name; return false; }
        if ((int)k <= last) { error = "order differs at " + d.name; return false; }
        last = (int)k;
        if (nextRequired < required.size() && d.name == required[nextRequired]) nextRequired++;
        if (d.name == item) {
            if (c.separator || c.hasSubmenu) { error = item + " is not a plain command"; return false; }
            id = c.id;
            hits++;
        }
    }
    if (nextRequired != required.size()) { error = "expected item " + required[nextRequired] + " not found in " + menu; return false; }
    if (hits != 1) { error = item + " not found exactly once"; return false; }
    return true;
}

}  // namespace sim
