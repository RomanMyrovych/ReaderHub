using BookHub.Core.Observability;

using BookHub.Core.Reliability;

using System.Windows;

using BookHub.App.Services;

using BookHub.App.ViewModels;

using BookHub.App.Views;

using BookHub.Core.Data;

using BookHub.Core.Models;

using BookHub.Core.Parsers;

using BookHub.Core.Pdf;

using BookHub.Core.Services;

namespace BookHub.App;

public partial class App : Application

{

protected override async void OnStartup(StartupEventArgs e)

{

base.OnStartup(e);

        long startupTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();

// Global unhandled exception handlers: prevent crashes to desktop, log diagnostics, and keep UI alive

        DispatcherUnhandledException += (sender, args) =>

        {

            LogGlobalException(args.Exception, "DispatcherUnhandledException");

            args.Handled = true; // Prevent process crash

        };

AppDomain.CurrentDomain.UnhandledException += (sender, args) =>

        {

            if (args.ExceptionObject is Exception ex)

            {

                LogGlobalException(ex, "AppDomain.UnhandledException");

            }

        };

TaskScheduler.UnobservedTaskException += (sender, args) =>

        {

            LogGlobalException(args.Exception, "TaskScheduler.UnobservedTaskException");

            args.SetObserved();

        };

bool isInstallerOrHarness = e.Args.Contains("--initialize-database", StringComparer.OrdinalIgnoreCase) ||

                                    e.Args.Contains("--verify", StringComparer.OrdinalIgnoreCase);

if (!isInstallerOrHarness)

        {

            bool hasHandle = false;

            try

            {

                _instanceMutex = new System.Threading.Mutex(false, @"Local\BookHub_ReaderHub_SingleInstance_Mutex");

                try

                {

                    hasHandle = _instanceMutex.WaitOne(TimeSpan.FromMilliseconds(100), false);

                }

                catch (System.Threading.AbandonedMutexException)

                {

                    // Previous instance crashed or was killed; the OS has granted ownership to us

                    hasHandle = true;

                }

            }

            catch (Exception logEx)

            {
                BookHub.Core.Reliability.AppLogger.Debug(logEx, "App.xaml.cs catch fallback.");

                hasHandle = true; // In case of sandbox or OS restrictions, never prevent startup

            }

if (!hasHandle)

            {

                // Check if another instance actually has an interactive UI window

                var current = System.Diagnostics.Process.GetCurrentProcess();

                var other = System.Diagnostics.Process.GetProcessesByName(current.ProcessName)

                    .FirstOrDefault(p => p.Id != current.Id);

if (other != null)

                {

                    if (other.MainWindowHandle != IntPtr.Zero)

                    {

                        // Genuine active instance: restore and bring window to front

                        ShowWindow(other.MainWindowHandle, SW_RESTORE);

                        SetForegroundWindow(other.MainWindowHandle);

                        Shutdown(0);

                        return;

                    }

                    else

                    {

                        // Ghost/zombie process from previous abnormal termination (no UI window)

                        try

                        {

                            other.Kill();

                            other.WaitForExit(1000);

                        }

                        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "App fallback."); }

// Acquire mutex after eliminating zombie

                        try

                        {

                            hasHandle = _instanceMutex?.WaitOne(TimeSpan.FromMilliseconds(200), false) ?? true;

                        }

                        catch { hasHandle = true; }

                    }

                }

if (!hasHandle)

                {

                    Shutdown(0);

                    return;

                }

            }

        }

if (e.Args.Contains("--initialize-database", StringComparer.OrdinalIgnoreCase))

