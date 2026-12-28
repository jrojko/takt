// project_logic.h - pure decision logic of project.open / project.select around the IO configuration mode, without
// Mosaic and without COM. Everything here is unit tested by tests\sim_logic_tests.cpp (build.cmd runs it).
//
// Mosaic keeps one IO configuration mode per process: IOConfigurator or SelectPlc. A project states its tool in
// <project>.PLC, [ioconfig] iocfg=1 (IOConfigurator); a missing key means SelectPlc. TMainForm::DoOpenProject refuses a
// project of the other mode with the MessageBox "Cannot open project" ("Trying to open project maintained by
// IoConfigurator while SelectPlc is active." or the opposite) and closes the group. Only the GUI open paths switch the
// mode first (TMainForm::PrepareIoConfig); IMxControlPrjMngr::SetCurProject does not.
#pragma once
#include "i18n.h"
#include <string>

namespace prj {

inline std::string Trim(const std::string& s) {
    size_t a = s.find_first_not_of(" \t\r\n"), b = s.find_last_not_of(" \t\r\n");
    return a == std::string::npos ? std::string() : s.substr(a, b - a + 1);
}
inline std::string Lower(std::string s) {
    for (char& c : s) if (c >= 'A' && c <= 'Z') c = (char)(c - 'A' + 'a');
    return s;
}

// IO configuration tool of a project from the bytes of its .PLC: 1 IOConfigurator, 0 SelectPlc (also when the key or the
// section is missing, as Mosaic reads it), -1 not a readable ANSI text. The first [ioconfig] iocfg counts; the value is
// an integer, non-zero meaning IOConfigurator (Delphi TIniFile.ReadBool); a value that is not an integer counts as 0.
inline int IoCfgOfPlc(const std::string& bytes) {
    if (bytes.find('\0') != std::string::npos) return -1;
    bool inSection = false;
    size_t pos = 0;
    while (pos <= bytes.size()) {
        size_t nl = bytes.find('\n', pos);
        std::string line = Trim(bytes.substr(pos, nl == std::string::npos ? std::string::npos : nl - pos));
        pos = nl == std::string::npos ? bytes.size() + 1 : nl + 1;
        if (line.empty()) continue;
        if (line[0] == '[') { inSection = Lower(line) == "[ioconfig]"; continue; }
        if (!inSection) continue;
        size_t eq = line.find('=');
        if (eq == std::string::npos || Lower(Trim(line.substr(0, eq))) != "iocfg") continue;
        std::string v = Trim(line.substr(eq + 1));
        if (v.empty()) return 0;
        size_t i = (v[0] == '-' || v[0] == '+') ? 1 : 0;
        if (i == v.size()) return 0;
        bool nonZero = false;
        for (; i < v.size(); i++) {
            if (v[i] < '0' || v[i] > '9') return 0;
            if (v[i] != '0') nonZero = true;
        }
        return nonZero ? 1 : 0;
    }
    return 0;
}

// Relative .PLC path of a project of a group file (.mpr): the lines after [ProjectGroup], "*" marks the active project.
// The project name is the file name of the .PLC without extension (as IXproProjectManager::GetNameIx sees it),
// compared without regard to ASCII case. An empty name selects the active project. Returns "" when not found.
inline std::string PlcOfGroupProject(const std::string& mpr, const std::string& projectName) {
    bool inGroup = false;
    std::string want = Lower(projectName);
    size_t pos = 0;
    while (pos <= mpr.size()) {
        size_t nl = mpr.find('\n', pos);
        std::string line = Trim(mpr.substr(pos, nl == std::string::npos ? std::string::npos : nl - pos));
        pos = nl == std::string::npos ? mpr.size() + 1 : nl + 1;
        if (line.empty()) continue;
        if (line[0] == '[') { inGroup = Lower(line) == "[projectgroup]"; continue; }
        if (!inGroup) continue;
        bool active = line[0] == '*';
        std::string rel = Trim(active ? line.substr(1) : line);
        if (rel.empty()) continue;
        if (want.empty()) { if (active) return rel; continue; }
        size_t slash = rel.find_last_of("\\/");
        std::string file = slash == std::string::npos ? rel : rel.substr(slash + 1);
        size_t dot = file.find_last_of('.');
        if (dot != std::string::npos) file = file.substr(0, dot);
        if (Lower(file) == want) return rel;
    }
    return std::string();
}

inline const char* ModeName(int iocfg) { return iocfg == 1 ? "IOConfigurator" : "SelectPlc"; }
inline const char* ModeJson(int mode) { return mode == 1 ? "ioConfigurator" : mode == 0 ? "selectPlc" : ""; }

// The mode the project needs. Mosaic treats every project as IOConfigurator when its "SelectPlc not available" flag is
// set (forceIoCfg = 1).
inline int RequiredMode(int iocfg, int forceIoCfg) { return forceIoCfg == 1 ? 1 : iocfg; }

// Recommended step, the same for both directions. Dialog titles are quoted verbatim (cs, en) from TSelectProjectDlg.
inline std::string IoConfigAdvice() {
    return Tr("Open this project once by hand in this Mosaic instance (window \"Open - Project/Project group\"); Mosaic then switches the mode and the next project open succeeds.");
}

// project.open / project.select refused before any COM call (mode known, mismatch). Texts are UTF-8.
inline std::string IoConfigConflictMessage(const std::string& projectU8, int iocfg, int mode) {
    std::string need = ModeName(iocfg), have = ModeName(mode);
    return Tr("The project {0} is maintained by {1} ([ioconfig] iocfg={2} in the .PLC), but this Mosaic instance is in the mode {3}. Mosaic does not switch the mode through COM and would refuse the project with the message \"Cannot open project\" (\"Trying to open project maintained by {4} is active.\"). {5}", {projectU8, need, (iocfg == 1 ? "1" : Tr("0 or missing")), have, (iocfg == 1 ? "IoConfigurator while SelectPlc" : "SelectPlc while IoConfigurator"), IoConfigAdvice()});
}

// SetCurProject failed and no project is open; the mode was not known before (image not qualified) or did not seem
// to conflict. iocfg < 0: the .PLC could not be read.
inline std::string OpenFailedMessage(const std::string& projectU8, const std::string& hr, int iocfg) {
    std::string m = Tr("Mosaic did not open the project {0} (SetCurProject {1}).", {projectU8, hr});
    if (iocfg >= 0)
        m += Tr(" The project is maintained by {0} ([ioconfig] iocfg={1}). If Mosaic reported \"Cannot open project\" (\"Trying to open project maintained by ...\"), the instance is in the opposite IO configuration mode. {2}", {ModeName(iocfg), (iocfg == 1 ? "1" : Tr("0 or missing")), IoConfigAdvice()});
    return m;
}

// Compiled sources that Mosaic keeps in Sysgen (<STEM>$<number>.mas). A standard build compiles a source again only when
// the time of the file or of its .mas has changed; otherwise it asks for the text through CompileString, but links the
// kept .mas (measured in Mosaic 2026.1). The xPRO of all .takt sources belongs to the first one, so it changes also when that
// file did not.
static constexpr const char* kTaktSourceComment = "; Takt project source\r\n";

// Is <file> the .mas of the source <stem> (both without a folder, upper case)?
inline bool IsMasOf(const std::wstring& file, const std::wstring& stem) {
    static const std::wstring ext = L".MAS";
    if (stem.empty() || file.size() < stem.size() + 2 + ext.size() || file.compare(0, stem.size(), stem) != 0 || file[stem.size()] != L'$' ||
        file.compare(file.size() - ext.size(), ext.size(), ext) != 0) return false;
    for (size_t i = stem.size() + 1; i < file.size() - ext.size(); i++) if (file[i] < L'0' || file[i] > L'9') return false;
    return true;
}
enum class Mas { Other, Current, Stale };
// Other: not made from a .takt source (a source of another type with the same name), Current: it has this xPRO.
// Mosaic puts an empty line before the text and a #srcfile line after it.
inline Mas MasState(const std::string& mas, const std::string& xpro) {
    auto at = [&](const std::string& text) { return mas.compare(0, 2, "\r\n") == 0 && mas.compare(2, text.size(), text) == 0; };
    if (at(xpro) && mas.compare(2 + xpro.size(), 9, "#srcfile ") == 0) return Mas::Current;
    return at("; Generated by takt ") || at(kTaktSourceComment) ? Mas::Stale : Mas::Other;
}

}  // namespace prj
