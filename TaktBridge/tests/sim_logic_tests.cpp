// Unit tests of src\sim_logic.h and src\project_logic.h (no Mosaic is started).
//   sim_logic_tests.exe <menu dump txt> [<Mosaic.exe>]
// The text test reads the dialog texts from the string resources of Mosaic.exe.
// The menu test uses the real runtime menu of Mosaic 2026.1(2) (tests\data\menu-2026.1.txt, recorded by
// a dump of the live menu) and the TMAINFORM resource of Mosaic.exe loaded as a data file.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <stdio.h>
#include <string>
#include <vector>
#include "../src/sim_resources.h"
#include "../src/project_logic.h"

static int g_failed = 0, g_passed = 0;
static void Check(bool ok, const char* what) {
    if (ok) g_passed++;
    else { g_failed++; printf("FAIL: %s\n", what); }
}
#define CHECK(x) Check((x), #x)

static std::string Plc(const char* sel, const char* wusb = "askrst=1\r\ngenrst=2\r\n") {
    return std::string("[project]\r\nVersion=\"xPRO\"\r\n[/project]\r\n\r\n[plcselection]\r\n") + sel +
           "[/plcselection]\r\n\r\n[plcwusb]\r\ntype=17\r\n" + wusb + "[/plcwusb]\r\n";
}

// plc.deploy (Bridge 0.7.0): the Ethernet target of the .PLC of the CP-1001 test project and what is refused
static void EthernetTargetTests() {
    using namespace sim;
    const char* cp1001 = "connection=2\r\nopenchannel=1\r\nnetworksel=1\r\nipaddr=\"192.0.2.22\"\r\nisdyn=0\r\niptcp=0\r\naltport=1\r\n"
                         "udpport=61682\r\nipaddr2=\"127.0.0.1\"\r\nmosaicplc=0\r\n";
    std::string fs = "\r\n[filesystem]\r\nautofiletransfer=1\r\nsendpux=1\r\n[/filesystem]\r\n";
    PlcSettings s = ParsePlc(Plc(cp1001) + fs);
    EthernetTarget t = ReadEthernetTarget(s);
    CHECK(t.ok && t.ip == "192.0.2.22" && t.port == 61682);
    CHECK(!IsSimulator(s));
    CHECK(ReadAutoFileTransfer(s) == 1);
    CHECK(ReadAutoFileTransfer(ParsePlc(Plc(cp1001))) == -1);                                         // no [filesystem]
    CHECK(ReadAutoFileTransfer(ParsePlc(Plc(cp1001) + "\r\n[filesystem]\r\nautofiletransfer=0\r\n[/filesystem]\r\n")) == 0);
    auto target = [](const std::string& sel) { return ReadEthernetTarget(ParsePlc(Plc(sel.c_str()))); };
    std::string base = cp1001;
    auto with = [&](const char* key, const char* value) {
        std::string out, k = std::string(key) + "=";
        size_t pos = 0;
        while (pos < base.size()) {
            size_t nl = base.find("\r\n", pos);
            std::string line = base.substr(pos, nl - pos);
            out += (line.rfind(k, 0) == 0 ? (value ? k + value : std::string()) : line) + (line.rfind(k, 0) == 0 && !value ? "" : "\r\n");
            pos = nl + 2;
        }
        return out;
    };
    CHECK(target(with("altport", "0")).ok && target(with("altport", "0")).port == 61682);
    CHECK(target(with("udpport", "61683")).port == 61683);
    CHECK(!target(with("connection", "3")).ok);                 // simulator, or another connection
    CHECK(!target(with("mosaicplc", "1")).ok);
    CHECK(!target(with("networksel", "2")).ok);                 // the remote channel (ipaddr2)
    CHECK(!target(with("iptcp", "1")).ok);
    CHECK(!target(with("isdyn", "1")).ok);
    CHECK(!target(with("ipaddr", "\"plc.local\"")).ok);
    CHECK(!target(with("ipaddr", "\"192.0.2.022\"")).ok);
    CHECK(!target(with("ipaddr", "\"192.0.2.256\"")).ok);
    CHECK(!target(with("ipaddr", "\"10.0.0\"")).ok);
    CHECK(!target(with("ipaddr", nullptr)).ok);
    CHECK(!target(with("altport", nullptr)).ok);
    CHECK(!target(with("udpport", "0")).ok);
    CHECK(!target(with("udpport", "70000")).ok);
    CHECK(!target(base + "ipaddr=\"192.0.2.11\"\r\n").ok);       // repeated key
    CHECK(target(with("ipaddr", "192.0.2.11")).ok && target(with("ipaddr", "192.0.2.11")).ip == "192.0.2.11");   // without quotes
    std::string ip;
    CHECK(ParseIpv4("0.0.0.0", ip) && ParseIpv4("255.255.255.255", ip) && !ParseIpv4(" 1.2.3.4", ip) && !ParseIpv4("1.2.3.4.", ip) &&
          !ParseIpv4("1..3.4", ip) && !ParseIpv4("", ip));
}

static void PlcTests() {
    using namespace sim;
    PlcSettings ok = ParsePlc(Plc("connection=3\r\nopenchannel=1\r\nmosaicplc=1\r\nipaddr=\"127.0.0.1\"\r\n"));
    CHECK(IsSimulator(ok));
    CHECK(!IsSimulator(ParsePlc(Plc("connection=2\r\nmosaicplc=1\r\n"))));
    CHECK(!IsSimulator(ParsePlc(Plc("connection=3\r\nmosaicplc=0\r\n"))));
    CHECK(!IsSimulator(ParsePlc(Plc("connection=3\r\n"))));
    CHECK(!IsSimulator(ParsePlc(Plc("mosaicplc=1\r\n"))));
    CHECK(!IsSimulator(ParsePlc(Plc("connection=3\r\nmosaicplc=1\r\nconnection=2\r\n"))));    // repeated key
    CHECK(!IsSimulator(ParsePlc(Plc("connection=3\r\nmosaicplc=1\r\nConnection=3\r\n"))));    // repeated, other case
    CHECK(!IsSimulator(ParsePlc(Plc("connection=\"3\"\r\nmosaicplc=1\r\n"))));
    CHECK(!IsSimulator(ParsePlc("")));
    CHECK(!IsSimulator(ParsePlc("connection=3\r\nmosaicplc=1\r\n")));                          // no section
    CHECK(!IsSimulator(ParsePlc("[plcselection]\r\nconnection=3\r\nmosaicplc=1\r\n")));         // not closed
    std::string twice = Plc("connection=3\r\nmosaicplc=1\r\n") + "[plcselection]\r\nconnection=2\r\n[/plcselection]\r\n";
    CHECK(!IsSimulator(ParsePlc(twice)));
    std::string nul = Plc("connection=3\r\nmosaicplc=1\r\n");
    nul.push_back('\0');
    CHECK(!IsSimulator(ParsePlc(nul)));
    // keys of another section do not count
    CHECK(!IsSimulator(ParsePlc("[plcselection]\r\n[/plcselection]\r\n[x]\r\nconnection=3\r\nmosaicplc=1\r\n[/x]\r\n")));
    // LF only line ends
    CHECK(IsSimulator(ParsePlc("[plcselection]\nconnection=3\nmosaicplc=1\n[/plcselection]\n")));

    RestartSettings r = ReadRestartSettings(ok);
    CHECK(r.valid && r.ask && r.genrst == NoRestart);
    r = ReadRestartSettings(ParsePlc(Plc("connection=3\r\nmosaicplc=1\r\n", "askrst=0\r\ngenrst=1\r\n")));
    CHECK(r.valid && !r.ask && r.genrst == Warm);
    CHECK(!ReadRestartSettings(ParsePlc(Plc("", "genrst=1\r\n"))).valid);
    CHECK(!ReadRestartSettings(ParsePlc(Plc("", "askrst=1\r\n"))).valid);
    CHECK(!ReadRestartSettings(ParsePlc(Plc("", "askrst=2\r\ngenrst=1\r\n"))).valid);
    CHECK(!ReadRestartSettings(ParsePlc(Plc("", "askrst=1\r\ngenrst=3\r\n"))).valid);
    CHECK(!ReadRestartSettings(ParsePlc(Plc("", "askrst=1\r\ngenrst=1\r\ngenrst=0\r\n"))).valid);

    PlcSettings a = ParsePlc(Plc("connection=3\r\nopenchannel=1\r\nmosaicplc=1\r\n"));
    PlcSettings b = ParsePlc(Plc("connection=3\r\nopenchannel=0\r\nmosaicplc=1\r\n"));
    PlcSettings c = ParsePlc(Plc("connection=3\r\nopenchannel=0\r\nmosaicplc=1\r\nipaddr2=\"192.0.2.1\"\r\n"));
    CHECK(SameSelectionExceptOpenChannel(a, b));
    CHECK(!SameSelectionExceptOpenChannel(a, c));
    CHECK(!SameSelectionExceptOpenChannel(a, ParsePlc(Plc("connection=2\r\nopenchannel=1\r\nmosaicplc=1\r\n"))));

    CHECK(RestartFromName("cold") == Cold && RestartFromName("warm") == Warm && RestartFromName("none") == NoRestart);
    CHECK(RestartFromName("") == RestartNone_ && RestartFromName("Cold") == RestartNone_);
}