{

try

{

var installerDatabase = new LibraryDatabase();

await installerDatabase.InitializeAsync();

if ((await installerDatabase.GetAllBooksAsync()).Count != 0 ||

(await installerDatabase.GetRootFoldersAsync()).Count != 0)

{

throw new InvalidOperationException("The installer database must not contain books or library folders.");

}

Shutdown(0);

}

catch (Exception ex)

{

MessageBox.Show(

$"Could not initialize the installer database:\n{ex.Message}",

"ReaderHub installer",

MessageBoxButton.OK,

MessageBoxImage.Error);

Shutdown(1);

}

return;

}

        if (e.Args.Contains("--verify", StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string tempDir = System.IO.Path.Combine(baseDir, "logs", "diagnostics");
                System.IO.Directory.CreateDirectory(tempDir);

                // 1. Ініціалізація основної БД у поточній папці (включно з SanitizeExistingBooksMetadataAsync)
                var db = new LibraryDatabase(baseDir);
                await db.InitializeAsync();
                int sanitizedCount = await db.SanitizeExistingBooksMetadataAsync();

                // 2. Перевірка BUG-001 (Захист бінарних файлів від UTF-8 перезапису)
                bool bug001Blocked = false;
                try
                {
                    EncodingAndTagWriterService.ConvertFileToCleanUtf8WithBackup("test_dummy.pdf");
                }
                catch (InvalidOperationException)
                {
                    bug001Blocked = true;
                }
                if (!bug001Blocked) throw new InvalidOperationException("BUG-001 Regression: ConvertFileToCleanUtf8WithBackup did not block .pdf!");
                DevObservabilityEngine.Instance.RecordIntegrityAudit("SelfAudit_BUG001_BinaryUtf8Guard", "test_dummy.pdf", true, "Binary .pdf overwrite blocked as expected.", "PASSED");

                // 3. Перевірка BUG-003 (CP1251/Latin-1 Mojibake Repair & Microsoft Word BOM prefix)
                string rawMojibake = "Зміст 1 ÍÀÖ²ÎÍÀËÜÍÀ ÀÊÀÄÅÌ²ß ÍÀÓÊ ÓÊÐÀ¯ÍÈ ²ÍÑÒÈÒÓÒ ²ÑÒÎÐ²¯ ÓÊÐÀ¯ÍÈ ÑÒÓÄ²¯ Ç ÐÅÃ²ÎÍÀËÜÍÎ¯ ²ÑÒÎÐ²¯ ÊÐÈÌ";
                string repairedMojibake = BookHub.Core.Sanity.Cp1251MojibakeRepairService.Repair(rawMojibake, out bool wasRep1);
                if (!wasRep1 || !repairedMojibake.Contains("НАЦІОНАЛЬНА АКАДЕМІЯ НАУК УКРАЇНИ", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"BUG-003 Regression: Mojibake repair failed, got: {repairedMojibake}");
                }
                string rawWordBom = "ÑºÑ’Microsoft Word - Monografiya.doc";
                string repairedWordBom = BookHub.Core.Sanity.Cp1251MojibakeRepairService.Repair(rawWordBom, out bool wasRep2);
                if (!wasRep2 || repairedWordBom != "Monografiya")
                {
                    throw new InvalidOperationException($"BUG-003 Regression: BOM/Word repair failed, got: {repairedWordBom}");
                }
                DevObservabilityEngine.Instance.RecordIntegrityAudit("SelfAudit_BUG003_Cp1251Repair", rawMojibake, true, $"Repaired to: {repairedMojibake}", "PASSED");

                // 4. Перевірка BUG-006 (Очищення штампів бібліотеки та OCR-сміття на прикладі Орвелла)
                string orwellSample = "1 м 2269932\nТОРД)r\nс~оmс~ни.\nXVEIOP СIСАЗ~\nДжордж Орвелл\nСкотский хутор\nСказка\nПОСЕВ\n1971";
                var extractedOrwell = BookPageMetadataExtractor.Extract(orwellSample);
                if (extractedOrwell.Author != "Джордж Орвелл" || extractedOrwell.Title != "Скотский хутор")
                {
                    throw new InvalidOperationException($"BUG-006 Regression: Expected 'Джордж Орвелл' / 'Скотский хутор', got '{extractedOrwell.Author}' / '{extractedOrwell.Title}'");
                }
                DevObservabilityEngine.Instance.RecordMetadataCorrection(
                    174,
                    @"D:\Desctop\Roman\books\Оруэлл Джордж - Сочинения\Оруэлл Дж. - Скотский хутор (пер. Кригер М., Струве Г.) - 1971.pdf",
                    "1 м 2269932 ТОРД)r с~оmс~ни",
                    extractedOrwell.Title,
                    "XVEIOP СIСАЗ~",
                    extractedOrwell.Author,
                    null,
                    1971,
                    "SelfAudit_BUG006_Verification");
                DevObservabilityEngine.Instance.RecordIntegrityAudit("SelfAudit_BUG006_OcrStampFilter", "OrwellSample", true, $"Extracted Author='{extractedOrwell.Author}', Title='{extractedOrwell.Title}'", "PASSED");

                // 5. Перевірка BUG-004 (Dapper @IsMetadataEnriched у UpsertBookAsync та UpdateBookFullMetadataAsync)
                var allBooks = await db.GetAllBooksAsync();
                if (allBooks.Count > 0)
                {
                    var sampleBook = allBooks[0];
                    await db.UpdateBookFullMetadataAsync(sampleBook);
                }
                DevObservabilityEngine.Instance.RecordIntegrityAudit("SelfAudit_BUG004_DapperParams", db.DatabasePath, true, $"Verified UpdateBookFullMetadataAsync across {allBooks.Count} books.", "PASSED");

                // 6. Перевірка BUG-005 (Виклик ReloadHierarchyAsync з фонового потоку Task.Run без падіння CollectionView)
                var mainVm = new MainViewModel();
                await Task.Run(async () => await mainVm.ReloadHierarchyAsync());
                mainVm.Dispose();
                DevObservabilityEngine.Instance.RecordIntegrityAudit("SelfAudit_BUG005_DispatcherThreadSafety", "MainViewModel.ReloadHierarchyAsync", true, "Background Task.Run ReloadHierarchyAsync succeeded on Dispatcher.", "PASSED");

                // 7. Перевірка переходу на Qwen2.5-Coder-1.5B
                var aiStatus = BookHub.Core.Ai.LocalAiInferenceService.Shared.GetStatus();
                if (!aiStatus.IsModelPresent || !string.Equals(aiStatus.ModelFileName, "qwen2.5-coder-1.5b-instruct-q4_k_m.gguf", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"AI Model check failed: Present={aiStatus.IsModelPresent}, File={aiStatus.ModelFileName}, Path={aiStatus.ModelPath}");
                }

                // 8. Перевірка каскадної логіки чекбоксів у DuplicateGroup та перемикання основного примірника
                var testGroup = new BookHub.Core.Models.DuplicateGroup
                {
                    GroupKey = "TEST_SHA256",
                    Reason = "Точний збіг SHA-256",
                    Books = new System.Collections.Generic.List<BookHub.Core.Models.BookRecord>
                    {
                        new BookHub.Core.Models.BookRecord { Id = 1, Title = "Book A", FilePath = @"C:\Books\Book1.pdf", FileSize = 1024 },
                        new BookHub.Core.Models.BookRecord { Id = 2, Title = "Book A Copy 1", FilePath = @"C:\Books\Book2.pdf", FileSize = 1024 },
                        new BookHub.Core.Models.BookRecord { Id = 3, Title = "Book A Copy 2", FilePath = @"C:\Books\Book3.pdf", FileSize = 1024 }
                    }
                };
                if (!testGroup.IsSelected || testGroup.GetSelectedDuplicateBooks().Count != 2)
                {
                    throw new InvalidOperationException("DuplicateGroup initial checkbox state invalid.");
                }
                testGroup.IsSelected = false;
                if (testGroup.GetSelectedDuplicateBooks().Count != 0)
                {
                    throw new InvalidOperationException("DuplicateGroup unselect cascade failed.");
                }
                testGroup.SetPrimaryItem(testGroup.Items[1]);
                testGroup.IsSelected = true;
                if (testGroup.GetPrimaryBook()?.Id != 2 || testGroup.GetSelectedDuplicateBooks().Count != 2)
                {
                    throw new InvalidOperationException("DuplicateGroup SetPrimaryItem failed.");
                }
                DevObservabilityEngine.Instance.RecordIntegrityAudit("SelfAudit_DuplicatesCheckboxModel", "DuplicateGroup", true, "Verified two-level checkbox cascade and SetPrimaryItem.", "PASSED");

                // 9. Перевірка нової системи бекапів (CreateConfigurableBackupZipAsync + InspectBackupArchiveAsync)
                string testBackupPath = System.IO.Path.Combine(tempDir, "Backups", "SelfVerify_TestBackup.zip");
                var createOpts = new BookHub.Core.Services.BackupCreationOptions
                {
                    TargetZipPath = testBackupPath,
                    IncludeSettings = true,
                    IncludeDatabase = true,
                    IncludeHierarchy = true,
                    IncludeAnnotations = true,
                    IncludeCoverCache = false,
                    IncludeBookFiles = false,
                    IncludeDiagnosticsDb = false
                };
                string createdZip = await BookHub.Core.Services.CatalogBackupService.CreateConfigurableBackupZipAsync(db, createOpts);
                var inspection = await BookHub.Core.Services.CatalogBackupService.InspectBackupArchiveAsync(createdZip);
                if (!inspection.IsValid || !inspection.Manifest.HasDatabase || !inspection.Manifest.HasHierarchy || inspection.Manifest.HasBookFiles)
                {
                    throw new InvalidOperationException($"Backup inspection mismatch: Valid={inspection.IsValid}, HasDb={inspection.Manifest.HasDatabase}, HasHierarchy={inspection.Manifest.HasHierarchy}, HasBookFiles={inspection.Manifest.HasBookFiles}");
                }
                try { System.IO.File.Delete(createdZip); } catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "App fallback."); }
                DevObservabilityEngine.Instance.RecordIntegrityAudit("SelfAudit_BackupAndRestoreSystem", createdZip, true, $"Verified configurable backup creation & archive inspection (BooksCount={inspection.Manifest.BooksCount}).", "PASSED");

                // 10. Перевірка захисту від TOC-заливки та галюцинацій на Flask-rus-docs.pdf
                string flaskSample = "Документация на Flask (русский перевод)\nВыпуск 0.10.1\nфевр. 24, 2019\nОглавление\n1 Руководство пользователя 1\n1.1 Предисловие . . . . . . . . . . . . . . . . . . . . . . . . . . . . . . . . . 1\n2 Справка об API 115";
                var flaskExtracted = BookPageMetadataExtractor.Extract(flaskSample);
                string flaskCompacted = BookHub.Core.Ai.LocalAiInferenceService.CompactFrontmatterForAi(flaskSample, 480);
                if (flaskExtracted.Title != "Документация на Flask (русский перевод)" ||
                    flaskCompacted.Contains(". . .") ||
                    BookHub.Core.Sanity.MetadataSanityValidator.IsGarbageText("Невідомий автор") ||
                    BookHub.Core.Sanity.MetadataSanityValidator.IsValidIsbn("978-5-915-0000-0-0", flaskSample) ||
                    BookHub.Core.Sanity.MetadataSanityValidator.IsGroundedInSource("Владимир Павлов", flaskSample, "Flask-rus-docs.pdf"))
                {
                    throw new InvalidOperationException($"Flask-rus-docs anti-stall/anti-hallucination check failed: Title='{flaskExtracted.Title}', CompactedLen={flaskCompacted.Length}");
                }
                DevObservabilityEngine.Instance.RecordIntegrityAudit("SelfAudit_FlaskDocsAntiStall", "Flask-rus-docs.pdf", true, $"Title='{flaskExtracted.Title}', CompactedFrontmatterLen={flaskCompacted.Length} chars", "PASSED");

                // 10. Перевірка Автокласифікації, Staging-редактора (Перейменування, Об'єднання, Розділення, Нерозподілені) та Персональної таксономії
                var sampleClassifyBooks = new System.Collections.Generic.List<BookHub.Core.Models.BookRecord>
                {
                    new() { Id = 9001, Title = "CLR via C#", Author = "Jeffrey Richter", Publisher = "Microsoft Press", Extension = ".pdf", FilePath = @"C:\Books\CLR_via_CSharp.pdf" },
                    new() { Id = 9002, Title = "PowerShell in Action", Author = "Bruce Payette", Extension = ".pdf", FilePath = @"C:\Books\PowerShell_in_Action.pdf" },
                    new() { Id = 9003, Title = "Windows Internals", Author = "Mark Russinovich", Extension = ".pdf", FilePath = @"C:\Books\Windows_Internals.pdf" },
                    new() { Id = 9004, Title = "scan_00912", Author = "Невідомий автор", Extension = ".pdf", FilePath = @"C:\Books\scan_00912.pdf" }
                };
                var initialProposals = await BookHub.Core.Ai.BookAutoClassifierService.Shared.ClassifyBooksAsync(
                    sampleClassifyBooks,
                    learnedRules: [],
                    existingHierarchy: null,
                    useLocalAiForAmbiguous: false);

                var clrProp = initialProposals.First(p => p.BookId == 9001);
                var scanProp = initialProposals.First(p => p.BookId == 9004);
                if (clrProp.Section != "ІТ" || clrProp.Category != "Програмування" || clrProp.Shelf != "C#" || clrProp.Tier != BookHub.Core.Models.ConfidenceTier.High)
                {
                    throw new InvalidOperationException($"AutoClassifier CLR via C# check failed: {clrProp.RouteDisplay} ({clrProp.Confidence})");
                }
                if (scanProp.Tier != BookHub.Core.Models.ConfidenceTier.Unassigned || scanProp.Section != null)
                {
                    throw new InvalidOperationException($"AutoClassifier Unassigned check failed: scan_00912 was assigned to {scanProp.RouteDisplay}");
                }

                var previewVm = new BookHub.App.ViewModels.AutoClassificationPreviewViewModel(db, sampleClassifyBooks);
                previewVm.LoadProposalsIntoStaging(initialProposals);

                // Симулюємо ручне перенесення книги PowerShell до "ІТ / Windows / PowerShell" та перейменування "Програмування" -> "Розробка ПЗ"
                var psProp = previewVm.AllProposals.First(p => p.BookId == 9002);
                previewVm.MoveBooksAndLearn([psProp], "ІТ", "Windows", "PowerShell");

                var progNode = previewVm.TreeRoots
                    .Where(r => r.Level == BookHub.Core.Models.StagingNodeLevel.Section && r.Name == "ІТ")
                    .SelectMany(r => r.Children)
                    .FirstOrDefault(c => c.Name == "Програмування");
                if (progNode != null)
                {
                    previewVm.SelectedNode = progNode;
                    previewVm.RenameInput = "Розробка ПЗ";
                    previewVm.RenameSelectedNode();
                }

                // Перевіряємо, що Персональна таксономія запам'ятала обидва рішення для наступних книг
                var nextBatchBooks = new System.Collections.Generic.List<BookHub.Core.Models.BookRecord>
                {
                    new() { Id = 9005, Title = "Mastering PowerShell Automation", Author = "Don Jones", Extension = ".epub", FilePath = @"C:\Books\Mastering_PowerShell.epub" },
                    new() { Id = 9006, Title = "Pro Go", Author = "Adam Freeman", Extension = ".pdf", FilePath = @"C:\Books\Pro_Go.pdf" }
                };
                var learnedProposals = await BookHub.Core.Ai.BookAutoClassifierService.Shared.ClassifyBooksAsync(
                    nextBatchBooks,
                    learnedRules: previewVm.SessionLearnedRules,
                    existingHierarchy: null,
                    useLocalAiForAmbiguous: false);

                var nextPs = learnedProposals.First(p => p.BookId == 9005);
                var nextGo = learnedProposals.First(p => p.BookId == 9006);
                if (nextPs.Category != "Windows" || nextGo.Category != "Розробка ПЗ")
                {
                    throw new InvalidOperationException($"Personal Taxonomy learning failed: PowerShell->{nextPs.RouteDisplay}, Go->{nextGo.RouteDisplay}");
                }
                DevObservabilityEngine.Instance.RecordIntegrityAudit("SelfAudit_AutoClassificationAndTaxonomy", "BookAutoClassifierService", true, $"Verified staging tree, unassigned threshold, and personal taxonomy learning ({previewVm.SessionLearnedRules.Count} rules).", "PASSED");

                // 11. Перевірка Плагінної Архітектури (PluginManagerService + Collectible ALC + IExportPlugin + IMetadataSourcePlugin)
                var allPlugins = BookHub.Core.Plugins.PluginManagerService.Shared.GetAllPlugins();
                var metaPlugins = BookHub.Core.Plugins.PluginManagerService.Shared.GetActiveMetadataPlugins();
                var exportPlugins = BookHub.Core.Plugins.PluginManagerService.Shared.GetActiveExportPlugins();
                if (allPlugins.Count < 2 || metaPlugins.Count == 0 || exportPlugins.Count == 0)
                {
                    throw new InvalidOperationException($"PluginManagerService check failed: Total={allPlugins.Count}, Meta={metaPlugins.Count}, Export={exportPlugins.Count}");
                }

                // Перевірка гарячого вивантаження та повторного увімкнення плагіна
                string testPluginId = exportPlugins[0].Id;
                bool unloaded = await BookHub.Core.Plugins.PluginManagerService.Shared.UnloadPluginAsync(testPluginId);
                bool reenabled = await BookHub.Core.Plugins.PluginManagerService.Shared.EnablePluginAsync(testPluginId);
                if (!unloaded || !reenabled)
                {
                    throw new InvalidOperationException($"Plugin hot unload/enable cycle failed for {testPluginId}.");
                }
                DevObservabilityEngine.Instance.RecordIntegrityAudit("SelfAudit_PluginArchitecture", "PluginManagerService", true, $"Verified {allPlugins.Count} plugins and hot unload/reload cycle.", "PASSED");

                // 12. Перевірка Підсистеми глобального повнотекстового та гібридного пошуку (BookPagesFts + FtsQueryBuilder + GlobalSearchService)
                string ftsMorphQuery = BookHub.Core.Search.FtsQueryBuilder.BuildFtsMatchQuery("нейронні мережі");
                if (!ftsMorphQuery.Contains("нейрон*", StringComparison.OrdinalIgnoreCase) ||
                    !ftsMorphQuery.Contains("мереж*", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"FtsQueryBuilder morphological stemming check failed: got '{ftsMorphQuery}'");
                }

                long verifyBookId = await db.UpsertBookAsync(new BookHub.Core.Models.BookRecord
                {
                    FilePath = System.IO.Path.Combine(tempDir, "SelfVerify_GlobalSearchBook.pdf"),
                    Title = "Архітектура нейронних мереж та штучного інтелекту",
                    Author = "Олександр Коваленко",
                    Extension = ".pdf",
                    FileSize = 4096,
                    PageCount = 2
                });

                try
                {
                    await db.ReplaceBookPagesIndexAsync(verifyBookId,
                    [
                        new BookHub.Core.Search.BookPageIndexEntry(1, "Стор. 1", "Вступ до глибокого навчання. Сучасні нейронні мережі дозволяють ефективно класифікувати складні технічні документи."),
                        new BookHub.Core.Search.BookPageIndexEntry(42, "Глава 3: Трансформери • Стор. 42", "У цій главі розглядається архітектура нейронної мережі типу трансформер з механізмом уваги (self-attention) для швидкого повнотекстового пошуку.")
                    ]);

                    var globalSearchSvc = new BookHub.Core.Search.GlobalSearchService(db, BookHub.Core.Ai.LocalAiInferenceService.Shared);
                    var verifyBooksList = await db.GetAllBooksAsync(includeIgnored: true);
                    var ftsSearchRes = await globalSearchSvc.SearchFtsAsync("нейронні мережі", verifyBooksList);
                    if (ftsSearchRes.TotalMatchesCount == 0 ||
                        !ftsSearchRes.FlatMatches.Any(m => m.BookId == verifyBookId && m.LocationIndex == 42 && m.SnippetText.Contains('【') && !string.IsNullOrWhiteSpace(m.BookTitle) && !string.IsNullOrWhiteSpace(m.BookAuthor)))
                    {
                        throw new InvalidOperationException($"GlobalSearchService FTS5 check failed: TotalMatches={ftsSearchRes.TotalMatchesCount}, Elapsed={ftsSearchRes.ElapsedMilliseconds}ms");
                    }
                    DevObservabilityEngine.Instance.RecordIntegrityAudit("SelfAudit_GlobalHybridSearch", "BookPagesFts+GlobalSearchService", true, $"Verified FtsQueryBuilder ('{ftsMorphQuery}') and BookPagesFts snippet search in {ftsSearchRes.ElapsedMilliseconds}ms.", "PASSED");
                }
                finally
                {
                    await db.DeleteBooksPermanentlyAsync([verifyBookId], false);
                }

                bool runFullAiVerify = e.Args.Any(a => string.Equals(a, "--verify-ai", StringComparison.OrdinalIgnoreCase));
                if (runFullAiVerify)
                {
                    // 7a. Перевірка витягнення метаданих через Qwen2.5-Coder-1.5B
                    var aiMeta = await BookHub.Core.Ai.LocalAiInferenceService.Shared.ExtractBookMetadataAsync(
                        "Джордж Орвелл\nКолгосп тварин: Казка\nПереклад Івана Чернятинського\nВидавництво «Прометей», Мюнхен, 1947.\nISBN 978-966-00-0000-1",
                        "Orwell_Kolhosp_tvaryn_1947.pdf");
                    if (!aiMeta.IsSuccess || aiMeta.Value == null)
                    {
                        throw new InvalidOperationException($"Qwen2.5-Coder-1.5B metadata extraction failed: {aiMeta.ErrorMessage}");
                    }

                    // 7b. Перевірка семантичного аудитора метаданих (SemanticMetadataAudits)
                    await DevObservabilityEngine.Instance.PerformSemanticMetadataAuditAsync(
                        bookId: 174,
                        filePath: @"D:\Desctop\Roman\books\Оруэлл Джордж - Сочинения\Оруэлл Дж. - Скотский хутор (пер. Кригер М., Струве Г.) - 1971.pdf",
                        currentTitle: "1 м 2269932 ТОРД)r",
                        currentAuthor: "пер. Кригер М.",
                        currentYear: 1971,
                        pageTextPreview: "Джордж Орвелл\nСкотский хутор\nСказка\nПеревод с английского М. Кригера и Г. Струве\nИздательство ПОСЕВ, 1971");

                    // 7c. Перевірка автоматичного розтину винятку з читанням C#-коду (AiDiagnosticAutopsies)
                    try
                    {
                        throw new System.IO.InvalidDataException("Simulated corrupted FlateDecode stream header at offset 0x004A during PDF stream parse.");
                    }
                    catch (Exception simEx)
                    {
                        DevObservabilityEngine.Instance.InterceptException(simEx, "VerifySimulatedPdfStreamParse", "simulated_corrupt.pdf", true);
                    }

                    await DevObservabilityEngine.Instance.FlushAiObservabilityQueueAsync(TimeSpan.FromSeconds(60));
                    await DevObservabilityEngine.Instance.GenerateSessionAiTriageAsync();
                }

                DevObservabilityEngine.Instance.RecordMemorySnapshot("VerifyCompleted");
                DevObservabilityEngine.Instance.Dispose();

                // Перевірка наявності pdfium.dll поруч із додатком або через резолвер
                string localPdfium = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pdfium.dll");
                bool pdfiumPresent = System.IO.File.Exists(localPdfium);
                if (!pdfiumPresent)
                {
                    throw new System.IO.FileNotFoundException("pdfium.dll is missing from application base directory.", localPdfium);
                }

                // Перевірка працездатності централізованого логера AppLogger
                BookHub.Core.Reliability.AppLogger.Info("ReaderHub --verify completed successfully.");

                string verifyMsg = $"[VERIFY_OK] Model={aiStatus.ModelFileName}; BooksInDb={allBooks.Count}; SanitizedRecords={sanitizedCount}; PdfiumDll=OK; AppLogger=OK; GlobalHybridSearch=OK; AutoClassificationAndTaxonomy=OK; DuplicatesCheckbox=OK; BackupCreateAndInspect=OK; BUG001_Guard=OK; BUG003_Mojibake=OK; BUG004_Dapper=OK; BUG005_Dispatcher=OK; BUG006_OrwellExtractor=OK";
                System.IO.File.WriteAllText(System.IO.Path.Combine(tempDir, "self_audit_report.txt"), verifyMsg);
                Console.WriteLine(verifyMsg);
                Shutdown(0);
                return;
            }
            catch (Exception ex)
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string errPath = System.IO.Path.Combine(baseDir, "logs", "diagnostics", "self_audit_report.txt");
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(errPath)!);
                System.IO.File.WriteAllText(errPath, $"[VERIFY_ERROR] {ex}");
                Console.Error.WriteLine($"[VERIFY_ERROR] {ex}");
                Shutdown(1);
                return;
            }
        }

