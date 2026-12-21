using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;

namespace FollowCore;

/// <summary>
/// The lossless screen master (.frs), the 4.0 recording format of a project's screen track.
///
/// Why: a screen recording should be a mirror of the screen. Every MP4 path (4:2:0) loses the
/// colour of thin lines and ClearType text even with no compression at all (measured 24.5 dB
/// PSNR on desktop content). The master stores the exact pixels, like a screen codec:
///  - the picture is cut into 64x64 tiles; only tiles whose pixels changed are stored;
///  - a frame is written only when the screen changed (variable frame rate), so a still
///    screen costs nothing and the bits go to motion;
///  - a changed tile is stored as XOR against its previous pixels (mostly zeros), a key tile
///    as its pixels, both as BGR compressed with Brotli level 1 (about 50x on desktop content);
///  - a key frame every few seconds makes seeking fast;
///  - the file is append-only with a CRC per record, so a crash loses at most the last record.
///
/// File layout (little endian):
///   header (32 bytes): magic "FRS1", u16 version, u16 tile size, i32 width, i32 height, 16 reserved;
///   records: u32 magic "FRMR", u8 kind (1 key, 2 delta), i64 time (100 ns ticks of the recording
///   clock), i32 tile count, i32 payload length, payload, u32 CRC-32 (kind .. end of payload);
///   payload: per tile i32 tile index, i32 compressed length, compressed BGR bytes (row-major).
/// </summary>
public static class ScreenMaster
{
    public const string Extension = ".frs";
    public const string DefaultFileName = "screen" + Extension;
    public const int TileSize = 64;
    public const ushort Version = 1;
    public const uint FileMagic = 0x31535246;   // "FRS1"
    public const uint RecordMagic = 0x524D5246; // "FRMR"
    public const int HeaderSize = 32;
    /// <summary>magic + kind + time + tile count + payload length.</summary>
    public const int RecordHeaderSize = 4 + 1 + 8 + 4 + 4;
    public const byte KindKey = 1, KindDelta = 2;
    /// <summary>A key frame at least this often (seconds of recording time) while the screen changes.</summary>
    public const double KeyInterval = 3.0;
    internal const int BrotliQuality = 1, BrotliWindow = 18;

    /// <summary>
    /// Disk use to plan with: about 1 MB/s at 1080p. Measured: ordinary desktop work 6 MB per minute,
    /// the whole 1080p screen scrolling non-stop 450 MB per minute; this sits safely between.
    /// </summary>
    public static double PlanningBytesPerSecond(int width, int height) => 0.5 * width * height;

    public static bool IsMaster(string path) => path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);
    public static int TilesAcross(int width) => (width + TileSize - 1) / TileSize;
    public static int TilesDown(int height) => (height + TileSize - 1) / TileSize;

    public static long Ticks(double seconds) => (long)Math.Round(seconds * 10_000_000);
    public static double Seconds(long ticks) => ticks / 10_000_000.0;

    public static byte[] Header(int width, int height)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        var h = new byte[HeaderSize];
        BinaryPrimitives.WriteUInt32LittleEndian(h, FileMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(4), Version);
        BinaryPrimitives.WriteUInt16LittleEndian(h.AsSpan(6), TileSize);
        BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(8), width);
        BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(12), height);
        return h;
    }

    /// <summary>Tile rectangle (x, y, w, h) in pixels; edge tiles are smaller.</summary>
    public static (int X, int Y, int W, int H) TileRect(int index, int width, int height)
    {
        int across = TilesAcross(width);
        int x = index % across * TileSize, y = index / across * TileSize;
        return (x, y, Math.Min(TileSize, width - x), Math.Min(TileSize, height - y));
    }
}

/// <summary>CRC-32 (IEEE 802.3), table driven.</summary>
public static class Crc32
{
    private static readonly uint[] Table = Build();
    private static uint[] Build()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[i] = c;
        }
        return t;
    }
    public static uint Compute(ReadOnlySpan<byte> data, uint crc = 0)
    {
        crc = ~crc;
        foreach (byte b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }
}

/// <summary>Turns full BGRA frames into master records. Keeps the previous frame to find changed tiles.</summary>
public sealed class ScreenMasterEncoder
{
    private readonly int width, height, tiles;
    private readonly byte[] previous;
    private bool hasPrevious;

    public int Width => width;
    public int Height => height;
    public int TileCount => tiles;

