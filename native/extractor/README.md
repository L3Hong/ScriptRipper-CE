# ScriptRipper.Extractor

Standalone Windows x64 C++20 CLI for extracting and inspecting GTA V `.ysc` scripts from RPF7 archives (Legacy and Enhanced). Depends only on Windows BCrypt/Version APIs and statically linked `miniz` raw DEFLATE (with optional dynamic loading of `oo2core_*_win64.dll` from `--gta` if present). See [THIRD-PARTY.md](../../THIRD-PARTY.md) for third-party notices.

## Building

Build as part of the repository from the root directory:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Build.ps1
```

Outputs `build/native/ScriptRipper.Extractor.exe` and runs `build/native/extractor_tests.exe`.

## Usage

Extract scripts from a GTA V Legacy installation into a new directory outside the game folder:

```powershell
build/native/ScriptRipper.Extractor.exe `
  --gta "C:/Games/Grand Theft Auto V" `
  --output "C:/Output/my-run" `
  --key-source "C:/Dumps/GTA5_dump.exe"
```

### Options

- `--gta DIR`: GTA V Legacy installation directory (opened read-only).
- `--output NEW-DIR`: Destination directory. Must not already exist and must not be inside the game installation.
- `--archive RELATIVE-RPF`: Limit scanning to specific `.rpf` paths relative to `--gta` (repeatable). When omitted, all physical `.rpf` files under `--gta` are scanned recursively.
- `--key-source FILE`: Local game executable or dump used to locate encryption keys in memory via SHA-1 identifiers. Keys are never printed or written to disk.
- `--keys DIR`: Alternative to `--key-source`: load local `gtav_aes_key.dat`, `gtav_ng_key.dat`, `gtav_ng_decrypt_tables.dat`, and `gtav_hash_lut.dat` files directly with SHA-1 verification.
- `--analyze`: Decode bytecode and emit full instruction metadata, structural fingerprints, and `.ysc.txt` disassembly for every extracted script.
- `--skip-archive-hashes`: Skip full-file SHA-256 hashing of input `.rpf` archives (per-script hashes are still generated).

### Checking key material

```powershell
build/native/ScriptRipper.Extractor.exe --check-keys "C:/Dumps/GTA5_dump.exe"
```

Probes an executable, unpacked dump, or key directory for AES, NG keys, NG tables, and hash LUT identifiers, printing a JSON summary and exiting `0` if complete or `2` if incomplete.

### Inspecting a single decoded script

```powershell
build/native/ScriptRipper.Extractor.exe --inspect "C:/Output/my-run/objects/<sha256>.ysc" --output "C:/Output/inspect-script"
```

`--inspect` reads an already decoded `.ysc` file and writes `analysis.json` and `disassembly.txt`. Use `--inspect-analysis` to write `analysis.json` only, or `--validate` to emit `validation.json`.

## Output structure

- `manifest.json`: Game file version/hash, observed archive status, script records with full archive chains, stored/decoded SHA-256 hashes, duplicate links, and error counts.
- `objects/<sha256>.ysc`: Decoded script payloads, deduplicated by content hash.
- `analysis/<sha256>.json`: Script header metadata, page/code/string hashes, stored and rotated native table values, and (with `--analyze`) instruction and function span data.

## Exit codes

- `0`: Completed with no extraction or analysis errors.
- `2`: Completed with one or more archive, script, or bytecode rejections (all valid outputs and `manifest.json` are still written).
- `1`: Invalid arguments or fatal setup error.

## Limits

- RPF7 archives only; maximum archive nesting depth 16.
- Maximum 1,000,000 TOC entries, 16 MiB name table, 128 MiB per copied/decompressed resource.
- Supported resource system pointer tag `0x50` with 24-bit offsets.
- Symlinks are not followed and paths escaping `--gta` are rejected.
