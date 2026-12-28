[中文](#简介) | [English](#overview)

## 简介

旧版 Shmups GameBuilder（STGBuilder）项目文件的解包与还原工具，用于从 `.gamedat` 归档中提取资源并恢复工程结构。

## 功能

- 选择并解包 `.gamedat` 资源包，输出到同级目录的 `UnpackData` 文件夹
- 读取打包索引与随包的 `.sbd` 字符串表，恢复原始文件名与路径（Shift_JIS/CP932 编码）
- 显示进度条与状态提示，界面保持响应

## 环境要求

- Windows 10/11
- .NET Framework 4.8（目标框架）
- Visual Studio 2019+（如需重新编译）

## 快速开始

1. 编译或直接运行 `STGBUNPACK_SHARP.exe`。
2. 点击“选择.gamedat文件”，指向需要解包的归档。
3. 点击“解包”，等待进度完成。资源将写入源文件同目录下的 `UnpackData\`。

> 文件名解析依赖 `.sbd` 数据（Shift_JIS/CP932）。若出现乱码，可能是归档缺少对应字符串表。

## 构建指南

1. 使用 Visual Studio 打开 `STGBUNPACK_SHARP.sln`。
2. 确认目标框架为 .NET Framework 4.8，选择 Debug 或 Release 配置。
3. 生成解决方案，可执行文件位于 `bin\Debug\` 或 `bin\Release\`。

## 工作原理

- 校验 `MLOV` 文件头并读取完整索引表（路径逆序 CRC32 哈希、长度、偏移、16 字节短名）
- 优先解析第 0 项 `.sbd` 的递归块结构提取全部 CP932 路径候选，按 SB 原生逆序 CRC32（多项式 `0xEDB88320`，初值 `0`）精确还原 100% 原始相对路径
- 若遇到旧版/异常 `.sbd` 或哈希未命中条目，自动回退至原始字符串扫描与正则匹配，并保护重复路径（追加 `__dupN`）避免静默覆盖
- 清理向上越界路径段（`..`），并将写入失败数据隔离至 `_ErrorData\`，完成后在界面显示精确命中/回退/重复统计

## 目录结构

- `Form1.cs`：解包流程、UI 事件与回退正则匹配
- `SbArchiveResolver.cs`：SB 逆序 CRC32 哈希、递归 `.sbd` 字符串提取、精确路径还原与安全去重
- `Form1.Designer.cs` / `Form1.resx`：窗体布局与资源
- `Program.cs`：程序入口
- `STGBUNPACK_SHARP.csproj`：项目配置（.NET Framework 4.8）

## 已知限制

- 仅验证旧版 Shmups GameBuilder 打包格式，其他变体或自定义包不保证兼容。
- 文件名依赖 `.sbd` 字符串表，缺失时会回退为占位名。

## 许可协议

本项目采用 MIT License，详见 `LICENSE`。

---

## Overview

This Windows Forms utility extracts and reconstructs legacy Shmups GameBuilder project assets from `.gamedat` archives.

## Features

- Unpack `.gamedat` archives into an `UnpackData` folder next to the source file
- Reads the embedded index plus companion `.sbd` string table to restore original file names and paths (Shift_JIS/CP932)
- Progress bar and status label keep the UI responsive during extraction

## Requirements

- Windows 10/11
- .NET Framework 4.8 (target framework)
- Visual Studio 2019+ (if rebuilding)

## Quick Start

1. Build or run `STGBUNPACK_SHARP.exe`.
2. Click “选择.gamedat文件” to select the target `.gamedat` archive.
3. Click “解包” and wait for completion. Files appear under `UnpackData\` beside the archive.

> File name recovery relies on the `.sbd` table (Shift_JIS/CP932). Garbled names likely mean the archive lacks proper string data.

## Build From Source

1. Open `STGBUNPACK_SHARP.sln` in Visual Studio.
2. Keep the target framework at .NET Framework 4.8 and pick Debug or Release.
3. Build the solution; executables land in `bin\Debug\` or `bin\Release\`.

## How It Works

- Validates the `MLOV` header and reads the full index table (reverse-CRC32 path hash, length, offset, and 16-byte truncated short name)
- Parses entry 0's recursive `.sbd` tree to collect CP932 path candidates and resolves exact relative paths using SB's native reverse-CRC32 (`0xEDB88320`, init `0`, no final XOR)
- Falls back gracefully to raw string scanning and legacy regex matching when an archive lacks an exact hash match, and preserves duplicate archive entries with `__dupN` suffixes instead of overwriting
- Neutralizes `..` path traversal segments, isolates failed writes under `_ErrorData\`, and reports exact/fallback/duplicate counts on completion

## Project Layout

- `Form1.cs`: unpack workflow, UI events, and legacy regex fallback
- `SbArchiveResolver.cs`: SB reverse-CRC32 hashing, recursive `.sbd` string extraction, exact path resolution, and safe duplicate handling
- `Form1.Designer.cs` / `Form1.resx`: form layout and resources
- `Program.cs`: application entry point
- `STGBUNPACK_SHARP.csproj`: project configuration (.NET Framework 4.8)

## Known Limitations

- Validated only against legacy Shmups GameBuilder archives; other variants may not work.
- File names fall back to placeholders if the `.sbd` table is missing.

## License

MIT License; see `LICENSE`.

