# 1.1.1 修改清单

在 1.1.0 上继续修改，没有更换 WinForms 或 .NET 8。

## 数据安全

- `SafeMoveService`：跨卷在复制、校验后、提交前、提交后、删除前重复核对源快照、文件身份和完整 SHA256。目录删除过程中出现新文件或身份变化时停止，保留剩余源文件。
- `ContentHasher.Sha256File` 用于预览清单和执行前复核。超过 8MB 的头尾指纹不再作为删除依据。
- `CleanHistoryService`：只有临时副本位于 `.dfo-staging`、源仍在、正式目标不存在，且阶段允许或校验哈希一致时，才可以删除临时副本。提交后的不确定状态保留源和目标。
- `NativeFileSystem`：按卷序号和文件索引删除；打开时使用不跟随重解析点的句柄。跨卷复制并回读 `Zone.Identifier`，复制受保护的 DACL。稀疏、压缩、加密、云占位、硬链接和其他备用数据流在跨卷路径上中止。
- `CrashDriver` 和测试 T63–T67：独立进程在指定阶段被 `Process.Kill`，再由新进程读取日志和磁盘。不是手工编造一份 journal 后直接下结论。

## 调度和托盘

- `AutoCleanScheduler` 使用 `AppActivity`。查看预览只延期一个宽限，不再把自动整理永久让开。失败三次写入 `scheduler-state.json`，重启仍暂停，直到 `Resume`。定时器单次触发，不积压。
- `FrmMain` 增加清除预览、可见/总计/已选、筛选外已选项提示、托盘菜单和关闭到托盘。设置窗口增加三项托盘选项，默认关闭。

## 配置位置

- `AppRuntime` 正式数据目录改为 `%LOCALAPPDATA%\DesktopFileOrganizer\`。
- `LaunchOptionsParser` 拒绝无效隔离参数。
- `ConfigMigrationService` 只在调用方确认后复制。冲突不按修改时间挑选。本轮没有对真实配置调用迁移。
- 单实例探测不再为了探测去创建正式用户目录。

## 界面

- 保留全宽列表和独立设置窗口。
- 空闲时隐藏进度条，日志可折叠，窗口位置写入 `ui-state.json`，并检查是否落在当前屏幕内。
