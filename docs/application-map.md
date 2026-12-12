# Как устроен Branches

Карта по исходникам на 12 декабря 2026 года. Стрелки показывают основные вызовы и передачу данных между разделами. Один пользовательский сценарий может пройти через несколько веток графа.

```mermaid
flowchart TD
    Start["Program → SingleInstance → App"] --> Window["MainWindow"]
    Window --> Main["MainWindowViewModel"]
    Window --> Notes["Заметки и ревью → QuestionHistoryStore"]
    Main --> Settings["Настройки → JsonSettingsService"]
    Main --> Terminal["Терминал → TerminalLaunchResolver → TerminalPaneView"]
    Main --> IDE["Открыть в IDE → EditorService → IdeLauncher"]
    Main --> Project["Проект → ProjectRepositoryLoader"]
    Project --> Members["Репозитории проекта"]
    Members --> Branches["Ветки и синхронизация"]
    Members --> Log["История → детали коммита"]
    Members --> Changes["Коммит, Stash и Shelf"]
    Members --> Files["Файлы → ProjectFilesService"]
    Branches --> Compare["Сравнение"]
    Branches --> Ops["Операции над репозиториями"]
    Changes --> Ops
    Log --> Ops
    Ops --> Git["GitService"]
    Log --> Git
    Compare --> Git
    Changes --> Git
    Git --> Runner["NativeGitRunner или WslGitRunner → ProcessRunner"]
    Log --> Preview["Просмотр файла и diff"]
    Compare --> Preview
    Changes --> Preview
    Files --> Preview
    Preview -->|"Правка рабочей копии"| Save["WorkingFileEdit → WorkingTreeFile"]
    Ops -->|"Обновление после операции"| Refresh["Обновление состояния проекта"]
    Watch["RepositoryWatcher → ProjectRefreshQueue"] --> Refresh
    Refresh --> Members
```

## Где искать поведение

[Program](../src/Branches.App/Program.cs) проверяет единственность экземпляра. [App](../src/Branches.App/App.axaml.cs) создаёт сервисы, главное окно и историю заметок, подключает трей Windows и меню macOS. [MainWindow](../src/Branches.App/Views/MainWindow.axaml.cs) работает с окнами и вводом. [MainWindowViewModel](../src/Branches.App/ViewModels/MainWindowViewModel.cs) связывает состояние проекта с командами. Файлы с суффиксами у этих классов и у GitService — части одного класса C#.

