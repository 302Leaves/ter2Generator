using that;
using that.preset;

namespace Ter2Generator;

/// <summary>
/// 地形生成入口：基于 ProceduralWorlds 库（原生 ProcedularWorlds.dll + C# 包装层）生成海拔数据。
/// </summary>
public static class TerrainGenerator
{
    /// <summary>默认海拔起伏幅度（米），平原地形使用低幅度。</summary>
    public const float DefaultElevationRange = 10f;

    /// <summary>默认噪声缩放。较高的缩放使逐格梯度更平缓，配合低幅度呈现平原效果。</summary>
    public const float DefaultMapZoom = 2f;

    /// <summary>默认网格尺寸：每个格点代表现实中的 1m × 1m。</summary>
    public const float DefaultCellSize = 1f;

    /// <summary>
    /// 生成一块宽 width、长 length 的矩形地形。
    /// 使用 ProceduralWorlds 默认地形预设（多层柏林噪声）生成平原地形：
    /// 每个格点对应现实 1m × 1m，海拔围绕基准海拔做低幅度起伏。
    /// </summary>
    /// <param name="width">宽度（列数）。</param>
    /// <param name="length">长度（行数）。</param>
    /// <param name="baseElevation">基准海拔（米），对应噪声为 0 的位置。</param>
    /// <param name="seed">随机种子。</param>
    /// <param name="elevationRange">海拔起伏幅度（米）。</param>
    /// <param name="mapZoom">噪声缩放系数。</param>
    /// <param name="progress">进度回调（0~100，可选；不传则无进度上报）。</param>
    public static TerrainData Generate(
        int width,
        int length,
        float baseElevation,
        uint seed = 0,
        float elevationRange = DefaultElevationRange,
        float mapZoom = DefaultMapZoom,
        IProgress<int>? progress = null)
    {
        if (width < 2 || length < 2)
            throw new ArgumentOutOfRangeException(nameof(width), "地形宽和长至少为 2。");
        if (elevationRange < 0)
            throw new ArgumentOutOfRangeException(nameof(elevationRange), "起伏幅度不能为负数。");

        using var generator = new Generator();

        // 使用默认地形预设：多层柏林噪声叠加，形成自然起伏。
        Presets.CreateDefaultTerrain(generator, seed, mapZoom);

        // 平原采样：每个格点 = 现实 1m × 1m，直接按整米坐标采样（无形状时为无限世界）。

        // ---- 第一次扫描：生成原始噪声并记录全局极值 ----
        var elevations = new float[length, width];
        double sum = 0;
        float minRaw = float.MaxValue;
        float maxRaw = float.MinValue;

        for (int y = 0; y < length; y++)
        {
            for (int x = 0; x < width; x++)
            {
                float h = generator.GetHeight(x, y);
                elevations[y, x] = h;
                sum += h;
                if (h < minRaw) minRaw = h;
                if (h > maxRaw) maxRaw = h;
            }
            if (progress is not null && (y % 8 == 0 || y == length - 1))
                progress.Report((int)(y * 90.0 / length)); // 前 90% 为采样阶段
        }

        // 计算去中心化后的缩放系数
        float mean = (float)(sum / (width * length));
        float rawRange = maxRaw - minRaw;
        float scale = (rawRange > 0) ? elevationRange / rawRange : 0f;

        // ---- 第二次扫描：应用中心化 + 缩放 + 平移到基准海拔 ----
        var row = new float[width];
        var accumulator = new TerrainStatsAccumulator(width, DefaultCellSize);
        for (int y = 0; y < length; y++)
        {
            for (int x = 0; x < width; x++)
            {
                // 核心公式：中心化 -> 缩放至目标极差 -> 平移到基准
                row[x] = baseElevation + (elevations[y, x] - mean) * scale;
            }
            Buffer.BlockCopy(row, 0, elevations, y * width * sizeof(float), width * sizeof(float));
            accumulator.AddRow(row);
            if (progress is not null && (y % 8 == 0 || y == length - 1))
                progress.Report(90 + (int)(y * 10.0 / length)); // 后 10% 为应用与统计阶段
        }

        string generatedAt = DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:sszzz");
        string metadata = $"generatedAt={generatedAt};seed={seed};elevationRange={elevationRange:0.###};" +
                          $"mapZoom={mapZoom:0.###};baseElevation={baseElevation:0.###};cellSize={DefaultCellSize:0.#}";
        var result = new TerrainData(width, length, baseElevation, DefaultCellSize, elevations, metadata,
            accumulator.Finish());
        progress?.Report(100);
        return result;
    }
}