    public ScreenMasterEncoder(int width, int height)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        (this.width, this.height) = (width, height);
        tiles = ScreenMaster.TilesAcross(width) * ScreenMaster.TilesDown(height);
        previous = new byte[checked(width * height * 4)];
    }

    /// <summary>
    /// Encode one frame (top-down BGRA, stride = width * 4; alpha is ignored).
    /// Returns null when nothing changed and no key frame was asked for.
    /// </summary>
    public byte[]? Encode(byte[] frame, long time, bool key, out int changedTiles)
    {
        if (frame.Length < previous.Length) throw new ArgumentException("Frame is smaller than width * height * 4.", nameof(frame));
        bool isKey = key || !hasPrevious;
        var results = new byte[]?[tiles];
        Parallel.For(0, tiles, i => results[i] = EncodeTile(frame, i, isKey));
        hasPrevious = true;

        int count = 0; long payload = 0;
        foreach (var r in results) if (r != null) { count++; payload += 8 + r.Length; }
        changedTiles = count;
        if (count == 0 && !isKey) return null;

        var record = new byte[ScreenMaster.RecordHeaderSize + payload + 4];
        var span = record.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span, ScreenMaster.RecordMagic);
        span[4] = isKey ? ScreenMaster.KindKey : ScreenMaster.KindDelta;
        BinaryPrimitives.WriteInt64LittleEndian(span[5..], time);
        BinaryPrimitives.WriteInt32LittleEndian(span[13..], count);
        BinaryPrimitives.WriteInt32LittleEndian(span[17..], checked((int)payload));
        int at = ScreenMaster.RecordHeaderSize;
        for (int i = 0; i < tiles; i++)
        {
            var r = results[i]; if (r == null) continue;
            BinaryPrimitives.WriteInt32LittleEndian(span[at..], i);
            BinaryPrimitives.WriteInt32LittleEndian(span[(at + 4)..], r.Length);
            r.CopyTo(span[(at + 8)..]); at += 8 + r.Length;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(span[at..], Crc32.Compute(span[4..at]));
        return record;
    }

    private byte[]? EncodeTile(byte[] frame, int index, bool key)
    {
        var (x, y, w, h) = ScreenMaster.TileRect(index, width, height);
        int stride = width * 4;
        if (!key)
        {
            bool same = true;
            for (int r = 0; r < h && same; r++)
            {
                int o = (y + r) * stride + x * 4;
                same = SameColour(frame.AsSpan(o, w * 4), previous.AsSpan(o, w * 4));
            }
            if (same) return null;
        }
        int n = w * h * 3;
        byte[] raw = ArrayPool<byte>.Shared.Rent(n), packed = ArrayPool<byte>.Shared.Rent(BrotliEncoder.GetMaxCompressedLength(n));
        try
        {
            int k = 0;
            for (int r = 0; r < h; r++)
            {
                int o = (y + r) * stride + x * 4;
                for (int c = 0; c < w; c++, o += 4)
                {
                    if (key) { raw[k++] = frame[o]; raw[k++] = frame[o + 1]; raw[k++] = frame[o + 2]; }
                    else { raw[k++] = (byte)(frame[o] ^ previous[o]); raw[k++] = (byte)(frame[o + 1] ^ previous[o + 1]); raw[k++] = (byte)(frame[o + 2] ^ previous[o + 2]); }
                }
                Buffer.BlockCopy(frame, (y + r) * stride + x * 4, previous, (y + r) * stride + x * 4, w * 4);
            }
            if (!BrotliEncoder.TryCompress(raw.AsSpan(0, n), packed, out int written, ScreenMaster.BrotliQuality, ScreenMaster.BrotliWindow))
                throw new InvalidOperationException("Brotli could not compress a tile.");
            return packed.AsSpan(0, written).ToArray();
        }
        finally { ArrayPool<byte>.Shared.Return(raw); ArrayPool<byte>.Shared.Return(packed); }
    }

    /// <summary>True when B, G and R are equal in every pixel (alpha is not part of the picture).</summary>
    private static bool SameColour(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        if (a.SequenceEqual(b)) return true;
        for (int i = 0; i < a.Length; i += 4)
            if (a[i] != b[i] || a[i + 1] != b[i + 1] || a[i + 2] != b[i + 2]) return false;
        return true;
    }
}

/// <summary>
/// Reads a master: indexes the records on open (a torn last record is ignored) and keeps the
/// picture of the current moment in <see cref="Pixels"/> (BGRA, alpha 255).
/// </summary>
public sealed class ScreenMasterReader : IDisposable
{
    public readonly record struct Entry(long Time, long Offset, int Tiles, int PayloadLength, bool Key);

    private readonly FileStream file;
    private readonly List<Entry> entries = [];
    private int current = -1;
    private byte[] scratch = [];

