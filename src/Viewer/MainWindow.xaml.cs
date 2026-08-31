using System.Runtime;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Ter2Generator;

namespace Viewer;

public partial class MainWindow : Window
{
    private const int MaxRenderSize = 1024;
    private const double MinZoom = 0.1;
    private const double MaxZoom = 16.0;
    private const long LargeTerrainBytesThreshold = 16L * 1024 * 1024;
    private const string BaseTitle = "地形生成器";
    private const string DefaultEmptyHint = "尚未生成地形\n\n点击下方“随机生成地形”，或打开 ter2 文件\n\n滚轮缩放，按住左键拖动平移";
    private TerrainData? _terrain;
    private bool _gridEnabled;
    private LinearGradientBrush _legendBrush = null!;

    // 地形视图状态：缩放、平移、位图尺寸（像素）、地形尺寸（格数/米）
    private double _zoom = 1.0;
    private double _translateX;
    private double _translateY;
    private int _bitmapWidth;
    private int _bitmapHeight;
    private int _terrainWidth;
    private int _terrainHeight;
    private bool _needsFit;
    private bool _isDragging;
    private Point _lastDragPoint;
    private Point _lastCursorPos;
    private bool _mouseOnMap;

    private static readonly (float Pos, byte R, byte G, byte B)[] ColorStops =
    {
        (0.00f, 22, 60, 130),   // 深蓝：低海拔
        (0.20f, 42, 120, 110),  // 青绿
        (0.45f, 84, 150, 72),   // 绿色
        (0.65f, 140, 118, 62),  // 黄褐
        (0.82f, 190, 168, 130), // 浅褐
        (1.00f, 245, 245, 240), // 雪白：高海拔
    };

    public MainWindow()
    {
        InitializeComponent();
        EmptyHint.Text = DefaultEmptyHint;
        MapViewport.Cursor = Cursors.Arrow;
        BuildLegendBrush();
        Log("程序已启动，就绪。");
    }

    private void Log(string message)
    {
        LogList.Items.Add(new LogEntry(DateTime.Now.ToString("HH:mm:ss"), message));
        LogList.ScrollIntoView(LogList.Items[^1]);
    }

    private sealed record LogEntry(string Time, string Message);

    private sealed record MetadataEntry(string Key, string Value);

    // ---------- 按钮事件 ----------

    private async void OnGenerateClicked(object sender, RoutedEventArgs e)
    {
        if (!TryParseInputs(out int width, out int length, out float baseElevation, out uint? seed, out float elevationRange, out float mapZoom))
            return;

        uint finalSeed = seed ?? (uint)Random.Shared.Next();
        bool showProgress = width >= 1000 && length >= 1000;
        ShowGeneratingHint("正在生成地形，请稍候…");
        if (showProgress)
            ShowProgressMask("正在生成地形…");
        SetBusy(true);
        Log($"开始生成地形：{width} 列 x {length} 行，基准海拔 {baseElevation:0.###} m，起伏幅度 {elevationRange:0.###} m，细节丰富度 {mapZoom:0.###}，种子 {finalSeed} ...");

        var progress = new Progress<int>(UpdateProgress);
        try
        {
            var data = await Task.Run(() =>
                TerrainGenerator.Generate(width, length, baseElevation, finalSeed, elevationRange, mapZoom,
                    showProgress ? progress : null));

            HideProgressMask();
            ShowTerrain(data);
            Title = $"{BaseTitle} - 生成地形 {width}x{length}";
            Log($"生成完成：{data.Width} x {data.Length}，海拔 {data.MinElevation:0.##} ~ {data.MaxElevation:0.##} m。");
        }
        catch (Exception ex)
        {
            HideProgressMask();
            Log($"生成失败：{ex.Message}");
            EmptyHint.Text = "生成失败，请查看右侧日志";
            EmptyHint.Visibility = Visibility.Visible;
        }
        finally
        {
            SetBusy(false);
        }
    }

