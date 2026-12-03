#define NOMINMAX
#include <windows.h>
#include <bcrypt.h>
#include "Crypto.h"
#include "KeyCatalog.h"
#include <algorithm>
#include <atomic>
#include <bit>
#include <cstring>
#include <fstream>
#include <iostream>
#include <mutex>
#include <stdexcept>
#include <thread>
#include <vector>

namespace aegis::extract {

static void Check(NTSTATUS status) {
    if (status < 0)
        throw std::runtime_error("Windows cryptography failure");
}

class Hash {
    BCRYPT_ALG_HANDLE algorithm{};
    BCRYPT_HASH_HANDLE hash{};

public:
    explicit Hash(LPCWSTR name) {
        Check(BCryptOpenAlgorithmProvider(&algorithm, name, nullptr, 0));
        auto status = BCryptCreateHash(algorithm, &hash, nullptr, 0, nullptr, 0, BCRYPT_HASH_REUSABLE_FLAG);
        if (status < 0) {
            BCryptCloseAlgorithmProvider(algorithm, 0);
            algorithm = nullptr;
            Check(status);
        }
    }

    ~Hash() {
        if (hash)
            BCryptDestroyHash(hash);
        if (algorithm)
            BCryptCloseAlgorithmProvider(algorithm, 0);
    }

    Hash(const Hash&) = delete;
    Hash& operator=(const Hash&) = delete;

    void Add(std::span<const std::uint8_t> bytes) {
        while (!bytes.empty()) {
            auto n = static_cast<ULONG>(std::min<std::size_t>(bytes.size(), 1024 * 1024));
            Check(BCryptHashData(hash, const_cast<PUCHAR>(bytes.data()), n, 0));
            bytes = bytes.subspan(n);
        }
    }

