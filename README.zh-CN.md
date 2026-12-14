# Branches

[English](README.md) · [Русский](README.ru.md) · [Deutsch](README.de.md) · [Español](README.es.md) · **简体中文**

Branches 是一款桌面 Git 客户端，支持单仓库和多仓库项目。打开项目文件夹后，即可在同一窗口中查看提交图、追踪变更并审阅代码。

**[下载 Windows、macOS 或 Linux 版](https://github.com/Dmseper/branches/releases)**

![Northstar Shop 的分支树、提交历史和所选提交中的五个文件](docs/screenshots/readme/zh/main.png)

## 查找变更

添加一个仓库，或添加包含多个仓库的上级文件夹。你可以按仓库、分支、作者、日期或文件路径筛选合并显示的提交历史。

在示例项目 Northstar Shop 中，`main` 比 `origin/main` 领先两次提交。选中最上方的提交，在右侧文件树中打开 `ProductFilter.cs`。查看合并提交时，可以选择要对比的父提交。

切换项目时，Branches 会对已配置远程仓库的本地仓库执行 Fetch。**Update** 旁的数字表示各个当前分支待接收的提交总数。点击 **Update** 可将更改应用到工作副本。

## 管理项目文件

在**文件**面板中，点击 **+** 新建文件或文件夹。在文件树中按 `F2` 重命名，按 `Delete` 并确认后将所选项目移到废纸篓。Linux 上需要安装 `gio` 才能使用废纸篓。文件树和搜索结果也会显示 Git 忽略的 `.env` 和 `.env.*` 文件。

将文件或文件夹拖到目标文件夹上，或使用 `Ctrl+X` 和 `Ctrl+V` 在项目内移动。确认前请核对原路径和新路径。拖动时按住 `Ctrl`（macOS 上为 `Option`）即可复制。

## 笔记与评审

新筛选器会检查价格上下限。如果最低价高于最高价，会发生什么？选中第 13–14 行并添加到笔记，文件路径、版本和行号会随代码片段一起保留。你可以将整份笔记复制为 Markdown，或保存为文件供评审时使用。

![ProductFilter.cs 的两个版本和一条关于价格范围的笔记](docs/screenshots/readme/zh/diff.png)

可以并排或单栏查看差异，显示空白字符或展开整个文件，也可以对比图片。编辑工作区文件时，停止输入片刻后会自动保存。

在“笔记与评审”中点击 **+** 新建列表，直接写下项目想法。随后可以添加代码片段，或点击 **添加文本** 继续记录。每个项目文件夹显示最近修改的五个列表，点击 **显示更多** 可查看其余列表。旧列表位于“无项目”分组，可通过列表菜单关联到当前项目。

![两个项目文件夹以及同时包含代码和文本的笔记列表](docs/screenshots/readme/zh/notes.png)

## 准备提交

按 `Ctrl+K` 打开提交面板。你可以选择整个文件或单独的变更块。图中将运费计算修复及其测试放入同一次提交，`shipping.md` 留在工作区。可以只在本地提交，也可以提交后立即推送。

![选中三个与运费修复有关的文件，暂不提交 shipping.md](docs/screenshots/readme/zh/commit.png)

切换任务前，可使用 Stash 或 Shelf 暂存改动。如果涉及文件重命名，请将全部改动放入 Stash 或使用 Shelf。遇到冲突时可以使用三方合并编辑器。更新整个项目后，可以查看每个仓库的结果。

## 安装

安装 Git 并确认 `git --version` 能正常运行。安装包已包含 .NET。使用 Fetch 或 Push 前，请在 Git 中配置远程访问凭据。若仓库位于 WSL 中，请在对应的发行版内安装 Git。

| 平台 | 安装包与首次启动 |
| --- | --- |
| Windows x64 | 运行 `Branches-win-x64-setup.exe`，或解压 `Branches-win-x64-portable.zip` 并打开 `Branches.exe`。 |
| Linux x64 | 解压 `Branches-linux-x64.tar.gz` 并运行 `Branches/Branches.App`。使用 AppImage 时，先执行 `chmod +x Branches-x86_64.AppImage`，再打开该文件。 |
| macOS | Apple 芯片选择 `Branches-macos-arm64.zip`，Intel 芯片选择 `Branches-macos-x64.zip`。请参阅[首次启动指南](packaging/macos/README-macOS.txt)。 |

Debian 和 Ubuntu 需要 `libice6` 和 `libsm6`。在解压后的目录中运行 `Branches/install.sh` 即可将程序添加到应用菜单。建议安装 `fonts-noto-cjk` 以显示中文。

## 快捷键

| 搜索 | 更新 | 推送 | 终端 |
| --- | --- | --- | --- |
| `Ctrl+F` | `Ctrl+T` | `Ctrl+Shift+K` | `Alt+F12` |

macOS 上请用 `Cmd` 代替 `Ctrl`。可在 `settings.json` 的 `KeyBindings` 中自定义快捷键。

## 从源码构建

需要 Git 和 [.NET 10 SDK](global.json)。Linux 和 WSL 还需要支持静态链接的 C 编译器。

```sh
dotnet restore Branches.sln
dotnet run --project src/Branches.App/Branches.App.csproj
dotnet test Branches.sln --filter 'TestTier!=UiAudit'
```

[测试](docs/testing.md) · [应用结构图（俄语）](docs/application-map.md) · [截图、打包与诊断](docs/maintenance.md)
