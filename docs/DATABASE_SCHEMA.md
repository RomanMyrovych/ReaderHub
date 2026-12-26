# 🗄 Довідник схеми баз даних (`bookhub.db` та `diagnostics.db`)

У проекті **ReaderHub** використовуються дві незалежні бази даних SQLite у режимі `PRAGMA journal_mode = WAL;`:
1. **`bookhub.db`** — основна робоча база даних каталогу книг, ієрархії, полиць, нотаток та повнотекстового індексу FTS5 (керується класом [`LibraryDatabase`](../BookHub.App/Data/LibraryDatabase.cs)).
2. **`logs/diagnostics/diagnostics.db`** — спеціалізована база даних Системи Моніторингу та ШІ-діагностики, яка акумулює телеметрію, аномалії, витоки ресурсів та звіти `Qwen2.5-Coder-1.5B` під час розробки й тестування (керується класом [`DiagnosticsDatabaseService`](../BookHub.Core/Observability/DiagnosticsDatabaseService.cs)).

---

## Частина 1. Основна база даних каталогу (`bookhub.db`)

### 1.1. Таблиця `Books` (Основний реєстр книг)
Зберігає бібліографічні метадані, стан читання, фізичні характеристики та прив'язку до 4-рівневої ієрархії.

| Колонка | Тип SQLite | Опис |
| :--- | :--- | :--- |
| `Id` | `INTEGER PRIMARY KEY AUTOINCREMENT` | Унікальний ідентифікатор книги в каталозі |
| `FilePath` | `TEXT NOT NULL UNIQUE` | Абсолютний шлях до файлу книги на поточному ПК |
| `FileHash` | `TEXT NOT NULL` | Швидкий частковий SHA-256 хеш (перші 2 МБ + розмір) для пошуку дублікатів і прив'язки обкладинок |
| `Title` | `TEXT NOT NULL` | Назва книги |
| `Author` | `TEXT NOT NULL` | Автор книги (за замовчуванням `"Невідомий автор"`, якщо в документі автор відсутній) |
| `Category` | `TEXT NOT NULL` | Текстова категорія / тека походження |
| `Tags` | `TEXT NOT NULL` | Перелік тегів через кому |
| `Extension` | `TEXT NOT NULL` | Розширення файлу у нижньому регістрі (`.pdf`, `.epub`, `.fb2`, `.djvu` тощо) |
| `FileSize` | `INTEGER NOT NULL` | Розмір файлу в байтах |
| `PageCount` | `INTEGER NOT NULL` | Кількість сторінок |
| `CoverPath` | `TEXT NULL` | Шлях до PNG-мініатюри обкладинки в папці `cache/` |
| `Status` | `INTEGER NOT NULL DEFAULT 0` | Статус читання (`0` = Немає, `1` = Читаю, `2` = Прочитано, `3` = План) |
| `CurrentPage` | `INTEGER NOT NULL DEFAULT 1` | Поточна сторінка читання |
| `ReadingProgress` | `REAL NOT NULL DEFAULT 0` | Відсоток прочитаного (`0.0` – `100.0`) |
| `FileModifiedAt` | `TEXT NOT NULL` | Час останньої модифікації файлу на диску (ISO-8601) |
| `AddedAt` | `TEXT NOT NULL` | Дата й час додавання до каталогу (ISO-8601) |
| `LastOpenedAt` | `TEXT NULL` | Дата й час останнього відкриття в рідері |
| `Description` | `TEXT NULL` | Анотація або витяг тексту перших сторінок (використовується також для локального пошуку метаданих) |
| `PublishYear` | `INTEGER NULL` | Рік видання (`1450` – поточний рік + 1) |
| `Isbn` | `TEXT NULL` | Валідований код ISBN-10 / ISBN-13 |
| `Doi` | `TEXT NULL` | Цифровий ідентифікатор об'єкта (DOI) |
| `Publisher` | `TEXT NULL` | Назва видавництва |
| `Language` | `TEXT NULL DEFAULT 'uk'` | Код мови (`uk`, `en`, `ru`, `pl` тощо) |
| `Series` | `TEXT NULL` | Назва книжкової серії |
| `VolumeNumber` | `INTEGER NULL` | Номер тому / випуску в серії |
| `DetectedEncoding` | `TEXT NULL DEFAULT 'UTF-8'` | Визначене кодування файлу |
| `SectionId` | `INTEGER NULL` | Зовнішній ключ на `LibrarySections(Id)` |
| `CategoryId` | `INTEGER NULL` | Зовнішній ключ на `LibraryCategories(Id)` |
| `ShelfId` | `INTEGER NULL` | Зовнішній ключ на `LibraryShelves(Id)` |
| `IsFtsIndexed` | `INTEGER NOT NULL DEFAULT 0` | Прапорець індексації тексту у `BooksFts` (`0` або `1`) |
| `IsDeepFtsIndexed` | `INTEGER NOT NULL DEFAULT 0` | Прапорець завершення посторінкової індексації в `BookPagesFts` (`0` або `1`) |
| `NeedsOcrForIndex` | `INTEGER NOT NULL DEFAULT 0` | Прапорець для сканованих PDF/DJVU без текстового шару, які очікують фонового Windows OCR у режимі простою |
| `IsIgnored` | `INTEGER NOT NULL DEFAULT 0` | Прапорець приховування книги в списку ігнорованих |
| `IsCorrupted` | `INTEGER NOT NULL DEFAULT 0` | Прапорець пошкодженого файлу |
| `CorruptedReason` | `TEXT NULL` | Причина пошкодження (діагностика `SanityGatekeeper`) |
| `IsMetadataEnriched` | `INTEGER NOT NULL DEFAULT 0` | Прапорець завершеного збагачення метаданих (`1` запобігає повторному прогону через ШІ) |

