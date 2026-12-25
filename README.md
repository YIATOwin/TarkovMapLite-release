# TarkovMapLite

给《逃离塔科夫》新手用的 Windows 地图工具。跟随日志切换地图，在游戏里截图即可查看位置和朝向。可以查任务、钥匙、物品和撤离点，也可以把手机当作第二屏。

**[下载最新版 TarkovMapLite.exe](../../releases/latest/download/TarkovMapLite.exe)** · [升级说明](docs/software-updates.md) · [截图定位诊断](docs/screenshot-diagnostics.md)

A tiny **native** map companion for *Escape from Tarkov*: follows the game log to
switch maps automatically, draws the zones of your in-progress tasks, lists the
items they need, and shows every extract.

![总览](docs/screenshots/v2-reserve.png)

---

## 中文

### 从哪里开始

- **左侧**选择地图、图层、任务、钥匙、物品和手机同步。再次点击同一入口即可收起。
- **顶部**用 `Ctrl+F` 搜地点、任务名或物品。右侧可以在同一地图的 SVG 和瓦片版本间切换。
- **地图**右侧选楼层，右下角回到玩家位置。可点任务标记打开详情，宽窗口保留任务列表，窄窗口通过返回按钮切换。
- **设置**里可以检查软件更新、诊断定位、刷新数据。点“任务维护”可编辑目标、点位与区域，将独立 JSON 放入 Git 工作目录，并从 Raw 或 Pages 地址读取修订。[手工维护说明](docs/task-authoring.md)

### 手绘标记

点顶部的 **标记**，选择颜色后按住左键画线。右键或中键拖动地图，滚轮缩放。点 **完成** 或按 `Esc` 退出画笔。画笔开启时支持 `Ctrl+Z` 撤销、`Ctrl+Y` 或 `Ctrl+Shift+Z` 重做。垃圾桶只清空当前层，可以撤销。

每张地图独立保存，SVG 与瓦片版本共用标记。当前层正常显示，其他层以 35% 不透明度显示。可在 **图层 → 手绘标记（本图）** 隐藏或恢复标记。笔迹和显示偏好保存在 `%LOCALAPPDATA%\TarkovMapLite\drawings`，撤销历史只保留在本次运行中。

悬浮小地图同步显示笔迹。开启手机服务后，已连接的设备可以共同修改当前地图的标记并共用撤销历史。手机点 **标记** 后单指绘制、双指移动或缩放。

### 破冰船

在地图列表搜索“破冰船”或 `icebreaker`，默认打开医务室。右侧可切换 16 个甲板和舱区。日志确认进入破冰船后，每张新截图都会按高度选择对应图层。手动切层后可继续浏览，直到下一张截图或点击“回到玩家位置”。

直升机撤离点位于直升机坪。查看“和平原子”可定位三个候选点。Boreas 主线需要在任务面板手动开启，默认隐藏。

### 悬浮小地图

在 **设置 → 悬浮小地图** 开启置顶窗口。拖动到合适位置后，勾选“锁定位置并穿透鼠标”即可让鼠标操作下方窗口。主窗口最小化后小地图继续显示。可随时在设置中解锁、重置位置或关闭。

- 可选圆形或矩形。窗口宽度和缩放独立调整，横向范围可选 60 至 600 米。默认圆形、横向 200 米。
- 游戏截图更新后，蓝色箭头在中心显示截图时的位置与朝向，并跟随所在楼层。顶部时间表示最后一张定位截图的时间。浏览主地图不会改变小地图的缩放。没有对局地图时会标明“临时”，请核对地图。
- 默认开启「定位后自动淡化」。开启小地图或收到有效截图时以 100% 不透明度显示，停留 3 秒后淡到 40% 不透明度。连续截图会从最后一次定位重新计时。两档不透明度（5% 至 100%）和停留时间（1 至 60 秒）均可调整，关闭自动淡化后始终完全不透明。
- 自动选择最近的撤离点，可限定 PMC 或 Scav 及通用点，也可以指定目标。新一局自动解除指定。绿色箭头指向范围外的目标，范围内使用撤离图标，靠近时在玩家周围显示绿色弧线。↑ ↓ 提示目标所在楼层高于或低于玩家。
- 距离按水平直线计算。小地图无法判断本局是否开放撤离点，也不计算绕过建筑和障碍的路线。没有撤离点数据的地图仅显示定位。

### 功能

任务面板支持按地区、状态、商人、目标类别、阵营、角色等级、Kappa 和灯塔商人必需性组合筛选。搜索任务名、目标、商人、物品或钥匙，空格分隔的词需要全部匹配。电脑与手机共用筛选结果，默认跟随当前地图；选择跨图任务后，可在详情中点击“前往……”切图。

角色等级仅检查最低等级要求，不表示任务已经解锁。没有日志记录显示“日志未记录”；缺失的元数据保留未知，不能匹配等级、阵营或必需性条件。面板提示缺失元数据的任务数量；搜索词只在本次运行保留，其余筛选条件会保存。

