namespace Ter2Generator;

/// <summary>地形统计结果：海拔与坡度的最小值/最大值/平均值。</summary>
public readonly struct TerrainStats
{
    public float MinElevation { get; }
    public float MaxElevation { get; }
    public float AverageElevation { get; }
    public float MinSlopeDegrees { get; }
    public float MaxSlopeDegrees { get; }
    public float AverageSlopeDegrees { get; }

    internal TerrainStats(
        float minElevation,
        float maxElevation,
        float averageElevation,
        float minSlope,
        float maxSlope,
        float averageSlope)
    {
        MinElevation = minElevation;
        MaxElevation = maxElevation;
        AverageElevation = averageElevation;
        MinSlopeDegrees = minSlope;
        MaxSlopeDegrees = maxSlope;
        AverageSlopeDegrees = averageSlope;
    }

    /// <summary>独立对整块矩阵做单遍滚动统计（海拔 + 坡度一次扫描完成）。</summary>
    public static TerrainStats Compute(float[,] elevations, int width, int length, float cellSize)
    {
        var accumulator = new TerrainStatsAccumulator(width, cellSize);
        var row = new float[width];
        for (int y = 0; y < length; y++)
        {
            for (int x = 0; x < width; x++)
                row[x] = elevations[y, x];
            accumulator.AddRow(row);
        }
        return accumulator.Finish();
    }
}

/// <summary>
/// 单遍滚动统计器：行数据按顺序送入，海拔统计随行累计，
/// 坡度用“延迟一行”的中心差分（顶/底边退化为单侧差分），
/// 因此只需一次顺序扫描即可完成全部统计。
/// </summary>
internal sealed class TerrainStatsAccumulator
{
    private readonly int _width;
    private readonly float _cellSize;

    private int _rowsSeen;
    private float[]? _prevPrev; // 第 y-2 行
    private float[]? _prev;     // 第 y-1 行

    private double _elevationSum;
    private float _elevationMin = float.PositiveInfinity;
    private float _elevationMax = float.NegativeInfinity;

    private double _slopeSum;
    private float _slopeMin = float.PositiveInfinity;
    private float _slopeMax = float.NegativeInfinity;

    public TerrainStatsAccumulator(int width, float cellSize)
    {
        _width = width;
        _cellSize = cellSize;
    }

    public void AddRow(float[] row)
    {
        // 海拔统计（当前行）
        for (int x = 0; x < _width; x++)
        {
            float h = row[x];
            _elevationSum += h;
            if (h < _elevationMin) _elevationMin = h;
            if (h > _elevationMax) _elevationMax = h;
        }

        // 坡度：上一行（y-1）的差分需要 上上行（y-2，顶边时用自身）、上一行、当前行
        if (_prev is not null)
        {
            float[] up = _prevPrev ?? _prev;
            bool isTopEdge = (_prevPrev == null);  // 如果上上行不存在，说明 prev 是第一行
            AddSlopeRow(up, _prev, row, isTopEdge, isBottomEdge: false);
        }

        // 保留行的副本（调用方可复用缓冲区）
        _prevPrev = _prev;
        _prev = (float[])row.Clone();
        _rowsSeen++;
    }

    public TerrainStats Finish()
    {
        if (_rowsSeen == 0)
            throw new InvalidOperationException("没有任何行数据可统计。");

        // 最后一行（底边）：上边用 y-2（或自身），下边用自身
        if (_prev is not null)
        {
            float[] up = _prevPrev ?? _prev;
            AddSlopeRow(up, _prev, _prev, isTopEdge: false, isBottomEdge: true);
        }

        float count = _rowsSeen * _width;
        return new TerrainStats(
            _elevationMin,
            _elevationMax,
            (float)(_elevationSum / count),
            _slopeMin,
            _slopeMax,
            (float)(_slopeSum / count));
    }

    private void AddSlopeRow(float[] up, float[] mid, float[] down, bool isTopEdge, bool isBottomEdge)
    {
        for (int x = 0; x < _width; x++)
        {
            /*
            int xPrev = Math.Max(0, x - 1);
            int xNext = Math.Min(_width - 1, x + 1);
            float gx = (mid[xNext] - mid[xPrev]) / (2 * _cellSize);
            float gy = bottomEdge
                ? (mid[x] - up[x]) / (2 * _cellSize)
                : (down[x] - up[x]) / (2 * _cellSize);
            */

            // ---- X方向微分 ----
            float dx = (x == 0 || x == _width - 1) ? _cellSize : (2 * _cellSize);
            int xPrev = Math.Max(0, x - 1);
            int xNext = Math.Min(_width - 1, x + 1);
            float gx = (mid[xNext] - mid[xPrev]) / dx;

            // ---- Y方向微分 ----
            float dy = (isTopEdge || isBottomEdge) ? _cellSize : (2 * _cellSize);
            float gy = (down[x] - up[x]) / dy;

            float slope = (float)(Math.Atan(Math.Sqrt(gx * gx + gy * gy)) * 180.0 / Math.PI);
            _slopeSum += slope;
            if (slope < _slopeMin) _slopeMin = slope;
            if (slope > _slopeMax) _slopeMax = slope;
        }
    }
}
