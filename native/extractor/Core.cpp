#define NOMINMAX
#include <windows.h>
#include "Core.h"
#include "third_party/miniz/miniz_tinfl.h"
#include <algorithm>
#include <atomic>
#include <bit>
#include <iomanip>
#include <set>
#include <sstream>
#include <thread>

namespace aegis::extract {

static void Require(bool yes, const char* reason) {
    if (!yes)
        throw std::runtime_error(reason);
}

std::uint64_t Le(std::span<const std::uint8_t> bytes, std::uint64_t offset, unsigned width) {
    Require(width <= 8 && offset <= bytes.size() && width <= bytes.size() - offset, "Truncated scalar");
    std::uint64_t value{};
    for (unsigned i = 0; i < width; ++i)
        value |= std::uint64_t(bytes[static_cast<std::size_t>(offset) + i]) << (i * 8);
    return value;
}

std::string Json(const std::string& text) {
    constexpr char hex[] = "0123456789abcdef";
    std::string result;
    result.reserve(text.size() + 2);
    result += '"';
    for (unsigned char c : text) {
        if (c == '"' || c == '\\') {
            result += '\\';
            result += char(c);
        } else if (c < 32 || c >= 127) {
            result += "\\u00";
            result += hex[c >> 4];
            result += hex[c & 15];
        } else {
            result += char(c);
        }
    }
    result += '"';
    return result;
}

std::uint64_t ResourceSize(std::uint32_t flags) {
    std::uint64_t count =
        ((flags >> 27) & 1) +
        (((flags >> 26) & 1) << 1) +
        (((flags >> 25) & 1) << 2) +
        (((flags >> 24) & 1) << 3) +
        (((flags >> 17) & 127) << 4) +
        (((flags >> 11) & 63) << 5) +
        (((flags >> 7) & 15) << 6) +
        (((flags >> 5) & 3) << 7) +
        (((flags >> 4) & 1) << 8);
    return (std::uint64_t(0x200) << (flags & 15)) * count;
}

Bytes Inflate(std::span<const std::uint8_t> bytes, std::size_t expected) {
    Require(expected > 0 && expected <= MaxResource, "Invalid/oversized inflated size");
    Bytes output(expected);
    tinfl_decompressor state{};
    tinfl_init(&state);
    std::size_t inputSize = bytes.size();
    std::size_t outputSize = output.size();
    auto status = tinfl_decompress(
        &state, bytes.data(), &inputSize,
        output.data(), output.data(), &outputSize,
        TINFL_FLAG_USING_NON_WRAPPING_OUTPUT_BUF);
    Require(status == TINFL_STATUS_DONE && outputSize == expected, "Invalid/truncated DEFLATE or resource size mismatch");
    return output;
}

using OodleLZDecompressFn = std::intptr_t(WINAPI*)(
    const void*, std::intptr_t, void*, std::intptr_t,
    int, int, int, void*, std::intptr_t, void*, void*, void*, std::intptr_t, int);

static OodleLZDecompressFn g_oodleDecompress = nullptr;

bool TryInitOodle(const std::filesystem::path& gameDirectory) {
    if (g_oodleDecompress)
        return true;
    std::error_code ec;
    for (auto it = std::filesystem::directory_iterator(gameDirectory, ec); !ec && it != std::filesystem::directory_iterator(); it.increment(ec)) {
        if (!it->is_regular_file(ec))
            continue;
        auto name = it->path().filename().wstring();
        std::transform(name.begin(), name.end(), name.begin(), ::towlower);
        if (!name.starts_with(L"oo2core_") || !name.ends_with(L".dll"))
            continue;
        HMODULE mod = LoadLibraryExW(it->path().c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
        if (!mod)
            continue;
        auto fn = reinterpret_cast<OodleLZDecompressFn>(GetProcAddress(mod, "OodleLZ_Decompress"));
        if (fn) {
            g_oodleDecompress = fn;
            return true;
        }
        FreeLibrary(mod);
    }
    return false;
}

Bytes Decompress(std::span<const std::uint8_t> bytes, std::size_t expected) {
    try {
        return Inflate(bytes, expected);
    } catch (const std::exception&) {
        if (!g_oodleDecompress || expected == 0 || expected > MaxResource)
            throw;
        Bytes output(expected);
        auto decoded = g_oodleDecompress(
            bytes.data(), static_cast<std::intptr_t>(bytes.size()),
            output.data(), static_cast<std::intptr_t>(output.size()),
            1, 0, 0, nullptr, 0, nullptr, nullptr, nullptr, 0, 0);
        if (decoded != static_cast<std::intptr_t>(expected))
            throw std::runtime_error("Invalid DEFLATE/Oodle payload or resource size mismatch");
        return output;
    }
}

class File final : public Source {
    HANDLE file{INVALID_HANDLE_VALUE};
    std::uint64_t size{};

public:
    explicit File(const std::filesystem::path& path) {
        file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, FILE_FLAG_RANDOM_ACCESS, nullptr);
        if (file == INVALID_HANDLE_VALUE)
            throw std::runtime_error("Cannot lock input read-only");
        LARGE_INTEGER n{};
        if (!GetFileSizeEx(file, &n) || n.QuadPart < 0) {
            CloseHandle(file);
            file = INVALID_HANDLE_VALUE;
            throw std::runtime_error("Cannot size input");
        }
        size = static_cast<std::uint64_t>(n.QuadPart);
    }

    ~File() {
        if (file != INVALID_HANDLE_VALUE)
            CloseHandle(file);
    }

    std::uint64_t Size() const override { return size; }

    Bytes Read(std::uint64_t offset, std::uint64_t count) const override {
        Require(offset <= size && count <= size - offset && count <= MaxResource, "Archive read outside bounds/limit");
        Bytes data(static_cast<std::size_t>(count));
        LARGE_INTEGER at{};
        at.QuadPart = static_cast<LONGLONG>(offset);
        Require(SetFilePointerEx(file, at, nullptr, FILE_BEGIN) != 0, "Seek failed");
        std::size_t done{};
        while (done < data.size()) {
            DWORD read{};
            auto n = static_cast<DWORD>(std::min<std::size_t>(data.size() - done, 1024 * 1024));
            Require(::ReadFile(file, data.data() + done, n, &read, nullptr) != 0 && read == n, "Short archive read");
            done += read;
        }
        return data;
    }
};

class Memory final : public Source {
    Bytes bytes;

public:
    explicit Memory(Bytes data) : bytes(std::move(data)) {}

