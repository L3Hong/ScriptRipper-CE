#include "Core.h"
#include <algorithm>
#include <fstream>
#include <iostream>
#include <limits>

using namespace aegis::extract;

static void Check(bool ok) {
    if (!ok)
        throw std::runtime_error("Assertion failed");
}

template <typename F>
static void Reject(F fn) {
    bool rejected{};
    try {
        fn();
    } catch (const std::exception&) {
        rejected = true;
    }
    Check(rejected);
}

static void Put(Bytes& bytes, std::size_t at, std::uint64_t value, unsigned width = 4) {
    for (unsigned i = 0; i < width; ++i)
        bytes.at(at + i) = std::uint8_t(value >> (i * 8));
}

static Bytes Ysc(std::uint32_t codeSize = 1) {
    Bytes bytes(0x100 + codeSize);
    Put(bytes, 0x10, 0x50000080, 8);
    Put(bytes, 0x1c, codeSize);
    Put(bytes, 0x60, 0x50000090, 8);
    Put(bytes, 0x80, 0x50000100, 8);
    const char name[] = "mock";
    std::copy_n(name, sizeof name, bytes.begin() + 0x90);
    return bytes;
}

static Bytes DeflateStored(const Bytes& bytes) {
    Check(bytes.size() <= 65535);
    Bytes result{
        1,
        std::uint8_t(bytes.size()),
        std::uint8_t(bytes.size() >> 8),
        std::uint8_t(~bytes.size()),
        std::uint8_t((~bytes.size()) >> 8)
    };
    result.insert(result.end(), bytes.begin(), bytes.end());
    return result;
}

static Bytes ArchiveOf(const Bytes& resource) {
    Bytes rpf(512 + 16 + resource.size());
    Put(rpf, 0, 0x52504637);
    Put(rpf, 4, 2);
    Put(rpf, 8, 10);
    Put(rpf, 12, 0x4e45504f);
    Put(rpf, 16, 0);
    Put(rpf, 20, 0x7fffff00);
    Put(rpf, 24, 1);
    Put(rpf, 28, 1);
    Put(rpf, 32, 1, 2);
    Put(rpf, 34, 16 + resource.size(), 3);
    Put(rpf, 37, 0x800001, 3);
    Put(rpf, 40, 0x08000000);
    const char names[] = "\0mock.ysc";
    std::copy_n(names, sizeof names, rpf.begin() + 48);
    Put(rpf, 512, 0x37435352);
    Put(rpf, 520, 0x08000000);
    std::copy(resource.begin(), resource.end(), rpf.begin() + 528);
    return rpf;
}

