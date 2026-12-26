# 🏛 Архітектура системи ReaderHub (BookHub Solution)

Цей документ описує модульне проектування рішення **`BookHub.sln`**, конвеєри обробки файлів, багаторівневий захист цілісності даних, підсистему локального штучного інтелекту та механізми ізоляції нативних збоїв.

---

## 1. Структура проектів рішення (`BookHub.sln`)

Рішення побудоване на платформі **.NET 9.0 (`net9.0-windows10.0.19041.0`, `win-x64`)** і складається з 4 спеціалізованих проектів:

| Проект | Вихідний артефакт | Призначення та відповідальність |
| :--- | :--- | :--- |
| **`BookHub.Core`** | `BookHub.Core.dll` | Ядро бізнес-логіки: парсери форматів (`BookFormatParser`), евристичні екстрактори (`BookPageMetadataExtractor`, `FileNameMetadataParser`), санітайзери (`MetadataSanityValidator`, `Cp1251MojibakeRepairService`, `SanityGatekeeper`), локальний ШІ-рушій (`LocalAiInferenceService` на базі `LLamaSharp`), нативний клієнт `PDFium`, Windows OCR, експорт в Obsidian та Система Моніторингу (`DevObservabilityEngine`, `DiagnosticsDatabaseService`). |
| **`BookHub.App`** | `ReaderHub.exe` | Головний каталогізатор і менеджер бібліотеки (WPF / MVVM): база даних каталогу (`LibraryDatabase` SQLite + FTS5), сканер файлів (`FileScannerService`), 4-рівнева ієрархія, менеджер дублікатів (`DuplicatesWindow`), Центр резервного копіювання та відновлення (`BackupRestoreWindow` / `CatalogBackupService`), Центр здоров'я бібліотеки та Діагностика. |
| **`AllReaderBook`** | `AllReaderBook.exe` | Високошвидкісний потоковий рідер (WPF): рендеринг PDF (`PDFium`), DJVU (`OfficeIMO.DjVu`), EPUB/FB2/MD/DOCX (`FlowDocumentBuilder`), розумна обрізка білих полів (`Smart Auto-Crop`), нативний `Windows OCR`, інтерактивні закладки, цитати та плаваюче прев'ю посилань (`Sioyek Hover Preview`). Може працювати як вбудоване вікно каталогізатора або як автономний рідер. |
| **`BookSafeRescue`** | `BookSafeRescue.exe` | Ізольована консольна утиліта порятунку пошкоджених книг (`Out-of-Process Worker`). Запускається в окремому процесі ОС для безпечної реконструкції та конвертації дефектних файлів (`FB2/EPUB/MOBI -> .md`, `DJVU -> .pdf`) без ризику падіння основного UI-процесу. |

---

## 2. Наскрізний конвеєр сканування та імпорту книг

```
[ Файлова система: Кореневі папки бібліотеки (RootFolders) ]
                              │
                              ▼
┌─────────────────────────────────────────────────────────────┐
│ 1. SanityGatekeeper & SignatureValidation (< 15 мс)         │
│    - Перевірка магічних байтів заголовка/хвоста (4 КБ)      │
│    - Захист від ZIP Bomb, ZIP Slip (../) та PE/ELF (MZ)     │
└─────────────────────────────────────────────────────────────┘
                              │
                              ▼
┌─────────────────────────────────────────────────────────────┐
│ 2. Перевірка незмінності та SHA-256 хешування               │
│    - Перевірка FileSize + FileModifiedAt + IsMetadataEnriched│
│    - ComputeFastPartialHash (перші 2 МБ + розмір файлу)     │
└─────────────────────────────────────────────────────────────┘
                              │
                              ▼
┌─────────────────────────────────────────────────────────────┐
│ 3. Каскадне витягнення та очищення метаданих                │
│    ├─ Внутрішні теги формату (PDF Info / EPUB OPF / FB2 XML)│
│    ├─ Cp1251MojibakeRepairService (ремонт кракозябрів)      │
│    ├─ BookPageMetadataExtractor (титул, CIP, УДК/ББК, ISBN) │
│    ├─ FileNameMetadataParser (схеми Автор - Серія - Назва)  │
│    └─ MetadataSanityValidator (фільтр штампів та OCR-шуму)  │
└─────────────────────────────────────────────────────────────┘
                              │
                              ▼
┌─────────────────────────────────────────────────────────────┐
│ 4. Генерація обкладинки та індексація в SQLite + FTS5       │
│    ├─ Збереження обкладинки або ProceduralCoverGenerator    │
│    ├─ UpsertBookAsync у таблицю Books (WAL Mode)            │
│    └─ IndexBookFtsContentAsync у віртуальну таблицю BooksFts│
└─────────────────────────────────────────────────────────────┘
                              │
                              ▼
┌─────────────────────────────────────────────────────────────┐
│ 5. Фоновий та інтерактивний ШІ-конвеєр (Qwen2.5-Coder-1.5B) │
│    ├─ SmartEnrichMetadataAsync (користувацьке збагачення)   │
│    ├─ PerformSemanticMetadataAuditAsync (фоновий аудит С/М) │
│    └─ Анти-галюцинаційний фільтр (IsGroundedInSource/Isbn)  │
└─────────────────────────────────────────────────────────────┘
```