// The texts of Mosaic 2026.1(3) as the tests expect them. The Bridge has no copy of them: MosaicTextTests checks that
// loading the string resources of the real Mosaic.exe gives exactly these.
static std::vector<sim::DialogTexts> Texts() {
    sim::DialogTexts cs{"cs", {L"Nastavit režim RUN", L"&Ano", L"&Ne", L"Storno", L"Restart PLC", L"&Studený", L"&Teplý",
                               L"&Bez restartu", L"Tuto &zprávu příště nezobrazovat.", L"Kontrola jmen programů",
                               L"Jméno programu v PLC se liší od jména vysílaného programu.",
                               L"Jméno akce v PLC se liší od jména vysílaného programu."}};
    sim::DialogTexts en{"en", {L"Set RUN mode", L"&Yes", L"&No", L"Cancel", L"PLC restart", L"&Cold", L"&Warm",
                               L"With&out restart", L"Do not display this message.", L"Program names verification",
                               L"Name of the PLC program differes from the sended one.",
                               L"Action name of the PLC differes from the sended one."}};
    return {cs, en};
}

static sim::DialogDesc D1(const sim::DialogTexts& x) {
    using namespace sim;
    DialogDesc d;
    d.cls = L"TMxAskPlcAndStayAliveConnect";
    d.caption = x.t[TxD1Caption];
    d.buttons = {{x.t[TxCancel], 300, 120}, {x.t[TxYes], 60, 120}, {x.t[TxNo], 180, 120}};     // EnumChildWindows order
    return d;
}
static sim::DialogDesc D2(const sim::DialogTexts& x) {
    using namespace sim;
    DialogDesc d;
    d.cls = L"TMxPlcRestartTypeDlg";
    d.caption = x.t[TxD2Caption];
    d.buttons = {{x.t[TxCancel], 444, 120}, {x.t[TxWithout], 316, 120}, {x.t[TxCold], 60, 120}, {x.t[TxWarm], 188, 120}};
    d.checks = {{x.t[TxDontShow], 72, 84}};
    return d;
}

static void SetButton(sim::DialogDesc& d, const std::wstring& from, const std::wstring& to) {
    for (auto& b : d.buttons) if (b.text == from) b.text = to;
}

static void DialogTests() {
    using namespace sim;
    const std::vector<DialogTexts> texts = Texts();
    auto id = [&](const DialogDesc& d) { return ClassifyDialog(d, texts).id; };

    for (int l = 0; l < 2; l++) {
        const DialogTexts& x = texts[l];
        const DialogTexts& other = texts[1 - l];
        DialogMatch m1 = ClassifyDialog(D1(x), texts), m2 = ClassifyDialog(D2(x), texts);
        CHECK(m1.id == DlgD1 && m1.lang == l);
        CHECK(m2.id == DlgD2 && m2.lang == l);

        DialogDesc d = D1(x); d.caption = L"Nastavit režim HALT";
        CHECK(id(d) == DlgUnknown);
        d = D1(x); d.cls = L"TMessageForm";
        CHECK(id(d) == DlgUnknown);
        d = D1(x); d.checks = {{L"x", 0, 0}};
        CHECK(id(d) == DlgUnknown);
        d = D1(x); d.buttons.push_back({L"&Help", 400, 120});
        CHECK(id(d) == DlgUnknown);
        d = D1(x); d.buttons.pop_back();
        CHECK(id(d) == DlgUnknown);
        d = D1(x); d.buttons = {{x.t[TxNo], 60, 120}, {x.t[TxYes], 180, 120}, {x.t[TxCancel], 300, 120}};   // other visual order
        CHECK(id(d) == DlgUnknown);
        d = D2(x); d.checks.clear();
        CHECK(id(d) == DlgUnknown);
        d = D2(x); d.checks[0].text += L" ";
        CHECK(id(d) == DlgUnknown);
        d = D2(x); d.checks.push_back({x.t[TxDontShow], 1, 1});
        CHECK(id(d) == DlgUnknown);
        d = D2(x); d.buttons.pop_back();
        CHECK(id(d) == DlgUnknown);
        d = D2(x); d.cls = L"TMxAskPlcAndStayAliveConnect";
        CHECK(id(d) == DlgUnknown);

        // one dialog, one language: any single text of the other language makes the dialog unknown
        d = D1(x); d.caption = other.t[TxD1Caption];
        CHECK(id(d) == DlgUnknown);
        for (int t : {TxYes, TxNo, TxCancel}) {
            d = D1(x); SetButton(d, x.t[t], other.t[t]);
            CHECK(id(d) == DlgUnknown);
        }
        d = D1(x); d.buttons = D1(other).buttons;                       // caption of one language, all buttons of the other
        CHECK(id(d) == DlgUnknown);
        d = D2(x); d.caption = other.t[TxD2Caption];
        CHECK(id(d) == DlgUnknown);
        for (int t : {TxCold, TxWarm, TxWithout, TxCancel}) {
            if (x.t[t] == other.t[t]) continue;
            d = D2(x); SetButton(d, x.t[t], other.t[t]);
            CHECK(id(d) == DlgUnknown);
        }
        d = D2(x); d.checks = D2(other).checks;
        CHECK(id(d) == DlgUnknown);

        CHECK(std::wstring(ButtonFor(x, DlgD1, Cold)) == x.t[TxYes]);
        CHECK(std::wstring(ButtonFor(x, DlgD2, Cold)) == x.t[TxCold]);
        CHECK(std::wstring(ButtonFor(x, DlgD2, Warm)) == x.t[TxWarm]);
        CHECK(std::wstring(ButtonFor(x, DlgD2, NoRestart)) == x.t[TxWithout]);
        CHECK(ButtonFor(x, DlgD2, RestartNone_) == nullptr);
        CHECK(ButtonFor(x, DlgUnknown, Cold) == nullptr);
    }
    CHECK(std::wstring(ButtonFor(texts[0], DlgD2, Cold)) == L"&Studený");
    CHECK(std::wstring(ButtonFor(texts[1], DlgD2, NoRestart)) == L"With&out restart");

    // a language that is not supported (Polish buttons under the Czech caption)
    DialogDesc pl = D1(texts[0]);
    SetButton(pl, L"&Ano", L"&Tak"); SetButton(pl, L"&Ne", L"&Nie"); SetButton(pl, L"Storno", L"Anuluj");
    CHECK(id(pl) == DlgUnknown);
    // without loaded texts nothing is recognised
    CHECK(ClassifyDialog(D1(texts[0]), {}).id == DlgUnknown && ClassifyDialog(D2(texts[1]), {}).lang == -1);

    DialogDesc dbg;
    dbg.cls = L"TProgramDebugInfoValidDlg";
    dbg.caption = L"Platnost ladících informací";
    dbg.buttons = {{L"&Ano", 0, 0}, {L"&Ne", 100, 0}, {L"Storno", 300, 0}};
    CHECK(id(dbg) == DlgUnknown);

    CHECK((ExpectedSequence(true, true, true) == std::vector<DialogId>{DlgD1, DlgD2}));
    CHECK((ExpectedSequence(true, false, false) == std::vector<DialogId>{DlgD1}));
    CHECK((ExpectedSequence(false, false, true) == std::vector<DialogId>{DlgD2}));
    CHECK(ExpectedSequence(false, true, true).empty());
    CHECK(ExpectedSequence(false, false, false).empty());

    CHECK(IsTransientClass(L"TMxModalCatcherForm") && IsTransientClass(L"THintWindow") && IsTransientClass(L"TApplication"));
    CHECK(!IsTransientClass(L"TAboutBox"));
}

// Z-68: only a send that stayed in the verified sequence may be recorded as loaded.
static void SentAsVerifiedTests() {
    using namespace sim;
    // {id, clicked, closed, confirmed}
    const SeenDialog d1{DlgD1, true, true, true}, d2{DlgD2, true, true, true};
    const SeenDialog d1Human{DlgD1, false, true, false}, d2Human{DlgD2, false, true, false};
    const SeenDialog d2NoEffect{DlgD2, true, true, false}, d2Open{DlgD2, false, false, false};
    const SeenDialog otherHuman{DlgUnknown, false, true, false}, otherOpen{DlgUnknown, false, false, false};
    const std::vector<DialogId> ask = ExpectedSequence(true, true, true), noAsk = ExpectedSequence(true, true, false);

    CHECK(SentAsVerified(ask, {d1, d2}, false));
    CHECK(SentAsVerified(noAsk, {d1}, false));
    CHECK(SentAsVerified(ask, {d1, d2Human}, false));       // Cancel on D2: loaded, PLC in HALT (M4 4.8)
    CHECK(SentAsVerified(ask, {d1}, false));                // D2 never appeared: 12.3.5 "unverified", unchanged

    // X-5: the online change dialog after D1, cancelled or completed by a human
    CHECK(!SentAsVerified(ask, {d1, otherHuman}, true));
    CHECK(!SentAsVerified(ask, {d1, otherHuman, d2Human}, true));
    CHECK(!SentAsVerified(noAsk, {d1, otherHuman}, true));   // askrst=0: every expected dialog was confirmed
    // the records alone decide too: a window recorded after the policy was already off
    CHECK(!SentAsVerified(ask, {d1, otherHuman}, false));
    CHECK(!SentAsVerified(noAsk, {d1, otherOpen}, false));
    CHECK(!SentAsVerified(ask, {d1, d2Human, otherHuman}, false));
    CHECK(!SentAsVerified(ask, {d1, d2, otherOpen}, true));
    CHECK(!SentAsVerified(ask, {d1, d2, d2Human}, false));   // second occurrence
    CHECK(!SentAsVerified(noAsk, {d1, d2Human}, false));     // D2 is not expected with askrst=0
    // other deviations of Z-45 with D1 and D2 in order (D2 before D1 was gone, ticked box, other disarm reason)
    CHECK(!SentAsVerified(ask, {d1, d2Human}, true));
    CHECK(!SentAsVerified(ask, {d1, d2NoEffect}, false));    // the click of the Bridge had no effect
    CHECK(!SentAsVerified(ask, {d1, d2Open}, false));
    // D1 not confirmed by the Bridge, and operations that do not send
    CHECK(!SentAsVerified(ask, {d1Human, d2Human}, false));
    CHECK(!SentAsVerified(ask, {}, false));
    CHECK(!SentAsVerified(ExpectedSequence(false, false, true), {d2}, false));
    CHECK(!SentAsVerified({}, {}, false));
}