    public int Width { get; }
    public int Height { get; }
    public IReadOnlyList<Entry> Entries => entries;
    /// <summary>The picture at the moment of <see cref="Time"/>: top-down BGRA, alpha 255.</summary>
    public byte[] Pixels { get; }
    /// <summary>Time of the record shown in <see cref="Pixels"/>, or -1 before the first SeekTo.</summary>
    public double Time => current < 0 ? -1 : ScreenMaster.Seconds(entries[current].Time);
    /// <summary>Time of the last record (the picture then holds to the end of the recording).</summary>
    public double LastFrameTime => entries.Count == 0 ? 0 : ScreenMaster.Seconds(entries[^1].Time);
    public long Bytes => file.Length;

    public ScreenMasterReader(string path)
    {
        file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.RandomAccess);
        try
        {
            Span<byte> h = stackalloc byte[ScreenMaster.HeaderSize];
            file.ReadExactly(h);
            if (BinaryPrimitives.ReadUInt32LittleEndian(h) != ScreenMaster.FileMagic) throw new InvalidDataException("Not a Follow Recorder screen master.");
            if (BinaryPrimitives.ReadUInt16LittleEndian(h[4..]) != ScreenMaster.Version) throw new InvalidDataException("Unknown screen master version.");
            if (BinaryPrimitives.ReadUInt16LittleEndian(h[6..]) != ScreenMaster.TileSize) throw new InvalidDataException("Unknown screen master tile size.");
            Width = BinaryPrimitives.ReadInt32LittleEndian(h[8..]); Height = BinaryPrimitives.ReadInt32LittleEndian(h[12..]);
            if (Width <= 0 || Height <= 0 || Width > 32768 || Height > 32768) throw new InvalidDataException("Bad screen master size.");
            Pixels = new byte[checked(Width * Height * 4)];
            for (int i = 3; i < Pixels.Length; i += 4) Pixels[i] = 255;
            Index();
        }
        catch { file.Dispose(); throw; }
    }

    private void Index()
    {
        long pos = ScreenMaster.HeaderSize, length = file.Length; int maxTiles = ScreenMaster.TilesAcross(Width) * ScreenMaster.TilesDown(Height);
        Span<byte> h = stackalloc byte[ScreenMaster.RecordHeaderSize];
        long lastTime = long.MinValue;
        while (pos + ScreenMaster.RecordHeaderSize + 4 <= length)
        {
            file.Position = pos;
            if (file.Read(h) < h.Length) break;
            if (BinaryPrimitives.ReadUInt32LittleEndian(h) != ScreenMaster.RecordMagic) break;
            byte kind = h[4]; long time = BinaryPrimitives.ReadInt64LittleEndian(h[5..]);
            int count = BinaryPrimitives.ReadInt32LittleEndian(h[13..]), payload = BinaryPrimitives.ReadInt32LittleEndian(h[17..]);
            if (kind is not (ScreenMaster.KindKey or ScreenMaster.KindDelta) || count < 0 || count > maxTiles || payload < count * 8 || time < lastTime) break;
            long end = pos + ScreenMaster.RecordHeaderSize + payload + 4;
            if (end > length) break; // torn by a crash
            entries.Add(new Entry(time, pos, count, payload, kind == ScreenMaster.KindKey));
            lastTime = time; pos = end;
        }
        // The last record is the one a crash may have torn half way: check it fully.
        while (entries.Count > 0 && !Valid(entries[^1])) entries.RemoveAt(entries.Count - 1);
        // A recording must begin with a key frame; anything before the first one cannot be drawn.
        int firstKey = entries.FindIndex(e => e.Key);
        if (firstKey < 0) entries.Clear(); else if (firstKey > 0) entries.RemoveRange(0, firstKey);
    }

    private bool Valid(Entry e)
    {
        var data = ReadRecord(e);
        return Crc32.Compute(data.AsSpan(4, ScreenMaster.RecordHeaderSize - 4 + e.PayloadLength)) ==
               BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(ScreenMaster.RecordHeaderSize + e.PayloadLength));
    }

    private byte[] ReadRecord(Entry e)
    {
        int size = ScreenMaster.RecordHeaderSize + e.PayloadLength + 4;
        if (scratch.Length < size) scratch = new byte[size];
        file.Position = e.Offset; file.ReadExactly(scratch, 0, size);
        return scratch;
    }

    /// <summary>Index of the record shown at time t (the first record before it starts).</summary>
    public int IndexAt(double t)
    {
        long ticks = ScreenMaster.Ticks(t) + 5_000; // 0.5 ms tolerance, like the video reader
        int lo = 0, hi = entries.Count - 1, found = 0;
        while (lo <= hi) { int mid = (lo + hi) / 2; if (entries[mid].Time <= ticks) { found = mid; lo = mid + 1; } else hi = mid - 1; }
        return found;
    }

    /// <summary>
    /// Make <see cref="Pixels"/> show the picture at time t. Returns false when it did not change.
    /// <paramref name="changed"/> receives the tile indices that changed, or null for the whole picture.
    /// </summary>
    public bool SeekTo(double t, out List<int>? changed)
    {
        changed = null;
        if (entries.Count == 0) return false;
        int target = IndexAt(t);
        if (target == current) { changed = []; return false; }
        int key = target; while (!entries[key].Key) key--;
        int start = current < 0 || target < current || key > current ? key : current + 1;
        var set = start == key ? null : new HashSet<int>();
        for (int i = start; i <= target; i++) Apply(entries[i], set);
        current = target;
        changed = set?.ToList();
        return true;
    }

    private void Apply(Entry e, HashSet<int>? changed)
    {
        var data = ReadRecord(e);
        uint crc = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(ScreenMaster.RecordHeaderSize + e.PayloadLength));
        if (Crc32.Compute(data.AsSpan(4, ScreenMaster.RecordHeaderSize - 4 + e.PayloadLength)) != crc) throw new InvalidDataException("A screen master record is damaged.");
        var parts = new (int Index, int Offset, int Length)[e.Tiles];
        int at = ScreenMaster.RecordHeaderSize;
        for (int k = 0; k < e.Tiles; k++)
        {
            int index = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at)), len = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at + 4));
            parts[k] = (index, at + 8, len); at += 8 + len;
            changed?.Add(index);
        }
        bool key = e.Key; int width = Width, height = Height; var pixels = Pixels;
        Parallel.For(0, parts.Length, k =>
        {
            var (index, offset, len) = parts[k];
            var (x, y, w, h) = ScreenMaster.TileRect(index, width, height);
            int n = w * h * 3; byte[] raw = ArrayPool<byte>.Shared.Rent(n);
            try
            {
                if (!BrotliDecoder.TryDecompress(data.AsSpan(offset, len), raw.AsSpan(0, n), out int got) || got != n)
                    throw new InvalidDataException("A screen master tile is damaged.");
                int stride = width * 4, i = 0;
                for (int r = 0; r < h; r++)
                {
                    int o = (y + r) * stride + x * 4;
                    for (int c = 0; c < w; c++, o += 4)
                        if (key) { pixels[o] = raw[i++]; pixels[o + 1] = raw[i++]; pixels[o + 2] = raw[i++]; }
                        else { pixels[o] ^= raw[i++]; pixels[o + 1] ^= raw[i++]; pixels[o + 2] ^= raw[i++]; }
                }
            }
            finally { ArrayPool<byte>.Shared.Return(raw); }
        });
    }

    public void Dispose() => file.Dispose();
}