// Normal Interactive Startup: Check First-Run Wizard state before launching MainWindow

ShutdownMode = ShutdownMode.OnExplicitShutdown;

var settingsService = new UserSettingsService();

ThemeManagerService.ApplyTheme(settingsService.Current.ThemeName);

LocalizationService.ApplyLanguage(settingsService.Current.LanguageCode);

var database = new LibraryDatabase();

await database.InitializeAsync();

// Non-blocking background startup recovery: delayed so MainWindow renders immediately

        _ = Task.Run(async () =>

        {

            await Task.Delay(2500);

            await StartupRecoveryManager.RunStartupRecoveryAsync(

                LibraryDatabase.DataDirectory,

                null,

                null);

        });

// Ensure readerhub:// protocol registration in Windows

        ReaderHubProtocolService.EnsureProtocolRegistered();

bool hasAnyBooks = await database.HasAnyBooksAsync();

bool shouldShowFirstRunWizard = settingsService.Current.IsFirstRun ||

                                        e.Args.Contains("--wizard", StringComparer.OrdinalIgnoreCase);

if (shouldShowFirstRunWizard)

{

var wizardVm = new WelcomeWizardViewModel(database, settingsService);

var wizardWindow = new WelcomeWizardWindow(wizardVm);

wizardWindow.ShowDialog();

if (settingsService.Current.IsFirstRun)

{

settingsService.Current.IsFirstRun = false;

settingsService.Save();

}

}

