#include "stream_core.hpp"
#include <iostream>
#include <functional>

void require(bool condition) { if (!condition) throw std::runtime_error("AssertionFailed"); }
void fails(const std::function<void()>& action) {
    bool threw = false; try { action(); } catch (const std::runtime_error&) { threw = true; }
    require(threw);
}
int main() {
    int passed = 0;
    for (const std::uint64_t length : {0ULL, 1ULL, 65537ULL, 4294967297ULL, 10737418240ULL}) {
        std::uint64_t remaining = length, written = 0;
        auto count = imt::pump(length, 1024 * 1024,
            [&](unsigned char*, std::uint32_t capacity) {
                auto n = static_cast<std::uint32_t>(std::min<std::uint64_t>(remaining, capacity));
                remaining -= n; return n;
            }, [&](const unsigned char*, std::uint32_t n) { written += n; });
        require(count == length && written == length); ++passed;
    }
    fails([] { imt::pump(10, 0, [](auto*, auto) { return 0U; }, [](auto*, auto) {}); }); ++passed;
    fails([] { imt::pump(0, 0, [](auto*, auto) { return 1U; }, [](auto*, auto) {}); }); ++passed;
    fails([] { imt::pump(10, 0, [](auto*, auto cap) { return cap + 1; }, [](auto*, auto) {}); }); ++passed;
    fails([] { imt::pump(10, 0, [](auto*, auto) -> unsigned { throw std::runtime_error("Disconnect"); }, [](auto*, auto) {}); }); ++passed;
    fails([] { imt::pump(10, 0, [](auto*, auto) { return 10U; }, [](auto*, auto) { throw std::runtime_error("DiskFull"); }); }); ++passed;
    std::vector<unsigned char> bytes;
    unsigned i = 0;
    imt::pump(1000, 1, [&](auto* p, auto) { if (i == 1000) return 0U; p[0] = static_cast<unsigned char>(i++); return 1U; },
        [&](auto* p, auto n) { bytes.insert(bytes.end(), p, p + n); });
    require(bytes.size() == 1000);
    for (unsigned n = 0; n < 1000; ++n) require(bytes[n] == static_cast<unsigned char>(n));
    ++passed;
    require(imt::json_quote("a\n\t\"\\") == "\"a\\u000a\\u0009\\\"\\\\\""); ++passed;
    std::cout << passed << " native portable tests passed. Large lengths are synthetic, not disk/USB benchmarks.\n";
}
