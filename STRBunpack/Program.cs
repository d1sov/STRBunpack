// Program.cs — STRBunpack Fixed (.NET 10)
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Encodings.Web;
public enum VarintKind { Vlq, Leb128 }
public enum KeyKind { Bare, Typed }
public readonly record struct PakEntry(string Path, ulong Offset, ulong Length);

internal static class Program
{
    private static readonly JsonSerializerOptions JsonMachine = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,      // Path → path
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping    // кириллица читаемо, а не \u0420
    };

    private static bool HasFlag(string[] a, string f) => Array.IndexOf(a, f) >= 0;
    private static int Main(string[] args)
    {
        if (args.Length < 2) { Usage(); return 1; }
        string cmd = args[0].ToLowerInvariant();
        string path = Path.GetFullPath(args[1]);

        try
        {
            using var pak = new PakReader(path);
            Console.Error.WriteLine($"[{pak.Magic}] {pak.FileSize:N0} byte | index @ {pak.IndexOffset:N0} | u64={(pak.BigEndian ? "BE" : "LE")}");
            Console.Error.WriteLine($"dialect: {pak.Dialect} | entries: {pak.Entries.Count}");

            switch (cmd)
            {
                case "probe":
                    {
                        long at = pak.IndexOffset;
                        if (args.Length > 2 && long.TryParse(args[2], out long parsed)) at = parsed;
                        pak.Probe(at);
                        return 0;
                    }
                case "meta":
                    Console.OutputEncoding = Encoding.UTF8;
                    Console.WriteLine(JsonSerializer.Serialize(pak.Metadata, new JsonSerializerOptions
                    {
                        WriteIndented = true,
                        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                    }));
                    return 0;

                case "list":
                    {
                        var m = Matcher(Option(args, "-f"));
                        var matched = pak.Entries.Where(e => m(e.Path)).ToList();

                        if (HasFlag(args, "--json"))
                        {
                            Console.OutputEncoding = Encoding.UTF8;
                            Console.WriteLine(JsonSerializer.Serialize(new
                            {
                                file = Path.GetFileName(path),
                                fileSize = pak.FileSize,
                                indexOffset = pak.IndexOffset,
                                byteOrder = pak.BigEndian ? "BE" : "LE",
                                dialect = pak.Dialect,
                                total = pak.Entries.Count,
                                matched = matched.Count,
                                entries = matched
                            }, JsonMachine));
                            return 0;
                        }

                        foreach (var e in matched)
                            Console.WriteLine($"{e.Length,12}  {e.Path}");
                        return 0;
                    }
                case "extract":
                    {
                        string root = Path.GetFullPath(Option(args, "-o") ?? Path.Combine(
                            Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + "_extracted"));
                        Extract(pak, root, Matcher(Option(args, "-f")));
                        return 0;
                    }
                default: Usage(); return 1;
            }
        }
        catch (Exception ex) { Console.Error.WriteLine("Error: " + ex.Message); return 2; }
    }

    private static void Extract(PakReader pak, string root, Func<string, bool> match)
    {
        Directory.CreateDirectory(root);
        int ok = 0, bad = 0; long bytes = 0;
        foreach (var e in pak.Entries.Where(e => match(e.Path)).OrderBy(e => e.Offset))
        {
            try
            {
                string dest = SafePath(root, e.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                pak.CopyOut(e, dest);
                bytes += (long)e.Length;
                if (++ok % 500 == 0) Console.Write($"\r{ok} file(s), {bytes / (1024 * 1024)} MB...   ");
            }
            catch (Exception ex) { Console.Error.WriteLine($"\n[err] {e.Path}: {ex.Message}"); bad++; }
        }
        Console.WriteLine($"\rReady: {ok} Files, {bytes / (1024 * 1024)} MB, Errorss: {bad}\nWhere: {root}");
    }

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    { "CON","PRN","AUX","NUL","COM1","COM2","COM3","COM4","COM5","COM6","COM7","COM8","COM9",
      "LPT1","LPT2","LPT3","LPT4","LPT5","LPT6","LPT7","LPT8","LPT9" };

    private static string SafePath(string root, string pakPath)
    {
        var clean = new List<string>();
        foreach (var raw in pakPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (raw is "." or "..") continue;
            string seg = raw;
            foreach (char c in Path.GetInvalidFileNameChars()) seg = seg.Replace(c, '_');
            seg = seg.TrimEnd(' ', '.');
            if (seg.Length == 0) seg = "_";
            if (Reserved.Contains(Path.GetFileNameWithoutExtension(seg))) seg = "_" + seg;
            clean.Add(seg);
        }
        if (clean.Count == 0) clean.Add("_unnamed");
        string full = Path.GetFullPath(Path.Combine(root, Path.Combine(clean.ToArray())));
        string prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("exiting from target folder: " + pakPath);
        return full;
    }

    private static Func<string, bool> Matcher(string? f)
    {
        if (string.IsNullOrWhiteSpace(f)) return _ => true;
        if (f.Contains('*') || f.Contains('?'))
        {
            var rx = new Regex("^" + Regex.Escape(f).Replace("\\*", ".*").Replace("\\?", ".") + "$",
                               RegexOptions.IgnoreCase | RegexOptions.Compiled);
            return p => rx.IsMatch(p);
        }
        return p => p.Contains(f, StringComparison.OrdinalIgnoreCase);
    }

    private static string? Option(string[] a, string k)
    { int i = Array.IndexOf(a, k); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }

    private static void Usage() => Console.WriteLine("""
        STRBunpack probe   <file.pak> [offset] — diagnostics (hex-dump)
        STRBunpack list    <file.pak> [-f mask] [--json] 
        STRBunpack meta    <file.pak>
        STRBunpack extract <file.pak> [-o dir] [-f mask]
        """);

    public static void HexDump(byte[] d, int start, int len, long baseAbs)
    {
        int end = Math.Min(d.Length, start + len);
        for (int i = start; i < end; i += 16)
        {
            var hex = new StringBuilder(); var asc = new StringBuilder();
            for (int j = 0; j < 16; j++)
            {
                if (i + j < end) { byte b = d[i + j]; hex.Append($"{b:X2} "); asc.Append(b >= 32 && b < 127 ? (char)b : '.'); }
                else hex.Append("   ");
                if (j == 7) hex.Append(' ');
            }
            Console.WriteLine($"{baseAbs + i:X8}  {hex} |{asc}|");
        }
    }
}