任务坐标缺失时会按任务与目标 ID 合并内置位置快照，旧缓存无需删除即可补全。选中任务可预览其点位，不受“任务区域：仅进行中”的状态过滤限制；取消选中后恢复过滤，原有图层开关与“本图已完成”隐藏仍然有效。坐标覆盖与异常记录说明见 [任务坐标验证](docs/task-locations-verification.md)。

任务描述与所需物品放在任务列表左侧的侧滑详情中，选中展开、取消选中收起，支持关闭按钮和 Esc。多点任务总览保留名称与序号，仅选中后显示当前楼层的关联线；同一目标的候选刷新点单独标注，避免误以为需要逐一前往。

主线任务归为独立“商人”，可按系列浏览子任务。点击“开启主线”或明确选择“主线任务”商人后手动开启，再选择需要的系列；橙红色点位与商人任务区域区分。主线每次启动默认关闭，不从游戏日志读取或自动更新进度。无可靠坐标的子任务保留完整说明；缺少底图的地点显示“底图未收录”。

显示偏好会自动保存在 `%LOCALAPPDATA%\TarkovMapLite\settings.json`：包括图层与子分类、任务筛选、撤离点，以及上次查看的地图版本和楼层。关闭后再次打开会恢复这些选择；玩家位置仍以当前对局的新截图为准。任务目标说明支持鼠标悬停后直接用滚轮滚动。

| 功能 | 说明 |
| --- | --- |
| 自动切图 | 读 `Logs\*.log` 里的 `scene preset path`，进图自动切到对应地图（含 Streets、Interchange、Reserve 等触发名不同步的图） |
| 任务区域 | 按任务进度着色：进行中蓝、已完成绿、失败红、日志未记录灰；区域的“仅进行中”开关在图层菜单，与列表筛选独立 |
| 楼层 | 每层一张位图，切换楼层时压暗地面再叠当前层；任务点位带上下箭头提示 |
| 楼层提示 | 右侧高亮当前楼层，左下角显示坐标轴与缩放倍数 |
| 单选任务 | 选中任务后地图只显示它的区域；**再点一次取消**，恢复显示全部 |
| 任务地区 | 根据任务及目标的地图限制筛选；没有地图限制的归为任意地区，资料缺失的单列地区未知 |
| 所需物品 | 列出任务需要的物品/钥匙，**点一下复制**名字，直接去跳蚤市场搜；悬停有高亮反馈 |
| 候选刷新点 | 选中任务后，地图上用琥珀色点标出该物品在本图的可能生成位置 |
| 撤离点 / 转移点 | 开关一键显示，绿色方块=撤离点、紫色菱形=转移点，名字走中文翻译表 |
| 玩家位置 | 读截图文件名里的坐标与朝向，在地图上画一个带方向的箭头；换图后旧位置自动隐藏 |
| **玩家楼层** | 截图文件名里还有高度：楼层按钮旁标青点，玩家不在当前层时标记半透明，状态栏写「（2 层）」 |
| **手机端** | 点击左侧「手机」显示局域网二维码，手机浏览器扫一下当第二屏；电脑算投影、手机只画，位置永远一致 |
| **门锁 / 闸点** | 237 个需要钥匙的门 + 39 个闸；门悬停显示钥匙名、点一下复制，闸标出它开哪个撤离点 |
| **散落物资分类** | 钥匙 / 药品 / 食物 / 海报 / 收纳 / 杂物 / 文件，按类上色、单独开关 |
| **本图已完成** | 在任务详情中标记：跨图任务在别的图做完后，这张图上不再显示 |
| 离线可用 | 首次运行内置了一份任务/物品/地图数据快照；联网时自动更新，右下角常显数据来源 |

![任务列表与标签](docs/screenshots/v2-tasks.png)

### 下载与使用

1. 到 [Releases](../../releases) 下载 `TarkovMapLite.exe`（单文件，约 132 MiB，自带运行时）
2. 双击运行，不需要安装，不需要 .NET
3. 工具会自动找日志目录：`<游戏安装目录>\Logs`、`%LOCALAPPDATA%\Battlestate Games\...\Logs` 都会尝试
4. 截图目录默认 `<文档>\Escape From Tarkov\Screenshots`，可用环境变量 `TARKOVMAPLITE_SHOTS` 覆盖

**截图定位**会在 PNG 写入后约 180 毫秒触发检测，每 3 秒再补扫一次。左下角显示监听状态和补扫倒计时，点击可查看[定位诊断](docs/screenshot-diagnostics.md)。显示“临时投影”时，日志还未确认地图，请核对当前地图。

**操作**：滚轮缩放、拖动平移、`R` 复位、`+/-` 缩放、点任务看详情、点物品名复制。

### 软件更新

**0.4.12 至 0.4.15** 可以直接升级到 2.0。旧版底部打开“软件更新”，点击“检查更新” → “下载更新” → “重启并更新”。新版入口移到 **设置 → 软件更新**。启动约 4 秒后后台检查正式版，只提示有新版本。下载和重启需要手动确认。可跳过本次更新或关闭启动检查。