    void Finish(std::span<std::uint8_t> bytes) {
        Check(BCryptFinishHash(hash, bytes.data(), static_cast<ULONG>(bytes.size()), 0));
    }
};

static std::string Hex(std::span<const std::uint8_t> bytes) {
    constexpr char alphabet[] = "0123456789abcdef";
    std::string text;
    text.reserve(bytes.size() * 2);
    for (auto b : bytes) {
        text += alphabet[b >> 4];
        text += alphabet[b & 15];
    }
    return text;
}

Bytes ReadFile(const std::filesystem::path& path, std::uint64_t limit) {
    std::ifstream file(path, std::ios::binary | std::ios::ate);
    if (!file)
        throw std::runtime_error("Cannot open input file");
    auto size = file.tellg();
    if (size < 0 || static_cast<std::uint64_t>(size) > limit)
        throw std::runtime_error("Input exceeds memory limit");
    Bytes data(static_cast<std::size_t>(size));
    file.seekg(0);
    if (!data.empty() && !file.read(reinterpret_cast<char*>(data.data()), size))
        throw std::runtime_error("Truncated input");
    return data;
}

std::string Sha256(std::span<const std::uint8_t> bytes) {
    thread_local Hash h(BCRYPT_SHA256_ALGORITHM);
    h.Add(bytes);
    std::array<std::uint8_t, 32> result{};
    h.Finish(result);
    return Hex(result);
}

Digest Sha1(std::span<const std::uint8_t> bytes) {
    thread_local Hash h(BCRYPT_SHA1_ALGORITHM);
    h.Add(bytes);
    Digest result{};
    h.Finish(result);
    return result;
}

std::string Sha256File(const std::filesystem::path& path) {
    std::ifstream f(path, std::ios::binary);
    if (!f)
        throw std::runtime_error("Cannot hash source");
    Hash hash(BCRYPT_SHA256_ALGORITHM);
    Bytes block(1024 * 1024);
    while (f) {
        f.read(reinterpret_cast<char*>(block.data()), block.size());
        hash.Add(std::span(block).first(static_cast<std::size_t>(f.gcount())));
    }
    if (!f.eof())
        throw std::runtime_error("Hash read failure");
    std::array<std::uint8_t, 32> result{};
    hash.Finish(result);
    return Hex(result);
}

std::string Sha256Stream(std::uint64_t size, const std::function<Bytes(std::uint64_t, std::uint64_t)>& read) {
    Hash hash(BCRYPT_SHA256_ALGORITHM);
    for (std::uint64_t at = 0; at < size;) {
        auto count = std::min<std::uint64_t>(1024 * 1024, size - at);
        auto bytes = read(at, count);
        if (bytes.size() != count)
            throw std::runtime_error("Short hash read");
        hash.Add(bytes);
        at += count;
    }
    std::array<std::uint8_t, 32> result{};
    hash.Finish(result);
    return Hex(result);
}

// Inline SHA-1 for scanning executables for key identifiers.
namespace {

struct Sha1State {
    std::uint32_t h[5]{0x67452301u, 0xefcdab89u, 0x98badcfeu, 0x10325476u, 0xc3d2e1f0u};
};

inline std::uint32_t Swap32(std::uint32_t v) noexcept {
    return (v >> 24) | ((v >> 8) & 0xff00u) | ((v << 8) & 0xff0000u) | (v << 24);
}

inline std::uint32_t LoadBe32(const std::uint8_t* p) noexcept {
    std::uint32_t v{};
    std::memcpy(&v, p, 4);
    return Swap32(v);
}

inline void StoreBe32(std::uint8_t* p, std::uint32_t v) noexcept {
    v = Swap32(v);
    std::memcpy(p, &v, 4);
}

inline void Sha1Compress(Sha1State& st, const std::uint8_t* block) noexcept {
    std::uint32_t w[80];
    for (int i = 0; i < 16; ++i)
        w[i] = LoadBe32(block + i * 4);
    for (int i = 16; i < 80; ++i)
        w[i] = std::rotl(w[i - 3] ^ w[i - 8] ^ w[i - 14] ^ w[i - 16], 1);

    std::uint32_t a = st.h[0];
    std::uint32_t b = st.h[1];
    std::uint32_t c = st.h[2];
    std::uint32_t d = st.h[3];
    std::uint32_t e = st.h[4];

    for (int i = 0; i < 20; ++i) {
        std::uint32_t t = std::rotl(a, 5) + (d ^ (b & (c ^ d))) + e + 0x5a827999u + w[i];
        e = d; d = c; c = std::rotl(b, 30); b = a; a = t;
    }
    for (int i = 20; i < 40; ++i) {
        std::uint32_t t = std::rotl(a, 5) + (b ^ c ^ d) + e + 0x6ed9eba1u + w[i];
        e = d; d = c; c = std::rotl(b, 30); b = a; a = t;
    }
    for (int i = 40; i < 60; ++i) {
        std::uint32_t t = std::rotl(a, 5) + ((b & c) | (d & (b | c))) + e + 0x8f1bbcdcu + w[i];
        e = d; d = c; c = std::rotl(b, 30); b = a; a = t;
    }
    for (int i = 60; i < 80; ++i) {
        std::uint32_t t = std::rotl(a, 5) + (b ^ c ^ d) + e + 0xca62c1d6u + w[i];
        e = d; d = c; c = std::rotl(b, 30); b = a; a = t;
    }

    st.h[0] += a;
    st.h[1] += b;
    st.h[2] += c;
    st.h[3] += d;
    st.h[4] += e;
}

inline Digest StateToDigest(const Sha1State& st) noexcept {
    Digest d{};
    for (int i = 0; i < 5; ++i)
        StoreBe32(d.data() + i * 4, st.h[i]);
    return d;
}

struct TargetGroup {
    struct Entry {
        std::uint32_t h0{};
        Digest hash{};
        std::vector<std::size_t> indices;
        bool found{};
    };

    std::uint32_t length{};
    std::vector<Entry> entries;
    std::array<std::uint64_t, 64> bloom{}; // 4096-bit filter on h0
    std::atomic<std::size_t> remaining{0};
    bool matchesAllZero{false};

