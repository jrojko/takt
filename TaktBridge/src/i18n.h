// Texts for the user. The source holds the English text, which is also the key of its Czech version in texts_cs.h; a text
// without a Czech version stays English. {0}, {1}... stand for values. TaktAutomation has the same rules in Texts.cs.
#pragma once
#include <cstdlib>
#include <initializer_list>
#include <map>
#include <string>

namespace i18n {

struct Text { const char* en; const char* cs; };
static const Text kCzech[] = {
#include "texts_cs.h"
};

inline bool& Czech() { static bool czech = false; return czech; }

inline std::string Find(const char* key) {
    static const std::map<std::string, const char*> texts = [] {
        std::map<std::string, const char*> m;
        for (const Text& t : kCzech) m[t.en] = t.cs;
        return m;
    }();
    auto i = Czech() ? texts.find(key) : texts.end();
    return i == texts.end() ? key : i->second;
}

// Replaces {0}, {1}... in one pass, so that a value may contain braces.
template <class S> S Format(const S& text, std::initializer_list<S> values) {
    S r;
    for (size_t i = 0; i < text.size(); i++) {
        if (text[i] == '{' && i + 2 < text.size() && text[i + 2] == '}' && text[i + 1] >= '0' &&
            (size_t)(text[i + 1] - '0') < values.size()) {
            r += values.begin()[text[i + 1] - '0'];
            i += 2;
        } else r += text[i];
    }
    return r;
}

// "cs" or "en" decide, anything else is ignored: the environment variable, then "language" of settings.json, then the display
// language of Windows (Czech for Czech and Slovak, otherwise English).
inline bool ChooseCzech(const std::string& variable, const std::string& settings, unsigned short windowsLanguage) {
    for (const std::string& s : {variable, settings}) {
        if (s == "cs") return true;
        if (s == "en") return false;
    }
    return (windowsLanguage & 0x3FF) == 0x05 || (windowsLanguage & 0x3FF) == 0x1B;
}

}  // namespace i18n

// UTF-8
inline std::string Tr(const char* text, std::initializer_list<std::string> values = {}) { return i18n::Format<std::string>(i18n::Find(text), values); }