更新连接可选择系统代理、直接连接或自定义 HTTP／HTTPS 代理，仅影响软件更新。检查或下载失败时可打开官方发布页面手动下载。0.4.12 之前的版本请关闭程序，手动替换原 EXE。

新版会验证文件大小、SHA-256、产品与版本，替换前保留旧程序；新版无法完成启动确认时尝试恢复并启动旧版。更新不会修改设置、手动标记或游戏文件。自动替换需要程序所在目录可写；备份保存在原 exe 旁。实现与验证见 [软件更新说明](docs/software-updates.md)。

### 数据来源与联网

- 任务/物品/商场：`https://json.tarkov.dev`（tarkov.dev 的公开接口，含中文翻译）
- 缓存写在 `%LOCALAPPDATA%\TarkovMapLite\data-v8.json`，超过 24 小时才刷新
- 断网也能用：exe 里打包了一份数据快照（`Assets/data-seed.json`）
- 右下角会显示 `在线 · 12:03` / `缓存 · 11-07 11:47` / `内置数据 · 11-07` / `无数据`

### 从源码构建

桌面端使用 Avalonia UI、Skia 和 .NET 10。请在 Windows x64 上安装 .NET 10 SDK。

```powershell
dotnet publish -c Release -r win-x64 --self-contained true
```

产物是 `bin\Release\net10.0-windows\win-x64\publish\TarkovMapLite.exe`，单文件、约 132 MiB。

### 开发文档

| 文件 | 内容 |
| --- | --- |
| **[docs/CODE-MAP.md](docs/CODE-MAP.md)** | **先看这个**：调用关系、四条数据链、改一件事要动哪几处、出问题查哪里、11 条历史坑 |
| [docs/DATA-RULES.md](docs/DATA-RULES.md) | tarkov.dev 接口字段与本地数据格式 |
| [docs/UI-RULES.md](docs/UI-RULES.md) | 桌面交互约定与旧版回归记录 |
| [docs/MAP-FLOORS.md](docs/MAP-FLOORS.md) | 楼层来源、跨版本素材补齐、菜单更新与自动检查 |

桌面端回归测试用 `dotnet run --project tests/DesktopChecks -c Release -- --all`。旧 WinForms 代码移到 `tests/LegacyUI`，仅供 `tests/FloorRegression` 做对照测试。

> 手机端在 `v0.3.0` 起提供：`LocalServer.cs` / `MobileState.cs` / `Assets/mobile/`。

### 重新生成地图

地图 PNG 是预渲染的（不用在程序里解析 SVG）。想改分辨率或换 SVG：

```powershell
powershell -File tools\rasterize-maps.ps1              # 默认长边 4000 px
powershell -File tools\rasterize-maps.ps1 -MaxEdge 6000
```

脚本依赖本机的 Edge/Chrome 以 headless 模式渲染，输出到 `Assets/maps/`。
**脚本必须保持纯 ASCII**：Windows PowerShell 5.1 会把无 BOM 的 UTF-8 当 ANSI 读，中文注释会连带把后面的语句搞坏。

### 已知限制

- 部分楼层根据高度和建筑范围推算，缺失坐标或高度时可能无法准确落层。[楼层数据规则](docs/MAP-FLOORS.md)
- 只支持 Windows。
- PVE 与 PVP 的进度各自独立，程序按 `Logs` 里最近一次进图判断，不区分模式。

### 免责声明

只读日志文件与截图文件名，不注入进程、不读写游戏内存、不模拟输入。
与 Battlestate Games 无任何关联，使用风险自负。素材与数据来源见 [NOTICE](NOTICE)。

---

## English

A standalone Windows x64 map companion built with Avalonia and Skia. One executable with a bundled .NET runtime.

**What it does**

- Watches the game log and switches to the map you're actually loading into
- Draws the zones of your in-progress tasks, colour-coded by task state
- Per-floor bitmaps with the ground dimmed underneath; markers carry up/down
  arrows when a task is on another floor
- Click a task to show only its zones (click again to clear)
- Task regions come from task/objective map restrictions; missing coordinates do not imply an unrestricted region. Unknown metadata remains unknown.
- Required items click-to-copy (handy for flea market search), with candidate
  loot spawn points drawn on the map
- Extract / transit overlay with Chinese names
- Player position and heading recovered from screenshot file names

**Download**: grab `TarkovMapLite.exe` from [Releases](../../releases) and run it.
Nothing to install; .NET is bundled.

**Build**: `dotnet publish -c Release -r win-x64 --self-contained true` (.NET 10 SDK).

**Hacking on it**: read [docs/CODE-MAP.md](docs/CODE-MAP.md) first — call graph, the four
data pipelines, "change A also touch B" table, and a troubleshooting table. The desktop client lives in `Desktop/`.

**Data**: task/item/map data comes from `json.tarkov.dev` and is cached for 24 h; a
snapshot is embedded so the tool works offline on first run.

**Licence**: MIT for the code, see [LICENSE](LICENSE); bundled artwork and game data
are third-party, see [NOTICE](NOTICE). Not affiliated with Battlestate Games.
