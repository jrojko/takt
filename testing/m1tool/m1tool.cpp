// m1tool.exe - test hook of the TaktAutomation tests. Not product code.
//   m1tool exit <code>                         exit immediately with <code> (criterion 1.7: "exit 0" hook)
//   m1tool sleep <ms> [--child]                sleep; with --child first start a child "m1tool sleep <ms>" (1.4)
//   m1tool gen --input <f> --template <f> --output <f>
//        Generator for 1.3 (stand-in for Takt). Reads the input file:
//          a line starting with ERROR  -> writes a JSON result (MOSAIC_HOOK_RESULT) with an error diagnostic pointing
//                                         to that line of the input file, exit 1, output untouched;
//          a line starting with STERR  -> writes the template with an ST error ("sum := ;"), exit 0;
//          otherwise                   -> writes the template with a header comment "(* m1tool gen seq=<SEQ> *)",
//                                         exit 0. SEQ comes from a line "SEQ=<n>" of the input.
//        The output is written to a temp file and renamed (new mtime, like a typical generator).
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <string>
#include <vector>

static bool ReadAll(const char* p, std::string& out) {
    FILE* f = nullptr;
    if (fopen_s(&f, p, "rb") || !f) return false;
    char b[8192]; size_t r;
    while ((r = fread(b, 1, sizeof(b), f)) > 0) out.append(b, r);
    fclose(f);
    return true;
}
static bool WriteAtomic(const std::string& p, const std::string& data) {
    std::string tmp = p + ".m1tool-tmp";
    FILE* f = nullptr;
    if (fopen_s(&f, tmp.c_str(), "wb") || !f) return false;
    bool ok = fwrite(data.data(), 1, data.size(), f) == data.size();
    fclose(f);
    return ok && MoveFileExA(tmp.c_str(), p.c_str(), MOVEFILE_REPLACE_EXISTING);
}
static std::string Esc(const std::string& s) {  // JSON string body; input is ANSI, only ASCII paths expected
    std::string o;
    for (char c : s) {
        if (c == '\r') continue;                        // input lines are CRLF
        if (c == '\n') { o += "\\n"; continue; }
        if ((unsigned char)c < 0x20) { o += ' '; continue; }
        if (c == '\\' || c == '"') o += '\\';
        o += c;
    }
    return o;
}
static const char* Opt(int argc, char** argv, const char* name) {
    for (int i = 1; i + 1 < argc; i++) if (!strcmp(argv[i], name)) return argv[i + 1];
    return nullptr;
}

int main(int argc, char** argv) {
    if (argc >= 3 && !strcmp(argv[1], "exit")) return atoi(argv[2]);
    if (argc >= 3 && !strcmp(argv[1], "sleep")) {
        DWORD ms = (DWORD)atoi(argv[2]);
        if (argc >= 4 && !strcmp(argv[3], "--child")) {
            char self[MAX_PATH]; GetModuleFileNameA(nullptr, self, MAX_PATH);
            char cmd[MAX_PATH * 2]; sprintf_s(cmd, "\"%s\" sleep %lu", self, ms);
            STARTUPINFOA si = {}; si.cb = sizeof(si); PROCESS_INFORMATION pi = {};
            if (CreateProcessA(self, cmd, nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr, nullptr, &si, &pi)) {
                printf("child pid %lu\n", pi.dwProcessId); fflush(stdout);
                CloseHandle(pi.hThread); CloseHandle(pi.hProcess);
            }
        }
        Sleep(ms);
        return 0;
    }
    if (argc >= 2 && !strcmp(argv[1], "gen")) {
        const char* in = Opt(argc, argv, "--input");
        const char* tpl = Opt(argc, argv, "--template");
        const char* out = Opt(argc, argv, "--output");
        if (!in || !tpl || !out) { fprintf(stderr, "usage: m1tool gen --input f --template f --output f\n"); return 2; }
        std::string input, templ;
        if (!ReadAll(in, input) || !ReadAll(tpl, templ)) { fprintf(stderr, "cannot read input/template\n"); return 2; }
        int lineNo = 0, errLine = 0; bool stErr = false; std::string seq = "0";
        size_t pos = 0;
        while (pos <= input.size()) {
            size_t e = input.find('\n', pos);
            std::string line = input.substr(pos, e == std::string::npos ? std::string::npos : e - pos);
            if (!line.empty() && line.back() == '\r') line.pop_back();
            lineNo++;
            if (!errLine && line.rfind("ERROR", 0) == 0) errLine = lineNo;
            if (line.rfind("STERR", 0) == 0) stErr = true;
            if (line.rfind("SEQ=", 0) == 0) seq = line.substr(4);
            if (e == std::string::npos) break;
            pos = e + 1;
        }
        if (errLine) {
            const char* res = getenv("MOSAIC_HOOK_RESULT");
            char json[2048];
            sprintf_s(json, "{\"schemaVersion\":1,\"diagnostics\":[{\"severity\":\"error\",\"message\":\"Chybny vstup generatoru (seq %s)\","
                            "\"file\":\"%s\",\"line\":%d,\"column\":1,\"code\":\"GEN001\"}]}", seq.c_str(), Esc(in).c_str(), errLine);
            if (res) WriteAtomic(res, json);
            fprintf(stderr, "%s(%d,1): error GEN001: Chybny vstup generatoru\n", in, errLine);
            return 1;
        }
        std::string body = templ;
        if (stErr) {
            size_t k = body.find("sum := sum + x;");
            if (k != std::string::npos) body.replace(k, strlen("sum := sum + x;"), "sum := ;");
        }
        std::string text = "(* m1tool gen seq=" + seq + (stErr ? " sterr" : "") + " *)\r\n" + body;
        if (!WriteAtomic(out, text)) { fprintf(stderr, "cannot write %s err=%lu\n", out, GetLastError()); return 3; }
        printf("generated %s seq=%s%s\n", out, seq.c_str(), stErr ? " (ST error)" : "");
        return 0;
    }
    fprintf(stderr, "usage: m1tool exit <code> | sleep <ms> [--child] | gen --input f --template f --output f\n");
    return 2;
}
