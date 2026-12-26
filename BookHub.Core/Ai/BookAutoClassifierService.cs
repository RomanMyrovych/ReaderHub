using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using BookHub.Core.Models;
using BookHub.Core.Observability;
using BookHub.Core.Parsers;
using BookHub.Core.Sanity;

namespace BookHub.Core.Ai;

/// <summary>
/// Гібридний сервіс автокласифікації книг (Персональна таксономія + Детерміновані маркери + Qwen2.5-Coder-1.5B)
/// та побудови інтерактивного Staging-дерева попередніх пропозицій.
/// </summary>
public sealed class BookAutoClassifierService
{
    public static BookAutoClassifierService Shared { get; } = new();

    private static readonly Dictionary<string, string> BuiltInCategoryAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["microsoft windows"] = "Windows",
        ["windows os"] = "Windows",
        ["ос windows"] = "Windows",
        ["ms windows"] = "Windows",
        ["программирование"] = "Програмування",
        ["software development"] = "Програмування",
        ["programming"] = "Програмування",
        ["computer science"] = "Програмування",
        ["информационная безопасность"] = "Безпека",
        ["cybersecurity"] = "Безпека",
        ["кібербезпека"] = "Безпека",
        ["математический анализ"] = "Математика",
        ["высшая математика"] = "Математика",
        ["физика"] = "Фізика",
        ["история украины"] = "Україна",
        ["історія україни"] = "Україна",
        ["всемирная история"] = "Світова історія",
        ["всесвітня історія"] = "Світова історія"
    };

    private static readonly Dictionary<string, string> BuiltInShelfAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["csharp"] = "C#",
        ["c# / .net"] = "C#",
        ["c#/.net"] = "C#",
        [".net / c#"] = "C#",
        ["golang"] = "Go",
        ["мова go"] = "Go",
        ["язык go"] = "Go",
        ["py"] = "Python",
        ["python 3"] = "Python",
        ["cpp"] = "C++",
        ["c / c++"] = "C++",
        ["js"] = "JavaScript & Web",
        ["html & css"] = "JavaScript & Web",
        ["css"] = "JavaScript & Web"
    };

    private sealed record DomainRule(
        string Section,
        string Category,
        string? Shelf,
        string[] Keywords,
        double BaseConfidence = 0.91);

    private static readonly DomainRule[] DomainRules =
    [
        // ІТ -> Програмування
        new("ІТ", "Програмування", "C#", ["clr via c#", "c#", "csharp", "asp.net", "entity framework", "wpf", ".net core", ".net 8", ".net 9", "linq", "ріхтер", "richter", "troelsen", "троелсен"], 0.96),
        new("ІТ", "Програмування", "Python", ["python", "пайтон", "пітон", "pycharm", "django", "drf", "flask", "fastapi", "pandas", "numpy", "pytorch", "lutz", "лутц", "мэтиз", "matthes", "metiz", "любанович", "хеллман", "мартелли", "кольцов", "py -m venv"], 0.96),
        new("ІТ", "Програмування", "Go", ["pro go", "golang", "мова go", "мова_програмування_go", "mova_programuvannia_go", "язык go", "go в действии", "go ідіоми", "go идиомы", "go: идиомы", "go_idiomy", "go на практике", "go_na_praktytsi", "go: на практике", "go-razrabotka", "go: разработка", "donovan", "донован", "керниган", "фріман", "фриман", "friman", "боднер", "bodner", "kozyra", "козира"], 0.96),
        new("ІТ", "Програмування", "C / C++", ["c++", "stroustrup", "страуструп", "stl", "modern c++", "boost c++", "programy_na_c", "skelet_programy_na_c"], 0.95),
        new("ІТ", "Програмування", "JavaScript & Web", ["javascript", "typescript", "boris cherny", "chiernyi", "черный б", "react", "vue.js", "angular", "node.js", "большая книга css", "html5", "css3", "веб-розробка", "макфарланд"], 0.95),
        new("ІТ", "Програмування", "Java & Kotlin", ["java ", "spring boot", "kotlin", "hibernate", "horstmann", "хорстманн"], 0.94),
        new("ІТ", "Програмування", "Rust", ["rust ", "rustlang", "the rust programming"], 0.95),
        new("ІТ", "Програмування", "SQL та Бази даних", ["postgresql", "sqlite", "mysql", "sql server", "t-sql", "бази даних", "базы данных", "nosql", "mongodb", "redis"], 0.94),
        new("ІТ", "Програмування", "Алгоритми та Архітектура", ["алгоритм", "структури даних", "структуры данных", "clean code", "чистий код", "чистый код", "design patterns", "патерни проектування", "паттерны проектирования", "рефакторинг", "архітектура пз", "кліменков", "knuth", "кнут", "cormen", "кормен"], 0.93),

        // ІТ -> Інструменти, Редактори, Контроль версій
        new("ІТ", "Інструменти та Довідники", "Git та Контроль версій", ["git_reference", "github-manual", "github", "git command", "посібник користувача git"], 0.95),
        new("ІТ", "Інструменти та Довідники", "Редактори та Шпаргалки", ["lazyvim", "vim", "neovim", "emmet", "xpath", "regexp", "регулярные выражения", "регулярні вирази", "filezilla", "task_management_api", "task management api"], 0.94),

        // ІТ -> Windows / Linux / Безпека
        new("ІТ", "Windows", "PowerShell", ["powershell"], 0.95),
        new("ІТ", "Windows", "Адміністрування Windows", ["windows internals", "windows server", "active directory", "group policy", "win32 api", "русссинович", "russinovich", "microsoft windows"], 0.94),
        new("ІТ", "Linux та DevOps", "Linux", ["linux", "ubuntu", "debian", "red hat", "centos", "bash ", "shell scripting", "ядро linux"], 0.94),
        new("ІТ", "Linux та DevOps", "Контейнери та Хмари", ["docker", "kubernetes", "k8s", "terraform", "ansible", "devops", "ci/cd", "aws ", "azure "], 0.94),
        new("ІТ", "Безпека", "Кібербезпека та Мережі", ["кібербезпека", "інформаційна безпека", "информационная безопасность", "криптографія", "cryptography", "pentest", "kali linux", "wireshark", "tcp/ip", "комп'ютерні мережі", "компьютерные сети"], 0.93),
        new("ІТ", "Штучний інтелект", "ML та Нейромережі", ["machine learning", "deep learning", "машинне навчання", "машинное обучение", "нейронні мережі", "нейронные сети", "llm", "штучний інтелект"], 0.94),

        // Техніка та Інженерія
        new("Техніка та Інженерія", "CAD та 3D-моделювання", "SolidWorks та Autodesk", ["solidworks", "autodesk", "3ds max", "inventor", "autocad", "maya", "компас-3d"], 0.94),
        new("Техніка та Інженерія", "Обладнання та Матеріали", "Автодіагностика, Зварювання та Енергетика", ["odis-s", "регенерації dpf", "в odis", "марочник сталей", "драгунов", "патон", "вди-200", "mma-tig", "енергозабезпечення", "блекаут"], 0.94),

        // Наука
        new("Наука", "Математика", "Лінійна алгебра", ["лінійна алгебра", "линейная алгебра", "матриц", "векторн"], 0.94),
        new("Наука", "Математика", "Матаналіз", ["математичний аналіз", "математический анализ", "матаналіз", "диференціальні рівняння", "дифференциальные уравнения", "інтеграл"], 0.94),
        new("Наука", "Математика", "Статистика та Ймовірність", ["теорія ймовірностей", "теория вероятностей", "математична статистика", "статистика для"], 0.94),
        new("Наука", "Математика", "Загальна математика", ["дискретна математика", "вища математика", "высшая математика", "алгебра", "геометрія", "комбінаторика"], 0.90),
        new("Наука", "Фізика", "Теоретична та Прикладна фізика", ["квантова механіка", "квантовая механика", "термодинаміка", "електродинаміка", "теорія відносності", "астрофізика", "фізика", "физика", "фейнман", "feynman", "гокінг", "хокинг"], 0.92),
        new("Наука", "Біологія та Медицина", "Біологія", ["біологія", "биология", "генетика", "нейробіологія", "еволюція", "анатомія", "фізіологія", "медицина"], 0.92),

        // Історія
        new("Історія", "Україна", "Козацька доба та Гетьманат", ["козац", "казац", "коз.міф", "коз міф", "гетьман", "мазепа", "maziepa", "хмельницьк", "khmiel'nits'kii", "дорошенко", "сагайдачн", "запорозьк", "руїна", "ruyina", "чорна рада", "гадяцька унія", "річ посполита", "речь посполита", "старченко", "яковлева", "iakovlieva", "чухліб", "смолій", "степанков", "горобець", "сокирко", "бульвінський", "кралюк", "kraliuk", "яковенко", "вирський", "оріховський-роксолан"], 0.95),
        new("Історія", "Україна", "Історія України", ["історія україни", "история украины", "istoriya_ukrainy", "інститут історії україни", "інститут історі україни", "україни-руси", "київська русь", "грушевський", "субтельний", "плохій", "plokhy", "gateofeurope", "грицак", "унр", "упа", "галичин", "волин", "крим", "ханськаукраїна", "укр.вопрос", "православна церква 16-18", "водотика", "російська дезінформація", "ros_propagnda"], 0.94),
        new("Історія", "Світова історія", "Всесвітня історія", ["друга світова", "вторая мировая", "перша світова", "римська імперія", "середньовіччя", "античність", "історія європи", "всесвітня історія"], 0.91),
        new("Історія", "Гуманітаристика та Релігія", "Біблія та Богослов'я", ["біблія", "bibliia", "іван огієнко", "ivan oghiienko", "євангеліє", "богослов"], 0.95),

        // Художня література
        new("Художня література", "Фантастика та Антиутопія", "Джордж Орвелл та Антиутопія", ["1984", "скотский хутор", "скотный двор", "скотский уголок", "скотоферма", "скотское хозяйство", "ферма животных", "колгосп тварин", "animal farm", "орвелл", "оруэлл", "оруелл", "оруэаа", "orwell", "oruell", "памяти каталонии", "хакслі", "бредбері", "замятин"], 0.95),
        new("Художня література", "Фантастика та Антиутопія", "Фентезі та Наукова фантастика", ["відьмак", "ведьмак", "сапковський", "сапковский", "толкін", "дюна", "азімов", "лем ", "стругацьк", "фантастика", "фентезі"], 0.93),
        new("Художня література", "Класика та Проза", "Світова та Українська класика", ["кобзар", "шевченко т", "франко і", "коцюбинський", "леся українка", "зібрання творів", "сочинения"], 0.88),

        // Документи та Особисте
        new("Документи та Особисте", "Робота та Кар'єра", "Резюме, Договори та Трудові документи", ["cv_roman", "cv roman", "szukam pracy", "doświadczenie zawodowe", "świadectwo_pracy", "swiadectwo_pracy", "swiadectwo pracy", "umowa_ergoserwis", "umowa ergoserwis", "trudova_knyzgka", "trudova knyzgka", "zawiadomjenie_warunkow", "zawiadomjenie warunkow", "питання до працедавця"], 0.95),
        new("Документи та Особисте", "Офіційні документи", "ZUS, Податки, Поліси та Постанови", ["zus_rzeszow", "zus rzeszow", "zus rzeshow", "zus_zielona", "zus zielona", "lista_do_zus", "lista _od_zus", "potwierdzenie_lista_do_rzeszow", "polisa_allianz", "polisa allianz", "krajowego rejestru sądowego", "pit37", "podatki ministra", "postanova_№", "постанова"], 0.95),

        // Бізнес та Саморозвиток
        new("Бізнес та Саморозвиток", "Менеджмент та Економіка", "Бізнес-література", ["менеджмент", "маркетинг", "економіка", "інвестиції", "фінанси", "підприємництво", "стартап", "agile", "scrum"], 0.90),
        new("Бізнес та Саморозвиток", "Психологія", "Психологія та Мислення", ["психологія", "психология", "емоційний інтелект", "когнітивн", "мислення", "саморозвиток"], 0.90)
    ];

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "from", "into", "edition", "second", "third", "first",
        "книга", "підручник", "посібник", "курс", "лекцій", "том", "частина", "видання",
        "издание", "полное", "руководство", "для", "про", "або", "та", "или", "как", "шосте", "п'яте"
    };

    /// <summary>
    /// Формує компактний профіль книги (Етап 2).
    /// </summary>
    public BookClassificationProfile BuildProfile(BookRecord book)
    {
        string title = (book.Title ?? string.Empty).Trim();
        string author = (book.Author ?? string.Empty).Trim();
        string? series = string.IsNullOrWhiteSpace(book.Series) ? null : book.Series.Trim();
        string? publisher = string.IsNullOrWhiteSpace(book.Publisher) ? null : book.Publisher.Trim();

        if ((string.IsNullOrWhiteSpace(title) || MetadataSanityValidator.IsGarbageText(title) ||
             string.IsNullOrWhiteSpace(author) || string.Equals(author, "Невідомий автор", StringComparison.OrdinalIgnoreCase)) &&
            !string.IsNullOrWhiteSpace(book.FilePath))
        {
            string rawFileName = Path.GetFileNameWithoutExtension(book.FilePath);
            if (FileNameMetadataParser.TryExtract(rawFileName, out var fnMeta))
            {
                if ((string.IsNullOrWhiteSpace(title) || MetadataSanityValidator.IsGarbageText(title)) &&
                    !string.IsNullOrWhiteSpace(fnMeta.Title))
                {
                    title = fnMeta.Title;
                }
                if ((string.IsNullOrWhiteSpace(author) || string.Equals(author, "Невідомий автор", StringComparison.OrdinalIgnoreCase)) &&
                    MetadataSanityValidator.IsValidAuthor(fnMeta.Author))
                {
                    author = fnMeta.Author!;
                }
                if (string.IsNullOrWhiteSpace(series) && !string.IsNullOrWhiteSpace(fnMeta.Series))
                {
                    series = fnMeta.Series;
                }
            }
        }

        var tags = new List<string>();
        if (!string.IsNullOrWhiteSpace(book.Tags))
        {
            foreach (var t in book.Tags.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (t.Length > 1 && tags.Count < 6)
                    tags.Add(t);
            }
        }

        string? shortDesc = null;
        if (!string.IsNullOrWhiteSpace(book.Description))
        {
            string cleanDesc = Regex.Replace(book.Description, @"\s+", " ").Trim();
            shortDesc = cleanDesc.Length <= 220 ? cleanDesc : cleanDesc.Substring(0, 220);
        }

        return new BookClassificationProfile
        {
            BookId = book.Id,
            Title = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(book.FilePath) : title,
            Author = string.Equals(author, "Невідомий автор", StringComparison.OrdinalIgnoreCase) ? null : author,
            Series = series,
            Tags = tags,
            Description = shortDesc,
            Publisher = publisher,
            Language = string.IsNullOrWhiteSpace(book.Language) ? "uk" : book.Language,
            FilePath = book.FilePath,
            Extension = book.Extension
        };
    }

    /// <summary>
    /// Миттєвий детермінований прохід класифікації (Tier 1: Персональна таксономія + Існуюча структура користувача + Доменні маркери + Контекст папок).
    /// Виконується за &lt; 50 мс для сотень книг і дозволяє миттєво відобразити дерево у вікні.
    /// </summary>
    public List<BookClassificationProposal> ClassifyBooksFast(
        IReadOnlyList<BookRecord> books,
        IReadOnlyList<TaxonomyLearningRule> learnedRules,
        IReadOnlyList<LibrarySection>? existingHierarchy = null,
        bool preferUserExistingStructure = true,
        bool keepAlreadyAssignedBooksInPlace = true,
        CancellationToken ct = default)
    {
        var proposals = new List<BookClassificationProposal>(books.Count);

        var aliasRules = learnedRules
            .Where(r => string.Equals(r.RuleType, "NodeAlias", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(r => r.Pattern.Trim().ToLowerInvariant(), r => r, StringComparer.OrdinalIgnoreCase);

        var routeRules = learnedRules
            .Where(r => !string.Equals(r.RuleType, "NodeAlias", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.HitCount)
            .ThenByDescending(r => r.Pattern.Length)
            .ToList();

        // Будуємо індекс існуючої ієрархії користувача та таблицю еквівалентності між гілками ШІ та власними гілками користувача
        var (secById, catById, shelfById, userEquivalents) = BuildUserHierarchyMaps(books, existingHierarchy, routeRules, aliasRules);

        foreach (var book in books)
        {
            ct.ThrowIfCancellationRequested();
            var profile = BuildProfile(book);
            var proposal = ClassifySingleFast(book, profile, routeRules, aliasRules);

            if (proposal.Confidence < 0.60 || string.IsNullOrWhiteSpace(proposal.Section))
            {
                proposal.Section = null;
                proposal.Category = null;
                proposal.Shelf = null;
                if (string.IsNullOrWhiteSpace(proposal.Reason))
                    proposal.Reason = "недостатньо даних";
            }

            // Зберігаємо оригінальну пропозицію ШІ / правил
            proposal.AiSuggestedSection = proposal.Section;
            proposal.AiSuggestedCategory = proposal.Category;
            proposal.AiSuggestedShelf = proposal.Shelf;

            // Перевіряємо, чи книга вже розкладена користувачем у бібліотеці
            if (book.SectionId.HasValue && secById.TryGetValue(book.SectionId.Value, out string? uSec))
            {
                proposal.AlreadyAssignedInLibrary = true;
                proposal.ExistingUserSection = uSec;
                if (book.CategoryId.HasValue && catById.TryGetValue(book.CategoryId.Value, out var uCat))
                    proposal.ExistingUserCategory = uCat.CategoryName;
                if (book.ShelfId.HasValue && shelfById.TryGetValue(book.ShelfId.Value, out var uSh))
                    proposal.ExistingUserShelf = uSh.ShelfName;
            }
            else if (!string.IsNullOrWhiteSpace(proposal.AiSuggestedSection))
            {
                // Перевіряємо, чи для запропонованої гілки ШІ (напр. "ІТ / Програмування / Go") у користувача вже є власна еквівалентна гілка (напр. "Технічна література / Програмування / Мова Go")
                string aiKey = BuildRouteKey(proposal.AiSuggestedSection, proposal.AiSuggestedCategory, proposal.AiSuggestedShelf);
                string aiCatKey = BuildRouteKey(proposal.AiSuggestedSection, proposal.AiSuggestedCategory, null);
                if (userEquivalents.TryGetValue(aiKey, out var eqBranch) ||
                    userEquivalents.TryGetValue(aiCatKey, out eqBranch))
                {
                    proposal.ExistingUserSection = eqBranch.Section;
                    proposal.ExistingUserCategory = eqBranch.Category;
                    proposal.ExistingUserShelf = eqBranch.Shelf ?? proposal.AiSuggestedShelf;
                }
            }

            // Застосовуємо обрану користувачем стратегію узгодження
            if (proposal.AlreadyAssignedInLibrary && keepAlreadyAssignedBooksInPlace && !string.IsNullOrWhiteSpace(proposal.ExistingUserSection))
            {
                proposal.Section = proposal.ExistingUserSection;
                proposal.Category = proposal.ExistingUserCategory;
                proposal.Shelf = proposal.ExistingUserShelf;
                proposal.Confidence = 0.99;
                proposal.SourceMethod = "ExistingUserShelf";
                proposal.Reason = proposal.HasUserVsAiConflict
                    ? $"Збережено Вашу полицю (ШІ: {proposal.AiSuggestedRoute})"
                    : "Вже розподілено Вами у бібліотеці";
            }
            else if (preferUserExistingStructure && !string.IsNullOrWhiteSpace(proposal.ExistingUserSection))
            {
                proposal.Section = proposal.ExistingUserSection;
                proposal.Category = proposal.ExistingUserCategory;
                proposal.Shelf = proposal.ExistingUserShelf;
                if (proposal.HasUserVsAiConflict)
                {
                    proposal.Reason = $"Ваша існуюча гілка (замість ШІ: {proposal.AiSuggestedRoute})";
                    proposal.SourceMethod = "UserTaxonomyMatch";
                }
            }
            else if (!preferUserExistingStructure && !string.IsNullOrWhiteSpace(proposal.AiSuggestedSection))
            {
                proposal.Section = proposal.AiSuggestedSection;
                proposal.Category = proposal.AiSuggestedCategory;
                proposal.Shelf = proposal.AiSuggestedShelf;
                if (proposal.HasUserVsAiConflict)
                {
                    proposal.Reason = $"Стандарт ШІ (Ваша гілка: {proposal.ExistingUserRoute})";
                }
            }

            proposals.Add(proposal);
        }

        return proposals;
    }

    private static string BuildRouteKey(string? sec, string? cat, string? sh) =>
        $"{sec?.Trim().ToLowerInvariant()}|{(cat ?? "").Trim().ToLowerInvariant()}|{(sh ?? "").Trim().ToLowerInvariant()}";

    private (
        Dictionary<long, string> SecById,
        Dictionary<long, (string SectionName, string CategoryName)> CatById,
        Dictionary<long, (string SectionName, string CategoryName, string ShelfName)> ShelfById,
        Dictionary<string, (string Section, string? Category, string? Shelf)> UserEquivalents)
        BuildUserHierarchyMaps(
            IReadOnlyList<BookRecord> books,
            IReadOnlyList<LibrarySection>? existingHierarchy,
            List<TaxonomyLearningRule> routeRules,
            Dictionary<string, TaxonomyLearningRule> aliasRules)
    {
        var secById = new Dictionary<long, string>();
        var catById = new Dictionary<long, (string SectionName, string CategoryName)>();
        var shelfById = new Dictionary<long, (string SectionName, string CategoryName, string ShelfName)>();
        var userEquivalents = new Dictionary<string, (string Section, string? Category, string? Shelf)>(StringComparer.OrdinalIgnoreCase);

        if (existingHierarchy == null || existingHierarchy.Count == 0)
            return (secById, catById, shelfById, userEquivalents);

        foreach (var sec in existingHierarchy)
        {
            if (sec.Id <= 0 || string.IsNullOrWhiteSpace(sec.Name)) continue;
            secById[sec.Id] = sec.Name.Trim();

            foreach (var cat in sec.Categories)
            {
                if (cat.Id <= 0 || string.IsNullOrWhiteSpace(cat.Name)) continue;
                catById[cat.Id] = (sec.Name.Trim(), cat.Name.Trim());

                // Перевіряємо синонімічну відповідність категорії користувача до DomainRules
                var (_, normCat, _) = NormalizeRoute(sec.Name, cat.Name, null, aliasRules);
                foreach (var dr in DomainRules)
                {
                    if (string.Equals(dr.Category, normCat, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(dr.Category, cat.Name.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        string aiCatKey = BuildRouteKey(dr.Section, dr.Category, null);
                        userEquivalents.TryAdd(aiCatKey, (sec.Name.Trim(), cat.Name.Trim(), null));
                    }
                }

                foreach (var sh in cat.Shelves)
                {
                    if (sh.Id <= 0 || string.IsNullOrWhiteSpace(sh.Name)) continue;
                    shelfById[sh.Id] = (sec.Name.Trim(), cat.Name.Trim(), sh.Name.Trim());

                    // Синонімічне зіставлення полиці користувача (напр. "Мова Go" -> "Go") зі стандартними правилами ШІ
                    var (_, normC, normS) = NormalizeRoute(sec.Name, cat.Name, sh.Name, aliasRules);
                    foreach (var dr in DomainRules)
                    {
                        if (!string.IsNullOrWhiteSpace(dr.Shelf) &&
                            (string.Equals(dr.Shelf, normS, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(dr.Shelf, sh.Name.Trim(), StringComparison.OrdinalIgnoreCase) ||
                             dr.Keywords.Any(kw => kw.Length >= 3 && sh.Name.Contains(kw, StringComparison.OrdinalIgnoreCase))))
                        {
                            string aiKey = BuildRouteKey(dr.Section, dr.Category, dr.Shelf);
                            userEquivalents[aiKey] = (sec.Name.Trim(), cat.Name.Trim(), sh.Name.Trim());
                        }
                    }
                }
            }
        }

        // Емпіричне навчання на вже розкладених книгах користувача (якщо на полиці користувача вже лежать книги певної теми)
        var voteCounts = new Dictionary<string, Dictionary<(string Sec, string? Cat, string? Sh), int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in books)
        {
            if (!b.SectionId.HasValue || !secById.TryGetValue(b.SectionId.Value, out string? uSec))
                continue;

            string? uCat = b.CategoryId.HasValue && catById.TryGetValue(b.CategoryId.Value, out var cInfo) ? cInfo.CategoryName : null;
            string? uSh = b.ShelfId.HasValue && shelfById.TryGetValue(b.ShelfId.Value, out var sInfo) ? sInfo.ShelfName : null;

            var prof = BuildProfile(b);
            var aiDraft = ClassifySingleFast(b, prof, routeRules, aliasRules);
            if (aiDraft.Confidence >= 0.70 && !string.IsNullOrWhiteSpace(aiDraft.Section))
            {
                string aiKey = BuildRouteKey(aiDraft.Section, aiDraft.Category, aiDraft.Shelf);
                if (!voteCounts.TryGetValue(aiKey, out var bucket))
                {
                    bucket = new Dictionary<(string Sec, string? Cat, string? Sh), int>();
                    voteCounts[aiKey] = bucket;
                }
                var userTuple = (uSec, uCat, uSh);
                bucket[userTuple] = bucket.GetValueOrDefault(userTuple) + 1;
            }
        }

        foreach (var kv in voteCounts)
        {
            var topUserBranch = kv.Value.OrderByDescending(x => x.Value).First().Key;
            userEquivalents[kv.Key] = topUserBranch;
        }

        return (secById, catById, shelfById, userEquivalents);
    }

    /// <summary>
    /// Поступове (живе) доопрацювання нерозподілених або сумнівних книг через локальну модель Qwen2.5-Coder-1.5B.
    /// Після кожної книги викликає onProposalUpdated, щоб UI-дерево оновлювалося в реальному часі без блокування.
    /// </summary>
    public async Task<int> RefineAmbiguousProposalsWithAiAsync(
        IReadOnlyList<BookRecord> sourceBooks,
        IReadOnlyList<BookClassificationProposal> proposals,
        IReadOnlyList<TaxonomyLearningRule> learnedRules,
        IReadOnlyList<LibrarySection>? existingHierarchy = null,
        Action<BookClassificationProposal>? onProposalUpdated = null,
        IProgress<(int Current, int Total, string StatusText)>? progress = null,
        CancellationToken ct = default)
    {
        if (!LocalAiInferenceService.Shared.GetStatus().IsModelPresent)
            return 0;

        var aliasRules = learnedRules
            .Where(r => string.Equals(r.RuleType, "NodeAlias", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(r => r.Pattern.Trim().ToLowerInvariant(), r => r, StringComparer.OrdinalIgnoreCase);

        var bookById = sourceBooks.ToDictionary(b => b.Id);
        var candidates = proposals
            .Where(p => p.Confidence < 0.75 && bookById.ContainsKey(p.BookId))
            .ToList();

        if (candidates.Count == 0)
            return 0;

        int refinedCount = 0;
        DevObservabilityEngine.Instance.PreemptBackgroundAiForUserTask(true);
        try
        {
            var canonicalBranches = BuildCanonicalBranchList(existingHierarchy, proposals);
            for (int i = 0; i < candidates.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var draft = candidates[i];
                var book = bookById[draft.BookId];
                var profile = BuildProfile(book);

                progress?.Report((
                    i + 1,
                    candidates.Count,
                    $"ШІ Qwen2.5-Coder-1.5B аналізує [{i + 1}/{candidates.Count}]: { draft.Title }..."));

                var aiRes = await LocalAiInferenceService.Shared.ClassifyBookBatchWithAiAsync([profile], canonicalBranches, ct);
                if (aiRes.IsSuccess && aiRes.Value is { Count: > 0 })
                {
                    var item = aiRes.Value[0];
                    if (!string.IsNullOrWhiteSpace(item.Section))
                    {
                        var (normSec, normCat, normShelf) = NormalizeRoute(item.Section, item.Category, item.Shelf, aliasRules);
                        double hybridConf = CalculateHybridConfidence(
                            item.Confidence,
                            profile,
                            normSec,
                            normCat,
                            normShelf,
                            matchedPersonalTaxonomy: false);

                        if (hybridConf >= 0.60 && hybridConf > draft.Confidence && !string.IsNullOrWhiteSpace(normSec))
                        {
                            draft.Section = normSec;
                            draft.Category = normCat;
                            draft.Shelf = normShelf;
                            draft.Confidence = hybridConf;
                            draft.Reason = string.IsNullOrWhiteSpace(item.Reason) ? "Класифіковано Qwen2.5-Coder-1.5B" : item.Reason!;
                            draft.SourceMethod = "Qwen2.5-1.5B";
                            refinedCount++;
                            onProposalUpdated?.Invoke(draft);
                        }
                    }
                }
            }
        }
        finally
        {
            DevObservabilityEngine.Instance.PreemptBackgroundAiForUserTask(false);
        }

        return refinedCount;
    }

    /// <summary>
    /// Повний конвеєр автокласифікації списку книг (Етап 2 + Етап 3) із підтримкою Персональної таксономії та Qwen2.5-Coder-1.5B.
    /// </summary>
    public async Task<List<BookClassificationProposal>> ClassifyBooksAsync(
        IReadOnlyList<BookRecord> books,
        IReadOnlyList<TaxonomyLearningRule> learnedRules,
        IReadOnlyList<LibrarySection>? existingHierarchy = null,
        bool useLocalAiForAmbiguous = true,
        IProgress<(int Current, int Total, string StatusText)>? progress = null,
        CancellationToken ct = default)
    {
        var proposals = ClassifyBooksFast(books, learnedRules, existingHierarchy, ct: ct);
        progress?.Report((books.Count, books.Count, $"Швидкий аналіз завершено: {books.Count} книг."));

        if (useLocalAiForAmbiguous)
        {
            await RefineAmbiguousProposalsWithAiAsync(
                books,
                proposals,
                learnedRules,
                existingHierarchy,
                onProposalUpdated: null,
                progress: progress,
                ct: ct);
        }

        return proposals;
    }

    private BookClassificationProposal ClassifySingleFast(
        BookRecord book,
        BookClassificationProfile profile,
        List<TaxonomyLearningRule> routeRules,
        Dictionary<string, TaxonomyLearningRule> aliasRules)
    {
        string fileNameNoExt = Path.GetFileNameWithoutExtension(book.FilePath) ?? string.Empty;
        string combinedSearch = $"{profile.Title} {profile.Author} {profile.Series} {string.Join(' ', profile.Tags)} {profile.Description} {fileNameNoExt}"
            .ToLowerInvariant();

        // 1. Спочатку перевіряємо вивчені правила користувача (TaxonomyLearningRules)
        foreach (var rule in routeRules)
        {
            string pat = rule.Pattern.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(pat)) continue;

            bool isMatch = false;
            if (string.Equals(rule.RuleType, "AuthorRoute", StringComparison.OrdinalIgnoreCase))
            {
                isMatch = !string.IsNullOrWhiteSpace(profile.Author) &&
                          profile.Author.Contains(pat, StringComparison.OrdinalIgnoreCase);
            }
            else if (string.Equals(rule.RuleType, "SeriesRoute", StringComparison.OrdinalIgnoreCase))
            {
                isMatch = !string.IsNullOrWhiteSpace(profile.Series) &&
                          profile.Series.Contains(pat, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                isMatch = combinedSearch.Contains(pat, StringComparison.OrdinalIgnoreCase);
            }

            if (isMatch)
            {
                var (sec, cat, sh) = NormalizeRoute(rule.TargetSection, rule.TargetCategory, rule.TargetShelf, aliasRules);
                double baseConf = Math.Min(0.98, 0.78 + Math.Min(rule.HitCount, 4) * 0.05);
                double finalConf = CalculateHybridConfidence(baseConf, profile, sec, cat, sh, matchedPersonalTaxonomy: true);

                return new BookClassificationProposal
                {
                    BookId = book.Id,
                    Title = profile.Title,
                    Author = profile.Author ?? "Невідомий автор",
                    Extension = book.Extension,
                    FilePath = book.FilePath,
                    Section = sec,
                    Category = cat,
                    Shelf = sh,
                    Confidence = Math.Max(0.85, finalConf),
                    Reason = $"Персональна таксономія: '{rule.Pattern}' (вага: {rule.HitCount})",
                    SourceMethod = "TaxonomyRule"
                };
            }
        }

        // 2. Перевіряємо вбудовані доменні правила за ключовими словами (Назва + Автор + Серія + Теги + Ім'я файлу)
        string primarySearch = $"{profile.Title} {profile.Author} {profile.Series} {string.Join(' ', profile.Tags)} {fileNameNoExt}"
            .ToLowerInvariant();

        foreach (var dr in DomainRules)
        {
            int hits = 0;
            string? firstHitKeyword = null;

            foreach (var kw in dr.Keywords)
            {
                if (primarySearch.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    hits += 2;
                    firstHitKeyword ??= kw;
                }
                else if (combinedSearch.Contains(kw, StringComparison.OrdinalIgnoreCase))
                {
                    hits += 1;
                    firstHitKeyword ??= kw;
                }
            }

            if (hits > 0)
            {
                var (sec, cat, sh) = NormalizeRoute(dr.Section, dr.Category, dr.Shelf, aliasRules);
                double rawModelConf = hits >= 2 ? dr.BaseConfidence : dr.BaseConfidence - 0.12;
                double finalConf = CalculateHybridConfidence(rawModelConf, profile, sec, cat, sh, matchedPersonalTaxonomy: false);

                return new BookClassificationProposal
                {
                    BookId = book.Id,
                    Title = profile.Title,
                    Author = profile.Author ?? "Невідомий автор",
                    Extension = book.Extension,
                    FilePath = book.FilePath,
                    Section = finalConf >= 0.60 ? sec : null,
                    Category = finalConf >= 0.60 ? cat : null,
                    Shelf = finalConf >= 0.60 ? sh : null,
                    Confidence = finalConf,
                    Reason = $"Маркер теми: '{firstHitKeyword}'",
                    SourceMethod = "DomainHeuristic"
                };
            }
        }

        // 3. Якщо в назві/авторі немає прямого маркера (і назва не містить 'Unknown'), перевіряємо контекст батьківської папки
        if (!profile.Title.Contains("Unknown", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(book.FilePath))
        {
            string? dirPath = Path.GetDirectoryName(book.FilePath)?.ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(dirPath))
            {
                foreach (var dr in DomainRules)
                {
                    foreach (var kw in dr.Keywords)
                    {
                        if (kw.Length >= 4 && dirPath.Contains(kw, StringComparison.OrdinalIgnoreCase))
                        {
                            var (sec, cat, sh) = NormalizeRoute(dr.Section, dr.Category, dr.Shelf, aliasRules);
                            double finalConf = CalculateHybridConfidence(dr.BaseConfidence - 0.08, profile, sec, cat, sh, matchedPersonalTaxonomy: false);

                            return new BookClassificationProposal
                            {
                                BookId = book.Id,
                                Title = profile.Title,
                                Author = profile.Author ?? "Невідомий автор",
                                Extension = book.Extension,
                                FilePath = book.FilePath,
                                Section = finalConf >= 0.60 ? sec : null,
                                Category = finalConf >= 0.60 ? cat : null,
                                Shelf = finalConf >= 0.60 ? sh : null,
                                Confidence = finalConf,
                                Reason = $"Контекст папки: '{kw}'",
                                SourceMethod = "FolderContext"
                            };
                        }
                    }
                }
            }
        }

        // 4. Якщо книга не містить явних маркерів — повертаємо низьку впевненість для передачі в Qwen2.5-Coder-1.5B або в Нерозподілені
        return new BookClassificationProposal
        {
            BookId = book.Id,
            Title = profile.Title,
            Author = profile.Author ?? "Невідомий автор",
            Extension = book.Extension,
            FilePath = book.FilePath,
            Section = null,
            Category = null,
            Shelf = null,
            Confidence = 0.25,
            Reason = "недостатньо даних",
            SourceMethod = "Unclassified"
        };
    }

    /// <summary>
    /// Нормалізація синонімів у назвах Розділів, Категорій та Полиць.
    /// </summary>
    public (string? Section, string? Category, string? Shelf) NormalizeRoute(
        string? rawSection,
        string? rawCategory,
        string? rawShelf,
        IReadOnlyDictionary<string, TaxonomyLearningRule>? aliasRules = null)
    {
        string? sec = string.IsNullOrWhiteSpace(rawSection) ? null : rawSection.Trim();
        string? cat = string.IsNullOrWhiteSpace(rawCategory) ? null : rawCategory.Trim();
        string? sh = string.IsNullOrWhiteSpace(rawShelf) ? null : rawShelf.Trim();

        if (sec != null && aliasRules != null && aliasRules.TryGetValue(sec.ToLowerInvariant(), out var secAlias))
        {
            sec = secAlias.TargetSection;
        }

        if (cat != null)
        {
            if (aliasRules != null && aliasRules.TryGetValue(cat.ToLowerInvariant(), out var catAlias))
            {
                if (!string.IsNullOrWhiteSpace(catAlias.TargetSection))
                    sec = catAlias.TargetSection;
                cat = string.IsNullOrWhiteSpace(catAlias.TargetCategory) ? cat : catAlias.TargetCategory;
            }
            else if (BuiltInCategoryAliases.TryGetValue(cat, out string? mappedCat))
            {
                cat = mappedCat;
            }
        }

        if (sh != null)
        {
            if (aliasRules != null && aliasRules.TryGetValue(sh.ToLowerInvariant(), out var shAlias))
            {
                if (!string.IsNullOrWhiteSpace(shAlias.TargetSection))
                    sec = shAlias.TargetSection;
                if (!string.IsNullOrWhiteSpace(shAlias.TargetCategory))
                    cat = shAlias.TargetCategory;
                sh = string.IsNullOrWhiteSpace(shAlias.TargetShelf) ? sh : shAlias.TargetShelf;
            }
            else if (BuiltInShelfAliases.TryGetValue(sh, out string? mappedShelf))
            {
                sh = mappedShelf;
            }
        }

        return (sec, cat, sh);
    }

    /// <summary>
    /// Комбінований розрахунок впевненості (Confidence 0.00..1.00).
    /// </summary>
    public double CalculateHybridConfidence(
        double rawConfidence,
        BookClassificationProfile profile,
        string? section,
        string? category,
        string? shelf,
        bool matchedPersonalTaxonomy)
    {
        if (string.IsNullOrWhiteSpace(section))
            return Math.Clamp(rawConfidence, 0.0, 0.45);

        double metaScore = 0.35;
        if (!string.IsNullOrWhiteSpace(profile.Title) && profile.Title.Length >= 4)
            metaScore += 0.25;
        if (!string.IsNullOrWhiteSpace(profile.Author))
            metaScore += 0.20;
        if (!string.IsNullOrWhiteSpace(profile.Description) || profile.Tags.Count > 0 || !string.IsNullOrWhiteSpace(profile.Publisher))
            metaScore += 0.20;

        double taxonomyScore = matchedPersonalTaxonomy ? 1.0 : 0.65;
        if (!string.IsNullOrWhiteSpace(category) && !string.IsNullOrWhiteSpace(shelf))
            taxonomyScore = Math.Min(1.0, taxonomyScore + 0.15);

        double combined = 0.50 * Math.Clamp(rawConfidence, 0.0, 1.0) +
                          0.25 * Math.Clamp(metaScore, 0.0, 1.0) +
                          0.25 * Math.Clamp(taxonomyScore, 0.0, 1.0);

        if (matchedPersonalTaxonomy)
            combined = Math.Max(combined, 0.88);

        return Math.Round(Math.Clamp(combined, 0.05, 0.99), 2);
    }

    /// <summary>
    /// Побудова ієрархічного Staging-дерева (Етап 4) із накопичених пропозицій.
    /// </summary>
    public ObservableCollection<StagingTreeNode> BuildStagingTree(IReadOnlyList<BookClassificationProposal> proposals)
    {
        var roots = new ObservableCollection<StagingTreeNode>();

        var assigned = proposals.Where(p => p.Tier != ConfidenceTier.Unassigned && !string.IsNullOrWhiteSpace(p.Section)).ToList();
        var unassigned = proposals.Where(p => p.Tier == ConfidenceTier.Unassigned || string.IsNullOrWhiteSpace(p.Section)).ToList();

        foreach (var secGroup in assigned.GroupBy(p => p.Section!.Trim(), StringComparer.OrdinalIgnoreCase)
                                         .OrderByDescending(g => g.Count())
                                         .ThenBy(g => g.Key))
        {
            var secNode = new StagingTreeNode
            {
                Level = StagingNodeLevel.Section,
                Name = secGroup.First().Section!.Trim(),
                BooksCount = secGroup.Count(),
                HighConfidenceCount = secGroup.Count(p => p.Tier == ConfidenceTier.High),
                NeedsReviewCount = secGroup.Count(p => p.Tier == ConfidenceTier.NeedsReview),
                IsExpanded = true
            };

            foreach (var catGroup in secGroup.GroupBy(p => string.IsNullOrWhiteSpace(p.Category) ? "Загальне" : p.Category!.Trim(), StringComparer.OrdinalIgnoreCase)
                                             .OrderByDescending(g => g.Count())
                                             .ThenBy(g => g.Key))
            {
                string catName = catGroup.First().Category?.Trim() ?? "Загальне";
                foreach (var item in catGroup)
                {
                    if (string.IsNullOrWhiteSpace(item.Category))
                        item.Category = catName;
                }

                var catNode = new StagingTreeNode
                {
                    Level = StagingNodeLevel.Category,
                    Name = catName,
                    Parent = secNode,
                    BooksCount = catGroup.Count(),
                    HighConfidenceCount = catGroup.Count(p => p.Tier == ConfidenceTier.High),
                    NeedsReviewCount = catGroup.Count(p => p.Tier == ConfidenceTier.NeedsReview),
                    IsExpanded = true
                };

                var withShelves = catGroup.Where(p => !string.IsNullOrWhiteSpace(p.Shelf)).ToList();
                var withoutShelves = catGroup.Where(p => string.IsNullOrWhiteSpace(p.Shelf)).ToList();

                if (withShelves.Count > 0)
                {
                    foreach (var shGroup in withShelves.GroupBy(p => p.Shelf!.Trim(), StringComparer.OrdinalIgnoreCase)
                                                       .OrderByDescending(g => g.Count())
                                                       .ThenBy(g => g.Key))
                    {
                        var shNode = new StagingTreeNode
                        {
                            Level = StagingNodeLevel.Shelf,
                            Name = shGroup.First().Shelf!.Trim(),
                            Parent = catNode,
                            BooksCount = shGroup.Count(),
                            HighConfidenceCount = shGroup.Count(p => p.Tier == ConfidenceTier.High),
                            NeedsReviewCount = shGroup.Count(p => p.Tier == ConfidenceTier.NeedsReview),
                            IsExpanded = true
                        };
                        catNode.Children.Add(shNode);
                    }

                    if (withoutShelves.Count > 0)
                    {
                        foreach (var p in withoutShelves) p.Shelf = "Інше";
                        var otherNode = new StagingTreeNode
                        {
                            Level = StagingNodeLevel.Shelf,
                            Name = "Інше",
                            Parent = catNode,
                            BooksCount = withoutShelves.Count,
                            HighConfidenceCount = withoutShelves.Count(p => p.Tier == ConfidenceTier.High),
                            NeedsReviewCount = withoutShelves.Count(p => p.Tier == ConfidenceTier.NeedsReview),
                            IsExpanded = true
                        };
                        catNode.Children.Add(otherNode);
                    }
                }

                secNode.Children.Add(catNode);
            }

            roots.Add(secNode);
        }

        // Завжди додаємо вузол "Нерозподілені"
        var unassignedNode = new StagingTreeNode
        {
            Level = StagingNodeLevel.RootUnassigned,
            Name = "Нерозподілені",
            BooksCount = unassigned.Count,
            HighConfidenceCount = 0,
            NeedsReviewCount = unassigned.Count,
            IsExpanded = true
        };
        roots.Add(unassignedNode);

        return roots;
    }

    /// <summary>
    /// Виділяє найінформативніший ключовий токен із назви книги для збереження правила Персональної таксономії
    /// після ручного перенесення книги користувачем.
    /// </summary>
    public string? ExtractPrimaryKeywordToken(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return null;

        var tokens = Regex.Split(title, @"[^\p{L}\p{N}#\+]+")
            .Where(t => t.Length >= 3 && !StopWords.Contains(t) && !int.TryParse(t, out _))
            .ToList();

        // Пріоритет технічним термінам латиницею (наприклад PowerShell, Windows, Flask, Docker)
        var latinToken = tokens.FirstOrDefault(t => t.Any(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z'));
        if (!string.IsNullOrWhiteSpace(latinToken))
            return latinToken.ToLowerInvariant();

        return tokens.FirstOrDefault()?.ToLowerInvariant();
    }

    private static List<string> BuildCanonicalBranchList(
        IReadOnlyList<LibrarySection>? existingHierarchy,
        IReadOnlyList<BookClassificationProposal> currentProposals)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (existingHierarchy != null)
        {
            foreach (var sec in existingHierarchy)
            {
                if (sec.Categories.Count == 0)
                {
                    set.Add(sec.Name);
                }
                else
                {
                    foreach (var cat in sec.Categories)
                    {
                        set.Add($"{sec.Name}/{cat.Name}");
                    }
                }
            }
        }

        foreach (var p in currentProposals.Where(x => x.Tier == ConfidenceTier.High && !string.IsNullOrWhiteSpace(x.Section)))
        {
            string route = string.IsNullOrWhiteSpace(p.Category) ? p.Section! : $"{p.Section}/{p.Category}";
            set.Add(route);
        }

        return set.Take(20).ToList();
    }
}