    void Build(std::uint32_t len) {
        length = len;
        entries.clear();
        bloom.fill(0);
        for (std::size_t i = 0; i < std::size(Catalog); ++i) {
            if (Catalog[i].length != len)
                continue;
            auto it = std::find_if(entries.begin(), entries.end(),
                                   [&](const Entry& e) { return e.hash == Catalog[i].hash; });
            if (it != entries.end()) {
                it->indices.push_back(i);
                continue;
            }
            Entry e{};
            e.hash = Catalog[i].hash;
            e.h0 = LoadBe32(e.hash.data());
            e.indices.push_back(i);
            std::uint32_t b1 = e.h0 & 4095u;
            std::uint32_t b2 = (e.h0 >> 12) & 4095u;
            bloom[b1 >> 6] |= (1ull << (b1 & 63));
            bloom[b2 >> 6] |= (1ull << (b2 & 63));
            entries.push_back(std::move(e));
        }
        remaining.store(entries.size(), std::memory_order_relaxed);
        Bytes zeros(len, 0);
        auto zh = Sha1(zeros);
        matchesAllZero = std::any_of(entries.begin(), entries.end(),
                                     [&](const Entry& e) { return e.hash == zh; });
    }

    inline bool MaybeMatch(std::uint32_t h0) const noexcept {
        std::uint32_t b1 = h0 & 4095u;
        std::uint32_t b2 = (h0 >> 12) & 4095u;
        return ((bloom[b1 >> 6] >> (b1 & 63)) & (bloom[b2 >> 6] >> (b2 & 63)) & 1ull) != 0;
    }