    std::uint64_t Size() const override { return bytes.size(); }

    Bytes Read(std::uint64_t at, std::uint64_t n) const override {
        Require(at <= bytes.size() && n <= bytes.size() - at && n <= MaxResource, "Nested archive read outside bounds");
        return Bytes(bytes.begin() + at, bytes.begin() + at + n);
    }
};

class Window final : public Source {
    std::shared_ptr<Source> parent;
    std::uint64_t offset{};
    std::uint64_t length{};

public:
    Window(std::shared_ptr<Source> p, std::uint64_t at, std::uint64_t n)
        : parent(std::move(p)), offset(at), length(n) {
        Require(at <= parent->Size() && n <= parent->Size() - at, "Invalid nested extent");
    }

    std::uint64_t Size() const override { return length; }

    Bytes Read(std::uint64_t at, std::uint64_t n) const override {
        Require(at <= length && n <= length - at, "Read outside nested archive");
        return parent->Read(offset + at, n);
    }
};

std::shared_ptr<Source> FileSource(const std::filesystem::path& path) {
    return std::make_shared<File>(path);
}

std::shared_ptr<Source> MemorySource(Bytes data) {
    return std::make_shared<Memory>(std::move(data));
}

static std::string SourceHash(const Source& source) {
    return Sha256Stream(source.Size(), [&](std::uint64_t at, std::uint64_t count) {
        return source.Read(at, count);
    });
}

static std::string Lower(std::string text) {
    for (char& c : text) {
        if (c >= 'A' && c <= 'Z')
            c = char(c + 32);
    }
    return text;
}

static std::string Name(std::span<const std::uint8_t> table, std::uint64_t at) {
    Require(at < table.size(), "Name offset outside table");
    std::string name;
    for (std::size_t i = static_cast<std::size_t>(at); i < table.size(); ++i) {
        auto c = table[i];
        if (!c) {
            Require(name.size() <= 255, "Name too long");
            Require(name != "." && name != ".." && name.find_first_of("/\\:") == std::string::npos, "Unsafe archive name");
            return name;
        }
        Require(c >= 32 && c < 127 && name.size() < 255, "Invalid archive name");
        name += char(c);
    }
    throw std::runtime_error("Unterminated archive name");
}

void Inventory::Traverse(std::shared_ptr<Source> source, const std::string& name,
                         const std::string& provenance, const Keys& keys, unsigned depth) {
    Archive archive{};
    archive.path = provenance;
    archive.status = "error";
    auto archiveIndex = archives.size();
    archives.push_back(archive);

    try {
        Require(depth <= 16, "Nested archive depth exceeded");
        Require(source->Size() <= UINT32_MAX, "RPF7 length exceeds supported NG identity range");

        if (hashArchives)
            archives[archiveIndex].sha256 = SourceHash(*source);

        auto header = source->Read(0, 16);
        Require(Le(header, 0, 4) == 0x52504637, "Not an RPF7 archive");
        auto count = Le(header, 4, 4);
        auto namesLength = Le(header, 8, 4);
        auto mode = static_cast<std::uint32_t>(Le(header, 12, 4));
        archives[archiveIndex].mode = mode;
        archives[archiveIndex].entries = static_cast<std::uint32_t>(count);

        Require(count > 0 && count <= 1000000 && namesLength > 0 && namesLength <= 16 * 1024 * 1024,
                "Invalid RPF table limits");

        auto entries = source->Read(16, count * 16);
        auto names = source->Read(16 + count * 16, namesLength);
        keys.Decrypt(entries, mode, name, static_cast<std::uint32_t>(source->Size()));
        keys.Decrypt(names, mode, name, static_cast<std::uint32_t>(source->Size()));

        struct Entry {
            std::string name;
            std::string path;
            std::uint64_t at{};
            std::uint64_t size{};
            std::uint64_t unpacked{};
            std::uint32_t a{};
            std::uint32_t b{};
            bool directory{};
            bool resource{};
            bool encrypted{};
            bool compressed{};
        };

        std::vector<Entry> all(static_cast<std::size_t>(count));
        for (std::size_t i = 0; i < all.size(); ++i) {
            auto bytes = std::span(entries).subspan(i * 16, 16);
            auto& e = all[i];
            auto marker = Le(bytes, 4, 4);
            e.directory = marker == 0x7fffff00;
            e.resource = !e.directory && (marker & 0x80000000) != 0;

            auto nameOffset = Le(bytes, 0, e.directory ? 4 : 2);
            e.name = Name(names, nameOffset);
            Require(i == 0 || !e.name.empty(), "Empty entry name");

            if (e.directory) {
                e.a = static_cast<std::uint32_t>(Le(bytes, 8, 4));
                e.b = static_cast<std::uint32_t>(Le(bytes, 12, 4));
                Require(e.a <= count && e.b <= count - e.a, "Directory index outside table");
            } else {
                e.size = Le(bytes, 2, 3);
                e.at = (Le(bytes, 5, 3) & (e.resource ? 0x7fffff : 0xffffff)) * 512;
                e.a = static_cast<std::uint32_t>(Le(bytes, 8, 4));
                e.b = static_cast<std::uint32_t>(Le(bytes, 12, 4));
                if (e.resource) {
                    e.unpacked = ResourceSize(e.a) + ResourceSize(e.b);
                    e.encrypted = Lower(e.name).ends_with(".ysc");
                    if (e.size == 0xffffff) {
                        auto h = source->Read(e.at, 16);
                        e.size = Le(h, 7, 1) | (Le(h, 14, 1) << 8) | (Le(h, 5, 1) << 16) | (Le(h, 2, 1) << 24);
                    }
                } else {
                    Require(e.b <= 1, "Unknown binary encryption flag");
                    e.encrypted = e.b == 1;
                    e.unpacked = e.a;
                    e.compressed = e.size != 0;
                    if (!e.size)
                        e.size = e.unpacked;
                }
                Require(e.at <= source->Size() && e.size <= source->Size() - e.at &&
                        (e.size == 0 || e.at >= 16 + count * 16 + namesLength),
                        "File extent outside archive/table overlap");
            }
        }

        Require(all[0].directory, "Root is not directory");
        std::vector<bool> visited(all.size());
        visited[0] = true;
        std::vector<std::size_t> queue{0};
        std::size_t next{};

        while (next < queue.size()) {
            auto i = queue[next++];
            auto& parent = all[i];
            std::set<std::string> siblings;
            for (std::uint64_t child = parent.a; child < std::uint64_t(parent.a) + parent.b; ++child) {
                Require(!visited[static_cast<std::size_t>(child)], "Cyclic or multiply-owned directory entry");
                auto& e = all[static_cast<std::size_t>(child)];
                Require(siblings.insert(Lower(e.name)).second, "Duplicate sibling name");
                visited[static_cast<std::size_t>(child)] = true;
                e.path = parent.path.empty() ? e.name : parent.path + "/" + e.name;
                if (e.directory)
                    queue.push_back(static_cast<std::size_t>(child));
            }
        }

        Require(std::all_of(visited.begin(), visited.end(), [](bool b) { return b; }), "Unreachable archive entries");
        archives[archiveIndex].status = "ok";

        struct PendingJob {
            DecodedScript item;
            Bytes raw;
            std::uint64_t size{};
            std::uint64_t unpacked{};
            std::uint32_t a{};
            std::uint32_t b{};
            bool resource{};
            bool encrypted{};
            bool compressed{};
            bool readOk{};
        };

        constexpr std::size_t kBatchSize = 64;
        std::vector<PendingJob> pending;
        pending.reserve(kBatchSize);

        auto flushBatch = [&] {
            if (pending.empty())
                return;

            auto decodeOne = [&](PendingJob& job) {
                if (!job.readOk)
                    return;
                try {
                    auto data = std::move(job.raw);
                    job.item.record.storedSha256 = Sha256(data);
                    if (job.resource) {
                        Require(data.size() >= 16, "Truncated resource prefix");
                        // Use RPF7 entry flags as authoritative; validate RSC7 header if present.
                        if (Le(data, 0, 4) == 0x37435352)
                            Require(Le(data, 8, 4) == job.a && Le(data, 12, 4) == job.b, "RSC7 and archive flags differ");
                        Bytes packed(data.begin() + 16, data.end());
                        if (job.encrypted)
                            keys.Decrypt(packed, (mode == 0 || mode == 0x4e45504f) ? 0 : mode, job.item.record.name, static_cast<std::uint32_t>(job.size));
                        data = Decompress(packed, static_cast<std::size_t>(job.unpacked));
                    } else {
                        if (job.encrypted)
                            keys.Decrypt(data, mode == 0x0ffffff9 ? mode : 0x0fefffff, job.item.record.name, static_cast<std::uint32_t>(job.unpacked));
                        if (job.compressed)
                            data = Decompress(data, static_cast<std::size_t>(job.unpacked));
                    }
                    job.item.record.size = data.size();
                    job.item.record.sha256 = Sha256(data);
                    job.item.data = std::move(data);
                    job.item.ready = true;
                } catch (const std::exception& error) {
                    job.item.record.error = error.what();
                }
            };

            const std::size_t hw = std::max<std::size_t>(1, std::thread::hardware_concurrency());
            const std::size_t workers = std::min(pending.size(), hw);
            if (workers <= 1) {
                for (auto& job : pending)
                    decodeOne(job);
            } else {
                std::atomic<std::size_t> nextJob{0};
                std::vector<std::thread> pool;
                pool.reserve(workers);
                for (std::size_t t = 0; t < workers; ++t) {
                    pool.emplace_back([&] {
                        for (;;) {
                            auto idx = nextJob.fetch_add(1, std::memory_order_relaxed);
                            if (idx >= pending.size())
                                break;
                            decodeOne(pending[idx]);
                        }
                    });
                }
                for (auto& th : pool)
                    th.join();
            }

            if (saveBatch) {
                std::vector<DecodedScript> items;
                items.reserve(pending.size());
                for (auto& job : pending)
                    items.push_back(std::move(job.item));
                saveBatch(items);
                for (auto& item : items)
                    scripts.push_back(std::move(item.record));
            } else {
                for (auto& job : pending) {
                    if (job.item.ready) {
                        try {
                            if (save)
                                save(job.item.record, job.item.data);
                            job.item.record.status = "ok";
                        } catch (const std::exception& error) {
                            job.item.record.error = error.what();
                        }
                    }
                    scripts.push_back(std::move(job.item.record));
                }
            }
            pending.clear();
        };

        for (auto& e : all) {
            if (e.directory)
                continue;
            auto lower = Lower(e.name);
            bool script = lower.ends_with(".ysc");
            bool nested = lower.ends_with(".rpf");
            if (!script && !nested)
                continue;

            if (nested) {
                flushBatch();
                try {
                    if (!e.resource && !e.encrypted && !e.compressed) {
                        Traverse(std::make_shared<Window>(source, e.at, e.size), e.name, provenance + "!" + e.path, keys, depth + 1);
                        continue;
                    }
                    auto data = source->Read(e.at, e.size);
                    if (e.resource) {
                        Require(data.size() >= 16, "Truncated resource prefix");
                        if (Le(data, 0, 4) == 0x37435352)
                            Require(Le(data, 8, 4) == e.a && Le(data, 12, 4) == e.b, "RSC7 and archive flags differ");
                        Bytes packed(data.begin() + 16, data.end());
                        if (e.encrypted)
                            keys.Decrypt(packed, (mode == 0 || mode == 0x4e45504f) ? 0 : mode, e.name, static_cast<std::uint32_t>(e.size));
                        data = Decompress(packed, static_cast<std::size_t>(e.unpacked));
                    } else {
                        if (e.encrypted)
                            keys.Decrypt(data, mode == 0x0ffffff9 ? mode : 0x0fefffff, e.name, static_cast<std::uint32_t>(e.unpacked));
                        if (e.compressed)
                            data = Decompress(data, static_cast<std::size_t>(e.unpacked));
                    }
                    Traverse(MemorySource(std::move(data)), e.name, provenance + "!" + e.path, keys, depth + 1);
                    continue;
                } catch (const std::exception& error) {
                    Archive failed{};
                    failed.path = provenance + "!" + e.path;
                    failed.status = "error";
                    failed.error = error.what();
                    archives.push_back(failed);
                    continue;
                }
            }

            PendingJob job{};
            job.item.record.name = e.name;
            job.item.record.path = e.path;
            job.item.record.archive = provenance;
            job.item.record.systemFlags = e.a;
            job.item.record.graphicsFlags = e.b;
            job.item.record.status = "error";
            job.size = e.size;
            job.unpacked = e.unpacked;
            job.a = e.a;
            job.b = e.b;
            job.resource = e.resource;
            job.encrypted = e.encrypted;
            job.compressed = e.compressed;
            try {
                job.raw = source->Read(e.at, e.size);
                job.readOk = true;
            } catch (const std::exception& error) {
                job.item.record.error = error.what();
            }
            pending.push_back(std::move(job));
            if (pending.size() >= kBatchSize)
                flushBatch();
        }

        flushBatch();
    } catch (const std::exception& error) {
        archives[archiveIndex].status = "error";
        archives[archiveIndex].error = error.what();
    }
}

YscInfo InspectYsc(std::span<const std::uint8_t> bytes) {
    Require(bytes.size() >= 0x80, "Truncated YSC header");
    YscInfo info;
    auto field = [&](unsigned at) { return static_cast<std::uint32_t>(Le(bytes, at, 4)); };

    info.codeSize = field(0x1c);
    info.stringsSize = field(0x70);
    info.parameters = field(0x20);
    info.statics = field(0x24);
    info.globals = field(0x28);
    info.nativeCount = field(0x2c);
    info.globalsSignature = field(0x18);
    info.nameHash = field(0x58);

    Require(info.codeSize > 0 && info.codeSize <= MaxResource &&
            info.stringsSize <= MaxResource && info.nativeCount <= 65536,
            "YSC metadata limits exceeded");
    Require(info.parameters <= info.statics, "Parameter count exceeds statics");

    auto pointer = [&](std::uint64_t raw, std::uint64_t length) {
        Require((raw & ~std::uint64_t(0xffffff)) == 0x50000000, "Unsupported resource pointer tag");
        auto at = raw & 0xffffff;
        Require(at <= bytes.size() && length <= bytes.size() - at, "Resource pointer outside copied bytes");
        return at;
    };

    auto table = [&](unsigned fieldAt, std::uint64_t count, unsigned width) {
        if (count == 0)
            return std::uint64_t(0);
        return pointer(Le(bytes, fieldAt, 8), count * width);
    };

    table(0x30, info.statics, 8);

    // +0x38 points to a page table of 0x4000-qword pages; upper bits of globals hold the block index.
    const auto globalCount = info.globals & 0x3ffffu;
    Bytes initializedGlobals;
    initializedGlobals.reserve(std::size_t(globalCount) * 8);
    const auto globalPages = (std::uint64_t(globalCount) + 0x3fff) / 0x4000;
    auto globalTable = table(0x38, globalPages, 8);
    for (std::uint64_t i = 0; i < globalPages; ++i) {
        auto cells = std::min<std::uint64_t>(0x4000, std::uint64_t(globalCount) - i * 0x4000);
        auto offset = pointer(Le(bytes, globalTable + i * 8, 8), cells * 8);
        initializedGlobals.insert(initializedGlobals.end(), bytes.begin() + offset, bytes.begin() + offset + cells * 8);
    }
    info.globalsSha256 = Sha256(initializedGlobals);

    auto pages = [&](unsigned at, std::uint32_t length) {
        Bytes joined;
        if (!length)
            return joined;
        auto count = (std::uint64_t(length) + 0x3fff) / 0x4000;
        auto base = table(at, count, 8);
        joined.reserve(length);
        for (std::uint64_t i = 0; i < count; ++i) {
            auto size = std::min<std::uint64_t>(0x4000, length - i * 0x4000);
            auto offset = pointer(Le(bytes, base + i * 8, 8), size);
            joined.insert(joined.end(), bytes.begin() + offset, bytes.begin() + offset + size);
        }
        return joined;
    };

    info.code = pages(0x10, info.codeSize);
    info.codeSha256 = Sha256(info.code);
    info.stringsSha256 = Sha256(pages(0x68, info.stringsSize));

    auto nameOffset = pointer(Le(bytes, 0x60, 8), 1);
    info.name = Name(bytes, nameOffset);
    Require(!info.name.empty(), "Missing script identity");

    auto natives = table(0x40, info.nativeCount, 8);
    for (std::uint32_t i = 0; i < info.nativeCount; ++i) {
        auto stored = Le(bytes, natives + std::uint64_t(i) * 8, 8);
        info.nativeStored.push_back(stored);
        info.nativeRotated.push_back(std::rotl(stored, int((info.codeSize + i) & 63)));
    }
    return info;
}

}
