using System.Text;

namespace Ter2Generator;

/// <summary>
/// ter2 地形文件格式（版本 1.0）读写器，严格只支持 1.0。
/// 文件布局：
/// <code>
/// ┌──────────────────────────────┐
/// │ 固定 128 字节文件头           │  magic "ter2"、版本 1.0、宽长、基准海拔、
/// │                              │  网格尺寸、各信息节长度、FNV-1a 64 校验和
/// ├──────────────────────────────┤
/// │ 海拔信息矩阵                 │  width × length 个 float32（LE），行主序 [y,x]
/// ├──────────────────────────────┤
/// │ 地表信息                     │  当前版本为空节（长度 0）
/// ├──────────────────────────────┤
/// │ 水信息                       │  当前版本为空节（长度 0）
/// ├──────────────────────────────┤
/// │ 元数据                       │  UTF-8 文本
/// └──────────────────────────────┘
/// </code>
/// 校验和：FNV-1a 64 位，覆盖整个文件内容（校验和字段本身按 0 参与计算）。
/// 读取采用分块流式（按行填充海拔矩阵并同步累计哈希），峰值内存约 4 字节/格。
/// </summary>
public static class Ter2Serializer
{
    public const string Magic = "ter2"; // 魔数
    public const byte VersionMajor = 1; // 主版本号
    public const byte VersionMinor = 0; // 副版本号
    public const int HeaderSize = 128;

    private const int ChecksumOffset = 40;
    private const int ChecksumSize = 8;

    private const ulong FnvOffsetBasis = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;

    public static void Save(TerrainData data, string path)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(path);

        byte[] metadata = Encoding.UTF8.GetBytes(data.Metadata ?? string.Empty);
        byte[] header = BuildHeader(data, metadata.Length, checksum: 0);
        int rowBytes = checked(data.Width * sizeof(float));
        var rowBuffer = new byte[rowBytes];

