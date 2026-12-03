#define NOMINMAX
#include <windows.h>
#include "Core.h"
#include <algorithm>
#include <atomic>
#include <fstream>
#include <iostream>
#include <map>
#include <set>
#include <sstream>
#include <thread>

namespace fs = std::filesystem;
using namespace aegis::extract;

static fs::path NewOutput(const fs::path& requested) {
    auto absolute = fs::absolute(requested);
    if (absolute.filename().empty() || absolute.filename() == L"." || absolute.filename() == L"..")
        throw std::runtime_error("Output needs a new final component");
    return fs::canonical(absolute.parent_path()) / absolute.filename();
}

static bool Within(const fs::path& child, const fs::path& parent) {
    auto a = child.begin();
    auto b = parent.begin();
    for (; b != parent.end(); ++a, ++b) {
        if (a == child.end())
            return false;
        auto x = a->wstring();
        auto y = b->wstring();
        std::transform(x.begin(), x.end(), x.begin(), ::towlower);
        std::transform(y.begin(), y.end(), y.begin(), ::towlower);
        if (x != y)
            return false;
    }
    return true;
}

static void RejectGameDestination(const fs::path& path) {
    for (auto at = path; !at.empty();) {
        if (fs::exists(at / "GTA5.exe") || fs::exists(at / "GTA5_Enhanced.exe"))
            throw std::runtime_error("Output cannot be in a GTA installation");
        auto parent = at.parent_path();
        if (parent == at)
            break;
        at = parent;
    }
}

static void Write(const fs::path& path, std::span<const std::uint8_t> bytes) {
    HANDLE file = CreateFileW(path.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE)
        throw std::runtime_error("Cannot create output without overwrite");
    std::size_t at{};
    while (at < bytes.size()) {
        DWORD done{};
        auto n = static_cast<DWORD>(std::min<std::size_t>(1024 * 1024, bytes.size() - at));
        if (!WriteFile(file, bytes.data() + at, n, &done, nullptr) || done != n) {
            CloseHandle(file);
            throw std::runtime_error("Output write failed");
        }
        at += done;
    }
    if (!CloseHandle(file))
        throw std::runtime_error("Output close failed");
}

static void Write(const fs::path& path, const std::string& text) {
    Write(path, std::span(reinterpret_cast<const std::uint8_t*>(text.data()), text.size()));
}

static std::string Hex64(std::uint64_t value) {
    std::ostringstream text;
    text << "0x" << std::hex << value;
    return text.str();
}

static std::string FileVersion(const fs::path& path) {
    DWORD ignored{};
    auto size = GetFileVersionInfoSizeW(path.c_str(), &ignored);
    if (!size)
        return "";
    Bytes bytes(size);
    if (!GetFileVersionInfoW(path.c_str(), 0, size, bytes.data()))
        throw std::runtime_error("Cannot read game file version");
    VS_FIXEDFILEINFO* info{};
    UINT length{};
    if (!VerQueryValueW(bytes.data(), L"\\", reinterpret_cast<void**>(&info), &length) ||
        length < sizeof(*info) || info->dwSignature != 0xfeef04bd) {
        throw std::runtime_error("Invalid version info");
    }
    return std::to_string(HIWORD(info->dwFileVersionMS)) + "." +
           std::to_string(LOWORD(info->dwFileVersionMS)) + "." +
           std::to_string(HIWORD(info->dwFileVersionLS)) + "." +
           std::to_string(LOWORD(info->dwFileVersionLS));
}

