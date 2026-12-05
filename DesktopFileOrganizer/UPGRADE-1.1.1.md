# 升级到 1.1.1

本说明只描述已经实现的升级方式。本轮没有替换正在使用的旧程序，也没有迁移本机正式配置。

## 保留的旧版本

- 1.0.0：`DesktopFileOrganizer\bin\Publish\Release\DesktopFileOrganizer.exe`
- 1.1.0：`DesktopFileOrganizer\bin\Publish\v1.1.0\DesktopFileOrganizer.exe`
- 1.1.1：`DesktopFileOrganizer\bin\Publish\v1.1.1\DesktopFileOrganizer.exe`

回退时直接运行旧目录中的程序。1.1.1 把新数据写到 `%LOCALAPPDATA%\DesktopFileOrganizer\`，不会改写旧程序目录里的配置和日志。

## 第一次运行 1.1.1

1. 运行上面的 1.1.1 程序。
2. 如果正式用户目录里还没有 `Config\settings.json`，程序会查找可发现的旧配置，并显示来源和差异。
3. 多份不一致时必须手动选择。可以选“暂不迁移”，程序随后使用默认配置，自动整理保持关闭。
4. 选择迁移后，会先把旧配置复制到 `Backups\`，再写入新位置。自动整理不会因为迁移被打开。
5. 旧日志按内容哈希复制到新日志目录。已经存在的相同内容不会再复制。旧日志可以查看；没有完整校验信息的记录不能撤销。
6. 迁移不移动桌面文件，也不改归档目录里的内容。

从本仓库目录启动 1.1.1 时，发现范围包括发布目录旁的配置，以及向上找到工程文件后的 Debug、Release 配置。这两份配置内容不同，因此会进入选择，而不会自动套用其中一份。

## 不要做的事

- 不要用 1.1.1 覆盖 `bin\Publish\Release` 或 `bin\Publish\v1.1.0`。
- 不要在确认之前到正式用户目录里手工打开自动整理。
- 不要把测试参数写成相对路径。无效参数会直接退出，避免误用正式配置。
