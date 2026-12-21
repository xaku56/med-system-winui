using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using MedSystem.Core.Models;

namespace MedSystem.Core;

public sealed record StudentRoster(
    string GroupName,
    List<Student> Students,
    List<string> IgnoredColumns,
    Dictionary<Student, string>? InactiveReasons = null);

public static class StudentDocxReader
{
    private sealed record CellInfo(
        string Text,
        string VisibleText,
        bool IsStruckThrough,
        bool IsColored,
        bool HasNumbering);

    private static readonly Regex StandardGroupCodeRegex = new(
        @"^(\d+)[\s\-]*([а-яёa-z]+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex GroupBeforeRegex = new(
        @"^\s*([0-9]+[а-яёa-z0-9\s\-]{0,20}?)\s*[-–—]\s*групп[аы]\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex GroupAfterRegex = new(
        @"(?:^|\s)групп[аы](?:\s*[:№]\s*|\s+(?:номер\s+)?)(.+?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SpecialtySuffixRegex = new(
        @"\s*\(\s*\d{2}\.\d{2}\.\d{2}[^)]*\)\s*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex LeadingNumberRegex = new(
        @"^\s*\d+\s*[.)]\s*",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ParentheticalRegex = new(
        @"\s*\([^)]*\)\s*",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex DismissalMarkerRegex = new(
        @"(?:^|[\s.,;(])(?:отч(?:ислен\w*)?\.?|перев(?:од)?\.?\s*(?:в|на)\b|перв\.?\s*в\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex AcademicLeaveRegex = new(
        @"(?:^|[\s.,;(])(?:академ\w*|ао)(?:$|[\s.,;/)0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex TransferOutSuffixRegex = new(
        @"(?:^|\s)в\s+\d+\s*[а-яё]{1,5}\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ListNoteStartRegex = new(
        @"(?:^|\s)(?:перев(?:од)?\.?|пер\.?|перв\.?|из\s+(?:шк|школы|\d)|отч\.?|восст\.?|бюдж\.?|бюд\b|ком\b|бюджет\b|пр\.?\s*№|пр\.\s*\d|см\.(?:им|фам)|академ\w*|\d+/у\b|в\s+\d+\s*[а-яё]{1,5}\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex DateInTextRegex = new(
        @"(?<!от\s)\b(\d{2})[.,](\d{2})[.,](\d{4})(?:\s*г\.?\s*р\.?)?\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex OrderDateTailRegex = new(
        @"(?:от\s*\d{2}\.\d{2}\.\d{2,4}|\d+/у\s*\d{2}\.\d{2}\.\d{2,4})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex NameWordRegex = new(
        @"^[А-ЯЁA-Z][а-яёa-z]+(?:-[А-ЯЁA-Zа-яёa-z]+)*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Заголовки могут разбиваться на несколько runs, абзацев и объединённых ячеек.
    // Номера колонок привязаны к сетке таблицы (gridSpan/gridBefore), чтобы объединение не сдвигало значения.
    public static StudentRoster Read(Stream source)
    {
        using var archive = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        var entry = archive.GetEntry("word/document.xml")
            ?? throw new InvalidDataException("В файле отсутствует основной документ Word.");
        const int maxSize = 16 * 1024 * 1024;
        if (entry.Length > maxSize)
            throw new InvalidDataException("Текст документа превышает 16 МБ.");
        using var xml = entry.Open();
        using var reader = XmlReader.Create(xml, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = maxSize,
        });
        var document = XDocument.Load(reader);
        var w = document.Root?.Name.Namespace ?? XNamespace.None;
        var body = document.Root?.Element(w + "body")
            ?? throw new InvalidDataException("Не удалось прочитать содержимое документа Word.");

        var students = new List<Student>();
        var groups = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inactiveReasons = new Dictionary<Student, string>(ReferenceEqualityComparer.Instance);
        string currentGroup = "";
        bool inListSection = false;

        foreach (var block in body.Elements())
        {
            if (block.Name == w + "p")
            {
                var info = ReadCellInfo(block, w);
                if (info.Text.Length == 0)
                    continue;
                if (GroupHeading(info.Text) is { } heading)
                {
                    currentGroup = heading;
                    inListSection = false;
                    continue;
                }
                if (currentGroup.Length > 0 && TryParseListStudent(info, currentGroup, inListSection, out var listStudent, out var listInactive))
                {
                    inListSection = true;
                    AddStudent(listStudent, listInactive);
                }
                continue;
            }
            if (block.Name != w + "tbl")
                continue;

            inListSection = false;
            Dictionary<string, int>? columns = null;
            int? numberCol = null;
            int? noteCol = null;
            int? enrollmentCol = null;
            int? dismissalCol = null;

            foreach (var row in block.Elements(w + "tr"))
            {
                var cells = Cells(row, w);
                var nonEmpty = cells.Values.Where(c => c.Text.Length > 0).ToList();
                if (nonEmpty.Count == 0)
                    continue;
                if (nonEmpty.Count == 1)
                {
                    if (GroupHeading(nonEmpty[0].Text) is { } heading)
                    {
                        currentGroup = heading;
                        continue;
                    }
                    if (IsTableFooterNote(nonEmpty[0].Text))
                        continue;
                }

                var header = cells.Select(c => (c.Key, Field: HeaderField(c.Value.Text), Meta: AuxHeaderField(c.Value.Text))).ToArray();
                // Основной формат — единая колонка ФИО; раздельные Фамилия/Имя сохранены для устаревшего формата.
                if (header.Any(c => c.Field == "full") ||
                    (header.Any(c => c.Field == "last") && header.Any(c => c.Field == "first")))
                {
                    columns = new();
                    numberCol = null;
                    noteCol = null;
                    enrollmentCol = null;
                    dismissalCol = null;
                    foreach (var (index, field, meta) in header)
                    {
                        if (field.Length > 0)
                            columns.TryAdd(field, index);
                        else
                        {
                            if (meta == "number") numberCol ??= index;
                            else if (meta == "note") noteCol ??= index;
                            else if (meta == "enrollment") enrollmentCol ??= index;
                            else if (meta == "dismissal") dismissalCol ??= index;

                            var raw = cells[index].Text;
                            if (raw.Length > 0 && !raw.StartsWith('№'))
                                ignored.Add(raw);
                        }
                    }
                    continue;
                }
                if (columns == null)
                    continue;

                CellInfo? GetCell(string field) => columns.TryGetValue(field, out var index) && cells.TryGetValue(index, out var cell)
                    ? cell : null;
                string Get(string field) => GetCell(field)?.Text ?? "";

                var fullCell = GetCell("full");
                var fullRaw = fullCell is null
                    ? ""
                    : CleanFullName(fullCell.IsStruckThrough ? fullCell.Text : fullCell.VisibleText);
                var full = fullRaw.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);

                var student = new Student
                {
                    // Устаревший формат импорта (отдельные колонки ФИО и мед. данные) — оставлено для обратной совместимости.
                    LastName = Get("last"),
                    FirstName = Get("first"),
                    MiddleName = Get("middle"),
                    BirthDate = NormalizeDate(Get("birth")),
                    Address = Get("address"),
                    Oms = Get("oms"),
                    MedicalExamDate = NormalizeDate(Get("exam")),
                    FluorographyDate = NormalizeDate(Get("fluoro")),
                    HealthGroup = Get("health"),
                };
                if (full.Length > 0)
                {
                    student.LastName = full[0];
                    student.FirstName = full.ElementAtOrDefault(1) ?? "";
                    student.MiddleName = full.ElementAtOrDefault(2) ?? "";
                }

                if (columns.Keys.All(key => key == "group" || (key == "full" ? fullRaw.Length == 0 : Get(key).Length == 0)))
                    continue;

                var group = FormatGroupName(Get("group"));
                student.GroupName = group.Length > 0 ? group : currentGroup;

                var numberText = numberCol.HasValue && cells.TryGetValue(numberCol.Value, out var nc) ? nc.Text : "";
                var noteText = noteCol.HasValue && cells.TryGetValue(noteCol.Value, out var ntc) ? ntc.Text : "";
                var enrollmentText = enrollmentCol.HasValue && cells.TryGetValue(enrollmentCol.Value, out var ec) ? ec.Text : "";
                var dismissalText = dismissalCol.HasValue && cells.TryGetValue(dismissalCol.Value, out var dc) ? dc.Text : "";

                var hasRowNumber = numberText.Length > 0 || (fullCell?.HasNumbering ?? false);
                var inactiveReason = DetectTableInactiveReason(fullCell, hasRowNumber, noteText, enrollmentText, dismissalText);
                AddStudent(student, inactiveReason);
            }
        }

        if (students.Count == 0)
            throw new InvalidDataException("В документе не найдена таблица с колонкой ФИО или списки студентов.");

        return new(groups.Count == 1 ? groups.Values.Single() : "", students, ignored.ToList(), inactiveReasons);

        void AddStudent(Student student, string inactiveReason)
        {
            var groupKey = NormalizeGroupKey(student.GroupName);
            if (groupKey.Length > 0)
                groups.TryAdd(groupKey, student.GroupName);
            if (inactiveReason.Length > 0)
                inactiveReasons[student] = inactiveReason;
            students.Add(student);
        }
    }

    public static string Normalize(string value) =>
        string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Приводит стандартный шифр группы к единому стилю колледжа: «11 ПП», «12 ГДК», «11 Г».</summary>
    public static string FormatGroupName(string value)
    {
        var normalized = Normalize(value);
        var match = StandardGroupCodeRegex.Match(normalized);
        return match.Success
            ? $"{match.Groups[1].Value} {match.Groups[2].Value.ToUpperInvariant()}"
            : normalized;
    }

    public static string NormalizeGroupKey(string value) =>
        string.Concat(Normalize(value).Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();

    private static Dictionary<int, CellInfo> Cells(XElement row, XNamespace w)
    {
        var index = (int?)row.Element(w + "trPr")?.Element(w + "gridBefore")?.Attribute(w + "val") ?? 0;
        var cells = new Dictionary<int, CellInfo>();
        foreach (var cell in row.Elements(w + "tc"))
        {
            cells[index] = ReadCellInfo(cell, w);
            var span = (int?)cell.Element(w + "tcPr")?.Element(w + "gridSpan")?.Attribute(w + "val") ?? 1;
            index = checked(index + Math.Max(1, span));
        }
        return cells;
    }

    private static CellInfo ReadCellInfo(XElement element, XNamespace w)
    {
        var paragraphs = element.DescendantsAndSelf(w + "p").ToList();
        var fullParts = new List<string>(paragraphs.Count);
        var visibleParts = new List<string>(paragraphs.Count);
        int textRuns = 0;
        int struckRuns = 0;
        bool isColored = false;
        bool hasXmlNumbering = false;

        foreach (var p in paragraphs)
        {
            if (p.Element(w + "pPr")?.Element(w + "numPr") != null)
                hasXmlNumbering = true;

            var pFull = new List<string>();
            var pVisible = new List<string>();

            foreach (var r in p.Elements(w + "r"))
            {
                var rPr = r.Element(w + "rPr");
                var runStruck = IsRunStruckThrough(rPr, w);
                var runColored = IsRunColored(rPr, w);

                var runText = string.Concat(r.Elements()
                    .Where(n => n.Name == w + "t" || n.Name == w + "tab" || n.Name == w + "br" || n.Name == w + "cr")
                    .Select(n => n.Name == w + "t" ? n.Value : " "));

                if (runText.Length == 0)
                    continue;

                pFull.Add(runText);
                if (!runStruck)
                    pVisible.Add(runText);

                if (!string.IsNullOrWhiteSpace(runText))
                {
                    textRuns++;
                    if (runStruck) struckRuns++;
                    if (runColored) isColored = true;
                }
            }

            if (pFull.Count > 0)
                fullParts.Add(string.Concat(pFull));
            if (pVisible.Count > 0)
                visibleParts.Add(string.Concat(pVisible));
        }

        var text = Normalize(string.Join(' ', fullParts));
        var visibleText = Normalize(string.Join(' ', visibleParts));
        var isStruckThrough = textRuns > 0 && struckRuns == textRuns;
        var hasNumbering = hasXmlNumbering || LeadingNumberRegex.IsMatch(text);
        return new CellInfo(text, visibleText.Length > 0 ? visibleText : text, isStruckThrough, isColored, hasNumbering);
    }

    private static bool IsRunStruckThrough(XElement? rPr, XNamespace w)
    {
        if (rPr == null)
            return false;
        var strike = rPr.Element(w + "strike") ?? rPr.Element(w + "dstrike");
        if (strike == null)
            return false;
        var val = (string?)strike.Attribute(w + "val");
        return val == null || (!val.Equals("0", StringComparison.OrdinalIgnoreCase) && !val.Equals("false", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsRunColored(XElement? rPr, XNamespace w)
    {
        var val = (string?)rPr?.Element(w + "color")?.Attribute(w + "val");
        if (string.IsNullOrWhiteSpace(val) || val.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return false;
        if (val.Length == 6 &&
            int.TryParse(val.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
            int.TryParse(val.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
            int.TryParse(val.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            // Чёрный и тёмно-серый шрифт считаем обычным текстом.
            return r >= 0x35 || g >= 0x35 || b >= 0x35;
        }
        return false;
    }

    private static string? GroupHeading(string text)
    {
        // Формат строительного отделения: «11г –группа 08.02.08 ...», «42 с -группа ...».
        var before = GroupBeforeRegex.Match(text);
        if (before.Success)
        {
            var code = FormatGroupName(before.Groups[1].Value.Trim(' ', '-', '–', '—', '«', '»', '"', '.'));
            if (code.Length is > 0 and <= 64)
                return code;
        }

        // Формат «Группа 11пп», «Группа 21 ГД (54.01.20)», «Список студентов группы: АБ-17».
        var after = GroupAfterRegex.Match(text);
        if (!after.Success)
            return null;
        var value = FormatGroupName(SpecialtySuffixRegex.Replace(after.Groups[1].Value, "").Trim(' ', '«', '»', '"', '.'));
        return value.Length is > 0 and <= 64 && !value.Equals("здоровья", StringComparison.OrdinalIgnoreCase) ? value : null;
    }

    private static bool IsTableFooterNote(string text) =>
        text.StartsWith("Приказ ", StringComparison.OrdinalIgnoreCase) ||
        text.StartsWith("Всего", StringComparison.OrdinalIgnoreCase) ||
        text.StartsWith("Итого", StringComparison.OrdinalIgnoreCase);

    private static string CleanFullName(string text)
    {
        var cleaned = LeadingNumberRegex.Replace(text, "");
        cleaned = ParentheticalRegex.Replace(cleaned, " ");
        return Normalize(cleaned);
    }

    private static string DetectTableInactiveReason(
        CellInfo? fullCell,
        bool hasRowNumber,
        string noteText,
        string enrollmentText,
        string dismissalText)
    {
        if (AcademicLeaveRegex.IsMatch(dismissalText) || AcademicLeaveRegex.IsMatch(noteText))
            return "Академотпуск";

        if (dismissalText.Length > 0)
            return "Выбыл / отчислен";

        if (fullCell?.IsStruckThrough == true)
            return "Выбыл / отчислен";

        if (DismissalMarkerRegex.IsMatch(noteText))
            return "Выбыл / отчислен";

        if (TransferOutSuffixRegex.IsMatch(enrollmentText))
            return "Выбыл / отчислен";

        if (fullCell?.IsColored == true && !hasRowNumber)
            return "Выбыл / отчислен";

        return "";
    }

    private static bool TryParseListStudent(
        CellInfo info,
        string currentGroup,
        bool inListSection,
        out Student student,
        out string inactiveReason)
    {
        student = null!;
        inactiveReason = "";

        var raw = info.IsStruckThrough ? info.Text : info.VisibleText;
        if (IsListHeaderMetadata(raw))
            return false;

        var withoutNumber = LeadingNumberRegex.Replace(raw, "").Trim();
        if (withoutNumber.Length == 0)
            return false;

        // Строка без номера принимается только внутри списка и если она зачёркнута или содержит приписку о движении.
        if (!info.HasNumbering)
        {
            if (!inListSection && !info.IsStruckThrough && !DismissalMarkerRegex.IsMatch(withoutNumber))
                return false;
            if (!info.IsStruckThrough && !ListNoteStartRegex.IsMatch(withoutNumber))
                return false;
        }

        // Убираем зачёркнутые вставки в скобках вроде «(Прежнее)» / «(Старая)».
        var cleaned = Normalize(ParentheticalRegex.Replace(withoutNumber, " "));

        string namePart = cleaned;
        string notePart = "";
        var noteMatch = ListNoteStartRegex.Match(cleaned);
        if (noteMatch.Success)
        {
            namePart = cleaned[..noteMatch.Index].Trim();
            notePart = cleaned[noteMatch.Index..].Trim();
        }

        var words = namePart.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var nameWords = new List<string>(3);
        int consumed = 0;
        foreach (var word in words)
        {
            if (nameWords.Count < 3 && NameWordRegex.IsMatch(word))
            {
                nameWords.Add(word);
                consumed++;
            }
            else
            {
                break;
            }
        }

        if (nameWords.Count < 2)
            return false;

        if (consumed < words.Length)
        {
            var extra = string.Join(' ', words.Skip(consumed));
            notePart = notePart.Length > 0 ? $"{extra} {notePart}" : extra;
        }

        var (address, birthDate) = ExtractAddressAndBirthFromNote(notePart);

        if (AcademicLeaveRegex.IsMatch(notePart))
            inactiveReason = "Академотпуск";
        else if (info.IsStruckThrough || DismissalMarkerRegex.IsMatch(notePart) ||
                 (!info.HasNumbering && TransferOutSuffixRegex.IsMatch(notePart)))
            inactiveReason = "Выбыл / отчислен";

        student = new Student
        {
            GroupName = currentGroup,
            LastName = nameWords[0],
            FirstName = nameWords[1],
            MiddleName = nameWords.Count > 2 ? nameWords[2] : "",
            Address = address,
            BirthDate = birthDate,
        };
        return true;
    }

    private static bool IsListHeaderMetadata(string text)
    {
        if (text.Contains(':'))
            return true;
        return text.StartsWith("Классный руководитель", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("Кол-во", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("Количество", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("Бюджет", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("Коммерция", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("Свободные места", StringComparison.OrdinalIgnoreCase) ||
               text.StartsWith("СПИСКИ ГРУПП", StringComparison.OrdinalIgnoreCase) ||
               Regex.IsMatch(text, @"^\d{2}\.\d{2}\.\d{2}\s");
    }

    private static (string Address, string BirthDate) ExtractAddressAndBirthFromNote(string note)
    {
        if (note.Length == 0)
            return ("", "");

        var dateMatches = DateInTextRegex.Matches(note);
        Match? birthMatch = null;
        for (int i = dateMatches.Count - 1; i >= 0; i--)
        {
            var candidate = dateMatches[i];
            if (int.TryParse(candidate.Groups[3].Value, out var year) && year is >= 1980 and <= 2020)
            {
                birthMatch = candidate;
                break;
            }
        }
        if (birthMatch == null)
            return ("", "");

        var birthDate = $"{birthMatch.Groups[1].Value}.{birthMatch.Groups[2].Value}.{birthMatch.Groups[3].Value}";
        var beforeBirth = note[..birthMatch.Index].Trim();
        var orderMatches = OrderDateTailRegex.Matches(beforeBirth);
        var address = orderMatches.Count > 0
            ? beforeBirth[(orderMatches[^1].Index + orderMatches[^1].Length)..].Trim(' ', ',', ';', '-')
            : "";
        return (address, birthDate);
    }

    private static string NormalizeDate(string value)
    {
        var trimmed = Normalize(value);
        if (trimmed.Length == 0)
            return "";

        // Убираем хвост «гр» / «г.р.» и заменяем запятые на точки («03,04,2008» -> «03.04.2008»).
        trimmed = Regex.Replace(trimmed, @"\s*г\.?\s*р\.?\s*$", "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var commaMatch = Regex.Match(trimmed, @"^(\d{2}),(\d{2}),(\d{4})$");
        if (commaMatch.Success)
            return $"{commaMatch.Groups[1].Value}.{commaMatch.Groups[2].Value}.{commaMatch.Groups[3].Value}";

        // Пропущенная точка между месяцем и годом («27.092010» -> «27.09.2010»).
        var missingDot = Regex.Match(trimmed, @"^(\d{2})\.?(\d{2})\.?(\d{4})$");
        if (missingDot.Success)
            return $"{missingDot.Groups[1].Value}.{missingDot.Groups[2].Value}.{missingDot.Groups[3].Value}";

        return trimmed;
    }

    private static string HeaderField(string text)
    {
        var label = Normalize(text.ToLowerInvariant().Replace("ё", "е").Replace(".", ""));
        label = Regex.Replace(label, @"\s+(?:студента|учащегося|обучающегося)\b", "");
        if (label.StartsWith("дата рожд", StringComparison.Ordinal) || label.StartsWith("датарожд", StringComparison.Ordinal))
            return "birth";

        return label switch
        {
            // Актуальный формат импорта: ФИО, прописка, дата рождения, группа.
            "фио" or "ф и о" or "фамилия имя отчество" or "фамилия, имя, отчество" => "full",
            "дата" => "birth",
            "прописка" or "адрес" or "адрес проживания" or "домашний адрес" or "место жительства" or
                "место проживания" or "адрес места жительства" or "адрес регистрации" => "address",
            "группа" or "номер группы" => "group",

            // Устаревший формат импорта (оставлено для обратной совместимости со старыми файлами).
            "фамилия" => "last",
            "имя" => "first",
            "отчество" => "middle",
            "омс" or "полис омс" or "номер полиса омс" or "номер омс" => "oms",
            "медосмотр" or "дата медосмотра" or "дата медицинского осмотра" => "exam",
            "флюорография" or "дата флюорографии" => "fluoro",
            "группа здоровья" => "health",
            _ => "",
        };
    }

    private static string AuxHeaderField(string text)
    {
        var label = Normalize(text.ToLowerInvariant().Replace("ё", "е").Replace(".", ""));
        if (label.StartsWith("№", StringComparison.Ordinal))
            return "number";
        if (label.Contains("примечан", StringComparison.Ordinal))
            return "note";
        if (label.Contains("зачислен", StringComparison.Ordinal))
            return "enrollment";
        if (label.Contains("отчислен", StringComparison.Ordinal) || label == "приказ об")
            return "dismissal";
        return "";
    }
}