static std::string Analysis(const YscInfo& y, bool decode = true) {
    std::ostringstream s;
    s << "{\n  \"schema\":1,\"script\":" << Json(y.name)
      << ",\"nameHash\":" << Json(Hex64(y.nameHash))
      << ",\"codeSize\":" << y.codeSize
      << ",\"stringsSize\":" << y.stringsSize
      << ",\"parameters\":" << y.parameters
      << ",\"statics\":" << y.statics
      << ",\"globalsRaw\":" << y.globals
      << ",\"globalBlock\":" << (y.globals >> 18)
      << ",\"globalCellCount\":" << (y.globals & 0x3ffffu)
      << ",\"globalsSha256\":" << Json(y.globalsSha256)
      << ",\"globalsSignature\":" << y.globalsSignature
      << ",\"codeSha256\":" << Json(y.codeSha256)
      << ",\"stringsSha256\":" << Json(y.stringsSha256)
      << ",\"nativeIdentityPolicy\":\"rotated-table-values-not-canonical-identities\",\n  \"natives\":[";

    for (std::size_t i = 0; i < y.nativeStored.size(); ++i) {
        if (i)
            s << ',';
        s << "\n    {\"index\":" << i
          << ",\"stored\":" << Json(Hex64(y.nativeStored[i]))
          << ",\"rotated\":" << Json(Hex64(y.nativeRotated[i]))
          << ",\"canonical\":null,\"confidence\":\"unidentified\",\"provenance\":\"YSC table and code-length rotation\"}";
    }
    s << "\n  ]";

    if (!decode) {
        s << ",\"bytecodeStatus\":\"not-requested\"\n}\n";
        return s.str();
    }

    try {
        auto code = Decode(y);
        bool terminal = std::any_of(code.begin(), code.end(), [](const auto& i) { return i.terminalBoundary; });
        s << ",\"bytecodeStatus\":\"decoded\",\"flowFingerprintPolicy\":"
          << Json(terminal ? "opsize-branchordinals-native-shape-terminal-v2" : "opsize-branchordinals-native-shape-v1")
          << ",\"flowFingerprint\":" << Json(FlowFingerprint(y, code))
          << ",\"instructionCount\":" << code.size()
          << ",\"instructions\":[";

        bool firstInstruction = true;
        for (std::size_t n = 0; n < code.size(); ++n) {
            const auto& i = code[n];
            if (i.nativeIndex < 0 && i.targets.empty() && i.opcode != 45 && i.opcode != 46 &&
                !(i.opcode >= 55 && i.opcode <= 60) && !(i.opcode >= 76 && i.opcode <= 84) &&
                !(i.opcode >= 94 && i.opcode <= 99)) {
                continue;
            }
            if (!firstInstruction)
                s << ',';
            firstInstruction = false;

            s << "{\"ordinal\":" << n
              << ",\"offset\":" << i.offset
              << ",\"opcode\":" << i.opcode
              << ",\"size\":" << i.size
              << ",\"nativeIndex\":" << i.nativeIndex
              << ",\"targets\":[";
            for (std::size_t k = 0; k < i.targets.size(); ++k) {
                if (k)
                    s << ',';
                s << i.targets[k];
            }
            s << ']';
            if (i.terminalBoundary)
                s << ",\"terminalBoundary\":true,\"reachability\":\"proven-unreachable-under-conservative-static-roots\"";
            if (i.opcode == 44)
                s << ",\"argumentCount\":" << (unsigned(y.code[i.offset + 1]) >> 2)
                  << ",\"returnCount\":" << (unsigned(y.code[i.offset + 1]) & 3);
            if ((i.opcode >= 55 && i.opcode <= 60) || (i.opcode >= 76 && i.opcode <= 84) || (i.opcode >= 94 && i.opcode <= 99))
                s << ",\"referenceIndex\":" << Le(y.code, i.offset + 1, i.size - 1);
            if (i.opcode == 45)
                s << ",\"parameterCount\":" << unsigned(y.code[i.offset + 1])
                  << ",\"frameSlots\":" << Le(y.code, i.offset + 2, 2);
            s << '}';
        }
        s << ']';

        s << ",\"functionEntries\":[";
        bool first = true;
        for (const auto& i : code) {
            if (i.opcode == 45) {
                if (!first)
                    s << ',';
                first = false;
                s << i.offset;
            }
        }
        s << ']';

        std::vector<std::size_t> entries;
        for (std::size_t n = 0; n < code.size(); ++n) {
            if (code[n].opcode == 45)
                entries.push_back(n);
        }
        entries.push_back(code.size());

        s << ",\"functionSpanPolicy\":\"ENTER-delimited spans; structural candidates, not source-level equivalence\",\"functionSpans\":[";
        for (std::size_t n = 0; n + 1 < entries.size(); ++n) {
            if (n)
                s << ',';
            auto firstIndex = entries[n];
            auto lastIndex = entries[n + 1];
            auto start = code[firstIndex].offset;
            auto end = lastIndex == code.size() ? y.code.size() : code[lastIndex].offset;
            std::ostringstream normalized;
            for (auto index = firstIndex; index < lastIndex; ++index) {
                auto& instruction = code[index];
                normalized << instruction.opcode << ':' << instruction.size;
                if (instruction.opcode == 44)
                    normalized << ':' << unsigned(y.code[instruction.offset + 1]);
                for (auto target : instruction.targets) {
                    auto found = std::lower_bound(
                        code.begin(), code.end(), target,
                        [](const auto& item, std::uint32_t offset) { return item.offset < offset; });
                    auto ordinal = static_cast<std::size_t>(found - code.begin());
                    if (ordinal >= firstIndex && ordinal < lastIndex)
                        normalized << ':' << (ordinal - firstIndex);
                    else
                        normalized << ":external";
                }
                normalized << ';';
            }
            auto text = normalized.str();
            s << "{\"entry\":" << start
              << ",\"end\":" << end
              << ",\"exactSha256\":" << Json(Sha256(std::span(y.code).subspan(start, end - start)))
              << ",\"structuralSha256\":" << Json(Sha256(std::span(reinterpret_cast<const std::uint8_t*>(text.data()), text.size())))
              << ",\"confidence\":\"structural-candidate-only\"}";
        }
        s << ']';
    } catch (const std::exception& e) {
        s << ",\"bytecodeStatus\":\"rejected\",\"bytecodeError\":" << Json(e.what());
    }
    s << "\n}\n";
    return s.str();
}

