using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AITrans.Services;

/// <summary>
/// Bulgarian names of Heroes of Might and Magic III heroes, used to translate map texts consistently.
/// Built-in names cover Shadow of Death (classic and campaign heroes) and the HotA Cove; the user can edit
/// or extend them in <c>homm3-heroes.json</c> next to the settings (created on first use).
/// Names missing from the glossary are transliterated by rules.
/// </summary>
public sealed class HommHeroGlossary
{
    public const string FileName = "homm3-heroes.json";

    private static readonly Dictionary<string, string> BuiltIn = new(StringComparer.OrdinalIgnoreCase)
    {
        // Castle
        ["Orrin"] = "Орин", ["Valeska"] = "Валеска", ["Edric"] = "Едрик", ["Sylvia"] = "Силвия",
        ["Lord Haart"] = "Лорд Хаарт", ["Sorsha"] = "Сорша", ["Christian"] = "Кристиан", ["Tyris"] = "Тирис",
        ["Rion"] = "Рион", ["Adela"] = "Адела", ["Cuthbert"] = "Кътбърт", ["Adelaide"] = "Аделейд",
        ["Ingham"] = "Ингам", ["Sanya"] = "Саня", ["Loynis"] = "Лойнис", ["Caitlin"] = "Кейтлин",
        ["Catherine"] = "Катрин", ["Roland"] = "Роланд", ["Sir Mullich"] = "Сър Мълик",
        // Rampart
        ["Mephala"] = "Мефала", ["Ufretin"] = "Уфретин", ["Jenova"] = "Дженова", ["Ryland"] = "Райланд",
        ["Thorgrim"] = "Торгрим", ["Ivor"] = "Ивор", ["Clancy"] = "Кланси", ["Kyrre"] = "Кире",
        ["Coronius"] = "Корониус", ["Uland"] = "Уланд", ["Elleshar"] = "Елешар", ["Gem"] = "Джем",
        ["Malcom"] = "Малком", ["Melodia"] = "Мелодия", ["Alagar"] = "Алагар", ["Aeris"] = "Аерис",
        ["Gelu"] = "Гелу",
        // Tower
        ["Piquedram"] = "Пикедрам", ["Thane"] = "Тейн", ["Josephine"] = "Жозефин", ["Neela"] = "Нийла",
        ["Torosar"] = "Торосар", ["Fafner"] = "Фафнер", ["Rissa"] = "Риса", ["Iona"] = "Йона",
        ["Astral"] = "Астрал", ["Halon"] = "Халон", ["Serena"] = "Серена", ["Daremyth"] = "Даремит",
        ["Theodorus"] = "Теодорус", ["Solmyr"] = "Солмир", ["Cyra"] = "Сайра", ["Aine"] = "Айне",
        ["Dracon"] = "Дракон",
        // Inferno
        ["Fiona"] = "Фиона", ["Rashka"] = "Рашка", ["Marius"] = "Мариус", ["Ignatius"] = "Игнатиус",
        ["Octavia"] = "Октавия", ["Calh"] = "Кал", ["Pyre"] = "Пайр", ["Nymus"] = "Нимус",
        ["Ayden"] = "Айдън", ["Xyron"] = "Ксирон", ["Axsis"] = "Аксис", ["Olema"] = "Олема",
        ["Calid"] = "Калид", ["Ash"] = "Аш", ["Zydar"] = "Зидар", ["Xarfax"] = "Ксарфакс",
        ["Xeron"] = "Ксерон",
        // Necropolis
        ["Straker"] = "Стрейкър", ["Vokial"] = "Вокиал", ["Moandor"] = "Моандор", ["Charna"] = "Чарна",
        ["Tamika"] = "Тамика", ["Isra"] = "Исра", ["Clavius"] = "Клавиус", ["Galthran"] = "Галтран",
        ["Septienna"] = "Септиена", ["Aislinn"] = "Ейслин", ["Sandro"] = "Сандро", ["Nimbus"] = "Нимбус",
        ["Thant"] = "Тант", ["Xsi"] = "Кси", ["Vidomina"] = "Видомина", ["Nagash"] = "Нагаш",
        ["Haart Lich"] = "Хаарт Лич",
        // Dungeon
        ["Lorelei"] = "Лорелай", ["Arlach"] = "Арлах", ["Dace"] = "Дейс", ["Ajit"] = "Аджит",
        ["Damacon"] = "Дамакон", ["Gunnar"] = "Гунар", ["Synca"] = "Синка", ["Shakti"] = "Шакти",
        ["Alamar"] = "Аламар", ["Jaegar"] = "Джегар", ["Malekith"] = "Малекит", ["Jeddite"] = "Джедит",
        ["Geon"] = "Геон", ["Deemer"] = "Диймър", ["Sephinroth"] = "Сефинрот", ["Darkstorn"] = "Дарксторн",
        ["Mutare"] = "Мутаре", ["Mutare Drake"] = "Мутаре Дрейк",
        // Stronghold
        ["Yog"] = "Йог", ["Gurnisson"] = "Гърнисон", ["Jabarkas"] = "Джабаркас", ["Shiva"] = "Шива",
        ["Gretchin"] = "Гретчин", ["Krellion"] = "Крелион", ["Crag Hack"] = "Краг Хак", ["Tyraxor"] = "Тираксор",
        ["Gird"] = "Гирд", ["Vey"] = "Вей", ["Dessa"] = "Деса", ["Terek"] = "Терек",
        ["Zubin"] = "Зубин", ["Gundula"] = "Гундула", ["Oris"] = "Орис", ["Saurug"] = "Сауруг",
        ["Kilgor"] = "Килгор", ["Boragus"] = "Борагус",
        // Fortress
        ["Bron"] = "Брон", ["Drakon"] = "Дракон", ["Wystan"] = "Уистан", ["Tazar"] = "Тазар",
        ["Alkin"] = "Алкин", ["Korbac"] = "Корбак", ["Gerwulf"] = "Гервулф", ["Broghild"] = "Брогхилд",
        ["Mirlanda"] = "Мирланда", ["Rosic"] = "Розик", ["Voy"] = "Вой", ["Verdish"] = "Вердиш",
        ["Merist"] = "Мерист", ["Styg"] = "Стиг", ["Andra"] = "Андра", ["Tiva"] = "Тива",
        ["Adrienne"] = "Адриен",
        // Conflux
        ["Pasis"] = "Пасис", ["Thunar"] = "Тунар", ["Ignissa"] = "Игниса", ["Lacus"] = "Лакус",
        ["Monere"] = "Монере", ["Erdamon"] = "Ердамон", ["Fiur"] = "Фиур", ["Kalt"] = "Калт",
        ["Luna"] = "Луна", ["Brissa"] = "Бриса", ["Ciele"] = "Сиеле", ["Labetha"] = "Лабета",
        ["Inteus"] = "Интеус", ["Aenain"] = "Аенаин", ["Gelare"] = "Геларе", ["Grindan"] = "Гриндан",
        // Cove (HotA)
        ["Corkes"] = "Коркес", ["Jeremy"] = "Джереми", ["Illor"] = "Илор", ["Derek"] = "Дерек",
        ["Leena"] = "Лийна", ["Anabel"] = "Анабел", ["Cassiopeia"] = "Касиопея", ["Miriam"] = "Мириам",
        ["Casmetra"] = "Касметра", ["Eovacius"] = "Еовациус", ["Spint"] = "Спинт", ["Andal"] = "Андал",
        ["Manfred"] = "Манфред", ["Zilare"] = "Зиларе", ["Astra"] = "Астра", ["Dargem"] = "Даргем",
        ["Bidley"] = "Бидли", ["Tark"] = "Тарк", ["Elmore"] = "Елмор", ["Beatrice"] = "Беатрис",
    };

