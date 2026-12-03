# ScriptRipper-CE

Standalone Windows desktop tool for extracting, inspecting, disassembling, and decompiling GTA V Legacy `.ysc` scripts from RPF7 archives. Both the native RPF/YSC extractor and the managed decompiler are built from source in this repository.

## Requirements

- Windows x64
- .NET 10 SDK (or newer compatible SDK)
- Visual Studio 2022 or newer with the C++ x64 build tools

## Building

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Build.ps1
```

This compiles `ScriptRipper.Extractor.exe`, runs the native and managed test suites, and publishes the desktop app to `build/app/ScriptRipper-CE.exe`. Running the published app requires the .NET 10 Windows Desktop Runtime.

Pass `-SkipNative` to rebuild only the managed projects when the native extractor is already built.

## Usage

1. Select your GTA V Legacy installation folder and an output parent folder.
2. For encrypted archives, point **Executable / dump** at a local game executable or dump containing the required key material. Keys are located in memory via SHA-1 identifiers and are never written to disk.
3. By default, extraction scans the main script archives (`x64b.rpf`, `x64w.rpf`, `update/update.rpf`, and `update/update2.rpf` when present). Enable **Scan every archive** for a full installation scan, or enter a `;`-separated list of archive paths relative to the game root.
4. Click **Rip scripts**. **Decompile to C** is enabled by default; bytecode disassembly is optional.
5. Filter the script list by name or archive path, select one or more entries, and use **Disassemble**, **Decompile selected**, or **Export .ysc**. Each operation writes to a fresh run folder.

You can also click **Open collection** to browse an existing extraction folder (`manifest.json`), a previous named-output run (`report.json`), or any folder of decoded `.ysc` files. UI preferences are stored under `%LocalAppData%\ScriptRipper-CE\settings.json`.

### Output layout

- Extracted collections store content-addressed decoded scripts under `objects/<sha256>.ysc` with full archive provenance in `manifest.json`.
- Decompile and export runs write named files under `scripts/<name>.ysc` and `c/<name>.c`. When multiple archives contain scripts with the same filename, duplicates are preserved under `variants/<archive>-<id>/<name>` instead of guessing overlay precedence.
- Incomplete decompiler outputs keep a `.partial` suffix and are never renamed to `.c`. Per-script failures are recorded in `report.json` without stopping the rest of the batch.

### Command-line options

```powershell
# Open an existing collection or decoded .ysc folder directly in the UI
ScriptRipper-CE.exe --session <path>

# Batch-convert an existing collection to named .ysc and .c files without launching the UI
ScriptRipper-CE.exe --convert-collection <collection-path> <new-output-path>
```

See [native/extractor/README.md](native/extractor/README.md) for standalone extractor CLI options.

## Notes and limitations

- Game archives are opened read-only. The app never launches, modifies, or injects into GTA V.
- Decompilation runs across a pool of isolated background worker processes (1-8 workers depending on logical CPU count, with a 3-minute per-script timeout).
- Decompiled output is reconstructed C-like code with inferred variable types and native names, not original source. Optional entity-name lists and localized GXT2 text tables are omitted, so some identifiers remain as hashes or text labels.
- Tested against GTA V Legacy (1.0.3889.0). Enhanced edition archives are not supported.
- Never commit extracted game scripts, key files, or game dumps. See [THIRD-PARTY.md](THIRD-PARTY.md) for licenses and source attribution.