static std::string Validation(const YscInfo& y) {
    auto code = Decode(y);
    auto metadata = Analysis(y, false);
    metadata.resize(metadata.rfind(",\"bytecodeStatus\""));

    std::ostringstream s;
    s << metadata << ",\"bytecodeStatus\":\"decoded\"";
    bool terminal = std::any_of(code.begin(), code.end(), [](const auto& i) { return i.terminalBoundary; });
    s << ",\"validationStatus\":\"VERIFIED\",\"validationScope\":\"copied-resource-structural-only-not-runtime\",\"flowFingerprintPolicy\":"
      << Json(terminal ? "opsize-branchordinals-native-shape-terminal-v2" : "opsize-branchordinals-native-shape-v1")
      << ",\"flowFingerprint\":" << Json(FlowFingerprint(y, code))
      << ",\"nativeTableStoredSha256\":" << Json(Sha256(std::span(reinterpret_cast<const std::uint8_t*>(y.nativeStored.data()), y.nativeStored.size() * 8)))
      << ",\"nativeTableRotatedSha256\":" << Json(Sha256(std::span(reinterpret_cast<const std::uint8_t*>(y.nativeRotated.data()), y.nativeRotated.size() * 8)))
      << ",\"instructionCount\":" << code.size()
      << ",\"nativeCalls\":[";

    bool first = true;
    for (const auto& i : code) {
        if (i.nativeIndex >= 0) {
            if (!first)
                s << ',';
            first = false;
            s << '[' << i.nativeIndex << ',' << i.offset << ','
              << (unsigned(y.code[i.offset + 1]) >> 2) << ','
              << (unsigned(y.code[i.offset + 1]) & 3) << ']';
        }
    }

    s << "],\"terminalArtifacts\":[";
    first = true;
    for (const auto& i : code) {
        if (i.terminalBoundary) {
            if (!first)
                s << ',';
            first = false;
            s << "{\"offset\":" << i.offset
              << ",\"target\":" << y.code.size()
              << ",\"opcode\":85,\"status\":\"VERIFIED\",\"scope\":\"unreachable-static-artifact-only\"}";
        }
    }

    s << "],\"waitCalls\":[";
    first = true;
    std::uint32_t owner{};
    std::set<std::uint32_t> waitOwners;
    for (std::size_t n = 0; n < code.size(); ++n) {
        const auto& i = code[n];
        if (i.opcode == 45)
            owner = i.offset;
        if (i.nativeIndex >= 0 && y.nativeRotated[static_cast<std::size_t>(i.nativeIndex)] == 0x4ede34fbadd967a6ull) {
            waitOwners.insert(owner);
            if (!first)
                s << ',';
            first = false;
            s << "{\"offset\":" << i.offset
              << ",\"ownerEnter\":" << owner
              << ",\"tableIndex\":" << i.nativeIndex
              << ",\"immediateZero\":" << (n && code[n - 1].opcode == 113 ? "true" : "false") << '}';
        }
    }

    s << "],\"waitOwnerCallers\":[";
    first = true;
    for (const auto& i : code) {
        if (i.opcode == 93 && waitOwners.contains(i.targets.front())) {
            if (!first)
                s << ',';
            first = false;
            s << '[' << i.offset << ',' << i.targets.front() << ']';
        }
    }
    s << "]}\n";
    return s.str();
}

