# 升级到 1.1.2

本说明只描述已经实现的升级方式。本轮没有替换正在使用的旧程序，也没有迁移本机正式配置，也没有打开正式自动整理。

## 保留的旧版本

- 1.0.0：`DesktopFileOrganizer\bin\Publish\Release\DesktopFileOrganizer.exe`
- 1.1.0：`DesktopFileOrganizer\bin\Publish\v1.1.0\DesktopFileOrganizer.exe`
- 1.1.1：`DesktopFileOrganizer\bin\Publish\v1.1.1\DesktopFileOrganizer.exe`
- 1.1.2：`DesktopFileOrganizer\bin\Publish\v1.1.2\DesktopFileOrganizer.exe`

1.1.0 和 1.1.1 使用互斥名 `Local\DesktopFileOrganizer.SingleInstance.v1`，不能和 1.1.2 同时运行。1.0.0 的程序里没有这个互斥名。如果 1.0.0 还开着，它和 1.1.2 可能同时整理真实桌面。切换前先退出 1.0.0，再退出其他已打开的整理程序。

## 第一次运行 1.1.2

1. 退出旧版本。
2. 运行 1.1.2 程序。正式数据仍在 `%LOCALAPPDATA%\DesktopFileOrganizer\`。
3. 如果那里还没有 `Config\settings.json`，程序会列出可发现的旧配置。列表包含来源、归档路径、自动整理、间隔、最近修改保护和白名单，并显示候选之间的差异。
4. 不会自动选中任何一份，包括发布模板和当前仓库里的 Debug 配置。可以选“暂不迁移”。
5. 选择迁移后先备份，再写入。目标位置已经有配置时拒绝覆盖。自动整理不会因为迁移被打开。
6. 相同内容的历史日志不会重复复制。迁移不移动桌面文件，也不改归档目录里的内容。

## 这版整理方式的变化

快速预览不再因为目录超过 32MB、400 个文件或 6 层就永久不能整理。这种情况显示“需要完整安全扫描”。用户点击“完整扫描”后，程序在后台检查整个目录；通过后可以手动整理。取消扫描不会把目录变成可移动。

跨卷删除源文件前，程序会独占打开源和目标，在这两个句柄上核对身份和全文，再给源打删除标记。文件被改写、目标被替换，或句柄无法取得时，源文件留下，状态为部分完成。

## 不要做的事

- 不要用 1.1.2 覆盖 `bin\Publish\Release`、`v1.1.0` 或 `v1.1.1`。
- 不要在确认之前修改正式用户目录或打开正式自动整理。
- 不要把测试参数、崩溃阶段或故障注入用于正式目录。发布程序遇到 `--crash-stage` 会直接退出。无效或重叠的测试目录也会直接退出。
