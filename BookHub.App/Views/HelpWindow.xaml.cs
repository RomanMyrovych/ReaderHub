using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BookHub.App.Services;

namespace BookHub.App.Views;

public sealed record HelpCardSection(string Heading, string Body);

public sealed record HelpTopicItem(
    string Id,
    string Title,
    string Subtitle,
    IReadOnlyList<HelpCardSection> Sections);

public partial class HelpWindow : Window
{
    private string _currentHelpLang = "uk";
    private List<HelpTopicItem> _allTopics = [];

    public HelpWindow()
    {
        InitializeComponent();

        _currentHelpLang = string.Equals(LocalizationService.CurrentLanguageCode, "uk", StringComparison.OrdinalIgnoreCase)
            ? "uk"
            : "en";

        LoadLanguage(_currentHelpLang);
    }

    private void LoadLanguage(string langCode)
    {
        _currentHelpLang = langCode;
        bool isUk = string.Equals(langCode, "uk", StringComparison.OrdinalIgnoreCase);

        if (isUk)
        {
            Title = "❓ Довідка та посібник користувача — ReaderHub";
            HeaderTitleText.Text = "❓ Інтерактивна довідка користувача ReaderHub";
            HeaderSubtitleText.Text = "Повний посібник із роботи з каталогом, автокласифікацією, FTS5-пошуком, бекапами та швидким рідером";
            TopicsHeaderLabel.Text = "РОЗДІЛИ ДОВІДКИ";
            FooterHintText.Text = "💡 Порада: Ви завжди можете відкрити цю довідку клавішею F1 або кнопкою «?» у правому куті верхньої панелі.";
            CloseHelpButton.Content = "Закрити довідку";
            TopicSearchBox.ToolTip = "Пошук по розділах та тексту довідки...";
            _allTopics = BuildUkrainianTopics();
        }
        else
        {
            Title = "❓ User Guide & Help — ReaderHub";
            HeaderTitleText.Text = "❓ ReaderHub Interactive User Guide";
            HeaderSubtitleText.Text = "Complete reference for catalog hierarchy, AI auto-classification, FTS5 search, backups, and the fast reader";
            TopicsHeaderLabel.Text = "HELP TOPICS";
            FooterHintText.Text = "💡 Tip: Press F1 or click the '?' button on the far right of the top toolbar anytime to open this guide.";
            CloseHelpButton.Content = "Close Help";
            TopicSearchBox.ToolTip = "Search help topics and instructions...";
            _allTopics = BuildEnglishTopics();
        }

        LangUkButton.BorderBrush = isUk ? new SolidColorBrush(Color.FromRgb(56, 189, 248)) : Brushes.Transparent;
        LangEnButton.BorderBrush = !isUk ? new SolidColorBrush(Color.FromRgb(56, 189, 248)) : Brushes.Transparent;

        ApplyTopicFilter();
    }

    private void ApplyTopicFilter()
    {
        string q = (TopicSearchBox.Text ?? string.Empty).Trim();
        List<HelpTopicItem> filtered;

        if (string.IsNullOrWhiteSpace(q))
        {
            filtered = _allTopics;
        }
        else
        {
            filtered = _allTopics
                .Where(t =>
                    t.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    t.Subtitle.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    t.Sections.Any(s =>
                        s.Heading.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        s.Body.Contains(q, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }

        TopicsListBox.ItemsSource = filtered;
        if (filtered.Count > 0)
        {
            TopicsListBox.SelectedIndex = 0;
        }
        else
        {
            SelectedTopicTitleText.Text = _currentHelpLang == "uk" ? "Нічого не знайдено" : "No matching topics";
            SelectedTopicSubtitleText.Text = _currentHelpLang == "uk"
                ? "Спробуйте інший пошуковий запит або очистіть поле пошуку."
                : "Try a different keyword or clear the search box.";
            SectionsItemsControl.ItemsSource = null;
        }
    }

    private void TopicsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TopicsListBox.SelectedItem is HelpTopicItem topic)
        {
            SelectedTopicTitleText.Text = topic.Title;
            SelectedTopicSubtitleText.Text = topic.Subtitle;
            SectionsItemsControl.ItemsSource = topic.Sections;
            ContentScrollViewer.ScrollToTop();
        }
    }

    private void TopicSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ApplyTopicFilter();
    }

