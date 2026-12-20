# SubtitleEditor

Windows 桌面字幕编辑器，用 C# WinForms 编写，单文件源码、无需安装任何运行时依赖（.NET Framework 4.x 自带即可运行）。

## 支持的格式

| 格式 | 打开 | 保存 | 说明 |
|------|------|------|------|
| SRT | ✅ | ✅ | 标准 SubRip 字幕 |
| ASS / SSA | ✅ | ✅ | 保留原始 Script Info、Styles、Effect 等全部字段 |
| WebVTT | ✅ | ✅ | 兼容 `WEBVTT` 头、`NOTE` 块、短时间点（`00:03.000`） |

另存为时可自由转换格式（如 SRT → ASS 自动补默认样式头，ASS → SRT 自动把 `\N` 转换为换行）。

## 功能

- 列表 + 详情面板编辑：开始/结束时间、多行字幕文本，修改即时生效
- 插入、删除、**光标处拆分**、与下一条合并
- 按开始时间排序、时间重叠检查
- 时间平移：选中行或全部字幕整体前移/后移（平移量可调，单位毫秒）
- 编码自动识别：UTF-8（含/不含 BOM）、UTF-16、GBK，**保存时保持原编码**
- 快捷键：`Ctrl+S` 保存、`Ctrl+O` 打开、`Ctrl+Enter` 插入、`Del` 删除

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