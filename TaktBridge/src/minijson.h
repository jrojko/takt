// minijson.h - minimal header-only JSON reader/writer for TaktBridge.
// Strings are UTF-8. Numbers are kept as double (all integers used by the Bridge fit exactly).
// Parser limits: depth 64, input size is limited by the caller. No exceptions escape: Parse returns false.
#pragma once
#include <string>
#include <vector>
#include <utility>
#include <cstdio>
#include <cstdlib>
#include <cstring>

namespace minijson {

enum class Type { Null, Bool, Number, String, Array, Object };

struct Value {
    Type type = Type::Null;
    bool b = false;
    double num = 0;
    std::string str;
    std::vector<Value> arr;
    std::vector<std::pair<std::string, Value>> obj;

    bool isNull() const { return type == Type::Null; }
    bool isString() const { return type == Type::String; }
    bool isNumber() const { return type == Type::Number; }
    bool isArray() const { return type == Type::Array; }
    bool isObject() const { return type == Type::Object; }
    bool isBool() const { return type == Type::Bool; }
    const Value* get(const char* key) const {
        if (type != Type::Object) return nullptr;
        for (auto& kv : obj) if (kv.first == key) return &kv.second;
        return nullptr;
    }
    std::string getString(const char* key, const std::string& def = "") const {
        const Value* v = get(key); return v && v->isString() ? v->str : def;
    }
    double getNumber(const char* key, double def) const {
        const Value* v = get(key); return v && v->isNumber() ? v->num : def;
    }
};

class Parser {
    const char* p; const char* e; int depth = 0;
    void ws() { while (p < e && (*p == ' ' || *p == '\t' || *p == '\r' || *p == '\n')) p++; }
    static void put(std::string& s, unsigned cp) {
        if (cp < 0x80) s += (char)cp;
        else if (cp < 0x800) { s += (char)(0xC0 | (cp >> 6)); s += (char)(0x80 | (cp & 0x3F)); }
        else if (cp < 0x10000) { s += (char)(0xE0 | (cp >> 12)); s += (char)(0x80 | ((cp >> 6) & 0x3F)); s += (char)(0x80 | (cp & 0x3F)); }
        else { s += (char)(0xF0 | (cp >> 18)); s += (char)(0x80 | ((cp >> 12) & 0x3F)); s += (char)(0x80 | ((cp >> 6) & 0x3F)); s += (char)(0x80 | (cp & 0x3F)); }
    }
    bool hex4(unsigned& v) {
        if (e - p < 4) return false;
        v = 0;
        for (int i = 0; i < 4; i++) {
            char c = *p++; v <<= 4;
            if (c >= '0' && c <= '9') v |= c - '0'; else if (c >= 'a' && c <= 'f') v |= c - 'a' + 10;
            else if (c >= 'A' && c <= 'F') v |= c - 'A' + 10; else return false;
        }
        return true;
    }
    bool string(std::string& s) {
        if (p >= e || *p != '"') return false;
        p++;
        while (p < e) {
            unsigned char c = (unsigned char)*p++;
            if (c == '"') return true;
            if (c < 0x20) return false;
            if (c != '\\') { s += (char)c; continue; }
            if (p >= e) return false;
            char x = *p++;
            switch (x) {
            case '"': s += '"'; break; case '\\': s += '\\'; break; case '/': s += '/'; break;
            case 'b': s += '\b'; break; case 'f': s += '\f'; break; case 'n': s += '\n'; break;
            case 'r': s += '\r'; break; case 't': s += '\t'; break;
            case 'u': {
                unsigned cp; if (!hex4(cp)) return false;
                if (cp >= 0xD800 && cp < 0xDC00) {
                    unsigned lo; if (e - p < 6 || p[0] != '\\' || p[1] != 'u') return false;
                    p += 2; if (!hex4(lo) || lo < 0xDC00 || lo > 0xDFFF) return false;
                    cp = 0x10000 + ((cp - 0xD800) << 10) + (lo - 0xDC00);
                } else if (cp >= 0xDC00 && cp < 0xE000) return false;
                put(s, cp); break;
            }
            default: return false;
            }
        }
        return false;
    }
    bool value(Value& v) {
        if (++depth > 64) return false;
        ws();
        if (p >= e) return false;
        bool ok = false;
        char c = *p;
        if (c == '{') {
            v.type = Type::Object; p++; ws();
            if (p < e && *p == '}') { p++; ok = true; }
            else for (;;) {
                ws(); std::string k; if (!string(k)) break;
                ws(); if (p >= e || *p != ':') break; p++;
                Value child; if (!value(child)) break;
                v.obj.emplace_back(std::move(k), std::move(child));
                ws(); if (p < e && *p == ',') { p++; continue; }
                if (p < e && *p == '}') { p++; ok = true; }
                break;
            }
        } else if (c == '[') {
            v.type = Type::Array; p++; ws();
            if (p < e && *p == ']') { p++; ok = true; }
            else for (;;) {
                Value child; if (!value(child)) break;
                v.arr.push_back(std::move(child));
                ws(); if (p < e && *p == ',') { p++; continue; }
                if (p < e && *p == ']') { p++; ok = true; }
                break;
            }
        } else if (c == '"') {
            v.type = Type::String; ok = string(v.str);
        } else if (c == 't' && e - p >= 4 && !memcmp(p, "true", 4)) { v.type = Type::Bool; v.b = true; p += 4; ok = true; }
        else if (c == 'f' && e - p >= 5 && !memcmp(p, "false", 5)) { v.type = Type::Bool; v.b = false; p += 5; ok = true; }
        else if (c == 'n' && e - p >= 4 && !memcmp(p, "null", 4)) { v.type = Type::Null; p += 4; ok = true; }
        else if (c == '-' || (c >= '0' && c <= '9')) {
            const char* s = p;
            if (*p == '-') p++;
            while (p < e && ((*p >= '0' && *p <= '9') || *p == '.' || *p == 'e' || *p == 'E' || *p == '+' || *p == '-')) p++;
            std::string t(s, p);
            char* end = nullptr; v.type = Type::Number; v.num = strtod(t.c_str(), &end);
            ok = end && *end == 0 && !t.empty() && t != "-";
        }
        depth--;
        return ok;
    }
public:
    // Parses a complete document (optional UTF-8 BOM, trailing whitespace allowed).
    static bool Parse(const std::string& text, Value& out) {
        Parser ps; ps.p = text.data(); ps.e = text.data() + text.size();
        if (ps.e - ps.p >= 3 && (unsigned char)ps.p[0] == 0xEF && (unsigned char)ps.p[1] == 0xBB && (unsigned char)ps.p[2] == 0xBF) ps.p += 3;
        out = Value();
        if (!ps.value(out)) return false;
        ps.ws();
        return ps.p == ps.e;
    }
};

// Writer helper: appends a JSON string literal (input UTF-8).
inline void AppendString(std::string& out, const std::string& v) {
    out += '"';
    for (unsigned char c : v) {
        switch (c) {
        case '"': out += "\\\""; break; case '\\': out += "\\\\"; break;
        case '\n': out += "\\n"; break; case '\r': out += "\\r"; break; case '\t': out += "\\t"; break;
        default:
            if (c < 0x20) { char b[8]; snprintf(b, sizeof(b), "\\u%04x", c); out += b; }
            else out += (char)c;
        }
    }
    out += '"';
}

// Compact object/array writer.
class Writer {
    std::vector<bool> first_;
    void sep() { if (!first_.empty()) { if (!first_.back()) out += ','; first_.back() = false; } }
    void key(const char* k) { sep(); if (k) { AppendString(out, k); out += ':'; } }
public:
    std::string out;
    Writer& obj(const char* k = nullptr) { key(k); out += '{'; first_.push_back(true); return *this; }
    Writer& end() { out += '}'; first_.pop_back(); return *this; }
    Writer& arr(const char* k = nullptr) { key(k); out += '['; first_.push_back(true); return *this; }
    Writer& endArr() { out += ']'; first_.pop_back(); return *this; }
    Writer& s(const char* k, const std::string& v) { key(k); AppendString(out, v); return *this; }
    Writer& n(const char* k, long long v) { key(k); out += std::to_string(v); return *this; }
    Writer& b(const char* k, bool v) { key(k); out += v ? "true" : "false"; return *this; }
    Writer& null(const char* k) { key(k); out += "null"; return *this; }
    // Appends an already serialized compact JSON value (empty = null).
    Writer& raw(const char* k, const std::string& json) { key(k); out += json.empty() ? "null" : json; return *this; }
    // Optional string: empty = null.
    Writer& so(const char* k, const std::string& v) { return v.empty() ? null(k) : s(k, v); }
};

// Compact serialization of a parsed value (no new lines; used to embed host results into facts and to echo ids).
inline void Serialize(std::string& out, const Value& v) {
    switch (v.type) {
    case Type::Null: out += "null"; break;
    case Type::Bool: out += v.b ? "true" : "false"; break;
    case Type::Number: {
        char b[40];
        if (v.num == (double)(long long)v.num && v.num > -1e15 && v.num < 1e15) snprintf(b, sizeof(b), "%lld", (long long)v.num);
        else snprintf(b, sizeof(b), "%.17g", v.num);
        out += b;
        break;
    }
    case Type::String: AppendString(out, v.str); break;
    case Type::Array:
        out += '[';
        for (size_t i = 0; i < v.arr.size(); i++) { if (i) out += ','; Serialize(out, v.arr[i]); }
        out += ']';
        break;
    case Type::Object:
        out += '{';
        for (size_t i = 0; i < v.obj.size(); i++) {
            if (i) out += ',';
            AppendString(out, v.obj[i].first); out += ':'; Serialize(out, v.obj[i].second);
        }
        out += '}';
        break;
    }
}
inline std::string Serialize(const Value& v) { std::string s; Serialize(s, v); return s; }

}  // namespace minijson