// The texts of IECMan.dll of Mosaic 2026.1(3); IecManTextTests checks them against the real file.
static std::vector<sim::OnlineTexts> Online() {
    sim::OnlineTexts cs{"cs", {L"Online změny", L"Změna programu NEBUDE provedena online!", L"Vyslat", L"Zrušit", L"Podrobnosti",
                               L"Vynutit online změnu", L"Upozornění",
                               L"Během vysílání kódu bude centrála v režimu HALT! Pokračovat?", L"Zprávy",
                               L"[Chyba] Soubor s posledním mapováním neexistuje.",
                               L"[Varování] Naposledy vyslana mapa registrů nesouhlasí s mapou registrů v PLC.",
                               L"[Varování] Online změny lze provést pouze v režimu RUN!"}};
    sim::OnlineTexts en{"en", {L"Online changes", L"Program change WON'T be completed online!", L"Send", L"Cancel", L"Details",
                               L"Force online change", L"Warning", L"PLC will be in HALT mode during code sending! Continue?",
                               L"Messages", L"[Error] File with last mapping doesn't exists.",
                               L"[Warning] Registry map sent last time doesn't match with PLC registry map.",
                               L"[Warning] Online changes can be performed in mode RUN!"}};
    return {cs, en};
}

// The collapsed dialog as recorded in X-5: buttons from the left, the status panel among the other panels.
static sim::DialogDesc D3(const sim::OnlineTexts& x, bool force) {
    using namespace sim;
    DialogDesc d;
    d.cls = L"TFormOnlineStatus1";
    d.caption = x.t[OxCaption];
    d.buttons = {{x.t[OxDetails], 1060, 647}, {x.t[OxCancel], 978, 647}, {x.t[OxSend], 897, 647}};
    if (force) d.buttons.push_back({x.t[OxForce], 783, 647});
    d.panels = {L"22", L"0", x.t[OxNotOnline], L"bytes"};
    return d;
}
// The Windows box: caption and text of IECMan, buttons of Windows (here Czech even under the English text).
static sim::DialogDesc D4(const sim::OnlineTexts& x) {
    using namespace sim;
    DialogDesc d;
    d.cls = L"#32770";
    d.caption = x.t[OxWarnCaption];
    d.statics = {x.t[OxWarnText]};
    d.winButtons = {{L"&Ano", 995, 641, true, 6}, {L"&Ne", 1078, 641, true, 7}};
    return d;
}
static void EnableButton(sim::DialogDesc& d, const std::wstring& text, bool enabled) {
    for (auto& b : d.buttons) if (b.text == text) b.enabled = enabled;
}

// Z-71: D3 and D4 of the closed list; kriterium 6.6.
static void OnlineDialogTests() {
    using namespace sim;
    const std::vector<DialogTexts> texts = Texts();
    const std::vector<OnlineTexts> online = Online();
    auto id = [&](const DialogDesc& d) { return ClassifyDialog(d, texts, online).id; };

    for (int l = 0; l < 2; l++) {
        const OnlineTexts& x = online[l];
        const OnlineTexts& other = online[1 - l];
        for (bool force : {true, false}) {
            DialogMatch m = ClassifyDialog(D3(x, force), texts, online);
            CHECK(m.id == DlgD3 && m.lang == l);
        }
        DialogMatch m4 = ClassifyDialog(D4(x), texts, online);
        CHECK(m4.id == DlgD4 && m4.lang == l);
        CHECK(ClassifyDialog(D3(x, true), texts).id == DlgUnknown);      // without the IECMan texts nothing is recognised
        CHECK(ClassifyDialog(D4(x), texts).id == DlgUnknown);

        // another status panel: this may be a state in which the online change would be done - never clicked
        DialogDesc d = D3(x, true);
        for (auto& p : d.panels) if (p == x.t[OxNotOnline]) p = l ? L"No errors." : L"Bez chyb.";
        CHECK(id(d) == DlgUnknown);
        d = D3(x, true); d.panels.clear();
        CHECK(id(d) == DlgUnknown);
        d = D3(x, true); d.panels.push_back(x.t[OxNotOnline]);
        CHECK(id(d) == DlgUnknown);
        d = D3(x, true); d.panels[2] += L" ";
        CHECK(id(d) == DlgUnknown);
        // another button set (including the expanded dialog with Save and Summary) or order
        d = D3(x, true); d.buttons.push_back({L"Uložit", 720, 711});
        CHECK(id(d) == DlgUnknown);
        d = D3(x, false); SetButton(d, x.t[OxDetails], L"Souhrn");
        CHECK(id(d) == DlgUnknown);
        d = D3(x, true); d.buttons.erase(d.buttons.begin());              // Details missing
        CHECK(id(d) == DlgUnknown);
        d = D3(x, false); d.buttons[1].left = 500;                        // Cancel left of Send
        CHECK(id(d) == DlgUnknown);
        d = D3(x, false); d.checks = {{L"x", 0, 0}};
        CHECK(id(d) == DlgUnknown);
        d = D3(x, false); d.cls = L"TFormOnlineStatus2";
        CHECK(id(d) == DlgUnknown);
        // Send disabled (Mosaic is computing)
        d = D3(x, true); EnableButton(d, x.t[OxSend], false);
        CHECK(id(d) == DlgUnknown);
        // one dialog, one language
        d = D3(x, true); d.caption = other.t[OxCaption];
        CHECK(id(d) == DlgUnknown);
        for (auto& p : (d = D3(x, true)).panels) if (p == x.t[OxNotOnline]) p = other.t[OxNotOnline];
        CHECK(id(d) == DlgUnknown);
        for (int t : {OxSend, OxCancel, OxDetails, OxForce}) {
            d = D3(x, true); SetButton(d, x.t[t], other.t[t]);
            CHECK(id(d) == DlgUnknown);
        }

        // D4: only exactly this question with IDYES and IDNO
        d = D4(x); d.statics = {L"Vynucená online změna ... Pokračovat?"};
        CHECK(id(d) == DlgUnknown);
        d = D4(x); d.statics = {other.t[OxWarnText]};
        CHECK(id(d) == DlgUnknown);
        d = D4(x); d.statics.push_back(L"x");
        CHECK(id(d) == DlgUnknown);
        d = D4(x); d.caption = other.t[OxWarnCaption];
        CHECK(id(d) == DlgUnknown);
        d = D4(x); d.winButtons[0].ctrlId = 1;
        CHECK(id(d) == DlgUnknown);
        d = D4(x); d.winButtons[1].ctrlId = 6;
        CHECK(id(d) == DlgUnknown);
        d = D4(x); d.winButtons.push_back({L"Storno", 1160, 641, true, 2});
        CHECK(id(d) == DlgUnknown);
        d = D4(x); d.winButtons.pop_back();
        CHECK(id(d) == DlgUnknown);
        d = D4(x); d.cls = L"TMessageForm";
        CHECK(id(d) == DlgUnknown);
        d = D4(x); d.winButtons[0].text = L"&Yes"; d.winButtons[1].text = L"&No";   // texts of Windows do not matter
        CHECK(id(d) == DlgD4);

        // Z-69: the Bridge clicks Send or Cancel only; "Force" is refused whatever led to it
        CHECK(std::wstring(OnlineButtonFor(x, false)) == x.t[OxSend]);
        CHECK(std::wstring(OnlineButtonFor(x, true)) == x.t[OxCancel]);
        CHECK(IsForceButton(x.t[OxForce], online));
        for (bool cancel : {true, false}) CHECK(!IsForceButton(OnlineButtonFor(x, cancel), online));
        CHECK(ButtonFor(texts[l], DlgD3, Cold) == nullptr && ButtonFor(texts[l], DlgD4, Cold) == nullptr);
    }
    CHECK(kD4YesControlId == 6);

    // settling: never decided while the caption is empty or Send is disabled; recognised after 400 ms, given up after 2 s
    DialogDesc ready = D3(online[0], true);
    DialogMatch match = ClassifyDialog(ready, texts, online);
    CHECK(SettleOnlineDialog(ready, match, 399, online) == SettleWait);
    CHECK(SettleOnlineDialog(ready, match, 400, online) == SettleRecognized);
    DialogDesc half = D3(online[0], false); half.caption.clear();          // the first appearance of Z-68
    CHECK(SettleOnlineDialog(half, ClassifyDialog(half, texts, online), 3600000, online) == SettleWait);
    for (int l = 0; l < 2; l++) {
        DialogDesc busy = D3(online[l], true); EnableButton(busy, online[l].t[OxSend], false);
        CHECK(SettleOnlineDialog(busy, ClassifyDialog(busy, texts, online), 3600000, online) == SettleWait);
    }
    DialogDesc strange = D3(online[0], true); strange.panels = {L"Bez chyb."};
    CHECK(SettleOnlineDialog(strange, ClassifyDialog(strange, texts, online), 1999, online) == SettleWait);
    CHECK(SettleOnlineDialog(strange, ClassifyDialog(strange, texts, online), 2000, online) == SettleUnrecognized);
    // anything that changes restarts the 400 ms
    DialogDesc later = D3(online[0], false);
    CHECK(DialogSignature(later) != DialogSignature(ready));
    later = ready; EnableButton(later, L"Vyslat", false);
    CHECK(DialogSignature(later) != DialogSignature(ready));
    later = ready; later.panels[0] = L"23";
    CHECK(DialogSignature(later) != DialogSignature(ready));
    CHECK(DialogSignature(ready) == DialogSignature(D3(online[0], true)));

    // reasons: exact lines only
    const OnlineTexts& cs = online[0];
    CHECK((OnlineReasons({L"[Info] CPM: K", cs.t[OxNoLastMap], L""}, cs) == std::vector<std::string>{"noLastMap"}));
    CHECK((OnlineReasons({cs.t[OxPlcMapMismatch], cs.t[OxNotInRun], cs.t[OxNotInRun]}, cs) ==
           std::vector<std::string>{"plcMapMismatch", "notInRun"}));
    CHECK((OnlineReasons({cs.t[OxNotInRun] + L" ", online[1].t[OxNoLastMap]}, cs) == std::vector<std::string>{"other"}));
    CHECK((OnlineReasons({}, cs) == std::vector<std::string>{"other"}));
}

