using System.Text.RegularExpressions;
using MedSystem.Core.Models;

namespace MedSystem.Core;

internal sealed record DocxCellInfo(
    string Text,
    string VisibleText,
    bool IsStruckThrough,
    bool IsColored,
    bool IsHighlighted,
    bool HasNumbering);

/// <summary>
/// Правила разбора списков студентов из документов колледжа:
/// заголовки групп, колонки таблиц, очистка ФИО, нетабличные списки, даты и статусы выбытия.
/// </summary>
internal static class StudentRosterRules
{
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

    internal static readonly Regex LeadingNumberRegex = new(
        @"^\s*\d+\s*[.)]\s*",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ParentheticalRegex = new(
        @"\s*\([^)]*\)\s*",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Хвосты служебных пометок прямо в табличной ячейке ФИО:
    // «*», «11 кл.», «бюдж», «ком», «перевод на бюджет 27.11.24», «пр. 268/у ...».
    private static readonly Regex TableNameTailRegex = new(
        @"\s+(?:(?:9|11)\s*кл\.?|бюдж(?:ет)?\.?|бюд|ком|коммерц\w*|перев(?:од)?\.?\s+на\s+бюдж\w*|пр\.?\s*№?\s*\d+)(?=$|[\s.,;(]).*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex DismissalMarkerRegex = new(
        @"(?:^|[\s.,;(])(?:отч(?:ислен\w*)?\.?|перев(?:од)?\.?\s*(?:в|на)\b|перв\.?\s*в\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // «Академ...», «Акад.отпуск», «В ак отп», «АО», но НЕ «из акад.отп» / «Выход из акад отп».
    private static readonly Regex AcademicLeaveRegex = new(
        @"(?<!из\s)(?:^|[\s.,;(])(?:академ\w*|акад\.?\s*отп\w*|ак\.?\s*отп\w*|ао)(?:$|[\s.,;/)0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ReturnFromAcademicLeaveRegex = new(
        @"(?:выход\s+из|из)\s+(?:академ\w*|акад\.?\s*отп\w*|ак\.?\s*отп\w*|ао)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Перевод в другую группу: «в 21 мкд», «В 23гдк 337/у», «в гр 21 тд».
    private static readonly Regex TransferOutSuffixRegex = new(
        @"(?:^|[\s.,;(])в\s+(?:гр\.?\s*)?\d+\s*[а-яё]{1,5}\b",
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

    public static string? GroupHeading(string text)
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

    public static bool IsTableFooterNote(string text) =>
        text.StartsWith("Приказ ", StringComparison.OrdinalIgnoreCase) ||
        text.StartsWith("Всего", StringComparison.OrdinalIgnoreCase) ||
        text.StartsWith("Итого", StringComparison.OrdinalIgnoreCase);

    public static string CleanTableFullName(string text)
    {
        var cleaned = LeadingNumberRegex.Replace(text, "");
        cleaned = ParentheticalRegex.Replace(cleaned, " ");
        cleaned = cleaned.Replace('*', ' ');
        cleaned = Normalize(cleaned);
        cleaned = TableNameTailRegex.Replace(cleaned, "");
        return Normalize(cleaned);
    }

    public static string DetectTableInactiveReason(
        DocxCellInfo? fullCell,
        bool hasRowNumber,
        string noteText,
        string enrollmentText,
        string dismissalText)
    {
        if (IsAcademicLeave(dismissalText) || IsAcademicLeave(noteText))
            return "Академотпуск";

        if (dismissalText.Length > 0)
            return "Выбыл / отчислен";

        if (fullCell?.IsStruckThrough == true)
            return "Выбыл / отчислен";

        if (DismissalMarkerRegex.IsMatch(noteText))
            return "Выбыл / отчислен";

        if (TransferOutSuffixRegex.IsMatch(enrollmentText) || TransferOutSuffixRegex.IsMatch(noteText))
            return "Выбыл / отчислен";

        if ((fullCell?.IsColored == true || fullCell?.IsHighlighted == true) && !hasRowNumber)
            return "Выбыл / отчислен";

        return "";
    }

    public static bool TryParseListStudent(
        DocxCellInfo info,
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

        if (IsAcademicLeave(notePart))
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

    public static string NormalizeDate(string value)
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

    public static string HeaderField(string text)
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

            // Устаревший формат импорта (отдельные колонки ФИО и мед. данные — оставлено для обратной совместимости).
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

    public static string AuxHeaderField(string text)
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

    private static bool IsAcademicLeave(string text) =>
        text.Length > 0
        && !ReturnFromAcademicLeaveRegex.IsMatch(text)
        && AcademicLeaveRegex.IsMatch(text);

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
}
