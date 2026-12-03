#pragma once

#include <array>
#include <cstdint>
#include <filesystem>
#include <functional>
#include <span>
#include <string>
#include <vector>

namespace aegis::extract {

using Bytes = std::vector<std::uint8_t>;
using Digest = std::array<std::uint8_t, 20>;

Bytes ReadFile(const std::filesystem::path&, std::uint64_t limit = 512ull * 1024 * 1024);
std::string Sha256(std::span<const std::uint8_t>);
std::string Sha256File(const std::filesystem::path&);
std::string Sha256Stream(std::uint64_t, const std::function<Bytes(std::uint64_t, std::uint64_t)>&);
Digest Sha1(std::span<const std::uint8_t>);
bool SelfTestFastSha1();

struct KeyProbeResult;

struct Keys {
    Bytes aes;
    Bytes ng;
    Bytes tables;
    Bytes lut;

    bool Complete() const;
    static KeyProbeResult Probe(const std::filesystem::path& path);
    static Keys Discover(const std::filesystem::path& executable);
    static Keys Load(const std::filesystem::path& directory);
    void Decrypt(Bytes&, std::uint32_t mode, const std::string& name, std::uint32_t length) const;
};

struct KeyProbeResult {
    Keys keys;
    std::size_t aesFound{};
    std::size_t ngKeysFound{};
    std::size_t ngTablesFound{};
    std::size_t lutFound{};

    bool Complete() const { return keys.Complete(); }
    std::string Summary() const;
};

}