// Z-72: sequences, phases and D4 only after the Bridge's own Send from RUN
static void OnlineSequenceTests() {
    using namespace sim;
    using Seq = std::vector<DialogId>;
    CHECK((ExpectedSequence(true, true, true, true, false) == Seq{DlgD1, DlgD3, DlgD4, DlgD2}));
    CHECK((ExpectedSequence(true, false, true, true, false) == Seq{DlgD1, DlgD3, DlgD2}));
    CHECK((ExpectedSequence(true, true, true, true, true) == Seq{DlgD1, DlgD3}));
    CHECK((ExpectedSequence(true, false, true, true, true) == Seq{DlgD1, DlgD3}));
    CHECK((ExpectedSequence(true, true, false, true, false) == Seq{DlgD1, DlgD3, DlgD4}));
    CHECK((ExpectedSequence(true, true, true, false, false) == Seq{DlgD1, DlgD2}));
    CHECK((ExpectedSequence(false, false, true, true, false) == Seq{DlgD2}));   // a loaded build: as before
    CHECK(ExpectedSequence(false, true, true, true, true).empty());

    Seq run = ExpectedSequence(true, true, true, true, false), halt = ExpectedSequence(true, false, true, true, false),
        cancel = ExpectedSequence(true, true, true, true, true), plain = ExpectedSequence(true, true, true);
    auto phase = [](const Seq& s, size_t next, int id, bool c) {
        const char* p = PhaseAfterConfirm(s, next, id, c);
        return std::string(p ? p : "-");
    };
    CHECK(phase(plain, 1, DlgD1, false) == "transferring");
    CHECK(phase(run, 1, DlgD1, false) == "onlineDecision");
    CHECK(phase(run, 2, DlgD3, false) == "-");                  // the HALT warning is still to come
    CHECK(phase(run, 3, DlgD4, false) == "transferring");
    CHECK(phase(halt, 2, DlgD3, false) == "transferring");
    CHECK(phase(cancel, 2, DlgD3, true) == "-");                // cancelled: nothing is transferred
    CHECK(phase(run, 4, DlgD2, false) == "-");

    const SeenDialog d1{DlgD1, true, true, true}, send{DlgD3, true, true, true, true}, cancelled{DlgD3, true, true, true, false};
    const SeenDialog d3Human{DlgD3, false, true, false};
    CHECK(MayClickD4({d1, send}, true));
    CHECK(!MayClickD4({d1, send}, false));                      // from HALT there is no such question
    CHECK(!MayClickD4({d1, cancelled}, true));
    CHECK(!MayClickD4({d1, d3Human}, true));                    // a person pressed Send
    CHECK(!MayClickD4({d1}, true));
    CHECK(!MayClickD4({}, true));

    // D4 is a message box on top of D3: D3 is still open when D4 appears (seen live)
    const SeenDialog sending{DlgD3, true, false, false, true};
    CHECK(HandsOverToD4(run, 1, sending, DlgD4));
    CHECK(!HandsOverToD4(run, 1, sending, DlgD2));
    CHECK(!HandsOverToD4(run, 1, sending, DlgUnknown));
    CHECK(!HandsOverToD4(run, 0, sending, DlgD4));                       // D1 not done yet
    CHECK(!HandsOverToD4(run, 2, sending, DlgD4));
    CHECK(!HandsOverToD4(halt, 1, sending, DlgD4));                      // from HALT no D4 belongs to the sequence
    CHECK(!HandsOverToD4(cancel, 1, sending, DlgD4));
    CHECK(!HandsOverToD4(run, 1, SeenDialog{DlgD3, true, false, false, false}, DlgD4));    // the Bridge cancelled
    CHECK(!HandsOverToD4(run, 1, SeenDialog{DlgD3, false, false, false, false}, DlgD4));   // a person pressed Send
    CHECK(!HandsOverToD4(run, 1, SeenDialog{DlgD3, true, false, false, true, true}, DlgD4)); // only once
    const SeenDialog handed{DlgD3, true, false, false, true, true};
    CHECK(MayClickD4({d1, handed}, true));
    CHECK(!MayClickD4({d1, handed}, false));
    CHECK(!MayClickD4({d1, sending}, true));                             // no handover recorded
}

// Z-72: results of one SetRun(TRUE) from recorded facts (kriteria 6.3, 6.5, 6.8)
// 12.3.3, Z-65: the Bridge's own facts of the build a deploy refers to
static void DeployBuildTests() {
    using namespace sim;
    auto build = [](bool api, int programCompiledOk) {
        DeployBuildFacts f;
        f.api = api;
        f.allowed = f.link = f.end = true;
        f.compileOk = api;                     // a GUI build has no Compile result
        f.programCompiledOk = programCompiledOk;
        return f;
    };
    // GUI build: only an explicit true passes, also with the gate allowing it and both callbacks seen
    CHECK(CheckDeployBuildFacts(build(false, 1)) == DeployBuildOk);
    CHECK(CheckDeployBuildFacts(build(false, 0)) == DeployBuildGuiNotCompiled);
    CHECK(CheckDeployBuildFacts(build(false, -1)) == DeployBuildGuiNotCompiled);
    // API build: unchanged, programCompiledOk is always null there and plays no part
    CHECK(CheckDeployBuildFacts(build(true, -1)) == DeployBuildOk);
    DeployBuildFacts f = build(true, -1);
    f.compileOk = false;
    CHECK(CheckDeployBuildFacts(f) == DeployBuildIncomplete);
    // the older facts still apply to both origins
    for (int api = 0; api < 2; api++) {
        for (int missing = 0; missing < 3; missing++) {
            DeployBuildFacts g = build(api != 0, api ? -1 : 1);
            (missing == 0 ? g.allowed : missing == 1 ? g.link : g.end) = false;
            CHECK(CheckDeployBuildFacts(g) == DeployBuildIncomplete);
        }
    }
    CHECK(DeployBuildRefusal(DeployBuildOk).empty());
    CHECK(DeployBuildRefusal(DeployBuildIncomplete) == "The last build did not finish as a successful compilation.");
    CHECK(DeployBuildRefusal(DeployBuildGuiNotCompiled).find("programCompiledOk") != std::string::npos);
}