    private readonly Dictionary<string, string> _names;

    private HommHeroGlossary(Dictionary<string, string> names) => _names = names;

    /// <summary>Path of the user-editable glossary (next to settings.json).</summary>
    public static string UserFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AITrans", FileName);

    /// <summary>Built-in names overridden by the user's file; writes the file with the built-in names if missing.</summary>
    public static HommHeroGlossary Load()
    {
        var names = new Dictionary<string, string>(BuiltIn, StringComparer.OrdinalIgnoreCase);
        try
        {
            var path = UserFilePath;
            if (File.Exists(path))
            {
                var user = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
                if (user != null)
                    foreach (var (k, v) in user)
                        if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                            names[k.Trim()] = v.Trim();
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var sorted = BuiltIn.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(p => p.Key, p => p.Value);
                File.WriteAllText(path, JsonSerializer.Serialize(sorted, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                }), new UTF8Encoding(false));
            }
        }
        catch
        {
            // No writable settings folder (Browser) or a broken user file: the built-in names still work.
        }
        return new HommHeroGlossary(names);
    }

    /// <summary>Glossary name, else each word from the glossary or transliterated. <paramref name="fromGlossary"/> tells which.</summary>
    public string Translate(string name, out bool fromGlossary)
    {
        var trimmed = name.Trim();
        if (_names.TryGetValue(trimmed, out var known))
        {
            fromGlossary = true;
            return known;
        }

        fromGlossary = false;
        var words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => _names.TryGetValue(w, out var k) ? k : Transliterate(w));
        return string.Join(' ', words);
    }

    /// <summary>Glossary entries whose English name occurs in <paramref name="text"/> (for the AI prompt).</summary>
    public IEnumerable<KeyValuePair<string, string>> FindIn(string text) =>
        _names.Where(p => ContainsWord(text, p.Key));

    private static bool ContainsWord(string text, string word)
    {
        var i = 0;
        while ((i = text.IndexOf(word, i, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var before = i == 0 || !char.IsLetter(text[i - 1]);
            var end = i + word.Length;
            var after = end >= text.Length || !char.IsLetter(text[end]);
            if (before && after) return true;
            i = end;
        }
        return false;
    }

    // Multi-letter Latin combinations first, then single letters.
    private static readonly (string Latin, string Cyrillic)[] Rules =
    [
        ("sch", "ш"), ("tch", "ч"), ("sh", "ш"), ("ch", "ч"), ("zh", "ж"), ("kh", "х"), ("th", "т"),
        ("ph", "ф"), ("ck", "к"), ("qu", "кв"), ("ee", "и"), ("oo", "у"), ("ou", "у"), ("ae", "е"), ("ea", "е"),
        ("ya", "я"), ("yu", "ю"), ("yo", "йо"), ("ye", "йе"), ("ia", "ия"), ("x", "кс"), ("j", "дж"),
        ("a", "а"), ("b", "б"), ("d", "д"), ("e", "е"), ("f", "ф"), ("g", "г"), ("h", "х"), ("i", "и"),
        ("k", "к"), ("l", "л"), ("m", "м"), ("n", "н"), ("o", "о"), ("p", "п"), ("q", "к"), ("r", "р"),
        ("s", "с"), ("t", "т"), ("u", "у"), ("v", "в"), ("w", "у"), ("y", "и"), ("z", "з"),
    ];

    /// <summary>Rule-based Latin → Bulgarian transliteration of a name ("Cauton" → "Каутон").</summary>
    public static string Transliterate(string word)
    {
        if (string.IsNullOrEmpty(word) || !word.Any(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z'))
            return word;

        var lower = word.ToLowerInvariant();
        var sb = new StringBuilder();
        var i = 0;
        while (i < lower.Length)
        {
            var c = lower[i];
            // A doubled consonant is pronounced once ("Rissa" → "Риса").
            if (i > 0 && c == lower[i - 1] && "bcdfgklmnprstz".Contains(c)) { i++; continue; }

            var rule = Rules.FirstOrDefault(r => string.CompareOrdinal(lower, i, r.Latin, 0, r.Latin.Length) == 0);
            if (rule.Latin is { Length: > 1 }) { sb.Append(rule.Cyrillic); i += rule.Latin.Length; continue; }

            // c before e/i/y sounds like s ("ck", "ch" are handled above).
            if (c == 'c') { sb.Append(i + 1 < lower.Length && "eiy".Contains(lower[i + 1]) ? 'с' : 'к'); i++; continue; }

            if (rule.Latin != null) { sb.Append(rule.Cyrillic); i += rule.Latin.Length; }
            else { sb.Append(word[i]); i++; }
        }

        var result = sb.ToString();
        return char.IsUpper(word[0]) && result.Length > 0
            ? char.ToUpperInvariant(result[0]) + result[1..]
            : result;
    }
}
