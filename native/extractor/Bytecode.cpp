#include "Core.h"
#include <algorithm>
#include <iomanip>
#include <sstream>
#include <string_view>

namespace aegis::extract {

static constexpr std::string_view Names[] = {
    "NOP", "IADD", "ISUB", "IMUL", "IDIV", "IMOD", "INOT", "INEG", "IEQ", "INE", "IGT", "IGE", "ILT", "ILE",
    "FADD", "FSUB", "FMUL", "FDIV", "FMOD", "FNEG", "FEQ", "FNE", "FGT", "FGE", "FLT", "FLE", "VADD", "VSUB", "VMUL", "VDIV", "VNEG",
    "IAND", "IOR", "IXOR", "I2F", "F2I", "F2V", "PUSH_CONST_U8", "PUSH_CONST_U8_U8", "PUSH_CONST_U8_U8_U8", "PUSH_CONST_U32", "PUSH_CONST_F", "DUP", "DROP", "NATIVE", "ENTER", "LEAVE",
    "LOAD", "STORE", "STORE_REV", "LOAD_N", "STORE_N", "ARRAY_U8", "ARRAY_U8_LOAD", "ARRAY_U8_STORE", "LOCAL_U8", "LOCAL_U8_LOAD", "LOCAL_U8_STORE", "STATIC_U8", "STATIC_U8_LOAD", "STATIC_U8_STORE", "IADD_U8", "IMUL_U8", "IOFFSET", "IOFFSET_U8", "IOFFSET_U8_LOAD", "IOFFSET_U8_STORE",
    "PUSH_CONST_S16", "IADD_S16", "IMUL_S16", "IOFFSET_S16", "IOFFSET_S16_LOAD", "IOFFSET_S16_STORE", "ARRAY_U16", "ARRAY_U16_LOAD", "ARRAY_U16_STORE", "LOCAL_U16", "LOCAL_U16_LOAD", "LOCAL_U16_STORE", "STATIC_U16", "STATIC_U16_LOAD", "STATIC_U16_STORE", "GLOBAL_U16", "GLOBAL_U16_LOAD", "GLOBAL_U16_STORE",
    "J", "JZ", "IEQ_JZ", "INE_JZ", "IGT_JZ", "IGE_JZ", "ILT_JZ", "ILE_JZ", "CALL", "STATIC_U24", "STATIC_U24_LOAD", "STATIC_U24_STORE", "GLOBAL_U24", "GLOBAL_U24_LOAD", "GLOBAL_U24_STORE", "PUSH_CONST_U24", "SWITCH", "STRING", "STRINGHASH", "TEXT_LABEL_ASSIGN_STRING", "TEXT_LABEL_ASSIGN_INT", "TEXT_LABEL_APPEND_STRING", "TEXT_LABEL_APPEND_INT", "TEXT_LABEL_COPY", "CATCH", "THROW", "CALLINDIRECT",
    "PUSH_CONST_M1", "PUSH_CONST_0", "PUSH_CONST_1", "PUSH_CONST_2", "PUSH_CONST_3", "PUSH_CONST_4", "PUSH_CONST_5", "PUSH_CONST_6", "PUSH_CONST_7", "PUSH_CONST_FM1", "PUSH_CONST_F0", "PUSH_CONST_F1", "PUSH_CONST_F2", "PUSH_CONST_F3", "PUSH_CONST_F4", "PUSH_CONST_F5", "PUSH_CONST_F6", "PUSH_CONST_F7", "IS_BIT_SET"
};
static_assert(std::size(Names) == 131);

static unsigned Length(unsigned op) {
    if (op <= 36 || op == 42 || op == 43 || (op >= 47 && op <= 51) || op == 63 || op == 102 || op == 103 || op >= 108)
        return 1;
    if (op == 37 || (op >= 52 && op <= 62) || (op >= 64 && op <= 66) || (op >= 104 && op <= 107))
        return 2;
    if (op == 38 || op == 46 || (op >= 67 && op <= 92))
        return 3;
    if (op == 39 || op == 44 || (op >= 93 && op <= 100))
        return 4;
    if (op == 40 || op == 41 || op == 45)
        return 5;
    if (op == 101)
        return 2;
    throw std::runtime_error("Unknown bytecode opcode");
}

static std::vector<Instruction> DecodeInternal(const YscInfo& y, bool terminalProof) {
    std::vector<Instruction> result;
    std::uint64_t at{};

    auto need = [&](std::uint64_t start, std::uint64_t length) {
        if (start > y.code.size() || length > y.code.size() - start)
            throw std::runtime_error("Truncated bytecode instruction");
    };

    auto relative = [&](std::uint64_t base, std::uint64_t field) {
        auto raw = static_cast<std::uint16_t>(Le(y.code, field, 2));
        auto delta = raw < 0x8000 ? std::int64_t(raw) : std::int64_t(raw) - 0x10000;
        auto target = static_cast<std::int64_t>(base) + delta;
        if (target < 0 || target > static_cast<std::int64_t>(y.code.size())) {
            throw std::runtime_error(
                "Branch outside code at operand " + std::to_string(field) +
                ": target " + std::to_string(target) +
                ", codeSize " + std::to_string(y.code.size()));
        }
        return static_cast<std::uint32_t>(target);
    };

    while (at < y.code.size()) {
        unsigned op = y.code[static_cast<std::size_t>(at)];
        if (op >= std::size(Names))
            throw std::runtime_error("Unknown bytecode opcode");

        auto size = Length(op);
        need(at, size);
        if (op == 45)
            size += y.code[static_cast<std::size_t>(at) + 4];
        if (op == 101)
            size += y.code[static_cast<std::size_t>(at) + 1] * 6;
        need(at, size);

        Instruction i{static_cast<std::uint32_t>(at), size, op, {}, -1};
        if (op >= 85 && op <= 92)
            i.targets.push_back(relative(at + size, at + 1));
        if (op == 93)
            i.targets.push_back(static_cast<std::uint32_t>(Le(y.code, at + 1, 3)));
        if (op == 101) {
            for (unsigned n = 0; n < y.code[static_cast<std::size_t>(at) + 1]; ++n)
                i.targets.push_back(relative(at + 2 + n * 6 + 6, at + 2 + n * 6 + 4));
        }
        if (op == 44) {
            auto index = (unsigned(y.code[static_cast<std::size_t>(at) + 2]) << 8) |
                         y.code[static_cast<std::size_t>(at) + 3];
            if (index >= y.nativeCount)
                throw std::runtime_error("Native instruction index outside table");
            i.nativeIndex = static_cast<int>(index);
        }

        result.push_back(std::move(i));
        at += size;
    }

    bool hasTerminal{};
    bool unknownControl{};
    std::uint32_t unknownOpcode{};
    std::uint32_t unknownOffset{};

    for (auto& i : result) {
        if (i.opcode >= 109 && i.opcode <= 111 && !unknownControl) {
            unknownControl = true;
            unknownOpcode = i.opcode;
            unknownOffset = i.offset;
        }
        for (auto target : i.targets) {
            if (target == y.code.size()) {
                if (i.opcode != 85)
                    throw std::runtime_error("Only a proven unreachable unconditional J may name the terminal boundary");
                i.terminalBoundary = true;
                hasTerminal = true;
                continue;
            }
            auto found = std::lower_bound(
                result.begin(), result.end(), target,
                [](const auto& entry, std::uint32_t offset) { return entry.offset < offset; });
            if (found == result.end() || found->offset != target)
                throw std::runtime_error("Branch/call target is not an instruction boundary");
        }
    }

    if (hasTerminal && terminalProof) {
        // Verify that any jump targeting code.size() is unreachable from all ENTER/CALL roots.
        if (unknownControl) {
            throw TerminalProofUnavailable(
                "Terminal-boundary proof blocked by indirect/exception opcode " +
                std::to_string(unknownOpcode) + " at " + std::to_string(unknownOffset));
        }

        std::vector<bool> reached(result.size());
        std::vector<std::size_t> pending;
        auto add = [&](std::size_t n) {
            if (n < result.size() && !reached[n]) {
                reached[n] = true;
                pending.push_back(n);
            }
        };
        auto ordinal = [&](std::uint32_t target) {
            return static_cast<std::size_t>(
                std::lower_bound(result.begin(), result.end(), target,
                                 [](const auto& i, std::uint32_t t) { return i.offset < t; }) - result.begin());
        };

        add(0);
        for (const auto& i : result) {
            if (i.opcode == 45)
                add(ordinal(i.offset));
            if (i.opcode == 93)
                add(ordinal(i.targets.front()));
        }

        while (!pending.empty()) {
            auto n = pending.back();
            pending.pop_back();
            const auto& i = result[n];
            if (i.terminalBoundary)
                throw std::runtime_error("Reachable jump to terminal code boundary");
            for (auto target : i.targets)
                add(ordinal(target));
            if (i.opcode != 85 && i.opcode != 46) {
                if (n + 1 == result.size())
                    throw std::runtime_error("Reachable fallthrough past code during terminal-boundary proof");
                add(n + 1);
            }
        }
    }

    return result;
}

std::vector<Instruction> Decode(const YscInfo& y) {
    return DecodeInternal(y, true);
}

std::vector<NativeCallOperand> NativeOperandEvidence(const YscInfo& y) {
    auto code = DecodeInternal(y, false);
    std::vector<NativeCallOperand> result;
    for (const auto& i : code) {
        if (i.nativeIndex >= 0) {
            result.push_back({
                static_cast<std::uint32_t>(i.nativeIndex),
                i.offset,
                unsigned(y.code[i.offset + 1]) >> 2,
                unsigned(y.code[i.offset + 1]) & 3
            });
        }
    }
    return result;
}

std::string Disassemble(const YscInfo& y, const std::vector<Instruction>& code) {
    std::ostringstream s;
    s << "; decoded script " << y.name << "; table values are not canonical native identities\n";
    for (const auto& i : code) {
        s << std::hex << std::setfill('0') << std::setw(8) << i.offset << "  " << Names[i.opcode];
        for (unsigned n = 1; n < i.size; ++n)
            s << ' ' << std::setw(2) << unsigned(y.code[i.offset + n]);
        for (auto target : i.targets)
            s << " -> " << std::setw(8) << target;
        if (i.nativeIndex >= 0) {
            s << " ; native[" << std::dec << i.nativeIndex << "] rotated=0x"
              << std::hex << y.nativeRotated[static_cast<std::size_t>(i.nativeIndex)];
        }
        if (i.terminalBoundary)
            s << " ; terminal boundary, unreachable";
        s << '\n';
    }
    return s.str();
}

std::string FlowFingerprint(const YscInfo& y, const std::vector<Instruction>& code) {
    // Hash opcode sequence and normalized branch ordinals, ignoring data immediates.
    std::ostringstream s;
    for (auto& i : code) {
        s << i.opcode << ':' << i.size;
        if (i.opcode == 44)
            s << ':' << unsigned(y.code[i.offset + 1]);
        for (auto target : i.targets) {
            auto entry = std::lower_bound(
                code.begin(), code.end(), target,
                [](const auto& instruction, std::uint32_t offset) { return instruction.offset < offset; });
            if (entry == code.end()) {
                if (!i.terminalBoundary || target != y.code.size())
                    throw std::runtime_error("Unvalidated fingerprint target");
                s << ":terminal-unreachable";
            } else {
                if (entry->offset != target)
                    throw std::runtime_error("Unvalidated fingerprint target");
                s << ':' << (entry - code.begin());
            }
        }
        s << ';';
    }
    auto text = s.str();
    return Sha256(std::span(reinterpret_cast<const std::uint8_t*>(text.data()), text.size()));
}

}