**Індекси таблиці `Books`:**
`IX_Books_FileHash`, `IX_Books_Extension`, `IX_Books_Status`, `IX_Books_Author`, `IX_Books_Category`, `IX_Books_IsIgnored`, `IX_Books_IsCorrupted`.

---

### 1.2. Віртуальні таблиці `BooksFts` та `BookPagesFts` (Дворівневий повнотекстовий пошук SQLite FTS5)
1. **`BooksFts`** — оглядовий індекс метаданих та агрегованого тексту:
   - `BookId` (`UNINDEXED`) — посилання на `Books.Id`
   - `Title`, `Author`, `Tags`, `Content` — індексовані текстові поля.
2. **`BookPagesFts`** — посторінковий/блочний індекс для підсистеми **Global Hybrid Search** (`< 50 мс`):
   ```sql
   CREATE VIRTUAL TABLE IF NOT EXISTS BookPagesFts USING fts5(
       BookId UNINDEXED,
       LocationIndex UNINDEXED,     -- Номер сторінки (1-based) для PDF/DJVU або індекс блоку для EPUB/FB2
       LocationLabel UNINDEXED,     -- Людиночитабельна мітка: "Стор. 42" або "Глава 3 • Стор. 12"
       PageContent,                 -- Очищений текст сторінки/блоку (до ~3200 символів)
       tokenize = 'unicode61 remove_diacritics 2'
   );
   ```
   Підтримує генерацію контекстних сніпетів з 1–2 речень `snippet(BookPagesFts, 3, '【', '】', '...', 28)` та ранжування `bm25(BookPagesFts)`. Для запобігання роздуванню БД увімкнено `PRAGMA auto_vacuum = INCREMENTAL;` із періодичним `PRAGMA incremental_vacuum(500);`.

---

### 1.3. Таблиці 4-рівневої ієрархії та колекцій
- **`LibrarySections`**: `Id`, `Name` (UNIQUE), `Icon`, `SortOrder`, `CreatedAt`.
- **`LibraryCategories`**: `Id`, `SectionId` (FK $\rightarrow$ `LibrarySections.Id` ON DELETE CASCADE), `Name`, `Icon`, `SortOrder`, `CreatedAt`.
- **`LibraryShelves`**: `Id`, `CategoryId` (FK $\rightarrow$ `LibraryCategories.Id` ON DELETE CASCADE), `Name`, `Icon`, `SortOrder`, `CreatedAt`.
- **`VirtualShelves`**: `Id`, `Name` (UNIQUE), `Icon`, `CreatedAt`.
- **`BookShelves`**: зв'язок багато-до-багатьох `(BookId, ShelfId)` між книгами та віртуальними полицями.
- **`SmartCollections`**: динамічні колекції за правилами (`Id`, `Name`, `KeywordRule`, `FormatRule`, `StatusRule`, `AddedThisYearOnly`, `Icon`).
- **`TaxonomyLearningRules`** (Персональна таксономія автокласифікації): зберігає вивчені рішення користувача під час редагування структури (`Id`, `RuleType` [`NodeAlias` / `KeywordRoute` / `AuthorRoute` / `SeriesRoute`], `Pattern`, `TargetSection`, `TargetCategory`, `TargetShelf`, `HitCount`, `ConfidenceBoost`, `UpdatedAt`).