    /// <summary>
    /// 打开 ter2 地形文件
    /// </summary>
    /// <param name="sender"></param>
    /// <param name="e"></param>
    private async void OnOpenClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "打开 ter2 地形文件",
            Filter = "ter2 地形文件 (*.ter2)|*.ter2|所有文件 (*.*)|*.*",
        };

        if (dialog.ShowDialog(this) != true)
            return;

        int peekWidth, peekLength;
        try
        {
            (peekWidth, peekLength) = Ter2Serializer.PeekDimensions(dialog.FileName);
        }
        catch (Exception ex)
        {
            Log($"打开失败：{ex.Message}");
            return;
        }

        bool showProgress = peekWidth >= 1000 && peekLength >= 1000;
        ShowGeneratingHint("正在打开地形，请稍候…");
        if (showProgress)
            ShowProgressMask("正在打开地形…");
        SetBusy(true);
        var progress = new Progress<int>(UpdateProgress);
        try
        {
            var data = await Task.Run(() => Ter2Serializer.Load(dialog.FileName, showProgress ? progress : null));
            HideProgressMask();
            ShowTerrain(data);
            SetOpenedFileTitle(dialog.FileName);
            Log($"已打开地形文件：{dialog.FileName}");
            Log($"文件信息：{data.Width} x {data.Length}，海拔 {data.MinElevation:0.##} ~ {data.MaxElevation:0.##} m。");
        }
        catch (Exception ex)
        {
            HideProgressMask();
            Log($"打开失败：{ex.Message}");
            EmptyHint.Text = "打开失败，请查看右侧日志";
            EmptyHint.Visibility = Visibility.Visible;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void OnSaveClicked(object sender, RoutedEventArgs e)
    {
        if (_terrain is null)
        {
            Log("没有可保存的地形，请先生成或打开地形。");
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "保存 ter2 地形文件",
            Filter = "ter2 地形文件 (*.ter2)|*.ter2|所有文件 (*.*)|*.*",
            DefaultExt = ".ter2",
            AddExtension = true,
            FileName = $"terrain_{DateTime.Now:yyyyMMdd_HHmmss}_{_terrain.Width}x{_terrain.Length}.ter2",
        };

        if (dialog.ShowDialog(this) != true)
            return;

        var dataToSave = _terrain;
        SaveMaskText.Text = "正在保存地形，请稍候…";
        SaveMask.Visibility = Visibility.Visible;
        SetBusy(true);
        try
        {
            await Task.Run(() => Ter2Serializer.Save(dataToSave, dialog.FileName));
            long size = new FileInfo(dialog.FileName).Length;
            Log($"已保存地形文件：{dialog.FileName}（{size} 字节）");
        }
        catch (Exception ex)
        {
            Log($"保存失败：{ex.Message}");
        }
        finally
        {
            SaveMask.Visibility = Visibility.Collapsed;
            SetBusy(false);
        }
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        if (_terrain is null)
        {
            Log("当前没有地形，无需关闭。");
            return;
        }
        ReleaseTerrain();
        EmptyHint.Text = DefaultEmptyHint;
        EmptyHint.Visibility = Visibility.Visible;
        Log("已关闭地形。");
    }

    /// <summary>标题显示打开的 ter2 文件完整路径（支持含空格/中文的路径）。</summary>
    private void SetOpenedFileTitle(string filePath)
    {
        Title = $"{BaseTitle} - {filePath}";
    }

    /// <summary>恢复默认生成参数；若已处于默认值则不做任何修改。</summary>
    private void OnRestoreDefaultsClicked(object sender, RoutedEventArgs e)
    {
        const int defaultWidth = 256;
        const int defaultLength = 256;
        const string defaultBase = "0";
        const string defaultElevationRange = "10";
        const string defaultMapZoom = "2";

        bool isDefault = WidthInput.Text.Trim() == defaultWidth.ToString()
            && LengthInput.Text.Trim() == defaultLength.ToString()
            && BaseElevationInput.Text.Trim() == defaultBase
            && ElevationRangeInput.Text.Trim() == defaultElevationRange
            && MapZoomInput.Text.Trim() == defaultMapZoom
            && SeedInput.Text.Trim().Length == 0;

        if (isDefault)
        {
            Log("参数已是默认值。");
            return;
        }

        WidthInput.Text = defaultWidth.ToString();
        LengthInput.Text = defaultLength.ToString();
        BaseElevationInput.Text = defaultBase;
        ElevationRangeInput.Text = defaultElevationRange;
        MapZoomInput.Text = defaultMapZoom;
        SeedInput.Text = string.Empty;
        Log("已恢复默认参数。");
    }

    /// <summary>“显示网格”开关：勾选后在地形图上叠加网格线，取消后清除。</summary>
    private void OnGridToggleClicked(object sender, RoutedEventArgs e)
    {
        _gridEnabled = GridToggleButton.IsChecked == true;
        if (GridToggleButton.IsChecked == true)
            RedrawGrid();
        else
            GridCanvas.Children.Clear();
    }

    /// <summary>重置地形视图为“适应窗口”（缩放、平移回到居中适配）。</summary>
    private void OnResetViewClicked(object sender, RoutedEventArgs e)
    {
        if (TerrainImage.Source is null)
            return;
        ResetMapView();
        Log("已重置地形视图。");
    }

    // ---------- 辅助 ----------

    private bool TryParseInputs(out int width, out int length, out float baseElevation, out uint? seed, out float elevationRange, out float mapZoom)
    {
        width = length = 0;
        baseElevation = 0;
        seed = null;
        elevationRange = 0;
        mapZoom = 0;

        if (!int.TryParse(WidthInput.Text.Trim(), out width) || width < 2)
        {
            Log("输入错误：宽度需为不小于 2 的整数。");
            return false;
        }
        if (!int.TryParse(LengthInput.Text.Trim(), out length) || length < 2)
        {
            Log("输入错误：长度需为不小于 2 的整数。");
            return false;
        }
        if (!float.TryParse(BaseElevationInput.Text.Trim(), out baseElevation))
        {
            Log("输入错误：基准海拔需为数字。");
            return false;
        }
        if (!float.TryParse(ElevationRangeInput.Text.Trim(), out elevationRange) || elevationRange < 0)
        {
            Log("输入错误：起伏幅度需为不小于 0 的数字。");
            return false;
        }
        if (!float.TryParse(MapZoomInput.Text.Trim(), out mapZoom) || mapZoom < 0.1f || mapZoom > 10f)
        {
            Log("输入错误：细节丰富度需为 0.1 ~ 10 的数字。");
            return false;
        }

        string seedText = SeedInput.Text.Trim();
        if (seedText.Length > 0)
        {
            if (!uint.TryParse(seedText, out uint parsedSeed))
            {
                Log("输入错误：随机种子需为 0 ~ 4294967295 的整数，或留空。");
                return false;
            }
            seed = parsedSeed;
        }

        return true;
    }

    private void SetBusy(bool busy)
    {
        GenerateButton.IsEnabled = !busy;
        OpenButton.IsEnabled = !busy;
        SaveButton.IsEnabled = !busy;
        CloseButton.IsEnabled = !busy;
        RestoreDefaultsButton.IsEnabled = !busy;
        // 网格/重置按钮与地形是否存在联动：忙碌期间一律禁用，结束时按当前地形恢复
        GridToggleButton.IsEnabled = !busy && _terrain is not null;
        ResetViewButton.IsEnabled = !busy && _terrain is not null;
        WidthInput.IsEnabled = !busy;
        LengthInput.IsEnabled = !busy;
        BaseElevationInput.IsEnabled = !busy;
        ElevationRangeInput.IsEnabled = !busy;
        MapZoomInput.IsEnabled = !busy;
        SeedInput.IsEnabled = !busy;
    }

    private void ShowTerrain(TerrainData data)
    {
        _terrain = data;
        // 先恢复标尺/网格按钮的可见性与可用性，再渲染地形，
        // 避免在标尺尚未参与布局（宽度为 0）时绘制刻度。
        RulerCorner.Visibility = Visibility.Visible;
        TopRulerHost.Visibility = Visibility.Visible;
        LeftRulerHost.Visibility = Visibility.Visible;
        GridToggleButton.IsChecked = _gridEnabled;
        GridToggleButton.IsEnabled = true;
        ResetViewButton.IsEnabled = true;
        MapViewport.Cursor = Cursors.SizeAll;
        RenderTerrain(data);
        UpdateInfo(data);
        UpdateLegend(data);
        RefreshGrid();
        UpdateCursorInfo(_lastCursorPos);
    }

    /// <summary>构建与热力图同款配色的纵向渐变条（底部=最小海拔，顶部=最大海拔）。</summary>
    private void BuildLegendBrush()
    {
        _legendBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 1),
            EndPoint = new Point(0, 0),
        };
        foreach (var (pos, r, g, b) in ColorStops)
            _legendBrush.GradientStops.Add(new GradientStop(Color.FromRgb(r, g, b), pos));
        LegendBar.Background = _legendBrush;
    }

    /// <summary>按当前地形的最小/最大海拔刷新图例刻度（5 个：min、25%、50%、75%、max）。</summary>
    private void UpdateLegend(TerrainData data)
    {
        float min = data.MinElevation;
        float max = data.MaxElevation;
        float range = max - min;

        LegendMaxValue.Text = max.ToString("0.00");
        LegendQ3Value.Text = (min + range * 0.75f).ToString("0.00");
        LegendMidValue.Text = (min + range * 0.50f).ToString("0.00");
        LegendQ1Value.Text = (min + range * 0.25f).ToString("0.00");
        LegendMinValue.Text = min.ToString("0.00");
        LegendPanel.Visibility = Visibility.Visible;
    }

    private void UpdateInfo(TerrainData data)
    {
        TerrainWidthValue.Text = $"{data.Width} m";
        TerrainLengthValue.Text = $"{data.Length} m";
        AverageElevationValue.Text = $"{data.AverageElevation:0.##} m";
        MaxElevationValue.Text = $"{data.MaxElevation:0.##} m";
        MinElevationValue.Text = $"{data.MinElevation:0.##} m";
        AverageSlopeValue.Text = $"{data.AverageSlopeDegrees:0.##}°";
        MaxSlopeValue.Text = $"{data.MaxSlopeDegrees:0.##}°";
        MinSlopeValue.Text = $"{data.MinSlopeDegrees:0.##}°";

        var entries = ParseMetadata(data.Metadata);
        MetadataItems.ItemsSource = entries;
        MetadataHeader.Visibility = entries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearInfo()
    {
        TerrainWidthValue.Text = "-";
        TerrainLengthValue.Text = "-";
        AverageElevationValue.Text = "-";
        MaxElevationValue.Text = "-";
        MinElevationValue.Text = "-";
        AverageSlopeValue.Text = "-";
        MaxSlopeValue.Text = "-";
        MinSlopeValue.Text = "-";
        MetadataItems.ItemsSource = null;
        MetadataHeader.Visibility = Visibility.Collapsed;
    }

    /// <summary>把 "key=value;key=value;..." 形式的元数据拆成键值列表，每项占一行。</summary>
    private static List<MetadataEntry> ParseMetadata(string? metadata)
    {
        if (string.IsNullOrWhiteSpace(metadata))
            return [];

        var entries = new List<MetadataEntry>();
        foreach (string part in metadata.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.IndexOf('=');
            if (eq > 0)
                entries.Add(new MetadataEntry(part[..eq].Trim(), part[(eq + 1)..].Trim()));
            else
                entries.Add(new MetadataEntry(part, string.Empty));
        }
        return entries;
    }

    /// <summary>生成期间清空显示区并释放旧地形，改为展示提示文字。</summary>
    private void ShowGeneratingHint(string hint)
    {
        ReleaseTerrain();
        EmptyHint.Text = hint;
        EmptyHint.Visibility = Visibility.Visible;
    }

    /// <summary>显示进度蒙版（大地形生成/打开时），隐藏文字提示。</summary>
    private void ShowProgressMask(string text)
    {
        EmptyHint.Visibility = Visibility.Collapsed;
        ProgressMaskText.Text = text;
        ProgressBar.Value = 0;
        ProgressPercentText.Text = "0%";
        ProgressMask.Visibility = Visibility.Visible;
    }

    private void HideProgressMask()
    {
        ProgressMask.Visibility = Visibility.Collapsed;
    }

    private void UpdateProgress(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        ProgressBar.Value = percent;
        ProgressPercentText.Text = $"{percent}%";
    }

    /// <summary>
    /// 释放当前地形占用的引用（海拔矩阵、显示位图、信息数据），并立即回收内存。
    /// 大尺寸海拔矩阵位于大对象堆（LOH），WriteableBitmap 还持有非托管内存，
    /// 若不主动回收，旧地形会一直滞留到下一次 GC 才被释放。
    /// 只有释放对象较大（≥16MB）时才做压缩式强制回收，小地形交给常规 GC，避免切换卡顿。
    /// </summary>
    private void ReleaseTerrain()
    {
        bool reclaim = IsLargeTerrain(_terrain);
        _terrain = null;
        Title = BaseTitle;
        CursorCoordValue.Text = "(-, -)";
        CursorElevationValue.Text = "-";
        CursorZoomValue.Text = "-";
        SaveMask.Visibility = Visibility.Collapsed;
        ProgressMask.Visibility = Visibility.Collapsed;
        TerrainImage.Source = null;
        GridCanvas.Children.Clear();
        TopRuler.Children.Clear();
        LeftRuler.Children.Clear();
        RulerCorner.Visibility = Visibility.Collapsed;
        TopRulerHost.Visibility = Visibility.Collapsed;
        LeftRulerHost.Visibility = Visibility.Collapsed;
        GridToggleButton.IsEnabled = false;
        ResetViewButton.IsEnabled = false;
        MapViewport.Cursor = Cursors.Arrow;
        _zoom = 1.0;
        _translateX = _translateY = 0;
        _needsFit = false;
        LegendPanel.Visibility = Visibility.Collapsed;
        ClearInfo();
        if (reclaim)
            ReclaimMemory();
    }

    /// <summary>判断地形数据是否足够大，值得立即做压缩式强制回收。</summary>
    private static bool IsLargeTerrain(TerrainData? terrain)
    {
        return terrain is not null
               && (long)terrain.Width * terrain.Length * sizeof(float) >= LargeTerrainBytesThreshold;
    }

    private static void ReclaimMemory()
    {
        // 压缩一次大对象堆，回收非托管资源（位图等），再补一轮收集。
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
    }

    // ---------- 地形渲染 ----------

    private void RenderTerrain(TerrainData data)
    {
        int srcW = data.Width;
        int srcH = data.Length;
        int dstW = Math.Min(srcW, MaxRenderSize);
        int dstH = Math.Min(srcH, MaxRenderSize);

        var bitmap = new WriteableBitmap(dstW, dstH, 96, 96, PixelFormats.Bgra32, null);
        var pixels = new byte[dstW * dstH * 4];

        float min = data.MinElevation;
        float range = data.MaxElevation - min;

        for (int dy = 0; dy < dstH; dy++)
        {
            float sy = dstH == 1 ? 0f : dy * (srcH - 1f) / (dstH - 1f);
            for (int dx = 0; dx < dstW; dx++)
            {
                float sx = dstW == 1 ? 0f : dx * (srcW - 1f) / (dstW - 1f);
                float h = SampleBilinear(data.Elevations, sx, sy);
                float t = range <= 0 ? 0.5f : (h - min) / range;
                (byte r, byte g, byte b) = HeightColor(t);

                int index = (dy * dstW + dx) * 4;
                pixels[index] = b;
                pixels[index + 1] = g;
                pixels[index + 2] = r;
                pixels[index + 3] = 255;
            }
        }

        bitmap.WritePixels(new Int32Rect(0, 0, dstW, dstH), pixels, dstW * 4, 0);
        TerrainImage.Source = bitmap;
        TerrainImage.Width = dstW;
        TerrainImage.Height = dstH;
        _terrainWidth = srcW;
        _terrainHeight = srcH;
        _bitmapWidth = dstW;
        _bitmapHeight = dstH;
        EmptyHint.Visibility = Visibility.Collapsed;
        _needsFit = true;
        // 等布局完成后（标尺/视口获得实际尺寸）再适配视图与绘制标尺。
        MapViewport.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(TryFitMapView));
    }

    // ---------- 地形视图：缩放 / 平移 / 标尺 ----------

    /// <summary>把地形图缩放到适应视口并居中。</summary>
    private void ResetMapView()
    {
        if (_bitmapWidth <= 0 || _bitmapHeight <= 0)
            return;

        double vw = MapViewport.ActualWidth;
        double vh = MapViewport.ActualHeight;
        if (vw <= 0 || vh <= 0)
        {
            _needsFit = true;
            return;
        }

        double fit = Math.Min(vw / _bitmapWidth, vh / _bitmapHeight);
        _zoom = Math.Clamp(fit, MinZoom, MaxZoom);
        _translateX = (vw - _bitmapWidth * _zoom) / 2;
        _translateY = (vh - _bitmapHeight * _zoom) / 2;
        _needsFit = false;
        ApplyMapTransform();
        RedrawRulers();
        RefreshGrid();
        UpdateCursorInfo(_lastCursorPos);
    }

    /// <summary>
    /// 延迟到布局完成后执行的视图初始化：标尺/视口获得实际尺寸后再适配，
    /// 避免在元素尚未测量（ActualWidth/Height 为 0）时绘制刻度导致异常。
    /// </summary>
    private void TryFitMapView()
    {
        if (TerrainImage.Source is null)
            return;
        if (MapViewport.ActualWidth <= 0 || MapViewport.ActualHeight <= 0)
        {
            _needsFit = true;
            return;
        }
        if (_needsFit)
            ResetMapView();
        else
        {
            ClampMapPosition();
            ApplyMapTransform();
            RedrawRulers();
            RefreshGrid();
        }
    }

    private void ApplyMapTransform()
    {
        MapCanvas.RenderTransform = new MatrixTransform(_zoom, 0, 0, _zoom, _translateX, _translateY);
    }

    /// <summary>限制平移范围，保证地形图至少有一部分可见（小图保持居中）。</summary>
    private void ClampMapPosition()
    {
        double vw = MapViewport.ActualWidth;
        double vh = MapViewport.ActualHeight;
        if (vw <= 0 || vh <= 0)
            return;

        double imgW = _bitmapWidth * _zoom;
        double imgH = _bitmapHeight * _zoom;
        const double margin = 40;
        _translateX = imgW <= vw ? (vw - imgW) / 2 : Math.Clamp(_translateX, vw - imgW - margin, margin);
        _translateY = imgH <= vh ? (vh - imgH) / 2 : Math.Clamp(_translateY, vh - imgH - margin, margin);
    }

    /// <summary>滚轮缩放：以鼠标位置为锚点。</summary>
    private void OnMapMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (TerrainImage.Source is null)
            return;

        double factor = e.Delta > 0 ? 1.1 : 1 / 1.1;
        double newZoom = Math.Clamp(_zoom * factor, MinZoom, MaxZoom);
        if (Math.Abs(newZoom - _zoom) < 1e-9)
            return;

        var pos = e.GetPosition(MapViewport);
        double worldX = (pos.X - _translateX) / _zoom;
        double worldY = (pos.Y - _translateY) / _zoom;
        _zoom = newZoom;
        _translateX = pos.X - worldX * _zoom;
        _translateY = pos.Y - worldY * _zoom;
        ClampMapPosition();
        ApplyMapTransform();
        RedrawRulers();
        RefreshGrid();
        UpdateCursorInfo(_lastCursorPos);
        e.Handled = true;
    }

    private void OnMapMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (TerrainImage.Source is null || e.ChangedButton != MouseButton.Left)
            return;

        _isDragging = true;
        _lastDragPoint = e.GetPosition(MapViewport);
        MapViewport.CaptureMouse();
        e.Handled = true;
    }

    private void OnMapMouseMove(object sender, MouseEventArgs e)
    {
        var pos = e.GetPosition(MapViewport);
        _lastCursorPos = pos;
        _mouseOnMap = pos.X >= 0 && pos.Y >= 0
                      && pos.X <= MapViewport.ActualWidth && pos.Y <= MapViewport.ActualHeight;

        if (_isDragging)
        {
            _translateX += pos.X - _lastDragPoint.X;
            _translateY += pos.Y - _lastDragPoint.Y;
            _lastDragPoint = pos;
            ClampMapPosition();
            ApplyMapTransform();
            RedrawRulers();
            RefreshGrid();
        }

        UpdateCursorInfo(pos);
        e.Handled = _isDragging;
    }

    /// <summary>鼠标离开地形图：坐标与海拔恢复占位符（放大倍率保留）。</summary>
    private void OnMapMouseLeave(object sender, MouseEventArgs e)
    {
        _mouseOnMap = false;
        UpdateCursorInfo(_lastCursorPos);
    }

    private void OnMapMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging || e.ChangedButton != MouseButton.Left)
            return;

        _isDragging = false;
        MapViewport.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void OnMapViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        TryFitMapView();
    }

    /// <summary>
    /// 更新信息条：鼠标位置对应的世界坐标（米）、海拔（双线性采样）与当前放大倍率。
    /// 坐标越界时钳制到地图边缘。
    /// </summary>
    private void UpdateCursorInfo(Point pos)
    {
        if (_terrain is null || _bitmapWidth <= 0 || _bitmapHeight <= 0 || _zoom <= 0)
        {
            CursorCoordValue.Text = "(-, -)";
            CursorElevationValue.Text = "-";
            CursorZoomValue.Text = "-";
            return;
        }

        if (!_mouseOnMap)
        {
            // 鼠标不在地形图上：坐标与海拔显示占位符，放大倍率保留当前值
            CursorCoordValue.Text = "(-, -)";
            CursorElevationValue.Text = "-";
            CursorZoomValue.Text = $"×{_zoom:0.##}";
            return;
        }

        double pxPerMeterX = _zoom * (double)_bitmapWidth / _terrainWidth;
        double pxPerMeterY = _zoom * (double)_bitmapHeight / _terrainHeight;
        double worldX = Math.Clamp((pos.X - _translateX) / pxPerMeterX, 0, _terrainWidth - 1);
        double worldY = Math.Clamp((pos.Y - _translateY) / pxPerMeterY, 0, _terrainHeight - 1);
        float elevation = SampleBilinear(_terrain.Elevations, (float)worldX, (float)worldY);

        CursorCoordValue.Text = $"({worldX:0}, {worldY:0})";
        CursorElevationValue.Text = $"{elevation:0.##} m";
        CursorZoomValue.Text = $"×{_zoom:0.##}";
    }

    /// <summary>按当前视图范围重绘上下/左右标尺（世界坐标 = 米）。</summary>
    private void RedrawRulers()
    {
        TopRuler.Children.Clear();
        LeftRuler.Children.Clear();
        if (TerrainImage.Source is null || _terrainWidth <= 0 || _terrainHeight <= 0)
            return;

        double vw = MapViewport.ActualWidth;
        double vh = MapViewport.ActualHeight;
        if (vw <= 0 || vh <= 0)
            return;

        double pxPerMeterX = _zoom * _bitmapWidth / _terrainWidth;
        double pxPerMeterY = _zoom * _bitmapHeight / _terrainHeight;

        DrawRuler(TopRuler, horizontal: true,
            worldStart: -_translateX / pxPerMeterX,
            worldEnd: (vw - _translateX) / pxPerMeterX,
            pxPerMeter: pxPerMeterX,
            offset: _translateX);

        DrawRuler(LeftRuler, horizontal: false,
            worldStart: -_translateY / pxPerMeterY,
            worldEnd: (vh - _translateY) / pxPerMeterY,
            pxPerMeter: pxPerMeterY,
            offset: _translateY);
    }

    /// <summary>在指定标尺画布上绘制刻度线与数字，步长取“整齐”值（约 60px 一个刻度）。</summary>
    private void DrawRuler(Canvas canvas, bool horizontal, double worldStart, double worldEnd, double pxPerMeter, double offset)
    {
        if (pxPerMeter <= 0 || double.IsInfinity(pxPerMeter)
            || canvas.ActualWidth <= 0 || canvas.ActualHeight <= 0)
            return;

        double step = NiceStep(60 / pxPerMeter);
        if (step <= 0)
            return;

        int decimals = step >= 1 ? 0 : Math.Min(3, (int)Math.Ceiling(-Math.Log10(step)));
        double start = Math.Floor(worldStart / step) * step;
        double track = horizontal ? canvas.ActualWidth : canvas.ActualHeight;

        var tickBrush = new SolidColorBrush(Color.FromRgb(0x77, 0x77, 0x77));
        var labelBrush = new SolidColorBrush(Color.FromRgb(0xB8, 0xB8, 0xB8));
        double labelWidth = Math.Max(0, canvas.ActualWidth - 8);

        for (double world = start; world <= worldEnd; world += step)
        {
            double pos = world * pxPerMeter + offset;
            if (pos < -2 || pos > track + 2)
                continue;

            if (horizontal)
            {
                canvas.Children.Add(new Line
                {
                    X1 = pos, X2 = pos,
                    Y1 = Math.Max(0, canvas.ActualHeight - 6), Y2 = canvas.ActualHeight,
                    Stroke = tickBrush, StrokeThickness = 1,
                });
                var label = new TextBlock
                {
                    Text = world.ToString("F" + decimals),
                    Foreground = labelBrush,
                    FontSize = 10,
                };
                Canvas.SetLeft(label, pos + 2);
                Canvas.SetTop(label, 1);
                canvas.Children.Add(label);
            }
            else
            {
                canvas.Children.Add(new Line
                {
                    X1 = Math.Max(0, canvas.ActualWidth - 6), X2 = canvas.ActualWidth,
                    Y1 = pos, Y2 = pos,
                    Stroke = tickBrush, StrokeThickness = 1,
                });
                var label = new TextBlock
                {
                    Text = world.ToString("F" + decimals),
                    Foreground = labelBrush,
                    FontSize = 10,
                    Width = labelWidth,
                    TextAlignment = TextAlignment.Right,
                };
                Canvas.SetLeft(label, 0);
                Canvas.SetTop(label, pos - 7);
                canvas.Children.Add(label);
            }
        }
    }

    /// <summary>把原始步长圆整为 1/2/5 × 10ⁿ 的整齐值。</summary>
    private static double NiceStep(double raw)
    {
        if (raw <= 0 || double.IsInfinity(raw) || double.IsNaN(raw))
            return 1;
        double mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double norm = raw / mag;
        double nice = norm <= 1 ? 1 : norm <= 2 ? 2 : norm <= 5 ? 5 : 10;
        return nice * mag;
    }

    /// <summary>
    /// 在地形图上叠加网格线（单位米）。网格叠加层位于视口层（屏幕坐标），线宽恒定 1px，不受缩放影响；
    /// 步长与标尺共用同一算法和目标间距（约 60px 一条），网格线始终与标尺刻度严格对齐。
    /// </summary>
    private void RedrawGrid()
    {
        GridCanvas.Children.Clear();
        if (TerrainImage.Source is null || _bitmapWidth <= 0 || _bitmapHeight <= 0
            || _terrainWidth <= 0 || _terrainHeight <= 0 || _zoom <= 0)
            return;

        // 屏幕像素密度 = 缩放倍数 × 位图像素/米；与标尺共用 60px 目标间距
        double pxPerMeterX = _zoom * (double)_bitmapWidth / _terrainWidth;
        double pxPerMeterY = _zoom * (double)_bitmapHeight / _terrainHeight;
        double stepX = NiceStep(60 / pxPerMeterX);
        double stepY = NiceStep(60 / pxPerMeterY);
        if (stepX <= 0 || stepY <= 0)
            return;

        double imgW = _bitmapWidth * _zoom;
        double imgH = _bitmapHeight * _zoom;
        var lineBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));

        for (double meter = 0; meter <= _terrainWidth; meter += stepX)
        {
            double x = meter * pxPerMeterX + _translateX;
            GridCanvas.Children.Add(new Line
            {
                X1 = x, X2 = x,
                Y1 = _translateY, Y2 = _translateY + imgH,
                Stroke = lineBrush,
                StrokeThickness = 1,
            });
        }

        for (double meter = 0; meter <= _terrainHeight; meter += stepY)
        {
            double y = meter * pxPerMeterY + _translateY;
            GridCanvas.Children.Add(new Line
            {
                X1 = _translateX, X2 = _translateX + imgW,
                Y1 = y, Y2 = y,
                Stroke = lineBrush,
                StrokeThickness = 1,
            });
        }
    }

    /// <summary>网格开关开启时重绘网格（缩放、平移、视图重置等场景统一入口）。</summary>
    private void RefreshGrid()
    {
        if (GridToggleButton.IsChecked == true)
            RedrawGrid();
    }

    private void BaseElevationInput_TextChanged(object sender, TextChangedEventArgs e)
    {

    }

    private static float SampleBilinear(float[,] source, float sx, float sy)
    {
        int x0 = (int)sx;
        int y0 = (int)sy;
        int x1 = Math.Min(x0 + 1, source.GetLength(1) - 1);
        int y1 = Math.Min(y0 + 1, source.GetLength(0) - 1);
        float fx = sx - x0;
        float fy = sy - y0;

        float h00 = source[y0, x0];
        float h10 = source[y0, x1];
        float h01 = source[y1, x0];
        float h11 = source[y1, x1];

        return h00 * (1 - fx) * (1 - fy)
             + h10 * fx * (1 - fy)
             + h01 * (1 - fx) * fy
             + h11 * fx * fy;
    }

    private static (byte R, byte G, byte B) HeightColor(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        for (int i = 0; i < ColorStops.Length - 1; i++)
        {
            var a = ColorStops[i];
            var b = ColorStops[i + 1];
            if (t <= b.Pos)
            {
                float k = (b.Pos - a.Pos) <= 0 ? 0 : (t - a.Pos) / (b.Pos - a.Pos);
                return (
                    (byte)Math.Round(a.R + (b.R - a.R) * k),
                    (byte)Math.Round(a.G + (b.G - a.G) * k),
                    (byte)Math.Round(a.B + (b.B - a.B) * k));
            }
        }
        return (ColorStops[^1].R, ColorStops[^1].G, ColorStops[^1].B);
    }
}
