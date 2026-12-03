# DesktopPaper · 壁纸轮播

给 Wallpaper Engine 加一层「轮播」：把创意工坊里已经下好的壁纸排进一张时间表，轮着上桌，让它们在库里吃灰的日子结束。

![界面](docs/screenshot.png)

---

## 它做什么

| 功能 | 说明 |
| --- | --- |
| 自动盘点 | 扫创意工坊目录（`431960`）和本地项目目录，读每个壁纸的 `project.json` |
| 勾选参与 | 图库里勾选哪几张参与轮换，其余保持不动 |
| 按间隔轮换 | 每隔 N 分钟/小时换下一张 |
| 按时刻轮换 | 每天在 08:00、12:30、19:15 这些时间点换（可自定义多个） |
| 上桌顺序 | **随机洗牌**（一轮内每张只出现一次）或 **顺序循环** |
| 优先吃灰 | 勾上后，最久没上过桌的壁纸优先被选中 |
| 多显示器 | 指定换到哪块屏 |
| 托盘常驻 | 关窗口 = 缩到托盘，轮播继续跑；托盘菜单可「立即换一张」「暂停/继续」 |
| 手动换 | 左侧「立即换一张」，或**双击卡片**直接换上 |
| 上桌记录 | 每张卡片显示「从未展示 · 吃灰中」/「3 天前 · 看过 5 次」 |

设计目标很直接：**别让下载过的壁纸在仓库里吃灰**。所以有「未展示优先」和「一轮不重复」这两个约束。

---

## 怎么用

1. 双击 `dist\DesktopPaper.exe`（同目录那 5 个 `.dll` 是 WPF 的原生依赖，**必须和 exe 放在一起**，别单独拷走 exe）。
2. 左侧选轮播方式：`按间隔` 或 `按时刻`，设定间隔/时间点。
3. 右侧勾选要参与轮换的壁纸（默认全选）。
4. 需要的话勾上「开机自动运行」；关窗口就缩到托盘。
5. 想立刻看到效果：点「立即换一张」，或双击任意卡片。

Wallpaper Engine 没在跑时，第一次切换会自动把它拉起来。

---

## 实现原理（怎么和 Wallpaper Engine 打交道）

- **找安装目录**：读注册表 `HKCU\Software\Valve\Steam` 的 `SteamPath`，再解析 `steamapps\libraryfolders.vdf` 拿到所有 Steam 库，逐个找 `steamapps\common\wallpaper_engine`。找不到可以点左侧「手动指定目录」。
- **列壁纸**：`steamapps\workshop\content\431960\<id>\project.json`；本地作品在 `wallpaper_engine\projects\myprojects\<名字>\project.json`。标题、类型、预览图、主题色都从里面读。
- **换壁纸**：调用官方命令行接口
  `wallpaper64.exe -control openWallpaper -file "<...>\project.json" [-monitor N]`
  （`project.json` 对 scene / video / web 三种类型都适用；万一失败会自动退回项目内的媒体文件再试一次）
- **读当前壁纸**：解析 `wallpaper_engine\config.json` 里的
  `general.wallpaperconfig.selectedwallpapers.MonitorN.file`，用它判断"桌上是哪张"、切换是否成功。
- **缩略图**：取 `preview.gif/jpg/png`。GIF 是差量编码（后一帧往往只画了变化的那块，其余像素透明），
  所以按 GIF 规范做逐帧合成（处理帧偏移 / disposal / 透明索引），得到完整画面；
  再在「亮度接近全片中位数」的候选帧里挑拉普拉斯能量最高的一帧，避开淡入淡出和运动模糊的过渡帧。

轮换状态（当前壁纸、下一张、倒计时）由应用自己维护，**不改动** Wallpaper Engine 自带的播放列表。

---

## 数据存放

```
%APPDATA%\DesktopPaper\settings.json   设置 + 每张壁纸的上桌次数/时间
%APPDATA%\DesktopPaper\activity.log    启动、切换、失败的流水（超过 256KB 自动清）
```

---

## 目录结构

```
dist/                     发布产物（自包含 exe + 5 个原生 dll）
docs/screenshot.png       界面截图
src/DesktopPaper/         WPF 工程（.NET 8，零第三方依赖）
  Models/                 WallpaperItem / AppSettings
  Services/               EngineLocator（找目录）LibraryScanner（扫库）
                          EngineController（命令行切换）RotationService（调度）
                          SettingsStore
  Themes/Styles.xaml      深色样式与控件模板
  MainWindow.xaml(.cs)    界面
  app.ico                 图标
tools/make_icon.py        生成 app.ico（纯 Python，无 PIL）
tools/screenshot.py       截图（ctypes + GDI，用于开发时看界面）
```

## 自己重新构建

```powershell
cd src\DesktopPaper
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o ..\..\dist
```

## 已知限制

- 只能换**桌面壁纸**，不会改动 Wallpaper Engine 内部的播放列表/配置档案。
- 预览图是静态的一张（GIF 会合成出完整的一帧），不会动。
- 换壁纸靠命令行调引擎，两次切换之间引擎会淡入淡出，属正常现象。
- `dist` 里 6 个文件是一个整体，移动时请整个文件夹搬。