int main() {
    try {
        Check(Sha256(Bytes{}) == "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
        Check(SelfTestFastSha1());

        // NIST SP800-38A AES-256 ECB test vector
        auto hex = [](const std::string& text) {
            Bytes bytes;
            for (std::size_t n = 0; n < text.size(); n += 2)
                bytes.push_back(static_cast<std::uint8_t>(std::stoul(text.substr(n, 2), nullptr, 16)));
            return bytes;
        };

        Keys publicVector;
        publicVector.aes = hex("603deb1015ca71be2b73aef0857d77811f352c073b6108d72d9810a30914dff4");
        auto cipher = hex("f3eed1bdb5d2a03c064b5a7e3db181f8");
        cipher.push_back(0xa5);
        publicVector.Decrypt(cipher, 0x0ffffff9, "unused", 0);
        auto plain = hex("6bc1bee22e409f96e93d7e117393172a");
        plain.push_back(0xa5);
        Check(cipher == plain);

        Reject([] { Le(Bytes(2), 1, 4); });
        Reject([] { Le(Bytes(2), UINT64_MAX, 1); });

        auto ysc = Ysc();
        auto info = InspectYsc(ysc);
        Check(info.name == "mock" && info.codeSize == 1);

        auto bad = ysc;
        Put(bad, 0x10, 0x60000080, 8);
        Reject([&] { InspectYsc(bad); });

        bad = ysc;
        Put(bad, 0x80, 0x50ffffff, 8);
        Reject([&] { InspectYsc(bad); });

        bad = ysc;
        Put(bad, 0x1c, 0xffffffff);
        Reject([&] { InspectYsc(bad); });
        Reject([] { InspectYsc(Bytes(127)); });

        auto exact = Ysc(0x4000);
        Check(InspectYsc(exact).codeSize == 0x4000);

        auto globals = Ysc();
        globals.resize(0x400);
        Put(globals, 0x28, (3u << 18) | 2);
        Put(globals, 0x38, 0x500000a0, 8);
        Put(globals, 0xa0, 0x50000200, 8);
        Check(InspectYsc(globals).globalsSha256 == Sha256(Bytes(16)));
        Put(globals, 0xa0, 0x50ffffff, 8);
        Reject([&] { InspectYsc(globals); });

        Check(Decode(info).size() == 1);
        auto instructions = info;
        instructions.code = {44, 0, 0, 0};
        instructions.nativeCount = 0;
        Reject([&] { Decode(instructions); });

        instructions.code = {45, 0, 0, 0, 255};
        Reject([&] { Decode(instructions); });
        instructions.code = {85, 0xff, 0x7f};
        Reject([&] { Decode(instructions); });
        instructions.code = {85, 0xfe, 0xff};
        Reject([&] { Decode(instructions); });
        instructions.code = {101, 1};
        Reject([&] { Decode(instructions); });

        instructions.code = {0, 85, 0xfc, 0xff};
        Check(Decode(instructions).back().targets[0] == 0);
        instructions.code = {255};
        Reject([&] { Decode(instructions); });

        // Unreachable unconditional jump to EOF boundary is allowed; reachable jumps are rejected.
        instructions.code = {46, 0, 0, 85, 0, 0};
        Check(Decode(instructions).back().terminalBoundary);
        Check(!FlowFingerprint(instructions, Decode(instructions)).empty());

        instructions.code = {85, 0, 0};
        Reject([&] { Decode(instructions); });

        for (unsigned op = 86; op <= 92; ++op) {
            instructions.code = {static_cast<std::uint8_t>(op), 0, 0};
            Reject([&] { Decode(instructions); });
            instructions.code = {46, 0, 0, static_cast<std::uint8_t>(op), 0, 0};
            Reject([&] { Decode(instructions); });
            instructions.code = {static_cast<std::uint8_t>(op), 0, 0, 46, 0, 0};
            Check(Decode(instructions).front().targets.front() == 3);
        }

        instructions.code = {46, 0, 0, 85, 1, 0};
        Reject([&] { Decode(instructions); });
        instructions.code = {85, 0, 0, 85, 0, 0};
        Reject([&] { Decode(instructions); });
        instructions.code = {93, 4, 0, 0, 85, 0, 0};
        Reject([&] { Decode(instructions); });

        for (unsigned op = 109; op <= 111; ++op) {
            instructions.code = {static_cast<std::uint8_t>(op), 46, 0, 0, 85, 0, 0};
            Reject([&] { Decode(instructions); });
        }

        instructions.nativeCount = 1;
        instructions.code = {111, 44, 4, 0, 0, 46, 0, 0, 85, 0, 0};
        Reject([&] { Decode(instructions); });

        auto operandOnly = NativeOperandEvidence(instructions);
        Check(operandOnly.size() == 1 && operandOnly[0].offset == 1 &&
              operandOnly[0].arguments == 1 && operandOnly[0].returns == 0);
        instructions.nativeCount = 0;
        Reject([&] { NativeOperandEvidence(instructions); });

        instructions.code = {93, 4, 0, 0};
        Reject([&] { Decode(instructions); });
        instructions.code = {101, 1, 0, 0, 0, 0, 0, 0};
        Reject([&] { Decode(instructions); });
        instructions.code = {46, 0, 0, 85, 0xff, 0xff};
        Reject([&] { Decode(instructions); });
        instructions.code = {46, 0, 0, 85, 5, 0, 45, 0, 2, 0, 0};
        Reject([&] { Decode(instructions); });
        instructions.code = {93, 4, 0, 0, 46, 0, 0};
        Check(Decode(instructions).front().targets.front() == 4);
        instructions.code = {101, 1, 0, 0, 0, 0, 0, 0, 46, 0, 0};
        Check(Decode(instructions).front().targets.front() == 8);
        instructions.code = {101, 1, 0, 0, 0, 0, 0xff, 0xff, 46, 0, 0};
        Reject([&] { Decode(instructions); });

        auto packed = DeflateStored(ysc);
        Check(Inflate(packed, ysc.size()) == ysc);
        Check(Decompress(packed, ysc.size()) == ysc);
        Reject([&] { Inflate(std::span(packed).first(4), ysc.size()); });
        Reject([&] { Inflate(packed, ysc.size() - 1); });

        {
            auto probePath = std::filesystem::temp_directory_path() / L"scriptripper_probe_test.bin";
            {
                std::ofstream out(probePath, std::ios::binary);
                Bytes dummy(2048, 0x5a);
                out.write(reinterpret_cast<const char*>(dummy.data()), dummy.size());
            }
            auto probe = Keys::Probe(probePath);
            std::filesystem::remove(probePath);
            Check(!probe.Complete() && probe.aesFound == 0 && probe.ngKeysFound == 0 &&
                  probe.ngTablesFound == 0 && probe.lutFound == 0 && !probe.Summary().empty());
        }

        ysc.resize(512);
        packed = DeflateStored(ysc);
        auto rpf = ArchiveOf(packed);
        Keys keys;
        Inventory all;
        unsigned saved{};
        all.save = [&](Script&, const Bytes& b) {
            Check(b == ysc);
            ++saved;
        };
        all.Traverse(MemorySource(rpf), "mock.rpf", "mock.rpf", keys);
        Check(saved == 1 && all.scripts.size() == 1 &&
              all.scripts[0].status == "ok" && all.archives[0].status == "ok");

        auto broken = rpf;
        Put(broken, 24, 0);
        Inventory cyclic;
        cyclic.Traverse(MemorySource(broken), "bad.rpf", "bad.rpf", keys);
        Check(cyclic.archives[0].status == "error");

        // Uncompressed nested RPF window uses offsets relative to its own start.
        Bytes nested(512 + rpf.size());
        Put(nested, 0, 0x52504637);
        Put(nested, 4, 2);
        Put(nested, 8, 11);
        Put(nested, 12, 0x4e45504f);
        Put(nested, 20, 0x7fffff00);
        Put(nested, 24, 1);
        Put(nested, 28, 1);
        Put(nested, 32, 1, 2);
        Put(nested, 37, 1, 3);
        Put(nested, 40, rpf.size());
        const char child[] = "\0child.rpf";
        std::copy_n(child, sizeof child, nested.begin() + 48);
        std::copy(rpf.begin(), rpf.end(), nested.begin() + 512);
        Inventory nestedInventory;
        nestedInventory.Traverse(MemorySource(nested), "outer.rpf", "outer.rpf", keys);
        Check(nestedInventory.archives.size() == 2 && nestedInventory.scripts.size() == 1 &&
              nestedInventory.scripts[0].archive == "outer.rpf!child.rpf");

        broken = rpf;
        Put(broken, 12, 0x0fefffff);
        Inventory encrypted;
        encrypted.Traverse(MemorySource(broken), "bad.rpf", "bad.rpf", keys);
        Check(encrypted.archives[0].status == "error");

        broken = rpf;
        Put(broken, 34, 0xffff, 3);
        Inventory truncated;
        truncated.Traverse(MemorySource(broken), "bad.rpf", "bad.rpf", keys);
        Check(truncated.archives[0].status == "error");

        broken = rpf;
        broken[528] = 7;
        Inventory corrupt;
        corrupt.Traverse(MemorySource(broken), "bad.rpf", "bad.rpf", keys);
        Check(corrupt.scripts[0].status == "error");

        auto aes = Bytes(32);
        Reject([&] { keys.Decrypt(aes, 0x1234, "a", 1); });
        Reject([&] { keys.Decrypt(aes, 0x0ffffff9, "a", 1); });

        // Verify unrolled NG decryption against the reference round loop.
        {
            Keys ngKeys;
            ngKeys.aes.assign(32, 0x11);
            ngKeys.ng.resize(101 * 272);
            ngKeys.tables.resize(17 * 16 * 1024);
            ngKeys.lut.resize(256);
            for (std::size_t i = 0; i < ngKeys.lut.size(); ++i)
                ngKeys.lut[i] = static_cast<std::uint8_t>((i * 37 + 13) & 255);
            for (std::size_t i = 0; i < ngKeys.ng.size(); ++i)
                ngKeys.ng[i] = static_cast<std::uint8_t>((i * 17 + 5) & 255);
            for (std::size_t i = 0; i < ngKeys.tables.size(); ++i)
                ngKeys.tables[i] = static_cast<std::uint8_t>((i * 29 + 7) & 255);

            Bytes fast(33);
            for (std::size_t i = 0; i < fast.size(); ++i)
                fast[i] = static_cast<std::uint8_t>((i * 53 + 19) & 255);
            Bytes ref = fast;
            ngKeys.Decrypt(fast, 0x0fefffff, "sample.ysc", 33);

            auto u32 = [](const std::uint8_t* p) {
                return p[0] | (std::uint32_t(p[1]) << 8) | (std::uint32_t(p[2]) << 16) | (std::uint32_t(p[3]) << 24);
            };
            std::uint32_t h = 0;
            for (unsigned char ch : std::string("sample.ysc")) {
                auto t = 1025u * (ngKeys.lut[ch] + h);
                h = (t >> 6) ^ t;
            }
            h = 32769u * (((9u * h) >> 11) ^ (9u * h));
            const auto* k = ngKeys.ng.data() + ((h + 33u + 61u) % 101u) * 272;
            constexpr unsigned sh[4][4] = {{0, 7, 10, 13}, {1, 4, 11, 14}, {2, 5, 8, 15}, {3, 6, 9, 12}};

            for (std::size_t blk = 0; blk + 16 <= ref.size(); blk += 16) {
                std::array<std::uint8_t, 16> st{};
                std::copy_n(ref.data() + blk, 16, st.data());
                for (unsigned r = 0; r < 17; ++r) {
                    std::array<std::uint8_t, 16> nx{};
                    for (unsigned w = 0; w < 4; ++w) {
                        auto v = u32(k + r * 16 + w * 4);
                        for (unsigned n = 0; n < 4; ++n) {
                            auto idx = (r < 2 || r == 16) ? w * 4 + n : sh[w][n];
                            v ^= u32(ngKeys.tables.data() + ((r * 16 + idx) * 256 + st[idx]) * 4);
                        }
                        for (unsigned n = 0; n < 4; ++n)
                            nx[w * 4 + n] = static_cast<std::uint8_t>(v >> (n * 8));
                    }
                    st = nx;
                }
                std::copy(st.begin(), st.end(), ref.begin() + blk);
            }
            Check(fast == ref);
        }

        Check(ResourceSize(0x08000000) == 512);
        Check(Json("a\nb") == "\"a\\u000ab\"");
        std::cout << "PASS extractor tests\n";
        return 0;
    } catch (const std::exception& e) {
        std::cerr << "FAIL " << e.what() << "\n";
        return 1;
    }
}