| Раздел | Путь от действия к результату |
|---|---|
| Проекты и репозитории | [ProjectRepositoryLoader](../src/Branches.App/Services/ProjectRepositoryLoader.cs) вызывает ProjectDetector и загружает состояние Git. [Модель проекта](../src/Branches.App/ViewModels/MainWindowViewModel.Project.cs) обновляет состав проекта. RepositoryWatchSubscriptions передаёт события наблюдателей в очередь обновления. |
| Ветки, избранное, теги | [BranchTreeBuilder](../src/Branches.App/ViewModels/BranchTreeBuilder.cs) строит дерево. [Действия окна](../src/Branches.App/Views/MainWindow.BranchActions.cs) связывают выбор с диалогами и командами. Настройки избранного принадлежат главной модели. |
| Fetch, pull, push, групповые операции | [Команды](../src/Branches.App/ViewModels/MainWindowViewModel.Operations.cs) выбирают репозитории. GitOperationQueue упорядочивает операции, [ProjectOperationExecutor](../src/Branches.App/ViewModels/ProjectOperationExecutor.cs) выполняет действие по участникам проекта. Результаты попадают в уведомления. [PushDialog](../src/Branches.App/Views/PushDialog.axaml.cs) скрывает исходный список коммитов при смене сервера или ветки. |
| Checkout и reset | [Переключение](../src/Branches.App/Services/GitService.GuardedSwitch.cs) и [hard reset](../src/Branches.App/Services/GitService.HardReset.cs) проверяют применимость защищённого пути. При рекурсивной обработке [обход](../src/Branches.App/Services/GitService.RecursiveCheckout.cs) определяет участников, [SubmoduleConfig](../src/Branches.App/Services/GitService.SubmoduleConfig.cs) читает настройки и сопоставляет пути с именами. [Публикация](../src/Branches.App/Services/GitService.CheckoutWorktree.cs) переносит подготовленные изменения. Часть конфигураций обрабатывает сам Git. |
| История и граф | [LogViewModel](../src/Branches.App/ViewModels/LogViewModel.cs) запрашивает страницы журнала. LogParser разбирает записи, Graph рассчитывает линии графа, MergedLog объединяет источники. [CommitDetailsViewModel](../src/Branches.App/ViewModels/CommitDetailsViewModel.cs) загружает выбранный коммит или диапазон. |
| Сравнение веток и ревизий | LoadCompareAsync запрашивает результат у GitService. [CompareViewModel](../src/Branches.App/ViewModels/CompareViewModel.cs) строит дерево из полученных файлов и вызывает переданную фабрику diff при выборе файла. |
| Коммит и частичное выделение | [CommitPanelViewModel](../src/Branches.App/ViewModels/CommitPanelViewModel.cs) хранит выбор файлов и блоков. CommitSelectionBuilder формирует выборку. [Команды изменений](../src/Branches.App/ViewModels/MainWindowViewModel.Changes.cs) передают её по репозиториям в [GitService](../src/Branches.App/Services/GitService.Changes.cs). |
| Merge и конфликты | [Merge](../src/Branches.App/Services/GitService.Merge.cs) ведёт операцию целиком. [MergeViewModel](../src/Branches.App/ViewModels/MergeViewModel.cs) ведёт черновик разрешения конфликта. [MergeConflict](../src/Branches.App/Services/GitService.MergeConflict.cs) проверяет состояние файла и индекса при применении решения. |
| Rebase и переписывание истории | [Команды истории](../src/Branches.App/ViewModels/MainWindowViewModel.History.cs) и InteractiveRebaseViewModel собирают действия. [HistoryPlans](../src/Branches.App/Services/HistoryPlans.cs) и [History](../src/Branches.App/Services/GitService.History.cs) готовят план и выполняют операции Git. |
| Stash, Shelf и Smart Checkout | [Команды панели](../src/Branches.App/ViewModels/MainWindowViewModel.Stash.cs) вызывают [операции хранения](../src/Branches.App/Services/GitService.Stash.cs). Выборочный Stash останавливается при переименовании. [Панель](../src/Branches.App/ViewModels/StashPanelViewModel.cs) берёт новые неотслеживаемые файлы из третьего родителя Stash. Shelf хранит выбранные изменения и метаданные. [Smart Checkout](../src/Branches.App/Services/GitService.SmartCheckout.cs) использует снимок для переноса локальных правок. |
| Файлы и поиск | [ProjectFilesViewModel](../src/Branches.App/ViewModels/ProjectFilesViewModel.cs) загружает дерево по мере раскрытия. ProjectFileSearch ищет имена. [ProjectFilesService](../src/Branches.App/Services/ProjectFilesService.cs) читает рабочие файлы. Для исторической версии содержимое предоставляет GitService. |
| Diff, просмотр, blame и изображения | [FilePreviewWindows](../src/Branches.App/Views/FilePreviewWindows.cs) управляет окнами. DiffViewModel и DiffRowBuilder готовят строки, SyntaxHighlighter и IntraLineDiff отвечают за подсветку. [Аннотации](../src/Branches.App/ViewModels/FileViewViewModel.Blame.cs) загружают авторство строк. ImagePreviewService декодирует изображения. |
| Редактор и автосохранение | [Files](../src/Branches.App/ViewModels/FileViewViewModel.Editing.cs) и [Diff](../src/Branches.App/ViewModels/DiffViewModel.Editing.cs) передают текст в [WorkingFileEdit.SaveAsync](../src/Branches.App/Services/WorkingFileEdit.cs). WorkingTreeFile проверяет исходный файл и заменяет его. UnixAutosaveRecovery ведёт восстановление на Unix. Изменение рабочей копии само по себе не добавляет файл в индекс. |
| Заметки и ревью | [QuestionsPanel](../src/Branches.App/Views/QuestionsPanel.axaml) позволяет начать с текста и добавлять код в тот же список. [Группировка](../src/Branches.App/ViewModels/QuestionHistoryViewModel.Groups.cs) объединяет списки по корню проекта и показывает пять последних в каждой папке. [QuestionHistoryViewModel](../src/Branches.App/ViewModels/QuestionListViewModel.cs) управляет списками. [Хранилище](../src/Branches.App/Services/QuestionHistoryStore.cs) пишет JSON в каталог questions рядом с настройками. Перед записью и удалением проверяет версию под блокировкой. При ошибке сохранения [окно](../src/Branches.App/Views/MainWindow.Files.cs) предлагает отменить выход или отбросить правки. |
| Терминал | [TerminalPanelViewModel](../src/Branches.App/ViewModels/TerminalPanelViewModel.cs) управляет вкладками и разделением панелей. TerminalProfileDetector находит оболочки, TerminalLaunchResolver выбирает команду и каталог. [TerminalPaneView](../src/Branches.App/Views/TerminalPaneView.cs) управляет терминальным контролом. |
| Внешняя IDE | [EditorService](../src/Branches.App/Ide/EditorService.cs) выбирает IDE с учётом репозитория. IdeCommandBuilder собирает аргументы для каталога или файла и строки. IdeLauncher запускает процесс. |
| Настройки и оформление | [SettingsViewModel](../src/Branches.App/ViewModels/SettingsViewModel.cs) редактирует параметры. [JsonSettingsService](../src/Branches.App/Services/JsonSettingsService.cs) загружает и сохраняет их. ThemeService применяет ресурсы из Styles, KeyBindingMap связывает команды с клавишами, Localization содержит переводы и правила выбора форм. |
| Git, WSL и ошибки | [GitService](../src/Branches.App/Services/GitService.cs) выбирает исполнителя по RepositoryLocation. WslHealth отслеживает доступность WSL. [ProcessRunner](../src/Branches.App/Git/ProcessRunner.cs) обслуживает процессы. GitErrorFormatter готовит сообщения об ошибках. |