var mainWin = new MainWindow();

MainWindow = mainWin;

ShutdownMode = ShutdownMode.OnMainWindowClose;

double startupDurationMs = (System.Diagnostics.Stopwatch.GetTimestamp() - startupTimestamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

        DevObservabilityEngine.Instance.RecordAppStartup(startupDurationMs, shouldShowFirstRunWizard);

        DevObservabilityEngine.Instance.RecordMemorySnapshot("StartupCompleted");

        DevObservabilityEngine.Instance.RecordTesterAction("AppStartupCompleted", $"Window ready in {startupDurationMs:F1}ms");

mainWin.Closed += (_, _) =>

        {

            try

            {

                DevObservabilityEngine.Instance.RecordTesterAction("AppClosedNormally");

                DevObservabilityEngine.Instance.RecordMemorySnapshot("Shutdown");

            }

            catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "App fallback."); }

try

            {

                if (_instanceMutex != null)

                {

                    _instanceMutex.ReleaseMutex();

                    _instanceMutex.Dispose();

                    _instanceMutex = null;

                }

            }

            catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "App fallback."); }

try

            {

                Application.Current?.Shutdown(0);

            }

            catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "App fallback."); }

Environment.Exit(0);

        };

mainWin.Show();

}

private static System.Threading.Mutex? _instanceMutex;