---

## 3. Ключові інженерні підсистеми

### 3.1. Багаторівневе очищення та валідація метаданих (`BookHub.Core.Sanity`)
- **[`Cp1251MojibakeRepairService`](../BookHub.Core/Sanity/Cp1251MojibakeRepairService.cs):**
  Автоматично розпізнає та відновлює кириличні рядки, які були помилково збережені в PDF/DOC як `Windows-1251` поверх `Latin-1` (`ÍÀÖ²ÎÍÀËÜÍÀ ÀÊÀÄÅÌ²ß` $\rightarrow$ `НАЦІОНАЛЬНА АКАДЕМІЯ`), а також очищує службові префікси `Microsoft Word - ` та UTF-8 BOM-маркери (`ÑºÑ’`).
- **[`BookPageMetadataExtractor`](../BookHub.Core/Parsers/BookPageMetadataExtractor.cs):**
  Аналізує перші сторінки документа (титульний аркуш та зворот титулу з макетом бібліографічної картки CIP / УДК / ББК). Автоматично зупиняється перед змістом (`Оглавление`, `Зміст`, `Contents`, рядки з крапками `. . .`), щоб не склеювати пункти змісту з назвою книги.
- **[`MetadataSanityValidator`](../BookHub.Core/Sanity/MetadataSanityValidator.cs):**
  Центральний фільтр якості метаданих:
  - `IsGarbageText(text)` — відсікає бібліотечні інвентарні штампи (`1 м 2269932`, `ТОРД)r`), OCR-артефакти зі змішаною латиницею/кирилицею в одному слові (`с~оmс~ни`), рядки дат/випусків (`Выпуск 0.10.1`, `февр. 24, 2019`) та крапки змісту (`. . .`).
  - `IsValidAuthor(author)` — перевіряє, чи є рядок реальним ім'ям автора (відсіює заглушки `"Невідомий автор"`, `"Unknown"`, `"User"`, а також шаблонні галюцинації `"Иванов И. И."`, `"John Doe"`).
  - `IsGroundedInSource(candidate, sourceText, fileName)` — **анти-галюцинаційний захист ШІ**: перевіряє, чи справді корені слів запропонованого моделлю автора або видавництва присутні у тексті книги або назві файлу.
  - `IsValidIsbn(isbn, sourceText)` — блокує вигадані моделлю шаблонні коди ISBN (`0000`, `1111`, `978-3-16-148410-0`) та перевіряє наявність цифр ISBN у вихідному тексті.

### 3.2. Захист бінарних файлів від пошкодження (`EncodingAndTagWriterService`)
- Метод [`EncodingAndTagWriterService.ConvertFileToCleanUtf8WithBackup`](../BookHub.Core/Services/EncodingAndTagWriterService.cs) містить жорсткий білий список текстових розширень (`.txt`, `.md`, `.fb2`, `.xml`, `.html`, `.htm`).
- Будь-яка спроба викликати текстове UTF-8 перекодування для бінарних контейнерів (`.pdf`, `.djvu`, `.epub`, `.mobi`, `.azw3`, `.cbz`, `.cbr`, `.docx`, `.odt`, `.rtf`) негайно блокується винятком `InvalidOperationException`, що унеможливлює псування бінарних книг.
- Додатково під час старту програми метод [`LibraryDatabase.SanitizeExistingBooksMetadataAsync`](../BookHub.App/Data/LibraryDatabase.cs) перевіряє наявність резервних копій `.bak` поруч із бінарними файлами та автоматично відновлює оригінал, якщо його сигнатура була пошкоджена.

