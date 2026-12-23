# The SBAsset6 format (Starbound `.pak`)

[English](FORMAT.md) | [Русский](FORMAT.ru.md)

Byte-level specification, reconstructed and **verified byte-for-byte** against the base game's `packed.pak` (Starbound 1.4.x) and a Steam Workshop mod's `contents.pak`. Reference implementation: [STRBunpack](../README.md).

---

## Overall layout

```
0x0000  char[8]  "SBAsset6"          (case matters: SBAsset6, not SBASSET6)
0x0008  u64be    indexOffset         pointer to the index, usually near EOF
0x0010  ...      file data           uncompressed, arbitrary order
        ...
indexOffset:
        char[5]  "INDEX"
        MAP_BODY                     metadata — see the caveat below
        varint   fileCount
        fileCount × {
            varint pathLen
            byte[pathLen] path       UTF-8, length in BYTES, starts with '/'
            u64be dataOffset
            u64be dataLength
        }
EOF                                  the table ends exactly at end of file
```

## ⚠️ The key caveat: metadata has NO leading type byte

After `INDEX` comes a **map body**, not a typed `Variant`:

```
varint count
count × { bare-string key ; typed Variant value }
```

There is **no** leading `07` byte. Keys are “bare” strings (`varint len` + bytes, no type byte `05`); values are ordinary typed `Variant`s.

A real fragment of `packed.pak`:

```
49 4E 44 45 58           "INDEX"
04                       4 metadata fields  ← this is count, NOT a type byte!
06 61 75 74 68 6F 72     key "author" (length 6, no type byte)
05 0B 43 68 75 ...       value: type 5 (string), length 11 → "Chucklefish"
04 6E 61 6D 65           key "name"
05 04 62 61 73 65        → "base"
08 "priority" 04 81 9C 1D    type 4, zigzag → -9999
0C "friendlyName" 05 10 …    → "Base Game Assets"
83 89 53                 fileCount = 50387
15 "/sfx/gun/shotgun1.ogg"   path of length 21
00 00 00 00 29 22 99 0F      dataOffset
00 00 00 00 00 00 4E 2F      dataLength = 20015
```

## Variant types

| Type byte | Type | Encoding |
|---|---|---|
| `1` | null | no payload |
| `2` | double | 8 bytes IEEE-754, big-endian |
| `3` | bool | 1 byte, `0`/`1` |
| `4` | int | varint + zigzag |
| `5` | string | varint length (in bytes) + UTF-8 |
| `6` | list | varint count + count × typed Variant |
| `7` | map | varint count + count × { bare-string key + typed Variant } |

## Varint (VLQ) and zigzag

**This is not LEB128.** Groups of 7 bits go **most significant first**; the high bit of each byte is the continuation flag:

```
300    → 82 2C
7219   → B8 33
50387  → 83 89 53
```

Signed values (type 4) decode via zigzag: `(v >> 1) ^ -(v & 1)`

```
81 9C 1D → 19997 → -9999   (priority of the base assets)
03       → 3     → -2      (priority of a mod)
```

## Misc

- All 64-bit integers are **big-endian**.
- String lengths are **in bytes, not characters**: `"Русификатор"` is 11 characters but the length byte is `0x16` = 22.
- The order of metadata keys and of file entries is **arbitrary** (hash table), no sorting.
- Paths inside a pak are absolute: `/items/active/weapons/…`.

## Reference numbers

| | `packed.pak` | `contents.pak` (mod) |
|---|---|---|
| File size | 902 276 966 | 14 836 705 |
| Index @ | 898 991 378 | 14 322 226 |
| Metadata | 76 bytes / 4 fields | 366 bytes / 11 fields |
| Table @ | index + 81 | index + 371 |
| Entries | 50 387 | 7 219 |
| Data | ≈ 857 MiB | ≈ 13.7 MiB |
| Average entry | 65.2 B | 71.2 B |

---

## Common mistakes when implementing the format

Traps hit during development (all of them are catchable with `probe`):

1. **Expecting byte `07` before metadata.** It is not there. Symptom: `Unknown Variant type 11` — that is `count = 11` read as a type byte.
2. **Reading varints as LEB128.** Single-byte values match, but the parser breaks on strings longer than 127 bytes. Symptom: “suspicious string length”.
3. **Reading `u64` as little-endian.** Offsets become astronomical.
4. **Expecting a type byte on map keys.** Keys are bare; an extra `05` shifts the stream by one byte.
5. **Counting string length in characters.** Everything drifts for Cyrillic/UTF-8.