## Общая логика разделов

Исходная проверка охватила 218 файлов C#, 40 файлов AXAML и один файл C в `src/Branches.App`, включая SubmoduleConfig. Сравнивались фрагменты от шести содержательных строк, похожие блоки от десяти строк после замены идентификаторов и последовательности от 65 лексических элементов C# без учёта переноса строк. У совпадений проверяли вызывающий код и последствия для пользователя. Эти способы могут пропустить короткие фрагменты и разные реализации одной идеи.

| Сценарий | Общая реализация | Какие различия сохранены |
|---|---|---|
| Выбор файлов в Commit и Shelf | [GroupFileChanges](../src/Branches.App/ViewModels/MainWindowViewModel.Changes.cs#L189) пропускает строки разделов, группирует файлы по репозиторию и находит участника проекта. | После операции Commit обновляет свою панель, [Shelf](../src/Branches.App/ViewModels/MainWindowViewModel.Stash.cs#L64) обновляет обе панели. |
| Дерево в деталях коммита и сравнении веток | [ChangedFileTemplate](../src/Branches.App/Styles/ChangedFiles.axaml) показывает статус, имя, старый путь и счётчик файлов. | [Детали](../src/Branches.App/Views/CommitDetailsView.axaml) и [сравнение](../src/Branches.App/Views/CompareWindow.axaml) управляют выбором и открытием файла. В Commit есть флажки и статусы конфликтов, в Stash используется плоский список. |
| Текст из рабочей копии и ревизии | [FileContent.FromText](../src/Branches.App/Models/ChangeModels.cs#L74) делит текст по LF и убирает CR на концах строк. Один завершающий перевод строки не добавляет пустой ряд. | Источники самостоятельно проверяют размер и бинарные данные. [Редактор](../src/Branches.App/Services/WorkingTextLines.cs) отдельно поддерживает одиночный CR как разделитель. |
| Проверка перед записью | [MatchesOriginal](../src/Branches.App/Services/GitService.CheckoutWorktree.cs#L20) сравнивает число, порядок, пути, содержимое, атрибуты и режим записей. | Вызывающий код отдельно проверяет написание пути, включая [переименование только по регистру](../src/Branches.App/Services/GitService.WorktreePublication.cs#L133). |
| Очистка после создания Shelf и Smart Checkout | [CleanupShelfCreationAsync](../src/Branches.App/Services/GitService.Stash.cs#L281) освобождает блокировку индекса, удаляет ссылку на неопубликованный снимок и очищает временный каталог. | Операция сама определяет момент публикации. После него при отмене сохраняются снимок и ссылка на него. |
| Временные каталоги Git | [OperationScratchPaths](../src/Branches.App/Services/GitService.WorktreePublication.cs#L8) формирует два пути для одного каталога, доступного приложению и Git. [PrivateWorktreePaths](../src/Branches.App/Services/GitService.WorktreePublication.cs#L11) задаёт пути к временной рабочей копии и индексу. | Для WSL представления пути могут различаться. Checkout, reset, merge и Shelf сами управляют индексом, блокировками и сроком хранения резервных копий. |
| Расширенные атрибуты Unix | [SplitAttributeNames](../src/Branches.App/Services/WorkingTreeFile.cs#L19) сохраняет исходные байты и завершающий ноль каждого имени. | [Linux](../src/Branches.App/Services/LinuxFileAttributes.cs) и [macOS](../src/Branches.App/Services/MacFileMetadata.cs) по-разному читают метаданные и обрабатывают ошибки ОС. |
| Merge и rebase | [MergeOrRebaseTargets](../src/Branches.App/ViewModels/MainWindowViewModel.Operations.cs#L149) исключает текущую ветку и репозитории без коммитов. | Команды, режимы слияния и сообщения о результате остаются у своих обработчиков. |
| Стили кода и номеров строк | [CodeText.axaml](../src/Branches.App/Styles/CodeText.axaml) подключается локально в [Diff](../src/Branches.App/Views/DiffWindow.axaml) и [Files](../src/Branches.App/Views/FileContentView.axaml). | Подсветка изменений, поля аннотаций и размеры ячеек задаются каждым представлением. |
| Выбор ревизии и создание тега | [DialogValidation.AcceptAsync](../src/Branches.App/Views/DialogValidation.cs) убирает внешние пробелы, блокирует кнопку на время проверки и игнорирует результат для устаревшего ввода. | [Тег](../src/Branches.App/Views/TagDialog.axaml.cs) возвращает фокус на имя при ошибке и принимает сообщение. [Ревизия](../src/Branches.App/Views/RevisionInputDialog.axaml.cs) возвращает строку. |

### Что оставить раздельным

- **Сохранение в Files и Diff.** Files возвращает текущую задачу сохранения повторному вызывающему коду. Diff дожидается её завершения и повторно проверяет черновик. Запись на диск уже общая. При объединении этих двух политик можно пропустить последнюю правку.
- **Состояния загрузки панелей.** Одинаковые свойства IsLoading, Error и HasError в Commit, Merge и дереве проекта не задают общий жизненный цикл запросов. Общий базовый класс усложнил бы их независимое изменение.
- **Редкие режимы Git.** Сохраняем существующие проверки и ограничения. Для расширения поддержки нужен конкретный сценарий и оценка последствий. В [журнале аудита](refactoring-audit.md#open-audit-backlog) отдельно описана воспроизведённая потеря параллельной записи при добавлении активного подмодуля.

### Что изменилось при разборе

В исходной ревизии `81cfcb8` обход подмодулей сам собирал команды чтения конфигурации и разбирал записи из файла и объектов Git. Теперь он выбирает одно из трёх правил сопоставления имён, а SubmoduleConfig читает данные для текущего репозитория. Порядок проверок и выбор штатного Git при неподдерживаемом случае сохранены. Размер GitService.RecursiveCheckout.cs уменьшился с 790 до 731 строки. Вместе с новым файлом получилось 816 строк.

После изменений повторный поиск в 219 файлах C# не нашёл одинаковых последовательностей от 65 лексических элементов. В разметке остались похожие фрагменты, например значки статусов в разных типах строк.

Для выбора регрессионных проверок см. [каталог тестов](test-inventory.md) и [команды запуска](testing.md).
