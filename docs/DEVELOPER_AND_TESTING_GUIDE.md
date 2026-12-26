# 🛠️ Довідник розробника та тестувальника (ReaderHub v7.10-dev)

Цей посібник описує процес компіляції, розгортання тестового середовища `E:\BookHub\debug`, прапорці автоматизованої самодіагностики (`--verify`, `--verify-ai`), роботу з локальною моделлю ШІ `Qwen2.5-Coder-1.5B-Instruct-Q4_K_M` та аналіз телеметрії в `diagnostics.db`.

---

## 1. Структура проєктів у рішенні `BookHub.sln`

| Проєкт | Шлях | Тип | Призначення |
| :--- | :--- | :--- | :--- |
| **`BookHub.Core`** | [`BookHub.Core/BookHub.Core.csproj`](file:///E:/BookHub/BookHub.Core/BookHub.Core.csproj) | Class Library (`net9.0-windows`) | Спільне ядро: парсери форматів, генератор обкладинок, `Sanity Gatekeeper`, надійні файлові операції (`SafeFileOperations`), локальний рушій ШІ (`LocalAiInferenceService` на LLamaSharp) та система моніторингу `DevObservabilityEngine`. |
| **`BookHub.App`** | [`BookHub.App/BookHub.App.csproj`](file:///E:/BookHub/BookHub.App/BookHub.App.csproj) | WPF Exe (`ReaderHub.exe`) | Головний застосунок каталогізатора з SQLite FTS5, керуванням 4-рівневою ієрархією, вікном пошуку дублікатів, центром резервного копіювання та вбудованим рідером. |
| **`BookHub.Reader`** | [`BookHub.Reader/BookHub.Reader.csproj`](file:///E:/BookHub/BookHub.Reader/BookHub.Reader.csproj) | WPF Exe (`AllReaderBook.exe`) | Високошвидкісний потоковий рідер (PDFium, OfficeIMO.DjVu, FlowDocument, Smart Auto-Crop, нативний Windows OCR, інтеграція з Obsidian). |
| **`BookSafeRescue`** | [`BookSafeRescue/BookSafeRescue.csproj`](file:///E:/BookHub/BookSafeRescue/BookSafeRescue.csproj) | Console Exe (`BookSafeRescue.exe`) | Ізольований процес відновлення пошкоджених книг (`FB2/EPUB/MOBI -> .md`, `DJVU -> .pdf`) без ризику падіння UI-процесу. |

---

## 2. Правила роботи з тестовою збіркою (`E:\BookHub\debug`)

> [!IMPORTANT]
> Каталог `E:\BookHub\debug` є основним робочим середовищем для перевірки нових функцій, профілювання продуктивності та роботи системи моніторингу (`DevObservabilityEngine`). Релізні інсталятори або портативні архіви створюються лише за окремим запитом.

### 2.1. Захищені файли та директорії у `E:\BookHub\debug`
Під час оновлення бінарних файлів у `E:\BookHub\debug` **суворо заборонено видаляти або перезаписувати**:
1. **`E:\BookHub\debug\bookhub.db`** (разом із `-wal` та `-shm`) — робоча база даних каталогу користувача.
2. **`E:\BookHub\debug\logs\diagnostics\diagnostics.db`** — база даних системи моніторингу аномалій, крешів та ШІ-діагностики.
3. **`E:\BookHub\debug\model\qwen2.5-coder-1.5b-instruct-q4_k_m.gguf`** — ваги локальної моделі ШІ (~1.12 ГБ).
4. **`E:\BookHub\debug\cache\`** та **`E:\BookHub\debug\Backups\`** — кеш обкладинок і створені архіви бекапів.

### 2.2. Стандартний скрипт збірки та синхронізації в `E:\BookHub\debug`

```powershell
# 1. Зупинка запущених процесів перед копіюванням бінарників
Get-Process ReaderHub, AllReaderBook, BookSafeRescue -ErrorAction SilentlyContinue | Stop-Process -Force

# 2. Компіляція всього рішення
dotnet build E:\BookHub\BookHub.sln -c Debug

# 3. Копіювання скомпільованих бінарних файлів у E:\BookHub\debug із збереженням БД та моделі
Copy-Item "E:\BookHub\BookHub.App\bin\Debug\net9.0-windows\*" -Destination "E:\BookHub\debug\" -Recurse -Force
```

---

## 3. Автоматизована самоперевірка (`--verify` та `--verify-ai`)

У файлі [`App.xaml.cs`](file:///E:/BookHub/BookHub.App/App.xaml.cs) реалізовано консольний тестовий раннер для швидкої регресійної перевірки всіх підсистем без ручного клікання по UI.

### 3.1. Комплексний системний тест (`--verify`)
Запуск:
```powershell
E:\BookHub\debug\ReaderHub.exe --verify
```
Результат записується у файл `E:\BookHub\debug\verify_result.txt` (та дублюється у `Console.Out`).

**Що перевіряє `--verify`:**
1. **`StartupRecoveryManager` & SQLite Integrity:** перевірка `PRAGMA quick_check`, таблиць каталогу та FTS5.
2. **`SanitizeExistingBooksMetadataAsync`:** автоматичне очищення метаданих та перевірка, що при повторному запуску `SanitizedRecords=0` (відсутність циклічних перезаписів).
3. **`MetadataSanityValidator` & Anti-Hallucination:**
   - Відхилення сміттєвих заголовків (`Untitled`, `Microsoft Word`) та плейсхолдера `"Невідомий автор"` як валідного автора (`IsValidAuthor == false`), але збереження `"Невідомий автор"` як безпечного системного фолбеку (`IsGarbageText == false`).
   - Перевірка `IsGroundedInSource` (блокування вигаданих авторів на кшталт `"Кнут Д."`, яких немає у тексті сторінок чи назві файлу).
4. **`BookPageMetadataExtractor` (Stop-on-TOC):** миттєва зупинка сканування на заголовках змісту (`Оглавление`, `Содержание`, `Зміст`, `Contents`) та пунктирних лініях `. . .`.
5. **Дворівнева логіка чекбоксів `DuplicatesWindow`:**
   - Каскадне виділення `DuplicateGroup.IsSelected` $\rightarrow$ усіх не-основних `DuplicateBookItem.IsSelected`.
   - Автоматичне зняття прапорця `IsSelected` при перемиканні радіокнопки `IsPrimary`.
6. **Модульний цикл `CatalogBackupService` (Create $\rightarrow$ Inspect $\rightarrow$ Restore):**
   - Створення тестового ZIP-архіву з `backup_manifest.json` (`2.0-full`) та книгою у `books/{EntryId}_{FileName}`.
   - Двофазна інспекція `InspectBackupArchiveAsync` та перевірка прапорців наявності компонентів.
   - Портативне розпакування книг у нову цільову папку (`RestoreBooksTargetFolder`) з автоматичним переприв'язуванням `FilePath` у SQLite (`RelinkRestoredBooksPathsAsync`).
7. **`DevObservabilityEngine` & Preemption:** перевірка ініціалізації 15 таблиць `diagnostics.db` та витіснення фонового ШІ (`PreemptBackgroundAiForUserTask`).
8. **`GlobalHybridSearch` (`FtsQueryBuilder` + `BookPagesFts` + `GlobalSearchService`):** перевірка морфологічного префіксингу (`нейронні мережі` $\rightarrow$ `нейрон* мереж*`), транзакційної індексації сторінок у `BookPagesFts` та швидкого пошуку зі сніпетами `【...】`, назвою книги, автором і номером сторінки.

Очікуваний фінальний рядок у консолі при успішному проходженні:
```text
[VERIFY_OK] Model=qwen2.5-coder-1.5b-instruct-q4_k_m.gguf; ... GlobalHybridSearch=OK; AutoClassificationAndTaxonomy=OK; DuplicatesCheckbox=OK; BackupCreateAndInspect=OK; ...
```

### 3.2. Перевірка інференсу локальної моделі ШІ (`--verify-ai`)
Запуск:
```powershell
E:\BookHub\debug\ReaderHub.exe --verify-ai
```
Результат записується у `E:\BookHub\debug\verify_ai_result.txt`.

**Що перевіряє `--verify-ai`:**
- Наявність і завантаження GGUF-моделі `qwen2.5-coder-1.5b-instruct-q4_k_m.gguf` через `LLamaSharp`.
- Виконання тестового промпту збагачення метаданих книги (`ExtractBookMetadataWithAiAsync`).
- Виконання діагностичного промпту (`AnalyzeDiagnosticEventWithAiAsync`) із перевіркою валідності JSON-відповіді та часу відгуку.

---

## 4. Інспекція бази даних моніторингу (`diagnostics.db`)

Для аналізу роботи програми під час тестування використовуйте SQLite-запити або Python-скрипти у режимі `mode=ro` (Read-Only), щоб не блокувати активний процес `ReaderHub.exe`:

### 4.1. Перевірка останніх сесій та стану завершення
```sql
SELECT SessionId, StartedAtUtc, EndedAtUtc, AppVersion, CleanShutdown, ExitReason
FROM AppSessions
ORDER BY StartedAtUtc DESC
LIMIT 10;
```

### 4.2. Перевірка останніх запитів до ШІ (`AiInferenceTraces`)
```sql
SELECT Id, TimestampUtc, OperationType, DurationMs, Success, TimedOut, ErrorMessage, substr(InputSummary, 1, 80) AS InputPreview
FROM AiInferenceTraces
ORDER BY Id DESC
LIMIT 15;
```

### 4.3. Перевірка виявлених аномалій, фрізів UI та звітів ШІ-аудитора
```sql
-- Фрізи UI-потоку (> 250 мс)
SELECT TimestampUtc, DurationMs, ActiveOperation, StackHint
FROM UiFreezeEvents
ORDER BY Id DESC LIMIT 10;

-- Автоматичні діагностичні висновки Qwen2.5-Coder-1.5B
SELECT CreatedAtUtc, ModuleName, TargetTable, TargetRecordId, Severity, RootCauseHypothesis, RecommendedFix
FROM AiDiagnosticReports
ORDER BY Id DESC LIMIT 10;
```

---

## 5. Додавання нових парсерів або розширення функціоналу

1. **Новий формат книги:**
   - Додайте розширення у `BookFormatParser.SupportedExtensions` ([`BookFormatParser.cs`](file:///E:/BookHub/BookHub.Core/Parsers/BookFormatParser.cs)).
   - Реалізуйте сигнатурну перевірку в [`FileSanityGatekeeper.cs`](file:///E:/BookHub/BookHub.Core/Sanity/FileSanityGatekeeper.cs), щоб захистити рідер від пошкоджених заголовків.
   - Додайте видобування метаданих та рендеринг обкладинки у `BookFormatParser`.
2. **Нова таблиця або колонка в `bookhub.db`:**
   - Додайте `CREATE TABLE IF NOT EXISTS` в `InitializeAsync()` у [`LibraryDatabase.cs`](file:///E:/BookHub/BookHub.App/Data/LibraryDatabase.cs).
   - Для існуючих таблиць обов'язково додайте безпечну міграцію через перевірку `PRAGMA table_info(...)` перед виконанням `ALTER TABLE`.
   - Оновіть [`CatalogBackupService`](file:///E:/BookHub/BookHub.App/Services/ExportAndBackupService.Backup.cs), якщо таблиця містить користувацькі дані, які мають входити в модульний бекап.
