# SubtitleEditor

Windows 桌面字幕编辑器，用 C# WinForms 编写，单文件源码、无需安装任何运行时依赖（.NET Framework 4.x 自带即可运行）。

当前版本：**v1.3.7**（标题栏与"关于"对话框中显示）

## 双编辑区（下方两套）

- 窗口下半部分提供**两套完整的编辑面板**，分别对应上半部分的左栏 / 右栏字幕
- 每套面板包含：开始 / 结束时间框、时长显示、字幕内容多行文本框、特效预览黑色面板
- 点击哪一侧的列表，哪一侧的编辑面板即激活（选中行高亮同步）；左右两栏可**各自独立编辑**
- 保存（Ctrl+S）、另存、格式转换、放弃修改、删除 / 插入 / 拆分 / 合并 / 排序 / 重叠检查 / 时间平移等操作均作用于**当前激活的一侧**
- 右栏不再只是只读对照：打开对比字幕后同样可以修改并单独保存

## 字幕对比（双栏）

- 工具栏【打开对比】或菜单 **文件 → 打开对比字幕...**（`Ctrl+Shift+O`）打开第二个字幕
- **拖拽分栏**：把字幕文件拖到左栏即打开为主字幕（替换左侧），拖到右栏即在右侧打开为对比字幕，拖拽时目标栏会高亮提示
- 窗口上半部分**左右分栏**显示两个字幕，各自独立上下滚动，中间分隔条可拖动调整宽度
- 两栏顶部各有**同样式的标题条**，显示各自的文件名和条数（主 / 对比）
- 在任一栏选中一行，另一栏自动定位到**开始时间最接近**的行，方便逐条对照
- 右栏标题显示对比文件名与条数；【关闭对比】恢复单栏
- 左右两栏都可编辑（下半部分各有一套编辑面板），点击哪栏即编辑哪栏

## 格式转换（转存）

- 菜单 **文件 → 格式转换并另存为...**：一键转存为 SRT / ASS(SSA) / WebVTT
- 普通 **另存为**（Ctrl+Shift+S）改扩展名同样可以转格式
- 转换时自动处理：ASS `\N` 换行 ↔ 普通换行、时间轴格式、编码（统一输出 UTF-8 BOM）、ASS 样式头自动补全

## 绿色便携版

- 单个 exe 即为完整程序，**免安装、不写注册表、不写用户目录**
- 窗口位置、分栏大小、平移量、上次打开目录等设置保存在 **exe 同目录**的 `subtitleeditor.ini`，删除该文件即恢复默认
- 可放 U 盘、网盘或任意文件夹直接运行（需 Windows 自带 .NET Framework 4.x，Win10/11 均内置）
- 每次发布自动生成便携压缩包：`dist\SubtitleEditor-vX.Y.Z-portable.zip`

## 发布新版本

```powershell
.\release.ps1 -Version 1.0.1   # 指定版本号
.\release.ps1                   # 不带参数则自动递增修订号（1.0.0 -> 1.0.1）
```

脚本会依次：更新源码中的 `Version` 常量 → 重新编译 exe → `git commit` + 打 tag → 推送到 GitHub。编译失败会自动回滚版本号。

## 支持的格式

| 格式 | 打开 | 保存 | 说明 |
|------|------|------|------|
| SRT | ✅ | ✅ | 标准 SubRip 字幕 |
| ASS / SSA | ✅ | ✅ | 保留原始 Script Info、Styles、Effect 等全部字段 |
| WebVTT | ✅ | ✅ | 兼容 `WEBVTT` 头、`NOTE` 块、短时间点（`00:03.000`） |

另存为时可自由转换格式（如 SRT → ASS 自动补默认样式头，ASS → SRT 自动把 `\N` 转换为换行）。

## 功能

- 列表 + 详情面板编辑：开始/结束时间、多行字幕文本，修改即时生效
- 插入、**删除（支持 Ctrl/Shift 多选，一次删除全部选中项）**、**光标处拆分**、与下一条合并
- 按开始时间排序、时间重叠检查
- 时间平移：与删除一致——选中哪行平移哪行，多选则平移全部选中行；未选中任何行时整体平移全部字幕（平移量可调，单位毫秒）
- 编码自动识别：UTF-8（含/不含 BOM）、UTF-16、GBK，**保存时保持原编码**
- **拖拽打开**：从资源管理器把字幕文件直接拖进窗口即可打开（SRT/ASS/SSA/VTT）
- **特效预览**：下方"字幕内容"右侧黑色面板实时渲染选中字幕的 ASS/SSA 特效（`\blur` 光晕、`\an` 位置、`\c` 颜色、粗体/斜体/下划线/删除线、字号、字体等），像播放器一样所见即所得
- 快捷键：`Ctrl+S` 保存、`Ctrl+O` 打开、`Ctrl+Shift+O` 打开对比、`Ctrl+Enter` 插入、`Del` 删除

## 使用

直接运行 `SubtitleEditor.exe`，或：

```
SubtitleEditor.exe 字幕文件.srt
```

## 从源码编译

```powershell
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /target:winexe /out:SubtitleEditor.exe SubtitleEditor.cs /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll
```

## 测试

```powershell
SubtitleEditor.exe /test samples\sample.srt   # 解析结果写入 sample.srt.test.txt
```

`samples\` 目录附有 SRT（UTF-8 BOM / GBK）、ASS（含特效标签）、VTT 测试样例。