static void EvaluateRunTests() {
    using namespace sim;
    const SeenDialog d1{DlgD1, true, true, true}, d2{DlgD2, true, true, true}, d4{DlgD4, true, true, true};
    const SeenDialog send{DlgD3, true, true, true, true}, cancel{DlgD3, true, true, true, false};
    const SeenDialog d2Human{DlgD2, false, true, false}, d3Human{DlgD3, false, true, false}, d4Human{DlgD4, false, true, false};
    const SeenDialog otherHuman{DlgUnknown, false, true, false};
    auto facts = [](bool wasRunning, bool online, bool cancelOnline, std::vector<SeenDialog> seen, bool ok, int after) {
        RunFacts f;
        f.sends = true;
        f.wasRunning = wasRunning;
        f.cancelOnline = cancelOnline;
        f.expected = ExpectedSequence(true, wasRunning, true, online, cancelOnline);
        f.seen = seen;
        f.setRunOk = f.setRunSucceeded = ok;
        if (!ok) f.setRunSucceeded = true;                      // S_FALSE
        f.statusAfter = after;
        f.runAfterKnown = true;
        f.runAfter = after == 1;
        return f;
    };
    auto is = [](const RunVerdict& v, const char* result, int error, const char* performed, const char* program) {
        return std::string(v.result) == result && v.error == error && std::string(v.performed) == performed &&
               std::string(v.programState) == program;
    };
    // the full standard sequence from RUN and from HALT
    RunVerdict v = EvaluateRun(facts(true, true, false, {d1, send, d4, d2}, true, 1));
    CHECK(is(v, "ok", RunNoError, "standard", "new") && v.loadedNow && v.sent == 1 && !v.forgetDeploy && v.restarted);
    v = EvaluateRun(facts(false, true, false, {d1, send, d2}, true, 1));
    CHECK(is(v, "ok", RunNoError, "standard", "new") && v.loadedNow);
    // online + fail: success of the cancel is the unchanged state, S_OK from RUN and S_FALSE from HALT
    v = EvaluateRun(facts(true, true, true, {d1, cancel}, true, 1));
    CHECK(is(v, "failed", RunOnlineUnavailable, "none", "old") && !v.loadedNow && !v.forgetDeploy && v.sent == 0);
    v = EvaluateRun(facts(false, true, true, {d1, cancel}, false, 0));
    CHECK(is(v, "failed", RunOnlineUnavailable, "none", "old") && !v.loadedNow && !v.forgetDeploy);
    // the same sequence but another state afterwards
    v = EvaluateRun(facts(true, true, true, {d1, cancel}, false, 0));
    CHECK(is(v, "failed", RunUnverified, "unknown", "unknown") && v.forgetDeploy && v.sent == -1);
    v = EvaluateRun(facts(false, true, true, {d1, cancel}, true, 1));
    CHECK(is(v, "failed", RunUnverified, "unknown", "unknown") && v.forgetDeploy);
    // Cancel on D2 after the Bridge's sequence: loaded, PLC in HALT
    v = EvaluateRun(facts(true, true, false, {d1, send, d4, d2Human}, false, 0));
    CHECK(is(v, "cancelled", RunNoError, "standard", "new") && v.loadedNow && !v.forgetDeploy);
    // a person answers D3 or D4 differently, or D3 is not recognised
    RunFacts f = facts(true, true, false, {d1, d3Human}, true, 1);
    f.disarmed = true;
    v = EvaluateRun(f);
    CHECK(is(v, "cancelled", RunNoError, "unknown", "unknown") && v.forgetDeploy && !v.loadedNow);
    f = facts(true, true, false, {d1, send, d4Human}, true, 1);
    f.disarmed = true;
    v = EvaluateRun(f);
    CHECK(is(v, "cancelled", RunNoError, "unknown", "unknown") && v.forgetDeploy);
    f = facts(true, true, true, {d1, otherHuman}, true, 1);
    f.disarmed = f.deviated = true;
    v = EvaluateRun(f);
    CHECK(is(v, "cancelled", RunNoError, "unknown", "unknown") && v.forgetDeploy);
    // D3 expected but never shown (askrst=0 would leave only D1): never ok
    f = facts(true, true, false, {d1}, true, 1);
    f.askRestart = false;
    f.expected = ExpectedSequence(true, true, false, true, false);
    v = EvaluateRun(f);
    CHECK(is(v, "failed", RunUnverified, "unknown", "unknown") && !v.loadedNow && v.forgetDeploy);
    // askrst=0 with online changes, the whole sequence
    f = facts(true, true, false, {d1, send, d4}, true, 1);
    f.askRestart = false;
    f.expected = ExpectedSequence(true, true, false, true, false);
    v = EvaluateRun(f);
    CHECK(is(v, "ok", RunNoError, "standard", "new") && v.restarted && !v.d2Confirmed);
    // D1 never appeared
    v = EvaluateRun(facts(true, false, false, {}, true, 1));
    CHECK(is(v, "failed", RunNotSent, "none", "old") && !v.forgetDeploy);

    // 6.8 communicationLost: the facts recorded after forcing in X-5 (cs-force): D1, then the online change dialog and the
    // two error windows closed by a person, SetRun S_FALSE, connection status 2. Not "cancelled".
    f = facts(true, true, false, {d1, d3Human, otherHuman, otherHuman}, false, 2);
    f.disarmed = f.deviated = true;
    v = EvaluateRun(f);
    CHECK(is(v, "failed", RunCommunicationLost, "unknown", "unknown") && v.forgetDeploy && !v.loadedNow && v.sent == -1);
    v = EvaluateRun(facts(true, true, false, {d1, send, d4, d2}, true, -1));
    CHECK(is(v, "failed", RunCommunicationLost, "unknown", "unknown") && v.forgetDeploy && !v.loadedNow);
    v = EvaluateRun(facts(true, true, true, {d1, cancel}, true, 2));
    CHECK(is(v, "failed", RunCommunicationLost, "unknown", "unknown") && v.forgetDeploy);
    f = facts(true, false, false, {}, true, 2);
    f.sends = false;
    f.expected.clear();
    v = EvaluateRun(f);
    CHECK(is(v, "failed", RunCommunicationLost, "unknown", "unknown") && v.forgetDeploy && v.sent == 0);
    CHECK(CommunicationLost(2) && CommunicationLost(-1) && !CommunicationLost(0) && !CommunicationLost(1) && !CommunicationLost(-99));
    // a plain run of a loaded build
    f = RunFacts();
    f.wasRunning = true;
    f.setRunOk = f.setRunSucceeded = true;
    f.statusAfter = 1;
    f.runAfterKnown = f.runAfter = true;
    v = EvaluateRun(f);
    CHECK(is(v, "ok", RunNoError, "none", "old") && !v.forgetDeploy && !v.loadedNow && v.sent == 0);
}

static void OnlinePlcTests() {
    using namespace sim;
    auto value = [](const char* wusb) { return ReadOnlineChanges(ParsePlc(Plc("connection=3\r\nmosaicplc=1\r\n", wusb))); };
    CHECK(value("askrst=1\r\ngenrst=1\r\nonlinechngs=1\r\n") == 1);
    CHECK(value("onlinechngs=0\r\n") == 0);
    CHECK(value("askrst=1\r\n") == -1);
    CHECK(value("onlinechngs=2\r\n") == -1);
    CHECK(value("onlinechngs=\r\n") == -1);
    CHECK(value("onlinechngs=1\r\nonlinechngs=1\r\n") == -1);
    CHECK(ReadOnlineChanges(ParsePlc("onlinechngs=1\r\n")) == -1);
    CHECK(PhysicalDeployAllowed(0) && !PhysicalDeployAllowed(1) && !PhysicalDeployAllowed(-1));
}

// RT_STRING block: 16 counted UTF-16 strings, empty ones have length 0.
static std::vector<unsigned char> Block(const std::vector<std::wstring>& strings) {
    std::vector<unsigned char> b;
    for (int i = 0; i < 16; i++) {
        std::wstring s = i < (int)strings.size() ? strings[i] : L"";
        b.push_back((unsigned char)(s.size() & 0xff));
        b.push_back((unsigned char)(s.size() >> 8));
        for (wchar_t c : s) { b.push_back((unsigned char)(c & 0xff)); b.push_back((unsigned char)(c >> 8)); }
    }
    return b;
}

static void TextLoadTests() {
    using namespace sim;
    std::vector<unsigned char> b = Block({L"", L"ab", L"", L"příště"});
    std::wstring s;
    CHECK(StringFromBlock(b.data(), b.size(), 1201, s) && s == L"ab");          // 1201 % 16 == 1
    CHECK(StringFromBlock(b.data(), b.size(), 1203, s) && s == L"příště");
    CHECK(!StringFromBlock(b.data(), b.size(), 1200, s));                       // empty
    CHECK(!StringFromBlock(b.data(), b.size(), 1215, s));                       // empty, last
    CHECK(!StringFromBlock(b.data(), 10, 1203, s));                             // truncated inside the wanted string
    CHECK(!StringFromBlock(b.data(), 5, 1201, s));                              // length points behind the end
    CHECK(!StringFromBlock(b.data(), 1, 1201, s));
    CHECK(!StringFromBlock(nullptr, 0, 1201, s));

    // a language is used only when all texts are there
    const Language langs[] = {{"cs", 0x0005}, {"en", 0x0009}};
    for (int missing = 0; missing < TxCount; missing++) {
        std::vector<DialogTexts> r = LoadDialogTexts(langs, 2, [&](unsigned resId, unsigned short lang, std::wstring& out) {
            out = L"t";
            return !(lang == 0x0005 && resId == kTextResourceIds[missing]);
        });
        CHECK(r.size() == 1 && r[0].lang == "en");
    }
    std::vector<DialogTexts> none = LoadDialogTexts(langs, 2, [](unsigned, unsigned short, std::wstring& out) { out.clear(); return true; });
    CHECK(none.empty());
}

// The compile window "Překlad" as Mosaic 2026.1 lays it out (screen coordinates of the children, from a live build of Dum).
static std::vector<sim::LabelText> CompilerWindow(const wchar_t* code, const wchar_t* result) {
    return {{L"Storno", 640, 560, 583}, {L"", 450, 470, 480}, {L"Kód:", 455, 497, 510}, {code, 520, 497, 510},
            {L"bytů", 560, 497, 510}, {L"Chyby:", 660, 497, 510}, {L"0", 750, 497, 510}, {L"Hlášení:", 560, 497, 510},
            {L"0", 640, 497, 510}, {L"Celkem řádků:", 620, 477, 490}, {L"36648", 750, 477, 490}, {L"Přeloženo:", 455, 457, 470},
            {result, 520, 457, 470}, {L"Projekt:", 455, 437, 450}, {L"TAKT_DUM.PLC", 520, 437, 450}};
}

