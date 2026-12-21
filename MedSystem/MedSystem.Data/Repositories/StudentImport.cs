using System.ComponentModel;
using MedSystem.Core;
using MedSystem.Core.Models;
using MedSystem.Core.Validation;
using Microsoft.Data.Sqlite;

namespace MedSystem.Data.Repositories;

public sealed class StudentImportRow : INotifyPropertyChanged
{
    public StudentImportRow(Student student, int number, string inactiveReason = "")
    {
        Student = student;
        Number = number;
        InactiveReason = inactiveReason;
        if (inactiveReason.Length > 0)
            ExcludedByUser = true;
    }

    public Student Student { get; }
    public int Number { get; }
    public string InactiveReason { get; }
    public string DisplayName => $"{Number}. {Student.FullName}";
    public string Title => string.IsNullOrWhiteSpace(Student.GroupName)
        ? DisplayName
        : $"{DisplayName} · {Student.GroupName}";
    public bool Included { get; internal set; }
    public string Status { get; internal set; } = "";
    public string Error { get; internal set; } = "";
    public bool HasMatch => Match != null;
    public bool HasError => Error.Length > 0;
    public bool IsEligibleForBulkInclude => InactiveReason.Length == 0 && !HasMatch && !HasError;
    internal bool ExcludedByUser { get; set; }
    internal string? Consent { get; set; }
    internal string? Match { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
}

public sealed class StudentImport
{
    private sealed record Identity(string Name, string Group, string Birth, string Oms)
    {
        public static Identity Of(Student student, string group) => new(
            Key(student.FullName),
            StudentDocxReader.NormalizeGroupKey(group),
            Key(student.BirthDate),
            Key(student.Oms));
        private static string Key(string value) => StudentDocxReader.Normalize(value).ToUpperInvariant();
    }

    private sealed record Match(string Id, string Description);

    // Совпадение по ФИО+группе полезно даже если в файле нет ни даты рождения, ни ОМС.
    // Остальные два ключа ловят совпадения и между группами, включая архив и корзину.
    private sealed class MatchIndex
    {
        private readonly Dictionary<(string Name, string Group), List<Match>> _byGroup = new();
        private readonly Dictionary<(string Name, string Birth), List<Match>> _byBirth = new();
        private readonly Dictionary<string, List<Match>> _byOms = new();

        public void Add(Identity person, Match match, bool matchGroup = true)
        {
            if (matchGroup && person.Name.Length > 0) Add(_byGroup, (person.Name, person.Group), match);
            if (person.Name.Length > 0 && person.Birth.Length > 0) Add(_byBirth, (person.Name, person.Birth), match);
            if (person.Oms.Length > 0) Add(_byOms, person.Oms, match);
        }

        public IEnumerable<Match> Find(Identity person) =>
            (_byGroup.GetValueOrDefault((person.Name, person.Group)) ?? [])
            .Concat(_byBirth.GetValueOrDefault((person.Name, person.Birth)) ?? [])
            .Concat(_byOms.GetValueOrDefault(person.Oms) ?? []);

        private static void Add<TKey>(Dictionary<TKey, List<Match>> index, TKey key, Match match) where TKey : notnull
        {
            if (!index.TryGetValue(key, out var matches))
                index[key] = matches = [];
            matches.Add(match);
        }
    }

    private MatchIndex _existing;
    public IReadOnlyList<StudentImportRow> Rows { get; }
    public string GroupName { get; set; }
    public bool IsMultiGroup { get; }
    public IReadOnlyList<string> IgnoredColumns { get; }
    public int SelectedGroupCount => Rows
        .Where(r => r.Included)
        .Select(r => StudentDocxReader.NormalizeGroupKey(GetRowGroup(r)))
        .Where(k => k.Length > 0)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Count();
    public bool CanSave =>
        Rows.Any(r => r.Included) &&
        Rows.All(r => !r.Included || (r.Error.Length == 0 && IsValidGroupName(GetRowGroup(r))));

