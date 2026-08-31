# Ter2Generator
---
地形随机生成与查看工具

## 简介
---

**Ter2Generator** 是一款使用 C# 开发的随机生成地形项目，并配备了 WPF 窗体用于显示地形热力图与统计信息。

适用于 **游戏开发** 场景

使用自定义的`.ter2`文件格式存储地形数据，支持在 Windows 10/11 x64 平台上运行。

## 系统要求
- 操作系统：Windows 10/11（x64）
- 处理器：x64 架构（不支持 ARM64 / x86）
- 运行时依赖：
    - **.NET 10.0 Desktop Runtime**（[下载地址](https://dotnet.microsoft.com/zh-cn/download/dotnet/thank-you/runtime-desktop-10.0.11-windows-x64-installer)）
    - **Microsoft Visual C++ Redistributable (x64)**（[下载地址](https://aka.ms/vc14/vc_redist.x64.exe)）

## 如何使用
---
先安装 **.NET 10.0 Desktop Runtime** 与 **Microsoft Visual C++ Redistributable (x64)**
下载Release版后，双击 Viewer.exe 即可打开GUI界面使用

```plaintext
Ter2Generator/
├── ProcedularWorlds.dll        海拔数据随机生成库（原生）
├── Ter2Generator.dll           地形文件处理库
├── Viewer.dll
├── Viewer.deps.json            依赖清单
├── Viewer.runtimeconfig.json   配置文件
└── Viewer.exe                  WPF 窗体入口
```

## 在其他项目中调用 Ter2Generator.dll
---

`Ter2Generator.dll` 是纯 .NET 类库（无 NuGet 依赖），使用时依赖`ProcedularWorlds.dll`，可在其他 .NET 项目中直接引用来生成地形、读写 ter2 文件。

**使用前提**
- 目标框架：.NET 10 及以上（库编译目标为 `net10.0`）；
- 平台：x64
- 运行时：原生库 `ProcedularWorlds.dll` 必须与`Ter2Generator.dll`在同一目录。

**生成地形**

```csharp
using Ter2Generator;

var data = TerrainGenerator.Generate(
    width: 256, length: 256, baseElevation: 10f,
    seed: 1u, elevationRange: 10f, mapZoom: 2f);

Console.WriteLine($"{data.Width}x{data.Length}，海拔 {data.MinElevation:F2}~{data.MaxElevation:F2} m，平均坡度 {data.AverageSlopeDegrees:F2}°");
```

`TerrainGenerator.Generate(width, length, baseElevation, seed, elevationRange, mapZoom, progress)`：

| 参数 | 默认 | 说明 |
| --- | --- | --- |
| width / length | — | 宽（列）/ 长（行），每格代表现实 1m × 1m |
| baseElevation | — | 基准海拔（米），平原围绕其上下起伏 |
| seed | 0 | 随机种子，同种子可复现 |
| elevationRange | 10 | 起伏幅度（米） |
| mapZoom | 2 | 频率系数（0.1~10） |
| progress | null | 可选进度回调（0~100） |

**访问海拔矩阵与统计**

```csharp
float[,] heights = data.Elevations;   // [y, x] 行主序，单位米
float h = data.Elevations[100, 100];  // 指定格点海拔
float avg = data.AverageElevation;    // 平均海拔

// 也可以对任意矩阵单独算统计（一次顺序扫描）
TerrainStats stats = TerrainStats.Compute(heights, data.Width, data.Length, data.CellSize);
```

**保存 / 打开 ter2 文件**

```csharp
Ter2Serializer.Save(data, "terrain.ter2");

var loaded = Ter2Serializer.Load("terrain.ter2");

// 打开前先读头部（魔数/版本/宽长校验），用于预判是否显示进度条
(int width, int length) = Ter2Serializer.PeekDimensions("terrain.ter2");
```

大文件（宽和长都不小于 1000 时）传入进度回调：

```csharp
var progress = new Progress<int>(p => Console.WriteLine($"进度 {p}%"));
var big = TerrainGenerator.Generate(4096, 4096, 0f, seed: 2u, progress: progress);
var loadedBig = Ter2Serializer.Load("big.ter2", progress);
```

**异常与注意事项**

- 文件损坏、校验和不匹配、版本不是 1.0：抛 `InvalidDataException`；
- 参数不合法：抛 `ArgumentOutOfRangeException` / `ArgumentException`；
- 打开文件会校验 FNV-1a 64 整文件校验和，任一字节被篡改都会被拒绝；
- 类库同时内置了 ProceduralWorlds 的 C# 包装类（`that` 命名空间），如需直接操作原生接口也可以使用。

## ter2 文件格式（v1.0）

```plaintext
┌──────────────────────────────┐
│ 固定 128 字节文件头            │  魔数 "ter2"、版本 1.0、宽/长、
│                              │  基准海拔、网格尺寸、各信息节长度、校验和
├──────────────────────────────┤
│ 海拔信息矩阵                  │  width × length 个 float32（小端），行主序 [y,x]
├──────────────────────────────┤
│ 地表信息                      │  当前为空节（长度 0），为后续扩展保留
├──────────────────────────────┤
│ 水信息                        │  当前为空节（长度 0），为后续扩展保留
├──────────────────────────────┤
│ 元数据                        │  UTF-8 文本，含地形生成参数
└──────────────────────────────┘
```

**文件头 128 字节的详细字段：**

| 偏移 | 长度 | 内容 |
| --- | --- | --- |
| 0 | 4 | 魔数 `ter2`（ASCII） |
| 4 | 1 | 主版本号（1） |
| 5 | 1 | 次版本号（0） |
| 6 | 2 | 保留 |
| 8 | 4 | 宽度（列数，uint32） |
| 12 | 4 | 长度（行数，uint32） |
| 16 | 4 | 基准海拔（float32） |
| 20 | 4 | 网格尺寸 米/格（float32） |
| 24 | 4 | 海拔矩阵字节数（uint32） |
| 28 | 4 | 地表信息节长度（uint32，当前 0） |
| 32 | 4 | 水信息节长度（uint32，当前 0） |
| 36 | 4 | 元数据节长度（uint32） |
| 40 | 8 | 校验和（FNV-1a 64，覆盖除校验和字段外的整个文件内容） |
| 48 | 80 | 保留，全 0 |

(当前版本只生成/读取海拔信息，其余节保留为后续扩展。)

打开 ter2 文件时会做完整性检查：
- 魔数/版本号、尺寸与文件长度一致性、网格尺寸与基准海拔数值有效性；
- 海拔矩阵逐值检查（拒绝 NaN/无穷）；
- 校验和验证：FNV-1a 64 覆盖整个文件（含头部全部字段、元数据），任一字节被篡改都会被拒绝；

保存与读取均采用流式（按行写入/填充并同步累计校验和），额外峰值内存约一行缓冲
（加载约 4 字节/格，不再整块读入）；海拔与坡度统计在一次顺序扫描中完成。

## 贡献与反馈
- 欢迎提交 Issue 报告 Bug 或功能请求：[GitHub Issues 链接](https://github.com/302Leaves/Ter2Generator/issues)
- 提交 Pull Request 前请确保代码通过现有测试，并遵循项目编码风格

## 声明与许可
- 本项目采用 [GNU Affero General Public License v3.0](LICENSE) 许可，仅覆盖本仓库中由作者编写的源代码。
- 本工具依赖 [ProceduralWorlds](https://github.com/AtlantiaKing/ProceduralWorlds/) 原生库（`ProcedularWorlds.dll`），遵循 **BSD-3-Clause license** 许可

## 致谢
- 海拔数据随机生成库：[ProceduralWorlds](https://github.com/AtlantiaKing/ProceduralWorlds/)
