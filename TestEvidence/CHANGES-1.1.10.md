# DesktopFileOrganizer 1.1.10 修改清单

本轮保留 1.1.9 的自定义标题栏、圆角窗体和按钮绘制。没有放宽跨卷校验、Zone.Identifier、未完成迁移去重、临时副本保留、历史撤销条件或自动整理含义。

## 空目录残留

- 根因是目录备用数据流查询。普通 NTFS 目录没有命名流时，`NtQueryInformationFile` 返回成功且长度为 0，旧代码按申请的缓冲区长度解析未初始化内存，会把正常目录误判为无法读取备用数据流。子文件已经删掉之后，目录本身因此留下。
- `ReadStreams` 现在只解析 `IoStatusBlock.Information` 给出的长度。长度为 0 表示没有命名流。缓冲区先清零。`STATUS_BUFFER_OVERFLOW`、`STATUS_BUFFER_TOO_SMALL` 和 `STATUS_INFO_LENGTH_MISMATCH` 会扩大缓冲区后重试。
- 删除子项之前先检查源目录和目标目录的身份、路径、重解析点、备用数据流、Zone.Identifier、权限和目录句柄。预检失败时停止，源文件保留。真正删除时重新检查。
- `FileDispositionInfoEx` 和 `FileDispositionInfo` 分别记录返回值和 Win32 错误码。句柄释放后用 `CreateFile` 确认路径不存在，只有“找不到文件”或“找不到路径”才算删除成功。
- 源目录已经为空且只是占用或删除挂起时，后台最多重试 4 次，每次重新核对身份、空目录、目标和元数据。不结束其他程序，不关闭校验。

## 已有残留目录

- 整理历史增加“检查残留目录”。默认不勾选。旧日志没有目录身份或内容校验时不能勾选，也不能自动删除。
- 确认清理使用非递归删除，不重新复制归档，不生成 `_1`、`_2` 副本。
- 成功后追加恢复记录，保留原来的部分完成状态和失败原因，并解除对应的未完成迁移保护。
- 只有重新核对过身份和归档校验的补充清理才允许撤销。证据不足时保持不可撤销。

## 部分完成说明

- 失败原因使用结构化代码，包括 `EmptyDirectoryRemaining`、`SourceDirectoryBusy`、`SourceAccessDenied`、`DestinationMetadataChanged`、`DirectoryStreamUnknown`、`SourceIdentityChanged`、`NewContentDetected`、`DeletePending`、`UnknownCleanupFailure`。
- 内容已经归档且只剩空目录时，界面显示“仅剩空目录，归档内容已校验”。诊断包含阶段、源或目标、相对路径和原生错误码。

## 界面

- 主表只保留浅色水平分隔线。
- 存在可执行的已选项目时，开始整理按钮使用绿色。
- 设置里的数字框不再绘制系统非客户区细边。
- 拖动四边和四角会进入系统缩放循环。标题栏按钮让出边缘 6 逻辑像素，避免挡住角落。
- 从托盘恢复时先解除最小化，再显示窗口，避免恢复过程又被最小化逻辑藏回去。

## 没有改动

- 正式配置、正式历史、真实桌面文件、开机启动、桌面快捷方式。
- 不使用 `Directory.Delete(source, true)`，也不扫描桌面删除空文件夹。