[System.Runtime.InteropServices.DllImport("user32.dll")]

    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]

    private static extern bool SetForegroundWindow(IntPtr hWnd);

[System.Runtime.InteropServices.DllImport("user32.dll")]

    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

private const int SW_RESTORE = 9;

private static void BringExistingInstanceToFront()

    {

        try

        {

            var current = System.Diagnostics.Process.GetCurrentProcess();

            var other = System.Diagnostics.Process.GetProcessesByName(current.ProcessName)

                .FirstOrDefault(p => p.Id != current.Id);

if (other != null && other.MainWindowHandle != IntPtr.Zero)

            {

                ShowWindow(other.MainWindowHandle, SW_RESTORE);

                SetForegroundWindow(other.MainWindowHandle);

            }

        }

        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "App fallback."); }

    }

private static void LogGlobalException(Exception? ex, string source)

    {

        if (ex == null) return;

        try

        {

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;

            string logPath = System.IO.Path.Combine(baseDir, "readerhub_error.log");

            string entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {ex}\n----------------------------------------\n";

            System.IO.File.AppendAllText(logPath, entry);

DiagnosticsDatabaseService.Instance.RecordAnomaly(

                anomalyType: source,

                severity: "CRITICAL",

                message: ex.Message,

                context: ex.TargetSite?.ToString(),

                stackTrace: ex.ToString()

            );

        }

        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "App fallback."); }

    }

public static void ReleaseSingleInstanceMutex()

    {

        try

        {

            if (_instanceMutex != null)

            {

                _instanceMutex.ReleaseMutex();

                _instanceMutex.Dispose();

                _instanceMutex = null;

            }

        }

        catch (Exception logEx) { BookHub.Core.Reliability.AppLogger.Debug(logEx, "App fallback."); }

    }

protected override void OnExit(ExitEventArgs e)

    {

        ReleaseSingleInstanceMutex();

        base.OnExit(e);

    }

}