static void CompilerCodeTests() {
    using namespace sim;
    std::vector<CompilerTexts> x(2);
    x[0].lang = "cs"; x[0].t[CxCode] = L"Kód:"; x[0].t[CxDone] = L"Přeloženo:";
    x[0].t[CxNoErrorsWarnings] = L"Bez chyb, s varováními."; x[0].t[CxNoErrors] = L"Bez chyb.";
    x[1].lang = "en"; x[1].t[CxCode] = L"Code:"; x[1].t[CxDone] = L"Done:";
    x[1].t[CxNoErrorsWarnings] = L"No errors but warnings."; x[1].t[CxNoErrors] = L"No errors.";
    CHECK(CompilerCodeBytes(CompilerWindow(L"80250", L"Bez chyb."), x) == 80250);
    CHECK(CompilerCodeBytes(CompilerWindow(L"80250", L"Bez chyb, s varováními."), x) == 80250);
    CHECK(CompilerCodeBytes(CompilerWindow(L"71272", L""), x) == -1);             // running total, no result yet
    CHECK(CompilerCodeBytes(CompilerWindow(L"71272", L"S chybami."), x) == -1);   // failed compile
    CHECK(CompilerCodeBytes(CompilerWindow(L"", L"Bez chyb."), x) == -1);         // no number: not the "0" of another row
    CHECK(CompilerCodeBytes(CompilerWindow(L"8 0250", L"Bez chyb."), x) == -1);
    CHECK(CompilerCodeBytes({}, x) == -1);
    CHECK(CompilerCodeBytes(CompilerWindow(L"80250", L"Bez chyb."), {}) == -1);  // texts not loaded
    // English Mosaic: the Czech texts do not match, the English ones do; mixed languages do not count
    std::vector<LabelText> en = {{L"Code:", 455, 497, 510}, {L"890", 520, 497, 510}, {L"bytes", 560, 497, 510},
                                 {L"Done:", 455, 457, 470}, {L"No errors.", 520, 457, 470}};
    CHECK(CompilerCodeBytes(en, x) == 890);
    en[0].text = L"Kód:";
    CHECK(CompilerCodeBytes(en, x) == -1);

    // full build: the finished window waits for OK (also after a failed compile), never while it still compiles
    x[0].t[CxWithErrors] = L"S chybami."; x[0].t[CxOk] = L"OK";
    x[1].t[CxWithErrors] = L"With errors."; x[1].t[CxOk] = L"OK";
    CHECK(CompilerWaitsForOk(CompilerWindow(L"80250", L"Bez chyb."), L"OK", x));
    CHECK(CompilerWaitsForOk(CompilerWindow(L"80250", L"Bez chyb, s varováními."), L"&OK", x));
    CHECK(CompilerWaitsForOk(CompilerWindow(L"71272", L"S chybami."), L"OK", x));
    CHECK(!CompilerWaitsForOk(CompilerWindow(L"71272", L""), L"Storno", x));        // running
    CHECK(!CompilerWaitsForOk(CompilerWindow(L"71272", L""), L"OK", x));            // no result yet
    CHECK(!CompilerWaitsForOk(CompilerWindow(L"80250", L"Bez chyb."), L"Storno", x)); // result shown, button not OK yet
    CHECK(!CompilerWaitsForOk(CompilerWindow(L"80250", L"Bez chyb."), L"OK", {}));
    CHECK(!CompilerWaitsForOk({}, L"OK", x));
    std::vector<LabelText> enDone = {{L"Done:", 455, 457, 470}, {L"With errors.", 520, 457, 470}};
    CHECK(CompilerWaitsForOk(enDone, L"OK", x));
    enDone[0].text = L"Přeloženo:";                                                  // mixed languages do not count
    CHECK(!CompilerWaitsForOk(enDone, L"OK", x));
}

static void MosaicTextTests(HMODULE h) {
    using namespace sim;
    std::vector<DialogTexts> loaded = LoadDialogTexts(h), expected = Texts();
    CHECK(loaded.size() == 2);
    for (size_t l = 0; l < loaded.size() && l < expected.size(); l++) {
        CHECK(loaded[l].lang == expected[l].lang);
        for (int i = 0; i < TxCount; i++) {
            bool same = loaded[l].t[i] == expected[l].t[i];
            if (!same) printf("  resource %u (%s) differs\n", kTextResourceIds[i], loaded[l].lang.c_str());
            CHECK(same);
        }
    }
    std::vector<CompilerTexts> compiler = LoadCompilerTexts(h);
    CHECK(compiler.size() == 2);
    if (compiler.size() == 2) {
        CHECK(compiler[0].t[CxCode] == L"Kód:" && compiler[0].t[CxDone] == L"Přeloženo:");
        CHECK(compiler[0].t[CxNoErrorsWarnings] == L"Bez chyb, s varováními." && compiler[0].t[CxNoErrors] == L"Bez chyb.");
        CHECK(compiler[1].t[CxCode] == L"Code:" && compiler[1].t[CxDone] == L"Done:");
        CHECK(compiler[1].t[CxNoErrorsWarnings] == L"No errors but warnings." && compiler[1].t[CxNoErrors] == L"No errors.");
        CHECK(compiler[0].t[CxWithErrors] == L"S chybami." && compiler[1].t[CxWithErrors] == L"With errors.");
        CHECK(compiler[0].t[CxOk] == L"OK" && compiler[1].t[CxOk] == L"OK");
    }
    // German has no text 16800, Japanese is not in the image at all: neither is loaded, no fallback to another language
    const Language others[] = {{"de", 0x0007}, {"ja", 0x0011}};
    CHECK(LoadDialogTexts(h, others, 2).empty());
    std::wstring s;
    CHECK(!ReadStringResource(h, 16800, 0x0007, s));
    CHECK(!ReadStringResource(h, 1208, 0x0011, s));
}

// "  3 id=  193 type=0x0100 state=0x0000 sub=0 dfm=Control_CommunicationOnOff text=''" (two spaces per level)
static std::vector<sim::RtItem> ReadDump(const char* path) {
    std::vector<sim::RtItem> top;
    FILE* f = nullptr;
    if (fopen_s(&f, path, "rb") || !f) return top;
    char line[1024];
    std::vector<std::vector<sim::RtItem>*> levels{&top};
    while (fgets(line, sizeof(line), f)) {
        int spaces = 0;
        while (line[spaces] == ' ') spaces++;
        int index; unsigned id, type, state; int sub;
        if (sscanf_s(line, " %d id= %u type=0x%x state=0x%x sub=%d", &index, &id, &type, &state, &sub) != 5) continue;
        // the position column is right-aligned in two characters
        int level = (spaces - (index < 10 ? 1 : 0)) / 2;
        if (level < 0 || level >= (int)levels.size()) continue;
        levels.resize(level + 1);
        sim::RtItem it;
        it.id = id;
        it.separator = (type & 0x0800) != 0;
        it.hasSubmenu = sub != 0;
        levels[level]->push_back(it);
        if (sub) levels.push_back(&levels[level]->back().children);
    }
    fclose(f);
    return top;
}

// IECMan.dll next to Mosaic.exe, loaded as data
static void IecManTextTests(const std::string& mosaic) {
    using namespace sim;
    std::string path = mosaic.substr(0, mosaic.find_last_of("\\/") + 1) + "IECMan.dll";
    HMODULE h = LoadLibraryExA(path.c_str(), nullptr, LOAD_LIBRARY_AS_DATAFILE);
    CHECK(h != nullptr);
    if (!h) return;
    std::vector<OnlineTexts> loaded = LoadOnlineTexts(h), expected = Online();
    CHECK(loaded.size() == 2);
    for (size_t l = 0; l < loaded.size() && l < expected.size(); l++) {
        CHECK(loaded[l].lang == expected[l].lang);
        for (int i = 0; i < OxCount; i++) {
            bool same = loaded[l].t[i] == expected[l].t[i];
            if (!same) printf("  IECMan resource %u (%s) differs\n", kOnlineTextResourceIds[i], loaded[l].lang.c_str());
            CHECK(same);
        }
    }
    FreeLibrary(h);
}

static void MenuTests(const char* dump, const char* mosaic) {
    using namespace sim;
    if (!mosaic) { printf("menu test skipped: no Mosaic.exe given\n"); return; }
    IecManTextTests(mosaic);
    HMODULE h = LoadLibraryExA(mosaic, nullptr, LOAD_LIBRARY_AS_DATAFILE);
    CHECK(h != nullptr);
    if (!h) return;
    MosaicTextTests(h);
    HRSRC res = FindResourceW(h, L"TMAINFORM", MAKEINTRESOURCEW(10) /* RT_RCDATA */);
    HGLOBAL mem = res ? LoadResource(h, res) : nullptr;
    const unsigned char* data = mem ? (const unsigned char*)LockResource(mem) : nullptr;
    DWORD size = res ? SizeofResource(h, res) : 0;
    std::vector<DfmItem> dfm;
    CHECK(data && ParseDfmMenu(data, size, dfm));
    // truncated or damaged resources are rejected, never partially used
    std::vector<DfmItem> junk;
    CHECK(!ParseDfmMenu(data, size / 3, junk));
    CHECK(!ParseDfmMenu((const unsigned char*)"abcdefgh", 8, junk));
    std::vector<RtItem> top = ReadDump(dump);
    CHECK(top.size() >= 8);
    std::vector<std::string> fileReq{"File_SaveAs", "File_SaveAll", "File_CloseProject"};
    std::vector<std::string> ctlReq{"Control_Halt", "Control_Run", "Control_CommunicationOnOff"};
    unsigned id = 0;
    std::string err;
    bool a = ResolveMenuCommand(dfm, top, "PrjMngrMnu", "FileMenu", fileReq, "File_SaveAll", id, err);
    if (!a) printf("  %s\n", err.c_str());
    CHECK(a && id == 45);                 // the live ids of the recorded menu
    bool b = ResolveMenuCommand(dfm, top, "PrjMngrMnu", "ControlMenu", ctlReq, "Control_CommunicationOnOff", id, err);
    if (!b) printf("  %s\n", err.c_str());
    CHECK(b && id == 193);
    // "Přeložit vše" for build.start mode full (0.6.7): first item of Program, before "Přeložit" (171)
    std::vector<std::string> progReq{"Program_BuildAll", "Program_Compile", "Program_SendCode"};
    bool c = ResolveMenuCommand(dfm, top, "PrjMngrMnu", "ProgramMenu", progReq, "Program_BuildAll", id, err);
    if (!c) printf("  %s\n", err.c_str());
    CHECK(c && id == 170);
    for (int shift = -3; shift <= 3; shift++) {
        if (!shift) continue;
        std::vector<RtItem> t = top;
        t[0].id = (unsigned)((int)t[0].id - shift);
        CHECK(!ResolveMenuCommand(dfm, t, "PrjMngrMnu", "ProgramMenu", progReq, "Program_BuildAll", id, err));
    }
    // a wrong offset (all ids shifted) must never resolve to a neighbouring command such as Run
    for (int shift = -3; shift <= 3; shift++) {
        if (!shift) continue;
        std::vector<RtItem> t = top;
        t[0].id = (unsigned)((int)t[0].id - shift);      // the offset is derived from the first top-level item
        CHECK(!ResolveMenuCommand(dfm, t, "PrjMngrMnu", "ControlMenu", ctlReq, "Control_CommunicationOnOff", id, err));
    }
    auto control = [](std::vector<RtItem>& t) -> RtItem* { for (auto& x : t) if (x.id == 189) return &x; return nullptr; };
    {   // a required neighbour is missing
        std::vector<RtItem> t = top;
        RtItem* c = control(t);
        CHECK(c != nullptr);
        if (c) {
            c->children.erase(c->children.begin() + 1);
            CHECK(!ResolveMenuCommand(dfm, t, "PrjMngrMnu", "ControlMenu", ctlReq, "Control_CommunicationOnOff", id, err));
        }
    }
    {   // the target became a separator
        std::vector<RtItem> t = top;
        if (RtItem* c = control(t)) {
            for (auto& x : c->children) if (x.id == 193) x.separator = true;
            CHECK(!ResolveMenuCommand(dfm, t, "PrjMngrMnu", "ControlMenu", ctlReq, "Control_CommunicationOnOff", id, err));
        }
    }
    {   // a command of another menu appears in the submenu
        std::vector<RtItem> t = top;
        if (RtItem* c = control(t)) {
            RtItem foreign; foreign.id = 45;
            c->children.push_back(foreign);
            CHECK(!ResolveMenuCommand(dfm, t, "PrjMngrMnu", "ControlMenu", ctlReq, "Control_CommunicationOnOff", id, err));
        }
    }
    FreeLibrary(h);
}

