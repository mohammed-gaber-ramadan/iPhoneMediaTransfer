#pragma once
#include <algorithm>
#include <cstdint>
#include <limits>
#include <stdexcept>
#include <string>
#include <vector>

namespace imt {
inline std::string json_quote(const std::string& value) {
    static constexpr char hex[] = "0123456789abcdef";
    std::string out = "\"";
    for (unsigned char ch : value) {
        if (ch == '"' || ch == '\\') { out += '\\'; out += static_cast<char>(ch); }
        else if (ch < 0x20) { out += "\\u00"; out += hex[ch >> 4]; out += hex[ch & 15]; }
        else out += static_cast<char>(ch);
    }
    return out + '"';
}

// The exact pump used by the Windows IStream adapter. No platform-sized counters.
// Reader fills a caller-owned buffer; writer must consume the entire returned block.
template<class Reader, class Writer>
std::uint64_t pump(std::uint64_t expected, std::uint32_t recommended,
                   Reader read, Writer write) {
    const auto capacity = std::clamp<std::uint32_t>(recommended, 64 * 1024, 4 * 1024 * 1024);
    std::vector<unsigned char> buffer(capacity);
    std::uint64_t total = 0;
    for (;;) {
        const auto count = read(buffer.data(), capacity);
        if (count > capacity) throw std::runtime_error("InvalidReadCount");
        if (count == 0) break;
        if (count > expected - total) throw std::runtime_error("SourceLargerThanExpected");
        write(buffer.data(), count);
        total += count;
    }
    if (total != expected) throw std::runtime_error("SourceShortRead");
    return total;
}
}
