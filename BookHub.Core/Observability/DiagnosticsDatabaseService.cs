#if DEV_OBSERVABILITY
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dapper;
using Microsoft.Data.Sqlite;

namespace BookHub.Core.Observability;

/// <summary>
/// Dedicated Diagnostics SQLite Database (diagnostics.db) for Debug & Testing builds.
/// Accumulates deep telemetry, performance profiles, step bottlenecks, AI inference traces,
/// silent catch interceptions, watchdog hang detections, GDI/LOH memory leak audits,
/// data integrity post-condition checks, and a bug resolution ledger across all processes
/// (ReaderHub.exe, AllReaderBook.exe, BookSafeRescue.exe) without polluting bookhub.db.
/// </summary>
public sealed class DiagnosticsDatabaseService
{
    private static readonly Lazy<DiagnosticsDatabaseService> _lazyInstance = new(() => new DiagnosticsDatabaseService());
    public static DiagnosticsDatabaseService Instance => _lazyInstance.Value;

    private readonly string _dbPath;
    private readonly string _connectionString;
    private long _currentSessionDbId;
    private readonly object _lock = new();
    private readonly string _processName;

    public string DatabasePath => _dbPath;
    public long CurrentSessionId => _currentSessionDbId;

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);
    private const uint GR_GDIOBJECTS = 0;
    private const uint GR_USEROBJECTS = 1;

    private DiagnosticsDatabaseService()
    {
        _processName = Process.GetCurrentProcess().ProcessName;
        string baseDir = ResolveSharedDiagnosticsBaseDir();
        string diagDir = Path.Combine(baseDir, "logs", "diagnostics");
        try
        {
            Directory.CreateDirectory(diagDir);
        }
        catch { }

        _dbPath = Path.Combine(diagDir, "diagnostics.db");
        _connectionString = $"Data Source={_dbPath};Cache=Shared;Mode=ReadWriteCreate;";

        InitializeAndMigrateSchema();
        SeedKnownIssuesLedger();
        StartSession(Guid.NewGuid().ToString("N"), null, false);
    }

    private static string ResolveSharedDiagnosticsBaseDir()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        // If running from a subfolder like tools/ or bin/, check if parent has debug/logs/diagnostics
        if (Directory.Exists(Path.Combine(baseDir, "logs", "diagnostics")))
            return baseDir;

        var parent = Directory.GetParent(baseDir.TrimEnd('\\', '/'));
        if (parent != null && Directory.Exists(Path.Combine(parent.FullName, "logs", "diagnostics")))
            return parent.FullName;

        return baseDir;
    }

    private SqliteConnection CreateConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=10000; PRAGMA foreign_keys=OFF;";
        cmd.ExecuteNonQuery();
        return conn;
    }

    private void InitializeAndMigrateSchema()
    {
        try
        {
            using var conn = CreateConnection();
            conn.Execute("""
                CREATE TABLE IF NOT EXISTS TestSessions (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SessionGuid TEXT NOT NULL,
                    StartedAt TEXT NOT NULL,
                    EndedAt TEXT NULL,
                    DurationMs REAL NULL,
                    AppVersion TEXT NULL,
                    OsVersion TEXT NULL,
                    CpuCores INTEGER NOT NULL,
                    StartupDurationMs REAL NULL,
                    IsFirstRun INTEGER NOT NULL DEFAULT 0,
                    TotalFilesDiscovered INTEGER NOT NULL DEFAULT 0,
                    TotalFilesProcessed INTEGER NOT NULL DEFAULT 0,
                    SlowFilesCount INTEGER NOT NULL DEFAULT 0,
                    AverageMsPerFile REAL NULL,
                    ThroughputFilesPerSec REAL NULL,
                    Status TEXT NOT NULL DEFAULT 'RUNNING'
                );

                CREATE TABLE IF NOT EXISTS FilePipelineTraces (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SessionId INTEGER NOT NULL,
                    FilePath TEXT NOT NULL,
                    FileName TEXT NOT NULL,
                    Extension TEXT NOT NULL,
                    FileSizeBytes INTEGER NOT NULL,
                    PageCount INTEGER NOT NULL DEFAULT 0,
                    TotalDurationMs REAL NOT NULL,
                    IsSlow INTEGER NOT NULL DEFAULT 0,
                    DominantBottleneckStep TEXT NULL,
                    DominantBottleneckMs REAL NULL,
                    SignatureValidationMs REAL NULL,
                    UnchangedCheckMs REAL NULL,
                    HashComputationMs REAL NULL,
                    MetadataExtractionMs REAL NULL,
                    CoverRenderingMs REAL NULL,
                    DatabaseUpsertMs REAL NULL,
                    FtsExtractionMs REAL NULL,
                    ExtractedAuthor TEXT NULL,
                    ExtractedTitle TEXT NULL,
                    ExtractedYear INTEGER NULL,
                    HadGarbageBeforeFix INTEGER NOT NULL DEFAULT 0,
                    IsSuccess INTEGER NOT NULL DEFAULT 1,
                    FailedStep TEXT NULL,
                    ErrorMessage TEXT NULL,
                    HadMojibake INTEGER NOT NULL DEFAULT 0,
                    WasAutoRepaired INTEGER NOT NULL DEFAULT 0,
                    Timestamp TEXT NOT NULL,
                    FOREIGN KEY(SessionId) REFERENCES TestSessions(Id) ON DELETE CASCADE
                );

                CREATE INDEX IF NOT EXISTS IX_FilePipelineTraces_Session ON FilePipelineTraces(SessionId);
                CREATE INDEX IF NOT EXISTS IX_FilePipelineTraces_IsSlow ON FilePipelineTraces(IsSlow);
                CREATE INDEX IF NOT EXISTS IX_FilePipelineTraces_Ext ON FilePipelineTraces(Extension);

                CREATE TABLE IF NOT EXISTS AiInferenceTraces (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SessionId INTEGER NOT NULL,
                    FilePath TEXT NOT NULL,
                    FileName TEXT NOT NULL,
                    DurationMs REAL NOT NULL,
                    IsSuccess INTEGER NOT NULL,
                    ErrorMessage TEXT NULL,
                    ExtractedAuthor TEXT NULL,
                    ExtractedTitle TEXT NULL,
                    ExtractedYear INTEGER NULL,
                    ExtractedPublisher TEXT NULL,
                    ExtractedIsbn TEXT NULL,
                    PromptPreview TEXT NULL,
                    OutputPreview TEXT NULL,
                    Timestamp TEXT NOT NULL,
                    FOREIGN KEY(SessionId) REFERENCES TestSessions(Id) ON DELETE CASCADE
                );

                CREATE INDEX IF NOT EXISTS IX_AiInferenceTraces_Session ON AiInferenceTraces(SessionId);
                CREATE INDEX IF NOT EXISTS IX_AiInferenceTraces_Success ON AiInferenceTraces(IsSuccess);

                CREATE TABLE IF NOT EXISTS SystemAnomalies (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SessionId INTEGER NOT NULL,
                    AnomalyType TEXT NOT NULL,
                    Severity TEXT NOT NULL DEFAULT 'WARNING',
                    Context TEXT NULL,
                    DurationMs REAL NULL,
                    Message TEXT NOT NULL,
                    StackTrace TEXT NULL,
                    Timestamp TEXT NOT NULL,
                    FOREIGN KEY(SessionId) REFERENCES TestSessions(Id) ON DELETE CASCADE
                );

                CREATE INDEX IF NOT EXISTS IX_SystemAnomalies_Session ON SystemAnomalies(SessionId);
                CREATE INDEX IF NOT EXISTS IX_SystemAnomalies_Severity ON SystemAnomalies(Severity);

                CREATE TABLE IF NOT EXISTS TesterActions (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SessionId INTEGER NOT NULL,
                    ActionName TEXT NOT NULL,
                    TargetInfo TEXT NULL,
                    DurationMs REAL NULL,
                    Timestamp TEXT NOT NULL,
                    FOREIGN KEY(SessionId) REFERENCES TestSessions(Id) ON DELETE CASCADE
                );

                CREATE INDEX IF NOT EXISTS IX_TesterActions_Session ON TesterActions(SessionId);

                CREATE TABLE IF NOT EXISTS MemorySnapshots (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SessionId INTEGER NOT NULL,
                    WorkingSetMb REAL NOT NULL,
                    GcAllocatedMb REAL NOT NULL,
                    ThreadsCount INTEGER NOT NULL,
                    PrivateBytesMb REAL NOT NULL DEFAULT 0,
                    Gen0Count INTEGER NOT NULL DEFAULT 0,
                    Gen1Count INTEGER NOT NULL DEFAULT 0,
                    Gen2Count INTEGER NOT NULL DEFAULT 0,
                    LohSizeMb REAL NOT NULL DEFAULT 0,
                    GdiObjectsCount INTEGER NOT NULL DEFAULT 0,
                    UserObjectsCount INTEGER NOT NULL DEFAULT 0,
                    OpenHandlesCount INTEGER NOT NULL DEFAULT 0,
                    Context TEXT NULL,
                    Timestamp TEXT NOT NULL,
                    FOREIGN KEY(SessionId) REFERENCES TestSessions(Id) ON DELETE CASCADE
                );

                CREATE INDEX IF NOT EXISTS IX_MemorySnapshots_Session ON MemorySnapshots(SessionId);

                CREATE TABLE IF NOT EXISTS MetadataCorrections (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SessionId INTEGER NOT NULL,
                    BookId INTEGER NOT NULL,
                    FilePath TEXT NOT NULL,
                    OldTitle TEXT NULL,
                    NewTitle TEXT NULL,
                    OldAuthor TEXT NULL,
                    NewAuthor TEXT NULL,
                    OldYear INTEGER NULL,
                    NewYear INTEGER NULL,
                    Source TEXT NOT NULL,
                    Timestamp TEXT NOT NULL,
                    FOREIGN KEY(SessionId) REFERENCES TestSessions(Id) ON DELETE CASCADE
                );

                CREATE INDEX IF NOT EXISTS IX_MetadataCorrections_Session ON MetadataCorrections(SessionId);

                CREATE TABLE IF NOT EXISTS KnownIssuesAndResolutions (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    IssueCode TEXT NOT NULL UNIQUE,
                    Title TEXT NOT NULL,
                    RootCause TEXT NOT NULL,
                    SymptomSignature TEXT NOT NULL,
                    ResolutionDetails TEXT NOT NULL,
                    Status TEXT NOT NULL DEFAULT 'FIXED',
                    DiscoveredAt TEXT NOT NULL,
                    FixedAt TEXT NULL,
                    RegressionCount INTEGER NOT NULL DEFAULT 0,
                    LastRegressionAt TEXT NULL
                );

                CREATE TABLE IF NOT EXISTS SilentCatchInterceptions (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SessionId INTEGER NOT NULL,
                    ProcessName TEXT NOT NULL,
                    CallerMethod TEXT NOT NULL,
                    FilePath TEXT NULL,
                    ExceptionType TEXT NOT NULL,
                    ErrorMessage TEXT NOT NULL,
                    StackTrace TEXT NULL,
                    WasRecovered INTEGER NOT NULL DEFAULT 1,
                    Timestamp TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS IX_SilentCatch_Session ON SilentCatchInterceptions(SessionId);
                CREATE INDEX IF NOT EXISTS IX_SilentCatch_Method ON SilentCatchInterceptions(CallerMethod);

                CREATE TABLE IF NOT EXISTS HangAndLoopWatchdogEvents (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SessionId INTEGER NOT NULL,
                    ProcessName TEXT NOT NULL,
                    EventType TEXT NOT NULL,
                    OperationName TEXT NOT NULL,
                    TargetFilePath TEXT NULL,
                    StuckDurationMs REAL NOT NULL,
                    ThreadInfo TEXT NULL,
                    Timestamp TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS IX_Watchdog_Session ON HangAndLoopWatchdogEvents(SessionId);

                CREATE TABLE IF NOT EXISTS DataIntegrityAudits (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SessionId INTEGER NOT NULL,
                    ProcessName TEXT NOT NULL,
                    AuditType TEXT NOT NULL,
                    TargetPath TEXT NOT NULL,
                    IsPassed INTEGER NOT NULL,
                    Details TEXT NOT NULL,
                    MetricsJson TEXT NULL,
                    Timestamp TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS IX_DataAudits_Session ON DataIntegrityAudits(SessionId);
                CREATE INDEX IF NOT EXISTS IX_DataAudits_Passed ON DataIntegrityAudits(IsPassed);

                CREATE TABLE IF NOT EXISTS AiDiagnosticAutopsies (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SessionId INTEGER NOT NULL,
                    ProcessName TEXT NOT NULL,
                    TriggerType TEXT NOT NULL,
                    CallerMethod TEXT NOT NULL,
                    CallerFilePath TEXT NULL,
                    CallerLineNumber INTEGER NOT NULL DEFAULT 0,
                    SourceCodeSnippet TEXT NULL,
                    ExceptionSummary TEXT NOT NULL,
                    RootCauseHypothesis TEXT NOT NULL,
                    ProposedCodeFix TEXT NOT NULL,
                    Severity TEXT NOT NULL DEFAULT 'MEDIUM',
                    MatchedIssueCode TEXT NULL,
                    DurationMs REAL NOT NULL DEFAULT 0,
                    Timestamp TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS IX_AiAutopsies_Session ON AiDiagnosticAutopsies(SessionId);
                CREATE INDEX IF NOT EXISTS IX_AiAutopsies_Trigger ON AiDiagnosticAutopsies(TriggerType);

                CREATE TABLE IF NOT EXISTS SemanticMetadataAudits (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SessionId INTEGER NOT NULL,
                    BookId INTEGER NOT NULL DEFAULT 0,
                    FilePath TEXT NOT NULL,
                    OriginalTitle TEXT NULL,
                    OriginalAuthor TEXT NULL,
                    AnomalyType TEXT NOT NULL,
                    SuggestedTitle TEXT NULL,
                    SuggestedAuthor TEXT NULL,
                    SuggestedYear INTEGER NULL,
                    Confidence REAL NOT NULL DEFAULT 0,
                    AiReasoning TEXT NOT NULL,
                    WasAutoApplied INTEGER NOT NULL DEFAULT 0,
                    Timestamp TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS IX_SemanticAudits_Session ON SemanticMetadataAudits(SessionId);
                CREATE INDEX IF NOT EXISTS IX_SemanticAudits_Anomaly ON SemanticMetadataAudits(AnomalyType);

                CREATE TABLE IF NOT EXISTS ResourceLeakCorrelations (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SessionId INTEGER NOT NULL,
                    ProcessName TEXT NOT NULL,
                    OperationName TEXT NOT NULL,
                    TargetFilePath TEXT NULL,
                    DeltaWorkingSetMb REAL NOT NULL DEFAULT 0,
                    DeltaLohMb REAL NOT NULL DEFAULT 0,
                    DeltaGdiObjects INTEGER NOT NULL DEFAULT 0,
                    DeltaUserObjects INTEGER NOT NULL DEFAULT 0,
                    SuspectedSourceClass TEXT NOT NULL,
                    AiLeakDiagnosis TEXT NOT NULL,
                    RecommendedDisposalFix TEXT NULL,
                    Timestamp TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS IX_LeakCorrelations_Session ON ResourceLeakCorrelations(SessionId);

                CREATE TABLE IF NOT EXISTS SessionAiTriageReports (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    SessionId INTEGER NOT NULL,
                    ProcessName TEXT NOT NULL,
                    TotalAnomaliesAnalyzed INTEGER NOT NULL DEFAULT 0,
                    CriticalFindingsCount INTEGER NOT NULL DEFAULT 0,
                    ExecutiveSummary TEXT NOT NULL,
                    TopBottleneckAnalysis TEXT NOT NULL,
                    RecommendedNextFixes TEXT NOT NULL,
                    Timestamp TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS IX_SessionTriage_Session ON SessionAiTriageReports(SessionId);
            """);

            // Non-destructive column migrations for existing databases
            EnsureColumnExists(conn, "FilePipelineTraces", "IsSuccess", "INTEGER NOT NULL DEFAULT 1");
            EnsureColumnExists(conn, "FilePipelineTraces", "FailedStep", "TEXT NULL");
            EnsureColumnExists(conn, "FilePipelineTraces", "ErrorMessage", "TEXT NULL");
            EnsureColumnExists(conn, "FilePipelineTraces", "HadMojibake", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists(conn, "FilePipelineTraces", "WasAutoRepaired", "INTEGER NOT NULL DEFAULT 0");

            EnsureColumnExists(conn, "MemorySnapshots", "PrivateBytesMb", "REAL NOT NULL DEFAULT 0");
            EnsureColumnExists(conn, "MemorySnapshots", "Gen0Count", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists(conn, "MemorySnapshots", "Gen1Count", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists(conn, "MemorySnapshots", "Gen2Count", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists(conn, "MemorySnapshots", "LohSizeMb", "REAL NOT NULL DEFAULT 0");
            EnsureColumnExists(conn, "MemorySnapshots", "GdiObjectsCount", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists(conn, "MemorySnapshots", "UserObjectsCount", "INTEGER NOT NULL DEFAULT 0");
            EnsureColumnExists(conn, "MemorySnapshots", "OpenHandlesCount", "INTEGER NOT NULL DEFAULT 0");

            EnsureColumnExists(conn, "AiInferenceTraces", "ModelName", "TEXT NULL");
            EnsureColumnExists(conn, "AiInferenceTraces", "TaskType", "TEXT NULL");

            EnsureColumnExists(conn, "SilentCatchInterceptions", "CallerFilePath", "TEXT NULL");
            EnsureColumnExists(conn, "SilentCatchInterceptions", "CallerLineNumber", "INTEGER NOT NULL DEFAULT 0");
        }
        catch { }
    }

    private static void EnsureColumnExists(SqliteConnection conn, string tableName, string columnName, string columnDef)
    {
        try
        {
            var cols = conn.Query<dynamic>($"PRAGMA table_info({tableName});");
            bool exists = cols.Any(c => string.Equals((string)c.name, columnName, StringComparison.OrdinalIgnoreCase));
            if (!exists)
            {
                conn.Execute($"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDef};");
            }
        }
        catch { }
    }

    private void SeedKnownIssuesLedger()
    {
        try
        {
            using var conn = CreateConnection();
            string now = DateTime.UtcNow.ToString("o");
            var issues = new[]
            {
                new
                {
                    IssueCode = "BUG-001-PDF-UTF8-DESTRUCTION",
                    Title = "Втрата контенту PDF після натискання 'Перекодувати у чистий UTF-8'",
                    RootCause = "EncodingAndTagWriterService.ConvertFileToCleanUtf8WithBackup не перевіряв розширення файлу та перезаписував бінарний PDF як текстовий UTF-8, руйнуючи стиснуті потоки FlateDecode.",
                    SymptomSignature = "ConvertFileToCleanUtf8WithBackup on binary extension (.pdf/.djvu/.epub/.cbz)",
                    ResolutionDetails = "Заборонено побайтове текстове перекодування для бінарних/ZIP форматів. Для PDF/DjVu кнопка переведена в режим безпечного лікування CP1251-метаданих у БД без модифікації бінарника; оригінальний PDF відновлено з .bak.",
                    Status = "FIXED",
                    Now = now
                },
                new
                {
                    IssueCode = "BUG-002-MINIMAL-PDF-LOCALE-COMMA",
                    Title = "Порожні сторінки після порятунку DjVu -> PDF у BookSafeRescue",
                    RootCause = "MinimalPdfBuilder форматував координати MediaBox та матриці трансформації cm через інтерполяцію за поточною локаллю (uk-UA/ru-RU з комою 595,20 замість крапки 595.20), а DjvuRescueConverter копіював байти RGBA у BGRA без перестановки каналів R та B.",
                    SymptomSignature = "MinimalPdfBuilder comma in PDF operator or blank rescued PDF page",
                    ResolutionDetails = "Застосовано FormattableString.Invariant у MinimalPdfBuilder, виправлено конвертацію каналів RGBA -> BGRA у DjvuRescueConverter та додано обов'язковий Post-Render Luma Audit створеного PDF.",
                    Status = "FIXED",
                    Now = now
                },
                new
                {
                    IssueCode = "BUG-003-CP1251-MOJIBAKE-METADATA",
                    Title = "Абракадабра (ÍÀÖ²ÎÍÀËÜÍÀ ÀÊÀÄÅÌ²ß... / ÑºÑ’Microsoft) у заголовках PDF/DjVu",
                    RootCause = "Старі слов'янські PDF/DjVu зберігають метадані у однобайтовому Windows-1251 без маркера кодування, які PDFium читає як Latin-1 (ISO-8859-1). MetadataSanityValidator вважав ці символи валідними літерами.",
                    SymptomSignature = "Latin-1 Supplement sequence (0xC0..0xFF) in Title/Author/TOC",
                    ResolutionDetails = "Впроваджено Cp1251MojibakeRepairService, який автоматично виявляє та перекодовує Latin-1 -> CP1251 -> UTF-8 у заголовках, авторах та змісті (TOC), а також виконує автоматичну санацію існуючої bookhub.db.",
                    Status = "FIXED",
                    Now = now
                },
                new
                {
                    IssueCode = "BUG-004-DAPPER-MISSING-PARAM-ENRICHED",
                    Title = "Падіння збереження метаданих (Must add values for @IsMetadataEnriched)",
                    RootCause = "У LibraryDatabase.UpsertBookAsync та UpdateBookFullMetadataAsync у SQL було додано @IsMetadataEnriched, але властивість не передавалася в анонімному об'єкті параметрів Dapper.",
                    SymptomSignature = "Must add values for the following parameters: @IsMetadataEnriched",
                    ResolutionDetails = "Додано передачу book.IsMetadataEnriched у всіх SQL-командах UpsertBookAsync та UpdateBookFullMetadataAsync і додано автоматичний Self-Audit SQL-запитів.",
                    Status = "FIXED",
                    Now = now
                },
                new
                {
                    IssueCode = "BUG-005-WPF-DISPATCHER-COLLECTIONVIEW",
                    Title = "Неспостережувані винятки CollectionView з фонового потоку в ReloadHierarchyAsync",
                    RootCause = "MainViewModel.ReloadHierarchyAsync модифікував ObservableCollection (SectionsHierarchy, FilterSections) напряму з фонового потоку Task.Run.",
                    SymptomSignature = "CollectionView не поддерживает изменения в своем SourceCollection из потока, отличного от потока Dispatcher",
                    ResolutionDetails = "Усі оновлення ObservableCollection у ReloadHierarchyAsync та обробниках ієрархії обгорнуто в Application.Current.Dispatcher.InvokeAsync.",
                    Status = "FIXED",
                    Now = now
                },
                new
                {
                    IssueCode = "BUG-006-OCR-STAMP-GARBAGE-BYPASS",
                    Title = "Бібліотечні штампи ('1 м 2269932 ТОРД)r с~оmс~ни') замість чистих метаданих книги",
                    RootCause = "Книги, проскановані до впровадження валідатора, зберігали штамп у bookhub.db, а при повторному скануванні або читанні прев'ю не оновлювалися з чистих рядків титульної сторінки чи імені файлу.",
                    SymptomSignature = "1 м 2269932 ТОРД or XVEIOP СIСАЗ",
                    ResolutionDetails = "Додано автоматичну ревізію та санацію всіх записів у bookhub.db при старті з витягненням чистих даних із багаторядкового опису та назви файлу.",
                    Status = "FIXED",
                    Now = now
                }
            };

            foreach (var item in issues)
            {
                conn.Execute("""
                    INSERT INTO KnownIssuesAndResolutions (
                        IssueCode, Title, RootCause, SymptomSignature, ResolutionDetails, Status, DiscoveredAt, FixedAt
                    ) VALUES (
                        @IssueCode, @Title, @RootCause, @SymptomSignature, @ResolutionDetails, @Status, @Now, @Now
                    )
                    ON CONFLICT(IssueCode) DO UPDATE SET
                        Title = excluded.Title,
                        RootCause = excluded.RootCause,
                        SymptomSignature = excluded.SymptomSignature,
                        ResolutionDetails = excluded.ResolutionDetails,
                        Status = excluded.Status,
                        FixedAt = COALESCE(KnownIssuesAndResolutions.FixedAt, excluded.FixedAt);
                """, item);
            }
        }
        catch { }
    }

    public long StartSession(string sessionGuid, double? startupDurationMs, bool isFirstRun)
    {
        try
        {
            using var conn = CreateConnection();
            var id = conn.QuerySingle<long>("""
                INSERT INTO TestSessions (
                    SessionGuid, StartedAt, AppVersion, OsVersion, CpuCores, 
                    StartupDurationMs, IsFirstRun, Status
                ) VALUES (
                    @Guid, @StartedAt, @AppVer, @Os, @Cores,
                    @StartupMs, @IsFirstRun, 'RUNNING'
                );
                SELECT last_insert_rowid();
            """, new
            {
                Guid = sessionGuid,
                StartedAt = DateTime.UtcNow.ToString("o"),
                AppVer = $"ReaderHub v7.0-debug ({_processName})",
                Os = Environment.OSVersion.ToString(),
                Cores = Environment.ProcessorCount,
                StartupMs = startupDurationMs,
                IsFirstRun = isFirstRun ? 1 : 0
            });

            lock (_lock)
            {
                _currentSessionDbId = id;
            }
            return id;
        }
        catch
        {
            return 0;
        }
    }

    public void EndSession(long sessionId, int totalDiscovered, int totalProcessed, int slowCount, double avgMs, double throughput)
    {
        try
        {
            using var conn = CreateConnection();
            conn.Execute("""
                UPDATE TestSessions
                SET EndedAt = @EndedAt,
                    DurationMs = (strftime('%s', @EndedAt) - strftime('%s', StartedAt)) * 1000,
                    TotalFilesDiscovered = @Discovered,
                    TotalFilesProcessed = @Processed,
                    SlowFilesCount = @Slow,
                    AverageMsPerFile = @AvgMs,
                    ThroughputFilesPerSec = @Throughput,
                    Status = 'COMPLETED'
                WHERE Id = @Id;
            """, new
            {
                Id = sessionId > 0 ? sessionId : _currentSessionDbId,
                EndedAt = DateTime.UtcNow.ToString("o"),
                Discovered = totalDiscovered,
                Processed = totalProcessed,
                Slow = slowCount,
                AvgMs = avgMs,
                Throughput = throughput
            });
        }
        catch { }
    }

    public void RecordFileTrace(long sessionId, FileScanTrace trace, string? author = null, string? title = null, int? year = null, bool hadGarbage = false)
    {
        if (trace == null) return;
        try
        {
            trace.StepDurationsMs.TryGetValue(FileScanStep.SignatureValidation.ToString(), out double sigMs);
            trace.StepDurationsMs.TryGetValue("UnchangedCheck", out double unchMs);
            trace.StepDurationsMs.TryGetValue(FileScanStep.HashComputation.ToString(), out double hashMs);
            trace.StepDurationsMs.TryGetValue(FileScanStep.MetadataExtraction.ToString(), out double metaMs);
            trace.StepDurationsMs.TryGetValue(FileScanStep.CoverRendering.ToString(), out double covMs);
            trace.StepDurationsMs.TryGetValue(FileScanStep.DatabaseUpsert.ToString(), out double dbMs);
            trace.StepDurationsMs.TryGetValue(FileScanStep.FtsExtraction.ToString(), out double ftsMs);

            using var conn = CreateConnection();
            conn.Execute("""
                INSERT INTO FilePipelineTraces (
                    SessionId, FilePath, FileName, Extension, FileSizeBytes, PageCount,
                    TotalDurationMs, IsSlow, DominantBottleneckStep, DominantBottleneckMs,
                    SignatureValidationMs, UnchangedCheckMs, HashComputationMs, MetadataExtractionMs,
                    CoverRenderingMs, DatabaseUpsertMs, FtsExtractionMs,
                    ExtractedAuthor, ExtractedTitle, ExtractedYear, HadGarbageBeforeFix,
                    IsSuccess, FailedStep, ErrorMessage, HadMojibake, WasAutoRepaired, Timestamp
                ) VALUES (
                    @SessionId, @FilePath, @FileName, @Extension, @FileSizeBytes, @PageCount,
                    @TotalDurationMs, @IsSlow, @DominantStep, @DominantMs,
                    @SigMs, @UnchMs, @HashMs, @MetaMs,
                    @CovMs, @DbMs, @FtsMs,
                    @Author, @Title, @Year, @HadGarbage,
                    @IsSuccess, @FailedStep, @ErrorMessage, @HadMojibake, @WasAutoRepaired, @Timestamp
                );
            """, new
            {
                SessionId = sessionId > 0 ? sessionId : _currentSessionDbId,
                trace.FilePath,
                trace.FileName,
                trace.Extension,
                trace.FileSizeBytes,
                trace.PageCount,
                trace.TotalDurationMs,
                IsSlow = trace.IsSlow ? 1 : 0,
                DominantStep = trace.DominantBottleneckStep,
                DominantMs = trace.DominantBottleneckMs,
                SigMs = sigMs,
                UnchMs = unchMs,
                HashMs = hashMs,
                MetaMs = metaMs,
                CovMs = covMs,
                DbMs = dbMs,
                FtsMs = ftsMs,
                Author = author,
                Title = title,
                Year = year,
                HadGarbage = hadGarbage ? 1 : 0,
                IsSuccess = trace.IsSuccess ? 1 : 0,
                trace.FailedStep,
                trace.ErrorMessage,
                HadMojibake = trace.HadMojibake ? 1 : 0,
                WasAutoRepaired = trace.WasAutoRepaired ? 1 : 0,
                Timestamp = trace.Timestamp.ToString("o")
            });
        }
        catch { }
    }

    public void RecordAiInference(
        long sessionId,
        string filePath,
        double durationMs,
        bool isSuccess,
        string? error,
        string? author = null,
        string? title = null,
        int? year = null,
        string? publisher = null,
        string? isbn = null,
        string? promptPreview = null,
        string? outputPreview = null,
        string? modelName = null,
        string? taskType = null)
    {
        try
        {
            using var conn = CreateConnection();
            conn.Execute("""
                INSERT INTO AiInferenceTraces (
                    SessionId, FilePath, FileName, DurationMs, IsSuccess, ErrorMessage,
                    ExtractedAuthor, ExtractedTitle, ExtractedYear, ExtractedPublisher, ExtractedIsbn,
                    PromptPreview, OutputPreview, ModelName, TaskType, Timestamp
                ) VALUES (
                    @SessionId, @FilePath, @FileName, @DurationMs, @IsSuccess, @ErrorMessage,
                    @Author, @Title, @Year, @Publisher, @Isbn,
                    @PromptPreview, @OutputPreview, @ModelName, @TaskType, @Timestamp
                );
            """, new
            {
                SessionId = sessionId > 0 ? sessionId : _currentSessionDbId,
                FilePath = filePath,
                FileName = Path.GetFileName(filePath),
                DurationMs = Math.Round(durationMs, 2),
                IsSuccess = isSuccess ? 1 : 0,
                ErrorMessage = error,
                Author = author,
                Title = title,
                Year = year,
                Publisher = publisher,
                Isbn = isbn,
                PromptPreview = promptPreview,
                OutputPreview = outputPreview,
                ModelName = modelName ?? "qwen2.5-coder-1.5b-instruct-q4_k_m.gguf",
                TaskType = taskType ?? "MetadataExtraction",
                Timestamp = DateTime.UtcNow.ToString("o")
            });
        }
        catch { }
    }

    public void RecordAnomaly(
        string anomalyType, 
        string severity, 
        string message, 
        string? context = null, 
        double? durationMs = null, 
        string? stackTrace = null,
        long sessionId = 0)
    {
        try
        {
            using var conn = CreateConnection();
            conn.Execute("""
                INSERT INTO SystemAnomalies (
                    SessionId, AnomalyType, Severity, Context, DurationMs, Message, StackTrace, Timestamp
                ) VALUES (
                    @SessionId, @AnomalyType, @Severity, @Context, @DurationMs, @Message, @StackTrace, @Timestamp
                );
            """, new
            {
                SessionId = sessionId > 0 ? sessionId : _currentSessionDbId,
                AnomalyType = anomalyType,
                Severity = severity,
                Context = context,
                DurationMs = durationMs,
                Message = message,
                StackTrace = stackTrace,
                Timestamp = DateTime.UtcNow.ToString("o")
            });

            CheckRegressionAgainstKnownIssues(conn, message, stackTrace);
        }
        catch { }
    }

    public void RecordSilentCatch(
        Exception ex,
        string callerMethod,
        string? filePath = null,
        bool wasRecovered = true,
        long sessionId = 0,
        string? callerFilePath = null,
        int callerLineNumber = 0)
    {
        try
        {
            using var conn = CreateConnection();
            conn.Execute("""
                INSERT INTO SilentCatchInterceptions (
                    SessionId, ProcessName, CallerMethod, FilePath, ExceptionType, ErrorMessage, StackTrace, WasRecovered, CallerFilePath, CallerLineNumber, Timestamp
                ) VALUES (
                    @SessionId, @ProcessName, @CallerMethod, @FilePath, @ExceptionType, @ErrorMessage, @StackTrace, @WasRecovered, @CallerFilePath, @CallerLineNumber, @Timestamp
                );
            """, new
            {
                SessionId = sessionId > 0 ? sessionId : _currentSessionDbId,
                ProcessName = _processName,
                CallerMethod = callerMethod,
                FilePath = filePath,
                ExceptionType = ex.GetType().FullName ?? ex.GetType().Name,
                ErrorMessage = ex.Message,
                StackTrace = ex.StackTrace,
                WasRecovered = wasRecovered ? 1 : 0,
                CallerFilePath = callerFilePath,
                CallerLineNumber = callerLineNumber,
                Timestamp = DateTime.UtcNow.ToString("o")
            });

            CheckRegressionAgainstKnownIssues(conn, ex.Message, ex.StackTrace);
        }
        catch { }
    }

    public void RecordWatchdogEvent(
        string eventType,
        string operationName,
        string? targetFilePath,
        double stuckDurationMs,
        string? threadInfo = null,
        long sessionId = 0)
    {
        try
        {
            using var conn = CreateConnection();
            conn.Execute("""
                INSERT INTO HangAndLoopWatchdogEvents (
                    SessionId, ProcessName, EventType, OperationName, TargetFilePath, StuckDurationMs, ThreadInfo, Timestamp
                ) VALUES (
                    @SessionId, @ProcessName, @EventType, @OperationName, @TargetFilePath, @StuckDurationMs, @ThreadInfo, @Timestamp
                );
            """, new
            {
                SessionId = sessionId > 0 ? sessionId : _currentSessionDbId,
                ProcessName = _processName,
                EventType = eventType,
                OperationName = operationName,
                TargetFilePath = targetFilePath,
                StuckDurationMs = Math.Round(stuckDurationMs, 1),
                ThreadInfo = threadInfo,
                Timestamp = DateTime.UtcNow.ToString("o")
            });
        }
        catch { }
    }

    public void RecordDataIntegrityAudit(
        string auditType,
        string targetPath,
        bool isPassed,
        string details,
        string? metricsJson = null,
        long sessionId = 0)
    {
        try
        {
            using var conn = CreateConnection();
            conn.Execute("""
                INSERT INTO DataIntegrityAudits (
                    SessionId, ProcessName, AuditType, TargetPath, IsPassed, Details, MetricsJson, Timestamp
                ) VALUES (
                    @SessionId, @ProcessName, @AuditType, @TargetPath, @IsPassed, @Details, @MetricsJson, @Timestamp
                );
            """, new
            {
                SessionId = sessionId > 0 ? sessionId : _currentSessionDbId,
                ProcessName = _processName,
                AuditType = auditType,
                TargetPath = targetPath,
                IsPassed = isPassed ? 1 : 0,
                Details = details,
                MetricsJson = metricsJson,
                Timestamp = DateTime.UtcNow.ToString("o")
            });

            if (!isPassed)
            {
                RecordAnomaly($"IntegrityAuditFailed:{auditType}", "CRITICAL", details, targetPath, sessionId: sessionId);
            }
        }
        catch { }
    }

    private static void CheckRegressionAgainstKnownIssues(SqliteConnection conn, string? message, string? stackTrace)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        try
        {
            string combined = $"{message} {stackTrace}";
            if (combined.Contains("@IsMetadataEnriched", StringComparison.OrdinalIgnoreCase))
            {
                MarkIssueRegressed(conn, "BUG-004-DAPPER-MISSING-PARAM-ENRICHED");
            }
            else if (combined.Contains("SourceCollection", StringComparison.OrdinalIgnoreCase) && combined.Contains("Dispatcher", StringComparison.OrdinalIgnoreCase))
            {
                MarkIssueRegressed(conn, "BUG-005-WPF-DISPATCHER-COLLECTIONVIEW");
            }
        }
        catch { }
    }

    private static void MarkIssueRegressed(SqliteConnection conn, string issueCode)
    {
        conn.Execute("""
            UPDATE KnownIssuesAndResolutions
            SET Status = 'REGRESSED',
                RegressionCount = RegressionCount + 1,
                LastRegressionAt = @Now
            WHERE IssueCode = @Code;
        """, new { Code = issueCode, Now = DateTime.UtcNow.ToString("o") });
    }

    public void RecordTesterAction(string actionName, string? targetInfo = null, double? durationMs = null, long sessionId = 0)
    {
        try
        {
            using var conn = CreateConnection();
            conn.Execute("""
                INSERT INTO TesterActions (
                    SessionId, ActionName, TargetInfo, DurationMs, Timestamp
                ) VALUES (
                    @SessionId, @ActionName, @TargetInfo, @DurationMs, @Timestamp
                );
            """, new
            {
                SessionId = sessionId > 0 ? sessionId : _currentSessionDbId,
                ActionName = actionName,
                TargetInfo = targetInfo,
                DurationMs = durationMs,
                Timestamp = DateTime.UtcNow.ToString("o")
            });
        }
        catch { }
    }

    public void RecordMemorySnapshot(string? context = null, long sessionId = 0)
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            double workingSetMb = Math.Round(proc.WorkingSet64 / (1024.0 * 1024.0), 2);
            double privateMb = Math.Round(proc.PrivateMemorySize64 / (1024.0 * 1024.0), 2);
            double gcMb = Math.Round(GC.GetTotalMemory(false) / (1024.0 * 1024.0), 2);
            int threads = proc.Threads.Count;
            int handles = proc.HandleCount;

            int gen0 = GC.CollectionCount(0);
            int gen1 = GC.CollectionCount(1);
            int gen2 = GC.CollectionCount(2);

            double lohMb = 0;
            try
            {
                var gcInfo = GC.GetGCMemoryInfo();
                if (gcInfo.GenerationInfo.Length > 3)
                {
                    lohMb = Math.Round(gcInfo.GenerationInfo[3].SizeAfterBytes / (1024.0 * 1024.0), 2);
                }
            }
            catch { }

            int gdiObjects = 0;
            int userObjects = 0;
            try
            {
                gdiObjects = (int)GetGuiResources(proc.Handle, GR_GDIOBJECTS);
                userObjects = (int)GetGuiResources(proc.Handle, GR_USEROBJECTS);
            }
            catch { }

            using var conn = CreateConnection();
            conn.Execute("""
                INSERT INTO MemorySnapshots (
                    SessionId, WorkingSetMb, GcAllocatedMb, ThreadsCount,
                    PrivateBytesMb, Gen0Count, Gen1Count, Gen2Count, LohSizeMb,
                    GdiObjectsCount, UserObjectsCount, OpenHandlesCount, Context, Timestamp
                ) VALUES (
                    @SessionId, @WorkingSetMb, @GcMb, @Threads,
                    @PrivateMb, @Gen0, @Gen1, @Gen2, @LohMb,
                    @Gdi, @User, @Handles, @Context, @Timestamp
                );
            """, new
            {
                SessionId = sessionId > 0 ? sessionId : _currentSessionDbId,
                WorkingSetMb = workingSetMb,
                GcMb = gcMb,
                Threads = threads,
                PrivateMb = privateMb,
                Gen0 = gen0,
                Gen1 = gen1,
                Gen2 = gen2,
                LohMb = lohMb,
                Gdi = gdiObjects,
                User = userObjects,
                Handles = handles,
                Context = context,
                Timestamp = DateTime.UtcNow.ToString("o")
            });

            // Detect GDI or Memory leak thresholds
            if (gdiObjects > 2500)
            {
                RecordAnomaly("GdiHandleLeakWarning", "WARNING", $"High GDI object count detected: {gdiObjects} (Context: {context})", context);
            }
        }
        catch { }
    }

    public void RecordMetadataCorrection(
        long bookId,
        string filePath,
        string? oldTitle,
        string? newTitle,
        string? oldAuthor,
        string? newAuthor,
        int? oldYear,
        int? newYear,
        string source,
        long sessionId = 0)
    {
        try
        {
            using var conn = CreateConnection();
            conn.Execute("""
                INSERT INTO MetadataCorrections (
                    SessionId, BookId, FilePath, OldTitle, NewTitle, OldAuthor, NewAuthor, OldYear, NewYear, Source, Timestamp
                ) VALUES (
                    @SessionId, @BookId, @FilePath, @OldTitle, @NewTitle, @OldAuthor, @NewAuthor, @OldYear, @NewYear, @Source, @Timestamp
                );
            """, new
            {
                SessionId = sessionId > 0 ? sessionId : _currentSessionDbId,
                BookId = bookId,
                FilePath = filePath,
                OldTitle = oldTitle,
                NewTitle = newTitle,
                OldAuthor = oldAuthor,
                NewAuthor = newAuthor,
                OldYear = oldYear,
                NewYear = newYear,
                Source = source,
                Timestamp = DateTime.UtcNow.ToString("o")
            });
        }
        catch { }
    }

    public (double WorkingSetMb, double PrivateMb, double LohMb, int GdiObjects, int UserObjects) CaptureProcessResourceMetrics()
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            double workingSetMb = Math.Round(proc.WorkingSet64 / (1024.0 * 1024.0), 2);
            double privateMb = Math.Round(proc.PrivateMemorySize64 / (1024.0 * 1024.0), 2);
            double lohMb = 0;
            try
            {
                var gcInfo = GC.GetGCMemoryInfo();
                if (gcInfo.GenerationInfo.Length > 3)
                {
                    lohMb = Math.Round(gcInfo.GenerationInfo[3].SizeAfterBytes / (1024.0 * 1024.0), 2);
                }
            }
            catch { }

            int gdiObjects = 0;
            int userObjects = 0;
            try
            {
                gdiObjects = (int)GetGuiResources(proc.Handle, GR_GDIOBJECTS);
                userObjects = (int)GetGuiResources(proc.Handle, GR_USEROBJECTS);
            }
            catch { }

            return (workingSetMb, privateMb, lohMb, gdiObjects, userObjects);
        }
        catch
        {
            return (0, 0, 0, 0, 0);
        }
    }

    public string GetKnownIssuesCompactList()
    {
        try
        {
            using var conn = CreateConnection();
            var rows = conn.Query<(string IssueCode, string Title)>("SELECT IssueCode, Title FROM KnownIssuesAndResolutions;");
            return string.Join("; ", rows.Select(r => $"{r.IssueCode} ({r.Title})"));
        }
        catch
        {
            return string.Empty;
        }
    }

    public void RecordAiDiagnosticAutopsy(
        string triggerType,
        string callerMethod,
        string? callerFilePath,
        int callerLineNumber,
        string? sourceCodeSnippet,
        string exceptionSummary,
        string rootCauseHypothesis,
        string proposedCodeFix,
        string severity,
        string? matchedIssueCode,
        double durationMs,
        long sessionId = 0)
    {
        try
        {
            using var conn = CreateConnection();
            conn.Execute("""
                INSERT INTO AiDiagnosticAutopsies (
                    SessionId, ProcessName, TriggerType, CallerMethod, CallerFilePath, CallerLineNumber,
                    SourceCodeSnippet, ExceptionSummary, RootCauseHypothesis, ProposedCodeFix,
                    Severity, MatchedIssueCode, DurationMs, Timestamp
                ) VALUES (
                    @SessionId, @ProcessName, @TriggerType, @CallerMethod, @CallerFilePath, @CallerLineNumber,
                    @SourceCodeSnippet, @ExceptionSummary, @RootCauseHypothesis, @ProposedCodeFix,
                    @Severity, @MatchedIssueCode, @DurationMs, @Timestamp
                );
            """, new
            {
                SessionId = sessionId > 0 ? sessionId : _currentSessionDbId,
                ProcessName = _processName,
                TriggerType = triggerType,
                CallerMethod = callerMethod,
                CallerFilePath = callerFilePath,
                CallerLineNumber = callerLineNumber,
                SourceCodeSnippet = sourceCodeSnippet,
                ExceptionSummary = exceptionSummary,
                RootCauseHypothesis = rootCauseHypothesis,
                ProposedCodeFix = proposedCodeFix,
                Severity = string.IsNullOrWhiteSpace(severity) ? "MEDIUM" : severity,
                MatchedIssueCode = matchedIssueCode,
                DurationMs = Math.Round(durationMs, 2),
                Timestamp = DateTime.UtcNow.ToString("o")
            });
        }
        catch { }
    }

    public void RecordSemanticMetadataAudit(
        long bookId,
        string filePath,
        string? originalTitle,
        string? originalAuthor,
        string anomalyType,
        string? suggestedTitle,
        string? suggestedAuthor,
        int? suggestedYear,
        double confidence,
        string aiReasoning,
        bool wasAutoApplied,
        long sessionId = 0)
    {
        try
        {
            using var conn = CreateConnection();
            conn.Execute("""
                INSERT INTO SemanticMetadataAudits (
                    SessionId, BookId, FilePath, OriginalTitle, OriginalAuthor, AnomalyType,
                    SuggestedTitle, SuggestedAuthor, SuggestedYear, Confidence, AiReasoning, WasAutoApplied, Timestamp
                ) VALUES (
                    @SessionId, @BookId, @FilePath, @OriginalTitle, @OriginalAuthor, @AnomalyType,
                    @SuggestedTitle, @SuggestedAuthor, @SuggestedYear, @Confidence, @AiReasoning, @WasAutoApplied, @Timestamp
                );
            """, new
            {
                SessionId = sessionId > 0 ? sessionId : _currentSessionDbId,
                BookId = bookId,
                FilePath = filePath,
                OriginalTitle = originalTitle,
                OriginalAuthor = originalAuthor,
                AnomalyType = anomalyType,
                SuggestedTitle = suggestedTitle,
                SuggestedAuthor = suggestedAuthor,
                SuggestedYear = suggestedYear,
                Confidence = Math.Round(confidence, 3),
                AiReasoning = aiReasoning,
                WasAutoApplied = wasAutoApplied ? 1 : 0,
                Timestamp = DateTime.UtcNow.ToString("o")
            });
        }
        catch { }
    }

    public void RecordResourceLeakCorrelation(
        string operationName,
        string? targetFilePath,
        double deltaWorkingSetMb,
        double deltaLohMb,
        int deltaGdiObjects,
        int deltaUserObjects,
        string suspectedSourceClass,
        string aiLeakDiagnosis,
        string? recommendedDisposalFix = null,
        long sessionId = 0)
    {
        try
        {
            using var conn = CreateConnection();
            conn.Execute("""
                INSERT INTO ResourceLeakCorrelations (
                    SessionId, ProcessName, OperationName, TargetFilePath,
                    DeltaWorkingSetMb, DeltaLohMb, DeltaGdiObjects, DeltaUserObjects,
                    SuspectedSourceClass, AiLeakDiagnosis, RecommendedDisposalFix, Timestamp
                ) VALUES (
                    @SessionId, @ProcessName, @OperationName, @TargetFilePath,
                    @DeltaWorkingSetMb, @DeltaLohMb, @DeltaGdiObjects, @DeltaUserObjects,
                    @SuspectedSourceClass, @AiLeakDiagnosis, @RecommendedDisposalFix, @Timestamp
                );
            """, new
            {
                SessionId = sessionId > 0 ? sessionId : _currentSessionDbId,
                ProcessName = _processName,
                OperationName = operationName,
                TargetFilePath = targetFilePath,
                DeltaWorkingSetMb = Math.Round(deltaWorkingSetMb, 2),
                DeltaLohMb = Math.Round(deltaLohMb, 2),
                DeltaGdiObjects = deltaGdiObjects,
                DeltaUserObjects = deltaUserObjects,
                SuspectedSourceClass = suspectedSourceClass,
                AiLeakDiagnosis = aiLeakDiagnosis,
                RecommendedDisposalFix = recommendedDisposalFix,
                Timestamp = DateTime.UtcNow.ToString("o")
            });
        }
        catch { }
    }

    public void RecordSessionAiTriageReport(
        int totalAnomaliesAnalyzed,
        int criticalFindingsCount,
        string executiveSummary,
        string topBottleneckAnalysis,
        string recommendedNextFixes,
        long sessionId = 0)
    {
        try
        {
            using var conn = CreateConnection();
            conn.Execute("""
                INSERT INTO SessionAiTriageReports (
                    SessionId, ProcessName, TotalAnomaliesAnalyzed, CriticalFindingsCount,
                    ExecutiveSummary, TopBottleneckAnalysis, RecommendedNextFixes, Timestamp
                ) VALUES (
                    @SessionId, @ProcessName, @TotalAnomaliesAnalyzed, @CriticalFindingsCount,
                    @ExecutiveSummary, @TopBottleneckAnalysis, @RecommendedNextFixes, @Timestamp
                );
            """, new
            {
                SessionId = sessionId > 0 ? sessionId : _currentSessionDbId,
                ProcessName = _processName,
                TotalAnomaliesAnalyzed = totalAnomaliesAnalyzed,
                CriticalFindingsCount = criticalFindingsCount,
                ExecutiveSummary = executiveSummary,
                TopBottleneckAnalysis = topBottleneckAnalysis,
                RecommendedNextFixes = recommendedNextFixes,
                Timestamp = DateTime.UtcNow.ToString("o")
            });
        }
        catch { }
    }

    public (string SummaryText, int TotalAnomalies, int CriticalCount) BuildSessionTelemetrySummaryForAi(long sessionId = 0)
    {
        long targetSession = sessionId > 0 ? sessionId : _currentSessionDbId;
        try
        {
            using var conn = CreateConnection();
            int filesProcessed = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM FilePipelineTraces WHERE SessionId = @S;", new { S = targetSession });
            int slowFiles = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM FilePipelineTraces WHERE SessionId = @S AND IsSlow = 1;", new { S = targetSession });
            double avgFileMs = conn.ExecuteScalar<double?>("SELECT AVG(TotalDurationMs) FROM FilePipelineTraces WHERE SessionId = @S;", new { S = targetSession }) ?? 0;
            string topBottleneck = conn.ExecuteScalar<string?>("SELECT DominantBottleneckStep FROM FilePipelineTraces WHERE SessionId = @S AND DominantBottleneckStep IS NOT NULL GROUP BY DominantBottleneckStep ORDER BY SUM(DominantBottleneckMs) DESC LIMIT 1;", new { S = targetSession }) ?? "None";
            int silentCatches = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM SilentCatchInterceptions WHERE SessionId = @S;", new { S = targetSession });
            int watchdogEvents = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM HangAndLoopWatchdogEvents WHERE SessionId = @S;", new { S = targetSession });
            int semanticAnomalies = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM SemanticMetadataAudits WHERE SessionId = @S AND AnomalyType != 'NONE';", new { S = targetSession });
            int resourceLeaks = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM ResourceLeakCorrelations WHERE SessionId = @S;", new { S = targetSession });
            int criticalAnomalies = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM SystemAnomalies WHERE SessionId = @S AND Severity IN ('ERROR', 'CRITICAL');", new { S = targetSession });

            int totalAnomalies = silentCatches + watchdogEvents + semanticAnomalies + resourceLeaks + criticalAnomalies;
            string summary =
                $"Session #{targetSession} ({_processName}): FilesProcessed={filesProcessed}, SlowFiles={slowFiles}, AvgMsPerFile={avgFileMs:F1}ms, " +
                $"DominantBottleneckStep={topBottleneck}, SilentCatchExceptions={silentCatches}, WatchdogHangs={watchdogEvents}, " +
                $"SemanticMetadataAnomalies={semanticAnomalies}, ResourceLeakSpikes={resourceLeaks}, CriticalErrors={criticalAnomalies}.";

            return (summary, totalAnomalies, criticalAnomalies);
        }
        catch
        {
            return ($"Session #{targetSession}: telemetry query fallback.", 0, 0);
        }
    }
}
#else
using System;

namespace BookHub.Core.Observability;

/// <summary>
/// Zero-cost no-op stub compiled when DEV_OBSERVABILITY is not defined (Release builds).
/// </summary>
public sealed class DiagnosticsDatabaseService
{
    public static DiagnosticsDatabaseService Instance { get; } = new();
    public string DatabasePath => string.Empty;
    public long CurrentSessionId => 0;

    public void RecordAnomaly(
        string anomalyType,
        string severity,
        string message,
        string? context = null,
        double? durationMs = null,
        string? stackTrace = null,
        long sessionId = 0) { }
}
#endif