// project_logic.h: IO configuration mode of project.open / project.select
static void ProjectTests() {
    using namespace prj;
    std::string ioc = "[project]\r\nVersion=\"xPRO\"\r\n[/project]\r\n\r\n[ioconfig]\r\niocfg=1\r\n[/ioconfig]\r\n";
    CHECK(IoCfgOfPlc(ioc) == 1);
    CHECK(IoCfgOfPlc("[ioconfig]\niocfg=0\n[/ioconfig]\n") == 0);
    CHECK(IoCfgOfPlc("[project]\r\n[/project]\r\n") == 0);                    // no section: SelectPlc
    CHECK(IoCfgOfPlc("") == 0);
    CHECK(IoCfgOfPlc("[IOCONFIG]\r\n IocFg = 2 \r\n") == 1);                   // case, spaces, non-zero
    CHECK(IoCfgOfPlc("[ioconfig]\r\niocfg=yes\r\n") == 0);                     // not an integer
    CHECK(IoCfgOfPlc("[ioconfig]\r\niocfg=1\r\niocfg=0\r\n") == 1);            // the first counts
    CHECK(IoCfgOfPlc("[x]\r\niocfg=1\r\n[/x]\r\n") == 0);                       // other section
    CHECK(IoCfgOfPlc("[ioconfig]\r\n[/ioconfig]\r\n[plcwusb]\r\niocfg=1\r\n") == 0);
    CHECK(IoCfgOfPlc("[plcwusb]\r\nverifyiocfg=1\r\n[/plcwusb]\r\n") == 0);
    std::string nul = ioc;
    nul.push_back('\0');
    CHECK(IoCfgOfPlc(nul) == -1);

    std::string mpr = "[ProjectGroup]\r\nProject1\\Project1.plc\r\n*Project1Takt\\Project1Takt.plc\r\nExportPilot\\ExportPilot.plc\r\n";
    CHECK(PlcOfGroupProject(mpr, "Project1Takt") == "Project1Takt\\Project1Takt.plc");
    CHECK(PlcOfGroupProject(mpr, "project1") == "Project1\\Project1.plc");
    CHECK(PlcOfGroupProject(mpr, "") == "Project1Takt\\Project1Takt.plc");     // the active project
    CHECK(PlcOfGroupProject(mpr, "Project").empty());
    CHECK(PlcOfGroupProject("[ProjectGroup]\nA\\A.plc\n", "").empty());       // no active project
    CHECK(PlcOfGroupProject("[Other]\r\nA\\A.plc\r\n", "A").empty());
    CHECK(PlcOfGroupProject("[ProjectGroup]\r\n* B/B.PLC \r\n", "b") == "B/B.PLC");

    CHECK(RequiredMode(1, 0) == 1 && RequiredMode(0, 0) == 0 && RequiredMode(0, 1) == 1);
    CHECK(std::string(ModeJson(1)) == "ioConfigurator" && std::string(ModeJson(0)) == "selectPlc" && *ModeJson(-1) == 0);
    std::string m = IoConfigConflictMessage("Takt_dum", 1, 0);
    CHECK(m.find("Takt_dum") != std::string::npos && m.find("in the mode SelectPlc") != std::string::npos &&
          m.find("maintained by IoConfigurator while SelectPlc is active.") != std::string::npos &&
          m.find("Open - Project/Project group") != std::string::npos);
    m = IoConfigConflictMessage("P", 0, 1);
    CHECK(m.find("in the mode IOConfigurator") != std::string::npos &&
          m.find("maintained by SelectPlc while IoConfigurator is active.") != std::string::npos);
    m = OpenFailedMessage("P", "0x80004005", 1);
    CHECK(m.find("SetCurProject 0x80004005") != std::string::npos && m.find("iocfg=1") != std::string::npos);
    CHECK(OpenFailedMessage("P", "0x80004005", -1).find("iocfg") == std::string::npos);
}

// X-6: D5 "program names verification" (TMxPlcCheckProgNames), seen live after D1 when the PLC runs a program of
// another name. Its two names are TLabels and not part of the description.
static sim::DialogDesc D5(const sim::DialogTexts& x, bool action = false) {
    using namespace sim;
    DialogDesc d;
    d.cls = L"TMxPlcCheckProgNames";
    d.caption = x.t[TxD5Caption];
    d.buttons = {{x.t[TxNo], 340, 230}, {x.t[TxYes], 180, 230}};     // EnumChildWindows order
    d.checks = {{x.t[TxDontShow], 20, 200}};
    d.staticTexts = {x.t[action ? TxD5Action : TxD5Program]};
    return d;
}

