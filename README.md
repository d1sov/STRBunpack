# STRBunpack

[English](README.md) | **Русский** ниже → [README.ru.md](README.ru.md)

**A universal unpacker for Starbound `.pak` containers (format `SBAsset6`).**
A single C# file, no external dependencies, no game installation required. Works with the base game's `packed.pak` and with Steam Workshop mods' `contents.pak`.

![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)
![License](https://img.shields.io/github/license/d1sov/STRBunpack)
![Release](https://img.shields.io/github/v/release/d1sov/STRBunpack)

> A Starbound `.pak` is a **container, not an archive**: files inside are stored uncompressed.
> Extraction = copying the right byte range. No decompression involved.

![STRBunpack in action](docs/img/terminal.png)

---

## Features

- 📦 **Extract** a whole container or only files matching a mask (`*.png`, `*.lua`, `/items/…`).
- 📋 **List** entries with sizes and **dump mod metadata** as readable JSON (Cyrillic not escaped).
- 🔬 **Diagnose** (`probe`): hex dump of the index header and the file table.
- 🧭 **Auto-detect** byte order (BE/LE) plus a fallback metadata-layout search for exotic paks.
- ✅ **Strict validation** of every entry: file bounds, printable paths, file table ending exactly at EOF.
- 🛡️ **Path-traversal protection**: `..`, absolute paths, ADS via `:`, invalid characters and reserved Windows names (`CON`, `NUL`, `COM1`…).
- ⚡ **Streaming reads** and offset-sorted extraction — sequential I/O instead of disk thrashing.

---

## Quick start

### Download a binary
See [Releases](https://github.com/d1sov/STRBunpack/releases/latest) — `STRBunpack.exe` (win-x64, single-file, requires the [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)).

### Build from source
Requires [.NET SDK 10.0+](https://dotnet.microsoft.com/download).

```pwsh
git clone https://github.com/d1sov/STRBunpack.git
cd STRBunpack
dotnet publish STRBunpack/STRBunpack.csproj -c Release -r win-x64 -p:PublishSingleFile=true --self-contained false
```

Output: `STRBunpack/bin/Release/net10.0/win-x64/publish/STRBunpack.exe`

Other platforms: `-r linux-x64`, `-r osx-arm64`, `-r osx-x64`.
Use `--self-contained true` if the target machine has no runtime installed.

---

## Usage

```
STRBunpack probe   <file.pak> [offset]      — diagnostics, hex dump
STRBunpack list    <file.pak> [-f mask]     — file list with sizes
STRBunpack meta    <file.pak>               — metadata as JSON
STRBunpack extract <file.pak> [-o dir] [-f mask]
```

| Option | Description |
|---|---|
| `-o <dir>` | Output directory. Default: `<pak name>_extracted` next to the pak |
| `-f <mask>` | Filter: `*.png`, `/items/*.patch`, `*weapon*`. Without `*`/`?` it is a substring search. Case-insensitive |

Exit codes: `0` success · `1` bad arguments · `2` fatal error (not a PAK, corrupt index, no access) · `3` partial success: pak parsed but some files failed to write (details on stderr).

### Examples

```pwsh
# Base game assets
.\STRBunpack.exe list "C:\Program Files (x86)\Steam\steamapps\common\Starbound\assets\packed.pak" -f "*.png"
.\STRBunpack.exe extract "...\assets\packed.pak" -o D:\sb_assets

# A Workshop mod
.\STRBunpack.exe meta "...\steamapps\workshop\content\211820\1479502162\contents.pak"
.\STRBunpack.exe extract "...\contents.pak" -o D:\mod -f "*.patch"

# Something went wrong — look at the bytes
.\STRBunpack.exe probe packed.pak
.\STRBunpack.exe probe packed.pak 898991378
```

### Sample output

```
> STRBunpack meta packed.pak
[SBAsset6] 902 276 966 bytes | index @ 898 991 378 | u64=BE
dialect: SBAsset6 (map-body, bare keys, VLQ-BE, u64-BE) | entries: 50387
{
  "author": "Chucklefish",
  "name": "base",
  "priority": -9999,
  "friendlyName": "Base Game Assets"
}
```

---

## The SBAsset6 format

Full byte-level specification with hex dumps, the Variant type table, VLQ/zigzag rules and reference numbers lives in **[docs/FORMAT.md](docs/FORMAT.md)** ([по-русски](docs/FORMAT.ru.md)).

TL;DR: header `SBAsset6` + big-endian pointer to an index; the index holds metadata and a `path → offset → length` table; **after `INDEX` comes a map body with no leading type byte `07`** — the trap that breaks most hand-written parsers.

---

## Reliability & security

- The file table is accepted only if **every** entry validates: `offset ≥ 16`, `offset + length ≤ file size`, data located before the index, printable path starting with `/`, and the table ending **exactly at EOF**. Wrong interpretations are rejected almost instantly.
- Untrusted-input limits: varint ≤ 10 bytes, nesting ≤ 64, path length ≤ 4096, `count ≤ 2 000 000` plus `count × 18 ≤ remaining region`, index region ≤ 256 MiB.
- File names are sanitised: `..`, drive letters and `:` (alternate data streams) removed, invalid characters replaced, trailing dots/spaces trimmed, reserved Windows names prefixed with `_`. The final path is re-checked to stay inside the target directory.
- If the primary dialect fails, a fallback kicks in: layout permutations (varint × keys × type-byte presence), then a scan for the table start with the same strict validation. Metadata is not required for extraction.

---

## Performance

- The index region is read into memory once (~3.2 MiB for `packed.pak`); file data streams through a 64 KiB buffer.
- Entries are **sorted by offset** before extraction. In the index they are unordered (first three files of `packed.pak`: 690 MiB → 54 MiB → 18 MiB), so without sorting you get tens of thousands of random seeks.
- The bottleneck is the filesystem and antivirus, not the CPU. Add the destination folder to Defender exclusions, or extracting 50 387 files will take noticeably longer.

---

## Troubleshooting

| Symptom | Fix |
|---|---|
| `PathTooLongException` | Enable long paths: `gpedit.msc` → Computer Configuration → Administrative Templates → System → Filesystem → “Enable Win32 long paths”, or `HKLM\SYSTEM\CurrentControlSet\Control\FileSystem\LongPathsEnabled = 1` (DWORD) |
| Mojibake instead of Cyrillic | The tool sets UTF-8 console output; on legacy consoles use `chcp 65001` or Windows Terminal |
| `Not a Starbound PAK, signature …` | Not `SBAsset6`. Folder mods and `.zip` archives need no unpacking; plain archives need another tool |
| `File table not found` | Run `probe <file>` and attach the dump to an issue |
| Fewer files than entries | Duplicate paths exist inside the pak — the last entry wins |
| Extraction is slow | Antivirus exclusions + SSD; extract by mask instead of everything |

---

## Limitations

- `SBAsset6` (Starbound) only. Other games' `.pak` files are not supported.
- **A packer is out of scope** — this project only unpacks.
- Duplicate paths are not resolved specially: the last entry overwrites the previous one.
- Extracted assets belong to their rights holders, see below.

---

## Project layout

```
STRBunpack/
├─ .gitattributes
├─ .gitignore
├─ LICENSE.txt
├─ README.md            English (this file)
├─ README.ru.md         Russian
├─ STRBunpack.slnx
├─ docs/
│  ├─ FORMAT.md         SBAsset6 specification (English)
│  ├─ FORMAT.ru.md      SBAsset6 specification (Russian)
│  └─ img/terminal.png  screenshot
└─ STRBunpack/
   ├─ Program.cs        all the code: CLI, PakReader, Buf, validation, path sanitising
   └─ STRBunpack.csproj
```

---

## Development

A plain SDK-style .NET 10 project; the solution uses the new `.slnx` format.

- **Visual Studio 2026** (Community is enough) — open `STRBunpack.slnx`, press F5.
- **VS Code** + C# Dev Kit — open the folder, `dotnet run -- list <file.pak>`.
- **CLI** — `dotnet build` / `dotnet publish`, see “Build from source”.

Inspect bytes with `STRBunpack probe <file.pak>`. Visual Studio has a Binary Editor (right-click a file → Open With… → Binary Editor), but do not open a 900 MiB `packed.pak` with it — it loads the whole file into memory.

---

## Roadmap

- [ ] `verify` command — coverage/integrity check without writing to disk
- [ ] `list --json` for scripting
- [ ] Parallel file writes
- [ ] Tests on synthetic paks

---

## License

The code is distributed under the **MIT** license — see [LICENSE.txt](LICENSE.txt).

**Legal notice.** This project is not affiliated with Chucklefish and contains no game assets. Starbound and all game resources belong to their rights holders. The tool is meant for your own copies of the game and mods; do not publish or distribute extracted game assets.

## Acknowledgements

Thanks to the Starbound modding community for the original format description, on which this specification was reconstructed and refined.