int wmain(int argc, wchar_t** argv) {
    try {
        if (argc == 3 && std::wstring(argv[1]) == L"--check-keys") {
            auto target = fs::canonical(argv[2]);
            auto probe = Keys::Probe(target);
            std::cout << "{\"aes\":" << (probe.aesFound ? "true" : "false")
                      << ",\"ngKeys\":" << probe.ngKeysFound
                      << ",\"ngKeysTotal\":101"
                      << ",\"ngTables\":" << probe.ngTablesFound
                      << ",\"ngTablesTotal\":272"
                      << ",\"lut\":" << (probe.lutFound ? "true" : "false")
                      << ",\"complete\":" << (probe.Complete() ? "true" : "false")
                      << ",\"summary\":" << Json(probe.Summary()) << "}\n";
            return probe.Complete() ? 0 : 2;
        }

        if (argc == 5 && std::wstring(argv[1]) == L"--validate" && std::wstring(argv[3]) == L"--output") {
            auto input = fs::canonical(argv[2]);
            auto destination = NewOutput(argv[4]);
            if (fs::exists(destination) || Within(input, destination))
                throw std::runtime_error("Validation output must be new and separate");
            RejectGameDestination(destination);

            auto info = InspectYsc(ReadFile(input));
            std::string output;
            std::string error;
            int status{};
            bool operandsAvailable{};
            std::vector<NativeCallOperand> operands;

            try {
                output = Validation(info);
            } catch (const TerminalProofUnavailable& e) {
                error = e.what();
                status = 2;
                try {
                    operands = NativeOperandEvidence(info);
                    operandsAvailable = true;
                } catch (const std::exception&) {
                }
            } catch (const std::exception& e) {
                error = e.what();
                status = 2;
            }

            if (status) {
                output = Analysis(info, false);
                output.resize(output.rfind(",\"bytecodeStatus\""));
                output += ",\"bytecodeStatus\":\"rejected\",\"validationStatus\":\"REJECTED\",\"validationError\":" +
                          Json(error) + ",\"nativeCalls\":";
                if (operandsAvailable) {
                    std::ostringstream calls;
                    calls << '[';
                    bool first = true;
                    for (const auto& i : operands) {
                        if (!first)
                            calls << ',';
                        first = false;
                        calls << '[' << i.index << ',' << i.offset << ',' << i.arguments << ',' << i.returns << ']';
                    }
                    calls << ']';
                    output += calls.str();
                } else {
                    output += "null";
                }
                output += ",\"nativeCallEvidenceScope\":" +
                          Json(operandsAvailable ? "bounded static operands only; control flow remains REJECTED" : "unavailable") +
                          ",\"validationScope\":\"checked header/operand facts; control-flow proof unavailable\"}\n";
            }

            fs::create_directories(destination);
            Write(destination / "validation.json", output);
            return status;
        }

        if (argc == 5 &&
            (std::wstring(argv[1]) == L"--inspect" || std::wstring(argv[1]) == L"--inspect-analysis") &&
            std::wstring(argv[3]) == L"--output") {
            auto input = fs::canonical(argv[2]);
            auto destination = NewOutput(argv[4]);
            if (fs::exists(destination) || Within(input, destination))
                throw std::runtime_error("Inspection output must be new and separate from input");
            RejectGameDestination(destination);

            auto info = InspectYsc(ReadFile(input));
            fs::create_directories(destination);
            Write(destination / "analysis.json", Analysis(info));
            try {
                auto decoded = Decode(info);
                if (std::wstring(argv[1]) == L"--inspect")
                    Write(destination / "disassembly.txt", Disassemble(info, decoded));
            } catch (const std::exception& e) {
                std::cerr << "Bytecode rejected: " << e.what() << '\n';
                return 2;
            }
            std::cout << "Inspection complete\n";
            return 0;
        }

        fs::path gta, output, keySource, keyDirectory;
        std::vector<fs::path> requested;
        bool analyze{};
        bool skipArchiveHashes{};

        for (int i = 1; i < argc; ++i) {
            std::wstring option = argv[i];
            if (option == L"--help") {
                std::cout
                    << "ScriptRipper.Extractor --gta DIR --output NEW-DIR [--archive RELATIVE-RPF ...] "
                       "[--key-source LOCAL-EXE-OR-DUMP | --keys LOCAL-DIR] [--analyze] [--skip-archive-hashes]\n"
                    << "ScriptRipper.Extractor --inspect DECODED.ysc --output NEW-DIR\n"
                    << "ScriptRipper.Extractor --check-keys LOCAL-EXE-OR-DUMP-OR-DIR\n"
                    << "Read-only GTA V RPF7 script extractor. Outputs must not already exist.\n";
                return 0;
            }
            if (option == L"--analyze") { analyze = true; continue; }
            if (option == L"--skip-archive-hashes") { skipArchiveHashes = true; continue; }
            if (i + 1 >= argc)
                throw std::runtime_error("Option value missing");
            fs::path value = argv[++i];
            if (option == L"--gta") gta = value;
            else if (option == L"--output") output = value;
            else if (option == L"--key-source") keySource = value;
            else if (option == L"--keys") keyDirectory = value;
            else if (option == L"--archive") requested.push_back(value);
            else throw std::runtime_error("Unknown option");
        }

        if (gta.empty() || output.empty() || (!keySource.empty() && !keyDirectory.empty()))
            throw std::runtime_error("Specify --gta and --output, at most one key source");

        gta = fs::canonical(gta);
        output = NewOutput(output);
        if (Within(output, gta) || Within(gta, output) || fs::exists(output))
            throw std::runtime_error("Output must be new and separate from game tree");
        RejectGameDestination(output);

        if (!keySource.empty()) {
            keySource = fs::canonical(keySource);
            if (Within(keySource, output))
                throw std::runtime_error("Output overlaps key source");
        }
        if (!keyDirectory.empty()) {
            keyDirectory = fs::canonical(keyDirectory);
            if (Within(keyDirectory, output))
                throw std::runtime_error("Output overlaps keys");
        }

        std::vector<fs::path> archives;
        if (requested.empty()) {
            for (fs::recursive_directory_iterator it(gta, fs::directory_options::none), end; it != end; ++it) {
                if (fs::is_symlink(it->symlink_status())) {
                    if (it->is_directory())
                        it.disable_recursion_pending();
                    continue;
                }
                if (!it->is_regular_file())
                    continue;
                auto ext = it->path().extension().wstring();
                std::transform(ext.begin(), ext.end(), ext.begin(), ::towlower);
                if (ext == L".rpf") {
                    auto path = fs::canonical(it->path());
                    if (!Within(path, gta))
                        throw std::runtime_error("Archive outside game tree");
                    archives.push_back(path);
                }
            }
        } else {
            for (auto& item : requested) {
                if (item.is_absolute())
                    throw std::runtime_error("Archive filters must be relative to game");
                auto path = fs::canonical(gta / item);
                if (!Within(path, gta))
                    throw std::runtime_error("Archive outside game tree");
                archives.push_back(path);
            }
        }

        std::sort(archives.begin(), archives.end());
        archives.erase(std::unique(archives.begin(), archives.end()), archives.end());
        if (archives.empty())
            throw std::runtime_error("No RPF archives found");

        std::cout << "Archive files: " << archives.size() << "\n";
        Keys keys;
        std::string keySourceHash;
        std::string keyError;
        fs::path executable;
        std::string gameEdition;
        if (fs::exists(gta / "GTA5_Enhanced.exe")) {
            executable = gta / "GTA5_Enhanced.exe";
            gameEdition = "enhanced";
        } else if (fs::exists(gta / "GTA5.exe")) {
            executable = gta / "GTA5.exe";
            gameEdition = "legacy";
        }
        std::string gameHash = !executable.empty() ? Sha256File(executable) : "";
        std::string gameVersion = !executable.empty() ? FileVersion(executable) : "";
        TryInitOodle(gta);

        try {
            if (!keyDirectory.empty()) {
                keys = Keys::Load(keyDirectory);
            } else if (!keySource.empty()) {
                std::cout << "Locating key material in local executable...\n";
                keySourceHash = Sha256File(keySource);
                keys = Keys::Discover(keySource);
            }
        } catch (const std::exception& e) {
            keyError = e.what();
            std::cerr << "Key discovery: " << keyError << "\n";
        }

        fs::create_directories(output / "objects");
        fs::create_directories(output / "analysis");

        Inventory inventory;
        inventory.hashArchives = !skipArchiveHashes;
        std::map<std::string, std::string> seen;

        inventory.saveBatch = [&](std::vector<DecodedScript>& batch) {
            std::vector<std::size_t> unique;
            unique.reserve(batch.size());
            for (std::size_t i = 0; i < batch.size(); ++i) {
                auto& item = batch[i];
                if (!item.ready)
                    continue;
                auto& script = item.record;
                script.output = "objects/" + script.sha256 + ".ysc";
                auto prior = seen.find(script.sha256);
                if (prior != seen.end()) {
                    script.duplicateOf = prior->second;
                    script.analysisStatus = "see-duplicate-analysis";
                    script.status = "ok";
                    continue;
                }
                seen[script.sha256] = script.archive + "!" + script.path;
                unique.push_back(i);
            }

            auto saveOne = [&](DecodedScript& item) {
                auto& script = item.record;
                const auto& bytes = item.data;
                try {
                    Write(output / script.output, bytes);
                    try {
                        auto info = InspectYsc(bytes);
                        Write(output / "analysis" / (script.sha256 + ".json"), Analysis(info, analyze));
                        if (!analyze) {
                            script.analysisStatus = "metadata-only";
                            script.status = "ok";
                            return;
                        }
                        try {
                            auto code = Decode(info);
                            Write(output / "analysis" / (script.sha256 + ".ysc.txt"), Disassemble(info, code));
                            script.analysisStatus = "decoded";
                        } catch (const std::exception& e) {
                            script.analysisStatus = "bytecode-rejected";
                            script.analysisError = e.what();
                        }
                    } catch (const std::exception& e) {
                        script.analysisStatus = "resource-rejected";
                        script.analysisError = e.what();
                        Write(output / "analysis" / (script.sha256 + ".json"),
                              std::string("{\"schema\":1,\"bytecodeStatus\":\"resource-rejected\",\"resourceError\":") + Json(e.what()) + "}\n");
                    }
                    script.status = "ok";
                } catch (const std::exception& e) {
                    script.error = e.what();
                }
            };

            const std::size_t hw = std::max<std::size_t>(1, std::thread::hardware_concurrency());
            const std::size_t workers = std::min(unique.size(), hw);
            if (workers <= 1) {
                for (auto idx : unique)
                    saveOne(batch[idx]);
            } else {
                std::atomic<std::size_t> next{0};
                std::vector<std::thread> pool;
                pool.reserve(workers);
                for (std::size_t t = 0; t < workers; ++t) {
                    pool.emplace_back([&] {
                        for (;;) {
                            auto pos = next.fetch_add(1, std::memory_order_relaxed);
                            if (pos >= unique.size())
                                break;
                            saveOne(batch[unique[pos]]);
                        }
                    });
                }
                for (auto& th : pool)
                    th.join();
            }
        };

        for (const auto& path : archives) {
            auto relative = fs::relative(path, gta).generic_string();
            std::cout << "Reading " << relative << std::endl;
            try {
                auto source = FileSource(path);
                inventory.Traverse(source, path.filename().string(), relative, keys);
            } catch (const std::exception& e) {
                Archive failed{};
                failed.path = relative;
                failed.error = e.what();
                failed.status = "error";
                inventory.archives.push_back(failed);
            }
        }

        std::sort(inventory.archives.begin(), inventory.archives.end(),
                  [](const auto& a, const auto& b) { return a.path < b.path; });
        std::sort(inventory.scripts.begin(), inventory.scripts.end(),
                  [](const auto& a, const auto& b) { return std::tie(a.archive, a.path) < std::tie(b.archive, b.path); });

        std::ostringstream manifest;
        manifest << "{\n\"schema\":1,\"tool\":\"ScriptRipper.Extractor\",\"overlaySelection\":\"none-all-observed-versions-preserved\",\"gameEdition\":"
                 << Json(gameEdition) << ",\"gameExeSha256\":"
                 << Json(gameHash) << ",\"gameFileVersion\":" << Json(gameVersion)
                 << ",\"keySourceSha256\":" << Json(keySourceHash)
                 << ",\"keyError\":" << Json(keyError)
                 << ",\n\"archiveHashPolicy\":" << Json(skipArchiveHashes ? "not-requested" : "full-sha256")
                 << ",\n\"archives\":[";

        std::size_t errors{};
        std::size_t ok{};
        std::size_t analysisRejected{};

        for (std::size_t i = 0; i < inventory.archives.size(); ++i) {
            auto& a = inventory.archives[i];
            if (i)
                manifest << ',';
            manifest << "\n{\"path\":" << Json(a.path)
                     << ",\"sha256\":" << Json(a.sha256)
                     << ",\"mode\":" << a.mode
                     << ",\"entries\":" << a.entries
                     << ",\"status\":" << Json(a.status)
                     << ",\"error\":" << Json(a.error) << '}';
            if (a.status != "ok")
                ++errors;
        }

        manifest << "\n],\n\"scripts\":[";
        for (std::size_t i = 0; i < inventory.scripts.size(); ++i) {
            auto& s = inventory.scripts[i];
            if (i)
                manifest << ',';
            manifest << "\n{\"name\":" << Json(s.name)
                     << ",\"archive\":" << Json(s.archive)
                     << ",\"path\":" << Json(s.path)
                     << ",\"status\":" << Json(s.status)
                     << ",\"error\":" << Json(s.error)
                     << ",\"sha256\":" << Json(s.sha256)
                     << ",\"storedSha256\":" << Json(s.storedSha256)
                     << ",\"decodedSize\":" << s.size
                     << ",\"systemFlags\":" << s.systemFlags
                     << ",\"graphicsFlags\":" << s.graphicsFlags
                     << ",\"duplicateOf\":" << Json(s.duplicateOf)
                     << ",\"output\":" << Json(s.output)
                     << ",\"analysisStatus\":" << Json(s.analysisStatus)
                     << ",\"analysisError\":" << Json(s.analysisError) << '}';
            if (s.status == "ok")
                ++ok;
            else
                ++errors;
            if (s.analysisStatus.ends_with("rejected"))
                ++analysisRejected;
        }

        manifest << "\n],\"summary\":{\"extracted\":" << ok
                 << ",\"unique\":" << seen.size()
                 << ",\"errors\":" << errors
                 << ",\"analysisRejected\":" << analysisRejected << "}\n}\n";

        Write(output / "manifest.json", manifest.str());
        std::cout << "Extracted " << ok << ", unique " << seen.size()
                  << ", extraction errors " << errors
                  << ", analysis rejected " << analysisRejected << "\n";
        return (errors || analysisRejected) ? 2 : 0;
    } catch (const std::exception& e) {
        std::cerr << "Extraction rejected: " << e.what() << "\n";
        return 1;
    }
}