static void NameCheckTests() {
    using namespace sim;
    const std::vector<DialogTexts> texts = Texts();
    auto id = [&](const DialogDesc& d) { return ClassifyDialog(d, texts).id; };
    for (int l = 0; l < 2; l++) {
        const DialogTexts& x = texts[l];
        const DialogTexts& other = texts[1 - l];
        DialogMatch m = ClassifyDialog(D5(x), texts);
        CHECK(m.id == DlgD5 && m.lang == l);
        CHECK(id(D5(x, true)) == DlgD5);
        CHECK(std::string(NameCheckReason(D5(x), x)) == "programNameMismatch");
        CHECK(std::string(NameCheckReason(D5(x, true), x)) == "actionNameMismatch");
        DialogDesc d = D5(x); d.staticTexts.clear();
        CHECK(id(d) == DlgUnknown && NameCheckReason(d, x) == nullptr);
        d = D5(x); d.staticTexts = {L"Pokračovat?"};
        CHECK(id(d) == DlgUnknown);
        d = D5(x); d.staticTexts.push_back(x.t[TxD5Action]);
        CHECK(id(d) == DlgUnknown);
        d = D5(x); d.staticTexts = {other.t[TxD5Program]};                  // mixed languages
        CHECK(id(d) == DlgUnknown);
        d = D5(x); d.checks.clear();
        CHECK(id(d) == DlgUnknown);
        d = D5(x); d.checks.push_back({x.t[TxDontShow], 1, 1});
        CHECK(id(d) == DlgUnknown);
        d = D5(x); d.buttons.push_back({x.t[TxCancel], 500, 230});
        CHECK(id(d) == DlgUnknown);
        d = D5(x); d.buttons = {{x.t[TxNo], 180, 230}, {x.t[TxYes], 340, 230}};   // other visual order
        CHECK(id(d) == DlgUnknown);
        d = D5(x); d.caption = x.t[TxD1Caption];
        CHECK(id(d) == DlgUnknown);
        d = D5(x); d.cls = L"TMessageForm";
        CHECK(id(d) == DlgUnknown);
        d = D5(x); d.panels = {L"x"};
        CHECK(id(d) == DlgUnknown);
        d = D5(x); d.statics = {x.t[TxD5Program]};
        CHECK(id(d) == DlgUnknown);
        // D1 and D2 stay what they were
        CHECK(id(D1(x)) == DlgD1 && id(D2(x)) == DlgD2);
        // the only button: No by default, Yes only with ifProgramNameDiffers=replace
        CHECK(std::wstring(ButtonFor(x, DlgD5, Cold)) == x.t[TxNo]);
        CHECK(std::wstring(ButtonFor(x, DlgD5, Cold, true)) == x.t[TxYes]);
        CHECK(std::wstring(ButtonFor(x, DlgD1, Cold, false)) == x.t[TxYes]);
    }
    CHECK(std::wstring(ButtonFor(texts[0], DlgD5, Warm)) == L"&Ne");
    CHECK(std::string(DialogName(DlgD5)) == "D5");

    // D5 joins the sequence only right after the Bridge's own D1, once
    using Seq = std::vector<DialogId>;
    Seq e = ExpectedSequence(true, true, true);                              // D1, D2
    CHECK(AcceptNameCheck(e, 1, false) && (e == Seq{DlgD1, DlgD5}));
    CHECK(!AcceptNameCheck(e, 1, false));                                    // a second D5
    e = ExpectedSequence(true, true, true);
    CHECK(AcceptNameCheck(e, 1, true) && (e == Seq{DlgD1, DlgD5, DlgD2}));
    e = ExpectedSequence(true, true, true, true, false);                     // D1, D3, D4, D2
    CHECK(AcceptNameCheck(e, 1, true) && (e == Seq{DlgD1, DlgD5, DlgD3, DlgD4, DlgD2}));
    e = ExpectedSequence(true, true, true, true, true);                      // D1, D3 (online + fail)
    CHECK(AcceptNameCheck(e, 1, false) && (e == Seq{DlgD1, DlgD5}));
    e = ExpectedSequence(true, true, true);
    CHECK(!AcceptNameCheck(e, 0, true) && (e == Seq{DlgD1, DlgD2}));        // before D1 was confirmed
    CHECK(!AcceptNameCheck(e, 2, true));                                     // after the restart question
    e = ExpectedSequence(false, false, true);                                // a plain run: D2 only
    CHECK(!AcceptNameCheck(e, 1, true));
    e.clear();
    CHECK(!AcceptNameCheck(e, 1, true));

    // phases
    auto phase = [](const Seq& s, size_t next, int dlg, bool replace) {
        const char* p = PhaseAfterConfirm(s, next, dlg, false, replace);
        return std::string(p ? p : "-");
    };
    CHECK(phase(Seq{DlgD1, DlgD5}, 2, DlgD5, false) == "-");
    CHECK(phase(Seq{DlgD1, DlgD5, DlgD2}, 2, DlgD5, true) == "transferring");
    CHECK(phase(Seq{DlgD1, DlgD5, DlgD3, DlgD4, DlgD2}, 2, DlgD5, true) == "onlineDecision");

    // evaluation from recorded facts
    const SeenDialog d1{DlgD1, true, true, true}, d2{DlgD2, true, true, true};
    const SeenDialog no{DlgD5, true, true, true, false, false, true}, yes{DlgD5, true, true, true};
    const SeenDialog human{DlgD5, false, true, false}, cancel{DlgD3, true, true, true, false};
    auto facts = [](bool wasRunning, Seq expected, std::vector<SeenDialog> seen, int after, bool cancelOnline = false) {
        RunFacts f;
        f.sends = true;
        f.wasRunning = wasRunning;
        f.cancelOnline = cancelOnline;
        f.expected = expected;
        f.seen = seen;
        f.setRunOk = f.setRunSucceeded = true;
        f.statusAfter = after;
        f.runAfterKnown = true;
        f.runAfter = after == 1;
        return f;
    };
    auto is = [](const RunVerdict& v, const char* result, int error, const char* performed, const char* program) {
        return std::string(v.result) == result && v.error == error && std::string(v.performed) == performed &&
               std::string(v.programState) == program;
    };
    CHECK(NameCheckDeclined({d1, no}) && !NameCheckDeclined({d1, yes}) && !NameCheckDeclined({d1, human}));
    // the Bridge's "No" from RUN (seen live: SetRun S_OK, RUN stays) and from HALT
    RunVerdict v = EvaluateRun(facts(true, {DlgD1, DlgD5}, {d1, no}, 1));
    CHECK(is(v, "failed", RunProgramNameMismatch, "none", "old") && v.sent == 0 && !v.loadedNow && !v.forgetDeploy);
    v = EvaluateRun(facts(false, {DlgD1, DlgD5}, {d1, no}, 0));
    CHECK(is(v, "failed", RunProgramNameMismatch, "none", "old") && !v.loadedNow);
    // "No", but the state changed: nothing is claimed, the record of the loaded program goes
    v = EvaluateRun(facts(true, {DlgD1, DlgD5}, {d1, no}, 0));
    CHECK(is(v, "failed", RunUnverified, "unknown", "unknown") && !v.loadedNow && v.forgetDeploy);
    // "No" after a deviation is never ProgramNameMismatch
    RunFacts dev = facts(true, {DlgD1, DlgD5}, {d1, no}, 1);
    dev.deviated = dev.disarmed = true;
    v = EvaluateRun(dev);
    CHECK(v.error != RunProgramNameMismatch && !v.loadedNow);
    // replace: Yes, then the usual sequence
    v = EvaluateRun(facts(true, {DlgD1, DlgD5, DlgD2}, {d1, yes, d2}, 1));
    CHECK(is(v, "ok", RunNoError, "standard", "new") && v.loadedNow && v.sent == 1);
    // replace with online + fail: Yes, then the Bridge's own Cancel in D3
    v = EvaluateRun(facts(true, {DlgD1, DlgD5, DlgD3}, {d1, yes, cancel}, 1, true));
    CHECK(is(v, "failed", RunOnlineUnavailable, "none", "old") && !v.loadedNow);
    // D5 answered by a person: cancelled, program unknown
    v = EvaluateRun(facts(true, {DlgD1, DlgD5}, {d1, human}, 1));
    CHECK(is(v, "cancelled", RunNoError, "unknown", "unknown") && !v.loadedNow && v.forgetDeploy);
    // D5 that the Bridge did not accept (old behaviour, a person answered Yes and the restart question): never loaded
    v = EvaluateRun(facts(true, {DlgD1, DlgD2}, {d1, SeenDialog{DlgUnknown, false, true, false}, SeenDialog{DlgD2, false, true, false}}, 1));
    CHECK(!v.loadedNow && std::string(v.result) != "ok");
}

static void TextTests() {
    CHECK(Tr("The project {0} is not in the group.", {"{0}x"}) == "The project {0}x is not in the group.");
    CHECK(Tr("expected must be an object {groupPath, projectName}.") == "expected must be an object {groupPath, projectName}.");
    i18n::Czech() = true;
    CHECK(Tr("The project {0} is not in the group.", {"P"}) == "Projekt P ve skupině není.");
    CHECK(Tr("not translated {0}", {"P"}) == "not translated P");
    i18n::Czech() = false;
    CHECK(i18n::ChooseCzech("cs", "en", 0x0409) && !i18n::ChooseCzech("en", "cs", 0x0405));
    CHECK(i18n::ChooseCzech("", "cs", 0x0409) && !i18n::ChooseCzech("de", "en", 0x0405));
    CHECK(i18n::ChooseCzech("", "", 0x0405) && i18n::ChooseCzech("", "de", 0x041B) && !i18n::ChooseCzech("", "", 0x0407));
}

// project_logic.h: compiled sources kept by Mosaic
static void MasTests() {
    using namespace prj;
    CHECK(IsMasOf(L"CAS$16.MAS", L"CAS"));
    CHECK(IsMasOf(L"SVETLA_TABULKA$28.MAS", L"SVETLA_TABULKA"));
    CHECK(!IsMasOf(L"SVETLA_TABULKA$28.MAS", L"SVETLA"));
    CHECK(!IsMasOf(L"APP.PUBLIC$4.MAS", L"APP"));
    CHECK(!IsMasOf(L"CAS$.MAS", L"CAS"));
    CHECK(!IsMasOf(L"CAS$1A.MAS", L"CAS"));
    CHECK(!IsMasOf(L"CAS$16.MAP", L"CAS"));
    CHECK(!IsMasOf(L"$16.MAS", L""));
    std::string xpro = "; Generated by takt 1.0.0.0 from src\\a.takt\r\nP 0\r\n LD 18\r\nE 0\r\n", end = "#srcfile ''\r\n", nl = "\r\n";
    std::string changed = xpro;
    changed.replace(changed.find("18"), 2, "19");
    CHECK(MasState(nl + xpro + end, xpro) == Mas::Current);
    CHECK(MasState(nl + changed + end, xpro) == Mas::Stale);
    CHECK(MasState(nl + xpro + " LD 1\r\n" + end, xpro) == Mas::Stale);          // the older program was longer
    CHECK(MasState(nl + kTaktSourceComment + end, xpro) == Mas::Stale);          // now the first source
    CHECK(MasState(nl + xpro + end, kTaktSourceComment) == Mas::Stale);          // no longer the first source
    CHECK(MasState(nl + kTaktSourceComment + end, kTaktSourceComment) == Mas::Current);
    CHECK(MasState(nl + "#srcfile 'A.MCF'\r\n", xpro) == Mas::Other);
    CHECK(MasState("", xpro) == Mas::Other);
}

int main(int argc, char** argv) {
    TextTests();
    ProjectTests();
    MasTests();
    PlcTests();
    EthernetTargetTests();
    DialogTests();
    SentAsVerifiedTests();
    OnlinePlcTests();
    OnlineDialogTests();
    OnlineSequenceTests();
    DeployBuildTests();
    EvaluateRunTests();
    NameCheckTests();
    TextLoadTests();
    CompilerCodeTests();
    MenuTests(argc > 1 ? argv[1] : "tests\\data\\menu-2026.1.txt", argc > 2 ? argv[2] : nullptr);
    printf("sim_logic tests: %d passed, %d failed\n", g_passed, g_failed);
    return g_failed ? 1 : 0;
}