    void CommitMatch(const Sha1State& st, const std::uint8_t* data,
                     std::array<Bytes, std::size(Catalog)>& found, std::mutex& lock) {
        Digest d = StateToDigest(st);
        std::lock_guard guard(lock);
        for (auto& e : entries) {
            if (e.found || e.h0 != st.h[0] || e.hash != d)
                continue;
            e.found = true;
            for (auto idx : e.indices)
                found[idx] = Bytes(data, data + length);
            remaining.fetch_sub(1, std::memory_order_relaxed);
            break;
        }
    }
};

inline std::uint64_t ReadU64(const std::uint8_t* p) noexcept {
    std::uint64_t v{};
    std::memcpy(&v, p, 8);
    return v;
}

} // namespace

bool SelfTestFastSha1() {
    Bytes buf(1024);
    for (std::size_t i = 0; i < buf.size(); ++i)
        buf[i] = static_cast<std::uint8_t>((i * 73 + 19) & 255);

    alignas(16) std::uint8_t blk32[64]{};
    blk32[32] = 0x80; blk32[62] = 0x01; blk32[63] = 0x00;

    alignas(16) std::uint8_t pad256[64]{};
    pad256[0] = 0x80; pad256[62] = 0x08; pad256[63] = 0x00;

    alignas(16) std::uint8_t blk272[64]{};
    blk272[16] = 0x80; blk272[62] = 0x08; blk272[63] = 0x80;

    alignas(16) std::uint8_t pad1024[64]{};
    pad1024[0] = 0x80; pad1024[62] = 0x20; pad1024[63] = 0x00;

    std::memcpy(blk32, buf.data(), 32);
    Sha1State s32{};
    Sha1Compress(s32, blk32);
    if (StateToDigest(s32) != Sha1(std::span(buf).first(32)))
        return false;

    Sha1State base{};
    Sha1Compress(base, buf.data());
    Sha1Compress(base, buf.data() + 64);
    Sha1Compress(base, buf.data() + 128);
    Sha1Compress(base, buf.data() + 192);

    Sha1State s256 = base;
    Sha1Compress(s256, pad256);
    if (StateToDigest(s256) != Sha1(std::span(buf).first(256)))
        return false;

    Sha1State s272 = base;
    std::memcpy(blk272, buf.data() + 256, 16);
    Sha1Compress(s272, blk272);
    if (StateToDigest(s272) != Sha1(std::span(buf).first(272)))
        return false;

    for (std::size_t b = 256; b < 1024; b += 64)
        Sha1Compress(base, buf.data() + b);
    Sha1Compress(base, pad1024);
    return StateToDigest(base) == Sha1(buf);
}

std::string KeyProbeResult::Summary() const {
    return "AES " + std::to_string(aesFound) + "/1, NG keys " + std::to_string(ngKeysFound) +
           "/101, NG tables " + std::to_string(ngTablesFound) + "/272, LUT " + std::to_string(lutFound) + "/1";
}

bool Keys::Complete() const {
    return aes.size() == 32 && ng.size() == 101 * 272 &&
           tables.size() == 17 * 16 * 1024 && lut.size() == 256;
}

static KeyProbeResult ProbeDirectory(const std::filesystem::path& directory) {
    KeyProbeResult probe;
    auto tryRead = [&](const wchar_t* filename, std::uint64_t expected) -> Bytes {
        auto p = directory / filename;
        if (!std::filesystem::exists(p))
            return {};
        auto data = ReadFile(p, expected);
        return data.size() == expected ? data : Bytes{};
    };

    auto aes = tryRead(L"gtav_aes_key.dat", 32);
    auto ng = tryRead(L"gtav_ng_key.dat", 101 * 272);
    auto tables = tryRead(L"gtav_ng_decrypt_tables.dat", 17 * 16 * 1024);
    auto lut = tryRead(L"gtav_hash_lut.dat", 256);

    if (aes.size() == 32 && Sha1(aes) == Catalog[0].hash) {
        probe.aesFound = 1;
        probe.keys.aes = std::move(aes);
    }
    if (ng.size() == 101 * 272) {
        for (std::size_t i = 0; i < 101; ++i) {
            if (Sha1(std::span(ng).subspan(i * 272, 272)) == Catalog[1 + i].hash)
                ++probe.ngKeysFound;
        }
        if (probe.ngKeysFound == 101)
            probe.keys.ng = std::move(ng);
    }
    if (tables.size() == 17 * 16 * 1024) {
        for (std::size_t i = 0; i < 272; ++i) {
            if (Sha1(std::span(tables).subspan(i * 1024, 1024)) == Catalog[102 + i].hash)
                ++probe.ngTablesFound;
        }
        if (probe.ngTablesFound == 272)
            probe.keys.tables = std::move(tables);
    }
    if (lut.size() == 256 && Sha1(lut) == Catalog[374].hash) {
        probe.lutFound = 1;
        probe.keys.lut = std::move(lut);
    }
    return probe;
}

Keys Keys::Load(const std::filesystem::path& directory) {
    auto probe = ProbeDirectory(directory);
    if (!probe.Complete())
        throw std::runtime_error("Incomplete or invalid key directory (" + probe.Summary() + ")");
    return std::move(probe.keys);
}

KeyProbeResult Keys::Probe(const std::filesystem::path& path) {
    if (std::filesystem::is_directory(path))
        return ProbeDirectory(path);

    const auto file = ReadFile(path, 1024ull * 1024 * 1024);
    const std::size_t fileSize = file.size();
    const std::uint8_t* raw = file.data();

    std::array<Bytes, std::size(Catalog)> found;
    TargetGroup g32, g256, g272, g1024;
    g32.Build(32);
    g256.Build(256);
    g272.Build(272);
    g1024.Build(1024);

    const bool canSkipZeros = !(g32.matchesAllZero || g256.matchesAllZero || g272.matchesAllZero || g1024.matchesAllZero);
    std::mutex foundLock;
    constexpr std::size_t kChunkSize = 256 * 1024;
    std::atomic<std::size_t> nextOffset{0};
    const unsigned threadCount = std::max(1u, std::thread::hardware_concurrency());
    std::vector<std::exception_ptr> errors(threadCount);
    std::vector<std::thread> workers;
    workers.reserve(threadCount);

    // Final SHA-1 padding blocks for 256-byte and 1024-byte inputs.
    alignas(16) std::uint8_t pad256[64]{};
    pad256[0] = 0x80; pad256[62] = 0x08; pad256[63] = 0x00;

    alignas(16) std::uint8_t pad1024[64]{};
    pad1024[0] = 0x80; pad1024[62] = 0x20; pad1024[63] = 0x00;

    for (unsigned t = 0; t < threadCount; ++t) {
        workers.emplace_back([&, t] {
            try {
                alignas(16) std::uint8_t blk32[64]{};
                blk32[32] = 0x80; blk32[62] = 0x01; blk32[63] = 0x00;

                alignas(16) std::uint8_t blk272[64]{};
                blk272[16] = 0x80; blk272[62] = 0x08; blk272[63] = 0x80;

                while (true) {
                    const bool need32 = g32.remaining.load(std::memory_order_relaxed) != 0;
                    const bool need256 = g256.remaining.load(std::memory_order_relaxed) != 0;
                    const bool need272 = g272.remaining.load(std::memory_order_relaxed) != 0;
                    const bool need1024 = g1024.remaining.load(std::memory_order_relaxed) != 0;
                    if (!need32 && !need256 && !need272 && !need1024)
                        break;

                    std::size_t start = nextOffset.fetch_add(kChunkSize, std::memory_order_relaxed);
                    if (start >= fileSize)
                        break;

                    std::size_t end = std::min(fileSize, start + kChunkSize);
                    std::size_t maxLen = need1024 ? 1024u : need272 ? 272u : need256 ? 256u : 32u;
                    std::size_t cachedNz = start;

                    for (std::size_t offset = start; offset < end; offset += 8) {
                        if (canSkipZeros && offset + 8 <= fileSize && ReadU64(raw + offset) == 0) {
                            if (cachedNz <= offset) {
                                cachedNz = offset + 8;
                                while (cachedNz + 8 <= fileSize && ReadU64(raw + cachedNz) == 0)
                                    cachedNz += 8;
                            }
                            if (offset + maxLen <= cachedNz) {
                                offset = cachedNz - maxLen;
                                continue;
                            }
                        }

                        const bool w32 = need32 && offset + 32 <= fileSize && g32.remaining.load(std::memory_order_relaxed) != 0;
                        const bool w256 = need256 && offset + 256 <= fileSize && g256.remaining.load(std::memory_order_relaxed) != 0;
                        const bool w272 = need272 && offset + 272 <= fileSize && g272.remaining.load(std::memory_order_relaxed) != 0;
                        const bool w1024 = need1024 && offset + 1024 <= fileSize && g1024.remaining.load(std::memory_order_relaxed) != 0;

                        if (w32) {
                            std::memcpy(blk32, raw + offset, 32);
                            Sha1State st{};
                            Sha1Compress(st, blk32);
                            if (g32.MaybeMatch(st.h[0]))
                                g32.CommitMatch(st, raw + offset, found, foundLock);
                        }
                        if (w256 || w272 || w1024) {
                            Sha1State base{};
                            Sha1Compress(base, raw + offset);
                            Sha1Compress(base, raw + offset + 64);
                            Sha1Compress(base, raw + offset + 128);
                            Sha1Compress(base, raw + offset + 192);

                            if (w256) {
                                Sha1State st = base;
                                Sha1Compress(st, pad256);
                                if (g256.MaybeMatch(st.h[0]))
                                    g256.CommitMatch(st, raw + offset, found, foundLock);
                            }
                            if (w272) {
                                Sha1State st = base;
                                std::memcpy(blk272, raw + offset + 256, 16);
                                Sha1Compress(st, blk272);
                                if (g272.MaybeMatch(st.h[0]))
                                    g272.CommitMatch(st, raw + offset, found, foundLock);
                            }
                            if (w1024) {
                                for (std::size_t b = 256; b < 1024; b += 64)
                                    Sha1Compress(base, raw + offset + b);
                                Sha1Compress(base, pad1024);
                                if (g1024.MaybeMatch(base.h[0]))
                                    g1024.CommitMatch(base, raw + offset, found, foundLock);
                            }
                        }
                    }
                }
            } catch (...) {
                errors[t] = std::current_exception();
            }
        });
    }

    for (auto& worker : workers)
        worker.join();
    for (auto& error : errors) {
        if (error)
            std::rethrow_exception(error);
    }

    KeyProbeResult probe;
    auto countFound = [&](std::size_t first, std::size_t count) {
        std::size_t n = 0;
        for (auto i = first; i < first + count; ++i)
            if (!found[i].empty())
                ++n;
        return n;
    };
    auto group = [&](std::size_t first, std::size_t count) {
        Bytes bytes;
        for (auto i = first; i < first + count; ++i) {
            if (found[i].empty())
                return Bytes{};
            bytes.insert(bytes.end(), found[i].begin(), found[i].end());
        }
        return bytes;
    };

    probe.aesFound = countFound(0, 1);
    probe.ngKeysFound = countFound(1, 101);
    probe.ngTablesFound = countFound(102, 272);
    probe.lutFound = countFound(374, 1);
    probe.keys.aes = group(0, 1);
    probe.keys.ng = group(1, 101);
    probe.keys.tables = group(102, 272);
    probe.keys.lut = group(374, 1);
    return probe;
}

Keys Keys::Discover(const std::filesystem::path& executable) {
    auto probe = Probe(executable);
    if (!probe.Complete()) {
        throw std::runtime_error(
            "Incomplete key material in executable (" + probe.Summary() +
            "); supply an unpacked executable dump or --keys directory");
    }
    return std::move(probe.keys);
}

static inline std::uint32_t U32(const std::uint8_t* p) noexcept {
    std::uint32_t v{};
    std::memcpy(&v, p, 4);
    return v;
}

namespace {

class AesCache {
    BCRYPT_ALG_HANDLE algorithm{};
    BCRYPT_KEY_HANDLE key{};
    std::array<std::uint8_t, 32> cachedKey{};
    bool hasKey{};

public:
    AesCache() = default;