        using var stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);

        // 累计整个文件（校验和字段跳过）的 FNV-1a 64
        ulong checksum = FnvOffsetBasis;
        checksum = Fnv64Step(checksum, header.AsSpan(0, ChecksumOffset));
        checksum = Fnv64Step(checksum, header.AsSpan(ChecksumOffset + ChecksumSize));

        // 写头部（校验和占位 0），逐行写海拔并同步累计哈希，最后写元数据
        stream.Write(header, 0, header.Length);
        for (int y = 0; y < data.Length; y++)
        {
            Buffer.BlockCopy(data.Elevations, y * rowBytes, rowBuffer, 0, rowBytes);
            stream.Write(rowBuffer, 0, rowBytes);
            checksum = Fnv64Step(checksum, rowBuffer);
        }
        if (metadata.Length > 0)
        {
            stream.Write(metadata, 0, metadata.Length);
            checksum = Fnv64Step(checksum, metadata);
        }

        // 回填校验和
        WriteUInt64LE(header, ChecksumOffset, checksum);
        stream.Position = ChecksumOffset;
        stream.Write(header, ChecksumOffset, ChecksumSize);
    }

    /// <summary>
    /// 读取文件头并返回宽/长，用于打开前预判尺寸（例如决定是否显示进度条）。
    /// 只做头部校验（魔数、版本、尺寸），完整校验由 <see cref="Load"/> 负责。
    /// </summary>
    public static (int Width, int Length) PeekDimensions(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < HeaderSize)
            throw new InvalidDataException($"不是有效的 ter2 文件：文件过小（{stream.Length} 字节）。");

        var header = new byte[HeaderSize];
        ReadExactly(stream, header, HeaderSize);
        HeaderFields h = ParseHeader(header);
        if (h.Width < 2 || h.Length < 2)
            throw new InvalidDataException($"无效的地形尺寸：{h.Width} x {h.Length}。");
        return (h.Width, h.Length);
    }

    public static TerrainData Load(string path, IProgress<int>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(path);

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

        if (stream.Length < HeaderSize)
            throw new InvalidDataException($"不是有效的 ter2 文件：文件过小（{stream.Length} 字节）。");

        // ---- 文件头（整块读入 128 字节，用于解析与哈希） ----
        var header = new byte[HeaderSize];
        ReadExactly(stream, header, HeaderSize);
        HeaderFields h = ParseHeader(header);

        ValidateHeader(h.Width, h.Length, h.BaseElevation, h.CellSize,
            h.ElevationSize, h.SurfaceSize, h.WaterSize, h.MetadataSize, stream.Length);

        // ---- 累计整个文件（校验和字段跳过）的 FNV-1a 64 ----
        ulong hash = FnvOffsetBasis;
        hash = Fnv64Step(hash, header.AsSpan(0, ChecksumOffset));
        hash = Fnv64Step(hash, header.AsSpan(ChecksumOffset + ChecksumSize));

        // ---- 海拔信息矩阵：按行流式读取，边填充边哈希 ----
        int rowBytes = checked(h.Width * sizeof(float));
        var rowBuffer = new byte[rowBytes];
        var rowFloats = new float[h.Width];
        var elevations = new float[h.Length, h.Width];
        var accumulator = new TerrainStatsAccumulator(h.Width, h.CellSize);
        for (int y = 0; y < h.Length; y++)
        {
            ReadExactly(stream, rowBuffer, rowBytes);
            hash = Fnv64Step(hash, rowBuffer);
            Buffer.BlockCopy(rowBuffer, 0, rowFloats, 0, rowBytes);

            for (int x = 0; x < h.Width; x++)
            {
                if (float.IsNaN(rowFloats[x]) || float.IsInfinity(rowFloats[x]))
                    throw new InvalidDataException("地形文件已损坏：海拔数据包含无效数值（NaN/无穷）。");
            }

            Buffer.BlockCopy(rowFloats, 0, elevations, y * rowBytes, rowBytes);
            accumulator.AddRow(rowFloats);

            if (progress is not null && (y % 8 == 0 || y == h.Length - 1))
                progress.Report((int)(y * 90.0 / h.Length));
        }
        TerrainStats stats = accumulator.Finish();

        // ---- 地表 / 水信息：流式累计哈希（当前为空节，兼容未来扩展） ----
        hash = HashSection(stream, hash, h.SurfaceSize);
        hash = HashSection(stream, hash, h.WaterSize);

        // ---- 元数据：读取并累计哈希 ----
        string metadata = string.Empty;
        if (h.MetadataSize > 0)
        {
            var metadataBytes = new byte[h.MetadataSize];
            ReadExactly(stream, metadataBytes, metadataBytes.Length);
            hash = Fnv64Step(hash, metadataBytes);
            metadata = Encoding.UTF8.GetString(metadataBytes);
        }

        if (hash != h.Checksum)
            throw new InvalidDataException("地形文件已损坏：校验和不匹配，文件内容可能已被修改。");

        progress?.Report(95); // 流式读取完成，进入统计计算
        var result = new TerrainData(h.Width, h.Length, h.BaseElevation, h.CellSize, elevations, metadata, stats);
        progress?.Report(100);
        return result;
    }

    private readonly record struct HeaderFields(
        int Width,
        int Length,
        float BaseElevation,
        float CellSize,
        uint ElevationSize,
        uint SurfaceSize,
        uint WaterSize,
        uint MetadataSize,
        ulong Checksum);

    /// <summary>
    /// 版本与魔数校验
    /// </summary>
    /// <param name="header"></param>
    /// <returns></returns>
    /// <exception cref="InvalidDataException"></exception>
    private static HeaderFields ParseHeader(byte[] header)
    {
        string magic = Encoding.ASCII.GetString(header, 0, 4);
        if (magic != Magic)
            throw new InvalidDataException($"不是有效的 ter2 文件：魔数 \"{magic}\" 与预期 \"{Magic}\" 不符。");

        byte major = header[4];
        byte minor = header[5];
        if (major != VersionMajor || minor != VersionMinor)
            throw new InvalidDataException($"不支持的文件格式版本 {major}.{minor}，当前仅支持 {VersionMajor}.{VersionMinor}。");

        return new HeaderFields(
            checked((int)ReadUInt32LE(header, 8)),
            checked((int)ReadUInt32LE(header, 12)),
            ReadSingleLE(header, 16),
            ReadSingleLE(header, 20),
            ReadUInt32LE(header, 24),
            ReadUInt32LE(header, 28),
            ReadUInt32LE(header, 32),
            ReadUInt32LE(header, 36),
            ReadUInt64LE(header, ChecksumOffset));
    }

    private static byte[] BuildHeader(TerrainData data, int metadataSize, ulong checksum)
    {
        using var ms = new MemoryStream(HeaderSize);
        using var writer = new BinaryWriter(ms);
        writer.Write(Encoding.ASCII.GetBytes(Magic));
        writer.Write(VersionMajor);
        writer.Write(VersionMinor);
        writer.Write((ushort)0); // 保留

        writer.Write((uint)data.Width);
        writer.Write((uint)data.Length);
        writer.Write(data.BaseElevation);
        writer.Write(data.CellSize);
        writer.Write((uint)(data.Width * data.Length * sizeof(float))); // 海拔矩阵字节数
        writer.Write(0u); // 地表信息节长度（当前为空）
        writer.Write(0u); // 水信息节长度（当前为空）
        writer.Write((uint)metadataSize);
        writer.Write(checksum);

        // 补齐到 128 字节（offset 48 起为保留字段）
        for (int i = 0; i < HeaderSize - ChecksumOffset - ChecksumSize; i++)
            writer.Write((byte)0);
        return ms.ToArray();
    }

    private static void ValidateHeader(
        int width,
        int length,
        float baseElevation,
        float cellSize,
        uint elevationSize,
        uint surfaceSize,
        uint waterSize,
        uint metadataSize,
        long fileLength)
    {
        if (width < 2 || length < 2)
            throw new InvalidDataException($"无效的地形尺寸：{width} x {length}。");
        if (cellSize <= 0 || float.IsNaN(cellSize) || float.IsInfinity(cellSize))
            throw new InvalidDataException("无效的网格尺寸。");
        if (float.IsNaN(baseElevation) || float.IsInfinity(baseElevation))
            throw new InvalidDataException("无效的基准海拔。");

        ulong expectedElevation = (ulong)width * (ulong)length * sizeof(float);
        if (elevationSize != expectedElevation)
            throw new InvalidDataException($"海拔矩阵长度不一致：头中声明 {elevationSize}，按尺寸计算应为 {expectedElevation}。");

        ulong expectedTotal = (ulong)HeaderSize + expectedElevation + surfaceSize + waterSize + metadataSize;
        if (expectedTotal != (ulong)fileLength)
            throw new InvalidDataException($"文件长度不一致：按头信息应为 {expectedTotal} 字节，实际 {fileLength} 字节。");
    }

    /// <summary>流式读取一个信息节并累计哈希（避免整节载入内存）。</summary>
    private static ulong HashSection(Stream stream, ulong hash, uint size)
    {
        long remaining = size;
        var buffer = new byte[64 * 1024];
        while (remaining > 0)
        {
            int toRead = (int)Math.Min(remaining, buffer.Length);
            ReadExactly(stream, buffer, toRead);
            hash = Fnv64Step(hash, buffer.AsSpan(0, toRead));
            remaining -= toRead;
        }
        return hash;
    }

    private static void ReadExactly(Stream stream, byte[] buffer, int count)
    {
        int offset = 0;
        while (offset < count)
        {
            int read = stream.Read(buffer, offset, count - offset);
            if (read <= 0)
                throw new EndOfStreamException("文件意外结束，文件已损坏。");
            offset += read;
        }
    }

    private static ulong Fnv64Step(ulong hash, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
        {
            hash ^= b;
            hash *= FnvPrime;
        }
        return hash;
    }

    private static uint ReadUInt32LE(byte[] buffer, int offset)
    {
        return (uint)(buffer[offset]
                      | (buffer[offset + 1] << 8)
                      | (buffer[offset + 2] << 16)
                      | (buffer[offset + 3] << 24));
    }

    private static ulong ReadUInt64LE(byte[] buffer, int offset)
    {
        return ReadUInt32LE(buffer, offset) | ((ulong)ReadUInt32LE(buffer, offset + 4) << 32);
    }

    private static float ReadSingleLE(byte[] buffer, int offset)
    {
        return BitConverter.ToSingle(BitConverter.GetBytes(ReadUInt32LE(buffer, offset)), 0);
    }

    private static void WriteUInt64LE(byte[] buffer, int offset, ulong value)
    {
        for (int i = 0; i < ChecksumSize; i++)
            buffer[offset + i] = (byte)(value >> (8 * i));
    }
}
