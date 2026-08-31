namespace Ter2Generator;

/// <summary>
/// 地形数据：海拔矩阵以及由矩阵派生出的统计信息。
/// 矩阵下标为 [y, x]，y 表示行（长度方向），x 表示列（宽度方向）。
/// </summary>
public sealed class TerrainData
{
    private readonly TerrainStats _stats;

    /// <summary>宽度（列数，x 方向）。</summary>
    public int Width { get; }

    /// <summary>长度（行数，y 方向）。</summary>
    public int Length { get; }

    /// <summary>基准海拔（米），即地形最低基准。</summary>
    public float BaseElevation { get; }

    /// <summary>单个网格单元的尺寸（米），默认 1.0。</summary>
    public float CellSize { get; }

    /// <summary>海拔矩阵，下标 [y, x]，单位米。</summary>
    public float[,] Elevations { get; }

    /// <summary>元数据（UTF-8 文本），描述生成参数或来源信息，随 ter2 文件保存。</summary>
    public string Metadata { get; }

    public float MinElevation => _stats.MinElevation;
    public float MaxElevation => _stats.MaxElevation;
    public float AverageElevation => _stats.AverageElevation;

    /// <summary>最小坡度（度）。</summary>
    public float MinSlopeDegrees => _stats.MinSlopeDegrees;

    /// <summary>最大坡度（度）。</summary>
    public float MaxSlopeDegrees => _stats.MaxSlopeDegrees;

    /// <summary>平均坡度（度）。</summary>
    public float AverageSlopeDegrees => _stats.AverageSlopeDegrees;

    /// <summary>
    /// <paramref name="precomputedStats"/> 用于在生成/加载过程中顺带完成统计时跳过二次扫描；
    /// 不传则自动做一次单遍滚动统计。
    /// </summary>
    public TerrainData(
        int width,
        int length,
        float baseElevation,
        float cellSize,
        float[,] elevations,
        string? metadata = null,
        TerrainStats? precomputedStats = null)
    {
        if (width < 2 || length < 2)
            throw new ArgumentOutOfRangeException(nameof(width), "地形宽和长至少为 2。");
        if (cellSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(cellSize), "网格尺寸必须大于 0。");
        if (elevations is null)
            throw new ArgumentNullException(nameof(elevations));
        if (elevations.GetLength(0) != length || elevations.GetLength(1) != width)
            throw new ArgumentException($"海拔矩阵尺寸应为 [{length}, {width}]，实际为 [{elevations.GetLength(0)}, {elevations.GetLength(1)}]。", nameof(elevations));

        Width = width;
        Length = length;
        BaseElevation = baseElevation;
        CellSize = cellSize;
        Elevations = elevations;
        Metadata = metadata ?? string.Empty;
        _stats = precomputedStats ?? TerrainStats.Compute(elevations, width, length, cellSize);
    }
}
