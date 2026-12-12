# Branches

[English](README.md) · [Русский](README.ru.md) · [Deutsch](README.de.md) · [Español](README.es.md) · **简体中文**

**用于管理分支、浏览历史和处理更改的桌面 Git 客户端。**

Branches 将分支树、提交图、差异查看和提交准备整合在同一个界面中。它支持单个仓库和包含多个仓库的项目，并提供 IDE 集成和内置终端。

Windows · macOS · Linux &nbsp; | &nbsp; C# · .NET 10 · Avalonia

[下载](https://github.com/Dmseper/branches/releases) · [安装](#安装) · [功能](#功能) · [开发](#开发)

所有截图均使用英文界面，截图中的姓名、地址和数据均为虚构。

![Branches：演示项目 Northstar Shop 的分支树、历史提交图和所选提交的文件](docs/screenshots/readme/main.png)

*虚构项目 Northstar Shop 的历史：本地和远程分支、合并、发布标签以及所选提交的详细信息。截图中的所有姓名、地址和数据均为虚构；截图由应用界面生成。*

## 功能

### 分支与同步

- 在同一棵树中显示本地和远程分支、标签及 HEAD。支持按 `/` 分组、搜索、收藏和显示上游分支。
- 创建、切换、重命名和删除分支；从远程分支创建本地跟踪分支。
- Fetch、Pull、Push 和 Update：支持 merge 或 rebase、通过 autostash 自动暂存本地更改、设置上游分支以及取消网络操作。
- 合并、压缩合并（squash merge）、变基（rebase）、比较分支以及与工作副本比较。
- 通过 `↑N ↓M` 显示领先和落后的提交数，并标识远程上游分支以及已在其他 worktree 中使用的分支。
- 分支快速列表，可搜索分支、操作和仓库。

### 历史与差异查看

- 带有分支、标签和 HEAD 标记的提交图；可按分支、文本、作者、日期和路径筛选，并跳转到指定修订版本。
- 以树形或列表形式显示更改的文件；可选择合并提交的父提交，以及查看多个提交的合并更改。
- 并排或统一差异视图：支持语法高亮、更改单词高亮、显示和忽略空白字符，以及查看完整文件。
- 查看文件历史和指定修订版本中的文件，并在 IDE 中定位到相应行。查看窗口可以复用，也可以单独打开。
- Cherry-pick、revert、reset、从提交创建分支和标签、导出补丁，以及在 GitHub、GitLab、Bitbucket 或 Azure DevOps 中打开提交。
- 编辑历史：Undo Commit、修改提交消息、fixup、squash、drop 和交互式 rebase。

![ProductFilter.cs 的并排差异视图：添加价格和库存筛选条件](docs/screenshots/readme/diff.png)

*比较同一文件的不同版本：显示删除和新增的行、行号及更改高亮。*

### 提交、stash 与冲突

- Commit 面板支持选择文件和单个差异块、Amend、最近使用的提交消息，以及 Commit and Push 操作。
- 撤销更改、经确认后删除选中的未跟踪文件，以及将文件添加到 `.gitignore`。
- 将全部或选中的更改保存到 stash：支持 Apply、Pop、Drop 和从 stash 创建分支。
- 本地 Shelf 用于保存补丁，以及在分支之间转移更改。
- 对尚未完成的 merge、rebase、cherry-pick 或 revert 显示提示栏，列出冲突，并提供继续、跳过和中止操作。
- 三方合并编辑器包含“你的版本”“结果”和“对方的版本”，支持接受一方或双方的内容，以及手动编辑结果。

![Commit 面板：选择更改的文件并填写运费计算相关的提交消息](docs/screenshots/readme/commit.png)

*准备提交：更改的文件和新增文件、选择复选框、提交消息，以及 Commit / Commit and Push 操作。*

### 项目与工作环境

- 在一个项目中管理多个仓库：搜索子文件夹、读取 `.idea/vcs.xml`、查看统一日志，并按仓库筛选。
- 对项目中的多个仓库同步执行分支操作、Update、Fetch 和 Push，并分别报告每个仓库的执行结果。
- 集成 IntelliJ 系列 IDE、VS Code、Cursor、Visual Studio、Notepad++ 和自定义命令。支持全局设置和单个仓库设置。
- 通过 WSL 发行版中的 Git 操作 WSL 仓库；可使用 WSL Remote 在 VS Code 中打开。
- 内置终端的新标签页在当前项目的根目录中打开。点击 `+` 旁的箭头可以选择嵌套仓库。标签页会显示 Shell 和目录名，例如 `bash-robert`。要关闭拆分后的一个窗格，请选中它并点击拆分按钮旁的 `×`。也可以在系统终端或文件管理器中打开仓库。
- 在提交差异、工作副本差异或文件面板中选中代码后，可将其添加到笔记。列表会保留文件路径和行号，支持重命名、归档、删除，也可复制为 Markdown 或保存为 .md 文件。
- 文件面板提供按需加载的项目树（文件夹优先，按名称排序）、有序的文件名搜索和显示已忽略文件的开关。双击文件或按 Enter 打开文件，Ctrl/Cmd+F 聚焦搜索。也可通过预览按钮或文件右键菜单在独立窗口中打开。Ctrl/Cmd+C 复制所选文字。可在文件中或差异视图中直接编辑工作副本，差异会在输入时更新，暂停输入 200 毫秒后自动保存。
- 深色主题、六种强调色、紧凑布局和动画设置。
- 提供俄语、英语、德语、西班牙语和中文界面；支持自定义键盘快捷键。
- Windows 上支持系统托盘、再次启动时恢复窗口，以及通过 `Branches.exe --tray` 以最小化状态启动。

Force Checkout、Hard Reset、强制删除分支和 force push 均需单独确认。force push 使用 `--force-with-lease`。如果 autostash 恢复更改时发生冲突，stash 会被保留，应用也会提示此问题。

## 安装

可从 [GitHub Releases](https://github.com/Dmseper/branches/releases) 下载预构建软件包。从私有仓库下载需要具备该仓库的访问权限。软件包已包含 .NET 运行时，无需另行安装 .NET 即可运行。

操作本地仓库需要 **`PATH` 中可用的 Git**。对于 `\\wsl.localhost\Ubuntu\…` 形式的 WSL 路径，需要安装 WSL，并在相应发行版中安装 Git。请提前在 Git 中配置远程仓库的访问凭据：应用不会显示交互式密码提示。

| 平台 | 软件包 | 启动方式 |
| --- | --- | --- |
| Windows x64 | `Branches-win-x64-setup.exe` | 安装程序，可创建快捷方式并设置开机启动 |
| Windows x64，便携版 | `Branches-win-x64-portable.zip` | 解压后运行 `Branches.exe` |
| Linux x64 | `Branches-linux-x64.tar.gz` | 解压后运行 `Branches/Branches.App` |
| Linux x64，AppImage | `Branches-x86_64.AppImage` | 添加执行权限后运行该文件 |
| macOS，Apple Silicon | `Branches-macos-arm64.zip` | 解压 `Branches.app` 并移至“应用程序” |
| macOS，Intel | `Branches-macos-x64.zip` | 解压 `Branches.app` 并移至“应用程序” |

**Windows。** 默认仅为当前用户安装到 `%LOCALAPPDATA%\Programs\Branches`，无需管理员权限。如需为所有用户安装，可单独选择。启用相应设置后，关闭窗口会将应用最小化到系统托盘；可通过托盘图标菜单中的“退出”结束应用。

**Linux。** 需要 X11 库 `libice6` 和 `libsm6`；Debian/Ubuntu 可运行：`sudo apt install libice6 libsm6`。压缩包中的 `Branches/install.sh` 脚本可将应用添加到应用菜单。对于 AppImage，请执行 `chmod +x Branches-x86_64.AppImage`。使用中文界面时，请安装包含汉字的字体，例如 `fonts-noto-cjk`。

**macOS。** 应用未使用 Apple Developer ID 证书签名。首次启动和本地签名的操作说明见 [macOS README](packaging/macos/README-macOS.txt)，该文件也包含在压缩包中。

## 开始使用

1. 添加 Git 仓库文件夹，或包含多个仓库的父文件夹。
2. 在分支树中选择分支以筛选历史。选择提交以查看其文件和详细信息。
3. 打开更改的文件以查看差异，或进入 Commit 面板准备提交自己的更改。
4. 通过操作栏或分支菜单执行 Fetch、Update 或 Push。

### 常用键盘快捷键

| 操作 | Windows / Linux |
| --- | --- |
| 搜索项目文件和文件夹 | `Ctrl+F` |
| 刷新状态 | `F5` |
| Update：获取并应用更改 | `Ctrl+T` |
| 打开 Commit 面板 | `Ctrl+K` |
| Push 当前分支 | `Ctrl+Shift+K` |
| 分支快速列表 | <code>Ctrl+Shift+&#96;</code> |
| 创建分支 | `Ctrl+Shift+N` |
| 显示或隐藏终端 | `Alt+F12` |
| 新建终端标签页 | `Ctrl+Shift+T` |
| 关闭当前终端窗格 | `Ctrl+Shift+W` |
| 差异中的下一处 / 上一处更改 | `F7` / `Shift+F7` |

在 macOS 上，含 `Ctrl` 的快捷键使用 `Cmd`。可在 `settings.json` 文件的 `KeyBindings` 部分配置快捷键；该文件可从应用设置中打开。空字符串可禁用相应命令；设置中会显示错误和重复的快捷键。

## 开发

需要 Git 和 **.NET 10 SDK**。SDK 版本固定在 [global.json](global.json) 中。
在 Linux（包括 WSL）上本机构建还需要支持静态链接的 C 编译器（`cc`），用于构建 Git 进程管理程序。

```sh
dotnet restore Branches.sln
dotnet run --project src/Branches.App/Branches.App.csproj
dotnet test Branches.sln
```

如果 SDK 安装在本地 `.dotnet-sdk` 目录中，请使用对应的可执行文件代替 `dotnet`（例如 Windows 上的 `.\.dotnet-sdk\dotnet.exe`）。

### 更新 README 截图

演示场景位于 [ReadmeScreenshotTests.cs](tests/Branches.Tests/Screenshots/ReadmeScreenshotTests.cs)。这些场景通过 Avalonia Headless 渲染应用窗口，使用固定的虚构姓名、历史记录和文件内容。

Linux / macOS：

```sh
BRANCHES_SCREENSHOT_DIR="$PWD/docs/screenshots" dotnet test tests/Branches.Tests/Branches.Tests.csproj --filter FullyQualifiedName~ReadmeScreenshotTests
```

PowerShell：

```powershell
$env:BRANCHES_SCREENSHOT_DIR = Join-Path $PWD 'docs/screenshots'
dotnet test tests/Branches.Tests/Branches.Tests.csproj --filter FullyQualifiedName~ReadmeScreenshotTests
Remove-Item Env:BRANCHES_SCREENSHOT_DIR
```

截图保存到 `docs/screenshots/readme/`。未设置 `BRANCHES_SCREENSHOT_DIR` 时，场景不会生成文件。

### 构建软件包

脚本在 PowerShell 7 中运行；打包压缩文件需要 Python 3。

```powershell
./scripts/publish.ps1                     # 所有目标平台
./scripts/publish.ps1 -Runtime linux-x64   # 单个平台
```

软件包保存到 `artifacts/`。构建产物包含运行时，并使用 ReadyToRun。构建 Windows 安装程序需要 Inno Setup 6；可通过 `ISCC` 变量指定 `ISCC.exe` 的路径。AppImage 通过 `scripts/package-appimage.sh` 脚本单独构建，需要安装 `appimagetool`。CI 会自动生成安装程序和 AppImage，并在 macOS 运行器上为 macOS 软件包添加 ad-hoc 签名。

### 界面翻译

界面词典位于 `src/Branches.App/Localization/Locales/`：`ru`、`en`、`de`、`es`、`zh`。代码中使用 `L.T(...)`、`L.Plural(...)`，标记中使用 `{l:T ...}`。

新增文本必须添加到全部五个词典中，并保持键名和占位符一致。复数形式使用 `_one`、`_few`、`_many`、`_other` 后缀。`TranslationTableTests` 会检查词典的完整性、占位符，以及代码中是否直接包含俄语文本。

### 文档

`README.md` 是主要的英文文档；`README.ru.md`、`README.de.md`、`README.es.md` 和 `README.zh-CN.md` 提供完整译文。功能、安装或构建说明发生变化时，请同步更新全部五份 README。所有语言版本共用 `docs/screenshots/readme` 中的英文界面截图。

### 性能测试

生成器会创建一个独立的测试仓库。以下 PowerShell 示例生成 100,000 个提交和 1,000 个分支：

```powershell
python scripts/make-perf-repo.py "$env:TEMP/branches-perf/repo" 100000 1000
$env:BRANCHES_PERF_REPO = "$env:TEMP/branches-perf/repo"
dotnet test Branches.sln --filter PerformanceTests --logger 'console;verbosity=detailed'
```

未设置 `BRANCHES_PERF_REPO` 时，性能测试场景不会运行。从 Windows 运行 Linux 测试可使用 `wsl -d Ubuntu -- bash scripts/test-linux.sh`；WSL 内需要安装 .NET 10 SDK。

## 发布版本

1. 修改 `src/Branches.App/Branches.App.csproj` 中的 `Version`。
2. 提交更改并推送到 `main`。
3. 创建并推送与应用版本一致的标签：

```sh
git tag -a v1.0.0 -m "Branches 1.0.0"
git push origin v1.0.0
```

将 `1.0.0` 替换为要发布的版本。[GitHub Actions](.github/workflows/ci.yml) 会检查标签与版本是否一致，在 Windows、Linux 和 macOS 上运行测试，构建六个软件包，并发布包含更改说明和 `SHA256SUMS.txt` 的版本。如果测试或任一构建失败，则不会发布该版本。

带后缀的标签（例如 `v1.1.0-beta.1`）会创建预发布版本；`Version` 中也必须包含相应后缀。推送到 `main` 和创建 pull request 会触发检查，但不会发布版本。也可通过 Actions → CI → Run workflow 手动运行。

## 设置与诊断

设置保存在系统 `LocalApplicationData` 目录下的 `Branches/settings.json` 中，错误日志保存在同一目录下的 `Branches/log.txt` 中：

在 Windows 上，该目录为 `%LOCALAPPDATA%\Branches`；在 Linux 上，通常为 `~/.local/share/Branches`（或通过 `XDG_DATA_HOME` 指定的目录）。可从应用的设置窗口打开设置文件。

更多资料：[设计系统](docs/design/design-system.md)。
