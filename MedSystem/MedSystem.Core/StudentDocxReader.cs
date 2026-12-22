using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using MedSystem.Core.Models;

namespace MedSystem.Core;

public sealed record StudentRoster(
    string GroupName,
    List<Student> Students,
    List<string> IgnoredColumns,
    Dictionary<Student, string>? InactiveReasons = null);

/// <summary>
/// Чтение списков студентов из Word (.docx): разбор структуры word/document.xml
/// (абзацы, таблицы, gridSpan/gridBefore, зачёркивание, цвет и выделение текста).
/// Правила разбора текста и статусов вынесены в <see cref="StudentRosterRules"/>.
/// </summary>
public static class StudentDocxReader
{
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
                if (StudentRosterRules.GroupHeading(info.Text) is { } heading)
                {
                    currentGroup = heading;
                    inListSection = false;
                    continue;
                }
                if (currentGroup.Length > 0 && StudentRosterRules.TryParseListStudent(info, currentGroup, inListSection, out var listStudent, out var listInactive))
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
                    if (StudentRosterRules.GroupHeading(nonEmpty[0].Text) is { } heading)
                    {
                        currentGroup = heading;
                        continue;
                    }
                    if (StudentRosterRules.IsTableFooterNote(nonEmpty[0].Text))
                        continue;
                }

                var header = cells.Select(c => (c.Key, Field: StudentRosterRules.HeaderField(c.Value.Text), Meta: StudentRosterRules.AuxHeaderField(c.Value.Text))).ToArray();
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

                DocxCellInfo? GetCell(string field) => columns.TryGetValue(field, out var index) && cells.TryGetValue(index, out var cell)
                    ? cell : null;
                string Get(string field) => GetCell(field)?.Text ?? "";

                var fullCell = GetCell("full");
                var fullRaw = fullCell is null
                    ? ""
                    : StudentRosterRules.CleanTableFullName(fullCell.IsStruckThrough ? fullCell.Text : fullCell.VisibleText);
                var full = fullRaw.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);

                var student = new Student
                {
                    // Устаревший формат импорта (отдельные колонки ФИО и мед. данные) — оставлено для обратной совместимости.
                    LastName = Get("last"),
                    FirstName = Get("first"),
                    MiddleName = Get("middle"),
                    BirthDate = StudentRosterRules.NormalizeDate(Get("birth")),
                    Address = Get("address"),
                    Oms = Get("oms"),
                    MedicalExamDate = StudentRosterRules.NormalizeDate(Get("exam")),
                    FluorographyDate = StudentRosterRules.NormalizeDate(Get("fluoro")),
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
                var inactiveReason = StudentRosterRules.DetectTableInactiveReason(fullCell, hasRowNumber, noteText, enrollmentText, dismissalText);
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

    public static string Normalize(string value) => StudentRosterRules.Normalize(value);

    /// <summary>Приводит стандартный шифр группы к единому стилю колледжа: «11 ПП», «12 ГДК», «11 Г».</summary>
    public static string FormatGroupName(string value) => StudentRosterRules.FormatGroupName(value);

    public static string NormalizeGroupKey(string value) => StudentRosterRules.NormalizeGroupKey(value);

    private static Dictionary<int, DocxCellInfo> Cells(XElement row, XNamespace w)
    {
        var index = (int?)row.Element(w + "trPr")?.Element(w + "gridBefore")?.Attribute(w + "val") ?? 0;
        var cells = new Dictionary<int, DocxCellInfo>();
        foreach (var cell in row.Elements(w + "tc"))
        {
            cells[index] = ReadCellInfo(cell, w);
            var span = (int?)cell.Element(w + "tcPr")?.Element(w + "gridSpan")?.Attribute(w + "val") ?? 1;
            index = checked(index + Math.Max(1, span));
        }
        return cells;
    }

    private static DocxCellInfo ReadCellInfo(XElement element, XNamespace w)
    {
        var cellShaded = IsCellShaded(element, w);
        var paragraphs = element.DescendantsAndSelf(w + "p").ToList();
        var fullParts = new List<string>(paragraphs.Count);
        var visibleParts = new List<string>(paragraphs.Count);
        int textRuns = 0;
        int struckRuns = 0;
        int highlightedRuns = 0;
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
                var runHighlighted = IsRunHighlighted(rPr, w);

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
                    if (runHighlighted) highlightedRuns++;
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
        var isHighlighted = cellShaded || (textRuns > 0 && highlightedRuns == textRuns);
        var hasNumbering = hasXmlNumbering || StudentRosterRules.LeadingNumberRegex.IsMatch(text);
        return new DocxCellInfo(text, visibleText.Length > 0 ? visibleText : text, isStruckThrough, isColored, isHighlighted, hasNumbering);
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

    private static bool IsRunHighlighted(XElement? rPr, XNamespace w)
    {
        var val = (string?)rPr?.Element(w + "highlight")?.Attribute(w + "val");
        return !string.IsNullOrWhiteSpace(val) && !val.Equals("none", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCellShaded(XElement element, XNamespace w)
    {
        var fill = (string?)element.Element(w + "tcPr")?.Element(w + "shd")?.Attribute(w + "fill");
        if (string.IsNullOrWhiteSpace(fill) ||
            fill.Equals("auto", StringComparison.OrdinalIgnoreCase) ||
            fill.Equals("FFFFFF", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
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
}
