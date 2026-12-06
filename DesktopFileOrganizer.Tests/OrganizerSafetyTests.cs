namespace DesktopFileOrganizer.Tests;

public class OrganizerSafetyTests
{
    [Fact]
    public void T01_lnk_cannot_be_moved()
    {
        Evidence.Check("T01", "临时目录创建 .lnk，预览后伪造为可移动再执行", "快捷方式保持已保护，源文件仍在", () =>
        {
            using var area = WorkArea.Create();
            var path = WorkArea.WriteFile(area.Source, "launch.lnk", "shortcut");
            var preview = area.Preview();
            var item = Probe.One(preview, "launch.lnk");
            Assert.Equal(ItemStatus.Protected, item.StatusCode);
            LegacyDisplay.Contains(item.Remark, "快捷方式");
            Probe.ForceExecutable(item);
            var result = area.Execute(preview);
            var after = Probe.One(result, "launch.lnk");
            Assert.Equal(ItemStatus.Protected, after.StatusCode);
            Assert.Equal("shortcut", File.ReadAllText(path));
            Assert.False(File.Exists(after.TargetPath));
            return after.Remark;
        });
    }

    [Fact]
    public void T02_url_cannot_be_moved()
    {
        Evidence.Check("T02", "临时目录创建 .url 并执行整理", "互联网快捷方式已保护且未移动", () =>
        {
            using var area = WorkArea.Create();
            var path = WorkArea.WriteFile(area.Source, "site.url", "[InternetShortcut]");
            var preview = area.Preview();
            Probe.ForceExecutable(Probe.One(preview, "site.url"));
            var after = Probe.One(area.Execute(preview), "site.url");
            Assert.Equal(ItemStatus.Protected, after.StatusCode);
            Assert.Equal("[InternetShortcut]", File.ReadAllText(path));
            return after.Remark;
        });
    }

    [Fact]
    public void T03_appref_ms_cannot_be_moved()
    {
        Evidence.Check("T03", "临时目录创建 MerchandiseManagementSystem.appref-ms 并执行", "ClickOnce 快捷方式已保护且未移动", () =>
        {
            using var area = WorkArea.Create();
            var path = WorkArea.WriteFile(area.Source, "MerchandiseManagementSystem.appref-ms", "clickonce");
            var preview = area.Preview();
            Probe.ForceExecutable(Probe.One(preview, "MerchandiseManagementSystem.appref-ms"));
            var after = Probe.One(area.Execute(preview), "MerchandiseManagementSystem.appref-ms");
            Assert.Equal(ItemStatus.Protected, after.StatusCode);
            Assert.Equal("clickonce", File.ReadAllText(path));
            return after.Remark;
        });
    }

    [Fact]
    public void T04_extensions_are_case_insensitive()
    {
        Evidence.Check("T04", "创建大写扩展名快捷方式和系统文件，并移动一个大写 PDF", "大写快捷方式和系统文件受保护，PDF 可以移动", () =>
        {
            using var area = WorkArea.Create();
            WorkArea.WriteFile(area.Source, "APP.LNK", "lnk");
            WorkArea.WriteFile(area.Source, "PAGE.URL", "url");
            WorkArea.WriteFile(area.Source, "CLICK.APPREF-MS", "app");
            WorkArea.WriteFile(area.Source, "WEB.WEBSITE", "web");
            WorkArea.WriteFile(area.Source, "CMD.SCF", "scf");
            WorkArea.WriteFile(area.Source, "desktop.ini", "ini");
            WorkArea.WriteFile(area.Source, "Thumbs.db", "db");
            WorkArea.WriteFile(area.Source, "REPORT.PDF", "pdf-body");
            var preview = area.Preview();
            foreach (var name in new[] { "APP.LNK", "PAGE.URL", "CLICK.APPREF-MS", "WEB.WEBSITE", "CMD.SCF", "desktop.ini", "Thumbs.db" })
            {
                var item = Probe.One(preview, name);
                Assert.Equal(ItemStatus.Protected, item.StatusCode);
                Assert.False(item.IsSelected);
            }

            var result = area.Execute(preview);
            var pdf = Probe.One(result, "REPORT.PDF");
            Assert.Equal(ItemStatus.Success, pdf.StatusCode);
            Assert.Equal("pdf-body", File.ReadAllText(pdf.TargetPath));
            Assert.True(File.Exists(Path.Combine(area.Source, "CLICK.APPREF-MS")));
            return pdf.TargetPath;
        });
    }

