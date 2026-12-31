# PUBG Range HUD

一款轻量、零干扰的 **Windows 原生置顶透明测距悬浮窗（.NET 8 WPF）**，专为 PUBG（绝地求生）迫击炮手、指挥位与主播打造。纯本地图像识别，不读取游戏内存、不注入进程，待机 CPU 占用接近 `0%`。

## 直接下载（推荐，解压即用）

前往 [**Releases 页面**](https://github.com/notomatoes/pubg-range-hud/releases/latest) 下载最新的 **`PUBGRangeHUD-*-win-x64-portable.zip`**，完整解压后直接双击 `PUBGRangeHUD.exe` 即可运行（已内置 .NET 8 运行库与全部 10 张 4K 预烘焙底图，无需安装任何环境）。

> 提示：PUBG 游戏画面模式请选择 **「无边框窗口」**（Borderless），双击或右键桌面右下角准星托盘图标即可打开配置页面。

---

## 核心特性

### 1. 极简直播弹幕式置顶悬浮窗
- **始终置顶 + 鼠标穿透锁定**：解锁时通过极简纯图标把手拖动定位，锁定（`Ctrl+Shift+L`）后完全鼠标穿透，零文字干扰。
- **防自截屏回环**：原生调用 `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)`，悬浮窗自身不会被截屏重复识别，彻底避免误报和刷屏。
- **严格 `1 → 2 → 3 → 4` 固定排序**：按队伍编号每人横向占一行，依次展示到地图各标点的距离；配置页顶部支持**单独勾选每位队员（1/2/3/4 号位）是否显示**。

```text
[●1] | [📍1] 185m   [📍2] 361m (原359m)   [⟋1] 216m
[●2] | [📍1] 240m   [📍2] 310m
[●3] | [📍1] 195m   [📍2] 280m
[●4] | [📍1] 300m   [📍2] 150m
```

### 2. 迫击炮地形高差自动修正
- 内置 **艾伦格（Erangel）、米拉玛（Miramar）、泰戈（Taego）、荣都（Rondo）** 官方高精度地形高程表（`assets/topo/*.elev.gz`）。
- 存在明显高低差且在迫击炮射程内时，**主数值直接显示高差修正后的密位距离**，括号注明原平面距离（如 **`361m (原359m)`**），可选附加高差数值（`+8m` / `-5m`）和方位角（`037°`）。

### 3. 4096×4096 离线预烘焙 + 严格单图按需加载
- 由官方最高清底图（`6144×6144` / `3072×3072`）离线预烘焙为 `4096×4096` 灰度+Sobel 边缘特征层（`2.0 m/px`）和 `2048×2048` RGB565 背景参考层。
- **运行时严格单图按需加载**：内存任何时刻最多仅常驻当前 1 张地图（约 `155~175 MB`），自动切图时先释放旧图再加载新图。
- **2D FFT 粗定位 + 4K 亚像素精修**：支持 **1× 全图至 28× 满缩放**，缩放 4 倍实测误差仅 `1m`，单次识别耗时约 `110~180ms`（追踪态约 `50ms`）。

### 4. 双地图模式 + 游戏内画线测距
- **大地图（`M`） & N 键放大局域小地图（`N`）**：默认仅 `M` 键大地图模式，可在配置或托盘切换。
- **游戏内 `Alt + 右键` 路线画线识别**：一键开关，直接识别 PUBG 自带的路线标记线段（含被红白航线交叉穿过的情况），长度与标点并排显示。
- **队友 vs 标点 4 重形态隔离**：结合玩家专属**白色朝向箭头**、实心纯色内芯+白色数字、标点**固定竖直朝下空心水滴**与亮屋顶/毒圈防护，四排贴脸重叠也不会误判。
- **双独立触发开关**：
  - `开图自动识别`：按 `M`/`N` 及大地图内右键打标、`Alt+右键` 画线时自动刷新（关图后右键开镜零触发）。
  - `手动刷新热键`：默认 `F8`（可自定义/关闭），关闭「开图自动识别」后仅按热键刷新一次。

### 5. 深色独立配置页 + 右下角系统托盘
- 双击桌面右下角准星托盘图标打开深色卡片式配置页，关闭配置页后静默后台运行；右键托盘可一键锁定、勾选 1~4 号位、切换触发模式、载入 4 排演示数据。

---

## 快捷键一览

| 快捷键 | 功能 | 说明 |
| :--- | :--- | :--- |
| `Ctrl + Shift + L` | 锁定 / 解锁悬浮窗 | 锁定后鼠标穿透，解锁后拖动位置 |
| `M` / `N` | 开图自动识别 | 仅在 PUBG (`TslGame`) 为前台且开启「开图自动识别」时触发 |
| 地图内 `右键` / `Alt+右键` | 打标 / 画线自动更新 | 仅在大地图打开状态生效，不影响正常开镜 |
| `F8`（可配置） | 手动刷新一次 | 可在配置页修改热键或关闭开关 |

---

## 目录结构

```text
pubg-range-hud/
├── PUBGRangeHUD.sln
├── package.json                 # 离线烘焙脚本依赖 (sharp)
├── scripts/
│   └── bake-maps.mjs            # 从官方高清底图预烘焙 4096px 特征包 (.mbk.gz + thumbs.bin)
├── assets/
│   ├── source/detail/*.webp     # 10 张官方高清底图源素材
│   └── topo/*.elev.gz           # 艾伦格 / 米拉玛 / 泰戈 / 荣都高精度高程表
├── src/
│   ├── PUBGRangeHUD.Core/       # 图像配准 (2D FFT + 4K精修)、形态识别、弹道高差、追踪与排版核心
│   └── PUBGRangeHUD.App/        # WPF 置顶透明悬浮窗、深色配置页、系统托盘、区域校准与低级钩子
└── tests/
    └── PUBGRangeHUD.Tests/      # 弹道、大地图、N键小图、画线与固定排序自动化测试
```

---

## 构建与运行

### 环境要求
- Windows 10 / 11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（或 .NET 8 Desktop Runtime 用于直接运行发布包）
- [Node.js 18+](https://nodejs.org/)（仅首次离线烘焙地图特征包时需要）

### 1. 离线烘焙地图特征包（首次构建执行一次）
```powershell
npm install
npm run bake
```
生成 `assets/baked/*.mbk.gz` 与 `assets/baked/thumbs.bin`（已加入 `.gitignore`，不占仓库体积）。

### 2. 运行测试
```powershell
dotnet test PUBGRangeHUD.sln -c Release
```

### 3. 编译发布可执行文件
```powershell
dotnet publish src\PUBGRangeHUD.App\PUBGRangeHUD.App.csproj `
  -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -o dist
```

### 4. 运行与游戏设置
1. 运行 `dist\PUBGRangeHUD.exe`（需要本机安装 .NET 8 Desktop Runtime；如需免运行库便携包，可将 `--self-contained false` 改为 `true`）。
2. PUBG 游戏画面设置请选择 **「无边框窗口」**（Borderless），以便悬浮窗稳定置顶显示。
3. 右键桌面右下角系统托盘图标可快速调整配置、勾选显示 1~4 号位或锁定悬浮窗。

---

## 支持的 10 张地图

| 地图 | 尺寸 | 地形高程修正 |
| :--- | :--- | :---: |
| 艾伦格 (Erangel) | 8.16 km | ✅ |
| 米拉玛 (Miramar) | 8.16 km | ✅ |
| 泰戈 (Taego) | 8.16 km | ✅ |
| 荣都 (Rondo) | 8.16 km | ✅ |
| 维寒迪 (Vikendi) | 8.16 km | — |
| 帝斯顿 (Deston) | 8.16 km | — |
| 萨诺 (Sanhok) | 4.08 km | — |
| 帕拉莫 (Paramo) | 3.06 km | — |
| 卡拉金 (Karakin) | 2.04 km | — |
| 褐湾 (Haven) | 1.02 km | — |

---

## 声明

本项目仅通过 Windows 标准屏幕截图 API 对用户可见的游戏地图画面进行本地离线几何测距与高差计算，**不读取/修改游戏内存、不拦截游戏网络封包、不包含任何自动瞄准或自动化操作**。