    private void LangUkButton_Click(object sender, RoutedEventArgs e) => LoadLanguage("uk");
    private void LangEnButton_Click(object sender, RoutedEventArgs e) => LoadLanguage("en");
    private void CloseHelpButton_Click(object sender, RoutedEventArgs e) => Close();

    private static List<HelpTopicItem> BuildUkrainianTopics() =>
    [
        new(
            "quickstart",
            "1. 🚀 Швидкий старт та огляд",
            "Як додати папки з книгами, налаштувати тему та почати роботу",
            [
                new("Додавання папок із книгами (Безпечна індексація)",
                    "• Натисніть кнопку «⚙ Налаштування» у верхньому правому куті та додайте одну або кілька папок із книгами (кнопка «📁 Огляд...» або перетягування Drag & Drop).\n" +
                    "• ReaderHub ніколи не перейменовує і не видаляє Ваші оригінальні файли під час сканування — створюється лише надшвидкий індекс у локальній базі SQLite.\n" +
                    "• Підтримуються електронні книги (PDF, EPUB, FB2, MOBI, AZW, DJVU, CBZ/CBR) та документи/код (DOCX, MD, TXT, RTF, ODT, HTML)."),
                new("Зовнішній вигляд: 10 тем та перемикання Сітка / Таблиця",
                    "• У верхній панелі оберіть одну з 10 колірних схем (Obsidian Dark, Daylight Paper, Sepia Classic, Nord Frost тощо).\n" +
                    "• Кнопка «▦ Сітка / ☰ Таблиця» перемикає центральний каталог між візуальними картками обкладинок і щільною таблицею для великих технічних бібліотек."),
                new("Права панель інспектора книги",
                    "• Клікніть на будь-яку книгу, щоб побачити її обкладинку, опис, формат, кодування, кількість сторінок, змінити статус читання («Читаю», «План», «Прочитано»), призначити Розділ/Категорію/Полицю або прикріпити конспект чи посилання на код.")
            ]),

        new(
            "hierarchy",
            "2. 📁 Структура каталогу та Полиці",
            "4-рівнева ієрархія (Бібліотека ➔ Розділ ➔ Категорія ➔ Полиця) та Віртуальні полиці",
            [
                new("Чотирирівнева ієрархія каталогу",
                    "• ReaderHub організовує книги за чіткою схемою: Бібліотека ➔ Розділ (напр. «ІТ») ➔ Категорія (напр. «Програмування») ➔ Полиця (напр. «C#» або «Go»).\n" +
                    "• У лівій панелі в блоці «📚 БІБЛІОТЕКА» Ви можете фільтрувати книги за Розділом, Категорією та Полицею.\n" +
                    "• Кнопка «📥 Нерозподілені» миттєво показує книги, яким ще не призначено жодного розділу.\n" +
                    "• Кнопка «Усі книги» скидає фільтр ієрархії та повертає повний список бібліотеки."),
                new("Як створювати або видаляти власні Розділи, Категорії та Полиці",
                    "• Увімкніть кнопку «🛠 Режим керування» на верхній панелі інструментів — з'являться кнопки створення/видалення Розділів, Категорій та Полиць.\n" +
                    "• Щоб покласти одну або кілька виділених книг (Ctrl/Shift) на полицю, просто оберіть Розділ ➔ Категорію ➔ Полицю в правій панелі інспектора."),
                new("Віртуальні полиці та Розумні колекції",
                    "• Окрім основної ієрархії, у лівій панелі є «📁 Віртуальні полиці» (швидкі тематичні добірки) та «⚡ Розумні колекції» (автоматичні добірки за правилами).")
            ]),

        new(
            "autoclassify",
            "3. 🧭 Автокласифікація та ШІ",
            "Інтерактивний розподіл книг по ієрархії, захист Вашої структури та Персональна таксономія",
            [
                new("Принцип: «ШІ пропонує — Ви вирішуєте»",
                    "• Відкрийте «⚙ Налаштування» та натисніть «🧭 Відкрити інтерактивне вікно автокласифікації».\n" +
                    "• Спочатку всі пропозиції будуються у тимчасовому проєкті дерева (Staging Tree) за частки секунди — жодні зміни не записуються в БД, доки Ви не натиснете «✨ Застосувати обраний варіант»."),
                new("Як працює узгодження з Вашою існуючою структурою",
                    "• Якщо у Вас вже створено власні розділи й полиці (наприклад, «Технічна література ➔ Програмування ➔ Мова Go» з десятками книг), а стандарт ШІ пропонує «ІТ ➔ Програмування ➔ Go», Ви маєте повний контроль:\n" +
                    "  1. Прапорець «🔒 Не чіпати вже розкладені книги» гарантує, що книги, які вже лежать на Ваших полицях, залишаться на своїх місцях.\n" +
                    "  2. Перемикач «🛡 Пріоритет моєї структури» автоматично спрямовує нові книги у Ваші існуючі полиці («Технічна література / Мова Go»).\n" +
                    "  3. Перемикач «🤖 Стандарт ШІ» пропонує короткі уніфіковані назви («ІТ / Програмування / Go»).\n" +
                    "  4. У правій панелі в блоці «⚖ Ваша існуюча гілка vs Пропозиція ШІ» можна одним кліком обрати «🛡 Моя назва» або «🤖 Назва ШІ»."),
                new("Персональна таксономія (Навчання на Ваших правках)",
                    "• Коли Ви перейменовуєте вузол, об'єднуєте схожі категорії або переносите виділені книги в іншу гілку, ReaderHub запам'ятовує це правило у таблиці Персональної таксономії й надалі класифікує подібні книги за Вашим стилем."),
                new("Три режими застосування",
                    "• Варіант 1: Створити лише структуру (розділи/категорії/полиці без переміщення книг).\n" +
                    "• Варіант 2 (Рекомендовано): Створити структуру і розкласти лише книги з високою впевненістю ✅.\n" +
                    "• Варіант 3: Створити структуру і розкласти всі класифіковані книги (включно з ⚠ сумнівними).")
            ]),

        new(
            "search",
            "4. 🔍 Глобальний гібридний пошук (FTS5 + ШІ)",
            "Посторінковий повнотекстовий пошук (< 50 мс), семантичний ШІ-пошук, RAG-довідка та перехід на сторінку з підсвіткою",
            [
                new("Три режими глобального пошуку у верхній панелі",
                    "• Над списком книг поруч із полем пошуку розташований перемикач режимів:\n" +
                    "  1. «🏷 Метадані» — миттєва фільтрація карток каталогу за назвою, автором, серією, ISBN та тегами.\n" +
                    "  2. «📄 Увесь текст (FTS5)» — надшвидкий (< 50 мс) посторінковий пошук у таблиці BookPagesFts з автоматичним морфологічним префіксингом для української, англійської та польської мов (напр. запит «нейронні мережі» знаходить «нейронної мережі», «нейронними мережами» тощо).\n" +
                    "  3. «✨ ШІ-пошук» — гібридний інтелектуальний пошук на базі Qwen2.5-Coder-1.5B: автоматично розширює запит синонімами й перекладами (UA / EN / PL) та виконує семантичне переранжування топ-15 знайдених фрагментів за релевантністю [0..10]."),
                new("Картки результатів та миттєвий перехід у AllReaderBook із виділенням тексту",
                    "• Кожен результат пошуку відображає: Назву книги, Автора, точний номер сторінки або розділу («Стор. 42») та цитату з 1–2 речень, де знайдені слова підсвічені золотисто-бурштиновим маркером.\n" +
                    "• Клік по будь-якому результату або кнопці «📖 Відкрити сторінку ➔» миттєво відкриває книгу в AllReaderBook на потрібній сторінці й автоматично підсвічує знайдений текст виділенням."),
                new("Локальний RAG-синтез («✨ Згенерувати довідку по знайденому»)",
                    "• Натисніть кнопку «✨ Згенерувати довідку по знайденому» у панелі результатів — локальна модель Qwen2.5-Coder-1.5B проаналізує топ-5 знайдених сторінок і сформує стислу відповідь виключно за текстом Ваших книг із клікабельними посиланнями [Назва книги, Стор. X].")
            ]),

        new(
            "enrichment",
            "5. ✨ Збагачення метаданих та Редактор",
            "Автоматичне вилучення Автора, Назви, Року, ISBN та пакетне редагування",
            [
                new("Розумне збагачення метаданих («✨ Збагатити»)",
                    "• Кнопка «✨ Збагатити» у верхній панелі (або «✨ Збагатити метадані» в інспекторі книги) аналізує титульні сторінки документа та ім'я файлу, виправляє «кракозябри» кодування, знаходить справжнього автора, рік видання, ISBN і генерує охайну обкладинку.\n" +
                    "• Важкі або пошкоджені PDF-скани автоматично обробляються через ізольований захисний процес із жорстким тайм-аутом, щоб ніколи не гальмувати чергу."),
                new("Пакетне редагування («✏ Пакетне ред.») та Ігнорування книг",
                    "• Виділіть кілька книг (за допомогою Ctrl/Shift або чекбоксів у «🛠 Режимі керування») і натисніть «✏ Пакетне ред.», щоб одночасно змінити автора, категорію, теги чи кодування.\n" +
                    "• Непотрібні файли можна приховати в «🚫 Ігноровані» без видалення з диска або повернути назад у будь-який момент.")
            ]),

        new(
            "duplicates_backup",
            "6. 🔗 Дублікати та 📦 Система бекапів",
            "Пошук однакових книг за SHA-256 та повнофункціональне резервне копіювання і відновлення",
            [
                new("Пошук та злиття дублікатів («🔗 Дублікати»)",
                    "• Програма знаходить дублікати за криптографічним хешем SHA-256, розміром та назвою.\n" +
                    "• Ви можете виділяти групи чекбоксами («Виділити всі» / «Зняти виділення»), виконати «Злити виділене» (усі нотатки, закладки та прогрес читання переносяться в основну книгу) або безпечно видалити зайві копії у Кошик Windows."),
                new("Повнофункціональна система бекапів та відновлення («⚙ Налаштування» ➔ вкладка «📦 Резервне копіювання (.zip)»)",
                    "• Відкрийте «⚙ Налаштування» та перейдіть на вертикальну вкладку «📦 Резервне копіювання (.zip)».\n" +
                    "• Створення бекапу: оберіть елементи для включення в архів (Налаштування, База даних SQLite, Ієрархія та полиці, Обкладинки, а за бажанням — і самі файли книг) та вкажіть шлях збереження `.zip`.\n" +
                    "• Відновлення з бекапу: спочатку оберіть файл архіву `.zip` — програма проінспектує його вміст і активує лише ті опції, які реально присутні в архіві.\n" +
                    "• Якщо архів містить файли книг, Ви можете вказати нову цільову папку для їх розпакування (наприклад, при перенесенні бібліотеки на інший ПК, де немає старого диска D:\\ чи E:\\) — програма автоматично переприв'яже всі шляхи в базі даних!")
            ]),

        new(
            "reader",
            "7. 📖 Вбудований Рідер, OCR та Клавіші",
            "Читання у вкладках, розумна обрізка полів, розпізнавання тексту сканів та гарячі клавіші",
            [
                new("Можливості вбудованого рідера",
                    "• Підтримує відкриття багатьох книг у вкладках, режими «1 Сторінка», «📖 Розворот (2 стор.)» та «📜 Безперервний потік».\n" +
                    "• Інструмент «✂ Обрізка полів» (клавіша C) автоматично прибирає порожні білі береги PDF/DJVU-сторінок, збільшуючи корисний текст на 25–35%.\n" +
                    "• Інструмент «📷 Знімок / OCR» (клавіша O або Ctrl+Shift+S) дозволяє виділити будь-яку ділянку сканованої сторінки, миттєво розпізнати текст офлайн через Windows OCR, скопіювати його або зберегти в нотатки / Obsidian."),
                new("Основні гарячі клавіші та Друк (Ctrl+P)",
                    "• F1 — Відкрити це вікно Довідки\n" +
                    "• Enter (у каталозі) — Відкрити обрану книгу у швидкому рідері\n" +
                    "• Ctrl+P (або кнопка «🖨» у рідері) — Друк поточної сторінки, обраного діапазону або всього документа (PDF завжди друкується на чистому білому фоні без темного фільтра)\n" +
                    "• Пробіл / Стрілки Вліво-Вправо / PageUp-PageDown — Гортання сторінок у рідері\n" +
                    "• Ctrl + Колесо миші (або Ctrl + «+» / «-») — Масштабування сторінки\n" +
                    "• C (у рідері) — Увімкнути/вимкнути авто-обрізку білих полів\n" +
                    "• O або Ctrl+Shift+S (у рідері) — Знімок області та офлайн OCR-розпізнавання тексту\n" +
                    "• F11 (у рідері) — Повноекранний режим читання")
            ]),

        new(
            "converter_plugins_online",
            "8. 🔄 Конвертер, 🧩 Плагіни та 🌐 Верифікація",
            "Безпечна Out-of-Process конвертація книг, модульна плагінна система та перевірка метаданих у відкритих реєстрах",
            [
                new("Високоякісний Конвертер Книг («🔄 Конвертер»)",
                    "• Працює в ізольованому процесі BookSafeRescue.exe (Out-of-Process), тому важкі PDF/DJVU або складні EPUB/FB2/MOBI ніколи не заблокують інтерфейс і звільняють 100% оперативної пам'яті після завершення.\n" +
                    "• Підтримує напрямки:\n" +
                    "  1. FB2 / EPUB / MOBI / AZW3 / MD / TXT ➔ EPUB 3 або FictionBook 2.0 (.fb2) з обов'язковою перевіркою XML/XHTML валідності (XDocument).\n" +
                    "  2. EPUB / FB2 / MD ➔ Типографічний E-Ink PDF під конкретний розмір екрана (6\", 7.8\", 10.3\", A4).\n" +
                    "  3. PDF / DJVU ➔ Clean PDF (автоматичне обрізання білих полів Auto-Crop та підвищення контрасту сканів).\n" +
                    "• Точкова роль Qwen2.5-Coder-1.5B: аналізує лише межі сторінок (для видалення повторюваних колонтитулів і номерів сторінок перед склеюванням абзаців) та короткі рядки-кандидати для відновлення ієрархії змісту (H1/H2/H3)."),
                new("Плагінна система (Collectible AssemblyLoadContext)",
                    "• У вікні «⚙ Налаштування» доступний блок «🧩 Плагінна архітектура ReaderHub».\n" +
                    "• Плагіни завантажуються через потік у пам'яті в ізольованому вивантажуваному контексті (isCollectible: true), тому файли .dll на диску ніколи не блокуються Windows і можуть вимикатися або оновлюватися без перезапуску програми.\n" +
                    "• Підтримуються точки розширення: IMetadataSourcePlugin (зовнішні реєстри метаданих), IFormatConverterPlugin (кастомні конвертери форматів) та IExportPlugin (експорт цитат у Anki .tsv, Obsidian Callouts .md, Readwise JSON)."),
                new("Мережева верифікація метаданих («🌐 Верифікувати в мережі»)",
                    "• У правій панелі інспектора книги натисніть «🌐 Верифікувати в мережі (OpenLibrary / Google Books)».\n" +
                    "• Програма витягує ISBN/DOI або очищену пару [Назва + Автор] і опитує відкриті каталоги OpenLibrary, Google Books та CrossRef.\n" +
                    "• Якщо знайдено кілька видань/перекладів, локальна модель Qwen2.5-Coder-1.5B порівнює їх із першими 400 словами титульної сторінки книги (видавництво, рік, серія) і обирає найточніший збіг.\n" +
                    "• Суворе правило безпеки: жодні дані не перезаписуються автоматично — у вікні порівняння Ви самі відмічаєте чекбоксами ті поля, які бажаєте оновити.")
            ])
    ];