    [Fact]
    public void T05_programs_require_confirmation()
    {
        Evidence.Check("T05", "创建 exe、msi、bat，先不确认执行，再伪造状态后执行，最后手动确认 exe", "未确认时不移动；确认后的 exe 才归档", () =>
        {
            using var area = WorkArea.Create();
            var exe = WorkArea.WriteFile(area.Source, "tool.exe", "exe-body");
            WorkArea.WriteFile(area.Source, "setup.msi", "msi-body");
            WorkArea.WriteFile(area.Source, "run.bat", "bat-body");
            var preview = area.Preview();
            foreach (var name in new[] { "tool.exe", "setup.msi", "run.bat" })
            {
                var item = Probe.One(preview, name);
                Assert.Equal(ItemStatus.PendingConfirm, item.StatusCode);
                Assert.Equal(ProtectionDisposition.Confirm, item.Disposition);
                Assert.False(item.IsSelected);
            }

            Assert.Equal(L.Category(CategoryKey.Applications), Probe.One(preview, "tool.exe").CategoryName);
            Assert.Equal(L.Category(CategoryKey.Installers), Probe.One(preview, "setup.msi").CategoryName);
            area.Execute(preview);
            Assert.Equal("exe-body", File.ReadAllText(exe));

            var forced = area.Preview();
            var forcedExe = Probe.One(forced, "tool.exe");
            Probe.ForceExecutable(forcedExe);
            forcedExe.UserConfirmed = false;
            var blocked = Probe.One(area.Execute(forced), "tool.exe");
            Assert.Equal(ItemStatus.Skipped, blocked.StatusCode);
            Assert.Equal("exe-body", File.ReadAllText(exe));

            var confirmed = area.Preview();
            var selected = Probe.One(confirmed, "tool.exe");
            selected.IsSelected = true;
            selected.UserConfirmed = true;
            var moved = Probe.One(area.Execute(confirmed), "tool.exe");
            Assert.Equal(ItemStatus.Success, moved.StatusCode);
            Assert.False(File.Exists(exe));
            Assert.Equal("exe-body", File.ReadAllText(moved.TargetPath));
            Assert.True(File.Exists(Path.Combine(area.Source, "setup.msi")));
            return moved.Remark;
        });
    }

    [Fact]
    public void T06_whitelist_file_stays()
    {
        Evidence.Check("T06", "白名单文件与普通文件放在同一临时目录后执行", "白名单文件留在原地，普通文件被移动", () =>
        {
            using var area = WorkArea.Create();
            area.Setting.WhiteListNames.Add("KEEP.PDF");
            var keep = WorkArea.WriteFile(area.Source, "keep.pdf", "keep");
            WorkArea.WriteFile(area.Source, "move.pdf", "move");
            var result = area.Execute(area.Preview());
            var kept = Probe.One(result, "keep.pdf");
            var moved = Probe.One(result, "move.pdf");
            Assert.Equal(ItemStatus.Protected, kept.StatusCode);
            LegacyDisplay.Contains(kept.Remark, "白名单");
            Assert.Equal("keep", File.ReadAllText(keep));
            Assert.Equal(ItemStatus.Success, moved.StatusCode);
            Assert.Equal("move", File.ReadAllText(moved.TargetPath));
            return kept.Remark;
        });
    }

    [Fact]
    public void T07_whitelist_directory_stays()
    {
        Evidence.Check("T07", "白名单目录与普通目录一起执行手动整理", "白名单目录留在原地，普通目录整体移动", () =>
        {
            using var area = WorkArea.Create();
            area.Setting.WhiteListNames.Add("重要资料");
            var keep = Path.Combine(area.Source, "重要资料");
            Directory.CreateDirectory(keep);
            WorkArea.WriteFile(keep, "a.txt", "a");
            var normal = Path.Combine(area.Source, "普通资料");
            Directory.CreateDirectory(normal);
            WorkArea.WriteFile(normal, "b.txt", "b");
            var result = area.Execute(area.Preview());
            Assert.Equal(ItemStatus.Protected, Probe.One(result, "重要资料").StatusCode);
            Assert.True(File.Exists(Path.Combine(keep, "a.txt")));
            var moved = Probe.One(result, "普通资料");
            Assert.Equal(ItemStatus.Success, moved.StatusCode);
            Assert.Equal("b", File.ReadAllText(Path.Combine(moved.TargetPath, "b.txt")));
            Assert.False(Directory.Exists(normal));
            return moved.TargetPath;
        });
    }