    ~AesCache() {
        if (key)
            BCryptDestroyKey(key);
        if (algorithm)
            BCryptCloseAlgorithmProvider(algorithm, 0);
    }

    AesCache(const AesCache&) = delete;
    AesCache& operator=(const AesCache&) = delete;

    BCRYPT_KEY_HANDLE GetKey(std::span<const std::uint8_t> aesKey) {
        if (!algorithm) {
            Check(BCryptOpenAlgorithmProvider(&algorithm, BCRYPT_AES_ALGORITHM, nullptr, 0));
            Check(BCryptSetProperty(
                algorithm, BCRYPT_CHAINING_MODE,
                reinterpret_cast<PUCHAR>(const_cast<wchar_t*>(BCRYPT_CHAIN_MODE_ECB)),
                sizeof(BCRYPT_CHAIN_MODE_ECB), 0));
        }
        if (!hasKey || std::memcmp(cachedKey.data(), aesKey.data(), 32) != 0) {
            if (key) {
                BCryptDestroyKey(key);
                key = nullptr;
                hasKey = false;
            }
            Check(BCryptGenerateSymmetricKey(algorithm, &key, nullptr, 0, const_cast<PUCHAR>(aesKey.data()), 32, 0));
            std::memcpy(cachedKey.data(), aesKey.data(), 32);
            hasKey = true;
        }
        return key;
    }
};

} // namespace

void Keys::Decrypt(Bytes& bytes, std::uint32_t mode, const std::string& name, std::uint32_t length) const {
    if (mode == 0 || mode == 0x4e45504f)
        return;

    if (mode == 0x0ffffff9) {
        if (aes.size() != 32)
            throw std::runtime_error("AES key unavailable");
        thread_local AesCache aesCache;
        auto keyHandle = aesCache.GetKey(aes);
        ULONG done{};
        auto size = static_cast<ULONG>(bytes.size() & ~std::size_t(15));
        if (size)
            Check(BCryptDecrypt(keyHandle, bytes.data(), size, nullptr, nullptr, 0, bytes.data(), size, &done, 0));
        if (done != size)
            throw std::runtime_error("AES size mismatch");
        return;
    }

    if (mode != 0x0fefffff)
        throw std::runtime_error("Unknown archive encryption mode");
    if (!Complete())
        throw std::runtime_error("NG keys unavailable");

    std::uint32_t hash = 0;
    for (unsigned char ch : name) {
        auto t = 1025u * (lut[ch] + hash);
        hash = (t >> 6) ^ t;
    }
    hash = 32769u * (((9u * hash) >> 11) ^ (9u * hash));

    const auto* key = ng.data() + ((hash + length + 61u) % 101u) * 272;
    const auto* tbl = tables.data();
    std::uint32_t rk[17][4];
    for (unsigned r = 0; r < 17; ++r)
        for (unsigned w = 0; w < 4; ++w)
            rk[r][w] = U32(key + r * 16 + w * 4);

    auto* data = bytes.data();
    const std::size_t limit = bytes.size() & ~std::size_t(15);

    for (std::size_t block = 0; block < limit; block += 16) {
        std::uint8_t s[16];
        std::memcpy(s, data + block, 16);

        auto linear = [&](unsigned r) {
            const auto* rt = tbl + r * 16 * 1024;
            std::uint32_t w0 = rk[r][0] ^ U32(rt + (0 * 256 + s[0]) * 4) ^ U32(rt + (1 * 256 + s[1]) * 4) ^ U32(rt + (2 * 256 + s[2]) * 4) ^ U32(rt + (3 * 256 + s[3]) * 4);
            std::uint32_t w1 = rk[r][1] ^ U32(rt + (4 * 256 + s[4]) * 4) ^ U32(rt + (5 * 256 + s[5]) * 4) ^ U32(rt + (6 * 256 + s[6]) * 4) ^ U32(rt + (7 * 256 + s[7]) * 4);
            std::uint32_t w2 = rk[r][2] ^ U32(rt + (8 * 256 + s[8]) * 4) ^ U32(rt + (9 * 256 + s[9]) * 4) ^ U32(rt + (10 * 256 + s[10]) * 4) ^ U32(rt + (11 * 256 + s[11]) * 4);
            std::uint32_t w3 = rk[r][3] ^ U32(rt + (12 * 256 + s[12]) * 4) ^ U32(rt + (13 * 256 + s[13]) * 4) ^ U32(rt + (14 * 256 + s[14]) * 4) ^ U32(rt + (15 * 256 + s[15]) * 4);
            std::memcpy(s + 0, &w0, 4);
            std::memcpy(s + 4, &w1, 4);
            std::memcpy(s + 8, &w2, 4);
            std::memcpy(s + 12, &w3, 4);
        };

        linear(0);
        linear(1);
        for (unsigned r = 2; r < 16; ++r) {
            const auto* rt = tbl + r * 16 * 1024;
            std::uint32_t w0 = rk[r][0] ^ U32(rt + (0 * 256 + s[0]) * 4) ^ U32(rt + (7 * 256 + s[7]) * 4) ^ U32(rt + (10 * 256 + s[10]) * 4) ^ U32(rt + (13 * 256 + s[13]) * 4);
            std::uint32_t w1 = rk[r][1] ^ U32(rt + (1 * 256 + s[1]) * 4) ^ U32(rt + (4 * 256 + s[4]) * 4) ^ U32(rt + (11 * 256 + s[11]) * 4) ^ U32(rt + (14 * 256 + s[14]) * 4);
            std::uint32_t w2 = rk[r][2] ^ U32(rt + (2 * 256 + s[2]) * 4) ^ U32(rt + (5 * 256 + s[5]) * 4) ^ U32(rt + (8 * 256 + s[8]) * 4) ^ U32(rt + (15 * 256 + s[15]) * 4);
            std::uint32_t w3 = rk[r][3] ^ U32(rt + (3 * 256 + s[3]) * 4) ^ U32(rt + (6 * 256 + s[6]) * 4) ^ U32(rt + (9 * 256 + s[9]) * 4) ^ U32(rt + (12 * 256 + s[12]) * 4);
            std::memcpy(s + 0, &w0, 4);
            std::memcpy(s + 4, &w1, 4);
            std::memcpy(s + 8, &w2, 4);
            std::memcpy(s + 12, &w3, 4);
        }
        linear(16);
        std::memcpy(data + block, s, 16);
    }
}

}