    public StudentImport(StudentRoster roster)
    {
        GroupName = roster.GroupName;
        IgnoredColumns = roster.IgnoredColumns;
        var distinctGroups = roster.Students
            .Select(s => StudentDocxReader.NormalizeGroupKey(s.GroupName))
            .Where(k => k.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        IsMultiGroup = distinctGroups > 1;
        var orderedStudents = IsMultiGroup
            ? roster.Students
                .OrderBy(s => StudentDocxReader.NormalizeGroupKey(s.GroupName), StringComparer.OrdinalIgnoreCase)
                .ToList()
            : roster.Students;
        Rows = orderedStudents.Select((s, i) =>
        {
            var reason = roster.InactiveReasons != null && roster.InactiveReasons.TryGetValue(s, out var r) ? r : "";
            return new StudentImportRow(s, i + 1, reason);
        }).ToList();
        using var conn = Db.Open();
        _existing = LoadMatches(conn);
        Refresh();
    }

    public string GetRowGroup(StudentImportRow row) =>
        IsMultiGroup
            ? (!string.IsNullOrWhiteSpace(row.Student.GroupName) ? row.Student.GroupName : GroupName)
            : (!string.IsNullOrWhiteSpace(GroupName) ? GroupName : row.Student.GroupName);

    public void Include(StudentImportRow row, bool include)
    {
        row.ExcludedByUser = !include;
        row.Consent = include ? row.Match : null;
        Refresh();
    }

    public void IncludeMany(IEnumerable<StudentImportRow> rows, bool include)
    {
        foreach (var row in rows)
        {
            if (!include)
            {
                row.ExcludedByUser = true;
                row.Consent = null;
            }
            else if (row.InactiveReason.Length == 0 && row.Error.Length == 0)
            {
                // Без Consent совпадения с БД и дубликаты внутри файла останутся снятыми после Refresh().
                row.ExcludedByUser = false;
            }
        }
        Refresh();
    }

    public void Refresh()
    {
        var pending = new MatchIndex();
        foreach (var row in Rows)
        {
            var targetGroup = GetRowGroup(row);
            var person = Identity.Of(row.Student, targetGroup);
            var matches = _existing.Find(person).Concat(pending.Find(person)).DistinctBy(m => m.Id).ToList();
            // Подтверждение действует только для этой личности и этого точного набора совпадений.
            var signature = matches.Count == 0 ? null : string.Join('\u001f',
                new[] { person.Name, person.Group, person.Birth, person.Oms }
                    .Concat(matches.Select(m => m.Id).Order(StringComparer.Ordinal)));
            if (row.Consent != signature) row.Consent = null;
            row.Match = signature;
            row.Included = !row.ExcludedByUser && (signature == null || row.Consent == signature);

            var errors = Validators.ValidateStudent(row.Student);
            if (IsMultiGroup && !IsValidGroupName(targetGroup))
                errors.Add("Укажите группу (до 64 символов).");
            row.Error = string.Join(" ", errors);

            var matchStatus = matches.Count > 0
                ? "Совпадение: " + string.Join(", ", matches.Select(m => m.Description).Take(3))
                : "";
            row.Status = string.Join(" · ",
                new[] { row.InactiveReason, matchStatus, row.Error }.Where(s => s.Length > 0));
            if (row.Included)
                pending.Add(person, new Match($"row-{row.Number}", $"строка {row.Number} в этом файле"));
            row.Changed();
        }
    }

    public int Save()
    {
        var selected = Rows.Where(r => r.Included).ToList();
        using var conn = Db.Open();
        using var transaction = conn.BeginTransaction(deferred: false);
        _existing = LoadMatches(conn);
        Refresh();
        if (!selected.SequenceEqual(Rows.Where(r => r.Included)))
            throw new InvalidOperationException("Список совпадений изменился. Проверьте отмеченные строки и подтвердите импорт ещё раз.");
        if (!CanSave)
            throw new InvalidOperationException("Укажите итоговую группу, отметьте студентов и исправьте ошибки в выбранных строках.");

        var resolvedGroups = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in selected)
        {
            var groupName = StudentDocxReader.FormatGroupName(GetRowGroup(row));
            var groupKey = StudentDocxReader.NormalizeGroupKey(groupName);
            if (!resolvedGroups.TryGetValue(groupKey, out var groupId))
            {
                groupId = ResolveGroup(conn, groupName);
                resolvedGroups[groupKey] = groupId;
            }
            row.Student.GroupId = groupId;
            StudentRepository.Insert(conn, row.Student);
        }
        transaction.Commit();
        return selected.Count;
    }

    private static bool IsValidGroupName(string value) =>
        StudentDocxReader.Normalize(value).Length is > 0 and <= 64;

    private static MatchIndex LoadMatches(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT s.id, s.last_name, s.first_name, s.middle_name, s.birth_date, s.oms,
                   COALESCE(g.name, ''), s.archived_at, s.deleted_at, g.archived_at, g.deleted_at
            FROM students s LEFT JOIN groups g ON g.id = s.group_id
            """;
        using var reader = cmd.ExecuteReader();
        var result = new MatchIndex();
        while (reader.Read())
        {
            var person = new Student
            {
                LastName = reader.GetString(1), FirstName = reader.GetString(2), MiddleName = reader.GetString(3),
                BirthDate = reader.GetString(4), Oms = reader.GetString(5),
            };
            var group = reader.GetString(6);
            var status = !reader.IsDBNull(8) ? "в корзине" : !reader.IsDBNull(7) ? "в архиве" : "в базе";
            var details = new[] { person.FullName, group, person.BirthDate, status };
            result.Add(Identity.Of(person, group), new Match($"db-{reader.GetInt64(0)}",
                string.Join(", ", details.Where(d => d.Length > 0))), matchGroup: reader.IsDBNull(9) && reader.IsDBNull(10));
        }
        return result;
    }

    private static long ResolveGroup(SqliteConnection conn, string name)
    {
        var targetKey = StudentDocxReader.NormalizeGroupKey(name);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name FROM groups WHERE archived_at IS NULL AND deleted_at IS NULL ORDER BY id";
        var matches = new List<(long Id, string Name)>();
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                var existing = reader.GetString(1);
                if (string.Equals(StudentDocxReader.NormalizeGroupKey(existing), targetKey, StringComparison.OrdinalIgnoreCase))
                    matches.Add((reader.GetInt64(0), existing));
            }
        }
        if (matches.Count > 0)
        {
            var exactNormalized = matches
                .Where(g => string.Equals(StudentDocxReader.Normalize(g.Name), name, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var candidates = exactNormalized.Count > 0 ? exactNormalized : matches;
            var exact = candidates.Where(g => g.Name == name).ToList();
            if (exact.Count == 1)
                return exact[0].Id;
            if (candidates.Count != 1)
                throw new InvalidOperationException($"Найдено несколько похожих названий для группы «{name}». Укажите точное название группы.");
            return candidates[0].Id;
        }
        cmd.CommandText = "INSERT INTO groups (name) VALUES ($name) RETURNING id";
        cmd.Parameters.AddWithValue("$name", name);
        return (long)cmd.ExecuteScalar()!;
    }
}
