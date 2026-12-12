using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Branches.App.Localization;
using Branches.App.Models;
using Branches.App.Services;
using Branches.App.ViewModels;
using Branches.App.Views;

namespace Branches.Tests;

/// <summary>Reproducible README captures of the real UI, using fictional demo data only.</summary>
[Collection(nameof(LanguageCollection))]
[Trait("TestTier", "UiAudit")]
public sealed class ReadmeScreenshotTests
{
    private static readonly DateTimeOffset DemoDate = new(2026, 11, 12, 14, 30, 0, TimeSpan.Zero);
    private static string Hash(int id) => Convert.ToHexStringLower(
        System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes($"northstar-demo-{id}")));

    private static List<CommitInfo> History()
    {
        CommitInfo C(int id, string subject, string author, int[] parents, params CommitRef[] refs) =>
            new(Hash(id), parents.Select(Hash).ToArray(), author, "developer@example.invalid",
                DemoDate.AddMinutes(-id * 35), refs, subject);
        return
        [
            C(1, "feat: filter products by price and stock", "Alex Morgan", [2],
                new CommitRef(RefKind.Head, "HEAD"), new CommitRef(RefKind.LocalBranch, "main", true)),
            C(2, "test: cover search and filtering", "Maya Chen", [3]),
            C(3, "Merge branch 'feature/catalog-search'", "Alex Morgan", [5, 4],
                new CommitRef(RefKind.RemoteBranch, "origin/main")),
            C(4, "feat: add product search suggestions", "Maya Chen", [6],
                new CommitRef(RefKind.LocalBranch, "feature/catalog-search"), new CommitRef(RefKind.RemoteBranch, "origin/feature/catalog-search")),
            C(5, "fix: preserve cart after page reload", "Sam Rivera", [7]),
            C(6, "feat: add search input component", "Maya Chen", [7]),
            C(7, "Merge branch 'feature/product-cards'", "Alex Morgan", [9, 8]),
            C(8, "feat: responsive product cards", "Sam Rivera", [10],
                new CommitRef(RefKind.LocalBranch, "feature/product-cards")),
            C(9, "docs: document local development setup", "Alex Morgan", [10]),
            C(10, "chore: prepare release 1.2.0", "Maya Chen", [11], new CommitRef(RefKind.Tag, "v1.2.0")),
            C(11, "fix: format shipping costs", "Sam Rivera", [12], new CommitRef(RefKind.LocalBranch, "release/1.2")),
            C(12, "feat: add shipping method selection", "Alex Morgan", [13]),
            C(13, "test: cover checkout flow", "Maya Chen", [14]),
            C(14, "feat: add shopping cart page", "Sam Rivera", [15]),
            C(15, "chore: initialize Northstar Shop", "Alex Morgan", [])
        ];
    }

    private static IReadOnlyList<ChangedFile> Files =>
    [
        new(ChangeKind.Modified, "src/catalog/ProductFilter.cs"),
        new(ChangeKind.Added, "src/catalog/FilterOptions.cs"),
        new(ChangeKind.Modified, "src/catalog/ProductList.cs"),
        new(ChangeKind.Added, "tests/catalog/ProductFilterTests.cs"),
        new(ChangeKind.Modified, "docs/catalog.md")
    ];

    private static DiffDocument CatalogDiff() => new(false,
    [
        new("@@ -8,6 +8,11 @@ public sealed class ProductFilter", 8, 8,
        [
            new(DiffLineKind.Context, 8, 8, "    public IEnumerable<Product> Apply("),
            new(DiffLineKind.Removed, 9, null, "        IEnumerable<Product> products, string query)"),
            new(DiffLineKind.Added, null, 9, "        IEnumerable<Product> products, FilterOptions options)"),
            new(DiffLineKind.Context, 10, 10, "    {"),
            new(DiffLineKind.Removed, 11, null, "        return products.Where(p => p.Name.Contains(query));"),
            new(DiffLineKind.Added, null, 11, "        return products"),
            new(DiffLineKind.Added, null, 12, "            .Where(p => p.Name.Contains(options.Query))"),
            new(DiffLineKind.Added, null, 13, "            .Where(p => p.Price >= options.MinPrice)"),
            new(DiffLineKind.Added, null, 14, "            .Where(p => p.Price <= options.MaxPrice)"),
            new(DiffLineKind.Added, null, 15, "            .Where(p => !options.InStockOnly || p.InStock)"),
            new(DiffLineKind.Added, null, 16, "            .OrderBy(p => p.Name);"),
            new(DiffLineKind.Context, 12, 17, "    }"),
            new(DiffLineKind.Context, 13, 18, "}")
        ])
    ]);

    [AvaloniaFact]
    public async Task CaptureReadmeScenarios()
    {
        if (Environment.GetEnvironmentVariable("BRANCHES_SCREENSHOT_DIR") is null) return;
        var previousLanguage = L.Language;
        try
        {
            await CaptureAsync("en", "What happens when the minimum price exceeds the maximum?",
                "Review catalog filters", "Test both limits with the same price. Include products with no stock.", "Check the cart total", "Verify shipping rules");
            await CaptureAsync("ru", "Что произойдёт, если минимальная цена выше максимальной?",
                "Проверить фильтры каталога", "Проверить одинаковые границы цены. Добавить товары, которых нет в наличии.", "Сверить сумму корзины", "Проверить правила доставки");
            await CaptureAsync("de", "Was passiert, wenn der Mindestpreis über dem Höchstpreis liegt?",
                "Katalogfilter prüfen", "Gleiche Preisgrenzen testen. Auch ausverkaufte Produkte einbeziehen.", "Warenkorbsumme prüfen", "Versandregeln prüfen");
            await CaptureAsync("es", "¿Qué pasa si el precio mínimo supera al máximo?",
                "Revisar filtros del catálogo", "Probar límites de precio idénticos. Incluir productos agotados.", "Comprobar el total del carrito", "Revisar reglas de envío");
            await CaptureAsync("zh", "如果最低价高于最高价，会发生什么？",
                "检查商品筛选器", "测试最低价与最高价相同的情况。加入缺货商品。", "核对购物车总价", "检查配送规则");
        }
        finally
        {
            L.SetLanguage(previousLanguage);
            ThemeService.Apply(new AppearanceSettings { ReduceMotion = true });
        }
    }

    private static async Task CaptureAsync(string language, string question, string title, string note,
        string cart, string shipping)
    {
        var folder = language == "en" ? "readme" : Path.Combine("readme", language);
        L.SetLanguage(language);
        ThemeService.Apply(new AppearanceSettings { ReduceMotion = true });
        var repo = TestPaths.P(@"C:\Demo\northstar-shop");
        var commits = History();
        var git = new FakeGitService
        {
            LogCommits = commits,
            StateFor = path => new RepositoryState(path, "northstar-shop", "main", false, true,
            [
                new("main", BranchKind.Local, true, "origin/main", Ahead: 2),
                new("feature/catalog-search", BranchKind.Local, Upstream: "origin/feature/catalog-search"),
                new("feature/product-cards", BranchKind.Local),
                new("release/1.2", BranchKind.Local),
                new("origin/main", BranchKind.Remote),
                new("origin/feature/catalog-search", BranchKind.Remote),
                new("v1.2.0", BranchKind.Tag)
            ]),
            DetailsFor = (hash, parent) =>
            {
                var commit = commits.First(c => c.Hash == hash);
                return new(hash, commit.Parents, commit.Subject,
                    "Add price and availability filters.\nGroup filter settings in FilterOptions.\nCover filtering scenarios with tests.",
                    commit.Author, commit.Email, commit.AuthorDate,
                    commit.Author, commit.Email, commit.AuthorDate, Files, parent);
            },
            ContainingRefs = ["main"],
            DiffFor = _ => CatalogDiff(),
            WorkingChangesFor = _ =>
            [
                new("src/cart/CartSummary.cs", '.', 'M'),
                new("src/cart/ShippingCalculator.cs", '.', 'M'),
                new("tests/cart/ShippingCalculatorTests.cs", 'A', '.'),
                new("docs/shipping.md", '?', '?')
            ]
        };
        var settings = new AppSettings
        {
            Repositories = [repo], SelectedRepository = repo,
            Layout = new LayoutSettings { BranchesPanelWidth = 350, DetailsPanelWidth = 370 }
        };
        settings.Favorites[repo] = ["Local:main"];
        var vm = new MainWindowViewModel(git, new MemorySettingsService(settings));
        var history = new QuestionHistoryViewModel();
        var window = new MainWindow(vm, history) { Width = 1500, Height = 700 };
        try
        {
            window.Show();
            await vm.InitializeAsync();
            Assert.Equal(commits.Count, vm.Log.Rows.Count);
            Expand(vm.BranchTree);
            vm.Log.SelectedRow = vm.Log.Rows[0];
            await vm.Details.ShowAsync(repo, commits[0]);
            await SettleAsync(window);
            DesignSnapshots.Save(window, folder, "main.png");

            vm.ToggleLeftPanel(LeftPanelMode.Commit);
            await vm.CommitPanel.RefreshAsync();
            vm.CommitPanel.Message = "fix: calculate shipping for an empty cart";
            window.FindControl<Grid>("ContentGrid")!.ColumnDefinitions[1].Width = new GridLength(420);
            await SettleAsync(window);
            DesignSnapshots.Save(window, folder, "commit.png");

            var diff = new DiffViewModel(git, repo, new DiffRequest(Hash(1), Files[0]),
                $"{Hash(1)[..8]} · {commits[0].Subject}") { SideBySide = true };
            history.Add(new QuestionItem("", [], "") { Question = shipping }, true, TestPaths.P(@"C:\Demo\northstar-delivery"));
            history.Add(new QuestionItem("", [], "") { Question = cart }, true);
            var diffWindow = new DiffWindow(diff) { Questions = history, Width = 1560, Height = 436 };
            try
            {
                diffWindow.Show();
                for (var i = 0; i < 100 && diff.Document is null; i++) await Task.Delay(20);
                Assert.NotNull(diff.Document);
                var notes = diffWindow.FindControl<QuestionsPanel>("QuestionPreview")!;
                notes.Add(new QuestionItem("northstar-shop", [new QuestionLocation(Files[0].Path, Hash(1)[..8], "13–14")],
                    ".Where(p => p.Price >= options.MinPrice)\n.Where(p => p.Price <= options.MaxPrice)")
                    { Question = question }, createNew: true);
                history.Current!.Name = title;
                await SettleAsync(diffWindow);
                DesignSnapshots.Save(diffWindow, folder, "diff.png");
            }
            finally { diffWindow.Close(); }

            history.Add(new QuestionItem("", [], "") { Question = note }, false);
            vm.ToggleLeftPanel(LeftPanelMode.Questions);
            window.Width = 1100;
            window.Height = 560;
            await SettleAsync(window);
            DesignSnapshots.Save(window, folder, "notes.png");
        }
        finally
        {
            window.Close();
        }
    }

    private static void Expand(IEnumerable<BranchNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            node.IsExpanded = true;
            Expand(node.Children);
        }
    }

    private static async Task SettleAsync(Window window)
    {
        for (var i = 0; i < 8; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            await Task.Delay(25);
        }
    }
}