---

### 1.4. Допоміжні таблиці каталогу
- **`RootFolders`**: папки сканування бібліотеки (`Id`, `Path` UNIQUE, `IsEnabled`, `AddedAt`, `LastScannedAt`).
- **`Annotations`**: закладки, виділення кольором та цитати рідера (`Id`, `BookId`, `PageNumber`, `ScrollOffset`, `QuoteText`, `CommentText`, `HighlightColor`, `IsBookmark`, `CreatedAt`, `PrefixContext`, `SuffixContext`, `BoundingBoxJson`, `AnchorStatus`).
- **`RelatedItems`**: пов'язані конспекти, файли та книги (`Id`, `BookId`, `RelatedBookId`, `Title`, `RelationType`, `TargetPathOrNote`, `CreatedAt`).
- **`IgnoredItems`**: чорний список шляхів і хешів (`Id`, `FilePath`, `FileHash`, `Title`, `Reason`, `IgnoredAt`).

---

## Частина 2. База даних Системи Моніторингу (`logs/diagnostics/diagnostics.db`)

Ця база даних зберігається в `E:\BookHub\debug\logs\diagnostics\diagnostics.db` і ніколи не видаляється при перезбірках тестової версії. Вона містить **15 таблиць**:

### 2.1. Базова телеметрія та трасування конвеєра
1. **`TestSessions`** — реєстр сесій запуску та сканування (`Id`, `SessionGuid`, `StartedAt`, `EndedAt`, `DurationMs`, `AppVersion`, `OsVersion`, `CpuCores`, `StartupDurationMs`, `IsFirstRun`, `TotalFilesDiscovered`, `TotalFilesProcessed`, `SlowFilesCount`, `AverageMsPerFile`, `ThroughputFilesPerSec`, `Status`).
2. **`FilePipelineTraces`** — покроковий профайлінг обробки кожного файлу (`Id`, `SessionId`, `FilePath`, `FileName`, `Extension`, `FileSizeBytes`, `PageCount`, `TotalDurationMs`, `IsSlow`, `DominantBottleneckStep`, `DominantBottleneckMs`, `SignatureValidationMs`, `UnchangedCheckMs`, `HashComputationMs`, `MetadataExtractionMs`, `CoverRenderingMs`, `DatabaseUpsertMs`, `FtsExtractionMs`, `ExtractedAuthor`, `ExtractedTitle`, `ExtractedYear`, `HadGarbageBeforeFix`, `IsSuccess`, `FailedStep`, `ErrorMessage`, `HadMojibake`, `WasAutoRepaired`, `Timestamp`).
3. **`AiInferenceTraces`** — журнал усіх викликів локальної моделі `Qwen2.5-Coder-1.5B` (`Id`, `SessionId`, `FilePath`, `FileName`, `DurationMs`, `IsSuccess`, `ErrorMessage`, `ExtractedAuthor`, `ExtractedTitle`, `ExtractedYear`, `ExtractedPublisher`, `ExtractedIsbn`, `PromptPreview`, `OutputPreview`, `ModelName`, `TaskType`, `Timestamp`).
4. **`SystemAnomalies`** — виявлені аномалії продуктивності та помилки (`Id`, `SessionId`, `AnomalyType`, `Severity`, `Context`, `DurationMs`, `Message`, `StackTrace`, `Timestamp`).
5. **`TesterActions`** — журнал дій користувача/тестувальника в UI (`Id`, `SessionId`, `ActionName`, `TargetInfo`, `DurationMs`, `Timestamp`).