// ---------- буфер региона индекса с переключаемым диалектом ----------
public sealed class Buf
{
    public readonly byte[] Data; public readonly long Base;
    public int Pos; public VarintKind Varint; public KeyKind Keys;
    public Buf(byte[] data, long basePos, VarintKind vk, KeyKind keys)
    { Data = data; Base = basePos; Varint = vk; Keys = keys; }

    public int Remaining => Data.Length - Pos;
    public long Abs => Base + Pos;
    public int ReadByte() => Pos < Data.Length ? Data[Pos++] : -1;

    public ulong ReadVarint()
    {
        ulong r = 0;
        for (int i = 0; i < 10; i++)
        {
            int b = ReadByte();
            if (b < 0) throw new EndOfStreamException();
            if (Varint == VarintKind.Vlq) r = (r << 7) | (ulong)(b & 0x7F);
            else r |= (ulong)(b & 0x7F) << (7 * i);
            if ((b & 0x80) == 0) return r;
        }
        throw new InvalidDataException("varint > 10 byte");
    }

    public byte[] ReadBytes(int n)
    {
        if (n < 0 || n > Remaining) throw new EndOfStreamException();
        var a = new byte[n]; Array.Copy(Data, Pos, a, 0, n); Pos += n; return a;
    }

    public string ReadLenString(int maxLen = 1 << 20)
    {
        ulong len = ReadVarint();
        if (len > (ulong)maxLen) throw new InvalidDataException($" String length {len} @ {Abs}");
        return Encoding.UTF8.GetString(ReadBytes((int)len));
    }

    public ulong ReadU64(bool be)
    { var b = ReadBytes(8); return be ? BinaryPrimitives.ReadUInt64BigEndian(b) : BinaryPrimitives.ReadUInt64LittleEndian(b); }

    public object? ReadVariant(int depth = 0)
    {
        if (depth > 64) throw new InvalidDataException("depth > 64");
        int t = ReadByte();
        switch (t)
        {
            case 1: return null;
            case 2: return BitConverter.Int64BitsToDouble(unchecked((long)ReadU64(true)));
            case 3: { int v = ReadByte(); if (v < 0) throw new EndOfStreamException(); return v != 0; }
            case 4: { long raw = unchecked((long)ReadVarint()); return (raw >> 1) ^ -(raw & 1); }
            case 5: return ReadLenString();
            case 6:
                {
                    ulong n = ReadVarint();
                    if (n > (ulong)Remaining) throw new InvalidDataException("list count");
                    var l = new List<object?>();
                    for (ulong i = 0; i < n; i++) l.Add(ReadVariant(depth + 1));
                    return l;
                }
            case 7: return ReadMapBody(depth);
            default: throw new InvalidDataException($"Variant type {t} @ {Abs - 1}");
        }
    }