    [Fact]
    public void T08_ordinary_files_move()
    {
        Evidence.Check("T08", "同卷临时目录移动 PDF、PNG、XLSX", "三类文件进入对应分类目录且内容不变", () =>
        {
            using var area = WorkArea.Create();
            WorkArea.WriteFile(area.Source, "a.pdf", "pdf");
            WorkArea.WriteFile(area.Source, "b.png", "png");
            WorkArea.WriteFile(area.Source, "c.xlsx", "xlsx");
            var result = area.Execute(area.Preview());
            var pdf = Probe.MovedFile(result, "a.pdf", "pdf");
            var png = Probe.MovedFile(result, "b.png", "png");
            var xlsx = Probe.MovedFile(result, "c.xlsx", "xlsx");
            Assert.Contains(Path.DirectorySeparatorChar + L.Segment(CategoryKey.Pdf) + Path.DirectorySeparatorChar, pdf.TargetPath);
            Assert.Contains(Path.DirectorySeparatorChar + L.Segment(CategoryKey.Images) + Path.DirectorySeparatorChar, png.TargetPath);
            Assert.Contains(Path.DirectorySeparatorChar + L.Segment(CategoryKey.Spreadsheets) + Path.DirectorySeparatorChar, xlsx.TargetPath);
            Assert.All(new[] { pdf, png, xlsx }, item => Assert.Equal(MoveMethod.SameVolumeNative, item.MoveMethod));
            return pdf.MoveMethod + " " + area.SourceVolume;
        });
    }

    [Fact]
    public void T09_folder_moves_as_one_on_same_volume()
    {
        Evidence.Check("T09", "同卷移动包含内部文件的普通文件夹", "文件夹整体进入日期目录下的文件夹分类，内部文件不被拆开", () =>
        {
            using var area = WorkArea.Create();
            var folder = Path.Combine(area.Source, "相册");
            Directory.CreateDirectory(folder);
            WorkArea.WriteFile(folder, "inner.png", "inner");
            var result = area.Execute(area.Preview());
            var item = Probe.One(result, "相册");
            Assert.Equal(ItemStatus.Success, item.StatusCode);
            Assert.Equal(MoveMethod.SameVolumeNative, item.MoveMethod);
            Assert.Contains(Path.Combine(L.Segment(CategoryKey.Folders), "相册"), item.TargetPath);
            Assert.Equal("inner", File.ReadAllText(Path.Combine(item.TargetPath, "inner.png")));
            Assert.False(Directory.Exists(folder));
            Assert.Single(Directory.EnumerateFiles(area.Archive, "inner.png", SearchOption.AllDirectories));
            return item.TargetPath;
        });
    }