### 2.2. Контроль пам'яті, дескрипторів, винятків та цілісності
6. **`MemorySnapshots`** — знімки використання ресурсів процесу кожні 20 секунд та на ключових етапах (`Id`, `SessionId`, `ProcessName`, `Context`, `WorkingSetMb`, `PrivateBytesMb`, `ManagedHeapMb`, `Gen0Collections`, `Gen1Collections`, `Gen2Collections`, `LohSizeMb`, `GdiObjects`, `UserObjects`, `ThreadCount`, `HandleCount`, `Timestamp`).
7. **`SilentCatchInterceptions`** — перехоплені винятки з блоків `catch` із точною прив'язкою до файлу та рядка C#-коду (`Id`, `SessionId`, `ProcessName`, `CallerMethod`, `CallerFilePath`, `CallerLineNumber`, `TargetFilePath`, `ExceptionType`, `ExceptionMessage`, `StackTrace`, `WasRecovered`, `RecoveryAction`, `Timestamp`).
8. **`HangAndLoopWatchdogEvents`** — події сторожового таймера (`Watchdog`), який виявляє завислі операції або довгі цикли (`Id`, `SessionId`, `ProcessName`, `EventType`, `OperationName`, `TargetFilePath`, `ElapsedMs`, `ThreadDetails`, `Timestamp`).
9. **`DataIntegrityAudits`** — результати самоперевірок цілісності БД, бекапів, санітайзерів та `--verify` (`Id`, `SessionId`, `ProcessName`, `AuditType`, `TargetPath`, `IsPassed`, `Details`, `MetricsJson`, `Timestamp`).
10. **`MetadataCorrections`** — історія всіх автоматичних та евристичних виправлень метаданих (`Id`, `SessionId`, `BookId`, `FilePath`, `OldTitle`, `NewTitle`, `OldAuthor`, `NewAuthor`, `OldYear`, `NewYear`, `Source`, `Timestamp`).
11. **`KnownIssuesAndResolutions`** — база знань відомих багів (`BUG-001`..`BUG-006`), їхніх кореневих причин, застосованих виправлень у коді та статусу верифікації (`Id`, `IssueCode`, `Category`, `Severity`, `Title`, `Symptoms`, `RootCause`, `ResolutionApplied`, `AffectedFiles`, `Status`, `DiscoveredAt`, `ResolvedAt`, `VerifiedAt`, `VerificationNotes`).

### 2.3. Таблиці ШІ-діагностики (`Qwen2.5-Coder-1.5B-Instruct`)
12. **`AiDiagnosticAutopsies`** — автоматичний розтин винятків і зависань моделлю `Qwen2.5-Coder-1.5B` із аналізом реального фрагмента C#-коду (`Id`, `SessionId`, `ProcessName`, `TriggerType`, `CallerMethod`, `CallerFilePath`, `CallerLineNumber`, `ExceptionOrHangSummary`, `SourceCodeSnippet`, `AiRootCauseHypothesis`, `AiProposedCodeFix`, `SeverityAssessment`, `MatchedKnownIssueCode`, `Confidence`, `InferenceDurationMs`, `Timestamp`).
13. **`SemanticMetadataAudits`** — результати семантичного ШІ-аудиту підозрілих метаданих (`Id`, `SessionId`, `BookId`, `FilePath`, `OriginalTitle`, `OriginalAuthor`, `AnomalyType`, `SuggestedTitle`, `SuggestedAuthor`, `SuggestedYear`, `Confidence`, `AiReasoning`, `WasAutoApplied`, `Timestamp`).
14. **`ResourceLeakCorrelations`** — висновки ШІ щодо стрибків пам'яті LOH (`>= 12 МБ`) або дескрипторів GDI (`>= 20`) після завершення операцій (`Id`, `SessionId`, `ProcessName`, `OperationName`, `TargetFilePath`, `DeltaWorkingSetMb`, `DeltaLohMb`, `DeltaGdiObjects`, `DeltaUserObjects`, `SuspectedSourceClass`, `AiLeakDiagnosis`, `RecommendedDisposalFix`, `Timestamp`).
15. **`SessionAiTriageReports`** — підсумкові аналітичні звіти ШІ по завершенню сесії сканування/тестування (`Id`, `SessionId`, `ProcessName`, `TotalAnomaliesAnalyzed`, `CriticalFindingsCount`, `ExecutiveSummary`, `TopBottleneckAnalysis`, `RecommendedNextFixes`, `Timestamp`).