/// <summary>Appends master records to a file; the file is readable at any moment (crash-safe).</summary>
public sealed class ScreenMasterFileWriter : IDisposable
{
    private readonly FileStream file;
    private readonly ScreenMasterEncoder encoder;
    private long lastKey = long.MinValue, lastTime = long.MinValue;

    public long Bytes => file.Length;
    public int Records { get; private set; }
    public int Keys { get; private set; }
    public double LastTime => lastTime == long.MinValue ? 0 : ScreenMaster.Seconds(lastTime);

    public ScreenMasterFileWriter(string path, int width, int height)
    {
        encoder = new ScreenMasterEncoder(width, height);
        file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20);
        file.Write(ScreenMaster.Header(width, height));
        file.Flush();
    }

    /// <summary>Encode and append one frame. Returns false when nothing changed (no record written).</summary>
    public bool Write(byte[] frame, double seconds)
    {
        long time = Math.Max(ScreenMaster.Ticks(seconds), lastTime == long.MinValue ? 0 : lastTime + 1);
        bool key = lastKey == long.MinValue || time - lastKey >= ScreenMaster.Ticks(ScreenMaster.KeyInterval);
        var record = encoder.Encode(frame, time, key, out _);
        if (record == null) return false;
        file.Write(record);
        if (record[4] == ScreenMaster.KindKey) { lastKey = time; Keys++; }
        lastTime = time; Records++;
        return true;
    }

    /// <summary>Hand what was written to Windows, so it survives a crash of this program.</summary>
    public void Flush() => file.Flush(false);

    public void Dispose() { file.Flush(true); file.Dispose(); }
}