    public Dictionary<string, object?> ReadMapBody(int depth = 0)
    {
        ulong n = ReadVarint();
        if (n > (ulong)Remaining) throw new InvalidDataException("map count");
        var d = new Dictionary<string, object?>();
        for (ulong i = 0; i < n; i++)
        {
            string key;
            if (Keys == KeyKind.Typed)
            {
                int t = ReadByte();
                if (t != 5) throw new InvalidDataException($" Key is not a string (type {t})");
                key = ReadLenString();
            }
            else key = ReadLenString();
            d[key] = ReadVariant(depth + 1);
        }
        return d;
    }
}

public sealed class PakReader : IDisposable
{
    private readonly FileStream _fs;
    private readonly byte[] _region;

    public string Magic { get; }
    public bool BigEndian { get; }
    public long FileSize { get; }
    public long IndexOffset { get; }
    public int TableStart { get; private set; }
    public string Dialect { get; private set; } = "?";
    public List<PakEntry> Entries { get; private set; } = new();
    public Dictionary<string, object?> Metadata { get; private set; } = new();

    public PakReader(string path)
    {
        _fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess);
        FileSize = _fs.Length;
        if (FileSize < 32) throw new InvalidDataException("Very short file");

        Span<byte> magic = stackalloc byte[8]; _fs.ReadExactly(magic);
        Magic = Encoding.ASCII.GetString(magic);
        if (!Magic.Equals("SBAsset6", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"A not PAK Starbound, Signature '{Magic}'");

        Span<byte> ptr = stackalloc byte[8]; _fs.ReadExactly(ptr);
        ulong be = BinaryPrimitives.ReadUInt64BigEndian(ptr), le = BinaryPrimitives.ReadUInt64LittleEndian(ptr);
        if (HasIndexAt(be)) { BigEndian = true; IndexOffset = (long)be; }
        else if (HasIndexAt(le)) { BigEndian = false; IndexOffset = (long)le; }
        else throw new InvalidDataException("There no marker on sign INDEX");

        _region = new byte[FileSize - IndexOffset];
        _fs.Seek(IndexOffset, SeekOrigin.Begin);
        _fs.ReadExactly(_region);

        FindTable();
    }

    private bool HasIndexAt(ulong p)
    {
        if (p < 16 || p + 5 > (ulong)FileSize) return false;
        long save = _fs.Position; _fs.Seek((long)p, SeekOrigin.Begin);
        Span<byte> sig = stackalloc byte[5]; int got = _fs.Read(sig);
        _fs.Seek(save, SeekOrigin.Begin);
        return got == 5 && sig.SequenceEqual("INDEX"u8);
    }


    private void FindTable()
    {
        // Проверено на packed.pak и workshop contents.pak:
        // MAP-body без байта типа, ключи «голые», varint = VLQ (старшие группы первыми)
        var b = new Buf(_region, IndexOffset, VarintKind.Vlq, KeyKind.Bare) { Pos = 5 };
        try
        {
            var meta = b.ReadMapBody();
            int ts = b.Pos;
            if (TryTable(b, ts, true, true, out var list))
            {
                Entries = list; TableStart = ts; Metadata = meta;
                Dialect = "SBAsset6 (map-body, bare keys, VLQ-BE, u64-BE)";
                return;
            }
        }
        catch { /* редкий/экзотический пак — уходим в перебор */ }

        FindTableFallback();
    }

    private void FindTableFallback()
    {
        var vks = new[] { VarintKind.Vlq, VarintKind.Leb128 };
        var kks = new[] { KeyKind.Bare, KeyKind.Typed };

        // A) честно: метаданные + таблица, 8 диалектов
        foreach (var vk in vks)
            foreach (var kk in kks)
                foreach (bool typedMeta in new[] { true, false })
                {
                    var b = new Buf(_region, IndexOffset, vk, kk) { Pos = 5 };
                    try
                    {
                        object? meta = typedMeta ? b.ReadVariant() : b.ReadMapBody();
                        int ts = b.Pos;
                        if (!TryTable(b, ts, true, true, out var list)) continue;
                        Entries = list; TableStart = ts;
                        Metadata = meta as Dictionary<string, object?> ?? new() { ["root"] = meta };
                        Dialect = $"meta={(typedMeta ? "variant" : "map")}, varint={vk}, keys={kk}";
                        return;
                    }
                    catch { /* пробуем следующий */ }
                }

        // B) перебор: ищем таблицу, метаданные не нужны (строгая проверка EOF)
        foreach (var vk in vks)
        {
            var b = new Buf(_region, IndexOffset, vk, KeyKind.Bare);
            for (int p = 5; p < _region.Length - 18; p++)
                if (TryTable(b, p, true, true, out var list)) { Adopt(b, p, list, vk, "scan"); return; }
        }

        // C) ослабленный режим: вдруг индекс не в самом конце
        foreach (var vk in vks)
        {
            var b = new Buf(_region, IndexOffset, vk, KeyKind.Bare);
            for (int p = 5; p < _region.Length - 18; p++)
                if (TryTable(b, p, false, true, out var list) && list.Count >= 2)
                { Adopt(b, p, list, vk, "scan/no-eof"); return; }
        }

        throw new InvalidDataException("File table not found. Run `STRBunpack probe <file>` and send the dump in GH issues :)) ");
    }