### 3.3. Потокова безпека WPF UI (`Dispatcher Thread-Safety`)
- Усі колекції [`MainViewModel`](../BookHub.App/ViewModels/MainViewModel.cs), прив'язані до елементів керування WPF (`HierarchicalSections`, `FilterCategories`, `VirtualShelves`, `SmartCollections`, `DisplayedBooks`), модифікуються виключно через `Application.Current.Dispatcher.InvokeAsync(...)`, що запобігає виняткам `NotSupportedException` при викликах із фонових потоків `Task.Run`.

### 3.4. Портативна підсистема резервного копіювання та відновлення (`CatalogBackupService`)
- Реалізована у [`ExportAndBackupService.Backup.cs`](../BookHub.App/Services/ExportAndBackupService.Backup.cs) та вікні [`BackupRestoreWindow`](../BookHub.App/Views/BackupRestoreWindow.xaml).
- Під час створення `.zip` бекапу база даних `bookhub.db` копіюється через консистентний механізм SQLite `BackupDatabase`, а фізичні файли книг пакуються у **відносну структуру без літер дисків**: `books/<Категорія>/<FileHash8>_<FileName>` разом із паспортом `backup_manifest.json`.
- Під час відновлення виконується **двофазна інспекція** (`InspectBackupArchiveAsync`): користувач спочатку обирає архів, програма аналізує його реальний вміст і вмикає (`IsEnabled = true`) лише ті чекбокси, компоненти яких фізично присутні в архіві.
- Для фізичних книг користувач обирає цільову папку розпакування на поточному ПК, після чого [`LibraryDatabase.RelinkRestoredBooksPathsAsync`](../BookHub.App/Data/LibraryDatabase.cs) автоматично оновлює `FilePath`, `CoverPath` та `RootFolders` у базі даних під нове розташування.

### 3.5. Підсистема глобального повнотекстового та гібридного пошуку (`Global Hybrid Search`) та друку (`BookPrintService`)
- **Фоновий індексатор [`BackgroundTextIndexWorker`](../BookHub.App/Services/Indexing/BackgroundTextIndexWorker.cs):** працює на базі `Channel<long>` із низьким пріоритетом, витісняється при активній роботі користувача (`IsUserTaskActive`) і записує посторінковий вміст книги єдиною транзакцією в `BookPagesFts`. Для сканів без текстового шару використовує `Idle Ocr Queue` ($\le 1$ стор. на `320 мс`).
- **Пошукове ядро [`FtsQueryBuilder`](../BookHub.Core/Search/FtsQueryBuilder.cs) + [`GlobalSearchService`](../BookHub.App/Services/Search/GlobalSearchService.cs):** забезпечує миттєвий FTS5-пошук (`< 50 мс`) з морфологічним префіксингом (`UA`/`EN`/`PL`), розширення запитів та семантичне переранжування через `Qwen2.5-Coder-1.5B`, а також локальний RAG-синтез із програмною верифікацією цитат `[Назва книги, Стор. X]`.
- **Наскрізний Deep-Link у `AllReaderBook`:** передача `--book-id <Id> --page <LocationIndex> --highlight "<HighlightTerms>"` через аргументи CLI або Named Pipe IPC ([`ReaderCliAndIpcService`](../AllReaderBook/Services/ReaderCliAndIpcService.cs)) із автоматичним виділенням шуканих слів у `FlowDocumentBuilder` та на PDF/DJVU-сторінках.
- **Універсальний сервіс друку [`BookPrintService`](../BookHub.Core/Printing/BookPrintService.cs):** власний `BookDocumentPrintPaginator` із примусовим `Measure`/`Arrange`/`UpdateLayout`, вибором діапазону сторінок та чистим білим фоном для PDF-документів.
