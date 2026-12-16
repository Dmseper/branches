# Каталог тестов Branches

[Карта приложения и разбор дублирования](application-map.md) связывают разделы интерфейса с кодом и тестами.

Чтобы найти проверку, выберите область в таблице или найдите в файле имя команды, окна или метода. Ссылка на метод ведёт к его объявлению. Папка объединяет тесты одной функции на разных уровнях, от разбора данных до работы с Git или окном Avalonia.

## Что покрыто

| Область | Какие проверки здесь искать |
|---|---|
| [Репозитории и обновление состояния](#repositories) | Чтение HEAD и ссылок, наблюдение за файлами, очереди операций, отмена и ошибки Git. |
| [Ветки и синхронизация](#branches) | Выбор ветки и репозитория, обновление веток, pull и push, команды и уведомления об операциях. |
| [Checkout, reset и восстановление](#checkout) | Смена ветки с локальными правками, подмодули, sparse index, хуки, гонки записи и откат после прерывания. |
| [Коммиты и рабочие изменения](#commits) | Выбор файлов и блоков для коммита, сохранность индекса, операции над коммитами, чтение деталей и открытие файлов. |
| [История и граф](#history) | Разбор журнала, граф родителей, фильтры и постраничная загрузка, навигация и переписывание истории. |
| [Слияния, stash и shelf](#mergeandstash) | Конфликты, merge-редактор, autostash, применение и удаление сохранённых изменений, восстановление старых полок. |
| [Проекты и дерево файлов](#projects) | Поиск репозиториев проекта, дерево и поиск файлов, игнорируемые пути и операции над несколькими репозиториями. |
| [Diff и редактор](#diffandeditor) | Разбор изменений, подсветка, выделение текста, аннотации строк, ввод и автосохранение рабочей копии. |
| [Изображения](#images) | Чтение бинарных данных из Git, декодирование, сравнение версий, освобождение памяти и окно просмотра. |
| [Главное окно и заметки](#workspace) | Поиск и выделение в основном окне, переключение панелей, история вопросов и заметок по коду. |
| [Платформы, IDE и терминал](#platform) | Пути Windows, Linux и macOS, команды IDE, профили терминала и работа через WSL. |
| [Настройки и локализация](#settings) | Сохранение и миграция настроек, сочетания клавиш, перезапуск, словари и формы множественного числа. |
| [Дизайн и доступность интерфейса](#design) | Геометрия окон и меню, контраст, плотность, масштаб, фокус, иконки и правила использования токенов. |
| [Сценарии скриншотов](#screenshots) | Снимки главного окна, настроек IDE, операций, проектов, деталей коммита и иллюстраций для README. |
| [Производительность больших репозиториев](#performance) | Чтение ссылок и истории, глубокие страницы, поиск и переход к загруженному коммиту. |
| [Сквозные регрессии](#regressions) | Ошибки на стыках функций, включая обновление журнала, частичные коммиты, переносы строк и сохранность shelf. |
| [Тестовая инфраструктура](#support) | Очистка временных репозиториев, в том числе каталогов с символическими ссылками. |

## Что требует отдельной проверки

| Сценарий | Что уже проверяется | Где остаётся пробел |
|---|---|---|
| Установка и первый запуск из пакета | CI собирает установщик Windows, AppImage и пакеты macOS. | В CI нет шага установки, запуска установленного приложения и удаления на чистой системе. [Workflow](../.github/workflows/ci.yml) |
| Трей Windows и повторный запуск | Тест настроек проверяет сохранение и миграцию `CloseToTray`. | Действия через нативную иконку трея и возврат окна при запуске второго процесса требуют проверки на рабочем столе Windows. [Настройки](../tests/Branches.Tests/Settings/JsonSettingsServiceTests.cs) · [Обработчик трея](../src/Branches.App/App.axaml.cs) |
| Изменение внешнего вида | Headless-тесты проверяют геометрию, контраст и взаимодействия. Локальный запуск `python3 scripts/test-ui.py` проверяет наличие и сигнатуру 302 обязательных PNG. | Автоматического сравнения всей матрицы с эталонными изображениями нет. Визуальное изменение, которое сохраняет проверяемые размеры и контраст, может пройти. [Проверка артефактов](../scripts/check-ui-artifacts.py) |
| Реальная интеграция WSL | Есть тесты Git внутри дистрибутива, сетевых путей и выбора репозитория. | Локальный Linux-прогон пропускает сценарии Windows/WSL. Для их выполнения нужны Windows и доступный дистрибутив. [Условия запуска](../tests/Branches.Tests/Platform/WslTests.cs) |
| Нагрузка и внешние данные | Два нагрузочных теста читают репозиторий из `BRANCHES_PERF_REPO`. Для изображения и внешнего репозитория есть отдельные проверки. | Без большого репозитория нагрузочные тесты получают `Skipped`. Без `BRANCHES_IMAGE_BENCHMARK` или `BRANCHES_REAL_REPO` соответствующие методы завершаются досрочно и могут значиться как прошедшие. [Нагрузка](../tests/Branches.Tests/Performance/PerformanceTests.cs) · [Изображения](../tests/Branches.Tests/Images/ImagePerformanceTests.cs) · [Реальный репозиторий](../tests/Branches.Tests/Repositories/RealRepositoryTests.cs) |

## Как читать полный список

Числа взяты из двух запусков одной сборки Release на Linux. **Core** — случаи, выбранные фильтром `TestTier!=UiAudit`. **UiAudit** — дополнительные случаи полного запуска с `BRANCHES_SCREENSHOT_DIR`. **Пропуск** — сколько случаев из этих двух колонок раннер пометил как пропущенные в полном запуске. Это снимок одного окружения. Параметризованный тест может входить в оба набора. [Команды запуска](testing.md)

Чтобы обновить таблицы после переноса или добавления тестов, сохраните отчёты обоих прогонов на одной версии исходников. [Команды обновления](testing.md#update-the-test-inventory)

<!-- generated test inventory -->

Срез на 2026-12-16. Методов — **1313**, файлов с тестами — **138**. Случаев в полном прогоне Linux — **2262**, из них Core — **1920**, UiAudit — **342**.

### Branches

Методов — 135, случаев Core — 162, UiAudit — 0. [Папка с тестами](../tests/Branches.Tests/Branches)

| Класс | Метод | Core | UiAudit | Пропуск |
|---|---|---:|---:|---:|
| BranchRepositoryPickerTests | [NewBranchCreatesInTheCheckedRepositoryWhenBothFoldersHaveTheSameName](../tests/Branches.Tests/Branches/BranchRepositoryPickerTests.cs#L20) | 3 | — | — |
| BranchRepositoryPickerTests | [LargeRepositoryPickersKeepSelectionAndReachLastDirectory](../tests/Branches.Tests/Branches/BranchRepositoryPickerTests.cs#L91) | 1 | — | — |
| BranchUpdateIntegrationTests | [InactiveBranch_FastForwardsWithoutSwitchingOrTouchingDirtyFiles](../tests/Branches.Tests/Branches/BranchUpdateIntegrationTests.cs#L27) | 1 | — | — |
| BranchUpdateIntegrationTests | [DivergedBranch_IsRejectedWithoutLosingLocalCommits](../tests/Branches.Tests/Branches/BranchUpdateIntegrationTests.cs#L39) | 1 | — | — |
| BranchUpdateIntegrationTests | [BranchAheadOfUpstream_KeepsLocalCommits](../tests/Branches.Tests/Branches/BranchUpdateIntegrationTests.cs#L51) | 1 | — | — |
| BranchUpdateIntegrationTests | [CheckedOutBranch_IsRejected](../tests/Branches.Tests/Branches/BranchUpdateIntegrationTests.cs#L66) | 2 | — | — |
| BranchWidgetBuilderTests | [Project_ShowsActionsRepositoriesCommonAndPerRepositoryBranches](../tests/Branches.Tests/Branches/BranchWidgetTests.cs#L76) | 1 | — | — |
| BranchWidgetBuilderTests | [CommonBranch_KeepsAllRepositories_AndCurrentBranchUsesTheRepositoryColour](../tests/Branches.Tests/Branches/BranchWidgetTests.cs#L99) | 1 | — | — |
| BranchWidgetBuilderTests | [SingleRepository_HasRecentLocalRemoteGroupedByRemote_AndCollapsedTags](../tests/Branches.Tests/Branches/BranchWidgetTests.cs#L115) | 1 | — | — |
| BranchWidgetBuilderTests | [Search_FiltersBranchesActionsAndRepositories_AndExpandsCollapsedSections](../tests/Branches.Tests/Branches/BranchWidgetTests.cs#L133) | 1 | — | — |
| BranchWidgetBuilderTests | [CollapsedSection_HidesItsRows_AndFolderCanBeCollapsedSeparately](../tests/Branches.Tests/Branches/BranchWidgetTests.cs#L149) | 1 | — | — |
| BranchWidgetBuilderTests | [RepositorySubmenu_ActsOnThatRepository](../tests/Branches.Tests/Branches/BranchWidgetTests.cs#L161) | 1 | — | — |
| BranchWidgetBuilderTests | [Favorites_GetAStarAndComeFirstAfterTheCurrent](../tests/Branches.Tests/Branches/BranchWidgetTests.cs#L173) | 1 | — | — |
| BranchWidgetBuilderTests | [NoSeparatorsAtTheEdgesOrTwiceInARow](../tests/Branches.Tests/Branches/BranchWidgetTests.cs#L183) | 1 | — | — |
| BranchWidgetUiTests | [RepositoryBranchesScrollWithinTheirOwnPanel](../tests/Branches.Tests/Branches/BranchWidgetTests.cs#L196) | 2 | — | — |
| BranchWidgetUiTests | [RepositoryRowsShowCompleteBranchNamesAlongsideUpstreamDetails](../tests/Branches.Tests/Branches/BranchWidgetTests.cs#L233) | 1 | — | — |
| BranchWidgetUiTests | [NestedLevelsRemainReachableInsideANarrowPopup](../tests/Branches.Tests/Branches/BranchWidgetTests.cs#L256) | 1 | — | — |
| BranchWidgetUiTests | [ArrowsSkipSeparators_AndEnterRunsTheAction](../tests/Branches.Tests/Branches/BranchWidgetTests.cs#L341) | 1 | — | — |
| BranchWidgetUiTests | [TypingBurst_DelaysFiltering_AndClearCancelsPendingQuery](../tests/Branches.Tests/Branches/BranchWidgetTests.cs#L357) | 1 | — | — |
| BranchWidgetUiTests | [Typing_FiltersAndPreselectsTheFirstBranch_EnterChecksItOut](../tests/Branches.Tests/Branches/BranchWidgetTests.cs#L389) | 1 | — | — |
| BranchWidgetUiTests | [EnterBeforeSearchDelay_ChecksOutTheLatestMatchingBranch](../tests/Branches.Tests/Branches/BranchWidgetTests.cs#L403) | 1 | — | — |
| BranchWidgetUiTests | [RightOpensTheRepositorySubmenu_LeftAndEscapeGoBack_EscapeAgainCloses](../tests/Branches.Tests/Branches/BranchWidgetTests.cs#L414) | 1 | — | — |
| BranchWidgetUiTests | [BranchSubmenu_ListsActions_AndRunsTheChosenOne](../tests/Branches.Tests/Branches/BranchWidgetTests.cs#L438) | 1 | — | — |
| BranchWidgetUiTests | [EnterOnASection_CollapsesIt](../tests/Branches.Tests/Branches/BranchWidgetTests.cs#L456) | 1 | — | — |
| DialogUiTests | [EditedTagRequiresValidationOfTheCurrentName](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L48) | 1 | — | — |
| DialogUiTests | [ChoiceDialog_ReturnsTheClickedButton_AndCancelIsMinusOne](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L70) | 1 | — | — |
| DialogUiTests | [ChoiceDialog_ClosedWithoutAChoice_IsACancel_NotTheFirstButton](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L94) | 1 | — | — |
| DialogUiTests | [ChoiceDialog_ShowsDetailsOnlyWhenGiven](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L111) | 1 | — | — |
| DialogUiTests | [PushDialog_BranchWithUpstream_PushesThereWithoutSetUpstream](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L121) | 1 | — | — |
| DialogUiTests | [PushDialog_NewBranch_DefaultsToOriginAndSetUpstream_AndValidatesTheName](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L139) | 1 | — | — |
| DialogUiTests | [PushDialog_ForceShowsAWarning_AndNoRemotesDisablePush](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L181) | 1 | — | — |
| DialogUiTests | [TagDialog_ValidatesName_AndBlankMessageMeansLightweightTag](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L196) | 1 | — | — |
| DialogUiTests | [TagDialog_MessageIsTrimmed](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L221) | 1 | — | — |
| DialogUiTests | [RevisionFilesWindow_FiltersAndCounts](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L236) | 1 | — | — |
| DialogUiTests | [CompareWindow_WithoutCommits_GivesFilesTheWholeWindow](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L254) | 1 | — | — |
| DialogUiTests | [CompareViewModel_FlatToggleRebuildsFiles_AndTitlesShowCounts](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L278) | 1 | — | — |
| DialogUiTests | [RevisionIgnoresAnAnswerForEarlierInput](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L295) | 2 | — | — |
| DialogUiTests | [RevisionDialogRetriesAfterValidationAndReturnsTrimmedInput](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L316) | 1 | — | — |
| DialogUiTests | [CompareWindowShowsTheOldPathOfARenamedFileAfterScrolling](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L345) | 1 | — | — |
| MainWindowOperationsUiTests | [BranchMenu_OtherLocalBranch_OffersMergeRebaseAndPush_WithNames](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L410) | 1 | — | — |
| MainWindowOperationsUiTests | [BranchMenu_CurrentBranch_HasPullFromUpstreamButNoMergeIntoItself](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L429) | 1 | — | — |
| MainWindowOperationsUiTests | [BranchMenu_RemoteBranch_OffersPullAndServerDelete](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L444) | 1 | — | — |
| MainWindowOperationsUiTests | [BranchMenu_DuringAnOperation_BlocksHistoryChanges](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L458) | 1 | — | — |
| MainWindowOperationsUiTests | [BranchMenu_LabelsAndSeparatorsHaveTheSameLeftEdge](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L474) | 1 | — | — |
| MainWindowOperationsUiTests | [CommitClick_LoadsTheChangedFilesInTheRightPanel](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L492) | 1 | — | — |
| MainWindowOperationsUiTests | [BranchMenu_UpdateTargetsSelectedBranch_InBothMenus](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L511) | 1 | — | — |
| MainWindowOperationsUiTests | [CommitMenu_SingleAndMultipleSelection](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L523) | 1 | — | — |
| MainWindowOperationsUiTests | [CommitMenu_RootCommitHasNoParent_AndOperationBlocksHistoryActions](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L546) | 1 | — | — |
| MainWindowOperationsUiTests | [NarrowWindow_ShrinksSidePanels_SoTheLogStaysReadable](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L565) | 1 | — | — |
| MainWindowOperationsUiTests | [WideWindow_UsesTheSavedPanelWidths](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L580) | 1 | — | — |
| MainWindowOperationsUiTests | [EveryButton_HasANameForScreenReaders](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L591) | 1 | — | — |
| MainWindowOperationsUiTests | [ConfiguredShortcut_RunsItsCommand_AndHintsShowIt](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L604) | 1 | — | — |
| MainWindowOperationsUiTests | [UpdateShortcut_RunsUpdate](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L619) | 1 | — | — |
| MainWindowOperationsUiTests | [F5_RefreshesEvenFromTheSearchBox_ButPlainKeysStillType](../tests/Branches.Tests/Branches/OperationsUiTests.cs#L628) | 1 | — | — |
| OperationNotificationUiTests | [GitResultsShowToastAndDismissedErrorsCanBeExpandedFromTheJournal](../tests/Branches.Tests/Branches/OperationNotificationUiTests.cs#L17) | 1 | — | — |
| OperationsFakeViewModelTests | [Update_FetchesThenPullsWithTheConfiguredMode](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L38) | 1 | — | — |
| OperationsFakeViewModelTests | [Update_WithoutUpstream_OnlyFetches](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L52) | 1 | — | — |
| OperationsFakeViewModelTests | [PullFromRemoteBranch_SplitsRemoteAndBranch](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L70) | 1 | — | — |
| OperationsFakeViewModelTests | [PullFromCurrentUpstream_PassesNoRemote](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L82) | 1 | — | — |
| OperationsFakeViewModelTests | [Update_CanBeCancelled_AndStopsBeforePull](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L91) | 1 | — | — |
| OperationsFakeViewModelTests | [UpdateSelectedBranch_UsesOnlyThatBranch](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L112) | 2 | — | — |
| OperationsFakeViewModelTests | [UpdateSelectedBranch_UpstreamGoneAfterFetch_DoesNotChangeBranch](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L124) | 1 | — | — |
| OperationsFakeViewModelTests | [MergeStoppedOnConflicts_ShowsBannerWithFiles_InsteadOfAnError](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L141) | 1 | — | — |
| OperationsFakeViewModelTests | [Banner_DescribesTheOperation_AndOffersSkipWhereGitHasIt](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L187) | 4 | — | — |
| OperationsFakeViewModelTests | [FailedOperation_ShowsError_AndStillRereadsTheRepository](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L203) | 1 | — | — |
| OperationsFakeViewModelTests | [SwitchingRepository_ClearsTheBanner](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L216) | 1 | — | — |
| OperationsFakeViewModelTests | [LocalChanges_SmartCheckout_ArchivesSwitchesAndRestores](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L235) | 1 | — | — |
| OperationsFakeViewModelTests | [LocalChanges_ForceCheckout_DiscardsWithoutStash](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L256) | 1 | — | — |
| OperationsFakeViewModelTests | [LocalChanges_Cancel_LeavesEverythingAlone](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L269) | 1 | — | — |
| OperationsFakeViewModelTests | [SmartCheckout_WhenTheSecondSwitchFails_PutsChangesBack](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L284) | 1 | — | — |
| OperationsFakeViewModelTests | [SmartCheckout_ReportsBothGitErrorsWhenRollbackFails](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L299) | 1 | — | — |
| OperationsFakeViewModelTests | [SmartCheckout_ConflictOnRestore_IsReportedAndKeepsTheShelf](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L320) | 1 | — | — |
| OperationsFakeViewModelTests | [SmartCheckout_WithNothingToArchive_DoesNotRestore](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L335) | 1 | — | — |
| OperationsFakeViewModelTests | [CheckoutAndRebase_DoesNotRebaseWhenSmartCheckoutLeavesConflicts](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L348) | 1 | — | — |
| OperationsFakeViewModelTests | [CheckoutAndRebase_SwitchesThenRebasesOntoThePreviousBranch](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L363) | 1 | — | — |
| OperationsFakeViewModelTests | [DeleteUnmerged_AsksWithCommits_ThenForceDeletes_OrStops](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L377) | 1 | — | — |
| OperationsFakeViewModelTests | [Push_PassesTheRequest_AndReportsWhereItWent](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L414) | 1 | — | — |
| OperationsFakeViewModelTests | [DeleteRemoteBranch_CallsGitAndForgetsTheFavorite](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L426) | 1 | — | — |
| OperationsFakeViewModelTests | [Compare_UsesFriendlyNames_AndDiffsAgainstTheMergeBase](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L444) | 1 | — | — |
| OperationsFakeViewModelTests | [WorkingTreeComparison_DiffsAgainstTheWorkingCopy](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L464) | 1 | — | — |
| OperationsFakeViewModelTests | [CherryPick_GoesOldestFirst_Revert_NewestFirst](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L485) | 1 | — | — |
| OperationsFakeViewModelTests | [Merges_UseTheFirstParent_AndCannotBeMixedWithPlainCommits](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L499) | 1 | — | — |
| OperationsFakeViewModelTests | [ResetTagAndPatch_PassTheirArguments](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L513) | 1 | — | — |
| OperationsFakeViewModelTests | [CheckoutRevision_UsesTheSameLocalChangesChoice](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L531) | 1 | — | — |
| OperationsFakeViewModelTests | [RevisionFileView_OpensTheFileAtThatRevision](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L546) | 1 | — | — |
| OperationsFakeViewModelTests | [Welcome_ShowsOnlyAfterLoadingAndOnlyWithoutRepositories](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L559) | 1 | — | — |
| OperationsFakeViewModelTests | [KeyBindings_ComeFromSettings](../tests/Branches.Tests/Branches/OperationsFakeViewModelTests.cs#L575) | 1 | — | — |
| OperationsIntegrationTests | [MergeConflict_ThenResolveAndContinue](../tests/Branches.Tests/Branches/OperationsIntegrationTests.cs#L15) | 1 | — | — |
| OperationsIntegrationTests | [MergeConflict_Abort](../tests/Branches.Tests/Branches/OperationsIntegrationTests.cs#L35) | 1 | — | — |
| OperationsIntegrationTests | [RebaseConflict_SkipFinishes](../tests/Branches.Tests/Branches/OperationsIntegrationTests.cs#L46) | 1 | — | — |
| OperationsIntegrationTests | [Merge_DirtyFileOverwritten_IsAnErrorNotConflict](../tests/Branches.Tests/Branches/OperationsIntegrationTests.cs#L61) | 1 | — | — |
| OperationsIntegrationTests | [Squash_LeavesStagedChangesWithoutCommit](../tests/Branches.Tests/Branches/OperationsIntegrationTests.cs#L71) | 1 | — | — |
| OperationsIntegrationTests | [PushPullAndPreview_WithBareRemote](../tests/Branches.Tests/Branches/OperationsIntegrationTests.cs#L86) | 1 | — | — |
| OperationsIntegrationTests | [StashPushPop_AndConflictKeepsStash](../tests/Branches.Tests/Branches/OperationsIntegrationTests.cs#L131) | 1 | — | — |
| OperationsIntegrationTests | [Compare_WorkingTree_UnmergedAndForceDelete](../tests/Branches.Tests/Branches/OperationsIntegrationTests.cs#L148) | 1 | — | — |
| OperationsIntegrationTests | [ForceCheckout_DiscardsChanges](../tests/Branches.Tests/Branches/OperationsIntegrationTests.cs#L176) | 1 | — | — |
| OperationsIntegrationTests | [MergeMessages_UseShortNames_LikeGitItself](../tests/Branches.Tests/Branches/OperationsIntegrationTests.cs#L191) | 1 | — | — |
| OperationsViewModelTests | [MergeConflict_ShowsBanner_ThenResolveAndContinue](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L51) | 1 | — | — |
| OperationsViewModelTests | [RebaseConflict_AbortRestoresRepository](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L75) | 1 | — | — |
| OperationsViewModelTests | [Checkout_WithLocalChanges_SmartCheckoutCarriesChangesAcross](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L92) | 1 | — | — |
| OperationsViewModelTests | [SmartCheckout_ArchivesUntrackedOnlyWithoutAPatchSizeLimit](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L127) | 1 | — | — |
| OperationsViewModelTests | [SmartCheckout_RejectsAnUntrackedWriteThatNormalizesToTheSameGitBlob](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L150) | 1 | — | — |
| OperationsViewModelTests | [SmartCheckout_ArchivesTheUntrackedPathBeginningWithAByteOrderMark](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L177) | 1 | — | — |
| OperationsViewModelTests | [SmartCheckout_RestoresAStagedFileDirectoryTransition](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L196) | 2 | — | — |
| OperationsViewModelTests | [SmartCheckout_DoesNotRemoveAnIgnoredFileBlockingADirectoryTransition](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L235) | 1 | — | — |
| OperationsViewModelTests | [SmartCheckout_ArchivesAnUntrackedAncestorBeforeRestoringATrackedDirectory](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L263) | 2 | — | — |
| OperationsViewModelTests | [SmartCheckout_LeavesSubmoduleWorktreeAloneWhenArchivingAGitLink](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L293) | 2 | — | — |
| OperationsViewModelTests | [SmartCheckout_KeepsADirtySubmoduleThatObstructsARestoredFile](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L323) | 1 | — | — |
| OperationsViewModelTests | [SmartCheckout_RestoresTheTrackedSymlinkWithoutFollowingIt](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L347) | 1 | — | — |
| OperationsViewModelTests | [SmartCheckout_RestoresTheOriginalNameAfterACaseOnlyRename](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L370) | 1 | — | — |
| OperationsViewModelTests | [SmartCheckout_RetainsTheSnapshotWhenTheWorktreeChangesDuringCleanup](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L385) | 1 | — | — |
| OperationsViewModelTests | [SmartCheckout_RollsBackPublishedFilesWhenTheIndexCannotBeReplaced](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L411) | 2 | — | — |
| OperationsViewModelTests | [SmartCheckout_KeepsANewerTrackedDraftWrittenWhileGitPreparesTheCheckout](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L468) | 1 | — | — |
| OperationsViewModelTests | [SmartCheckout_RejectsThePreparedFilesIfHeadChangesToABranchAtTheSameCommit](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L503) | 1 | — | — |
| OperationsViewModelTests | [SmartCheckout_RunsCheckoutFiltersFromTheOriginalWorktree](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L528) | 2 | — | — |
| OperationsViewModelTests | [SmartCheckout_KeepsAnExplicitlyDisabledFilterDisabled](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L547) | 1 | — | — |
| OperationsViewModelTests | [SmartCheckout_UsesTheRestoredAttributesAndKeepsIgnoredLocalAttributes](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L564) | 1 | — | — |
| OperationsViewModelTests | [SmartCheckout_UsesArchivedAttributesForVerificationAndRemovesThemForCheckout](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L593) | 1 | — | — |
| OperationsViewModelTests | [SmartCheckout_DoesNotMaterializeAnIndexOnlyChangeOutsideTheSparseCheckout](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L614) | 1 | — | — |
| OperationsViewModelTests | [SmartCheckout_ProtectsPathsChangedAfterCheckingForObstructions](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L645) | 2 | — | — |
| OperationsViewModelTests | [SmartCheckout_RestoresItsOwnChangesAndKeepsTheLinkedWorktreesStash](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L679) | 3 | — | — |
| OperationsViewModelTests | [Checkout_WithLocalChanges_CancelLeavesEverythingAsItWas](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L762) | 1 | — | — |
| OperationsViewModelTests | [SafeCheckout_DoesNotOverwriteAnIgnoredFile](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L786) | 4 | — | — |
| OperationsViewModelTests | [SafeCheckout_PreservesAnExternalWriteWhilePreparingAnExistingBranch](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L811) | 2 | — | — |
| OperationsViewModelTests | [SafeCheckout_PublishesTargetIndexAndRunsPostCheckoutOnce](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L849) | 1 | — | — |
| OperationsViewModelTests | [SafeCheckout_RefusesABranchReservedByARebasingLinkedWorktree](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L882) | 1 | — | — |
| OperationsViewModelTests | [SafeCheckout_RefusesAnUnmergedIndexEvenWhenTheBranchesHaveTheSameTree](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L905) | 1 | — | — |
| OperationsViewModelTests | [SafeCheckout_RestoresFilesAndIndexWhenTheDestinationBranchMoves](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L926) | 1 | — | — |
| OperationsViewModelTests | [SafeCheckout_RespectsGitWhenAnAffectedWorkingFileIsAlreadyMissing](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L958) | 2 | — | — |
| OperationsViewModelTests | [SmartCheckout_RestoresTheDraftWhenAnIgnoredFileBlocksTheSwitch](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L982) | 1 | — | — |
| OperationsViewModelTests | [Delete_UnmergedBranch_AsksThenForceDeletes](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L1019) | 1 | — | — |
| OperationsViewModelTests | [Update_PullsFromUpstream_AndPushPublishesNewBranch](../tests/Branches.Tests/Branches/OperationsViewModelTests.cs#L1044) | 1 | — | — |
| PushVisibilityTests | [CommitPushIsVisibleOnlyForCurrentUnpublishedCommits](../tests/Branches.Tests/Branches/PushVisibilityTests.cs#L31) | 6 | — | — |
| PushVisibilityTests | [RealRemote_OnlyNewCommitsNeedPush_AndSuccessfulPushClearsTheFlag](../tests/Branches.Tests/Branches/PushVisibilityTests.cs#L54) | 1 | — | — |
| PushVisibilityTests | [RealRemote_PushFromSymlinkedRepositoryPublishesTheBranch](../tests/Branches.Tests/Branches/PushVisibilityTests.cs#L83) | 1 | — | — |

### Checkout

Методов — 89, случаев Core — 313, UiAudit — 0. [Папка с тестами](../tests/Branches.Tests/Checkout)

| Класс | Метод | Core | UiAudit | Пропуск |
|---|---|---:|---:|---:|
| CheckoutCrossVolumeHookTests | [CrossVolumeWorktreeKeepsPrivateOriginalsOutsideTheHookIndex](../tests/Branches.Tests/Checkout/CheckoutCrossVolumeHookTests.cs#L13) | 3 | — | — |
| CheckoutGitlinkPublicationTests | [CheckoutProtectsANewerWriteWhenTheRepositoryContainsAGitlink](../tests/Branches.Tests/Checkout/CheckoutGitlinkPublicationTests.cs#L15) | 3 | — | — |
| CheckoutGitlinkPublicationTests | [CheckoutChangesTheGitlinkAndPreservesTheInitializedSubmodule](../tests/Branches.Tests/Checkout/CheckoutGitlinkPublicationTests.cs#L36) | 2 | — | — |
| CheckoutGitlinkPublicationTests | [OrdinaryCheckoutRequiresACleanSubmoduleBeforeReplacingItWithAFile](../tests/Branches.Tests/Checkout/CheckoutGitlinkPublicationTests.cs#L61) | 6 | — | — |
| CheckoutIndexHookTests | [PostIndexChangeHookDoesNotDisableWorktreeProtection](../tests/Branches.Tests/Checkout/CheckoutIndexHookTests.cs#L24) | 12 | — | — |
| CheckoutIndexHookTests | [ActiveIndexHookKeepsNativeArgumentsSourceHeadAndItsWrites](../tests/Branches.Tests/Checkout/CheckoutIndexHookTests.cs#L60) | 6 | — | — |
| CheckoutIndexHookTests | [CheckoutRestoresItsUnmodifiedIndexWhenIndexHookMovesDestination](../tests/Branches.Tests/Checkout/CheckoutIndexHookTests.cs#L91) | 2 | — | — |
| CheckoutIndexHookTests | [IndexHookChangesAndOriginalFilesStayReachableWhenHeadMoves](../tests/Branches.Tests/Checkout/CheckoutIndexHookTests.cs#L111) | 2 | — | — |
| CheckoutRollbackRecoveryTests | [RepositoryReadRecoversInterruptedTrackingRollback](../tests/Branches.Tests/Checkout/CheckoutRollbackRecoveryTests.cs#L16) | 5 | — | — |
| GuardedCheckoutRoutesTests | [CheckoutPreservesAnExternalWriteDuringSmudge](../tests/Branches.Tests/Checkout/GuardedCheckoutRoutesTests.cs#L23) | 11 | — | — |
| GuardedCheckoutRoutesTests | [SparseOperationsPreserveExcludedFilesAndMatchGitIndexFlags](../tests/Branches.Tests/Checkout/GuardedCheckoutRoutesTests.cs#L73) | 7 | — | — |
| GuardedCheckoutRoutesTests | [AChangedSparseSpecificationPreventsPublication](../tests/Branches.Tests/Checkout/GuardedCheckoutRoutesTests.cs#L117) | 2 | — | — |
| GuardedCheckoutRoutesTests | [CheckoutRetainsDisplacedFileWhileAnExternalWriterCanStillWriteIt](../tests/Branches.Tests/Checkout/GuardedCheckoutRoutesTests.cs#L140) | 1 | — | — |
| GuardedCheckoutRoutesTests | [RevisionCheckoutPublishesDetachedHeadAndRunsPostCheckoutOnce](../tests/Branches.Tests/Checkout/GuardedCheckoutRoutesTests.cs#L167) | 2 | — | — |
| GuardedCheckoutRoutesTests | [ForceCheckoutDiscardsTrackedChangesAndUntrackedObstructions](../tests/Branches.Tests/Checkout/GuardedCheckoutRoutesTests.cs#L185) | 1 | — | — |
| GuardedCheckoutRoutesTests | [ForceCheckoutPreservesAnExternalWriteToAnUnmergedPath](../tests/Branches.Tests/Checkout/GuardedCheckoutRoutesTests.cs#L221) | 3 | — | — |
| GuardedCheckoutRoutesTests | [ForceCheckoutKeepsOperationStateCreatedDuringPreparation](../tests/Branches.Tests/Checkout/GuardedCheckoutRoutesTests.cs#L246) | 2 | — | — |
| GuardedCheckoutRoutesTests | [ForceCheckoutDiscardsConflictStagesAndRunsPostCheckoutAfterCleanup](../tests/Branches.Tests/Checkout/GuardedCheckoutRoutesTests.cs#L275) | 5 | — | — |
| GuardedCheckoutRoutesTests | [ForceCheckoutDuringAnActiveMergeKeepsGitNativeRefusal](../tests/Branches.Tests/Checkout/GuardedCheckoutRoutesTests.cs#L303) | 2 | — | — |
| GuardedCheckoutRoutesTests | [CreatingABranchPublishesItsRefAndRunsPostCheckoutOnce](../tests/Branches.Tests/Checkout/GuardedCheckoutRoutesTests.cs#L332) | 8 | — | — |
| GuardedCheckoutRoutesTests | [HardResetClearsTheWorktreeAutoMergeAfterAStashConflict](../tests/Branches.Tests/Checkout/GuardedCheckoutRoutesTests.cs#L362) | 2 | — | — |
| GuardedCheckoutRoutesTests | [HardResetKeepsAnAutoMergeReplacedDuringPreparation](../tests/Branches.Tests/Checkout/GuardedCheckoutRoutesTests.cs#L378) | 2 | — | — |
| HardResetGitlinkTests | [HardResetCreatesTheUninitializedSubmoduleDirectory](../tests/Branches.Tests/Checkout/HardResetGitlinkTests.cs#L15) | 3 | — | — |
| HardResetGitlinkTests | [HardResetOnlyRemovesTheDiscardedSubmoduleDirectoryWhenEmpty](../tests/Branches.Tests/Checkout/HardResetGitlinkTests.cs#L34) | 2 | — | — |
| HardResetGitlinkTests | [HardResetDiscardsAStagedGitlinkWithoutResettingTheSubmoduleWorktree](../tests/Branches.Tests/Checkout/HardResetGitlinkTests.cs#L53) | 1 | — | — |
| HardResetGitlinkTests | [ResetKeepsTheDirectoryPopulatedDuringGitlinkRemoval](../tests/Branches.Tests/Checkout/HardResetGitlinkTests.cs#L75) | 1 | — | — |
| MixedRecursiveSubmoduleTests | [RecursiveTransitionPublishesBothChildrenAndPreservesUntrackedFiles](../tests/Branches.Tests/Checkout/MixedRecursiveSubmoduleTests.cs#L23) | 3 | — | — |
| MixedRecursiveSubmoduleTests | [MixedTransitionAbortsBeforePublishingWhenASmudgeFilterWritesToTheRemovedChild](../tests/Branches.Tests/Checkout/MixedRecursiveSubmoduleTests.cs#L64) | 6 | — | — |
| MixedRecursiveSubmoduleTests | [TransitionRefusesAnActiveRegistrationRenameBeforeRemovingTheOtherChild](../tests/Branches.Tests/Checkout/MixedRecursiveSubmoduleTests.cs#L84) | 3 | — | — |
| MixedRecursiveSubmoduleTests | [ForcedTransitionUsesTheCommittedRegistrationWhenTheLiveContinuingNameWasRenamed](../tests/Branches.Tests/Checkout/MixedRecursiveSubmoduleTests.cs#L100) | 2 | — | — |
| MixedRecursiveSubmoduleTests | [TransitionLeavesAContinuingChildWithAnInactiveRenamedRegistrationUntouched](../tests/Branches.Tests/Checkout/MixedRecursiveSubmoduleTests.cs#L124) | 3 | — | — |
| MixedRecursiveSubmoduleTests | [CheckoutLeavesBothChildrenUntouchedWhenTheirOlderActiveRegistrationHasLocalEdits](../tests/Branches.Tests/Checkout/MixedRecursiveSubmoduleTests.cs#L147) | 2 | — | — |
| MixedRecursiveSubmoduleTests | [CheckoutAdvancesAnAbsorbedMiddleWithAMixedTransitionInsideIt](../tests/Branches.Tests/Checkout/MixedRecursiveSubmoduleTests.cs#L164) | 1 | — | — |
| MixedRecursiveSubmoduleTests | [HardResetDoesNotPublishAnyPartOfANestedMixedTransitionAfterAConcurrentWrite](../tests/Branches.Tests/Checkout/MixedRecursiveSubmoduleTests.cs#L184) | 1 | — | — |
| RecursiveCheckoutPreparationTests | [PreparesChildFilesAndIndexWithoutUpdatingTheLiveRepositories](../tests/Branches.Tests/Checkout/RecursiveCheckoutPreparationTests.cs#L14) | 2 | — | — |
| RecursiveCheckoutPreparationTests | [LeavesTheLateChildDraftInPlaceWhenSmudgeWritesDuringPreparation](../tests/Branches.Tests/Checkout/RecursiveCheckoutPreparationTests.cs#L44) | 2 | — | — |
| RecursiveCheckoutPreparationTests | [FailedRequiredSmudgeDoesNotPublishPreparedChangesFromAnotherChild](../tests/Branches.Tests/Checkout/RecursiveCheckoutPreparationTests.cs#L66) | 1 | — | — |
| RecursiveCheckoutPreparationTests | [RecursiveOperationKeepsTheNewerDraftBeforeAnyRepoChanges](../tests/Branches.Tests/Checkout/RecursiveCheckoutPreparationTests.cs#L93) | 3 | — | — |
| RecursiveCheckoutPreparationTests | [RecursiveCheckoutRespectsActiveConfigPrecedence](../tests/Branches.Tests/Checkout/RecursiveCheckoutPreparationTests.cs#L127) | 2 | — | — |
| RecursiveCheckoutPreparationTests | [UnchangedGitlinkKeepsChildEditsOnlyOnOrdinaryCheckout](../tests/Branches.Tests/Checkout/RecursiveCheckoutPreparationTests.cs#L165) | 3 | — | — |
| RecursiveCheckoutPreparationTests | [RecursiveOperationReconstructsAnExistingSubmoduleWorktree](../tests/Branches.Tests/Checkout/RecursiveCheckoutPreparationTests.cs#L193) | 6 | — | — |
| RecursiveCheckoutPreparationTests | [ReconnectingASubmodulePreservesANewerParentWrite](../tests/Branches.Tests/Checkout/RecursiveCheckoutPreparationTests.cs#L224) | 6 | — | — |
| RecursiveCheckoutPreparationTests | [ReconnectRestoresTheOriginalWorktreeWhenTheParentRejectsTheReferenceUpdate](../tests/Branches.Tests/Checkout/RecursiveCheckoutPreparationTests.cs#L268) | 5 | — | — |
| RecursiveCheckoutPreparationTests | [RecursiveForceDoesNotRetryNativelyWhenALaterChildIsUnsupported](../tests/Branches.Tests/Checkout/RecursiveCheckoutPreparationTests.cs#L330) | 2 | — | — |
| RecursiveCheckoutPublicationTests | [PublicationDetachesTheChildrenBeforePublishingTheirParent](../tests/Branches.Tests/Checkout/RecursiveCheckoutPublicationTests.cs#L15) | 2 | — | — |
| RecursiveCheckoutPublicationTests | [SecondChildFailureRestoresBothChildrenAndDoesNotPublishParent](../tests/Branches.Tests/Checkout/RecursiveCheckoutPublicationTests.cs#L45) | 4 | — | — |
| RecursiveCheckoutPublicationTests | [ParentFailurePreservesAConcurrentIndexAndItsRecoveryPlan](../tests/Branches.Tests/Checkout/RecursiveCheckoutPublicationTests.cs#L74) | 2 | — | — |
| RecursiveCheckoutReplayMetadataTests | [CompletesPreparedIndexAndReferencesWithAnOwnedStaleLock](../tests/Branches.Tests/Checkout/RecursiveCheckoutReplayMetadataTests.cs#L19) | 6 | — | — |
| RecursiveCheckoutReplayMetadataTests | [RechecksTheAlreadyCompletedEndpointWithoutCreatingAnIndexLock](../tests/Branches.Tests/Checkout/RecursiveCheckoutReplayMetadataTests.cs#L53) | 1 | — | — |
| RecursiveCheckoutReplayMetadataTests | [RemovesOnlyAKnownStaleIndexLockOnAnAlreadyCompletedEndpoint](../tests/Branches.Tests/Checkout/RecursiveCheckoutReplayMetadataTests.cs#L70) | 1 | — | — |
| RecursiveCheckoutReplayMetadataTests | [KeepsTheIdentifiedStaleLockWhenTheIndexIsPublishedButTheRefCommitIsInterrupted](../tests/Branches.Tests/Checkout/RecursiveCheckoutReplayMetadataTests.cs#L94) | 2 | — | — |
| RecursiveCheckoutReplayMetadataTests | [CompletesOnlyRefWhenPreparedIndexIsAlreadyLive](../tests/Branches.Tests/Checkout/RecursiveCheckoutReplayMetadataTests.cs#L128) | 2 | — | — |
| RecursiveCheckoutReplayMetadataTests | [ResumesWithAnIndexLockCreatedByAnInterruptedRecovery](../tests/Branches.Tests/Checkout/RecursiveCheckoutReplayMetadataTests.cs#L147) | 4 | — | — |
| RecursiveCheckoutReplayMetadataTests | [RefusesAndPreservesACopyOfTheRecoveredIndexLock](../tests/Branches.Tests/Checkout/RecursiveCheckoutReplayMetadataTests.cs#L173) | 1 | — | — |
| RecursiveCheckoutReplayMetadataTests | [RefusesSameBytesAtADifferentLockWithoutRemovingIt](../tests/Branches.Tests/Checkout/RecursiveCheckoutReplayMetadataTests.cs#L197) | 1 | — | — |
| RecursiveCheckoutReplayMetadataTests | [RefusesDestinationBranchDriftAfterPreparing](../tests/Branches.Tests/Checkout/RecursiveCheckoutReplayMetadataTests.cs#L219) | 2 | — | — |
| RecursiveCheckoutReplayMetadataTests | [RefusesAnUnverifiedNativeReferenceLock](../tests/Branches.Tests/Checkout/RecursiveCheckoutReplayMetadataTests.cs#L238) | 2 | — | — |
| RecursiveCheckoutReplayMetadataTests | [RefusesAValidButDifferentPreparedIndex](../tests/Branches.Tests/Checkout/RecursiveCheckoutReplayMetadataTests.cs#L256) | 1 | — | — |
| RecursiveCheckoutReplayWorktreeTests | [VerifiesRegisteredModuleWithoutTouchingItsFilesOrRetainedCopies](../tests/Branches.Tests/Checkout/RecursiveCheckoutReplayWorktreeTests.cs#L10) | 1 | — | — |
| RecursiveCheckoutReplayWorktreeTests | [NestedRecoveryRequiresEachSubmoduleBeforeItsParent](../tests/Branches.Tests/Checkout/RecursiveCheckoutReplayWorktreeTests.cs#L34) | 2 | — | — |
| RecursiveCheckoutReplayWorktreeTests | [RejectsSymbolicLinksInPathsThatRecoveryCouldUse](../tests/Branches.Tests/Checkout/RecursiveCheckoutReplayWorktreeTests.cs#L79) | 3 | — | — |
| RecursiveGitOperationIntegrationTests | [RecursiveOperationsPublishParentAndBothChildren](../tests/Branches.Tests/Checkout/RecursiveGitOperationIntegrationTests.cs#L19) | 6 | — | — |
| RecursiveGitOperationIntegrationTests | [RecursiveOperationsMaterializeChildrenWhenParentChangesOnlyGitlinks](../tests/Branches.Tests/Checkout/RecursiveGitOperationIntegrationTests.cs#L33) | 2 | — | — |
| RecursiveGitOperationIntegrationTests | [RecursiveOperationsGuardParentWritesWhenAnUninitializedGitlinkChanges](../tests/Branches.Tests/Checkout/RecursiveGitOperationIntegrationTests.cs#L59) | 15 | — | — |
| RecursiveGitOperationIntegrationTests | [RecursiveOperationsDoNotSkipAContinuingActiveSubmoduleWhenAnotherIsRemoved](../tests/Branches.Tests/Checkout/RecursiveGitOperationIntegrationTests.cs#L134) | 3 | — | — |
| RecursiveGitOperationIntegrationTests | [RecursiveSwitchDoesNotIgnoreAnActiveNameInLocallyEditedGitmodules](../tests/Branches.Tests/Checkout/RecursiveGitOperationIntegrationTests.cs#L173) | 1 | — | — |
| RecursiveGitOperationIntegrationTests | [RecursiveOperationsPreserveDraftWrittenBySecondChildSmudge](../tests/Branches.Tests/Checkout/RecursiveGitOperationIntegrationTests.cs#L209) | 6 | — | — |
| RecursiveGitOperationIntegrationTests | [RecursiveOperationsLeaveAllReposUnchangedWhenSecondChildFilterFails](../tests/Branches.Tests/Checkout/RecursiveGitOperationIntegrationTests.cs#L233) | 6 | — | — |
| RecursiveGitOperationIntegrationTests | [RecursiveOperationsProtectNestedSubmoduleWorktrees](../tests/Branches.Tests/Checkout/RecursiveGitOperationIntegrationTests.cs#L262) | 12 | — | — |
| RecursiveGitOperationIntegrationTests | [RecursiveOperationsPreserveDraftWrittenAcrossNestedWorktrees](../tests/Branches.Tests/Checkout/RecursiveGitOperationIntegrationTests.cs#L319) | 15 | — | — |
| RecursiveGitOperationIntegrationTests | [RecursiveOperationsPreserveDraftWrittenIntoSiblingWorktree](../tests/Branches.Tests/Checkout/RecursiveGitOperationIntegrationTests.cs#L352) | 5 | — | — |
| RecursiveGitOperationIntegrationTests | [RecursiveResetWithPreviewPreservesDraftWrittenByParentCleanFilter](../tests/Branches.Tests/Checkout/RecursiveGitOperationIntegrationTests.cs#L372) | 2 | — | — |
| RecursiveGitOperationIntegrationTests | [RecursiveForceOperationsProtectShallowLeafWithoutOldGitlinkCommit](../tests/Branches.Tests/Checkout/RecursiveGitOperationIntegrationTests.cs#L408) | 8 | — | — |
| RecursiveGitOperationIntegrationTests | [RecursiveCheckoutKeepsAllReposCommittedWhenCleanupRetainsAnOpenChildFile](../tests/Branches.Tests/Checkout/RecursiveGitOperationIntegrationTests.cs#L462) | 1 | — | — |
| RecursiveSubmoduleRemovalTests | [RecursiveRemovalRetainsChildHistoryAndUntrackedContent](../tests/Branches.Tests/Checkout/RecursiveSubmoduleRemovalTests.cs#L21) | 6 | — | — |
| RecursiveSubmoduleRemovalTests | [RecursiveHardResetUsesTheFirstPopulatedStageToIdentifyAnInitializedSubmodule](../tests/Branches.Tests/Checkout/RecursiveSubmoduleRemovalTests.cs#L55) | 3 | — | — |
| RecursiveSubmoduleRemovalTests | [RecursiveHardResetDoesNotUseAnUnmergedRegistrationMissingFromDisk](../tests/Branches.Tests/Checkout/RecursiveSubmoduleRemovalTests.cs#L94) | 1 | — | — |
| RecursiveSubmoduleRemovalTests | [ParentHooksSeeThatTheRemovedSubmoduleDirectoryIsGone](../tests/Branches.Tests/Checkout/RecursiveSubmoduleRemovalTests.cs#L120) | 2 | — | — |
| RecursiveSubmoduleRemovalTests | [RecursiveCheckoutPreservesTheGitSemanticsOfAPathReplacingTheModule](../tests/Branches.Tests/Checkout/RecursiveSubmoduleRemovalTests.cs#L150) | 6 | — | — |
| RecursiveSubmoduleRemovalTests | [RecursiveRemovalPreservesATrackedChildWriteMadeByAParentFilter](../tests/Branches.Tests/Checkout/RecursiveSubmoduleRemovalTests.cs#L180) | 3 | — | — |
| RecursiveSubmoduleRemovalTests | [RecursiveHardResetRestoresTheRemovedChildWhenParentReferencesAreRejected](../tests/Branches.Tests/Checkout/RecursiveSubmoduleRemovalTests.cs#L205) | 1 | — | — |
| SparseIndexCheckoutParityTests | [GitOperationUsesNewConeWithoutReapplyingTheLiveIndex](../tests/Branches.Tests/Checkout/SparseIndexCheckoutParityTests.cs#L20) | 7 | — | — |
| WorktreePublicationOperationTests | [MergeResolutionKeepsANewerWriteAndLeavesTheConflictUnresolved](../tests/Branches.Tests/Checkout/WorktreePublicationOperationTests.cs#L15) | 2 | — | — |
| WorktreePublicationOperationTests | [HardResetKeepsANewerWriteAfterGitPreparedItsResult](../tests/Branches.Tests/Checkout/WorktreePublicationOperationTests.cs#L39) | 2 | — | — |
| WorktreePublicationOperationTests | [HardResetKeepsTheIndexAndWorktreeWhenHeadChangesBeforeTheReferenceUpdate](../tests/Branches.Tests/Checkout/WorktreePublicationOperationTests.cs#L65) | 4 | — | — |
| WorktreePublicationOperationTests | [HardResetPublishesTheTargetAndWritesResetMetadata](../tests/Branches.Tests/Checkout/WorktreePublicationOperationTests.cs#L102) | 4 | — | — |
| WorktreePublicationOperationTests | [ShelfRestoreKeepsANewerWriteAndLeavesTheShelfAndIndexIntact](../tests/Branches.Tests/Checkout/WorktreePublicationOperationTests.cs#L127) | 2 | — | — |
| WorktreeRecoveryJournalTests | [ReopeningReportsBothVersionsWhenCheckoutCannotRollBackANewerWrite](../tests/Branches.Tests/Checkout/WorktreeRecoveryJournalTests.cs#L12) | 1 | — | — |
| WorktreeRecoveryJournalTests | [CompletedCheckoutClearsItsRecoveryJournal](../tests/Branches.Tests/Checkout/WorktreeRecoveryJournalTests.cs#L37) | 1 | — | — |

### Commits

Методов — 126, случаев Core — 157, UiAudit — 1. [Папка с тестами](../tests/Branches.Tests/Commits)

| Класс | Метод | Core | UiAudit | Пропуск |
|---|---|---:|---:|---:|
| ChangedFilesTreeTests | [SingleChainOfFolders_IsShownAsOneCompressedRow](../tests/Branches.Tests/Commits/ChangedFilesTreeTests.cs#L20) | 1 | — | — |
| ChangedFilesTreeTests | [FoldersWithFilesAreNotCompressedAcrossThem](../tests/Branches.Tests/Commits/ChangedFilesTreeTests.cs#L30) | 1 | — | — |
| ChangedFilesTreeTests | [Root_CountsAllFiles_AndFoldersCountTheirOwn](../tests/Branches.Tests/Commits/ChangedFilesTreeTests.cs#L40) | 1 | — | — |
| ChangedFilesTreeTests | [FoldersAndFiles_AreSortedIgnoringCase](../tests/Branches.Tests/Commits/ChangedFilesTreeTests.cs#L53) | 1 | — | — |
| ChangedFilesTreeTests | [FilesInTheRepositoryRoot_SitDirectlyUnderTheRootNode](../tests/Branches.Tests/Commits/ChangedFilesTreeTests.cs#L61) | 1 | — | — |
| ChangedFilesTreeTests | [RenamedFile_ShowsItsOldNameAndATooltipWithBothPaths](../tests/Branches.Tests/Commits/ChangedFilesTreeTests.cs#L69) | 1 | — | — |
| ChangedFilesTreeTests | [StatusFlags_MatchTheKind](../tests/Branches.Tests/Commits/ChangedFilesTreeTests.cs#L85) | 4 | — | — |
| ChangedFilesTreeTests | [FlatMode_ListsFilesWithTheirFolderAsSecondaryText](../tests/Branches.Tests/Commits/ChangedFilesTreeTests.cs#L95) | 1 | — | — |
| ChangedFilesTreeTests | [NoFiles_GiveAnEmptyTree](../tests/Branches.Tests/Commits/ChangedFilesTreeTests.cs#L106) | 1 | — | — |
| ChangedFilesTreeTests | [SmallChangeSets_AreFullyExpanded](../tests/Branches.Tests/Commits/ChangedFilesTreeTests.cs#L113) | 1 | — | — |
| ChangedFilesTreeTests | [HugeChangeSets_CollapseSubfolders_ButKeepTheRootOpen](../tests/Branches.Tests/Commits/ChangedFilesTreeTests.cs#L121) | 1 | — | — |
| ChangedFilesTreeTests | [UnicodeNames_AreKept](../tests/Branches.Tests/Commits/ChangedFilesTreeTests.cs#L132) | 1 | — | — |
| CommitActionsIntegrationTests | [CherryPick_AppliesCommitsOldestFirst_AndStopsOnConflict](../tests/Branches.Tests/Commits/CommitActionsIntegrationTests.cs#L23) | 1 | — | — |
| CommitActionsIntegrationTests | [Revert_Single_Multiple_AndMergeNeedsMainline](../tests/Branches.Tests/Commits/CommitActionsIntegrationTests.cs#L49) | 1 | — | — |
| CommitActionsIntegrationTests | [Reset_Modes_AndPreviewListsWhatWillBeLost](../tests/Branches.Tests/Commits/CommitActionsIntegrationTests.cs#L75) | 1 | — | — |
| CommitActionsIntegrationTests | [HardReset_RejectsChangesSinceThePreview](../tests/Branches.Tests/Commits/CommitActionsIntegrationTests.cs#L108) | 6 | — | — |
| CommitActionsIntegrationTests | [HardReset_AcceptsThePreviewAfterAnUnrelatedUntrackedFileChanges](../tests/Branches.Tests/Commits/CommitActionsIntegrationTests.cs#L151) | 1 | — | — |
| CommitActionsIntegrationTests | [HardResetConfirmation_LeavesEditsMadeWhileTheDialogWasOpen](../tests/Branches.Tests/Commits/CommitActionsIntegrationTests.cs#L170) | 1 | — | — |
| CommitActionsIntegrationTests | [EditMessageDialog_LeavesACommitCreatedWhileTheDialogWasOpen](../tests/Branches.Tests/Commits/CommitActionsIntegrationTests.cs#L202) | 1 | — | — |
| CommitActionsIntegrationTests | [ResetPreview_ListsOnlyUntrackedAndIgnoredPathsInTheWayOfTheTarget](../tests/Branches.Tests/Commits/CommitActionsIntegrationTests.cs#L252) | 1 | — | — |
| CommitActionsIntegrationTests | [ResetPreview_ListsAnUntrackedRepositoryWhenTheTargetWritesIntoIt](../tests/Branches.Tests/Commits/CommitActionsIntegrationTests.cs#L279) | 1 | — | — |
| CommitActionsIntegrationTests | [Tags_ValidateCreateLightweightAndAnnotated](../tests/Branches.Tests/Commits/CommitActionsIntegrationTests.cs#L297) | 1 | — | — |
| CommitActionsIntegrationTests | [Patch_RoundTripsThroughGitAm_AndMergeIsRejected](../tests/Branches.Tests/Commits/CommitActionsIntegrationTests.cs#L314) | 1 | — | — |
| CommitActionsIntegrationTests | [Revision_CheckoutDetached_FilesAndCompareWithLocal](../tests/Branches.Tests/Commits/CommitActionsIntegrationTests.cs#L342) | 1 | — | — |
| CommitActionsViewModelTests | [CherryPickSeveral_AppliesInChronologicalOrder_WhateverTheSelectionOrder](../tests/Branches.Tests/Commits/CommitActionsViewModelTests.cs#L48) | 1 | — | — |
| CommitActionsViewModelTests | [CherryPickConflict_GoesToBanner_ThenSkip](../tests/Branches.Tests/Commits/CommitActionsViewModelTests.cs#L67) | 1 | — | — |
| CommitActionsViewModelTests | [MixingMergesAndPlainCommits_IsRefusedWithoutTouchingGit](../tests/Branches.Tests/Commits/CommitActionsViewModelTests.cs#L83) | 1 | — | — |
| CommitActionsViewModelTests | [RevertSeveral_UndoesNewestFirst](../tests/Branches.Tests/Commits/CommitActionsViewModelTests.cs#L97) | 1 | — | — |
| CommitActionsViewModelTests | [Reset_Tag_AndCheckoutRevision](../tests/Branches.Tests/Commits/CommitActionsViewModelTests.cs#L114) | 1 | — | — |
| CommitActionsViewModelTests | [CheckoutRevision_WithLocalChanges_AsksAndSmartCarriesThemAcross](../tests/Branches.Tests/Commits/CommitActionsViewModelTests.cs#L136) | 1 | — | — |
| CommitActionsViewModelTests | [SelectedCommits_FollowsLogSelection](../tests/Branches.Tests/Commits/CommitActionsViewModelTests.cs#L161) | 1 | — | — |
| CommitChangesIntegrationTests | [Details_HaveMessageAuthorDatesAndChangedFiles](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L38) | 1 | — | — |
| CommitChangesIntegrationTests | [RootCommit_ListsEverythingAsAdded](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L65) | 1 | — | — |
| CommitChangesIntegrationTests | [Rename_IsDetectedWithBothPaths](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L78) | 1 | — | — |
| CommitChangesIntegrationTests | [UnicodeAndSpacesInPaths_SurviveWithoutEscaping](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L95) | 1 | — | — |
| CommitChangesIntegrationTests | [MergeCommit_ShowsChangesAgainstTheChosenParent](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L106) | 1 | — | — |
| CommitChangesIntegrationTests | [ParentIndexBeyondTheParents_IsClamped](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L127) | 1 | — | — |
| CommitChangesIntegrationTests | [ShortHash_IsAccepted](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L140) | 1 | — | — |
| CommitChangesIntegrationTests | [NonHashInput_IsRejectedBeforeReachingGit](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L157) | 6 | — | — |
| CommitChangesIntegrationTests | [UnknownCommit_FailsWithAGitError](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L168) | 1 | — | — |
| CommitChangesIntegrationTests | [ContainingRefs_ListsBranchesTagsAreNotIncludedAndRemotesAre](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L177) | 1 | — | — |
| CommitChangesIntegrationTests | [Diff_OfAModifiedFile_HasHunksWithNumbers](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L197) | 1 | — | — |
| CommitChangesIntegrationTests | [Diff_OfTheRootCommit_ShowsTheFileAsAdded](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L214) | 1 | — | — |
| CommitChangesIntegrationTests | [Diff_OfADeletedFile_ShowsRemovedLines](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L226) | 1 | — | — |
| CommitChangesIntegrationTests | [Diff_OfARenamedFile_IsFoundWhenBothPathsAreGiven](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L241) | 1 | — | — |
| CommitChangesIntegrationTests | [Diff_OfABinaryFile_IsFlagged](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L260) | 1 | — | — |
| CommitChangesIntegrationTests | [Diff_WithIgnoredWhitespace_HidesIndentationOnlyChanges](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L275) | 1 | — | — |
| CommitChangesIntegrationTests | [Diff_IgnoredWhitespaceUsesOldPathAtTheExplicitBase](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L290) | 1 | — | — |
| CommitChangesIntegrationTests | [Diff_IgnoredWhitespaceKeepsShortDiffsFromLateInLargeFiles](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L309) | 1 | — | — |
| CommitChangesIntegrationTests | [Diff_IgnoredWhitespaceRetainsOldBomAndMissingFinalNewline](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L325) | 1 | — | — |
| CommitChangesIntegrationTests | [Diff_IgnoredWhitespaceReadsTextConvertedContextWhenGitUsesTheDriver](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L341) | 1 | — | — |
| CommitChangesIntegrationTests | [Diff_FullFile_ShowsContextFarFromTheChange](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L357) | 1 | — | — |
| CommitChangesIntegrationTests | [Diff_OfAMergeCommit_UsesTheChosenParent](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L375) | 1 | — | — |
| CommitChangesIntegrationTests | [Diff_OptionLikePath_IsTreatedAsAPathNotAsAnOption](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L393) | 1 | — | — |
| CommitChangesIntegrationTests | [Diff_OfAFileWithoutTrailingNewline_MarksTheLine](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L406) | 1 | — | — |
| CommitChangesIntegrationTests | [Diff_ThatIsTooLarge_IsReplacedByAMarker](../tests/Branches.Tests/Commits/CommitChangesIntegrationTests.cs#L418) | 1 | — | — |
| CommitDetailsViewModelTests | [ReturningToDisplayedCommitCancelsPendingSelection](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L27) | 1 | — | — |
| CommitDetailsViewModelTests | [Show_LoadsMessageAuthorAndFileTree](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L39) | 1 | — | — |
| CommitDetailsViewModelTests | [BeforeAnySelection_ShowsTheHint](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L60) | 1 | — | — |
| CommitDetailsViewModelTests | [CommitterLine_AppearsOnlyWhenTheCommitterDiffers](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L69) | 1 | — | — |
| CommitDetailsViewModelTests | [OnlyTheLatestSelectionWins_EvenIfAnEarlierOneAnswersLater](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L85) | 1 | — | — |
| CommitDetailsViewModelTests | [HoldingAnArrowKey_OnlyLoadsTheCommitWhereTheSelectionStops](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L102) | 1 | — | — |
| CommitDetailsViewModelTests | [ShowingTheSameCommitAgain_DoesNotReload](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L116) | 1 | — | — |
| CommitDetailsViewModelTests | [Clear_ResetsEverythingAndCancelsLoading](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L128) | 1 | — | — |
| CommitDetailsViewModelTests | [Failure_ShowsAnErrorAndNoStaleFiles](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L146) | 1 | — | — |
| CommitDetailsViewModelTests | [AfterAFailure_TheSameCommitCanBeRetried](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L163) | 1 | — | — |
| CommitDetailsViewModelTests | [CommitWithoutFiles_SaysSo](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L178) | 1 | — | — |
| CommitDetailsViewModelTests | [MergeCommit_OffersParentsAndReloadsAgainstTheChosenOne](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L191) | 1 | — | — |
| CommitDetailsViewModelTests | [OrdinaryCommit_HasNoParentChoices](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L213) | 1 | — | — |
| CommitDetailsViewModelTests | [FlatMode_RebuildsTheTreeAndKeepsTheSelectedFile](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L225) | 1 | — | — |
| CommitDetailsViewModelTests | [ContainingRefs_AreSummarisedLazily](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L241) | 1 | — | — |
| CommitDetailsViewModelTests | [ContainingRefs_UseTheRightWording](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L256) | 2 | — | — |
| CommitDetailsViewModelTests | [ManyContainingRefs_AreTruncated](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L268) | 1 | — | — |
| CommitDetailsViewModelTests | [ContainingRefsFailure_DoesNotHideTheCommit](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L281) | 1 | — | — |
| CommitDetailsViewModelTests | [Labels_AreExposedForTheChips](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L295) | 1 | — | — |
| CommitDetailsViewModelTests | [DiffRequest_IsBuiltForFilesOnly](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L308) | 1 | — | — |
| CommitDetailsViewModelTests | [DiffRequest_WithoutACommit_IsNull](../tests/Branches.Tests/Commits/CommitDetailsViewModelTests.cs#L328) | 1 | — | — |
| CommitFileOpeningTests | [ClickingCommit_ReopensSavedHiddenFilesPanel_AndReopensTheSameCommitAfterClosing](../tests/Branches.Tests/Commits/CommitFileOpeningTests.cs#L51) | 1 | — | — |
| CommitFileOpeningTests | [BackgroundRefresh_DoesNotReopenFilesPanel](../tests/Branches.Tests/Commits/CommitFileOpeningTests.cs#L74) | 1 | — | — |
| CommitFileOpeningTests | [FileInSelectedCommit_OpensLoadedDiffThroughUserInput](../tests/Branches.Tests/Commits/CommitFileOpeningTests.cs#L96) | 4 | — | — |
| CommitPanelTests | [Tree_GroupsChanges_NewFilesUncheckedByDefault](../tests/Branches.Tests/Commits/CommitPanelTests.cs#L54) | 1 | — | — |
| CommitPanelTests | [Commit_TakesCheckedFiles_ClearsTheMessage_AndRemembersIt](../tests/Branches.Tests/Commits/CommitPanelTests.cs#L81) | 1 | — | — |
| CommitPanelTests | [Commit_SelectionSurvivesRefreshForATrackedDeletionAndUntrackedReplacement](../tests/Branches.Tests/Commits/CommitPanelTests.cs#L105) | 1 | — | — |
| CommitPanelTests | [HunkCheckboxesInTheDiff_MakeAPartialCommit](../tests/Branches.Tests/Commits/CommitPanelTests.cs#L128) | 1 | — | — |
| CommitPanelTests | [Project_CommitsInEveryRepositoryWithSelectedFiles](../tests/Branches.Tests/Commits/CommitPanelTests.cs#L161) | 1 | — | — |
| CommitPanelTests | [Rollback_RestoresSelectedFilesOnly](../tests/Branches.Tests/Commits/CommitPanelTests.cs#L194) | 1 | — | — |
| CommitPanelTests | [Amend_FillsTheLastMessage_AndChangesTheLastCommit](../tests/Branches.Tests/Commits/CommitPanelTests.cs#L209) | 1 | — | — |
| CommitPanelTests | [CommitKey_OpensThePanel_AndScreenshot](../tests/Branches.Tests/Commits/CommitPanelTests.cs#L228) | 1 | — | — |
| CommitPanelTests | [Screenshot_ProjectCommitPanel](../tests/Branches.Tests/Commits/CommitPanelTests.cs#L266) | — | 1 | — |
| CommitParentGuardTests | [CommitRejectsHeadChangesImmediatelyBeforeGitStarts](../tests/Branches.Tests/Commits/CommitParentGuardTests.cs#L19) | 4 | — | — |
| CommitParentGuardTests | [RefTransactionRejectsABranchSwitchInsideTheOriginalCommitMessageHook](../tests/Branches.Tests/Commits/CommitParentGuardTests.cs#L59) | 2 | — | — |
| CommitParentGuardTests | [RewordRejectsABranchSwitchImmediatelyBeforeGitStarts](../tests/Branches.Tests/Commits/CommitParentGuardTests.cs#L88) | 1 | — | — |
| CommitParentGuardTests | [NativeHooksKeepTheirArgumentsAndInput](../tests/Branches.Tests/Commits/CommitParentGuardTests.cs#L106) | 2 | — | — |
| CommitParentGuardTests | [AFirstCommitCanCreateTheExpectedUnbornBranch](../tests/Branches.Tests/Commits/CommitParentGuardTests.cs#L129) | 1 | — | — |
| CommitParentGuardTests | [AGuardedCommitStillUsesConfiguredSshSigning](../tests/Branches.Tests/Commits/CommitParentGuardTests.cs#L146) | 1 | — | — |
| CommitParentGuardTests | [AConfiguredHookCanCommitInAnotherRepositoryWithoutInheritingTheGuard](../tests/Branches.Tests/Commits/CommitParentGuardTests.cs#L176) | 1 | — | 1 |
| CommitToolsUiTests | [SelectorIsAboveCommitFiles_CompactAndVisibleAtMinimumPanelWidth](../tests/Branches.Tests/Commits/CommitToolsTests.cs#L90) | 2 | — | — |
| CommitToolsUiTests | [DeleteMenu_IsAvailableOnlyForAnEntirelyUntrackedSelection](../tests/Branches.Tests/Commits/CommitToolsTests.cs#L131) | 1 | — | — |
| CommitToolsUiTests | [DeleteMenu_ConfirmsAndRefreshesTheList_AndCancelKeepsTheFile](../tests/Branches.Tests/Commits/CommitToolsTests.cs#L157) | 1 | — | — |
| CommitToolsUiTests | [DiscardMenu_ConfirmsBeforeRevertingOnlyTheSelectedFile](../tests/Branches.Tests/Commits/CommitToolsTests.cs#L192) | 1 | — | — |
| CommitToolsUiTests | [PushFromCommit_WorksWithoutAMessageOrWorkingChanges](../tests/Branches.Tests/Commits/CommitToolsTests.cs#L239) | 1 | — | — |
| CommitToolsUiTests | [LargeChangesListUpdatesOnlyAffectedRowsAndKeepsViewportAndSelection](../tests/Branches.Tests/Commits/CommitToolsTests.cs#L286) | 1 | — | — |
| DeleteUntrackedIntegrationTests | [DeletesOnlyLiteralSelectedUntrackedFiles_AndProtectsTrackedStagedAndIgnoredFiles](../tests/Branches.Tests/Commits/CommitToolsTests.cs#L21) | 1 | — | — |
| DeleteUntrackedIntegrationTests | [EmptySelection_DoesNotCleanOtherFiles](../tests/Branches.Tests/Commits/CommitToolsTests.cs#L47) | 1 | — | — |
| WorkingChangesTests | [Status_ListsModifiedStagedRenamedAndUntrackedFiles](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L49) | 1 | — | — |
| WorkingChangesTests | [StageSelectedFile_TreatsBracketsAsPartOfTheName](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L65) | 2 | — | — |
| WorkingChangesTests | [Commit_TakesOnlySelectedFiles_EvenIfOthersWereStaged](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L78) | 1 | — | — |
| WorkingChangesTests | [RejectedCommit_PreservesTheOriginalIndexAndWorkingFiles](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L97) | 2 | — | — |
| WorkingChangesTests | [SuccessfulCommit_LeavesAnExcludedStagedVersionIntact](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L134) | 3 | — | — |
| WorkingChangesTests | [Commit_DeletesASelectedStagedPathAndKeepsItsUntrackedReplacement](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L151) | 1 | — | — |
| WorkingChangesTests | [Commit_DeletesOnlyTheSelectedPathWhenADirectoryReplacesIt](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L167) | 2 | — | — |
| WorkingChangesTests | [Commit_PreservesStagingRequestedByThePostCommitHook](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L187) | 1 | — | — |
| WorkingChangesTests | [Commit_PreservesAnIndexFlagSetByThePostCommitHook](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L202) | 1 | — | — |
| WorkingChangesTests | [Commit_KeepsAnExplicitSplitIndex](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L219) | 1 | — | — |
| WorkingChangesTests | [Commit_PreservesBothIndexesWhenPostCommitStagingOverlapsAnExcludedFile](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L232) | 1 | — | — |
| WorkingChangesTests | [PartialCommit_TakesOnlyTheSelectedHunks](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L257) | 1 | — | — |
| WorkingChangesTests | [PartialCommit_KeepsCrlfLineEndings](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L279) | 1 | — | — |
| WorkingChangesTests | [Amend_ReplacesTheLastCommit](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L295) | 1 | — | — |
| WorkingChangesTests | [Rollback_RestoresTrackedFiles_AndDeletesNewOnes](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L310) | 1 | — | — |
| WorkingChangesTests | [Rollback_KeepsRestoredFileWhenTheSamePathWasAlsoUntracked](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L329) | 1 | — | — |
| WorkingChangesTests | [Ignore_AppendsToGitignore_WithoutDuplicates](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L343) | 1 | — | — |
| WorkingChangesTests | [Ignore_UsesALiteralFilename](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L358) | 4 | — | — |
| WorkingChangesTests | [Ignore_KeepsTheTargetOfASymbolicIgnoreFileIntact](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L377) | 1 | — | — |
| WorkingChangesTests | [UntrackedFileDiff_ShowsTheWholeFileAsAdded](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L389) | 1 | — | — |
| WorkingChangesTests | [Patch_WithNoSelectedHunks_IsNull](../tests/Branches.Tests/Commits/WorkingChangesTests.cs#L398) | 1 | — | — |
| WorkingDiffHunkSelectionTests | [CommitDiffCanSelectCanonicalHunksWhenGitConvertsWorkingText](../tests/Branches.Tests/Commits/WorkingDiffHunkSelectionTests.cs#L23) | 2 | — | — |

### Design

Методов — 58, случаев Core — 137, UiAudit — 296. [Папка с тестами](../tests/Branches.Tests/Design)

| Класс | Метод | Core | UiAudit | Пропуск |
|---|---|---:|---:|---:|
| ContextMenuInteractionTests | [FoldersSectionsHeadAndEmptySelectionNeverOpenBranchMenu](../tests/Branches.Tests/Design/ContextMenuInteractionTests.cs#L41) | 2 | — | — |
| ContextMenuInteractionTests | [RightClickOnFolderDoesNotOfferActionsForPreviouslySelectedBranch](../tests/Branches.Tests/Design/ContextMenuInteractionTests.cs#L66) | 2 | — | — |
| ContextMenuInteractionTests | [RightClickOnBranchUsesClickedBranchAndRestoresHiddenActions](../tests/Branches.Tests/Design/ContextMenuInteractionTests.cs#L86) | 2 | — | — |
| ContextMenuInteractionTests | [EveryBranchKindHasReadableActionsAndSeparatorsBetweenGroups](../tests/Branches.Tests/Design/ContextMenuInteractionTests.cs#L113) | 2 | — | — |
| ContextMenuInteractionTests | [EmptySelectionsDoNotOpenObjectActionMenus](../tests/Branches.Tests/Design/ContextMenuInteractionTests.cs#L138) | 5 | — | — |
| ContextMenuInteractionTests | [ObjectActionMenusRemainAvailableForValidTargetsAndChangeGroups](../tests/Branches.Tests/Design/ContextMenuInteractionTests.cs#L169) | 5 | — | — |
| ContextMenuInteractionTests | [FileDirectoryDoesNotOfferFileOnlyActions](../tests/Branches.Tests/Design/ContextMenuInteractionTests.cs#L223) | 1 | — | — |
| ContextMenuInteractionTests | [ChangesRefreshPreservesActionTargetsWithoutSelectingOtherFiles](../tests/Branches.Tests/Design/ContextMenuInteractionTests.cs#L241) | 3 | — | — |
| ContextMenuInteractionTests | [ChangesMenuExcludesTheRightClickedFileFromTheCommit](../tests/Branches.Tests/Design/ContextMenuInteractionTests.cs#L282) | 1 | — | — |
| DesignComponentTests | [ComponentsKeepGeometryContrastAndFocusAcrossAllVariants](../tests/Branches.Tests/Design/DesignComponentTests.cs#L23) | — | 48 | — |
| DesignDangerTests | [ForcePushCallerShowsDangerWithoutEnterDefault](../tests/Branches.Tests/Design/DesignDangerTests.cs#L21) | 2 | — | — |
| DesignDangerTests | [StashAndShelfDeleteCallersUseDangerConfirmation](../tests/Branches.Tests/Design/DesignDangerTests.cs#L47) | 2 | — | — |
| DesignDangerTests | [ForcedUnmergedDeleteCallerCannotUseEnterDefault](../tests/Branches.Tests/Design/DesignDangerTests.cs#L65) | 1 | — | — |
| DesignMenuTests | [RepositoryPickerMovesClickedProjectsToTheTopAndRemembersTheirOrder](../tests/Branches.Tests/Design/DesignMenuTests.cs#L27) | 1 | — | — |
| DesignMenuTests | [RepositoryPickerPinsProjectsWithoutOpeningThemAndRestoresRecentOrderWhenUnpinned](../tests/Branches.Tests/Design/DesignMenuTests.cs#L105) | 1 | — | — |
| DesignMenuTests | [RepositoryPickerUsesTheSameSurfaceAndRowGeometryAsContextMenus](../tests/Branches.Tests/Design/DesignMenuTests.cs#L204) | 10 | — | — |
| DesignMenuTests | [ComboBoxDropdownUsesMenuRows](../tests/Branches.Tests/Design/DesignMenuTests.cs#L269) | 2 | — | — |
| DesignMenuTests | [CompletionDropdownUsesMenuSurfaceAndRows](../tests/Branches.Tests/Design/DesignMenuTests.cs#L291) | 2 | — | — |
| DesignMenuTests | [BranchWidgetSharesMenuSurfaceInsetsAndDensity](../tests/Branches.Tests/Design/DesignMenuTests.cs#L321) | 2 | — | — |
| DesignMenuTests | [AccentChangesPreserveNeutralMenuHoverAndPressSurfaces](../tests/Branches.Tests/Design/DesignMenuTests.cs#L345) | 1 | — | — |
| DesignScenarioTests | [PopulatedPanelsKeepActionsInsideTheirCards](../tests/Branches.Tests/Design/DesignScenarioTests.cs#L35) | 6 | 144 | — |
| DesignSourceTests | [GuardRejectsLiteralBypasses](../tests/Branches.Tests/Design/DesignSourceTests.cs#L57) | 6 | — | — |
| DesignSourceTests | [EveryViewAndSharedStyleUsesTheDesignContract](../tests/Branches.Tests/Design/DesignSourceTests.cs#L60) | 1 | — | — |
| DesignSourceTests | [CodeBuiltViewsUseResourcesForTypographyAndInsets](../tests/Branches.Tests/Design/DesignSourceTests.cs#L70) | 1 | — | — |
| DesignSourceTests | [ContentConstraintsAndWindowDefaultsMatchReviewedExceptions](../tests/Branches.Tests/Design/DesignSourceTests.cs#L95) | 1 | — | — |
| DesignSurfaceTests | [EveryXamlSurfaceHasAnAuditFixture](../tests/Branches.Tests/Design/DesignSurfaceTests.cs#L44) | 1 | — | — |
| DesignSurfaceTests | [SurfaceActionsFitAtSupportedSizesAndDensities](../tests/Branches.Tests/Design/DesignSurfaceTests.cs#L51) | — | 104 | — |
| DesignSystemTests | [DensityDefinesACompleteConsistentScale](../tests/Branches.Tests/Design/DesignSystemTests.cs#L26) | 2 | — | — |
| DesignSystemTests | [IconButtonPaddingFitsTheDeclaredSquare](../tests/Branches.Tests/Design/DesignSystemTests.cs#L45) | 2 | — | — |
| DesignSystemTests | [AllAccentAndDangerButtonLabelsMeetSmallTextContrast](../tests/Branches.Tests/Design/DesignSystemTests.cs#L60) | 1 | — | — |
| DesignSystemTests | [EnterDefaultDoesNotChooseVisualVariant](../tests/Branches.Tests/Design/DesignSystemTests.cs#L82) | 1 | — | — |
| DesignSystemTests | [RebaseEditorsFitTheirRowsAndUpdateDensity](../tests/Branches.Tests/Design/DesignSystemTests.cs#L100) | 2 | — | — |
| DesignSystemTests | [PreviewModeButtonUsesTheSameControlHeight](../tests/Branches.Tests/Design/DesignSystemTests.cs#L129) | 2 | — | — |
| DesignSystemTests | [NarrowCommitPanelKeepsAllFooterActionsInsideThePanel](../tests/Branches.Tests/Design/DesignSystemTests.cs#L149) | 5 | — | — |
| DesignSystemTests | [DialogFootersPlaceCancelBeforeTheExplicitPrimaryAction](../tests/Branches.Tests/Design/DesignSystemTests.cs#L170) | 1 | — | — |
| DesignSystemTests | [RepositoryAndAvatarLabelsKeepContrastForEveryPaletteColor](../tests/Branches.Tests/Design/DesignSystemTests.cs#L191) | 1 | — | — |
| DesignSystemTests | [MultiPushWrapsLongRepositoryAndBranchNames](../tests/Branches.Tests/Design/DesignSystemTests.cs#L209) | 1 | — | — |
| DesignSystemTests | [PreviewModeMenuLabelsFitWithoutClipping](../tests/Branches.Tests/Design/DesignSystemTests.cs#L230) | 5 | — | — |
| DesignSystemTests | [SyntaxTextMeetsContrastOnDiffMergeAndChangedWordBackgrounds](../tests/Branches.Tests/Design/DesignSystemTests.cs#L264) | 1 | — | — |
| DesignSystemTests | [CheckedAndIndeterminateGlyphsKeepContrastOnEveryAccent](../tests/Branches.Tests/Design/DesignSystemTests.cs#L279) | 1 | — | — |
| DesignTokenTests | [Views_UseOnlyDesignTokens_NoColorLiterals](../tests/Branches.Tests/Design/DesignTokenTests.cs#L28) | 1 | — | — |
| DesignTokenTests | [Accent_RecolorsSharedBrushesInPlace](../tests/Branches.Tests/Design/DesignTokenTests.cs#L47) | 1 | — | — |
| DesignTokenTests | [Density_AndMotion_ReplaceDynamicResources](../tests/Branches.Tests/Design/DesignTokenTests.cs#L70) | 1 | — | — |
| DesignTokenTests | [TextTokens_HaveReadableContrast_OnAllSurfaces](../tests/Branches.Tests/Design/DesignTokenTests.cs#L118) | 1 | — | — |
| DesignTokenTests | [DangerConfirmation_HasRedButton_AndEnterDoesNotConfirm](../tests/Branches.Tests/Design/DesignTokenTests.cs#L144) | 1 | — | — |
| DesignTokenTests | [Settings_ApplyAppearanceImmediately_AndSave](../tests/Branches.Tests/Design/DesignTokenTests.cs#L158) | 1 | — | — |
| DesignTokenTests | [Avatar_Initials](../tests/Branches.Tests/Design/DesignTokenTests.cs#L189) | 4 | — | — |
| DesignTokenTests | [Appearance_AndLanguage_SurviveSaveAndLoad](../tests/Branches.Tests/Design/DesignTokenTests.cs#L192) | 1 | — | — |
| RailIconTests | [RailIcons_AreCenteredInTheirButtons](../tests/Branches.Tests/Design/RailIconTests.cs#L29) | 8 | — | — |
| UiAlignmentTests | [RepositoryAndRailShareLeadingEdgeAndIconAxis](../tests/Branches.Tests/Design/UiAlignmentTests.cs#L33) | 8 | — | — |
| UiAlignmentTests | [QuestionWorkspaceAlignsItsHeadingTabsRowsAndTerminal](../tests/Branches.Tests/Design/UiAlignmentTests.cs#L94) | 6 | — | — |
| UiAlignmentTests | [MessageHistoryLivesInsideTheEditorAndRestoresMultilineText](../tests/Branches.Tests/Design/UiAlignmentTests.cs#L198) | 4 | — | — |
| UiAlignmentTests | [BranchDialogFieldsAndFooterShareTheContentEdges](../tests/Branches.Tests/Design/UiAlignmentTests.cs#L238) | 2 | — | — |
| UiAlignmentTests | [ComparisonSplittersUseTheSameHitAreaAsOtherPanels](../tests/Branches.Tests/Design/UiAlignmentTests.cs#L259) | 1 | — | — |
| UiAlignmentTests | [KeyboardFocusDoesNotMoveButtonsOrTheirNeighbours](../tests/Branches.Tests/Design/UiAlignmentTests.cs#L288) | 6 | — | — |
| WindowDecorationsTests | [ModalWindows_ArePresentedToX11AsDialogs](../tests/Branches.Tests/Design/WindowDecorationsTests.cs#L16) | 1 | — | — |
| WindowDecorationsTests | [Confirmation_HidesUnavailableCaptionButtons](../tests/Branches.Tests/Design/WindowDecorationsTests.cs#L44) | 1 | — | — |
| WindowDecorationsTests | [ResizableWindow_KeepsAvailableCaptionButtons](../tests/Branches.Tests/Design/WindowDecorationsTests.cs#L66) | 1 | — | — |

### DiffAndEditor

Методов — 190, случаев Core — 263, UiAudit — 1. [Папка с тестами](../tests/Branches.Tests/DiffAndEditor)

| Класс | Метод | Core | UiAudit | Пропуск |
|---|---|---:|---:|---:|
| AutosavePanelStabilityTests | [EditingInFilesRetainsTheTreeViewportAndCaret](../tests/Branches.Tests/DiffAndEditor/AutosavePanelStabilityTests.cs#L29) | 2 | — | — |
| AutosavePanelStabilityTests | [SavingIgnoreRulesUpdatesFilesWithoutMovingTheVisibleRows](../tests/Branches.Tests/DiffAndEditor/AutosavePanelStabilityTests.cs#L96) | 1 | — | — |
| AutosavePanelStabilityTests | [EditingFromCommitRetainsTheChangesTreeAndDiffCaret](../tests/Branches.Tests/DiffAndEditor/AutosavePanelStabilityTests.cs#L150) | 3 | — | — |
| CodeEditorInputTests | [PageKeysScrollVisibleRowsWithoutMovingTheCaretOrShapingTheLongLine](../tests/Branches.Tests/DiffAndEditor/CodeEditorInputTests.cs#L20) | 1 | — | — |
| CodeEditorInputTests | [LargeDocumentFormatsOnlyNearbyLinesAndKeepsNativeEditing](../tests/Branches.Tests/DiffAndEditor/CodeEditorInputTests.cs#L66) | 1 | — | — |
| CodeEditorInputTests | [AutoSaveWaitsForTheLatestEditAndQueuesInputDuringAWrite](../tests/Branches.Tests/DiffAndEditor/CodeEditorInputTests.cs#L151) | 1 | — | — |
| CodeEditorInputTests | [EditsCannotChangeCollapsedLinesThroughTheNativeTextInput](../tests/Branches.Tests/DiffAndEditor/CodeEditorInputTests.cs#L209) | 2 | — | — |
| CodeEditorInputTests | [SavingAgainUsesTheLastSavedBytesAndProtectsExternalChanges](../tests/Branches.Tests/DiffAndEditor/CodeEditorInputTests.cs#L239) | 1 | — | — |
| CodeSelectionTests | [FilePreview_CopiesPartialLinesAndOriginalWhitespace](../tests/Branches.Tests/DiffAndEditor/CodeSelectionTests.cs#L27) | 2 | — | — |
| CodeSelectionTests | [FilePreview_AutoScrollKeepsTheSelectionAcrossVirtualizedRows](../tests/Branches.Tests/DiffAndEditor/CodeSelectionTests.cs#L60) | 1 | — | — |
| CodeSelectionTests | [Diff_CopiesCodeRowsWithoutHeadersOrMissingCells](../tests/Branches.Tests/DiffAndEditor/CodeSelectionTests.cs#L101) | 2 | — | — |
| CodeSelectionTests | [IgnoringWhitespace_SplitDiffCopiesOriginalContextFromEachSide](../tests/Branches.Tests/DiffAndEditor/CodeSelectionTests.cs#L143) | 2 | — | — |
| CodeSelectionTests | [IgnoringWhitespace_DraftDiffUsesOriginalContextInBothColumns](../tests/Branches.Tests/DiffAndEditor/CodeSelectionTests.cs#L192) | 1 | — | — |
| CodeSelectionTests | [SplitDiff_DragBeyondColumnScrollsAndCopiesNewlyRevealedTextFromThatColumn](../tests/Branches.Tests/DiffAndEditor/CodeSelectionTests.cs#L203) | 1 | — | — |
| CommitDetailsParserTests | [Fields_AreParsed](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L102) | 1 | — | — |
| CommitDetailsParserTests | [MergeCommit_HasSeveralParents](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L119) | 1 | — | — |
| CommitDetailsParserTests | [RootCommit_HasNoParents](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L129) | 1 | — | — |
| CommitDetailsParserTests | [EmptyBody_IsAnEmptyString](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L135) | 1 | — | — |
| CommitDetailsParserTests | [BodyMayContainTheFieldSeparatorLookalikes_AndKeepsEverythingAfterTheSubject](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L141) | 1 | — | — |
| CommitDetailsParserTests | [GarbageInput_GivesNull](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L149) | 1 | — | — |
| CommitDetailsParserTests | [FilesArePassedThrough](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L156) | 1 | — | — |
| DetachedWorkingEditorTests | [ProjectSwitchAllowsKeepingDiscardingOrRetryingADetachedDraft](../tests/Branches.Tests/DiffAndEditor/DetachedWorkingEditorTests.cs#L29) | 4 | — | — |
| DetachedWorkingEditorTests | [WorkingComparisonFromBranchOrCommitEditsTheWorkingSide](../tests/Branches.Tests/DiffAndEditor/DetachedWorkingEditorTests.cs#L112) | 2 | — | — |
| DiffEditorNavigationTests | [NextChangeMovesTheActiveEditorToTheVisibleWorkingLine](../tests/Branches.Tests/DiffAndEditor/DiffEditorNavigationTests.cs#L27) | 2 | — | — |
| DiffEditorNavigationTests | [ImeUsesTheVisibleCaretAfterScrollingToAnotherHunk](../tests/Branches.Tests/DiffAndEditor/DiffEditorNavigationTests.cs#L47) | 2 | — | — |
| DiffEditorNavigationTests | [DeletionOnlyChangeReturnsFocusToTheList](../tests/Branches.Tests/DiffAndEditor/DiffEditorNavigationTests.cs#L76) | 2 | — | — |
| DiffEditorNavigationTests | [EnterFromTheListStartsEditingTheSelectedChange](../tests/Branches.Tests/DiffAndEditor/DiffEditorNavigationTests.cs#L94) | 2 | — | — |
| DiffEditorNavigationTests | [RestoringTheActiveHunkKeepsItsCaretAndAllowsTheNextEdit](../tests/Branches.Tests/DiffAndEditor/DiffEditorNavigationTests.cs#L117) | 4 | — | — |
| DiffEditorNavigationTests | [RetainedContextUsesBaseLineNumbersAfterAnEarlierInsertion](../tests/Branches.Tests/DiffAndEditor/DiffEditorNavigationTests.cs#L159) | 1 | — | — |
| DiffEditorNavigationTests | [AHiddenLineOutsideTheEditingRangeStaysCollapsedOnRerender](../tests/Branches.Tests/DiffAndEditor/DiffEditorNavigationTests.cs#L182) | 1 | — | — |
| DiffEditorNavigationTests | [AutosavePreservesManualScrollWhileCaretIsOffscreen](../tests/Branches.Tests/DiffAndEditor/DiffEditorNavigationTests.cs#L200) | 4 | — | — |
| DiffEditorNavigationTests | [EditingACommitDiffKeepsTheWorkingRowInPlaceWhileHunkSelectionIsUnavailable](../tests/Branches.Tests/DiffAndEditor/DiffEditorNavigationTests.cs#L262) | 2 | — | — |
| DiffRowBuilderTests | [Unified_HasAHeaderRowPerHunkAndOneRowPerLine](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L15) | 1 | — | — |
| DiffRowBuilderTests | [SideBySide_ContextRowsShowOldNumbersOnTheLeftAndNewOnTheRight](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L35) | 1 | — | — |
| DiffRowBuilderTests | [SideBySide_PairsRemovedWithAddedInOrder](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L49) | 1 | — | — |
| DiffRowBuilderTests | [SideBySide_ExtraRemovedLines_LeaveTheRightSideEmpty](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L61) | 1 | — | — |
| DiffRowBuilderTests | [SideBySide_ExtraAddedLines_LeaveTheLeftSideEmpty](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L72) | 1 | — | — |
| DiffRowBuilderTests | [SideBySide_PureAddition_HasNoLeftCells](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L82) | 1 | — | — |
| DiffRowBuilderTests | [SideBySide_RemovalAfterAnAddition_StartsANewBlock](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L91) | 1 | — | — |
| DiffRowBuilderTests | [SideBySide_ContextBetweenBlocks_SeparatesThem](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L104) | 1 | — | — |
| DiffRowBuilderTests | [NoNewlineMarker_TravelsToTheCell](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L115) | 1 | — | — |
| DiffRowBuilderTests | [ChangeStarts_AreTheFirstRowsOfEachBlockOfChanges](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L124) | 1 | — | — |
| DiffRowBuilderTests | [ChangeStarts_AreEmptyForContextOnlyAndForAnEmptyDocument](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L135) | 1 | — | — |
| DiffRowBuilderTests | [ChangeStarts_TreatHunkHeadersAsASeparatorBetweenBlocks](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L142) | 1 | — | — |
| DiffScrollTests | [SideBySide_LongLines_ScrollBothHalvesTogether](../tests/Branches.Tests/DiffAndEditor/DiffScrollTests.cs#L60) | 1 | — | — |
| DiffScrollTests | [Screenshot_ScrolledDiff](../tests/Branches.Tests/DiffAndEditor/DiffScrollTests.cs#L83) | — | 1 | — |
| DiffScrollTests | [ShiftWheel_ScrollsHorizontally_PlainWheelDoesNot](../tests/Branches.Tests/DiffAndEditor/DiffScrollTests.cs#L98) | 1 | — | — |
| DiffScrollTests | [Unified_HasOneScrollBar_AndResetsWhenModeChanges](../tests/Branches.Tests/DiffAndEditor/DiffScrollTests.cs#L117) | 1 | — | — |
| DiffScrollTests | [FileView_LongLines_CanBeScrolled](../tests/Branches.Tests/DiffAndEditor/DiffScrollTests.cs#L130) | 1 | — | — |
| DiffViewModelTests | [Load_BuildsBothModesAndASummary](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L178) | 1 | — | — |
| DiffViewModelTests | [SideBySide_IsTheDefaultViewAndSwitchingShowsTheOtherList](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L195) | 1 | — | — |
| DiffViewModelTests | [BinaryFile_ExplainsInsteadOfShowingNothing](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L209) | 1 | — | — |
| DiffViewModelTests | [TooLargeDiff_ExplainsAndPointsToAnExternalEditor](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L222) | 1 | — | — |
| DiffViewModelTests | [PureRename_SaysTheContentIsUnchanged](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L234) | 1 | — | — |
| DiffViewModelTests | [EmptyDiffWithIgnoredWhitespace_ExplainsWhy](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L245) | 1 | — | — |
| DiffViewModelTests | [IgnoreWhitespace_AndFullFile_ReloadWithTheMatchingRequest](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L257) | 1 | — | — |
| DiffViewModelTests | [GitFailure_IsShownAsAnErrorAndClearsTheRows](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L273) | 1 | — | — |
| DiffViewModelTests | [ChangeNavigation_WalksTheBlocksAndWrapsAround](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L290) | 1 | — | — |
| DiffViewModelTests | [PreviousChange_FromTheStart_GoesToTheLastBlock](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L309) | 1 | — | — |
| DiffViewModelTests | [ChangeNavigation_FollowsTheCurrentMode](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L320) | 1 | — | — |
| DiffViewModelTests | [Navigation_WithoutChanges_DoesNothing](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L333) | 1 | — | — |
| DiffViewModelTests | [StaleResponse_DoesNotReplaceTheFresherOne](../tests/Branches.Tests/DiffAndEditor/DiffViewModelTests.cs#L347) | 1 | — | — |
| FileAnnotationsUiTests | [WorkingPreviewShowsPreviousTextAndOpensTheCommitForAnAnnotatedLine](../tests/Branches.Tests/DiffAndEditor/FileAnnotationsUiTests.cs#L27) | 2 | — | — |
| FilePreviewWindowTests | [DiffFiles_ReuseTheWindowAndKeepItsGeometryAndDisplayOptions](../tests/Branches.Tests/DiffAndEditor/FilePreviewWindowTests.cs#L42) | 1 | — | — |
| FilePreviewWindowTests | [ReplacingAnUnfinishedDiff_CancelsTheOldReadAndKeepsTheLatestFile](../tests/Branches.Tests/DiffAndEditor/FilePreviewWindowTests.cs#L89) | 1 | — | — |
| FilePreviewWindowTests | [SettingCanChangeAtRuntime_AndClosedWindowsAreRecreated](../tests/Branches.Tests/DiffAndEditor/FilePreviewWindowTests.cs#L114) | 1 | — | — |
| FilePreviewWindowTests | [RevisionFiles_ReuseTheWindowAndReplaceContentAndTitle](../tests/Branches.Tests/DiffAndEditor/FilePreviewWindowTests.cs#L140) | 1 | — | — |
| FilePreviewWindowTests | [RevisionFiles_NewWindowPreferenceCreatesIndependentViews](../tests/Branches.Tests/DiffAndEditor/FilePreviewWindowTests.cs#L168) | 1 | — | — |
| FilePreviewWindowTests | [MainWindowAndComparison_ShareThePreviewAndRespectSettingsImmediately](../tests/Branches.Tests/DiffAndEditor/FilePreviewWindowTests.cs#L193) | 1 | — | — |
| FilePreviewWindowTests | [RevisionBrowser_UsesTheSharedFilePreview](../tests/Branches.Tests/DiffAndEditor/FilePreviewWindowTests.cs#L232) | 1 | — | — |
| FilePreviewWindowTests | [PreloadedDiff_ResetsUnavailableGitOptionsOnReplacement](../tests/Branches.Tests/DiffAndEditor/FilePreviewWindowTests.cs#L256) | 1 | — | — |
| FilePreviewWindowTests | [FileListSelectors_SynchronizeAndControlTheNextPreview](../tests/Branches.Tests/DiffAndEditor/FilePreviewWindowTests.cs#L280) | 1 | — | — |
| FilePreviewWindowTests | [SettingsCheckbox_UpdatesThePreferenceWithoutRestart](../tests/Branches.Tests/DiffAndEditor/FilePreviewWindowTests.cs#L308) | 1 | — | — |
| FileViewingSettingsTests | [PreferenceSurvivesSaveAndLoad](../tests/Branches.Tests/DiffAndEditor/FilePreviewWindowTests.cs#L352) | 2 | — | — |
| FileViewingSettingsTests | [OldOrNullSettings_DefaultToReusingWindows](../tests/Branches.Tests/DiffAndEditor/FilePreviewWindowTests.cs#L362) | 2 | — | — |
| InlineProjectFileTests | [WorkingCopyKeepsHighlightedRowsWhileTypingAndAutosaves](../tests/Branches.Tests/DiffAndEditor/InlineProjectFileTests.cs#L38) | 2 | — | — |
| InlineProjectFileTests | [NavigationFlushesEditsAndOffersToKeepOrDiscardAfterAConflict](../tests/Branches.Tests/DiffAndEditor/InlineProjectFileTests.cs#L93) | 1 | — | — |
| InlineProjectFileTests | [InlineEditSavesWorkingFileWithItsEncodingAndLineEndings](../tests/Branches.Tests/DiffAndEditor/InlineProjectFileTests.cs#L196) | 2 | — | — |
| InlineProjectFileTests | [InlineEditKeepsDraftWhenTheFileChangesOnDisk](../tests/Branches.Tests/DiffAndEditor/InlineProjectFileTests.cs#L253) | 1 | — | — |
| InlineProjectFileTests | [FilesReplaceHistory_PreviewStaysInline_AndNewWindowsAreExplicit](../tests/Branches.Tests/DiffAndEditor/InlineProjectFileTests.cs#L313) | 1 | — | — |
| IntraLineDiffTests | [ChangedWord_IsTheOnlyRange](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L196) | 1 | — | — |
| IntraLineDiffTests | [InsertedWords_AreMarkedOnlyOnTheNewSide](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L204) | 1 | — | — |
| IntraLineDiffTests | [IdenticalOrEmptyLines_HaveNoRanges](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L213) | 1 | — | — |
| IntraLineDiffTests | [RewrittenLine_IsNotHighlightedPieceByPiece](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L221) | 1 | — | — |
| IntraLineDiffTests | [WhitespaceBetweenTwoChangedPieces_JoinsThemIntoOneRange](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L229) | 1 | — | — |
| IntraLineDiffTests | [VeryLongLines_UseCommonPrefixAndSuffix_WithoutBlowingUp](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L236) | 1 | — | — |
| IntraLineDiffTests | [TokenDenseLongLinesUseTheSameRangesWithoutCopyingEachToken](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L253) | 1 | — | — |
| IntraLineDiffTests | [Ranges_StayInsideTheText](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L270) | 1 | — | — |
| LanguageDetectionTests | [ForPath_KnownTypes](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L22) | 13 | — | — |
| LanguageDetectionTests | [ForPath_UnknownTypesAreNotHighlighted](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L30) | 5 | — | — |
| LanguageDetectionTests | [PlainCss_DoesNotTreatDoubleSlashAsComment_ButScssDoes](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L33) | 1 | — | — |
| LiveDiffProjectionTests | [CharacterEditReusesUnchangedRowsInBothLayouts](../tests/Branches.Tests/DiffAndEditor/LiveDiffProjectionTests.cs#L17) | 1 | — | — |
| LiveDiffProjectionTests | [TypingInAWholeFileDiffReplacesOnlyChangedListItemsInBothLayouts](../tests/Branches.Tests/DiffAndEditor/LiveDiffProjectionTests.cs#L31) | 1 | — | — |
| LiveDiffProjectionTests | [ShiftedRowsReuseRunsAfterTheMultilineCommentEnds](../tests/Branches.Tests/DiffAndEditor/LiveDiffProjectionTests.cs#L77) | 1 | — | — |
| LiveDiffProjectionTests | [SuccessiveDraftsMatchFreshProjectionWhenOptionsAndBaseChange](../tests/Branches.Tests/DiffAndEditor/LiveDiffProjectionTests.cs#L102) | 1 | — | — |
| LongLineEditorInputTests | [LongLineShapesBoundedEditingContext](../tests/Branches.Tests/DiffAndEditor/LongLineEditorInputTests.cs#L19) | 2 | — | — |
| LongLineEditorInputTests | [LongLineNavigationUsesDocumentCaretOffsets](../tests/Branches.Tests/DiffAndEditor/LongLineEditorInputTests.cs#L40) | 1 | — | — |
| LongLineEditorInputTests | [HorizontalEditingKeepsTheLongLineLayoutBounded](../tests/Branches.Tests/DiffAndEditor/LongLineEditorInputTests.cs#L85) | 1 | — | — |
| LongLineEditorInputTests | [LongLineBoundaryNavigationDoesNotShapeTheWholeLine](../tests/Branches.Tests/DiffAndEditor/LongLineEditorInputTests.cs#L125) | 4 | — | — |
| LongLineEditorInputTests | [LongLineSupportsImeTabAndUndoAtTheNativeCaret](../tests/Branches.Tests/DiffAndEditor/LongLineEditorInputTests.cs#L157) | 1 | — | — |
| MacWorkingTreeMetadataTests | [SaveCopiesTheMacAclAndExtendedAttribute](../tests/Branches.Tests/DiffAndEditor/MacWorkingTreeMetadataTests.cs#L14) | 1 | — | 1 |
| MacWorkingTreeMetadataTests | [SavePreservesTheDisplacedFileWhenItsMacMetadataChanges](../tests/Branches.Tests/DiffAndEditor/MacWorkingTreeMetadataTests.cs#L39) | 2 | — | 2 |
| NameStatusParserTests | [SimpleStatuses_AreParsed](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L29) | 1 | — | — |
| NameStatusParserTests | [RenameAndCopy_CarryBothPathsAndSimilarity](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L42) | 1 | — | — |
| NameStatusParserTests | [UnicodeAndSpacesInPaths_AreKeptAsIs](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L52) | 1 | — | — |
| NameStatusParserTests | [RareStatuses_AreMapped](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L66) | 3 | — | — |
| NameStatusParserTests | [FileInTheRoot_HasNoDirectory](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L72) | 1 | — | — |
| NameStatusParserTests | [TruncatedOutput_DoesNotThrowAndKeepsWhatIsComplete](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L81) | 1 | — | — |
| NameStatusParserTests | [EmptyOutput_GivesNoFiles](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L89) | 1 | — | — |
| RunBuilderTests | [AdjacentRunsOfTheSameKind_AreMerged](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L283) | 1 | — | — |
| RunBuilderTests | [CoalescingALongLineDoesNotAllocateABoundaryForEveryToken](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L290) | 1 | — | — |
| RunBuilderTests | [TokenKindsAndChangedRanges_BothCutTheText](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L305) | 1 | — | — |
| RunBuilderTests | [ChangedRanges_AreIgnoredWithoutAChangeKind](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L319) | 1 | — | — |
| RunBuilderTests | [Tabs_AreAlwaysExpanded_AndWhitespaceIsShownOnRequest](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L326) | 1 | — | — |
| RunBuilderTests | [EmptyText_HasNoRuns](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L335) | 1 | — | — |
| RunBuilderTests | [OutOfRangeTokens_AreClamped](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L342) | 1 | — | — |
| SyntaxHighlighterTests | [Keywords_Strings_Numbers_AndComments_AreSeparated](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L53) | 1 | — | — |
| SyntaxHighlighterTests | [Strings_HandleEscapedQuotes_AndUnterminatedStrings](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L63) | 1 | — | — |
| SyntaxHighlighterTests | [KeywordsInsideWordsAndIdentifiers_AreNotKeywords](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L74) | 1 | — | — |
| SyntaxHighlighterTests | [BlockComments_CarryAcrossLines_AndEndWhereTheyEnd](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L83) | 1 | — | — |
| SyntaxHighlighterTests | [BlockCommentState_DoesNotLeakIntoANewSequence](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L96) | 1 | — | — |
| SyntaxHighlighterTests | [Php_VariablesAndCaseInsensitiveKeywords](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L104) | 1 | — | — |
| SyntaxHighlighterTests | [Php_HashStartsALineComment](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L113) | 1 | — | — |
| SyntaxHighlighterTests | [Markup_TagsAndAttributes](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L120) | 1 | — | — |
| SyntaxHighlighterTests | [Markup_HtmlCommentIsABlockComment](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L129) | 1 | — | — |
| SyntaxHighlighterTests | [Css_AtRulesAndHexColors](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L139) | 1 | — | — |
| SyntaxHighlighterTests | [Numbers_DecimalsAndSuffixes_AreOneToken](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L149) | 1 | — | — |
| SyntaxHighlighterTests | [Sql_KeywordsAreCaseInsensitive_AndDashesAreComments](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L156) | 1 | — | — |
| SyntaxHighlighterTests | [NoLanguage_ReturnsPlainLines_AndEmptyLinesHaveNoTokens](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L164) | 1 | — | — |
| SyntaxHighlighterTests | [Tokens_AlwaysCoverTheWholeLine_WithoutGapsOrOverlaps](../tests/Branches.Tests/DiffAndEditor/HighlightTests.cs#L179) | 7 | — | — |
| UnifiedDiffParserTests | [Modification_HasLineNumbersOnBothSides](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L180) | 1 | — | — |
| UnifiedDiffParserTests | [NewFile_NumbersLinesFromOneAndHasNoOldNumbers](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L199) | 1 | — | — |
| UnifiedDiffParserTests | [DeletedFile_HasOnlyRemovedLines](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L208) | 1 | — | — |
| UnifiedDiffParserTests | [SeveralHunks_RestartNumbering](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L218) | 1 | — | — |
| UnifiedDiffParserTests | [NoNewlineMarker_IsAttachedToThePreviousLine](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L229) | 1 | — | — |
| UnifiedDiffParserTests | [BinaryFiles_AreFlaggedWithoutHunks](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L240) | 1 | — | — |
| UnifiedDiffParserTests | [WindowsLineEndings_AreTrimmedFromTheText](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L250) | 1 | — | — |
| UnifiedDiffParserTests | [BlankContextLine_WithOrWithoutItsLeadingSpace_StaysContext](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L258) | 1 | — | — |
| UnifiedDiffParserTests | [ContentLookingLikeFileHeaders_InsideAHunk_IsStillContent](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L270) | 1 | — | — |
| UnifiedDiffParserTests | [PureRename_HasNoHunksAndIsEmpty](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L281) | 1 | — | — |
| UnifiedDiffParserTests | [HunkHeaderWithoutCounts_IsUnderstood](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L290) | 1 | — | — |
| UnifiedDiffParserTests | [OnlyTheFirstFileIsParsed](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L299) | 1 | — | — |
| UnifiedDiffParserTests | [EmptyInput_IsAnEmptyDocument](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L309) | 2 | — | — |
| UnifiedDiffParserTests | [Indentation_AndTabsInContent_ArePreserved](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L315) | 1 | — | — |
| UnifiedDiffParserTests | [TrailingNewlineOfTheOutput_DoesNotCreateAPhantomLine](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L323) | 1 | — | — |
| WorkingEditorPasteTests | [PasteUsesTheWorkingFilesLineEndingAndCanBeUndone](../tests/Branches.Tests/DiffAndEditor/WorkingEditorPasteTests.cs#L29) | 4 | — | — |
| WorkingEditorPasteTests | [PasteMenuUsesTheClickedPositionOrSelectionInAWorkingFile](../tests/Branches.Tests/DiffAndEditor/WorkingEditorPasteTests.cs#L100) | 2 | — | — |
| WorkingEditorPasteTests | [PendingClipboardReadCannotPasteIntoAnotherWorkingFile](../tests/Branches.Tests/DiffAndEditor/WorkingEditorPasteTests.cs#L171) | 2 | — | — |
| WorkingFileCrashRecoveryTests | [PlainFolderStagesDisplacedFileUnderApplicationData](../tests/Branches.Tests/DiffAndEditor/WorkingFileCrashRecoveryTests.cs#L10) | 1 | — | — |
| WorkingFileCrashRecoveryTests | [GitRepositoryKeepsTheDisplacedFileInItsAdministrativeDirectory](../tests/Branches.Tests/DiffAndEditor/WorkingFileCrashRecoveryTests.cs#L36) | 2 | — | — |
| WorkingFileCrashRecoveryTests | [SaveDoesNotReuseAStageAfterItsOwnershipFileWasRemoved](../tests/Branches.Tests/DiffAndEditor/WorkingFileCrashRecoveryTests.cs#L65) | 1 | — | — |
| WorkingFileCrashRecoveryTests | [ReopenReportsLateExternalWritesInAnAbandonedBackup](../tests/Branches.Tests/DiffAndEditor/WorkingFileCrashRecoveryTests.cs#L93) | 1 | — | — |
| WorkingFileCrashRecoveryTests | [ReopenReportsThePreparedDraftBeforeTheExchange](../tests/Branches.Tests/DiffAndEditor/WorkingFileCrashRecoveryTests.cs#L113) | 2 | — | — |
| WorkingFileCrashRecoveryTests | [ReopenDoesNotClaimAnotherRunningInstancesRecovery](../tests/Branches.Tests/DiffAndEditor/WorkingFileCrashRecoveryTests.cs#L135) | 1 | — | — |
| WorkingFileCrashRecoveryTests | [ReopenIgnoresAJournalInAPublicDirectory](../tests/Branches.Tests/DiffAndEditor/WorkingFileCrashRecoveryTests.cs#L150) | 1 | — | — |
| WorkingFileCrashRecoveryTests | [ReopenCanReclaimAnUnchangedDisplacedFileUnderALease](../tests/Branches.Tests/DiffAndEditor/WorkingFileCrashRecoveryTests.cs#L163) | 1 | — | — |
| WorkingFileCrashRecoveryTests | [AutosavePressureDoesNotUnlinkAnUnleasedBackupThatStillHasAWriter](../tests/Branches.Tests/DiffAndEditor/WorkingFileCrashRecoveryTests.cs#L180) | 1 | — | — |
| WorkingFileCrashRecoveryTests | [UnleasedBudgetIncludesACopyFromAnEarlierSession](../tests/Branches.Tests/DiffAndEditor/WorkingFileCrashRecoveryTests.cs#L214) | 2 | — | — |
| WorkingFileImeTests | [FilePanelReportsTheVisibleCaretAfterHorizontalScrollAndKeepsNativeComposition](../tests/Branches.Tests/DiffAndEditor/WorkingFileImeTests.cs#L24) | 1 | — | — |
| WorkingFilePreviewTests | [PreviewReadsWorkingCopy_AndReportsMissingFile](../tests/Branches.Tests/DiffAndEditor/WorkingFilePreviewTests.cs#L27) | 1 | — | — |
| WorkingFilePreviewTests | [SingleCharacterEditDoesNotAllocateHighlightingForTheWholeFile](../tests/Branches.Tests/DiffAndEditor/WorkingFilePreviewTests.cs#L44) | 1 | — | — |
| WorkingFilePreviewTests | [IncrementalEditsMatchFullHighlightingAcrossMixedEndingsAndCommentBoundaries](../tests/Branches.Tests/DiffAndEditor/WorkingFilePreviewTests.cs#L65) | 1 | — | — |
| WorkingFilePreviewTests | [IncrementalEditsRemapSavedGitAnnotationsWhenLinesMove](../tests/Branches.Tests/DiffAndEditor/WorkingFilePreviewTests.cs#L106) | 1 | — | — |
| WorkingFilePreviewTests | [SavingAnEmptyWorkingFileShowsItsDeletionMarker](../tests/Branches.Tests/DiffAndEditor/WorkingFilePreviewTests.cs#L142) | 1 | — | — |
| WorkingFilePreviewTests | [WorkingDiffEditsInPlace_AndAutosavesWithoutStaging](../tests/Branches.Tests/DiffAndEditor/WorkingFilePreviewTests.cs#L173) | 2 | — | — |
| WorkingFilePreviewTests | [WorkingDiff_FlushesBeforeCommit](../tests/Branches.Tests/DiffAndEditor/WorkingFilePreviewTests.cs#L251) | 1 | — | — |
| WorkingFilePreviewTests | [WorkingDiff_SavingAFileThatMatchesHeadRefreshesTheCommitPanel](../tests/Branches.Tests/DiffAndEditor/WorkingFilePreviewTests.cs#L300) | 1 | — | — |
| WorkingFilePreviewTests | [Commit_DoesNotRequireSavingAnExcludedDraft](../tests/Branches.Tests/DiffAndEditor/WorkingFilePreviewTests.cs#L324) | 1 | — | — |
| WorkingFilePreviewTests | [WorkingDiff_ConcurrentSaveRequestsShareTheQueuedWrite](../tests/Branches.Tests/DiffAndEditor/WorkingFilePreviewTests.cs#L373) | 1 | — | — |
| WorkingFilePreviewTests | [LiveDiffKeepsSeparatedHunksAndWorkingLineNumbers](../tests/Branches.Tests/DiffAndEditor/WorkingFilePreviewTests.cs#L406) | 1 | — | — |
| WorkingFilePreviewTests | [WorkingFileEditRefusesToOverwriteExternalChanges](../tests/Branches.Tests/DiffAndEditor/WorkingFilePreviewTests.cs#L426) | 1 | — | — |
| WorkingFilePreviewTests | [GoToFileFromCommitDiffRevealsTheRightRepositoryAndOpensTheSelectedLine](../tests/Branches.Tests/DiffAndEditor/WorkingFilePreviewTests.cs#L439) | 1 | — | — |
| WorkingFilePreviewTests | [WorkingAndRevisionFilesSharePreviewWindow_AndImageLimitsApply](../tests/Branches.Tests/DiffAndEditor/WorkingFilePreviewTests.cs#L540) | 1 | — | — |
| WorkingFilePreviewTests | [ExplicitNewWindowDoesNotBecomeTheSharedHistoryPreview](../tests/Branches.Tests/DiffAndEditor/WorkingFilePreviewTests.cs#L567) | 1 | — | — |
| WorkingStatusParserTests | [ShortStatusCodes_AreSkippedAndReadingContinues](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L12) | 3 | — | — |
| WorkingStatusParserTests | [TruncatedRename_DoesNotProduceAChangeWithoutItsOriginalPath](../tests/Branches.Tests/DiffAndEditor/ChangeParsersTests.cs#L20) | 1 | — | — |
| WorkingTreeFileTests | [MoveWithoutReplacingPreservesFilesAtLongPaths](../tests/Branches.Tests/DiffAndEditor/WorkingTreeFileTests.cs#L12) | 1 | — | — |
| WorkingTreeFileTests | [RefusesToReadANamedPipeWithoutWaitingForAWriter](../tests/Branches.Tests/DiffAndEditor/WorkingTreeFileTests.cs#L39) | 4 | — | — |
| WorkingTreeFileTests | [SavingRetainsTheFileAclAndExtendedAttributes](../tests/Branches.Tests/DiffAndEditor/WorkingTreeFileTests.cs#L76) | 1 | — | — |
| WorkingTreeFileTests | [AutosavePreservesAnExternalEditThatArrivesDuringReplacement](../tests/Branches.Tests/DiffAndEditor/WorkingTreeFileTests.cs#L123) | 2 | — | — |
| WorkingTreeFileTests | [AutosaveRetainsLateWritesThroughAnOpenDescriptor](../tests/Branches.Tests/DiffAndEditor/WorkingTreeFileTests.cs#L153) | 1 | — | — |
| WorkingTreeFileTests | [RepeatedAutosavesReleaseOldUnchangedInodesWithoutAConflict](../tests/Branches.Tests/DiffAndEditor/WorkingTreeFileTests.cs#L179) | 1 | — | — |
| WorkingTreeFileTests | [AutosaveKeepsAStillWritableInodePastCleanupLimits](../tests/Branches.Tests/DiffAndEditor/WorkingTreeFileTests.cs#L202) | 2 | — | — |
| WorkingTreeFileTests | [AutosaveKeepsAStillWritableMappingAfterItsFileDescriptorCloses](../tests/Branches.Tests/DiffAndEditor/WorkingTreeFileTests.cs#L235) | 1 | — | — |
| WorkingTreeFileTests | [AutosaveWaitsForAWriterToCloseWhenAllRecoverySlotsAreOccupied](../tests/Branches.Tests/DiffAndEditor/WorkingTreeFileTests.cs#L266) | 1 | — | — |
| WorkingTreeFileTests | [LinuxReadLeaseReportsAContendingOpenAndReleasesAfterAnException](../tests/Branches.Tests/DiffAndEditor/WorkingTreeFileTests.cs#L303) | 1 | — | — |
| WorkingTreeFileTests | [AutosaveProtectsOpenWritersWhenSystemTempIsOnAnotherVolume](../tests/Branches.Tests/DiffAndEditor/WorkingTreeFileTests.cs#L331) | 2 | — | — |
| WorkingTreeFileTests | [AutosavePreservesAnAttributeChangeEvenWhenTheFileBytesAreUnchanged](../tests/Branches.Tests/DiffAndEditor/WorkingTreeFileTests.cs#L375) | 1 | — | — |
| WorkingTreeFileTests | [AutosaveCanRetryAfterAWindowReleasesAnOrdinarySharingLock](../tests/Branches.Tests/DiffAndEditor/WorkingTreeFileTests.cs#L414) | 1 | — | 1 |
| WorkingTreeFileTests | [AttributeNamesPreserveRawBytesAndNullTerminators](../tests/Branches.Tests/DiffAndEditor/WorkingTreeFileTests.cs#L452) | 1 | — | — |

### History

Методов — 158, случаев Core — 186, UiAudit — 1. [Папка с тестами](../tests/Branches.Tests/History)

| Класс | Метод | Core | UiAudit | Пропуск |
|---|---|---:|---:|---:|
| BulkObservableCollectionTests | [AddRange_RaisesOneNotificationWithAllItems](../tests/Branches.Tests/History/LogViewModelTests.cs#L570) | 1 | — | — |
| BulkObservableCollectionTests | [ReplaceAll_RaisesOneReset](../tests/Branches.Tests/History/LogViewModelTests.cs#L586) | 1 | — | — |
| BulkObservableCollectionTests | [AddingNothing_RaisesNothing](../tests/Branches.Tests/History/LogViewModelTests.cs#L600) | 1 | — | — |
| CommitDateFormatterTests | [Today_ShowsOnlyTime](../tests/Branches.Tests/History/LogViewModelTests.cs#L547) | 1 | — | — |
| CommitDateFormatterTests | [Yesterday_IsNamed](../tests/Branches.Tests/History/LogViewModelTests.cs#L551) | 1 | — | — |
| CommitDateFormatterTests | [Older_ShowsFullDate](../tests/Branches.Tests/History/LogViewModelTests.cs#L555) | 1 | — | — |
| CommitDateFormatterTests | [LateEveningYesterday_IsNotToday](../tests/Branches.Tests/History/LogViewModelTests.cs#L559) | 1 | — | — |
| CommitDateFormatterTests | [FutureDate_DoesNotCrash](../tests/Branches.Tests/History/LogViewModelTests.cs#L563) | 1 | — | — |
| GraphLayoutTests | [LinearHistory_StaysInOneColumnWithOneColor](../tests/Branches.Tests/History/GraphLayoutTests.cs#L16) | 1 | — | — |
| GraphLayoutTests | [LocalEdgeKeepsItsHighlightAcrossPagesAndEndsAtThePublishedNode](../tests/Branches.Tests/History/GraphLayoutTests.cs#L26) | 1 | — | — |
| GraphLayoutTests | [MergedBranch_UsesSecondColumnAndGetsItsOwnColor](../tests/Branches.Tests/History/GraphLayoutTests.cs#L42) | 1 | — | — |
| GraphLayoutTests | [FirstParentLine_KeepsTheColorOfItsLane](../tests/Branches.Tests/History/GraphLayoutTests.cs#L54) | 1 | — | — |
| GraphLayoutTests | [OctopusMerge_FansOutIntoThreeColumns](../tests/Branches.Tests/History/GraphLayoutTests.cs#L63) | 1 | — | — |
| GraphLayoutTests | [TwoBranchesForkedFromTheSameCommit_BothJoinItsRow](../tests/Branches.Tests/History/GraphLayoutTests.cs#L74) | 1 | — | — |
| GraphLayoutTests | [CrissCrossMerges_KeepEveryLineConnected](../tests/Branches.Tests/History/GraphLayoutTests.cs#L84) | 1 | — | — |
| GraphLayoutTests | [ManyTipsOfTheSameParent_CollapseIntoOneLaneInsteadOfWideningTheGraph](../tests/Branches.Tests/History/GraphLayoutTests.cs#L94) | 1 | — | — |
| GraphLayoutTests | [ParentMissingFromTheLog_KeepsItsLaneOpenInsteadOfBreakingTheGraph](../tests/Branches.Tests/History/GraphLayoutTests.cs#L105) | 1 | — | — |
| GraphLayoutTests | [TrunkStaysInTheLeftColumn_WhenTheFeatureLaneIsOnTheRight](../tests/Branches.Tests/History/GraphLayoutTests.cs#L116) | 1 | — | — |
| GraphLayoutTests | [ShiftingLane_TakesTheColorOfTheTrunk](../tests/Branches.Tests/History/GraphLayoutTests.cs#L127) | 1 | — | — |
| GraphLayoutTests | [RootCommit_ClosesItsLane](../tests/Branches.Tests/History/GraphLayoutTests.cs#L136) | 1 | — | — |
| GraphLayoutTests | [IndependentRoots_ReuseTheFreedColumn](../tests/Branches.Tests/History/GraphLayoutTests.cs#L146) | 1 | — | — |
| GraphLayoutTests | [LayoutDoesNotDependOnHowTheLogIsCutIntoPages](../tests/Branches.Tests/History/GraphLayoutTests.cs#L154) | 1 | — | — |
| GraphLayoutTests | [RandomHistories_NeverHaveBrokenOrOrphanLines](../tests/Branches.Tests/History/GraphLayoutTests.cs#L176) | 8 | — | — |
| GraphLayoutTests | [RandomHistories_FormerlyOpenLanesAreAlwaysClosedByTheirCommit](../tests/Branches.Tests/History/GraphLayoutTests.cs#L184) | 1 | — | — |
| GraphLayoutTests | [WideHistory_ColumnCountMatchesWhatWasUsed](../tests/Branches.Tests/History/GraphLayoutTests.cs#L195) | 1 | — | — |
| HistoryPlanTests | [WebUrl_IsBuiltFromTheRemote](../tests/Branches.Tests/History/HistoryPlanTests.cs#L31) | 10 | — | — |
| HistoryPlanTests | [WebUrl_RejectsSomethingThatIsNotAHash](../tests/Branches.Tests/History/HistoryPlanTests.cs#L35) | 1 | — | — |
| HistoryPlanTests | [Drop_KeepsOtherCommitsInOrder_AndRefusesToDropEverything](../tests/Branches.Tests/History/HistoryPlanTests.cs#L39) | 1 | — | — |
| HistoryPlanTests | [Squash_MovesSelectedCommitsUnderTheOldest_MessageOnTheLast](../tests/Branches.Tests/History/HistoryPlanTests.cs#L48) | 1 | — | — |
| HistoryPlanTests | [Fixup_GoesRightAfterTheTarget](../tests/Branches.Tests/History/HistoryPlanTests.cs#L58) | 1 | — | — |
| HistoryPlanTests | [GroupMessage_IsWrittenOnceAfterTheWholeGroup_SkippingDroppedCommits](../tests/Branches.Tests/History/HistoryPlanTests.cs#L68) | 1 | — | — |
| HistoryPlanTests | [RebaseDialogModel_ValidatesAndBuildsSteps](../tests/Branches.Tests/History/HistoryPlanTests.cs#L82) | 1 | — | — |
| HistoryPlanTests | [Screenshot_InteractiveRebaseDialog](../tests/Branches.Tests/History/HistoryPlanTests.cs#L115) | — | 1 | — |
| HistoryPlanTests | [Menu_EnablesHistoryItems_FromTheCommitContext](../tests/Branches.Tests/History/HistoryPlanTests.cs#L139) | 1 | — | — |
| HistoryRewriteTests | [History_IsListedOldestFirst_WithFullMessages](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L42) | 1 | — | — |
| HistoryRewriteTests | [UndoCommit_IsASoftReset_ChangesStayStaged](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L50) | 1 | — | — |
| HistoryRewriteTests | [UndoCommit_RefusesToUndoANewerHeadThanTheSelectedCommit](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L62) | 1 | — | — |
| HistoryRewriteTests | [UndoCommit_AtAShallowBoundaryPreservesTheBranch](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L75) | 1 | — | — |
| HistoryRewriteTests | [UndoCommit_AtTheActualRootLeavesItsFilesStaged](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L91) | 1 | — | — |
| HistoryRewriteTests | [UndoCommit_DetachedHeadDoesNotMoveTheBranch](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L102) | 1 | — | — |
| HistoryRewriteTests | [UndoCommit_AtADetachedRootPreservesHead](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L116) | 1 | — | — |
| HistoryRewriteTests | [EditMessage_OfHead_KeepsStagedChangesOutOfTheCommit](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L128) | 1 | — | — |
| HistoryRewriteTests | [EditMessage_RefusesToAmendANewerHeadThanTheSelectedCommit](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L140) | 1 | — | — |
| HistoryRewriteTests | [EditMessage_RefusesToAmendTheSameCommitOnADifferentBranch](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L153) | 1 | — | — |
| HistoryRewriteTests | [EditMessage_OfOlderCommit_RewritesOnlyItsMessage](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L166) | 1 | — | — |
| HistoryRewriteTests | [Drop_RemovesTheCommitsAndTheirChanges](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L178) | 1 | — | — |
| HistoryRewriteTests | [Squash_NonAdjacentCommits_IntoTheOldest_WithTheGivenMessage](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L189) | 1 | — | — |
| HistoryRewriteTests | [Fixup_PutsLocalChangesIntoTheCommit_KeepingItsMessage](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L203) | 1 | — | — |
| HistoryRewriteTests | [SquashInto_AlsoChangesTheMessage](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L219) | 1 | — | — |
| HistoryRewriteTests | [InteractiveRebase_Reorders_AndRewordsAfterAFixupGroup](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L232) | 1 | — | — |
| HistoryRewriteTests | [InteractiveRebase_RejectsAPlanThatOmitsANewerCommit](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L249) | 1 | — | — |
| HistoryRewriteTests | [InteractiveRebase_EditStep_StopsForAmending](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L265) | 1 | — | — |
| HistoryRewriteTests | [Reordering_ThatConflicts_StopsWithConflicts](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L280) | 1 | — | — |
| HistoryRewriteTests | [LocalChanges_SurviveTheRewrite](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L296) | 1 | — | — |
| HistoryRewriteTests | [Context_KnowsBranch_Merges_AndPushedCommits](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L307) | 1 | — | — |
| HistoryRewriteTests | [PushUpToHere_SendsOnlyTheCommitsUpToTheSelectedOne](../tests/Branches.Tests/History/HistoryRewriteTests.cs#L326) | 1 | — | — |
| LargeHistoryTests | [FirstPage_IsFastEvenOnALargeHistory](../tests/Branches.Tests/History/LargeHistoryTests.cs#L70) | 1 | — | — |
| LargeHistoryTests | [WholeHistory_PagedAndLaidOut_HasNoBrokenLines](../tests/Branches.Tests/History/LargeHistoryTests.cs#L85) | 1 | — | — |
| LargeHistoryTests | [EveryParentLinkInTheLog_IsPointingBackwardsInTheList](../tests/Branches.Tests/History/LargeHistoryTests.cs#L112) | 1 | — | — |
| LargeHistoryTests | [DeepPage_IsStillReadable](../tests/Branches.Tests/History/LargeHistoryTests.cs#L131) | 1 | — | — |
| LogIntegrationTests | [AllRefs_AreReturnedChildrenBeforeParents](../tests/Branches.Tests/History/LogIntegrationTests.cs#L34) | 1 | — | — |
| LogIntegrationTests | [PublicationFollowsRemoteAncestryAndRefreshesAlreadyLoadedPagesAfterPush](../tests/Branches.Tests/History/LogIntegrationTests.cs#L51) | 1 | — | — |
| LogIntegrationTests | [RefsAndTags_AreDecorated](../tests/Branches.Tests/History/LogIntegrationTests.cs#L86) | 1 | — | — |
| LogIntegrationTests | [State_KeepsExactNamesAndUpstreamWhenBranchTagAndRemoteNamesCollide](../tests/Branches.Tests/History/LogIntegrationTests.cs#L100) | 1 | — | — |
| LogIntegrationTests | [PushPreview_DoesNotTreatAnUpstreamLocalBranchAsARemote](../tests/Branches.Tests/History/LogIntegrationTests.cs#L121) | 1 | — | — |
| LogIntegrationTests | [Queries_KeepRealHeadSuffixedRefsAndHideTheRemoteAlias](../tests/Branches.Tests/History/LogIntegrationTests.cs#L140) | 1 | — | — |
| LogIntegrationTests | [Log_DecoratesTheCompleteBranchAndTagNamesContainingCommas](../tests/Branches.Tests/History/LogIntegrationTests.cs#L168) | 1 | — | — |
| LogIntegrationTests | [ResolveRevision_AcceptsGitBranchNamesWithPunctuationAndUnicode](../tests/Branches.Tests/History/LogIntegrationTests.cs#L181) | 1 | — | — |
| LogIntegrationTests | [Sha256CommitId_IsRecognizedInReferenceQueries](../tests/Branches.Tests/History/LogIntegrationTests.cs#L195) | 2 | — | — |
| LogIntegrationTests | [RecentBranches_KeepsA64HexBranchNameInASha1Repository](../tests/Branches.Tests/History/LogIntegrationTests.cs#L225) | 1 | — | — |
| LogIntegrationTests | [CommitQueries_PreserveControlCharactersInOrdinaryMetadata](../tests/Branches.Tests/History/LogIntegrationTests.cs#L239) | 4 | — | — |
| LogIntegrationTests | [Pages_AddUpToTheFullLogWithoutGapsOrDuplicates](../tests/Branches.Tests/History/LogIntegrationTests.cs#L279) | 1 | — | — |
| LogIntegrationTests | [ExactlyFullPage_DoesNotClaimThereIsMore](../tests/Branches.Tests/History/LogIntegrationTests.cs#L294) | 1 | — | — |
| LogIntegrationTests | [BranchFilter_LimitsHistoryToThatRef](../tests/Branches.Tests/History/LogIntegrationTests.cs#L305) | 1 | — | — |
| LogIntegrationTests | [TagFilter_AndHeadFilter_Work](../tests/Branches.Tests/History/LogIntegrationTests.cs#L315) | 1 | — | — |
| LogIntegrationTests | [TextFilter_IsPlainCaseInsensitiveTextNotARegex](../tests/Branches.Tests/History/LogIntegrationTests.cs#L324) | 1 | — | — |
| LogIntegrationTests | [AuthorFilter_MatchesNameFragment_IgnoringCase](../tests/Branches.Tests/History/LogIntegrationTests.cs#L336) | 1 | — | — |
| LogIntegrationTests | [DateFilter_CombinesSinceAndUntil](../tests/Branches.Tests/History/LogIntegrationTests.cs#L346) | 1 | — | — |
| LogIntegrationTests | [PathFilter_KeepsOnlyCommitsTouchingThePath_WithConsistentParents](../tests/Branches.Tests/History/LogIntegrationTests.cs#L358) | 1 | — | — |
| LogIntegrationTests | [OptionLikeInput_IsTreatedAsDataNotAsGitOptions](../tests/Branches.Tests/History/LogIntegrationTests.cs#L369) | 1 | — | — |
| LogIntegrationTests | [NonFullRefNames_AreRejected](../tests/Branches.Tests/History/LogIntegrationTests.cs#L385) | 3 | — | — |
| LogIntegrationTests | [DetachedHead_ShowsHeadMarkerWithoutCurrentBranch](../tests/Branches.Tests/History/LogIntegrationTests.cs#L393) | 1 | — | — |
| LogIntegrationTests | [State_ListsTagsAsTagKindWithFullRef](../tests/Branches.Tests/History/LogIntegrationTests.cs#L406) | 1 | — | — |
| LogIntegrationTests | [Unicode_SurvivesTheRoundTrip](../tests/Branches.Tests/History/LogIntegrationTests.cs#L419) | 1 | — | — |
| LogIntegrationTests | [InvalidPaging_IsRejected](../tests/Branches.Tests/History/LogIntegrationTests.cs#L430) | 1 | — | — |
| LogParserTests | [Commits_AreParsedWithParentsAuthorAndDate](../tests/Branches.Tests/History/LogParserTests.cs#L12) | 1 | — | — |
| LogParserTests | [SubjectsWithDelimiterLikeText_AreKeptIntact](../tests/Branches.Tests/History/LogParserTests.cs#L29) | 1 | — | — |
| LogParserTests | [EmptyOutput_GivesNoCommits](../tests/Branches.Tests/History/LogParserTests.cs#L37) | 1 | — | — |
| LogParserTests | [MalformedRecords_AreSkippedInsteadOfBreakingTheWholeLog](../tests/Branches.Tests/History/LogParserTests.cs#L44) | 1 | — | — |
| LogParserTests | [Decorations_AreSplitIntoKindsAndCurrentBranchIsMarked](../tests/Branches.Tests/History/LogParserTests.cs#L52) | 1 | — | — |
| LogParserTests | [DetachedHead_IsAHeadRefWithoutBranch](../tests/Branches.Tests/History/LogParserTests.cs#L67) | 1 | — | — |
| LogParserTests | [ServiceRefs_AreHidden](../tests/Branches.Tests/History/LogParserTests.cs#L78) | 3 | — | — |
| LogParserTests | [RemoteBranchNamedLikeLocalOne_StaysRemote](../tests/Branches.Tests/History/LogParserTests.cs#L84) | 1 | — | — |
| LogParserTests | [ShortHash_IsEightCharacters](../tests/Branches.Tests/History/LogParserTests.cs#L94) | 1 | — | — |
| LogParserTests | [LogQuery_KnowsWhetherItFilters](../tests/Branches.Tests/History/LogParserTests.cs#L102) | 1 | — | — |
| LogUiTests | [UnpushedGraphEdgesAreDashedWithTheSameColorAndThickness](../tests/Branches.Tests/History/LogUiTests.cs#L53) | 1 | — | — |
| LogUiTests | [FirstLoad_ShowsSkeletonRows_UntilCommitsArrive](../tests/Branches.Tests/History/LogUiTests.cs#L88) | 1 | — | — |
| LogUiTests | [TitleBarButtons_AreInteractive_NotDragArea](../tests/Branches.Tests/History/LogUiTests.cs#L123) | 1 | — | — |
| LogUiTests | [FullScreen_IsNotOffered_AndF11KeepsNormalOrMaximizedState](../tests/Branches.Tests/History/LogUiTests.cs#L135) | 1 | — | — |
| LogUiTests | [Rows_AreRenderedWithGraphCells](../tests/Branches.Tests/History/LogUiTests.cs#L171) | 1 | — | — |
| LogUiTests | [RefLabelsAndSubjects_AreShownInRows](../tests/Branches.Tests/History/LogUiTests.cs#L184) | 1 | — | — |
| LogUiTests | [RightArrow_SelectsParent_LeftArrow_SelectsChild](../tests/Branches.Tests/History/LogUiTests.cs#L198) | 1 | — | — |
| LogUiTests | [DownArrow_MovesSelectionThroughTheList](../tests/Branches.Tests/History/LogUiTests.cs#L212) | 1 | — | — |
| LogUiTests | [CtrlF_InsideTheLog_OpensProjectSearch](../tests/Branches.Tests/History/LogUiTests.cs#L223) | 1 | — | — |
| LogUiTests | [TypingInTheCommitSearch_UpdatesTheViewModelFilter](../tests/Branches.Tests/History/LogUiTests.cs#L236) | 1 | — | — |
| LogUiTests | [EscapeInTheCommitSearch_ClearsIt](../tests/Branches.Tests/History/LogUiTests.cs#L246) | 1 | — | — |
| LogUiTests | [BranchChip_AppearsForABranchFilterAndClearsItOnClick](../tests/Branches.Tests/History/LogUiTests.cs#L259) | 1 | — | — |
| LogUiTests | [ScrollingToTheEnd_LoadsTheNextPage](../tests/Branches.Tests/History/LogUiTests.cs#L278) | 1 | — | — |
| LogUiTests | [EmptyRepositoryLog_ShowsAnExplanation](../tests/Branches.Tests/History/LogUiTests.cs#L304) | 1 | — | — |
| LogUiTests | [LogFailure_ShowsAToastAndIsRecordedInTheErrorLog](../tests/Branches.Tests/History/LogUiTests.cs#L324) | 1 | — | — |
| LogUiTests | [SelectedCommit_IsSummarisedInTheStatusBar](../tests/Branches.Tests/History/LogUiTests.cs#L348) | 1 | — | — |
| LogViewModelTests | [Reload_LoadsRowsWithGraphInLogOrder](../tests/Branches.Tests/History/LogViewModelTests.cs#L34) | 1 | — | — |
| LogViewModelTests | [Paging_LoadsMoreOnDemandAndStopsAtTheEnd](../tests/Branches.Tests/History/LogViewModelTests.cs#L48) | 1 | — | — |
| LogViewModelTests | [Paging_ContinuesTheGraphAcrossPages](../tests/Branches.Tests/History/LogViewModelTests.cs#L67) | 1 | — | — |
| LogViewModelTests | [StaleResponse_NeverReplacesAFresherOne](../tests/Branches.Tests/History/LogViewModelTests.cs#L84) | 1 | — | — |
| LogViewModelTests | [FilterTyping_IsDebouncedIntoOneRequest](../tests/Branches.Tests/History/LogViewModelTests.cs#L104) | 1 | — | — |
| LogViewModelTests | [BranchFilter_ReloadsWhenCommasBelongToDifferentRefs](../tests/Branches.Tests/History/LogViewModelTests.cs#L120) | 1 | — | — |
| LogViewModelTests | [FilterThatDoesNotChangeTheQuery_DoesNotReload](../tests/Branches.Tests/History/LogViewModelTests.cs#L140) | 1 | — | — |
| LogViewModelTests | [HashLikeText_JumpsToTheCommitInsteadOfFiltering](../tests/Branches.Tests/History/LogViewModelTests.cs#L153) | 1 | — | — |
| LogViewModelTests | [HashSearch_LoadsFurtherPagesUntilFound](../tests/Branches.Tests/History/LogViewModelTests.cs#L169) | 1 | — | — |
| LogViewModelTests | [UnknownHash_ReportsItWasNotFound](../tests/Branches.Tests/History/LogViewModelTests.cs#L182) | 1 | — | — |
| LogViewModelTests | [HashDetection_RequiresSevenOrMoreHexDigits](../tests/Branches.Tests/History/LogViewModelTests.cs#L201) | 6 | — | — |
| LogViewModelTests | [BranchFilter_ReloadsWithThatRefAndClearsBack](../tests/Branches.Tests/History/LogViewModelTests.cs#L207) | 1 | — | — |
| LogViewModelTests | [Query_CombinesAllFilters](../tests/Branches.Tests/History/LogViewModelTests.cs#L228) | 1 | — | — |
| LogViewModelTests | [ClearFilters_RemovesEverythingAndReloads](../tests/Branches.Tests/History/LogViewModelTests.cs#L251) | 1 | — | — |
| LogViewModelTests | [PreservingReload_ReplacesOnlyChangedRowsAndKeepsSelection](../tests/Branches.Tests/History/LogViewModelTests.cs#L268) | 1 | — | — |
| LogViewModelTests | [PreservingReload_DoesNotRaiseResetWhenOnlyLabelsChange](../tests/Branches.Tests/History/LogViewModelTests.cs#L286) | 1 | — | — |
| LogViewModelTests | [PreservingReload_WithNewCommitReplacesRowsAndRestoresSelectionByHash](../tests/Branches.Tests/History/LogViewModelTests.cs#L300) | 1 | — | — |
| LogViewModelTests | [SelectionThatDisappeared_IsCleared](../tests/Branches.Tests/History/LogViewModelTests.cs#L316) | 1 | — | — |
| LogViewModelTests | [LoadFailure_ShowsErrorAndClearsRows](../tests/Branches.Tests/History/LogViewModelTests.cs#L329) | 1 | — | — |
| LogViewModelTests | [LoadFailureDuringBackgroundRefresh_KeepsWhatIsOnScreen](../tests/Branches.Tests/History/LogViewModelTests.cs#L345) | 1 | — | — |
| LogViewModelTests | [SetRepository_ResetsStateAndIgnoresLateAnswerFromThePreviousRepository](../tests/Branches.Tests/History/LogViewModelTests.cs#L358) | 1 | — | — |
| LogViewModelTests | [ParentAndChildNavigation_FollowsFirstParentAndNearestChild](../tests/Branches.Tests/History/LogViewModelTests.cs#L378) | 1 | — | — |
| LogViewModelTests | [ParentBeyondTheLoadedPage_IsLoadedOnDemand](../tests/Branches.Tests/History/LogViewModelTests.cs#L401) | 1 | — | — |
| LogViewModelTests | [Navigation_OnRootOrWithoutSelection_DoesNothing](../tests/Branches.Tests/History/LogViewModelTests.cs#L414) | 1 | — | — |
| LogViewModelTests | [EmptyStates_ExplainWhyThereIsNothing](../tests/Branches.Tests/History/LogViewModelTests.cs#L428) | 1 | — | — |
| LogViewModelTests | [GraphWidth_GrowsWithColumnsButIsCapped](../tests/Branches.Tests/History/LogViewModelTests.cs#L440) | 1 | — | — |
| LogViewModelTests | [SelectedSummary_DescribesTheSelectedCommit](../tests/Branches.Tests/History/LogViewModelTests.cs#L451) | 1 | — | — |
| LogViewModelTests | [NoRepository_NothingIsLoaded](../tests/Branches.Tests/History/LogViewModelTests.cs#L463) | 1 | — | — |
| MainWindowLogTests | [Log_IsLoadedForTheSelectedRepository](../tests/Branches.Tests/History/MainWindowLogTests.cs#L47) | 1 | — | — |
| MainWindowLogTests | [SelectingABranch_FiltersTheLogByItsFullRef](../tests/Branches.Tests/History/MainWindowLogTests.cs#L58) | 1 | — | — |
| MainWindowLogTests | [SelectingHeadOrASection_ShowsHeadOrEverything](../tests/Branches.Tests/History/MainWindowLogTests.cs#L73) | 1 | — | — |
| MainWindowLogTests | [RebuildingTheTree_DoesNotDropTheBranchFilter](../tests/Branches.Tests/History/MainWindowLogTests.cs#L87) | 1 | — | — |
| MainWindowLogTests | [SwitchingRepository_ResetsTheLogAndLoadsTheOtherOne](../tests/Branches.Tests/History/MainWindowLogTests.cs#L102) | 1 | — | — |
| MainWindowLogTests | [MovedBranchTip_ReloadsTheLog_ButAnUnchangedStateDoesNot](../tests/Branches.Tests/History/MainWindowLogTests.cs#L116) | 1 | — | — |
| MainWindowLogTests | [MovedTipOfABranch_IsEnoughToReloadTheLog](../tests/Branches.Tests/History/MainWindowLogTests.cs#L131) | 1 | — | — |
| MainWindowLogTests | [DeletedBranchInTheFilter_IsDroppedInsteadOfBreakingTheLog](../tests/Branches.Tests/History/MainWindowLogTests.cs#L146) | 1 | — | — |
| MainWindowLogTests | [EmptyRepository_DoesNotAskGitForALog](../tests/Branches.Tests/History/MainWindowLogTests.cs#L164) | 1 | — | — |
| MainWindowLogTests | [LogFailure_IsShownInTheLogAndDoesNotTouchTheBranchPanel](../tests/Branches.Tests/History/MainWindowLogTests.cs#L178) | 1 | — | — |
| MainWindowLogTests | [Tags_AreListedInTheirOwnSectionAndCannotBeCheckedOut](../tests/Branches.Tests/History/MainWindowLogTests.cs#L191) | 1 | — | — |
| MainWindowLogTests | [StatusBar_CountsBranchesButNotTags](../tests/Branches.Tests/History/MainWindowLogTests.cs#L213) | 1 | — | — |
| MainWindowLogTests | [HeadNode_IsFirstInTheTreeAndHiddenWhileSearching](../tests/Branches.Tests/History/MainWindowLogTests.cs#L227) | 1 | — | — |
| RefLabelTests | [LocalBranchAndItsRemoteCopy_AreMergedIntoOneLabel](../tests/Branches.Tests/History/LogViewModelTests.cs#L479) | 1 | — | — |
| RefLabelTests | [SeveralRemotes_AreAllListedBeforeTheBranchName](../tests/Branches.Tests/History/LogViewModelTests.cs#L493) | 1 | — | — |
| RefLabelTests | [LabelsAreOrdered_CurrentBranchFirstThenOthersRemotesAndTags](../tests/Branches.Tests/History/LogViewModelTests.cs#L504) | 1 | — | — |
| RefLabelTests | [DetachedHead_IsShownAsItsOwnLabelFirst](../tests/Branches.Tests/History/LogViewModelTests.cs#L516) | 1 | — | — |
| RefLabelTests | [RemoteWithoutLocalTwin_StaysSeparate_AndDifferentBranchNamesAreNotMerged](../tests/Branches.Tests/History/LogViewModelTests.cs#L525) | 1 | — | — |
| RefLabelTests | [NoRefs_NoLabels](../tests/Branches.Tests/History/LogViewModelTests.cs#L533) | 1 | — | — |

### Images

Методов — 33, случаев Core — 47, UiAudit — 0. [Папка с тестами](../tests/Branches.Tests/Images)

| Класс | Метод | Core | UiAudit | Пропуск |
|---|---|---:|---:|---:|
| ImageGitTests | [NativeBinaryReader_PreservesEveryByteAndEnforcesLimit](../tests/Branches.Tests/Images/ImageGitTests.cs#L26) | 1 | — | — |
| ImageGitTests | [ModifiedAndRevisionView_ReadTheActualVersions](../tests/Branches.Tests/Images/ImageGitTests.cs#L43) | 1 | — | — |
| ImageGitTests | [RenameAndDelete_UseOldPathAndMissingSide](../tests/Branches.Tests/Images/ImageGitTests.cs#L56) | 1 | — | — |
| ImageGitTests | [RootAndAddedFiles_HaveNoBeforeImage](../tests/Branches.Tests/Images/ImageGitTests.cs#L68) | 1 | — | — |
| ImageGitTests | [WorkingTree_IgnoresIndexSnapshotAndSupportsUntrackedAndEmptyRepository](../tests/Branches.Tests/Images/ImageGitTests.cs#L80) | 1 | — | — |
| ImageGitTests | [RangeAndStash_ReadSpecifiedBaseRatherThanCurrentDisk](../tests/Branches.Tests/Images/ImageGitTests.cs#L95) | 1 | — | — |
| ImageGitTests | [Merge_UsesSelectedParent](../tests/Branches.Tests/Images/ImageGitTests.cs#L109) | 1 | — | — |
| ImageGitTests | [OversizedAndMissingFiles_LeaveOtherSideAvailable](../tests/Branches.Tests/Images/ImageGitTests.cs#L122) | 1 | — | — |
| ImageGitTests | [StagedDeletion_PreviewsRecreatedDiskImageAndActualDeletionIsAbsent](../tests/Branches.Tests/Images/ImageGitTests.cs#L134) | 1 | — | — |
| ImageGitTests | [AddedRenamedAndDeletedRevisions_UseCorrectPathsAndSingleFileSource](../tests/Branches.Tests/Images/ImageGitTests.cs#L148) | 1 | — | — |
| ImagePerformanceTests | [TwelveMegapixelPair_ReportsMemoryAndReleasesEveryBitmap](../tests/Branches.Tests/Images/ImagePerformanceTests.cs#L12) | 1 | — | — |
| ImagePreviewTests | [Decoder_LoadsAllFormatsAndDisposes](../tests/Branches.Tests/Images/ImagePreviewTests.cs#L27) | 5 | — | — |
| ImagePreviewTests | [Decoder_AppliesExifOrientation](../tests/Branches.Tests/Images/ImagePreviewTests.cs#L39) | 8 | — | — |
| ImagePreviewTests | [Decoder_RejectsOversizedCorruptAndLfsWithoutAllocatingImage](../tests/Branches.Tests/Images/ImagePreviewTests.cs#L60) | 1 | — | — |
| ImagePreviewTests | [Decoder_PreservesAlphaAndUsesFirstAnimationFrame](../tests/Branches.Tests/Images/ImagePreviewTests.cs#L74) | 1 | — | — |
| ImagePreviewTests | [Candidate_UsesBothPathsAndIgnoresCase](../tests/Branches.Tests/Images/ImagePreviewTests.cs#L87) | 1 | — | — |
| ImagePreviewTests | [ViewModels_LoadImagesWithoutTextRequestsAndShelfKeepsExistingPath](../tests/Branches.Tests/Images/ImagePreviewTests.cs#L95) | 1 | — | — |
| ImagePreviewTests | [ImageRequests_AreLazyAndBadAfterSideKeepsBeforeAvailable](../tests/Branches.Tests/Images/ImagePreviewTests.cs#L114) | 1 | — | — |
| ImagePreviewTests | [ClosingDuringRead_DiscardsLateResult](../tests/Branches.Tests/Images/ImagePreviewTests.cs#L131) | 1 | — | — |
| ImagePreviewWindowTests | [ReusedWindow_SwitchesBetweenImageAndTextAndReleasesBitmaps](../tests/Branches.Tests/Images/ImagePreviewWindowTests.cs#L23) | 1 | — | — |
| ImagePreviewWindowTests | [SingleFileView_ShowsOnlyOneImagePaneAndClosesCleanly](../tests/Branches.Tests/Images/ImagePreviewWindowTests.cs#L51) | 1 | — | — |
| ImagePreviewWindowTests | [ImageComparison_RendersTwoVersionsAndHidesTextTools](../tests/Branches.Tests/Images/ImagePreviewWindowTests.cs#L68) | 1 | — | — |
| ImagePreviewWindowTests | [DeletedImage_ZoomOutStartsFromVisibleBeforePaneFitScale](../tests/Branches.Tests/Images/ImagePreviewWindowTests.cs#L112) | 1 | — | — |
| ImagePreviewWindowTests | [ImagePane_FitsThenAllowsActualSizeZoomAndScrolling](../tests/Branches.Tests/Images/ImagePreviewWindowTests.cs#L135) | 1 | — | — |
| ImageProcessTests | [CanceledTextCommand_DoesNotTryToStartAProcess](../tests/Branches.Tests/Images/ImageProcessTests.cs#L11) | 1 | — | — |
| ImageProcessTests | [GitEnvironment_DoesNotInheritAnotherRepositoryOrIndex](../tests/Branches.Tests/Images/ImageProcessTests.cs#L20) | 1 | — | — |
| ImageProcessTests | [BinaryProcess_DrainsLargeStderrAndDoesNotDecodeStdout](../tests/Branches.Tests/Images/ImageProcessTests.cs#L45) | 1 | — | — |
| ImageProcessTests | [BinaryProcess_TimeoutAndCancellationTerminateRunningCommand](../tests/Branches.Tests/Images/ImageProcessTests.cs#L56) | 1 | — | — |
| ImageProcessTests | [NativeLinuxCommand_StopsChildHoldingItsOutput](../tests/Branches.Tests/Images/ImageProcessTests.cs#L71) | 4 | — | — |
| ImageProcessTests | [Process_WaitsForDelayedOutputAndReturnsGitsExitCode](../tests/Branches.Tests/Images/ImageProcessTests.cs#L118) | 1 | — | — |
| ImageProcessTests | [Process_ClosingOutputBeforeExitDoesNotDisableTimeout](../tests/Branches.Tests/Images/ImageProcessTests.cs#L134) | 1 | — | — |
| ImageProcessTests | [Process_PreservesStdinAndOutputWithNulAndUnicode](../tests/Branches.Tests/Images/ImageProcessTests.cs#L145) | 1 | — | — |
| ImageProcessTests | [WslBinaryReader_PreservesBytesAndEnforcesLimit](../tests/Branches.Tests/Images/ImageProcessTests.cs#L177) | 1 | — | 1 |

### MergeAndStash

Методов — 98, случаев Core — 158, UiAudit — 2. [Папка с тестами](../tests/Branches.Tests/MergeAndStash)

| Класс | Метод | Core | UiAudit | Пропуск |
|---|---|---:|---:|---:|
| LegacyShelfRestoreTests | [ARejectedPatchWithAnUnrelatedConflictPreservesTheUniqueStagedAndUnstagedVersions](../tests/Branches.Tests/MergeAndStash/LegacyShelfRestoreTests.cs#L35) | 1 | — | — |
| LegacyShelfRestoreTests | [ASuccessfulRestoreLeavesThePreparedVersionAndExistingConflictIntact](../tests/Branches.Tests/MergeAndStash/LegacyShelfRestoreTests.cs#L53) | 2 | — | — |
| LegacyShelfRestoreTests | [CancellationAfterApplyKeepsTheShelfAndReportsTheCompletedUnstagedRestore](../tests/Branches.Tests/MergeAndStash/LegacyShelfRestoreTests.cs#L70) | 1 | — | — |
| LegacyShelfRestoreTests | [AnActualConflictPublishesItsStagesAndPreservesAnExistingUnrelatedConflict](../tests/Branches.Tests/MergeAndStash/LegacyShelfRestoreTests.cs#L89) | 2 | — | — |
| LegacyShelfRestoreTests | [AnotherGitProcessCannotUpdateTheOriginalIndexDuringRestore](../tests/Branches.Tests/MergeAndStash/LegacyShelfRestoreTests.cs#L118) | 1 | — | — |
| LegacyShelfRestoreTests | [UnbornRestoreCreatesAnUntrackedFileWithoutPublishingAnIndex](../tests/Branches.Tests/MergeAndStash/LegacyShelfRestoreTests.cs#L135) | 1 | — | — |
| LegacyShelfRestoreTests | [AFailedConflictPublicationKeepsTheOriginalIndexAndReportsThePrivateResult](../tests/Branches.Tests/MergeAndStash/LegacyShelfRestoreTests.cs#L158) | 1 | — | — |
| LegacyShelfRestoreTests | [AnInvalidPatchReportsTheGitErrorWithoutRetainingACopyOfTheSameIndex](../tests/Branches.Tests/MergeAndStash/LegacyShelfRestoreTests.cs#L177) | 1 | — | — |
| LegacyShelfRestoreTests | [ARememberedConflictResolutionUpdatesTheWorkingFileWithoutAutostagingIt](../tests/Branches.Tests/MergeAndStash/LegacyShelfRestoreTests.cs#L192) | 1 | — | — |
| MergeAutostashPublicationTests | [ConflictingAutostashDoesNotRerunTheMergeInTheLiveWorktree](../tests/Branches.Tests/MergeAndStash/MergeAutostashPublicationTests.cs#L18) | 4 | — | — |
| MergeAutostashPublicationTests | [MergeAppendsTheSavedDraftAfterAConcurrentLinkedWorktreeStash](../tests/Branches.Tests/MergeAndStash/MergeAutostashPublicationTests.cs#L54) | 2 | — | — |
| MergeAutostashPublicationTests | [FailedStashTransferReportsDurableRecoveryAfterTheMergeCommits](../tests/Branches.Tests/MergeAndStash/MergeAutostashPublicationTests.cs#L81) | 2 | — | — |
| MergeAutostashPublicationTests | [MergeLeavesASymbolicStashAndItsTargetIntact](../tests/Branches.Tests/MergeAndStash/MergeAutostashPublicationTests.cs#L102) | 2 | — | — |
| MergeAutostashPublicationTests | [MergeKeepsAStashChangedToASymbolicRefWithTheSameObjectId](../tests/Branches.Tests/MergeAndStash/MergeAutostashPublicationTests.cs#L122) | 2 | — | — |
| MergeAutostashRecoveryTests | [ReopeningFindsAndRestoresTheRetainedDraftWithoutChangingStash](../tests/Branches.Tests/MergeAndStash/MergeAutostashRecoveryTests.cs#L13) | 2 | — | — |
| MergeAutostashRecoveryTests | [AlreadyTransferredDraftAppearsOnlyInTheStashStack](../tests/Branches.Tests/MergeAndStash/MergeAutostashRecoveryTests.cs#L41) | 2 | — | — |
| MergeAutostashRecoveryTests | [StaleShelfSelectionCannotDeleteAReplacedRecoveryRef](../tests/Branches.Tests/MergeAndStash/MergeAutostashRecoveryTests.cs#L60) | 2 | — | — |
| MergeAutostashRecoveryTests | [ALinkedWorktreeFindsTheDraftOnlyAfterThePublishingProcessDies](../tests/Branches.Tests/MergeAndStash/MergeAutostashRecoveryTests.cs#L76) | 2 | — | — |
| MergePublicationTests | [FastForwardKeepsANewerWriteAndLeavesHeadAndIndexIntact](../tests/Branches.Tests/MergeAndStash/MergePublicationTests.cs#L13) | 1 | — | — |
| MergePublicationTests | [FastForwardUpdatesHeadOrigHeadAndTheNativeReflog](../tests/Branches.Tests/MergeAndStash/MergePublicationTests.cs#L30) | 1 | — | — |
| MergePublicationTests | [MergeProtectsANewerWriteAfterNativePreparation](../tests/Branches.Tests/MergeAndStash/MergePublicationTests.cs#L52) | 5 | — | — |
| MergePublicationTests | [NativeMergePublishesNewObjectsAndExpectedHistory](../tests/Branches.Tests/MergeAndStash/MergePublicationTests.cs#L77) | 3 | — | — |
| MergePublicationTests | [NativeConflictPublishesStagesAndModeSpecificState](../tests/Branches.Tests/MergeAndStash/MergePublicationTests.cs#L108) | 2 | — | — |
| MergePublicationTests | [AutostashReappliesLocalChangesAfterAFastForward](../tests/Branches.Tests/MergeAndStash/MergePublicationTests.cs#L129) | 1 | — | — |
| MergePublicationTests | [AutostashAbortProtectsANewerWriteAndCanBeRetried](../tests/Branches.Tests/MergeAndStash/MergePublicationTests.cs#L153) | 2 | — | — |
| MergePublicationTests | [BuiltInConfiguredMergeStrategyRunsWithThePreparedIndex](../tests/Branches.Tests/MergeAndStash/MergePublicationTests.cs#L184) | 1 | — | — |
| MergePublicationTests | [NoFastForwardCreatesTwoParentsEvenWhenAFastForwardIsPossible](../tests/Branches.Tests/MergeAndStash/MergePublicationTests.cs#L200) | 1 | — | — |
| MergePublicationTests | [ConfiguredMergeHooksRetainTheirNativeWorkingDirectoryAndMessages](../tests/Branches.Tests/MergeAndStash/MergePublicationTests.cs#L215) | 1 | — | — |
| MergePublicationTests | [AbortKeepsANewerWriteAndLeavesMergeStateIntact](../tests/Branches.Tests/MergeAndStash/MergePublicationTests.cs#L238) | 1 | — | — |
| MergePublicationTests | [AbortRestoresTheConflictPathsAndLeavesAnUnrelatedEditIntact](../tests/Branches.Tests/MergeAndStash/MergePublicationTests.cs#L263) | 2 | — | — |
| MergeTests | [Parse_SplitsStableLinesAndConflicts_WithAllThreeSides](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L48) | 1 | — | — |
| MergeTests | [Result_IsNullUntilEverythingIsResolved_ThenUsesRequestedLineEnding](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L67) | 1 | — | — |
| MergeTests | [Result_ForEachResolution_KeepsMissingFinalNewline](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L85) | 3 | — | — |
| MergeTests | [Parse_WithoutBaseSection_AndUnclosedMarker_KeepsTextAsIs](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L95) | 1 | — | — |
| MergeTests | [MergeDialogKeepsItsDraftAndRejectsNewerChanges](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L145) | 6 | — | — |
| MergeTests | [MergeDialogPreservesAWorkingDirectoryThatObstructsTheSelectedFile](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L189) | 1 | — | — |
| MergeTests | [MergeSideKeepsAnUnrelatedFileInPlaceOfTheConflictParentDirectory](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L212) | 1 | — | — |
| MergeTests | [MergeSideChecksASymbolicParentBeforeItsChildren](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L233) | 1 | — | — |
| MergeTests | [StaleMergeSaveShowsAnErrorAndKeepsTheDraftWindowOpen](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L262) | 2 | — | — |
| MergeTests | [CrlfFileWithBom_MergesNonConflictingChanges_AndIsSavedWithTheSameEncoding](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L311) | 1 | — | — |
| MergeTests | [DeletedOnOurSide_IsSideOnly_AndKeepingOursRemovesTheFile](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L345) | 1 | — | — |
| MergeTests | [BinaryConflict_TakingTheirs_WritesTheirBytes](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L372) | 1 | — | — |
| MergeTests | [MergeDialogStagesTheSelectedSubmoduleCommit](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L391) | 2 | — | — |
| MergeTests | [ResolveWithSide_DoesNotRemoveAFileThatHasAlreadyBeenResolved](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L434) | 1 | — | — |
| MergeTests | [ConflictList_PreservesALiteralBackslashOnUnix](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L449) | 1 | — | — |
| MergeTests | [SymlinkConflict_OffersWholeSidesAndPreservesTheLinkedFile](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L466) | 1 | — | — |
| MergeTests | [ViewModel_SavesOnlyWhenAllConflictsAreResolved_AndReportsBack](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L506) | 1 | — | — |
| MergeTests | [ViewModel_ManualEdit_StartsFromOurs_AndResetReturnsTheConflict](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L537) | 1 | — | — |
| MergeTests | [ViewModel_Navigation_SkipsResolvedConflicts_AndWrapsAround](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L559) | 1 | — | — |
| MergeTests | [ConflictBanner_MergeButton_OpensTheEditor_AndSavingRefreshesTheBanner](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L586) | 1 | — | — |
| MergeTests | [ViewModel_DeletedOnTheirSide_OffersOnlyWholeFileChoice](../tests/Branches.Tests/MergeAndStash/MergeTests.cs#L620) | 1 | — | — |
| MergeWindowTests | [Opens_OnTheFirstConflict_AndF7_MovesToTheNextUnresolved](../tests/Branches.Tests/MergeAndStash/MergeWindowTests.cs#L61) | 1 | — | — |
| MergeWindowTests | [Screenshot_MergeWindow](../tests/Branches.Tests/MergeAndStash/MergeWindowTests.cs#L87) | — | 1 | — |
| StashDropConcurrencyTests | [AConcurrentPushFromALinkedWorktreeCannotChangeWhichStashIsDropped](../tests/Branches.Tests/MergeAndStash/StashDropConcurrencyTests.cs#L22) | 8 | — | — |
| StashDropConcurrencyTests | [RemovingAPackedStashTipLeavesTheSurvivingTipAndClearsItWhenLast](../tests/Branches.Tests/MergeAndStash/StashDropConcurrencyTests.cs#L54) | 1 | — | — |
| StashDropConcurrencyTests | [LastDropRejectsAReflogChangeThatKeepsTheSameTip](../tests/Branches.Tests/MergeAndStash/StashDropConcurrencyTests.cs#L82) | 2 | — | — |
| StashDropConcurrencyTests | [LastDropRetriesWhenTheTipChangesBeforeGitLocksIt](../tests/Branches.Tests/MergeAndStash/StashDropConcurrencyTests.cs#L108) | 2 | — | — |
| StashDropConcurrencyTests | [PopOfTheLatestStashKeepsAStashPushedDuringTheApply](../tests/Branches.Tests/MergeAndStash/StashDropConcurrencyTests.cs#L124) | 1 | — | — |
| StashDropConcurrencyTests | [AFailedLooseTipPublicationRestoresTheOriginalReflog](../tests/Branches.Tests/MergeAndStash/StashDropConcurrencyTests.cs#L150) | 1 | — | — |
| StashDropConcurrencyTests | [LastDropForwardsARejectingHookInASha256RepositoryWithSpecialCharactersInItsPath](../tests/Branches.Tests/MergeAndStash/StashDropConcurrencyTests.cs#L192) | 2 | — | — |
| StashDropConcurrencyTests | [DropKeepsNewReferenceFilesAccessibleToTheRepositoryGroup](../tests/Branches.Tests/MergeAndStash/StashDropConcurrencyTests.cs#L217) | 2 | — | — |
| StashPanelTests | [SelectedRenameLeavesIndexAndStashIntact](../tests/Branches.Tests/MergeAndStash/StashPanelTests.cs#L52) | 1 | — | — |
| StashPanelTests | [UntrackedStashShowsFileAndItsSavedContent](../tests/Branches.Tests/MergeAndStash/StashPanelTests.cs#L66) | 1 | — | — |
| StashPanelTests | [StashAll_IsListed_FilesAreShown_AndPopRestoresThem](../tests/Branches.Tests/MergeAndStash/StashPanelTests.cs#L82) | 1 | — | — |
| StashPanelTests | [StashSelectedFiles_FromTheCommitPanel_AndDrop](../tests/Branches.Tests/MergeAndStash/StashPanelTests.cs#L112) | 1 | — | — |
| StashPanelTests | [AStashSelectedBeforeATerminalPush_RemainsTheActionTarget](../tests/Branches.Tests/MergeAndStash/StashPanelTests.cs#L136) | 4 | — | — |
| StashPanelTests | [AStashRemovedByTheTerminal_DoesNotAffectTheRemainingStash](../tests/Branches.Tests/MergeAndStash/StashPanelTests.cs#L159) | 4 | — | — |
| StashPanelTests | [Shelve_FromTheCommitPanel_ShowsTheShelf_AndUnshelveReturnsIt](../tests/Branches.Tests/MergeAndStash/StashPanelTests.cs#L186) | 1 | — | — |
| StashPanelTests | [SmartCheckoutConflict_LeavesAnInspectableRecoveryShelf](../tests/Branches.Tests/MergeAndStash/StashPanelTests.cs#L211) | 2 | — | — |
| StashPanelTests | [Panel_Screenshot](../tests/Branches.Tests/MergeAndStash/StashPanelTests.cs#L256) | — | 1 | — |
| StashPanelTests | [ShelvingGroupsIdenticallyNamedFilesByRepositoryAndIgnoresSectionRows](../tests/Branches.Tests/MergeAndStash/StashPanelTests.cs#L283) | 1 | — | — |
| StashShelfTests | [Shelf_KeepsAnIgnoredFileInPlaceOfAParentDirectory](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L31) | 1 | — | — |
| StashShelfTests | [Unshelve_RejectsObstructionsBeforeApplyingAnyPartOfTheSnapshot](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L51) | 2 | — | — |
| StashShelfTests | [Stash_WithMessageAndUntracked_IsListed_AndPoppedBack](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L73) | 1 | — | — |
| StashShelfTests | [Stash_TitleWithAUnitSeparatorPreservesTheWholeListAndObjectIds](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L97) | 2 | — | — |
| StashShelfTests | [Stash_OnlySelectedPaths_KeepsTheRest](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L137) | 1 | — | — |
| StashShelfTests | [Stash_ReportsSuccess_WhenTheTitleContainsTheNoChangesMessage](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L154) | 2 | — | — |
| StashShelfTests | [StashAndShelf_TreatSelectedPathsLiterally](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L170) | 2 | — | — |
| StashShelfTests | [Shelf_PreservesNonUtf8TextBytes](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L192) | 1 | — | — |
| StashShelfTests | [Shelf_PreviewsTheExactPath_AndUnshelvesItUnstaged](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L210) | 2 | — | — |
| StashShelfTests | [Apply_KeepsTheStash_Drop_RemovesIt_AndNothingToStashIsReported](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L234) | 1 | — | — |
| StashShelfTests | [ApplyThatConflicts_IsReportedAsConflicts](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L253) | 1 | — | — |
| StashShelfTests | [RestoreRejectedByAnExistingConflictReportsTheGitErrorAndKeepsTheEntry](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L274) | 4 | — | — |
| StashShelfTests | [RestoringAShelfThatCreatesAConflictReportsItAndKeepsTheEntry](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L314) | 1 | — | — |
| StashShelfTests | [ExplicitStashIndexSelectionOverridesTheRepositoryDefault](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L331) | 2 | — | — |
| StashShelfTests | [APartiallyAppliedStashReportsTheUntrackedFileObstructionAndKeepsTheEntry](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L349) | 1 | — | — |
| StashShelfTests | [StashToBranch_CreatesTheBranchWithTheChanges](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L368) | 1 | — | — |
| StashShelfTests | [Shelve_SavesSelectedChanges_AndUnshelve_BringsThemBackOnAnotherBranch](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L382) | 1 | — | — |
| StashShelfTests | [Shelf_RestoresDistinctIndexAndWorkingVersions](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L415) | 2 | — | — |
| StashShelfTests | [Shelf_RestoresDistinctVersionsBeforeTheFirstCommit](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L441) | 1 | — | — |
| StashShelfTests | [Shelf_DoesNotDiscardAnEditMadeAfterTheSnapshot](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L464) | 2 | — | — |
| StashShelfTests | [Shelf_DoesNotOverwriteUncapturedFilesAtASelectedDeletion](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L480) | 2 | — | — |
| StashShelfTests | [Shelf_RestoresAnUntrackedFileAsUntrackedBeforeTheFirstCommit](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L505) | 1 | — | — |
| StashShelfTests | [Shelf_UsesExactPathsWhenGitDiffPrefixesAreDisabled](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L522) | 1 | — | — |
| StashShelfTests | [Shelf_DeleteIsRetryableWhenTheSnapshotRefIsAlreadyGone](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L543) | 1 | — | — |
| StashShelfTests | [Shelf_ProtectsTheIndexDuringRollback](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L556) | 1 | — | — |
| StashShelfTests | [ShelfIds_CannotEscapeTheShelfFolder](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L611) | 1 | — | — |
| StashShelfTests | [ShelfCancellationReleasesTheIndexAndKeepsOnlyPublishedSnapshots](../tests/Branches.Tests/MergeAndStash/StashShelfTests.cs#L617) | 2 | — | — |

### Performance

Методов — 2, случаев Core — 2, UiAudit — 0. [Папка с тестами](../tests/Branches.Tests/Performance)

| Класс | Метод | Core | UiAudit | Пропуск |
|---|---|---:|---:|---:|
| PerformanceTests | [GitCalls_OnLargeRepository](../tests/Branches.Tests/Performance/PerformanceTests.cs#L22) | 1 | — | — |
| PerformanceTests | [ViewModel_OpensAndPagesThroughLargeLog](../tests/Branches.Tests/Performance/PerformanceTests.cs#L49) | 1 | — | — |

### Platform

Методов — 105, случаев Core — 109, UiAudit — 0. [Папка с тестами](../tests/Branches.Tests/Platform)

| Класс | Метод | Core | UiAudit | Пропуск |
|---|---|---:|---:|---:|
| EditorServiceTests | [NoEditorSelected_FilesOpenInNotepad_NotThroughFileAssociation](../tests/Branches.Tests/Platform/IdeTests.cs#L303) | 1 | — | 1 |
| EditorServiceTests | [DefaultEditor_OpensFileWithItsTemplate](../tests/Branches.Tests/Platform/IdeTests.cs#L315) | 1 | — | 1 |
| EditorServiceTests | [RepositoryOverride_WinsOverTheDefault_AndCanBeRemoved](../tests/Branches.Tests/Platform/IdeTests.cs#L328) | 1 | — | 1 |
| EditorServiceTests | [CustomCommand_UsesItsOwnTemplate_AndBlankValuesFallBack](../tests/Branches.Tests/Platform/IdeTests.cs#L343) | 1 | — | 1 |
| EditorServiceTests | [CustomCommand_PreservesPlaceholderTextInFilePaths](../tests/Branches.Tests/Platform/IdeTests.cs#L360) | 1 | — | — |
| EditorServiceTests | [SelectedEditorThatDisappeared_ActsAsNothingSelected](../tests/Branches.Tests/Platform/IdeTests.cs#L376) | 1 | — | 1 |
| EditorServiceTests | [OpenRepository_NeedsAnEditorThatKnowsFolders](../tests/Branches.Tests/Platform/IdeTests.cs#L386) | 1 | — | 1 |
| EditorServiceTests | [Choices_ListNotSelected_Detected_AndCustom_AndRedetectRefreshesThem](../tests/Branches.Tests/Platform/IdeTests.cs#L402) | 1 | — | 1 |
| IdeCommandBuilderTests | [Tokenize_KeepsQuotedTextTogether_AndIgnoresRepeatedSpaces](../tests/Branches.Tests/Platform/IdeTests.cs#L44) | 1 | — | 1 |
| IdeCommandBuilderTests | [JetBrains_FileOpensInTheProjectAtTheLine](../tests/Branches.Tests/Platform/IdeTests.cs#L52) | 1 | — | 1 |
| IdeCommandBuilderTests | [JetBrains_RepositoryIsJustTheFolder](../tests/Branches.Tests/Platform/IdeTests.cs#L63) | 1 | — | 1 |
| IdeCommandBuilderTests | [VsCode_WindowsFile_UsesGotoSyntax](../tests/Branches.Tests/Platform/IdeTests.cs#L70) | 1 | — | 1 |
| IdeCommandBuilderTests | [VsCode_WslRepository_OpensThroughRemoteWithLinuxPaths](../tests/Branches.Tests/Platform/IdeTests.cs#L77) | 1 | — | 1 |
| IdeCommandBuilderTests | [VisualStudioAndNotepadPlusPlus_Templates](../tests/Branches.Tests/Platform/IdeTests.cs#L88) | 1 | — | 1 |
| IdeCommandBuilderTests | [LineAndColumn_NeverDropBelowOne](../tests/Branches.Tests/Platform/IdeTests.cs#L98) | 1 | — | 1 |
| IdeCommandBuilderTests | [CustomTemplate_SubstitutesEveryPlaceholder](../tests/Branches.Tests/Platform/IdeTests.cs#L105) | 1 | — | 1 |
| IdeCommandBuilderTests | [HostilePathCharacters_StayInsideASingleArgument](../tests/Branches.Tests/Platform/IdeTests.cs#L116) | 1 | — | 1 |
| IdeDetectorTests | [ToolboxScripts_ResolveToTheRealExecutable](../tests/Branches.Tests/Platform/IdeTests.cs#L190) | 1 | — | 1 |
| IdeDetectorTests | [ToolboxScript_WithMissingTarget_FallsBackToTheScript](../tests/Branches.Tests/Platform/IdeTests.cs#L209) | 1 | — | 1 |
| IdeDetectorTests | [ProgramFilesInstalls_VsCodeFamily_VisualStudio_AndNotepadPlusPlus](../tests/Branches.Tests/Platform/IdeTests.cs#L222) | 1 | — | 1 |
| IdeDetectorTests | [SameEditorFoundTwice_IsListedOnce](../tests/Branches.Tests/Platform/IdeTests.cs#L253) | 1 | — | 1 |
| IdeDetectorTests | [NothingInstalled_FindsNothing_EvenWithoutEnvironmentVariables](../tests/Branches.Tests/Platform/IdeTests.cs#L266) | 1 | — | 1 |
| IdeLauncherTests | [ExecutableIsStartedDirectly_WithoutAShell](../tests/Branches.Tests/Platform/IdeTests.cs#L127) | 1 | — | 1 |
| IdeLauncherTests | [BatchScripts_GoThroughCmdWithSafeArguments](../tests/Branches.Tests/Platform/IdeTests.cs#L137) | 1 | — | 1 |
| IdeLauncherTests | [BatchScripts_RefuseArgumentsWithShellMetacharacters](../tests/Branches.Tests/Platform/IdeTests.cs#L154) | 1 | — | 1 |
| IdeLauncherTests | [StartFailures_BecomeFriendlyErrors](../tests/Branches.Tests/Platform/IdeTests.cs#L164) | 1 | — | 1 |
| PlatformTests | [SmartCheckout_CleansBothCaseDistinctFilesOnACaseSensitiveWorktree](../tests/Branches.Tests/Platform/PlatformTests.cs#L30) | 1 | — | — |
| PlatformTests | [PathComparison_UsesTheDefaultLinuxAndWindowsPolicies](../tests/Branches.Tests/Platform/PlatformTests.cs#L72) | 1 | — | — |
| PlatformTests | [MacProjectDiscoveryAndSettingsKeepBothCaseDistinctRepositories](../tests/Branches.Tests/Platform/PlatformTests.cs#L81) | 1 | — | — |
| PlatformTests | [MacPathComparerChecksTheParentPolicyAtAVolumeBoundary](../tests/Branches.Tests/Platform/PlatformTests.cs#L123) | 1 | — | — |
| PlatformTests | [MacPathComparerKeepsSeparateSettingsBeforeAnExternalVolumeMounts](../tests/Branches.Tests/Platform/PlatformTests.cs#L150) | 1 | — | — |
| PlatformTests | [MacDefaultVolumeStillDeduplicatesAliases](../tests/Branches.Tests/Platform/PlatformTests.cs#L175) | 1 | — | 1 |
| PlatformTests | [WslPaths_AreRecognisedOnlyOnWindows](../tests/Branches.Tests/Platform/PlatformTests.cs#L198) | 1 | — | — |
| PlatformTests | [WindowsPathIdentity_MergesWslAliasesButPreservesLinuxCase](../tests/Branches.Tests/Platform/PlatformTests.cs#L207) | 1 | — | — |
| PlatformTests | [WindowsWslDescendants_UseExactLinuxPrefixes](../tests/Branches.Tests/Platform/PlatformTests.cs#L222) | 1 | — | — |
| PlatformTests | [GitChangedFileTreesKeepCaseDistinctDirectoriesOnWindows](../tests/Branches.Tests/Platform/PlatformTests.cs#L237) | 1 | — | — |
| PlatformTests | [WslProjectsCanRefreshWithoutNativeGit](../tests/Branches.Tests/Platform/PlatformTests.cs#L248) | 1 | — | — |
| PlatformTests | [Folder_Terminal_AndTextEditor_UseTheMacTools](../tests/Branches.Tests/Platform/PlatformTests.cs#L274) | 1 | — | — |
| PlatformTests | [Linux_PicksAnInstalledTerminalAndEditor_OrExplainsWhatIsMissing](../tests/Branches.Tests/Platform/PlatformTests.cs#L290) | 1 | — | — |
| PlatformTests | [Mac_FindsJetBrainsAppsToolboxScripts_AndVsCodeCommand](../tests/Branches.Tests/Platform/PlatformTests.cs#L310) | 1 | — | — |
| PlatformTests | [Linux_FindsSnapsTarballsToolbox_AndPackagedVsCode](../tests/Branches.Tests/Platform/PlatformTests.cs#L332) | 1 | — | — |
| PlatformTests | [Mac_AppBundleIsStartedThroughOpen](../tests/Branches.Tests/Platform/PlatformTests.cs#L354) | 1 | — | — |
| PlatformTests | [Mac_ShortcutsUseCommand_AndAreShownWithSymbols](../tests/Branches.Tests/Platform/PlatformTests.cs#L364) | 1 | — | — |
| PlatformTests | [Mac_GitIsSearchedInHomebrewToo_AndTheXcodeStubIsRecognised](../tests/Branches.Tests/Platform/PlatformTests.cs#L380) | 1 | — | — |
| PlatformTests | [Canonical_ResolvesSymlinkedFolders](../tests/Branches.Tests/Platform/PlatformTests.cs#L393) | 1 | — | — |
| TerminalTests | [Resolve_WslRepository_OpensDistroShellInLinuxPath](../tests/Branches.Tests/Platform/TerminalTests.cs#L50) | 1 | — | — |
| TerminalTests | [WindowsArguments_QuoteOnlyWhatNeedsIt](../tests/Branches.Tests/Platform/TerminalTests.cs#L69) | 1 | — | — |
| TerminalTests | [DefaultFor_WslRepositoryOfUnknownDistro_CreatesProfileForIt](../tests/Branches.Tests/Platform/TerminalTests.cs#L78) | 1 | — | — |
| TerminalTests | [DefaultFor_WindowsFolder_UsesPreferredProfileOrFirstNonWsl](../tests/Branches.Tests/Platform/TerminalTests.cs#L87) | 1 | — | — |
| TerminalTests | [Resolve_WindowsProfileInWindowsFolder_StartsInThatFolder](../tests/Branches.Tests/Platform/TerminalTests.cs#L94) | 1 | — | — |
| TerminalTests | [Resolve_WslProfileInWindowsFolder_PassesWindowsPathToCd](../tests/Branches.Tests/Platform/TerminalTests.cs#L107) | 1 | — | — |
| TerminalTests | [Resolve_WslProfileInOtherDistro_StartsAtHomeAndSaysSo](../tests/Branches.Tests/Platform/TerminalTests.cs#L117) | 1 | — | — |
| TerminalTests | [Resolve_CmdInWslFolder_FallsBackToHome_PowerShellDoesNot](../tests/Branches.Tests/Platform/TerminalTests.cs#L127) | 1 | — | — |
| TerminalTests | [Resolve_MissingFolder_StartsAtHomeAndSaysSo](../tests/Branches.Tests/Platform/TerminalTests.cs#L141) | 1 | — | — |
| TerminalTests | [Detect_Windows_FindsShellsInPreferenceOrderWithWslDistros](../tests/Branches.Tests/Platform/TerminalTests.cs#L152) | 1 | — | — |
| TerminalTests | [Detect_WindowsWithoutExtras_KeepsBuiltInShells](../tests/Branches.Tests/Platform/TerminalTests.cs#L178) | 1 | — | — |
| TerminalTests | [Detect_Linux_PrefersShellVariableAndSkipsDuplicateNames](../tests/Branches.Tests/Platform/TerminalTests.cs#L188) | 1 | — | — |
| TerminalTests | [Show_WithoutSavedTabs_OpensOneTabInCurrentRepository](../tests/Branches.Tests/Platform/TerminalTests.cs#L211) | 1 | — | — |
| TerminalTests | [Split_SameDirectionExtends_OtherDirectionNests](../tests/Branches.Tests/Platform/TerminalTests.cs#L229) | 1 | — | — |
| TerminalTests | [ClosePane_CollapsesSingleChildSplitsAndMovesFocusToNeighbour](../tests/Branches.Tests/Platform/TerminalTests.cs#L253) | 1 | — | — |
| TerminalTests | [ClosingLastPaneOfLastTab_ClosesTabAndHidesPanel](../tests/Branches.Tests/Platform/TerminalTests.cs#L280) | 1 | — | — |
| TerminalTests | [ProcessExit_ZeroClosesPane_ErrorKeepsItWithCode](../tests/Branches.Tests/Platform/TerminalTests.cs#L297) | 1 | — | — |
| TerminalTests | [FocusNextPane_CyclesThroughPanes](../tests/Branches.Tests/Platform/TerminalTests.cs#L319) | 1 | — | — |
| TerminalTests | [Layout_SurvivesSaveAndRestore](../tests/Branches.Tests/Platform/TerminalTests.cs#L335) | 1 | — | — |
| TerminalTests | [HiddenPanel_DoesNotRestoreTabsOrOverwriteThem](../tests/Branches.Tests/Platform/TerminalTests.cs#L365) | 1 | — | — |
| TerminalTests | [Restore_UnknownProfile_FallsBackToDefaultForFolder](../tests/Branches.Tests/Platform/TerminalTests.cs#L385) | 1 | — | — |
| TerminalTests | [Restore_RemovedDistribution_UsesDefaultShellAtHome](../tests/Branches.Tests/Platform/TerminalTests.cs#L398) | 1 | — | — |
| TerminalTests | [KeyBindings_TerminalCommandsHaveIdeaLikeDefaults](../tests/Branches.Tests/Platform/TerminalTests.cs#L416) | 1 | — | — |
| TerminalUiTests | [ClosingWarnsWhileAHiddenTerminalRunsACommandButNotAfterItReturnsToBash](../tests/Branches.Tests/Platform/TerminalUiTests.cs#L61) | 1 | — | — |
| TerminalUiTests | [NewTabFromProjectStartsAtTheSelectedRoot](../tests/Branches.Tests/Platform/TerminalUiTests.cs#L109) | 2 | — | — |
| TerminalUiTests | [SplitTreeUsesABoundedScrollableViewport](../tests/Branches.Tests/Platform/TerminalUiTests.cs#L246) | 1 | — | — |
| TerminalUiTests | [ExitedShellActionsAndMessageFitNarrowSplitPanes](../tests/Branches.Tests/Platform/TerminalUiTests.cs#L270) | 1 | — | — |
| TerminalUiTests | [OperationBannerToastAndTerminalStayInsideTheMinimumWindow](../tests/Branches.Tests/Platform/TerminalUiTests.cs#L291) | 1 | — | — |
| TerminalUiTests | [AltF12_ShowsPanelWithTabAndGivesItHeight_AndHidesItAgain](../tests/Branches.Tests/Platform/TerminalUiTests.cs#L318) | 1 | — | — |
| TerminalUiTests | [RailButton_TogglesPanel](../tests/Branches.Tests/Platform/TerminalUiTests.cs#L348) | 1 | — | — |
| TerminalUiTests | [GlobalShortcuts_DoNotFireWhileTerminalHasFocus](../tests/Branches.Tests/Platform/TerminalUiTests.cs#L362) | 1 | — | — |
| WslHealthTests | [ServiceFailure_IsRecognised_EvenInUtf16Output](../tests/Branches.Tests/Platform/WslHealthTests.cs#L17) | 1 | — | — |
| WslHealthTests | [UnavailableDistribution_RecoversAfterTheCooldown](../tests/Branches.Tests/Platform/WslHealthTests.cs#L27) | 1 | — | — |
| WslHealthTests | [Runner_FailsFast_WhileTheDistributionIsUnavailable](../tests/Branches.Tests/Platform/WslHealthTests.cs#L48) | 1 | — | — |
| WslHealthTests | [Runner_CancellationTakesPrecedenceOverDistributionCooldown](../tests/Branches.Tests/Platform/WslHealthTests.cs#L64) | 1 | — | — |
| WslHealthTests | [CanceledGitResult_DoesNotStartADistributionCooldown](../tests/Branches.Tests/Platform/WslHealthTests.cs#L81) | 1 | — | — |
| WslHealthTests | [OlderGitResult_DoesNotClearANewerDistributionOutage](../tests/Branches.Tests/Platform/WslHealthTests.cs#L104) | 1 | — | — |
| WslHealthTests | [Concurrency_IsLimitedPerDistribution](../tests/Branches.Tests/Platform/WslHealthTests.cs#L129) | 1 | — | — |
| WslOperationsTests | [MergeConflict_ResolveAndContinue_WithoutAnEditor](../tests/Branches.Tests/Platform/WslOperationsTests.cs#L66) | 1 | — | 1 |
| WslOperationsTests | [RebaseConflict_ResolveAndContinue_KeepsTheCommitMessage](../tests/Branches.Tests/Platform/WslOperationsTests.cs#L86) | 1 | — | 1 |
| WslOperationsTests | [PushPullAndRemoteDelete_WithABareRemoteInsideWsl](../tests/Branches.Tests/Platform/WslOperationsTests.cs#L103) | 1 | — | 1 |
| WslOperationsTests | [StashCherryPickRevertAndTags_WorkInsideWsl](../tests/Branches.Tests/Platform/WslOperationsTests.cs#L135) | 1 | — | 1 |
| WslOperationsTests | [ResetPatchRevisionAndCompare_WorkInsideWsl](../tests/Branches.Tests/Platform/WslOperationsTests.cs#L162) | 1 | — | 1 |
| WslPickerTests | [DockerServiceDistributions_AreNotOffered](../tests/Branches.Tests/Platform/WslPickerTests.cs#L20) | 4 | — | — |
| WslPickerTests | [InstalledDistributions_AreListedWithoutServiceOnes](../tests/Branches.Tests/Platform/WslPickerTests.cs#L24) | 1 | — | — |
| WslPickerTests | [RepositoryMenu_OffersEveryDistribution](../tests/Branches.Tests/Platform/WslPickerTests.cs#L33) | 1 | — | — |
| WslPickerTests | [PathDialog_RejectsMissingFolder_AndReturnsExistingOne](../tests/Branches.Tests/Platform/WslPickerTests.cs#L46) | 1 | — | — |
| WslTests | [State_IsReadThroughWslAndGitDirMapsBackToNetworkPath](../tests/Branches.Tests/Platform/WslTests.cs#L97) | 1 | — | 1 |
| WslTests | [RepositoryRoot_IsResolvedFromSubfolder](../tests/Branches.Tests/Platform/WslTests.cs#L111) | 1 | — | 1 |
| WslTests | [ProjectsRestoreWslAliasPinsAndKeepCaseDistinctRepositories](../tests/Branches.Tests/Platform/WslTests.cs#L122) | 1 | — | 1 |
| WslTests | [BranchLifecycle_WorksInsideWsl](../tests/Branches.Tests/Platform/WslTests.cs#L158) | 1 | — | 1 |
| WslTests | [InvalidBranchName_IsRejectedInsideWsl](../tests/Branches.Tests/Platform/WslTests.cs#L176) | 1 | — | 1 |
| WslTests | [ConflictingMerge_IsDetectedThroughNetworkPath](../tests/Branches.Tests/Platform/WslTests.cs#L185) | 1 | — | 1 |
| WslTests | [ErrorOutput_IsEnglishSoItCanBeRecognised](../tests/Branches.Tests/Platform/WslTests.cs#L202) | 1 | — | 1 |
| WslTests | [Watcher_PollsNetworkPathAndSeesBranchCreatedInsideWsl](../tests/Branches.Tests/Platform/WslTests.cs#L212) | 1 | — | 1 |
| WslTests | [HungProcess_IsStoppedAndDoesNotLinger](../tests/Branches.Tests/Platform/WslTests.cs#L226) | 1 | — | 1 |
| WslTests | [Log_IsReadThroughWslWithRefsAndUnicode](../tests/Branches.Tests/Platform/WslTests.cs#L241) | 1 | — | 1 |
| WslTests | [LogFilters_ArePassedThroughWslAsPlainText](../tests/Branches.Tests/Platform/WslTests.cs#L260) | 1 | — | 1 |
| WslTests | [LogPaging_AndRefFilter_WorkThroughWsl](../tests/Branches.Tests/Platform/WslTests.cs#L275) | 1 | — | 1 |
| WslTests | [CommitDetailsAndDiff_WorkThroughWslWithUnicodePaths](../tests/Branches.Tests/Platform/WslTests.cs#L295) | 1 | — | 1 |

### Projects

Методов — 89, случаев Core — 109, UiAudit — 0. [Папка с тестами](../tests/Branches.Tests/Projects)

| Класс | Метод | Core | UiAudit | Пропуск |
|---|---|---:|---:|---:|
| MergedLogTests | [Commits_AreMergedByDate_AndKnowTheirRepository](../tests/Branches.Tests/Projects/ProjectTests.cs#L167) | 1 | — | — |
| MergedLogTests | [RepositoryColumn_NamesTheRepository_OnTheFirstRowOfEachRun](../tests/Branches.Tests/Projects/ProjectTests.cs#L184) | 1 | — | — |
| MergedLogTests | [EachRepositoryHasItsOwnLaneBlock_AndLanesPassThroughForeignRows](../tests/Branches.Tests/Projects/ProjectTests.cs#L203) | 1 | — | — |
| MergedLogTests | [RepositoryFilter_ShowsOneRepository](../tests/Branches.Tests/Projects/ProjectTests.cs#L222) | 1 | — | — |
| MergedLogTests | [BranchFilter_ReadsOnlyRepositoriesThatHaveTheBranch](../tests/Branches.Tests/Projects/ProjectTests.cs#L236) | 1 | — | — |
| MergedLogTests | [Paging_ContinuesEachRepositoryWhereItStopped](../tests/Branches.Tests/Projects/ProjectTests.cs#L249) | 1 | — | — |
| MergedLogTests | [SameHashInTwoRepositories_StaysTwoRows_AndParentNavigationStaysInTheRepository](../tests/Branches.Tests/Projects/ProjectTests.cs#L268) | 1 | — | — |
| MergedLogTests | [SingleRepository_BehavesAsBefore](../tests/Branches.Tests/Projects/ProjectTests.cs#L284) | 1 | — | — |
| ProjectDetectorTests | [Scan_FindsRepositoriesOneAndTwoLevelsDown_SortedByName](../tests/Branches.Tests/Projects/ProjectTests.cs#L32) | 1 | — | — |
| ProjectDetectorTests | [Scan_SkipsServiceFolders_AndDoesNotLookInsideFoundRepositories](../tests/Branches.Tests/Projects/ProjectTests.cs#L43) | 1 | — | — |
| ProjectDetectorTests | [Scan_RecognisesWorktreesWithAGitFile](../tests/Branches.Tests/Projects/ProjectTests.cs#L54) | 1 | — | — |
| ProjectDetectorTests | [IdeaMappings_AddDeepRepositories_ToWhatScanningFinds](../tests/Branches.Tests/Projects/ProjectTests.cs#L62) | 1 | — | — |
| ProjectDetectorTests | [Discovery_DoesNotTreatDirectoryLinksAsAdditionalProjectMembers](../tests/Branches.Tests/Projects/ProjectTests.cs#L91) | 1 | — | — |
| ProjectDetectorTests | [IdeaMappings_KeepAnExplicitLinkToADeepRepositoryInsideTheProject](../tests/Branches.Tests/Projects/ProjectTests.cs#L111) | 1 | — | — |
| ProjectDetectorTests | [BrokenVcsXml_FallsBackToScanning](../tests/Branches.Tests/Projects/ProjectTests.cs#L126) | 1 | — | — |
| ProjectDetectorTests | [NothingFound_ForMissingOrEmptyFolders](../tests/Branches.Tests/Projects/ProjectTests.cs#L138) | 1 | — | — |
| ProjectFilesDesignTests | [TreeRowsShareDensityAndAlignAllContent](../tests/Branches.Tests/Projects/ProjectFilesDesignTests.cs#L26) | 12 | — | — |
| ProjectFilesDesignTests | [DensitySwitchUpdatesAlreadyRenderedRows](../tests/Branches.Tests/Projects/ProjectFilesDesignTests.cs#L54) | 1 | — | — |
| ProjectFilesDesignTests | [SearchResultPathAlignsWithItsFilename](../tests/Branches.Tests/Projects/ProjectFilesDesignTests.cs#L71) | 1 | — | — |
| ProjectFilesDesignTests | [LanguageAndComponentFormatsHaveTheirOwnFileGlyphs](../tests/Branches.Tests/Projects/ProjectFilesDesignTests.cs#L89) | 1 | — | — |
| ProjectFilesDesignTests | [CommonFolderNamesGetDistinctGlyphsAndUnknownFoldersKeepTheDefault](../tests/Branches.Tests/Projects/ProjectFilesDesignTests.cs#L133) | 1 | — | — |
| ProjectFilesDesignTests | [FileIconsUseTypeColorsAndKeepFolderAndGenericGlyphs](../tests/Branches.Tests/Projects/ProjectFilesDesignTests.cs#L167) | 1 | — | — |
| ProjectFilesDesignTests | [GitStatusColorsNamesAndPreservesTypeIconsAndSelection](../tests/Branches.Tests/Projects/ProjectFilesDesignTests.cs#L213) | 1 | — | — |
| ProjectFilesGitTests | [EmptyGitDirectoryDoesNotBlockProjectWithNestedRepository](../tests/Branches.Tests/Projects/ProjectFilesGitTests.cs#L13) | 1 | — | — |
| ProjectFilesGitTests | [GitHandlesNestedNegationsGlobalRulesAndUnusualNames](../tests/Branches.Tests/Projects/ProjectFilesGitTests.cs#L27) | 1 | — | — |
| ProjectFilesGitTests | [WorktreeGitFileIsHiddenAndGitIndexIsReadFromTheWorktree](../tests/Branches.Tests/Projects/ProjectFilesGitTests.cs#L44) | 1 | — | — |
| ProjectFilesGitTests | [PreviewDiffFollowsAStagedRenameAndShowsTheWorkingCopy](../tests/Branches.Tests/Projects/ProjectFilesGitTests.cs#L55) | 1 | — | — |
| ProjectFilesGitTests | [PreviewDiffShowsAllWorkingLinesOfAFileStagedForTheFirstCommit](../tests/Branches.Tests/Projects/ProjectFilesGitTests.cs#L71) | 1 | — | — |
| ProjectFilesGitTests | [BlameFollowsFileRenamesAndLeavesLocalLinesUncommitted](../tests/Branches.Tests/Projects/ProjectFilesGitTests.cs#L89) | 2 | — | — |
| ProjectFilesGitTests | [StdinRunnerPreservesNulsAndHonorsTimeoutCancellationAndOutputLimits](../tests/Branches.Tests/Projects/ProjectFilesGitTests.cs#L121) | 1 | — | — |
| ProjectFilesGitTests | [WslIgnoresUseDistributionGitAndPreserveUnicode](../tests/Branches.Tests/Projects/ProjectFilesGitTests.cs#L140) | 1 | — | 1 |
| ProjectFilesGitTests | [RevisionAndWorkingPreviewKeepTheSameBlankLinesAndEmbeddedCarriageReturns](../tests/Branches.Tests/Projects/ProjectFilesGitTests.cs#L159) | 1 | — | — |
| ProjectFilesPlatformTests | [CaseSensitiveRepositoriesKeepIndependentIndexesOnWindowsHost](../tests/Branches.Tests/Projects/ProjectFilesPlatformTests.cs#L11) | 1 | — | — |
| ProjectFilesServiceTests | [ChildrenIncludeEmptyDirectoriesAndUntrackedFiles_ButHideGitAndIgnored](../tests/Branches.Tests/Projects/ProjectFilesServiceTests.cs#L13) | 1 | — | — |
| ProjectFilesServiceTests | [TrackedDescendantsSurviveIgnoredParent_AndNestedRepositoryHasItsOwnRules](../tests/Branches.Tests/Projects/ProjectFilesServiceTests.cs#L42) | 1 | — | — |
| ProjectFilesServiceTests | [CancelingOneListingDoesNotCancelTheSharedTrackedFilesRead](../tests/Branches.Tests/Projects/ProjectFilesServiceTests.cs#L59) | 1 | — | — |
| ProjectFilesServiceTests | [SearchMatchesOnlyFilename_CaseInsensitively_AndIncludesNewlineNames](../tests/Branches.Tests/Projects/ProjectFilesServiceTests.cs#L88) | 1 | — | — |
| ProjectFilesServiceTests | [WorkingTextHasBoundedReads_AndDetectsBinaryAndEmptyFiles](../tests/Branches.Tests/Projects/ProjectFilesServiceTests.cs#L104) | 1 | — | — |
| ProjectFilesServiceTests | [EveryDirectoryListsFoldersFirstAndSortsNamesIgnoringCase](../tests/Branches.Tests/Projects/ProjectFilesServiceTests.cs#L121) | 1 | — | — |
| ProjectFilesServiceTests | [FolderCopyAndMoveIncludeHiddenFilesAndEmptyDirectoriesWithoutReplacingAnything](../tests/Branches.Tests/Projects/ProjectFilesServiceTests.cs#L131) | 1 | — | — |
| ProjectFilesServiceTests | [ProjectEditsProtectRootsNestedRepositoriesAndLinkTargets](../tests/Branches.Tests/Projects/ProjectFilesServiceTests.cs#L150) | 1 | — | — |
| ProjectFilesServiceTests | [DirectorySymlinksAreVisibleButNeverSearched](../tests/Branches.Tests/Projects/ProjectFilesServiceTests.cs#L173) | 1 | — | — |
| ProjectFilesUiTests | [FileTreeCreatesRenamesMovesAndCopiesWithoutOverwritingTheOriginal](../tests/Branches.Tests/Projects/ProjectFilesUiTests.cs#L32) | 1 | — | — |
| ProjectFilesUiTests | [DraggingAFileOntoAFolderRequiresConfirmationBeforeMovingButNotCopying](../tests/Branches.Tests/Projects/ProjectFilesUiTests.cs#L107) | 1 | — | — |
| ProjectFilesUiTests | [FolderMoveConfirmsTheResolvedNameAndEscapeKeepsBothFolders](../tests/Branches.Tests/Projects/ProjectFilesUiTests.cs#L161) | 1 | — | — |
| ProjectFilesUiTests | [FileMenuTargetsTheRightClickedRowAndProtectsTheProjectRoot](../tests/Branches.Tests/Projects/ProjectFilesUiTests.cs#L211) | 1 | — | — |
| ProjectFilesUiTests | [FilesPanelPicksUpNewFilesOnItsRefreshTimer](../tests/Branches.Tests/Projects/ProjectFilesUiTests.cs#L254) | 1 | — | — |
| ProjectFilesUiTests | [ProjectSearchSwitchesScopeAndOpensMatchingFile](../tests/Branches.Tests/Projects/ProjectFilesUiTests.cs#L278) | 1 | — | — |
| ProjectFilesUiTests | [ProjectSearchFooterOpensTheSelectedResultAndCanCancel](../tests/Branches.Tests/Projects/ProjectFilesUiTests.cs#L310) | 1 | — | — |
| ProjectFilesUiTests | [OpeningWorkingFilesFromTreeMarksGitChangesBesideTheirLineNumbers](../tests/Branches.Tests/Projects/ProjectFilesUiTests.cs#L343) | 1 | — | — |
| ProjectFilesUiTests | [FilesToolWindowIsLazyAndVirtualized_AndKeyboardOpensWorkingPreview](../tests/Branches.Tests/Projects/ProjectFilesUiTests.cs#L431) | 1 | — | — |
| ProjectFilesViewModelTests | [TreeReadsOnlyExpandedFolders_AndClearingSearchRestoresSelection](../tests/Branches.Tests/Projects/ProjectFilesViewModelTests.cs#L13) | 1 | — | — |
| ProjectFilesViewModelTests | [RefreshPreservesExpansionAndFindsCreatedAndDeletedFiles](../tests/Branches.Tests/Projects/ProjectFilesViewModelTests.cs#L40) | 1 | — | — |
| ProjectFilesViewModelTests | [SwitchingProjectsInvalidatesInFlightReadsAndSearches](../tests/Branches.Tests/Projects/ProjectFilesViewModelTests.cs#L58) | 1 | — | — |
| ProjectFilesViewModelTests | [SuspendAndReopenDuringLoad_DoesNotLoseDirectoryContents](../tests/Branches.Tests/Projects/ProjectFilesViewModelTests.cs#L77) | 1 | — | — |
| ProjectFilesViewModelTests | [RefreshDuringFirstExpansionReloadsTheExpandedDirectory](../tests/Branches.Tests/Projects/ProjectFilesViewModelTests.cs#L90) | 1 | — | — |
| ProjectFilesViewModelTests | [ClearingSearchAfterDeletionSelectsTheSurvivingParent](../tests/Branches.Tests/Projects/ProjectFilesViewModelTests.cs#L107) | 1 | — | — |
| ProjectFilesViewModelTests | [SearchResultsAreSortedByNameThenPath_NotDiscoveryOrder](../tests/Branches.Tests/Projects/ProjectFilesViewModelTests.cs#L128) | 1 | — | — |
| ProjectFilesViewModelTests | [GitStatusUpdatesCollapsedFoldersAndSelectedSearchRows](../tests/Branches.Tests/Projects/ProjectFilesViewModelTests.cs#L142) | 1 | — | — |
| ProjectFilesViewModelTests | [NewRootCancelsStatusReadAndDiscardsLateResults](../tests/Branches.Tests/Projects/ProjectFilesViewModelTests.cs#L228) | 1 | — | — |
| ProjectFilesViewModelTests | [ProjectStatusesUseMemberPathsAndRemoveOnlyFailedMembersColors](../tests/Branches.Tests/Projects/ProjectFilesViewModelTests.cs#L258) | 1 | — | — |
| ProjectOperationExecutorTests | [ParallelOperations_StartAtMostThreeAndReportInInputOrder](../tests/Branches.Tests/Projects/ProjectOperationExecutorTests.cs#L9) | 1 | — | — |
| ProjectRefreshQueueTests | [WaitingManualRefreshUpgradesSilentRequestAndRunningRefreshAllowsAnotherRequest](../tests/Branches.Tests/Projects/ProjectRefreshQueueTests.cs#L9) | 1 | — | — |
| ProjectUiTests | [DraggingEitherSplitterKeepsBranchCountsAndLogFiltersInsideTheirPanels](../tests/Branches.Tests/Projects/ProjectUiTests.cs#L79) | 2 | — | — |
| ProjectUiTests | [RepositoryGroupsNeverOfferBranchActions](../tests/Branches.Tests/Projects/ProjectUiTests.cs#L158) | 1 | — | — |
| ProjectUiTests | [BranchMenu_NamesTheCurrentBranches_OfTheRepositoriesThatHaveTheBranch](../tests/Branches.Tests/Projects/ProjectUiTests.cs#L181) | 1 | — | — |
| ProjectUiTests | [WidgetBranchSubmenu_UsesTheSameActions](../tests/Branches.Tests/Projects/ProjectUiTests.cs#L204) | 1 | — | — |
| ProjectUiTests | [WidgetOptions_ToggleSynchronousControlAndGrouping](../tests/Branches.Tests/Projects/ProjectUiTests.cs#L226) | 1 | — | — |
| ProjectUiTests | [RepositoryColumn_ExpandsOnClick_AndIsRemembered](../tests/Branches.Tests/Projects/ProjectUiTests.cs#L241) | 1 | — | — |
| ProjectUiTests | [WidgetOpens_FromTheBranchButton](../tests/Branches.Tests/Projects/ProjectUiTests.cs#L277) | 1 | — | — |
| ProjectViewModelTests | [FolderWithRepositories_OpensAsOneProject](../tests/Branches.Tests/Projects/ProjectViewModelTests.cs#L64) | 1 | — | — |
| ProjectViewModelTests | [Checkout_IsSynchronousAcrossRepositories](../tests/Branches.Tests/Projects/ProjectViewModelTests.cs#L90) | 1 | — | — |
| ProjectViewModelTests | [PartialFailure_IsReportedPerRepository_AndCanBeRolledBack](../tests/Branches.Tests/Projects/ProjectViewModelTests.cs#L103) | 1 | — | — |
| ProjectViewModelTests | [PartialFailure_WithoutRollback_LeavesSucceededRepositoriesSwitched](../tests/Branches.Tests/Projects/ProjectViewModelTests.cs#L126) | 1 | — | — |
| ProjectViewModelTests | [PartialCheckoutReportsWhenReturningToThePriorBranchFails](../tests/Branches.Tests/Projects/ProjectViewModelTests.cs#L140) | 1 | — | — |
| ProjectViewModelTests | [PartialCheckoutRestoresTheOriginalDetachedCommit](../tests/Branches.Tests/Projects/ProjectViewModelTests.cs#L160) | 1 | — | — |
| ProjectViewModelTests | [RemoteCheckoutRespectsTheRequestedLocalBranchNameAndReference](../tests/Branches.Tests/Projects/ProjectViewModelTests.cs#L176) | 1 | — | — |
| ProjectViewModelTests | [GroupRemoteRollback_RemovesTheNewTrackingBranchAndRestoresTheOriginalConfig](../tests/Branches.Tests/Projects/ProjectViewModelTests.cs#L195) | 2 | — | — |
| ProjectViewModelTests | [GroupRemoteRollback_ReportsWhichPartsWereRestoredWhenCleanupFails](../tests/Branches.Tests/Projects/ProjectViewModelTests.cs#L231) | 3 | — | — |
| ProjectViewModelTests | [GroupRemoteRollback_PreservesTheNewBranchWhenItsStateChangesIndependently](../tests/Branches.Tests/Projects/ProjectViewModelTests.cs#L284) | 5 | — | — |
| ProjectViewModelTests | [NewBranch_IsCreatedInChosenRepositories_FromTheirCurrentBranches](../tests/Branches.Tests/Projects/ProjectViewModelTests.cs#L346) | 1 | — | — |
| ProjectViewModelTests | [ConflictInOneRepository_ShowsTheBannerForIt](../tests/Branches.Tests/Projects/ProjectViewModelTests.cs#L360) | 1 | — | — |
| ProjectViewModelTests | [ExcludedRepository_LeavesTheProject_AndComesBack](../tests/Branches.Tests/Projects/ProjectViewModelTests.cs#L389) | 1 | — | — |
| ProjectViewModelTests | [SilentRefresh_KeepsCachedMembersUntilExplicitRescan](../tests/Branches.Tests/Projects/ProjectViewModelTests.cs#L404) | 1 | — | — |
| ProjectViewModelTests | [RecentBranches_ComeFromReflog](../tests/Branches.Tests/Projects/ProjectViewModelTests.cs#L436) | 1 | — | — |
| ProjectViewModelTests | [TagCheckout_InEveryRepository](../tests/Branches.Tests/Projects/ProjectViewModelTests.cs#L448) | 1 | — | — |
| ProjectViewModelTests | [SwitchingProjectsFetchesCurrentBranchesWithoutMovingHead](../tests/Branches.Tests/Projects/ProjectViewModelTests.cs#L464) | 1 | — | — |
| ProjectViewModelTests | [Update_WithoutRemotes_FetchesEverywhere_AndSaysWhatWasSkipped](../tests/Branches.Tests/Projects/ProjectViewModelTests.cs#L486) | 1 | — | — |
| ProjectViewModelTests | [CommitActions_RunInTheCommitRepository](../tests/Branches.Tests/Projects/ProjectViewModelTests.cs#L497) | 1 | — | — |

### Regressions

Методов — 14, случаев Core — 17, UiAudit — 0. [Папка с тестами](../tests/Branches.Tests/Regressions)

| Класс | Метод | Core | UiAudit | Пропуск |
|---|---|---:|---:|---:|
| AuditGitRegressionTests | [PartialSelection_AfterTreeRefresh_CommitsOnlySelectedHunk](../tests/Branches.Tests/Regressions/AuditRegressionTests.cs#L106) | 1 | — | — |
| AuditGitRegressionTests | [PartialSelection_AfterExternalEdit_RefusesToCommitDifferentHunk](../tests/Branches.Tests/Regressions/AuditRegressionTests.cs#L132) | 1 | — | — |
| AuditGitRegressionTests | [PartialSelection_PreservesAndChecksNonUtf8PatchBytes](../tests/Branches.Tests/Regressions/AuditRegressionTests.cs#L151) | 2 | — | — |
| AuditGitRegressionTests | [PartialSelection_ProtectsExistingStagedHunksOfTheSameFile](../tests/Branches.Tests/Regressions/AuditRegressionTests.cs#L191) | 2 | — | — |
| AuditGitRegressionTests | [PartialSelection_PreservesPostCommitHunkChangesWhileRestoringUnselectedStaging](../tests/Branches.Tests/Regressions/AuditRegressionTests.cs#L231) | 1 | — | — |
| AuditGitRegressionTests | [Merge_Autocrlf_UsesWorkingCopyLineEndings](../tests/Branches.Tests/Regressions/AuditRegressionTests.cs#L259) | 1 | — | — |
| AuditGitRegressionTests | [WorktreeWatcher_SeesChangesInSharedRefs](../tests/Branches.Tests/Regressions/AuditRegressionTests.cs#L286) | 2 | — | — |
| AuditGitRegressionTests | [CommitDuringRebaseEdit_PreservesFutureRewordMessages](../tests/Branches.Tests/Regressions/AuditRegressionTests.cs#L302) | 1 | — | — |
| AuditGitRegressionTests | [OversizedShelf_IsRejectedWithoutDiscardingUntrackedFile](../tests/Branches.Tests/Regressions/AuditRegressionTests.cs#L322) | 1 | — | — |
| AuditGitRegressionTests | [OversizedExistingShelf_IsRejectedBeforeApply_AndRemainsOnDisk](../tests/Branches.Tests/Regressions/AuditRegressionTests.cs#L337) | 1 | — | — |
| AuditRegressionTests | [ProjectLog_RefreshAfterPaging_DoesNotRepeatPreviouslyLoadedRows](../tests/Branches.Tests/Regressions/AuditRegressionTests.cs#L13) | 1 | — | — |
| AuditRegressionTests | [ProjectLog_RefreshAfterHistoryShrinks_RemovesStaleTail](../tests/Branches.Tests/Regressions/AuditRegressionTests.cs#L31) | 1 | — | — |
| AuditRegressionTests | [LongLine_HighlightingDoesNotAllocateQuadraticIntermediateStrings](../tests/Branches.Tests/Regressions/AuditRegressionTests.cs#L48) | 1 | — | — |
| AuditRegressionTests | [ReloadedDiff_WithDifferentContentAndSameHunkCount_DiscardsOldSelection](../tests/Branches.Tests/Regressions/AuditRegressionTests.cs#L63) | 1 | — | — |

### Repositories

Методов — 60, случаев Core — 87, UiAudit — 0. [Папка с тестами](../tests/Branches.Tests/Repositories)

| Класс | Метод | Core | UiAudit | Пропуск |
|---|---|---:|---:|---:|
| AutoRefreshTests | [CommitMadeOutside_AppearsInTheLogAndKeepsTheSelection](../tests/Branches.Tests/Repositories/AutoRefreshTests.cs#L30) | 1 | — | — |
| AutoRefreshTests | [BranchCreatedOutside_ShowsUpInTheTreeAndAsALabel](../tests/Branches.Tests/Repositories/AutoRefreshTests.cs#L48) | 1 | — | — |
| AutoRefreshTests | [TagCreatedOutside_ShowsUpInTheLogLabels](../tests/Branches.Tests/Repositories/AutoRefreshTests.cs#L59) | 1 | — | — |
| AutoRefreshTests | [CheckoutOutside_MovesTheCurrentBranchMarker](../tests/Branches.Tests/Repositories/AutoRefreshTests.cs#L69) | 1 | — | — |
| AutoRefreshTests | [MergeFromOutside_ShowsTheMergeCommitWithTwoParents](../tests/Branches.Tests/Repositories/AutoRefreshTests.cs#L82) | 1 | — | — |
| DirectLinuxGitProcessTests | [GitSupervisorSelectionIgnoresSidecarsForOtherArchitectures](../tests/Branches.Tests/Repositories/DirectLinuxGitProcessTests.cs#L10) | 1 | — | — |
| DirectLinuxGitProcessTests | [CancellingGitStopsAReparentedChildInAnotherSession](../tests/Branches.Tests/Repositories/DirectLinuxGitProcessTests.cs#L36) | 4 | — | — |
| DirectLinuxGitProcessTests | [DirectCommand_StopsAnOrphanHoldingOnlyAnExtraOutputDescriptor](../tests/Branches.Tests/Repositories/DirectLinuxGitProcessTests.cs#L101) | 4 | — | — |
| DirectLinuxGitProcessTests | [GitSupervisorStopsADetachedHelperOnCancellationOrTimeout](../tests/Branches.Tests/Repositories/DirectLinuxGitProcessTests.cs#L166) | 4 | — | — |
| DirectLinuxGitProcessTests | [GitSupervisorAllowsADetachedHelperToOutliveSuccessfulGit](../tests/Branches.Tests/Repositories/DirectLinuxGitProcessTests.cs#L216) | 2 | — | — |
| DirectLinuxGitProcessTests | [GitSupervisorReturnsThePreparedReferenceValidationError](../tests/Branches.Tests/Repositories/DirectLinuxGitProcessTests.cs#L245) | 2 | — | — |
| GitErrorFormatterTests | [OverwrittenFiles_AreListedOneByOne](../tests/Branches.Tests/Repositories/GitErrorFormatterTests.cs#L12) | 1 | — | — |
| GitErrorFormatterTests | [AuthFailures_AreRecognised](../tests/Branches.Tests/Repositories/GitErrorFormatterTests.cs#L28) | 3 | — | — |
| GitErrorFormatterTests | [Timeout_ExplainsThatPromptsAreDisabled](../tests/Branches.Tests/Repositories/GitErrorFormatterTests.cs#L34) | 1 | — | — |
| GitErrorFormatterTests | [UnknownFailure_KeepsFriendlyMessageAndRawOutput](../tests/Branches.Tests/Repositories/GitErrorFormatterTests.cs#L43) | 1 | — | — |
| GitErrorFormatterTests | [EmptyOutput_StillHasDetails](../tests/Branches.Tests/Repositories/GitErrorFormatterTests.cs#L52) | 1 | — | — |
| GitOperationQueueTests | [CancellingTheActiveOperationKeepsLaterOperationsInOrder](../tests/Branches.Tests/Repositories/GitOperationQueueTests.cs#L8) | 1 | — | — |
| GitPathRecordTests | [RepositoryRootPreservesThePathEnding](../tests/Branches.Tests/Repositories/GitPathRecordTests.cs#L18) | 3 | — | — |
| GitPathRecordTests | [RepositoryStateReadsTheCompleteSeparateGitDirectory](../tests/Branches.Tests/Repositories/GitPathRecordTests.cs#L30) | 2 | — | — |
| GitPathRecordTests | [RepositoryStateFindsTheActualHeadWhenARefIsAlsoNamedHead](../tests/Branches.Tests/Repositories/GitPathRecordTests.cs#L52) | 1 | — | — |
| GitPathRecordTests | [LinkedWorktreeDetectsItsMergeWithANewlineInTheGitDirectoryPath](../tests/Branches.Tests/Repositories/GitPathRecordTests.cs#L66) | 1 | — | — |
| GitPathRecordTests | [ShelfReadsExistingEntriesFromAGitDirectoryEndingInSpace](../tests/Branches.Tests/Repositories/GitPathRecordTests.cs#L84) | 1 | — | — |
| GitPathRecordTests | [LinkedWorktreeWatchesACommonGitDirectoryEndingInSpace](../tests/Branches.Tests/Repositories/GitPathRecordTests.cs#L102) | 1 | — | — |
| GitPathRecordTests | [WslPathConversionKeepsTheFinalSpace](../tests/Branches.Tests/Repositories/GitPathRecordTests.cs#L123) | 1 | — | — |
| GitServiceIntegrationTests | [CreateRenameCheckoutAndDelete_LocalBranches](../tests/Branches.Tests/Repositories/GitServiceIntegrationTests.cs#L13) | 1 | — | — |
| GitServiceIntegrationTests | [RenameCurrentBranch_PreservesHeadUpstreamAndUncommittedChanges](../tests/Branches.Tests/Repositories/GitServiceIntegrationTests.cs#L31) | 1 | — | — |
| GitServiceIntegrationTests | [FetchAndCheckoutRemote_CreatesTrackingBranch](../tests/Branches.Tests/Repositories/GitServiceIntegrationTests.cs#L53) | 1 | — | — |
| GitServiceIntegrationTests | [CheckoutWithConflictingChanges_FailsWithoutLosingWork](../tests/Branches.Tests/Repositories/GitServiceIntegrationTests.cs#L79) | 1 | — | — |
| GitServiceIntegrationTests | [DeleteUnmergedBranch_IsRefusedAndBranchSurvives](../tests/Branches.Tests/Repositories/GitServiceIntegrationTests.cs#L97) | 1 | — | — |
| GitServiceIntegrationTests | [InvalidBranchNames_AreRejected](../tests/Branches.Tests/Repositories/GitServiceIntegrationTests.cs#L120) | 6 | — | — |
| GitServiceIntegrationTests | [ValidBranchNames_AreAccepted](../tests/Branches.Tests/Repositories/GitServiceIntegrationTests.cs#L132) | 3 | — | — |
| GitServiceIntegrationTests | [RepositoryRoot_IsResolvedFromSubfolderAndRejectedForPlainFolder](../tests/Branches.Tests/Repositories/GitServiceIntegrationTests.cs#L140) | 1 | — | — |
| GitServiceIntegrationTests | [AheadAndGoneUpstream_AreReported](../tests/Branches.Tests/Repositories/GitServiceIntegrationTests.cs#L155) | 1 | — | — |
| GitServiceIntegrationTests | [BranchInAnotherWorktree_ExposesItsPath](../tests/Branches.Tests/Repositories/GitServiceIntegrationTests.cs#L178) | 1 | — | — |
| GitServiceIntegrationTests | [HungGitProcess_IsKilledOnTimeout](../tests/Branches.Tests/Repositories/GitServiceIntegrationTests.cs#L193) | 1 | — | — |
| GitServiceIntegrationTests | [CancelledGitProcess_ThrowsPromptly](../tests/Branches.Tests/Repositories/GitServiceIntegrationTests.cs#L205) | 1 | — | — |
| RealRepositoryTests | [RealRepository_StateLogAndGraphAreConsistent](../tests/Branches.Tests/Repositories/RealRepositoryTests.cs#L18) | 1 | — | — |
| RepositoryLocationTests | [WslPaths_AreParsedIntoDistroAndLinuxPath](../tests/Branches.Tests/Repositories/RepositoryLocationTests.cs#L14) | 1 | — | 1 |
| RepositoryLocationTests | [OtherPaths_AreNotWsl](../tests/Branches.Tests/Repositories/RepositoryLocationTests.cs#L28) | 1 | — | 1 |
| RepositoryLocationTests | [LinuxPaths_AreMappedBackToNetworkPaths](../tests/Branches.Tests/Repositories/RepositoryLocationTests.cs#L40) | 1 | — | 1 |
| RepositoryLocationTests | [FromLinuxPath_ForWindowsRepository_Throws](../tests/Branches.Tests/Repositories/RepositoryLocationTests.cs#L48) | 1 | — | 1 |
| RepositoryStateTests | [State_IsReadWithTwoGitCalls](../tests/Branches.Tests/Repositories/RepositoryStateTests.cs#L12) | 1 | — | — |
| RepositoryStateTests | [UnbornBranch_HasNoCommitsButStillReportsGitDir](../tests/Branches.Tests/Repositories/RepositoryStateTests.cs#L27) | 1 | — | — |
| RepositoryStateTests | [PlainFolder_IsReportedAsUnavailable](../tests/Branches.Tests/Repositories/RepositoryStateTests.cs#L43) | 1 | — | — |
| RepositoryStateTests | [CleanRepository_HasNoOperation](../tests/Branches.Tests/Repositories/RepositoryStateTests.cs#L52) | 1 | — | — |
| RepositoryStateTests | [ConflictingMerge_IsReportedAndClearedAfterAbort](../tests/Branches.Tests/Repositories/RepositoryStateTests.cs#L60) | 1 | — | — |
| RepositoryStateTests | [ConflictingRebase_IsReported](../tests/Branches.Tests/Repositories/RepositoryStateTests.cs#L73) | 1 | — | — |
| RepositoryStateTests | [ConflictingCherryPick_IsReported](../tests/Branches.Tests/Repositories/RepositoryStateTests.cs#L84) | 1 | — | — |
| RepositoryStateTests | [ConflictingRevert_IsReported](../tests/Branches.Tests/Repositories/RepositoryStateTests.cs#L94) | 1 | — | — |
| RepositoryStateTests | [LinkedWorktree_UsesItsOwnGitDirAndOperationState](../tests/Branches.Tests/Repositories/RepositoryStateTests.cs#L107) | 1 | — | — |
| RepositoryStateTests | [State_ReportsHeadCommitAndBranchTips](../tests/Branches.Tests/Repositories/RepositoryStateTests.cs#L129) | 1 | — | — |
| RepositoryStateTests | [NewCommit_ChangesTheStateSoDependentViewsKnowToRefresh](../tests/Branches.Tests/Repositories/RepositoryStateTests.cs#L142) | 1 | — | — |
| RepositoryStateTests | [DetachedHead_HasACommitButNoBranch](../tests/Branches.Tests/Repositories/RepositoryStateTests.cs#L158) | 1 | — | — |
| RepositoryWatcherTests | [BranchCreation_RaisesChanged](../tests/Branches.Tests/Repositories/RepositoryWatcherTests.cs#L12) | 2 | — | — |
| RepositoryWatcherTests | [Checkout_RaisesChanged](../tests/Branches.Tests/Repositories/RepositoryWatcherTests.cs#L26) | 2 | — | — |
| RepositoryWatcherTests | [MergeConflict_RaisesChanged](../tests/Branches.Tests/Repositories/RepositoryWatcherTests.cs#L41) | 2 | — | — |
| RepositoryWatcherTests | [WorkingTreeEdits_DoNotRaiseChanged](../tests/Branches.Tests/Repositories/RepositoryWatcherTests.cs#L56) | 2 | — | — |
| RepositoryWatcherTests | [PausedWatcher_StaysSilent](../tests/Branches.Tests/Repositories/RepositoryWatcherTests.cs#L71) | 1 | — | — |
| RepositoryWatcherTests | [BurstOfChanges_IsDebouncedIntoOneEvent](../tests/Branches.Tests/Repositories/RepositoryWatcherTests.cs#L85) | 1 | — | — |
| RepositoryWatcherTests | [Invalidate_RaisesChanged_EvenWithoutFileEvents](../tests/Branches.Tests/Repositories/RepositoryWatcherTests.cs#L104) | 1 | — | — |

### Screenshots

Методов — 36, случаев Core — 0, UiAudit — 41. [Папка с тестами](../tests/Branches.Tests/Screenshots)

| Класс | Метод | Core | UiAudit | Пропуск |
|---|---|---:|---:|---:|
| DetailsScreenshotTests | [MainWindow_WithChangedFilesAndCommitInfo](../tests/Branches.Tests/Screenshots/DetailsScreenshotTests.cs#L119) | — | 1 | — |
| DetailsScreenshotTests | [MainWindow_MergeCommitWithParentChoice_AndFlatList](../tests/Branches.Tests/Screenshots/DetailsScreenshotTests.cs#L131) | — | 1 | — |
| DetailsScreenshotTests | [MainWindow_SeveralCommitsSelected](../tests/Branches.Tests/Screenshots/DetailsScreenshotTests.cs#L144) | — | 1 | — |
| DetailsScreenshotTests | [DiffWindow_SideBySide](../tests/Branches.Tests/Screenshots/DetailsScreenshotTests.cs#L156) | — | 1 | — |
| DetailsScreenshotTests | [DiffWindow_Unified](../tests/Branches.Tests/Screenshots/DetailsScreenshotTests.cs#L163) | — | 1 | — |
| DetailsScreenshotTests | [FileViewWindow_ShowsTheFileAtARevision](../tests/Branches.Tests/Screenshots/DetailsScreenshotTests.cs#L170) | — | 1 | — |
| DetailsScreenshotTests | [DiffWindow_WithWhitespaceShown](../tests/Branches.Tests/Screenshots/DetailsScreenshotTests.cs#L204) | — | 1 | — |
| IdeScreenshotTests | [SettingsWindow_ShowsEditorChoices](../tests/Branches.Tests/Screenshots/IdeScreenshotTests.cs#L54) | — | 1 | — |
| IdeScreenshotTests | [SettingsWindow_WithCustomCommand](../tests/Branches.Tests/Screenshots/IdeScreenshotTests.cs#L67) | — | 1 | — |
| IdeScreenshotTests | [MainWindow_FilesContextMenuHasOpenInIde](../tests/Branches.Tests/Screenshots/IdeScreenshotTests.cs#L80) | — | 1 | — |
| OperationsScreenshotTests | [MainWindow_WithConflictBanner](../tests/Branches.Tests/Screenshots/OperationsScreenshotTests.cs#L53) | — | 1 | — |
| OperationsScreenshotTests | [MainWindow_BranchMenuWithOperations](../tests/Branches.Tests/Screenshots/OperationsScreenshotTests.cs#L66) | — | 1 | — |
| OperationsScreenshotTests | [MainWindow_CommitContextMenu](../tests/Branches.Tests/Screenshots/OperationsScreenshotTests.cs#L95) | — | 1 | — |
| OperationsScreenshotTests | [ChoiceDialog_ResetWithPreview](../tests/Branches.Tests/Screenshots/OperationsScreenshotTests.cs#L111) | — | 1 | — |
| OperationsScreenshotTests | [TagDialog_Empty](../tests/Branches.Tests/Screenshots/OperationsScreenshotTests.cs#L128) | — | 1 | — |
| OperationsScreenshotTests | [RevisionFilesWindow_ListsFiles](../tests/Branches.Tests/Screenshots/OperationsScreenshotTests.cs#L138) | — | 1 | — |
| OperationsScreenshotTests | [MainWindow_AtSmallLogicalSizes](../tests/Branches.Tests/Screenshots/OperationsScreenshotTests.cs#L156) | — | 3 | — |
| OperationsScreenshotTests | [MainWindow_WelcomeWhenNoRepositories](../tests/Branches.Tests/Screenshots/OperationsScreenshotTests.cs#L182) | — | 1 | — |
| OperationsScreenshotTests | [PushDialog_NewBranchWithCommits](../tests/Branches.Tests/Screenshots/OperationsScreenshotTests.cs#L199) | — | 1 | — |
| OperationsScreenshotTests | [PushDialog_ForceWarning](../tests/Branches.Tests/Screenshots/OperationsScreenshotTests.cs#L211) | — | 1 | — |
| OperationsScreenshotTests | [ChoiceDialog_SmartCheckout](../tests/Branches.Tests/Screenshots/OperationsScreenshotTests.cs#L223) | — | 1 | — |
| OperationsScreenshotTests | [CompareWindow_WithCommitsAndFiles](../tests/Branches.Tests/Screenshots/OperationsScreenshotTests.cs#L235) | — | 1 | — |
| OperationsScreenshotTests | [CompareWindow_WorkingTreeFilesOnly](../tests/Branches.Tests/Screenshots/OperationsScreenshotTests.cs#L260) | — | 1 | — |
| OperationsScreenshotTests | [SettingsWindow_WithUpdateOptions](../tests/Branches.Tests/Screenshots/OperationsScreenshotTests.cs#L274) | — | 1 | — |
| ProjectScreenshotTests | [Project_TreeAndLog](../tests/Branches.Tests/Screenshots/ProjectScreenshotTests.cs#L91) | — | 1 | — |
| ProjectScreenshotTests | [Project_GroupedByRepository](../tests/Branches.Tests/Screenshots/ProjectScreenshotTests.cs#L100) | — | 1 | — |
| ProjectScreenshotTests | [Project_BranchWidget_AndRepositorySubmenu](../tests/Branches.Tests/Screenshots/ProjectScreenshotTests.cs#L112) | — | 1 | — |
| ProjectScreenshotTests | [Project_InOtherLanguages](../tests/Branches.Tests/Screenshots/ProjectScreenshotTests.cs#L138) | — | 4 | — |
| ReadmeScreenshotTests | [CaptureReadmeScenarios](../tests/Branches.Tests/Screenshots/ReadmeScreenshotTests.cs#L80) | — | 1 | — |
| ScreenshotTests | [MainWindow_Default](../tests/Branches.Tests/Screenshots/ScreenshotTests.cs#L24) | — | 1 | — |
| ScreenshotTests | [MainWindow_WithErrorAndSearch](../tests/Branches.Tests/Screenshots/ScreenshotTests.cs#L32) | — | 1 | — |
| ScreenshotTests | [MainWindow_TealAccent_Compact](../tests/Branches.Tests/Screenshots/ScreenshotTests.cs#L54) | — | 1 | — |
| ScreenshotTests | [Settings_Appearance](../tests/Branches.Tests/Screenshots/ScreenshotTests.cs#L74) | — | 1 | — |
| ScreenshotTests | [MainWindow_RepositoryFlyoutOpen](../tests/Branches.Tests/Screenshots/ScreenshotTests.cs#L90) | — | 1 | — |
| ScreenshotTests | [MainWindow_BranchMenuOpen](../tests/Branches.Tests/Screenshots/ScreenshotTests.cs#L101) | — | 1 | — |
| ScreenshotTests | [MainWindow_LogWithSelectionAndFilters](../tests/Branches.Tests/Screenshots/ScreenshotTests.cs#L117) | — | 1 | — |

### Settings

Методов — 52, случаев Core — 91, UiAudit — 0. [Папка с тестами](../tests/Branches.Tests/Settings)

| Класс | Метод | Core | UiAudit | Пропуск |
|---|---|---:|---:|---:|
| GitErrorFormatterOperationTests | [LocalChangeBlocks_AreRecognised](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L236) | 4 | — | — |
| GitErrorFormatterOperationTests | [ATimeout_IsNeverALocalChangesBlock](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L243) | 1 | — | — |
| GitErrorFormatterOperationTests | [LocalChangeFiles_AreTheTabIndentedLines](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L250) | 1 | — | — |
| GitErrorFormatterOperationTests | [NotFullyMerged_IsRecognisedAndExplainedWithoutForbiddingForce](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L258) | 1 | — | — |
| GitErrorFormatterOperationTests | [NewOperationFailures_GetTheirOwnExplanation](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L274) | 6 | — | — |
| GraphMetricsColumnsTests | [UpdateForWidth_HidesAuthorThenDate_AsTheLogGetsNarrower](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L313) | 8 | — | — |
| GraphMetricsColumnsTests | [WidthChanges_NotifyTheColumns](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L324) | 1 | — | — |
| JsonSettingsServiceTests | [SaveAndLoad_RoundTripsRepositoriesSelectionAndFavorites](../tests/Branches.Tests/Settings/JsonSettingsServiceTests.cs#L14) | 1 | — | — |
| JsonSettingsServiceTests | [CloseToTray_KeepsSavedValueAndDefaultsToOnForOldFiles](../tests/Branches.Tests/Settings/JsonSettingsServiceTests.cs#L38) | 1 | — | — |
| JsonSettingsServiceTests | [CorruptJson_ReturnsEmptySettings](../tests/Branches.Tests/Settings/JsonSettingsServiceTests.cs#L52) | 1 | — | — |
| JsonSettingsServiceTests | [InvalidShortcutValue_PreservesValidSettingsAcrossSave](../tests/Branches.Tests/Settings/JsonSettingsServiceTests.cs#L64) | 1 | — | — |
| JsonSettingsServiceTests | [Startup_IgnoresInvalidRepositoryPathsAndRestoresValidSelection](../tests/Branches.Tests/Settings/JsonSettingsServiceTests.cs#L91) | 1 | — | — |
| JsonSettingsServiceTests | [Startup_IgnoresAnInvalidSavedSelection](../tests/Branches.Tests/Settings/JsonSettingsServiceTests.cs#L115) | 1 | — | — |
| JsonSettingsServiceTests | [WindowsRepositoryEditors_UseTheLastValueForEquivalentPaths](../tests/Branches.Tests/Settings/JsonSettingsServiceTests.cs#L128) | 1 | — | — |
| JsonSettingsServiceTests | [WslSettings_MergeAliasesWithoutMergingDifferentLinuxPaths](../tests/Branches.Tests/Settings/JsonSettingsServiceTests.cs#L146) | 1 | — | — |
| JsonSettingsServiceTests | [ProjectExclusions_FollowPlatformPathComparison](../tests/Branches.Tests/Settings/JsonSettingsServiceTests.cs#L191) | 2 | — | — |
| JsonSettingsServiceTests | [StartupSettings_UseDefaultsForANonObjectRoot](../tests/Branches.Tests/Settings/JsonSettingsServiceTests.cs#L228) | 3 | — | — |
| JsonSettingsServiceTests | [Load_RestoresCaseInsensitiveFavoriteKeys](../tests/Branches.Tests/Settings/JsonSettingsServiceTests.cs#L240) | 1 | — | 1 |
| JsonSettingsServiceTests | [Layout_RoundTripsAndOldSettingsFilesGetDefaults](../tests/Branches.Tests/Settings/JsonSettingsServiceTests.cs#L255) | 1 | — | — |
| JsonSettingsServiceTests | [Layout_WidthFromFileIsClamped](../tests/Branches.Tests/Settings/JsonSettingsServiceTests.cs#L279) | 3 | — | — |
| JsonSettingsServiceTests | [ConcurrentSaves_DoNotCollide](../tests/Branches.Tests/Settings/JsonSettingsServiceTests.cs#L289) | 1 | — | — |
| JsonSettingsServiceTests | [Terminal_BrokenLayoutIsRepairedOnLoad](../tests/Branches.Tests/Settings/JsonSettingsServiceTests.cs#L304) | 1 | — | — |
| KeyBindingMapTests | [Defaults_CoverEveryCommand_AndMatchTheirKeys](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L17) | 1 | — | — |
| KeyBindingMapTests | [FetchHasNoDefault_AndShowsAsUnassigned](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L33) | 1 | — | — |
| KeyBindingMapTests | [ConfiguredGesture_ReplacesTheDefault_AndIsCaseInsensitive](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L42) | 1 | — | — |
| KeyBindingMapTests | [UnparsableGesture_FallsBackToTheDefault_AndIsReported](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L53) | 1 | — | — |
| KeyBindingMapTests | [UnparsableGestureForACommandWithoutDefault_DisablesIt](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L65) | 1 | — | — |
| KeyBindingMapTests | [SameGestureOnTwoCommands_KeepsTheFirstAndDisablesTheSecond](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L73) | 1 | — | — |
| KeyBindingMapTests | [EmptyString_DisablesACommand_WithoutAProblem](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L86) | 1 | — | — |
| KeyBindingMapTests | [UnknownCommandIds_AreIgnored](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L95) | 1 | — | — |
| LanguageSwitchTests | [Plurals_FollowTheLanguage](../tests/Branches.Tests/Settings/LocalizationTests.cs#L188) | 20 | — | — |
| LanguageSwitchTests | [Templates_AreTranslated_WithArguments](../tests/Branches.Tests/Settings/LocalizationTests.cs#L195) | 1 | — | — |
| LanguageSwitchTests | [UnknownKey_IsShownAsIs_AndUnknownLanguage_FallsBackToEnglish](../tests/Branches.Tests/Settings/LocalizationTests.cs#L208) | 1 | — | — |
| LanguageSwitchTests | [LanguageSetting_IsReadBeforeTheWindowOpens](../tests/Branches.Tests/Settings/LocalizationTests.cs#L217) | 1 | — | — |
| LanguageSwitchTests | [MainWindow_ShowsEnglishTexts](../tests/Branches.Tests/Settings/LocalizationTests.cs#L235) | 1 | — | — |
| LanguageSwitchTests | [SettingsWindow_OffersTheLanguages_AndAsksForRestart](../tests/Branches.Tests/Settings/LocalizationTests.cs#L250) | 1 | — | — |
| RemoteNamesTests | [Split_TakesTheLongestMatchingRemote](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L285) | 1 | — | — |
| RemoteNamesTests | [Split_ReturnsNullWithoutAMatchingRemote_AndDoesNotMatchPartialNames](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L293) | 1 | — | — |
| SettingsNormalizationTests | [OldFileWithoutNewSections_GetsDefaults](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L121) | 1 | — | — |
| SettingsNormalizationTests | [KeyBindings_KeepUserValues_AddMissingDefaults_AndDropNulls](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L133) | 1 | — | — |
| SettingsNormalizationTests | [InvalidUpdateMode_BecomesMerge](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L145) | 1 | — | — |
| SettingsNormalizationTests | [RebaseMode_SurvivesARoundTrip](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L153) | 1 | — | — |
| SettingsNormalizationTests | [EditorSettings_BlankArgumentsFallBack_AndRepositoryKeysIgnoreCase](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L166) | 1 | — | 1 |
| SettingsRestartUiTests | [RestartWaitsUntilTheNewLanguageCanBeReadAtStartup](../tests/Branches.Tests/Settings/SettingsRestartUiTests.cs#L18) | 1 | — | — |
| SettingsRestartUiTests | [AFailedLanguageSaveKeepsSettingsOpenAndLetsTheUserRetry](../tests/Branches.Tests/Settings/SettingsRestartUiTests.cs#L32) | 1 | — | — |
| SettingsViewModelOperationsTests | [UpdateModeAndAutoStash_WriteThroughAndNotify](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L186) | 1 | — | — |
| SettingsViewModelOperationsTests | [ExistingRebaseSetting_ShowsAsSelected](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L202) | 1 | — | — |
| SettingsViewModelOperationsTests | [KeyProblemsAndHints_AreExposed_AndOpenSettingsFileIsOptional](../tests/Branches.Tests/Settings/SettingsAndKeysTests.cs#L209) | 1 | — | — |
| TranslationTableTests | [EveryKeyUsedInCode_IsInEveryLanguage](../tests/Branches.Tests/Settings/LocalizationTests.cs#L84) | 1 | — | — |
| TranslationTableTests | [AllLanguages_HaveTheSameKeys_AndNoUnusedOnes](../tests/Branches.Tests/Settings/LocalizationTests.cs#L100) | 1 | — | — |
| TranslationTableTests | [Translations_KeepThePlaceholders_AndOnlyRussianIsInCyrillic](../tests/Branches.Tests/Settings/LocalizationTests.cs#L117) | 1 | — | — |
| TranslationTableTests | [Sources_ContainNoHardcodedRussianText](../tests/Branches.Tests/Settings/LocalizationTests.cs#L136) | 1 | — | — |

### Support

Методов — 3, случаев Core — 3, UiAudit — 0. [Папка с тестами](../tests/Branches.Tests/Support)

| Класс | Метод | Core | UiAudit | Пропуск |
|---|---|---:|---:|---:|
| TestGitCleanupTests | [CleanupDoesNotTraverseDirectoryLinks](../tests/Branches.Tests/Support/TestGitCleanupTests.cs#L6) | 1 | — | — |
| TestGitCleanupTests | [CleanupWaitsForTransientFileLocks](../tests/Branches.Tests/Support/TestGitCleanupTests.cs#L30) | 1 | — | 1 |
| TestGitCleanupTests | [CleanupStillReportsPersistentFileLocks](../tests/Branches.Tests/Support/TestGitCleanupTests.cs#L54) | 1 | — | 1 |

### Workspace

Методов — 65, случаев Core — 79, UiAudit — 0. [Папка с тестами](../tests/Branches.Tests/Workspace)

| Класс | Метод | Core | UiAudit | Пропуск |
|---|---|---:|---:|---:|
| LargeListTests | [CommitSwitchAndExpansionBatchRows](../tests/Branches.Tests/Workspace/LargeListTests.cs#L16) | 1 | — | — |
| LargeListTests | [ResolvingOneOfSevenHundredConflictsPreservesOtherRows](../tests/Branches.Tests/Workspace/LargeListTests.cs#L68) | 1 | — | — |
| LargeListTests | [TabReachesTheLastRepositoryAcrossVirtualizedRows](../tests/Branches.Tests/Workspace/LargeListTests.cs#L98) | 1 | — | — |
| LargeListTests | [TabTraversesSettingsConflictsAndNoteActionsInOrder](../tests/Branches.Tests/Workspace/LargeListTests.cs#L131) | 1 | — | — |
| MainWindowUiTests | [CtrlF_OpensProjectSearchWithQueryFocused](../tests/Branches.Tests/Workspace/MainWindowUiTests.cs#L20) | 1 | — | — |
| MainWindowUiTests | [Enter_OnBranch_OpensActionMenuWithApplicableItems](../tests/Branches.Tests/Workspace/MainWindowUiTests.cs#L34) | 1 | — | — |
| MainWindowUiTests | [Menu_DisablesInapplicableActionsForCurrentBranch](../tests/Branches.Tests/Workspace/MainWindowUiTests.cs#L52) | 1 | — | — |
| MainWindowUiTests | [Enter_OnGroup_TogglesExpansionInsteadOfOpeningMenu](../tests/Branches.Tests/Workspace/MainWindowUiTests.cs#L69) | 1 | — | — |
| MainWindowUiTests | [BranchModifiersSelectRows_AndContextMenuDeletesOnlyEligibleLocalBranches](../tests/Branches.Tests/Workspace/MainWindowUiTests.cs#L82) | 1 | — | — |
| MainWindowUiTests | [ConfirmedBatchDeleteWaitsForTheActivationRefresh](../tests/Branches.Tests/Workspace/MainWindowUiTests.cs#L152) | 1 | — | — |
| MainWindowUiTests | [Search_RealisesMatchingBranchesInsideCollapsedGroups](../tests/Branches.Tests/Workspace/MainWindowUiTests.cs#L221) | 1 | — | — |
| MainWindowUiTests | [RootGroups_AreExpandedOnOpenAndAfterRefreshWithChanges](../tests/Branches.Tests/Workspace/MainWindowUiTests.cs#L235) | 1 | — | — |
| MainWindowUiTests | [SavedPanelWidth_IsAppliedOnOpen](../tests/Branches.Tests/Workspace/MainWindowUiTests.cs#L251) | 1 | — | — |
| MainWindowUiTests | [HidingBranchesPanel_CollapsesItsColumnAndSplitter_AndRestoresWidth](../tests/Branches.Tests/Workspace/MainWindowUiTests.cs#L262) | 1 | — | — |
| MainWindowUiTests | [RepositoryFlyout_ListsRepositoriesFromViewModel](../tests/Branches.Tests/Workspace/MainWindowUiTests.cs#L282) | 1 | — | — |
| MainWindowUiTests | [DownBeforeSearchDelay_SelectsTheLatestMatchingBranch](../tests/Branches.Tests/Workspace/MainWindowUiTests.cs#L322) | 1 | — | — |
| MainWindowUiTests | [Escape_InSearchBox_ClearsQuery](../tests/Branches.Tests/Workspace/MainWindowUiTests.cs#L337) | 1 | — | — |
| MainWindowUiTests | [LargeBranchAndFileTreesRealizeOnlyTheViewportAndReachTheLastRow](../tests/Branches.Tests/Workspace/MainWindowUiTests.cs#L396) | 1 | — | — |
| MainWindowViewModelTests | [Search_BurstRebuildsOnlyOnceForLatestQuery_AndClearCancelsPendingSearch](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L15) | 1 | — | — |
| MainWindowViewModelTests | [Search_FiltersHierarchyAndKeepsMatchingBranch](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L44) | 1 | — | — |
| MainWindowViewModelTests | [Search_ExpandsEveryGroupSoMatchesAreVisible](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L57) | 1 | — | — |
| MainWindowViewModelTests | [Favorite_IsPersistedAndPinnedAboveBranchSections](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L71) | 1 | — | — |
| MainWindowViewModelTests | [CheckoutCommand_IsDisabledForCurrentBranchAndEnabledForOtherBranch](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L86) | 1 | — | — |
| MainWindowViewModelTests | [SwitchingCancelsThePreviousAutoFetchAndRefreshDoesNotFetchAgain](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L98) | 1 | — | — |
| MainWindowViewModelTests | [OperationStartedWhileBusy_IsQueuedNotDropped](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L126) | 1 | — | — |
| MainWindowViewModelTests | [ManualRefresh_UpgradesAWaitingBackgroundRefreshAndWaitsForIt](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L146) | 1 | — | — |
| MainWindowViewModelTests | [ConflictsFromBeforeSwitchingAwayAndBack_AreNeverPublished](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L169) | 1 | — | — |
| MainWindowViewModelTests | [SwitchingRepositoryDuringOperation_NeverShowsForeignBranches](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L203) | 1 | — | — |
| MainWindowViewModelTests | [Refresh_KeepsSelectionAndCollapsedGroups](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L225) | 1 | — | — |
| MainWindowViewModelTests | [Rename_MovesFavoriteToNewName](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L242) | 1 | — | — |
| MainWindowViewModelTests | [Checkout_OfBranchInAnotherWorktree_ExplainsWhereWithoutCallingGit](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L260) | 1 | — | — |
| MainWindowViewModelTests | [MissingRepositoryFolder_IsMarkedUnavailable](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L279) | 1 | — | — |
| MainWindowViewModelTests | [AddingSubfolder_SelectsRepositoryRootWithoutDuplicates](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L293) | 1 | — | — |
| MainWindowViewModelTests | [AddingNonRepository_ShowsError](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L306) | 1 | — | — |
| MainWindowViewModelTests | [GitFailure_IsExplainedWithAffectedFiles](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L319) | 1 | — | — |
| MainWindowViewModelTests | [SilentRefresh_DoesNotClearVisibleError](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L339) | 1 | — | — |
| MainWindowViewModelTests | [BranchNodes_ShowAheadBehindAndGoneUpstream](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L354) | 1 | — | — |
| MainWindowViewModelTests | [Watcher_IsCreatedForGitDirAndTriggersSilentRefresh](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L372) | 1 | — | — |
| MainWindowViewModelTests | [Watcher_IsReplacedWhenRepositoryChangesAndPausedWhenWindowInactive](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L388) | 1 | — | — |
| MainWindowViewModelTests | [Watcher_DelayedNotificationIsIgnoredAfterSelectionAndWindowClose](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L410) | 1 | — | — |
| MainWindowViewModelTests | [UnfinishedOperation_IsShownNextToBranch](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L441) | 4 | — | — |
| MainWindowViewModelTests | [Layout_IsRestoredFromSettingsWithoutRewritingThem](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L452) | 1 | — | — |
| MainWindowViewModelTests | [Layout_ChangesArePersisted](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L468) | 1 | — | — |
| MainWindowViewModelTests | [PanelWidth_IsClampedSoItCannotDisappear](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L484) | 1 | — | — |
| MainWindowViewModelTests | [FlatMode_ShowsFullBranchNamesWithoutFolders](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L498) | 1 | — | — |
| MainWindowViewModelTests | [Selection_SurvivesSwitchingBetweenFlatAndGroupedMode](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L512) | 1 | — | — |
| MainWindowViewModelTests | [NodeToolTip_ExplainsUpstreamSyncAndWorktree](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L526) | 1 | — | — |
| MainWindowViewModelTests | [Roots_AreMarkedSoTheViewCanStyleThemApartFromFolders](../tests/Branches.Tests/Workspace/MainWindowViewModelTests.cs#L546) | 1 | — | — |
| PanelToggleTests | [RightPanelHasAVisibleCloseButton_InEveryState_AndCanBeReopened](../tests/Branches.Tests/Workspace/PanelToggleTests.cs#L33) | 5 | — | — |
| PanelToggleTests | [PointerClick_OpensAndClosesThePanelRepeatedly](../tests/Branches.Tests/Workspace/PanelToggleTests.cs#L107) | 5 | — | — |
| QuestionHistoryTests | [StaleListCannotOverwriteArchiveOrDeleteNewerNotes](../tests/Branches.Tests/Workspace/QuestionHistoryTests.cs#L28) | 1 | — | — |
| QuestionHistoryTests | [DamagedItemsAreSkippedWithoutLosingOtherLists](../tests/Branches.Tests/Workspace/QuestionHistoryTests.cs#L48) | 1 | — | — |
| QuestionHistoryTests | [CloseCanBeCancelledAndRetriedAfterFailedNoteSave](../tests/Branches.Tests/Workspace/QuestionHistoryTests.cs#L61) | 1 | — | — |
| QuestionHistoryTests | [SelectionsFromCommitWorkingDiffAndFileUseTheSameHistory](../tests/Branches.Tests/Workspace/QuestionHistoryTests.cs#L90) | 2 | — | — |
| QuestionHistoryTests | [QuestionsWorkspaceIsAccessibleWithoutAnOpenRepository](../tests/Branches.Tests/Workspace/QuestionHistoryTests.cs#L262) | 1 | — | — |
| QuestionHistoryTests | [ArchiveAndDeleteAreAvailableFromTheListMenuAndPersist](../tests/Branches.Tests/Workspace/QuestionHistoryTests.cs#L292) | 2 | — | — |
| QuestionHistoryTests | [FailedSaveKeepsTheListEditableAndCanBeRetriedFromThePanel](../tests/Branches.Tests/Workspace/QuestionHistoryTests.cs#L389) | 1 | — | — |
| QuestionHistoryTests | [MarkdownCanBeWrittenToANonSeekableDestination](../tests/Branches.Tests/Workspace/QuestionHistoryTests.cs#L422) | 1 | — | — |
| QuestionHistoryTests | [ListsSavedBeforeArchivingWasAddedLoadAsActive](../tests/Branches.Tests/Workspace/QuestionHistoryTests.cs#L440) | 1 | — | — |
| QuestionHistoryTests | [SidebarRevealsOlderListsAndTogglesWithKeyboard](../tests/Branches.Tests/Workspace/QuestionHistoryTests.cs#L463) | 1 | — | — |
| QuestionHistoryTests | [ProjectGroupsKeepTheirIdentityAndRevealOlderLists](../tests/Branches.Tests/Workspace/QuestionHistoryTests.cs#L499) | 1 | — | — |
| QuestionHistoryTests | [ProjectNoteStartsWithoutCodeAndCanIncludeCodeLater](../tests/Branches.Tests/Workspace/QuestionHistoryTests.cs#L528) | 2 | — | — |
| QuestionHistoryTests | [PreviewKeepsSourceProjectAndLegacyListsCanBeAssigned](../tests/Branches.Tests/Workspace/QuestionHistoryTests.cs#L578) | 1 | — | — |
| QuestionHistoryTests | [TextAndCodeShareOneMarkdownListWithoutEmptyCodeBlocks](../tests/Branches.Tests/Workspace/QuestionHistoryTests.cs#L598) | 1 | — | — |
| QuestionHistoryTests | [MarkdownKeepsCodeFencesAndSeparateLineRanges](../tests/Branches.Tests/Workspace/QuestionHistoryTests.cs#L610) | 1 | — | — |