    private void Adopt(Buf b, int p, List<PakEntry> list, VarintKind vk, string mode)
    {
        Entries = list; TableStart = p;
        Dialect = $"{mode} @ {IndexOffset + p}, varint={vk}";
        foreach (var kk in new[] { KeyKind.Bare, KeyKind.Typed })
            foreach (bool typed in new[] { true, false })
            {
                var m = new Buf(_region, IndexOffset, vk, kk) { Pos = 5 };
                try
                {
                    object? meta = typed ? m.ReadVariant() : m.ReadMapBody();
                    if (m.Pos != p) continue;
                    Metadata = meta as Dictionary<string, object?> ?? new() { ["root"] = meta };
                    Dialect += $", meta={(typed ? "variant" : "map")}, keys={kk}";
                    return;
                }
                catch { }
            }
        Metadata = new() { ["_warning"] = "metadata not parsed (does not affect unpacking)" };
    }

    private bool TryTable(Buf b, int startPos, bool requireEof, bool requireSlash, out List<PakEntry> list)
    {
        list = new List<PakEntry>();
        b.Pos = startPos;
        try
        {
            ulong count = b.ReadVarint();
            if (count == 0 || count > 2_000_000) return false;
            if ((long)count * 18 > b.Remaining) return false;   // 18 = минимум на запись

            for (ulong i = 0; i < count; i++)
            {
                string p = b.ReadLenString(4096);
                if (!GoodPath(p, requireSlash)) return false;
                ulong off = b.ReadU64(BigEndian), len = b.ReadU64(BigEndian);
                if (off < 16 || off > (ulong)FileSize || len > (ulong)FileSize - off) return false;
                if (off >= (ulong)IndexOffset) return false;    // данные лежат ДО индекса
                list.Add(new PakEntry(p, off, len));
            }
            if (requireEof && b.Abs != FileSize) return false;  // главный валидатор
            return true;
        }
        catch { return false; }
    }

    private static bool GoodPath(string p, bool requireSlash)
    {
        if (p.Length == 0) return false;
        if (requireSlash && p[0] != '/') return false;
        foreach (char c in p) if (c < 0x20 || c == 0x7F || c == '\uFFFD') return false;
        return true;
    }

    public void CopyOut(PakEntry e, string dest)
    {
        _fs.Seek((long)e.Offset, SeekOrigin.Begin);
        using var o = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        long left = (long)e.Length; byte[] buf = new byte[1 << 16];
        while (left > 0)
        {
            int got = _fs.Read(buf, 0, (int)Math.Min(buf.Length, left));
            if (got <= 0) throw new EndOfStreamException("EOF!!! " + e.Path);
            o.Write(buf, 0, got); left -= got;
        }
    }

    public void Probe(long at)
    {
        Console.WriteLine($"Size: {FileSize:N0} | INDEX @ {IndexOffset:N0} ({(BigEndian ? "BE" : "LE")}) | Table @ {IndexOffset + TableStart:N0} | Entries : {Entries.Count}");
        Console.WriteLine($"dialect: {Dialect}\n");
        Console.WriteLine("--- INDEX + Metadata (First 256 bytes) ---");
        Program.HexDump(_region, 0, 256, IndexOffset);
        Console.WriteLine("\n--- start file table---");
        Program.HexDump(_region, TableStart, 96, IndexOffset);
        if (at != IndexOffset)
        {
            Console.WriteLine($"\n--- @{at} ---");
            byte[] tmp = new byte[128]; _fs.Seek(at, SeekOrigin.Begin);
            int n = _fs.Read(tmp, 0, tmp.Length);
            Program.HexDump(tmp, 0, n, at);
        }
    }

    public void Dispose() => _fs.Dispose();
}