    private static List<HelpTopicItem> BuildEnglishTopics() =>
    [
        new(
            "quickstart",
            "1. 🚀 Quick Start & Interface Overview",
            "How to add book folders, customize themes, and navigate the workspace",
            [
                new("Adding Book Folders (Non-Destructive Indexing)",
                    "• Click '⚙ Settings' in the top-right corner and add one or more folders containing your books ('📁 Browse...' or Drag & Drop).\n" +
                    "• ReaderHub never renames, moves, or modifies your original files during scanning — it builds a high-speed local SQLite & FTS5 index.\n" +
                    "• Supports e-books (PDF, EPUB, FB2, MOBI, AZW, DJVU, CBZ/CBR) and documents/code (DOCX, MD, TXT, RTF, ODT, HTML)."),
                new("Appearance: 10 Themes & Grid / Table View",
                    "• Use the top Theme selector to switch instantly between 10 built-in color palettes (Obsidian Dark, Daylight Paper, Sepia Classic, Nord Frost, etc.).\n" +
                    "• Click '▦ Grid / ☰ Table' to toggle between visual cover cards and a high-density table view for large technical collections."),
                new("Right Book Inspector Panel",
                    "• Select any book to view its cover, metadata, format, encoding, page count, update reading status ('Reading', 'Plan', 'Completed'), assign Section / Category / Shelf, or attach study notes and code repositories.")
            ]),

        new(
            "hierarchy",
            "2. 📁 Catalog Structure & Shelves",
            "4-level hierarchy (Library ➔ Section ➔ Category ➔ Shelf) and Virtual Shelves",
            [
                new("4-Level Library Hierarchy",
                    "• ReaderHub organizes your collection into 4 levels: Library ➔ Section (e.g., 'IT') ➔ Category (e.g., 'Programming') ➔ Shelf (e.g., 'C#' or 'Go').\n" +
                    "• In the left sidebar under '📚 LIBRARY', filter books by Section, Category, and Shelf.\n" +
                    "• Click '📥 Unassigned' to view only books that have not yet been placed into any section.\n" +
                    "• Click 'All Books' to reset the hierarchy filter."),
                new("Creating & Managing Sections, Categories, and Shelves",
                    "• Toggle '🛠 Management Mode' on the top toolbar to reveal buttons for adding or deleting Sections, Categories, and Shelves.\n" +
                    "• To assign one or multiple selected books (Ctrl/Shift) to a branch, simply pick the Section ➔ Category ➔ Shelf in the right inspector panel.")
            ]),

        new(
            "autoclassify",
            "3. 🧭 AI Auto-Classification & Taxonomy",
            "Interactive staging tree editor, protecting your existing shelves, and Personal Taxonomy learning",
            [
                new("Core Principle: 'AI Proposes — You Decide'",
                    "• Open '⚙ Settings' and click '🧭 Open Interactive Auto-Classification'.\n" +
                    "• All proposals are generated in less than a second inside an interactive Staging Tree — nothing is written to the database until you review and click '✨ Apply Selected Mode'."),
                new("Protecting & Harmonizing with Your Existing Structure",
                    "• If you already have your own sections and shelves (e.g., 'Technical Literature ➔ Programming ➔ Go Language' with 20–30 books) while the AI standard suggests 'IT ➔ Programming ➔ Go', you stay in full control:\n" +
                    "  1. '🔒 Keep already assigned books in place' ensures books you have already organized are never moved behind your back.\n" +
                    "  2. '🛡 Prefer My Structure' automatically routes new books into your existing branches ('Technical Literature / Go Language').\n" +
                    "  3. '🤖 AI Standard' proposes concise standardized names ('IT / Programming / Go').\n" +
                    "  4. In the right panel ('⚖ Your Branch vs AI Proposal'), you can switch between your branch name and the AI suggestion with a single click."),
                new("Personal Taxonomy (Learning from Your Edits)",
                    "• Whenever you rename a node, merge categories, or move selected books to another branch, ReaderHub saves that rule in your Personal Taxonomy so future books follow your style automatically.")
            ]),

        new(
            "search",
            "4. 🔍 Global Hybrid Search (FTS5 + Local AI)",
            "Page-level full-text search (< 50 ms), AI query expansion & reranking, Local RAG synthesis, and deep-link highlighting",
            [
                new("Three Search Modes in the Top Toolbar",
                    "• Use the search mode selector next to the search box:\n" +
                    "  1. '🏷 Metadata' — instant catalog filtering by title, author, series, ISBN, and tags.\n" +
                    "  2. '📄 Full Text (FTS5)' — sub-50ms page-level search across BookPagesFts with automatic morphological prefix stemming for Ukrainian, English, and Polish.\n" +
                    "  3. '✨ AI Search' — hybrid search powered by Qwen2.5-Coder-1.5B: expands queries with synonyms & cross-lingual terms (UA / EN / PL) and semantically reranks the top-15 snippets [0..10]."),
                new("Rich Result Cards & Deep-Link Highlighting in AllReaderBook",
                    "• Every search match displays the Book Title, Author, exact Page/Chapter badge ('Page 42'), and a 1–2 sentence snippet with matched terms highlighted in golden amber.\n" +
                    "• Clicking any result card opens the book in AllReaderBook directly on that exact page and highlights the matched text."),
                new("Local RAG Answer Synthesis ('✨ Synthesize Summary')",
                    "• Click '✨ Synthesize Summary' to have Qwen2.5-Coder-1.5B generate a concise grounded summary strictly from the top-5 matched pages with verified clickable citations [Book Title, Page X].")
            ]),

        new(
            "enrichment",
            "5. ✨ Metadata Enrichment & Batch Edit",
            "Smart extraction of Author, Title, Year, ISBN, cover generation, and batch editing",
            [
                new("Smart Metadata Enrichment ('✨ Enrich')",
                    "• Click '✨ Enrich' on the toolbar (or '✨ Enrich Metadata' in the right inspector) to extract clean title, author, publication year, and ISBN from document frontmatter and filenames, fix broken text encodings, and generate styled covers.\n" +
                    "• Heavy or corrupted PDF scans are automatically isolated with strict timeouts so they never stall batch processing."),
                new("Batch Editing ('✏ Batch Edit') & Ignored Books",
                    "• Select multiple books (Ctrl/Shift or checkboxes in '🛠 Management Mode') and click '✏ Batch Edit' to update author, category, tags, or encoding across all selected books at once.\n" +
                    "• Hide unwanted files into '🚫 Ignored' without deleting them from disk, and restore them anytime.")
            ]),

        new(
            "duplicates_backup",
            "6. 🔗 Duplicates & 📦 Backup System",
            "SHA-256 duplicate detection/merging and full-featured .zip backup & cross-PC restore",
            [
                new("Duplicate Finder & Merger ('🔗 Duplicates')",
                    "• Detects duplicate books by SHA-256 cryptographic hash, file size, and normalized title.\n" +
                    "• Use checkboxes ('Select All' / 'Clear Selection') to batch-merge duplicates (preserving all notes, bookmarks, tags, and maximum reading progress) or move redundant copies to the Windows Recycle Bin."),
                new("Full Backup & Restore System ('⚙ Settings' ➔ '📦 Backup (.zip)' tab)",
                    "• Open '⚙ Settings' and select the '📦 Backup (.zip)' vertical tab.\n" +
                    "• Create Backup: choose exactly which components to include (Settings, SQLite Database, Hierarchy & Shelves, Covers, and optionally the physical Book Files) and pick a destination `.zip` path.\n" +
                    "• Restore from Backup: select a `.zip` archive first — ReaderHub inspects the archive manifest and enables only the options actually present inside that backup.\n" +
                    "• Portable Book Unpacking: if the backup includes book files, you can choose a new target folder on disk (ideal when restoring on another PC where drive D:\\ or E:\\ does not exist), and ReaderHub automatically remaps all database file paths!")
            ]),

        new(
            "reader",
            "7. 📖 Built-in Fast Reader, OCR & Shortcuts",
            "Tabbed reading, smart margin auto-crop, offline Windows OCR, and keyboard shortcuts",
            [
                new("Built-in Fast Reader Features",
                    "• Multi-tab reading with '1 Page', '📖 Two-Page Spread', and '📜 Continuous Scroll' modes.\n" +
                    "• '✂ Auto-Crop' (key C) automatically trims white margins on PDF/DJVU pages, enlarging text by 25–35%.\n" +
                    "• '📷 Snipping / OCR' (key O or Ctrl+Shift+S) lets you select any rectangular area on a scanned page, recognize text offline via Windows OCR, copy it, or export directly to Notes / Obsidian."),
                new("Keyboard Shortcuts & Printing (Ctrl+P)",
                    "• F1 — Open this User Guide & Help window\n" +
                    "• Enter (in catalog) — Open selected book in Fast Reader\n" +
                    "• Ctrl+P (or '🖨' button in Reader) — Print current page, custom page range, or all pages (PDF pages always print on clean white paper without dark theme filters)\n" +
                    "• Space / Left-Right Arrows / PageUp-PageDown — Turn pages in Reader\n" +
                    "• Ctrl + Mouse Wheel (or Ctrl + '+' / '-') — Zoom page in/out\n" +
                    "• C (in Reader) — Toggle smart margin auto-crop\n" +
                    "• O or Ctrl+Shift+S (in Reader) — Snipping tool & offline OCR text recognition\n" +
                    "• F11 (in Reader) — Toggle full-screen reading mode")
            ]),

        new(
            "converter_plugins_online",
            "8. 🔄 Converter, 🧩 Plugins & 🌐 Online Verify",
            "Out-of-Process book conversion with targeted AI, collectible plugin system, and open registry metadata verification",
            [
                new("Safe Out-of-Process Book Converter ('🔄 Converter')",
                    "• Runs inside the isolated BookSafeRescue.exe worker process so heavy PDF/DJVU rendering or complex EPUB/FB2/MOBI parsing never blocks the UI and releases 100% of memory on completion.\n" +
                    "• Supported pipelines:\n" +
                    "  1. FB2 / EPUB / MOBI / AZW3 / MD / TXT ➔ EPUB 3 or FictionBook 2.0 (.fb2) with strict XML/XHTML DOM validation (XDocument).\n" +
                    "  2. EPUB / FB2 / MD ➔ Typographic E-Ink PDF tailored for 6\", 7.8\", 10.3\", and A4 screens.\n" +
                    "  3. PDF / DJVU ➔ Clean PDF (automatic white margin Auto-Crop and scan contrast enhancement).\n" +
                    "• Targeted role of Qwen2.5-Coder-1.5B: inspects only page boundary lines (to strip recurring headers/footers and page numbers) and candidate short lines to reconstruct heading hierarchy (H1/H2/H3)."),
                new("Collectible Plugin Architecture (AssemblyLoadContext)",
                    "• Open '⚙ Settings' to manage installed modules under '🧩 ReaderHub Plugin Architecture'.\n" +
                    "• Plugins are loaded from memory streams inside collectible AssemblyLoadContext(isCollectible: true), so .dll files on disk are never locked by Windows and can be unloaded or reloaded without restarting.\n" +
                    "• Extension contracts: IMetadataSourcePlugin (online/custom metadata providers), IFormatConverterPlugin (custom format converters), and IExportPlugin (Anki .tsv flashcards, Obsidian Callouts .md, Readwise JSON)."),
                new("Online Metadata Verification ('🌐 Verify Online')",
                    "• In the right Book Inspector panel, click '🌐 Verify Online (OpenLibrary / Google Books)'.\n" +
                    "• Queries OpenLibrary, Google Books, and CrossRef by exact ISBN/DOI or cleaned [Title + Author].\n" +
                    "• When multiple editions or translations are returned, local Qwen2.5-Coder-1.5B compares them against the first 400 words of the book's frontmatter (publisher, year, edition) to pick the exact match.\n" +
                    "• Strict Safety Rule: online results never overwrite local fields automatically — you review side-by-side diffs and check only the fields you want to apply.")
            ])
    ];
}
