#pragma once

#include "Crypto.h"
#include <functional>
#include <memory>
#include <stdexcept>

namespace aegis::extract {

constexpr std::uint64_t MaxResource = 128ull * 1024 * 1024;

std::uint64_t Le(std::span<const std::uint8_t>, std::uint64_t offset, unsigned width);
Bytes Inflate(std::span<const std::uint8_t>, std::size_t expected);
bool TryInitOodle(const std::filesystem::path& gameDirectory);
Bytes Decompress(std::span<const std::uint8_t>, std::size_t expected);
std::uint64_t ResourceSize(std::uint32_t flags);
std::string Json(const std::string&);

struct Source {
    virtual ~Source() = default;
    virtual std::uint64_t Size() const = 0;
    virtual Bytes Read(std::uint64_t, std::uint64_t) const = 0;
};

std::shared_ptr<Source> FileSource(const std::filesystem::path&);
std::shared_ptr<Source> MemorySource(Bytes);

struct Script {
    std::string name;
    std::string path;
    std::string archive;
    std::string status;
    std::string error;
    std::string sha256;
    std::string storedSha256;
    std::string duplicateOf;
    std::string output;
    std::string analysisStatus;
    std::string analysisError;
    std::uint64_t size{};
    std::uint32_t systemFlags{};
    std::uint32_t graphicsFlags{};
};

struct Archive {
    std::string path;
    std::string sha256;
    std::string status;
    std::string error;
    std::uint32_t mode{};
    std::uint32_t entries{};
};

struct DecodedScript {
    Script record;
    Bytes data;
    bool ready{};
};

struct Inventory {
    bool hashArchives{true};
    std::vector<Script> scripts;
    std::vector<Archive> archives;
    std::function<void(Script&, const Bytes&)> save;
    std::function<void(std::vector<DecodedScript>&)> saveBatch;

    void Traverse(std::shared_ptr<Source>, const std::string& name, const std::string& provenance,
                  const Keys&, unsigned depth = 0);
};

struct YscInfo {
    std::string name;
    std::string codeSha256;
    std::string stringsSha256;
    std::string globalsSha256;
    std::uint32_t nameHash{};
    std::uint32_t codeSize{};
    std::uint32_t stringsSize{};
    std::uint32_t parameters{};
    std::uint32_t statics{};
    std::uint32_t globals{};
    std::uint32_t nativeCount{};
    std::uint32_t globalsSignature{};
    std::vector<std::uint64_t> nativeStored;
    std::vector<std::uint64_t> nativeRotated;
    Bytes code;
};

YscInfo InspectYsc(std::span<const std::uint8_t>);

struct Instruction {
    std::uint32_t offset{};
    std::uint32_t size{};
    std::uint32_t opcode{};
    std::vector<std::uint32_t> targets;
    int nativeIndex{-1};
    bool terminalBoundary{};
};

struct TerminalProofUnavailable : std::runtime_error {
    using std::runtime_error::runtime_error;
};

struct NativeCallOperand {
    std::uint32_t index{};
    std::uint32_t offset{};
    std::uint32_t arguments{};
    std::uint32_t returns{};
};

std::vector<NativeCallOperand> NativeOperandEvidence(const YscInfo&);
std::vector<Instruction> Decode(const YscInfo&);
std::string Disassemble(const YscInfo&, const std::vector<Instruction>&);
std::string FlowFingerprint(const YscInfo&, const std::vector<Instruction>&);

}