    [Fact]
    public void T13_file_name_collision_does_not_overwrite()
    {
        Evidence.Check("T13", "预览后在目标路径放入同名文件再执行，并检查批次内预留名", "原文件保留，新文件使用 _1 名称", () =>
        {
            using var area = WorkArea.Create();
            WorkArea.WriteFile(area.Source, "notes.txt", "new");
            var preview = area.Preview();
            var planned = Probe.One(preview, "notes.txt").PlannedTargetPath;
            Directory.CreateDirectory(Path.GetDirectoryName(planned)!);
            File.WriteAllText(planned, "old");
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var fresh = Path.Combine(Path.GetDirectoryName(planned)!, "fresh.txt");
            var first = SafeMoveService.AllocateUniquePath(fresh, reserved, false);
            var second = SafeMoveService.AllocateUniquePath(fresh, reserved, false);
            Assert.Equal(fresh, first);
            Assert.EndsWith("fresh_1.txt", second, StringComparison.OrdinalIgnoreCase);
            var moved = Probe.MovedFile(area.Execute(preview), "notes.txt", "new");
            Assert.NotEqual(planned, moved.TargetPath);
            Assert.EndsWith("notes_1.txt", moved.TargetPath, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("old", File.ReadAllText(planned));
            return moved.TargetPath;
        });
    }

    [Fact]
    public void T14_folder_name_collision_does_not_merge()
    {
        Evidence.Check("T14", "目标位置已有同名文件夹时移动普通文件夹", "不合并，新目录使用 _1，旧目录内容不变", () =>
        {
            using var area = WorkArea.Create();
            var folder = Path.Combine(area.Source, "photos.backup");
            Directory.CreateDirectory(folder);
            WorkArea.WriteFile(folder, "new.txt", "new");
            var preview = area.Preview();
            var planned = Probe.One(preview, "photos.backup").PlannedTargetPath;
            Directory.CreateDirectory(planned);
            File.WriteAllText(Path.Combine(planned, "old.txt"), "old");
            var moved = Probe.One(area.Execute(preview), "photos.backup");
            Assert.Equal(ItemStatus.Success, moved.StatusCode);
            Assert.EndsWith("photos.backup_1", moved.TargetPath, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("new", File.ReadAllText(Path.Combine(moved.TargetPath, "new.txt")));
            Assert.Equal("old", File.ReadAllText(Path.Combine(planned, "old.txt")));
            return moved.TargetPath;
        });
    }

    [Fact]
    public void T15_file_and_directory_name_conflict()
    {
        Evidence.Check("T15", "文件目标被同名目录占用，目录目标被同名文件占用", "双方都不覆盖，分别使用 _1 名称", () =>
        {
            using var area = WorkArea.Create();
            WorkArea.WriteFile(area.Source, "notes.txt", "file");
            var folder = Path.Combine(area.Source, "readme.txt");
            Directory.CreateDirectory(folder);
            WorkArea.WriteFile(folder, "inside.txt", "dir");
            var preview = area.Preview();
            var filePlanned = Probe.One(preview, "notes.txt").PlannedTargetPath;
            var dirPlanned = Probe.One(preview, "readme.txt").PlannedTargetPath;
            Directory.CreateDirectory(Path.GetDirectoryName(filePlanned)!);
            Directory.CreateDirectory(filePlanned);
            File.WriteAllText(Path.Combine(filePlanned, "marker.txt"), "dir-marker");
            Directory.CreateDirectory(Path.GetDirectoryName(dirPlanned)!);
            File.WriteAllText(dirPlanned, "file-marker");
            var result = area.Execute(preview);
            var file = Probe.MovedFile(result, "notes.txt", "file");
            var dir = Probe.One(result, "readme.txt");
            Assert.Equal(ItemStatus.Success, dir.StatusCode);
            Assert.EndsWith("notes_1.txt", file.TargetPath, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith("readme.txt_1", dir.TargetPath, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("dir-marker", File.ReadAllText(Path.Combine(filePlanned, "marker.txt")));
            Assert.Equal("file-marker", File.ReadAllText(dirPlanned));
            Assert.Equal("dir", File.ReadAllText(Path.Combine(dir.TargetPath, "inside.txt")));
            return file.TargetPath + " ; " + dir.TargetPath;
        });
    }

    [Fact]
    public void T16_locked_and_temp_files_are_protected()
    {
        Evidence.Check("T16", "独占打开一个文件，并创建 Office 锁文件和未完成下载", "占用和临时文件受保护，另一个普通文件仍可移动", () =>
        {
            using var area = WorkArea.Create();
            var locked = WorkArea.WriteFile(area.Source, "busy.txt", "busy");
            WorkArea.WriteFile(area.Source, "~$book.docx", "lock");
            WorkArea.WriteFile(area.Source, "download.crdownload", "partial");
            WorkArea.WriteFile(area.Source, "free.txt", "free");
            ExecuteResult result;
            using (var stream = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                result = area.Execute(area.Preview());
                Assert.Equal(ItemStatus.Protected, Probe.One(result, "busy.txt").StatusCode);
                LegacyDisplay.Contains(Probe.One(result, "busy.txt").Remark, "占用");
                Assert.Equal(0, stream.Read(new byte[1], 0, 0));
            }

            Assert.Equal(ItemStatus.Protected, Probe.One(result, "~$book.docx").StatusCode);
            Assert.Equal(ItemStatus.Protected, Probe.One(result, "download.crdownload").StatusCode);
            Assert.Equal("busy", File.ReadAllText(locked));
            Probe.MovedFile(result, "free.txt", "free");
            return Probe.One(result, "busy.txt").Remark;
        });
    }

    [Fact]
    public void T17_recent_file_inside_folder_is_protected()
    {
        Evidence.Check("T17", "把文件夹时间改到 4 天前，只保留内部一个新文件；对照文件夹全部改旧后执行", "含新文件的文件夹受保护，全部旧内容的文件夹可以移动", () =>
        {
            using var area = WorkArea.Create(30);
            var recent = Path.Combine(area.Source, "正在编辑");
            Directory.CreateDirectory(recent);
            var inner = WorkArea.WriteFile(recent, "draft.txt", "draft");
            var stable = Path.Combine(area.Source, "旧资料");
            Directory.CreateDirectory(stable);
            WorkArea.WriteFile(stable, "old.txt", "old");
            Probe.Age(recent, DateTime.UtcNow.AddDays(-4));
            Probe.Age(stable, DateTime.UtcNow.AddDays(-4));
            File.SetLastWriteTimeUtc(inner, DateTime.UtcNow);
            var result = area.Execute(area.Preview());
            var blocked = Probe.One(result, "正在编辑");
            var moved = Probe.One(result, "旧资料");
            Assert.Equal(ItemStatus.Protected, blocked.StatusCode);
            LegacyDisplay.Contains(blocked.Remark, "最近修改");
            Assert.Equal("draft", File.ReadAllText(inner));
            Assert.Equal(ItemStatus.Success, moved.StatusCode);
            Assert.Equal("old", File.ReadAllText(Path.Combine(moved.TargetPath, "old.txt")));
            return blocked.Remark;
        });
    }

    [Fact]
    public void T18_whitelist_change_invalidates_preview()
    {
        Evidence.Check("T18", "预览后把一个名称加入白名单，并用旧签名执行；其中一个项目保持未选中", "执行被拒绝，已选和未选文件都留在原地", () =>
        {
            using var area = WorkArea.Create();
            var selected = WorkArea.WriteFile(area.Source, "a.txt", "a");
            var unselected = WorkArea.WriteFile(area.Source, "b.txt", "b");
            var preview = area.Preview();
            Probe.One(preview, "b.txt").IsSelected = false;
            area.Setting.WhiteListNames.Add("later");
            var result = area.Execute(preview);
            Assert.False(result.Started);
            LegacyDisplay.Contains(result.BlockReason, "失效");
            Assert.Equal("a", File.ReadAllText(selected));
            Assert.Equal("b", File.ReadAllText(unselected));
            Assert.False(Directory.Exists(area.Archive));
            return result.BlockReason;
        });
    }

    [Fact]
    public void T19_archive_change_invalidates_preview()
    {
        Evidence.Check("T19", "预览后把目标目录改成另一个不存在的目录，并用旧签名执行", "执行被拒绝，原文件和两个目标目录都不变", () =>
        {
            using var area = WorkArea.Create();
            var path = WorkArea.WriteFile(area.Source, "a.txt", "a");
            var preview = area.Preview();
            var other = Path.Combine(Path.GetDirectoryName(area.Source)!, "other-archive");
            area.Setting.ArchiveRootPath = other;
            var result = area.Execute(preview);
            Assert.False(result.Started);
            LegacyDisplay.Contains(result.BlockReason, "失效");
            Assert.Equal("a", File.ReadAllText(path));
            Assert.False(Directory.Exists(area.Archive));
            Assert.False(Directory.Exists(other));
            return result.BlockReason;
        });
    }

    [Fact]
    public void T20_source_change_is_detected_before_move()
    {
        Evidence.Check("T20", "预览后改写源文件内容再执行", "该项被跳过，修改后的内容留在原地，目标文件不存在", () =>
        {
            using var area = WorkArea.Create();
            var path = WorkArea.WriteFile(area.Source, "note.txt", "before");
            var preview = area.Preview();
            var planned = Probe.One(preview, "note.txt").PlannedTargetPath;
            File.WriteAllText(path, "after");
            var item = Probe.One(area.Execute(preview), "note.txt");
            Assert.Equal(ItemStatus.Skipped, item.StatusCode);
            LegacyDisplay.Contains(item.Remark, "已变化");
            Assert.Equal("after", File.ReadAllText(path));
            Assert.False(File.Exists(planned));
            return item.Remark;
        });
    }

    [Fact]
    public void T21_archive_paths_are_rejected()
    {
        Evidence.Check("T21", "检查相同路径、互相包含、程序目录重叠、联接、路径边界和移入自身", "这些目标都被拒绝，且不创建目录", () =>
        {
            using var area = WorkArea.Create();
            var paths = new PathValidationService();
            var app = area.Context.ApplicationDirectory;
            Assert.False(paths.ValidateArchiveRoot(area.Source, area.Source, app).IsValid);
            var inside = Path.Combine(area.Source, "nested-archive");
            LegacyDisplay.Contains(paths.ValidateArchiveRoot(inside, area.Source, app).Message, "内部");
            Assert.False(Directory.Exists(inside));

            var outer = Path.Combine(Path.GetDirectoryName(area.Source)!, "outer");
            var inner = Path.Combine(outer, "desktop");
            Directory.CreateDirectory(inner);
            LegacyDisplay.Contains(paths.ValidateArchiveRoot(outer, inner, app).Message, "内部");

            Directory.CreateDirectory(area.Archive);
            LegacyDisplay.Contains(paths.ValidateArchiveRoot(area.Archive, area.Source, area.Archive).Message ?? string.Empty, "重叠");
            Assert.False(paths.ValidateArchiveRoot("relative-archive", area.Source, app).IsValid);
            Assert.False(paths.ValidateArchiveRoot("::bad", area.Source, app).IsValid);
            Assert.False(PathValidationService.IsSameOrSubPath(@"C:\Desktop", @"C:\DesktopArchive"));
            Assert.True(PathValidationService.IsSameOrSubPath(@"C:\Desktop", @"C:\Desktop\child"));

            var box = Path.Combine(area.Source, "box");
            var boxArchive = Path.Combine(box, "archive");
            Directory.CreateDirectory(boxArchive);
            var intoSelf = paths.ValidateMoveDestination(box, Path.Combine(boxArchive, "child"), boxArchive, true);
            LegacyDisplay.Contains(intoSelf ?? string.Empty, "自身");

            var linkParent = Path.Combine(Path.GetDirectoryName(area.Source)!, "links");
            Directory.CreateDirectory(linkParent);
            var link = Path.Combine(linkParent, "to-source");
            Assert.True(WorkArea.Link("mklink /J \"" + link + "\" \"" + area.Source + "\"", out var output), output);
            var linked = paths.ValidateArchiveRoot(link, area.Source, app);
            Assert.False(linked.IsValid);
            return linked.Message;
        });
    }

    [Fact]
    public void T22_reparse_points_are_not_followed()
    {
        Evidence.Check("T22", "创建指向含 1000 字节文件的目录联接，并尝试创建文件符号链接", "联接目录被保护且统计大小不含联接目标；文件符号链接受保护或记录权限不足", () =>
        {
            using var area = WorkArea.Create();
            var secret = Path.Combine(Path.GetDirectoryName(area.Source)!, "secret");
            WorkArea.WriteFile(secret, "secret.bin", new string('x', 1000));
            var parent = Path.Combine(area.Source, "docs");
            Directory.CreateDirectory(parent);
            var junction = Path.Combine(parent, "jump");
            Assert.True(WorkArea.Link("mklink /J \"" + junction + "\" \"" + secret + "\"", out var junctionOutput), junctionOutput);
            var decision = new FileProtectionService().Evaluate(parent, true, area.Setting, area.Context);
            Assert.Equal(ProtectionDisposition.Protect, decision.Disposition);
            LegacyDisplay.Contains(decision.Reason, "联接");
            Assert.Equal(0, decision.SizeBytes);
            Assert.Equal(1000, new FileInfo(Path.Combine(secret, "secret.bin")).Length);

            var top = Path.Combine(area.Source, "topjump");
            Assert.True(WorkArea.Link("mklink /J \"" + top + "\" \"" + secret + "\"", out var topOutput), topOutput);
            var preview = area.Preview();
            Assert.Equal(ItemStatus.Protected, Probe.One(preview, "docs").StatusCode);
            Assert.Equal(ItemStatus.Protected, Probe.One(preview, "topjump").StatusCode);

            var real = WorkArea.WriteFile(area.Source, "real.txt", "real");
            var link = Path.Combine(area.Source, "link.txt");
            var symlink = WorkArea.Link("mklink \"" + link + "\" \"" + real + "\"", out var symlinkOutput);
            var note = "文件符号链接未创建：" + symlinkOutput.Trim();
            if (symlink)
            {
                var linked = new FileProtectionService().Evaluate(link, false, area.Setting, area.Context);
                Assert.Equal(ProtectionDisposition.Protect, linked.Disposition);
                Assert.Equal("real", File.ReadAllText(real));
                note = "文件符号链接已保护：" + linked.Reason;
            }

            return decision.Reason + "。" + note;
        });
    }

    [Fact]
    public void T23_project_directories_are_protected()
    {
        Evidence.Check("T23", "创建 git、sln、csproj、package.json、Dockerfile 目录，以及只含 json/cs 或图片的目录", "项目目录受保护，普通资料目录可以移动", () =>
        {
            using var area = WorkArea.Create();
            Probe.Project(area.Source, "MailHub", ".git", "HEAD");
            Probe.Project(area.Source, "CompanyOps.Web", "Company.sln", "sln");
            Probe.Project(area.Source, "DesktopFileOrganizer", "App.csproj", "<Project/>");
            Probe.Project(area.Source, "web", "package.json", "{}");
            Probe.Project(area.Source, "container", "Dockerfile", "FROM scratch");
            var notes = Path.Combine(area.Source, "笔记");
            Directory.CreateDirectory(notes);
            WorkArea.WriteFile(notes, "data.json", "{}");
            WorkArea.WriteFile(notes, "Program.cs", "class A {}");
            var photos = Path.Combine(area.Source, "照片");
            Directory.CreateDirectory(photos);
            WorkArea.WriteFile(photos, "a.png", "png");
            var result = area.Execute(area.Preview());
            foreach (var name in new[] { "MailHub", "CompanyOps.Web", "DesktopFileOrganizer", "web", "container" })
            {
                var item = Probe.One(result, name);
                Assert.Equal(ItemStatus.Protected, item.StatusCode);
                LegacyDisplay.Contains(item.Remark, "开发项目");
                Assert.True(Directory.Exists(Path.Combine(area.Source, name)));
            }

            Assert.Equal(ItemStatus.Success, Probe.One(result, "笔记").StatusCode);
            Assert.Equal("{}", File.ReadAllText(Path.Combine(Probe.One(result, "笔记").TargetPath, "data.json")));
            Assert.Equal(ItemStatus.Success, Probe.One(result, "照片").StatusCode);
            return Probe.One(result, "MailHub").Remark;
        });
    }

    [Fact]
    public void T24_application_directory_is_protected()
    {
        Evidence.Check("T24", "把测试上下文和实际测试输出目录分别当作程序目录评估", "程序目录受保护，同级普通文件和目录不受保护", () =>
        {
            using var area = WorkArea.Create();
            var app = Path.Combine(area.Source, "DesktopFileOrganizer");
            Directory.CreateDirectory(app);
            var dll = WorkArea.WriteFile(app, "DesktopFileOrganizer.dll", "dll");
            var context = new ProtectionContext
            {
                ApplicationDirectory = app,
                ExecutablePath = Path.Combine(app, "DesktopFileOrganizer.exe")
            };
            var protection = new FileProtectionService();
            var self = protection.Evaluate(app, true, area.Setting, context);
            var binary = protection.Evaluate(dll, false, area.Setting, context);
            var photo = WorkArea.WriteFile(area.Source, "photo.png", "png");
            var notes = Path.Combine(area.Source, "notes");
            Directory.CreateDirectory(notes);
            WorkArea.WriteFile(notes, "a.txt", "a");
            var photoDecision = protection.Evaluate(photo, false, area.Setting, context);
            var notesDecision = protection.Evaluate(notes, true, area.Setting, context);
            var running = protection.Evaluate(AppContext.BaseDirectory, true, area.Setting, new ProtectionContext());
            Assert.Equal(ProtectionDisposition.Protect, self.Disposition);
            LegacyDisplay.Contains(self.Reason, "本程序");
            Assert.Equal(ProtectionDisposition.Protect, binary.Disposition);
            Assert.Equal(ProtectionDisposition.Allow, photoDecision.Disposition);
            Assert.Equal(ProtectionDisposition.Allow, notesDecision.Disposition);
            Assert.Equal(ProtectionDisposition.Protect, running.Disposition);
            Assert.Equal("dll", File.ReadAllText(dll));
            return self.Reason + "；运行目录：" + running.Reason;
        });
    }
}
