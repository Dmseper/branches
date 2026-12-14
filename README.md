# Branches

**English** · [Русский](README.ru.md) · [Deutsch](README.de.md) · [Español](README.es.md) · [简体中文](README.zh-CN.md)

Branches is a desktop Git client for working across repositories. Open a project folder once, follow a change through the commit graph and review the code without leaving the window.

**[Download for Windows, macOS or Linux](https://github.com/Dmseper/branches/releases)**

![Branch tree, history and five files in the selected Northstar Shop commit](docs/screenshots/readme/main.png)

## Follow a change

Add a repository or its parent folder. In a project with several repositories, use the shared history and filter it by repository, branch, author, date or file path.

In the fictional Northstar Shop project above, `main` is two commits ahead of `origin/main`. Select the top commit and open `ProductFilter.cs` in the file tree on the right. For a merge, choose the parent you want to compare against.

When you switch projects, Branches fetches from configured remotes. The number next to **Update** shows incoming commits across current branches. Select **Update** when you want to bring those changes into your working copies.

## Manage project files

In **Files**, use **+** to create a file or folder. In the tree, press `F2` to rename or `Delete` to move an item to the Trash after confirmation. On Linux, this requires `gio`. The tree and search include ignored `.env` and `.env.*` files.

Drag an item onto a folder or use `Ctrl+X` and `Ctrl+V` to move it within the project. Check both paths before confirming. To copy instead, hold `Ctrl` while dragging (`Option` on macOS).

## Notes and Review

The new filter checks both price limits. What if the minimum exceeds the maximum? Select lines 13–14 and add them to Notes. The excerpt keeps the path, revision and line numbers. Copy the list as Markdown or save it for a review.

![Two versions of ProductFilter.cs with a note on the price range](docs/screenshots/readme/diff.png)

Switch between split and unified diffs, show whitespace or expand the entire file. You can also compare images. Edits to working files save automatically after a short pause.

Start a list with **+** in **Notes and Review**. Write a project reminder, then attach a code excerpt or use **Add text** to continue. Lists stay together under their original project. Expand a folder to see the five most recent lists, then choose **Show more**. Older lists without a project can be assigned from their menu.

![Two project folders and one list containing code and a free-text note](docs/screenshots/readme/notes.png)

## Prepare a commit

Open Commit with `Ctrl+K`. Select files or individual hunks. Here the shipping fix and its test go together, while `shipping.md` stays in the working tree. Commit locally or choose Commit and Push.

![Three files selected for the shipping fix, with shipping.md left out](docs/screenshots/readme/commit.png)

To switch tasks, save changes with Stash or Shelf. For a rename, use Stash All or Shelf. Resolve conflicts in the three-way editor and continue the operation. For a project-wide update, check the result for each repository.

## Installation

Install Git and make sure `git --version` works. The packages include .NET. Configure remote access in Git before using Fetch or Push. For WSL repositories, install Git inside the distribution.

| Platform | Package and first launch |
| --- | --- |
| Windows x64 | Run `Branches-win-x64-setup.exe` or extract `Branches-win-x64-portable.zip` and open `Branches.exe`. |
| Linux x64 | Extract `Branches-linux-x64.tar.gz` and run `Branches/Branches.App`. Alternatively, run `chmod +x Branches-x86_64.AppImage` and open the AppImage. |
| macOS | Choose `Branches-macos-arm64.zip` for Apple silicon or `Branches-macos-x64.zip` for Intel. See the [first-launch guide](packaging/macos/README-macOS.txt). |

Linux needs `libice6` and `libsm6` on Debian and Ubuntu. Run `Branches/install.sh` from the extracted archive to add a desktop menu entry.

## Shortcuts

| Search | Update | Push | Terminal |
| --- | --- | --- | --- |
| `Ctrl+F` | `Ctrl+T` | `Ctrl+Shift+K` | `Alt+F12` |

On macOS use `Cmd` in place of `Ctrl`. Configure shortcuts in `settings.json` under `KeyBindings`.

## Development

Use Git and the [.NET 10 SDK](global.json). Linux and WSL builds also need a C compiler with static linking support.

```sh
dotnet restore Branches.sln
dotnet run --project src/Branches.App/Branches.App.csproj
dotnet test Branches.sln --filter 'TestTier!=UiAudit'
```

[Tests](docs/testing.md) · [Application map (Russian)](docs/application-map.md) · [Screenshots, packaging and diagnostics](docs/maintenance.md)
