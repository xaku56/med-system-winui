using Microsoft.Data.Sqlite;

namespace MedSystem.Data;

public enum BackupKind
{
    Quick,
    Automatic,
    BeforeOperation,
    BeforeRestore,
    BeforeUpgrade,
    Other,
}

public sealed record BackupEntry(
    string FullPath,
    string FileName,
    BackupKind Kind,
    string KindLabel,
    DateTime CreatedAtLocal,
    long SizeBytes);

/// <summary>Создание и восстановление согласованных копий SQLite-базы.</summary>
public static class BackupService
{
    private const int AutomaticBackupLimit = 10;
    private const int QuickBackupLimit = 12;
    private const int OperationBackupLimit = 10;

    private static readonly TimeSpan AutomaticBackupInterval = TimeSpan.FromDays(1);
    public static readonly TimeSpan QuickBackupInterval = TimeSpan.FromMinutes(15);

    private static readonly object BackupSync = new();
    private static DbStamp? _lastQuickBackupStamp;

    private readonly record struct DbStamp(
        string DbPath,
        DateTime DbWriteUtc,
        long DbLength,
        DateTime WalWriteUtc,
        long WalLength);

    public static string BackupDirectory => Path.Combine(
        Path.GetDirectoryName(Db.DbPath) ?? AppContext.BaseDirectory,
        "Backups");

    /// <summary>
    /// Фиксирует текущее состояние файлов БД как базовое для частых копий,
    /// чтобы первый тик таймера после запуска не делал дубликат без реальных правок.
    /// </summary>
    public static void CaptureQuickBackupBaseline()
    {
        lock (BackupSync)
        {
            _lastQuickBackupStamp = File.Exists(Db.DbPath) ? GetDbStamp() : null;
        }
    }

    /// <summary>
    /// Создаёт автоматическую суточную копию, если предыдущая старше суток.
    /// Возвращает путь новой копии либо null, если копия пока не требуется.
    /// </summary>
    public static string? CreateAutomaticBackupIfDue()
    {
        lock (BackupSync)
        {
            if (!File.Exists(Db.DbPath))
                return null;

            Directory.CreateDirectory(BackupDirectory);
            var latest = Directory.EnumerateFiles(BackupDirectory, "med_system_auto_*.db")
                .Select(path => new FileInfo(path))
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .FirstOrDefault();

            if (latest != null && DateTime.UtcNow - latest.LastWriteTimeUtc < AutomaticBackupInterval)
                return null;

            var destination = Path.Combine(
                BackupDirectory,
                $"med_system_auto_{DateTime.Now:yyyyMMdd_HHmmss}.db");
            CreateBackupCore(destination);
            DeleteOldBackups("med_system_auto_*.db", AutomaticBackupLimit);
            _lastQuickBackupStamp = GetDbStamp();
            return destination;
        }
    }

    /// <summary>
    /// Создаёт частую точку отката, если с момента предыдущего снимка БД менялась
    /// и прошёл минимальный интервал. Проверка состояния файлов занимает доли миллисекунды.
    /// </summary>
    public static string? CreateQuickBackupIfChanged(TimeSpan? minInterval = null)
    {
        lock (BackupSync)
        {
            if (!File.Exists(Db.DbPath))
                return null;

            var stamp = GetDbStamp();
            if (_lastQuickBackupStamp is { } previous && previous == stamp)
                return null;

            Directory.CreateDirectory(BackupDirectory);
            var interval = minInterval ?? QuickBackupInterval;
            if (interval > TimeSpan.Zero)
            {
                var latest = Directory.EnumerateFiles(BackupDirectory, "med_system_quick_*.db")
                    .Select(path => new FileInfo(path))
                    .OrderByDescending(file => file.LastWriteTimeUtc)
                    .FirstOrDefault();
                if (latest != null && DateTime.UtcNow - latest.LastWriteTimeUtc < interval)
                    return null;
            }

            var destination = Path.Combine(
                BackupDirectory,
                $"med_system_quick_{DateTime.Now:yyyyMMdd_HHmmss_fff}.db");
            CreateBackupCore(destination);
            DeleteOldBackups("med_system_quick_*.db", QuickBackupLimit);
            _lastQuickBackupStamp = GetDbStamp();
            return destination;
        }
    }

    /// <summary>
    /// Создаёт точку отката перед массовой операцией (импорт, заказ лекарств, очистка корзины и т.д.).
    /// </summary>
    public static string? CreateOperationBackup(string operationTag)
    {
        lock (BackupSync)
        {
            if (!File.Exists(Db.DbPath))
                return null;

            var safeTag = SanitizeTag(operationTag);
            Directory.CreateDirectory(BackupDirectory);
            var destination = Path.Combine(
                BackupDirectory,
                $"med_system_before_op_{safeTag}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.db");
            CreateBackupCore(destination);
            DeleteOldBackups("med_system_before_op_*.db", OperationBackupLimit);
            _lastQuickBackupStamp = GetDbStamp();
            return destination;
        }
    }

    public static string CreateManualBackup(string destinationPath)
    {
        lock (BackupSync)
        {
            return CreateBackupCore(destinationPath);
        }
    }

    /// <summary>
    /// Копия перед обновлением схемы. Проверяется только целостность SQLite:
    /// у очень старых баз может не быть части служебных таблиц.
    /// </summary>
    public static string CreateUpgradeBackup(string destinationPath)
    {
        lock (BackupSync)
        {
            return CreateBackupCore(destinationPath, requireCompleteSchema: false);
        }
    }

    public static string? GetLatestBackupPath()
    {
        if (!Directory.Exists(BackupDirectory))
            return null;

        return Directory.EnumerateFiles(BackupDirectory, "*.db")
            .Select(path => new FileInfo(path))
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .FirstOrDefault()?.FullName;
    }

    /// <summary>Возвращает список внутренних точек восстановления от новых к старым.</summary>
    public static IReadOnlyList<BackupEntry> GetAvailableBackups()
    {
        if (!Directory.Exists(BackupDirectory))
            return [];

        return Directory.EnumerateFiles(BackupDirectory, "*.db")
            .Select(path => new FileInfo(path))
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .Select(file =>
            {
                var (kind, label) = ClassifyBackup(file.Name);
                return new BackupEntry(
                    file.FullName,
                    file.Name,
                    kind,
                    label,
                    file.LastWriteTime,
                    file.Length);
            })
            .ToList();
    }

    /// <summary>
    /// Проверяет копию, сохраняет текущую базу и заменяет её выбранной копией.
    /// После вызова приложение следует перезапустить.
    /// </summary>
    public static string RestoreBackup(string backupPath)
    {
        lock (BackupSync)
        {
            ValidateBackup(backupPath);

            Directory.CreateDirectory(BackupDirectory);
            var safetyBackup = Path.Combine(
                BackupDirectory,
                $"med_system_before_restore_{DateTime.Now:yyyyMMdd_HHmmss}.db");
            CreateBackupCore(safetyBackup);

            using var source = OpenReadOnly(backupPath);
            using var destination = Db.Open();
            source.BackupDatabase(destination);
            _lastQuickBackupStamp = GetDbStamp();
            return safetyBackup;
        }
    }

    public static void ValidateBackup(string path) => ValidateBackup(path, requireCompleteSchema: true);

    private static void ValidateBackup(string path, bool requireCompleteSchema)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("Файл резервной копии не найден.", path);

        using var conn = OpenReadOnly(path);

        using (var check = conn.CreateCommand())
        {
            check.CommandText = "PRAGMA quick_check";
            if (!string.Equals(check.ExecuteScalar()?.ToString(), "ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("SQLite сообщает о повреждении выбранной базы данных.");
        }

        if (!requireCompleteSchema)
            return;

        string[] requiredTables =
        [
            "employees", "students", "groups", "medicines",
            "appeals", "icd_codes", "system_info",
        ];

        using var tables = conn.CreateCommand();
        tables.CommandText = $"""
            SELECT COUNT(*)
            FROM sqlite_master
            WHERE type = 'table'
              AND name IN ({string.Join(", ", requiredTables.Select((_, i) => $"$table{i}"))})
            """;
        for (var i = 0; i < requiredTables.Length; i++)
            tables.Parameters.AddWithValue($"$table{i}", requiredTables[i]);

        if (Convert.ToInt32(tables.ExecuteScalar()) != requiredTables.Length)
            throw new InvalidDataException("Выбранный файл не является полной базой MedSystem.");
    }

    private static string CreateBackupCore(string destinationPath, bool requireCompleteSchema = true)
    {
        var fullDestination = Path.GetFullPath(destinationPath);
        if (string.Equals(Path.GetFullPath(Db.DbPath), fullDestination, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Нельзя сохранить резервную копию поверх рабочей базы.");

        var directory = Path.GetDirectoryName(fullDestination)
            ?? throw new InvalidOperationException("Не удалось определить папку резервной копии.");
        Directory.CreateDirectory(directory);

        var temporaryPath = Path.Combine(directory, $".{Path.GetFileName(fullDestination)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var source = Db.Open())
            using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = temporaryPath,
                Pooling = false,
            }.ToString()))
            {
                destination.Open();
                source.BackupDatabase(destination);
            }

            ValidateBackup(temporaryPath, requireCompleteSchema);
            File.Move(temporaryPath, fullDestination, overwrite: true);
            return fullDestination;
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static DbStamp GetDbStamp()
    {
        var fullPath = Path.GetFullPath(Db.DbPath);
        var dbInfo = new FileInfo(fullPath);
        var walInfo = new FileInfo(fullPath + "-wal");
        return new DbStamp(
            fullPath,
            dbInfo.Exists ? dbInfo.LastWriteTimeUtc : DateTime.MinValue,
            dbInfo.Exists ? dbInfo.Length : 0,
            walInfo.Exists ? walInfo.LastWriteTimeUtc : DateTime.MinValue,
            walInfo.Exists ? walInfo.Length : 0);
    }

    private static (BackupKind Kind, string Label) ClassifyBackup(string fileName)
    {
        if (fileName.StartsWith("med_system_quick_", StringComparison.OrdinalIgnoreCase))
            return (BackupKind.Quick, "Быстрая");
        if (fileName.StartsWith("med_system_auto_", StringComparison.OrdinalIgnoreCase))
            return (BackupKind.Automatic, "Суточная");
        if (fileName.StartsWith("med_system_before_op_import_students_", StringComparison.OrdinalIgnoreCase))
            return (BackupKind.BeforeOperation, "Перед импортом студентов");
        if (fileName.StartsWith("med_system_before_op_import_icd_", StringComparison.OrdinalIgnoreCase))
            return (BackupKind.BeforeOperation, "Перед импортом МКБ");
        if (fileName.StartsWith("med_system_before_op_order_medicines_", StringComparison.OrdinalIgnoreCase))
            return (BackupKind.BeforeOperation, "Перед заказом лекарств");
        if (fileName.StartsWith("med_system_before_op_empty_trash_", StringComparison.OrdinalIgnoreCase))
            return (BackupKind.BeforeOperation, "Перед очисткой корзины");
        if (fileName.StartsWith("med_system_before_op_group_rollover_", StringComparison.OrdinalIgnoreCase))
            return (BackupKind.BeforeOperation, "Перед переводом групп");
        if (fileName.StartsWith("med_system_before_op_", StringComparison.OrdinalIgnoreCase))
            return (BackupKind.BeforeOperation, "Перед операцией");
        if (fileName.StartsWith("med_system_before_restore_", StringComparison.OrdinalIgnoreCase))
            return (BackupKind.BeforeRestore, "Перед восстановлением");
        if (fileName.StartsWith("med_system_before_upgrade_", StringComparison.OrdinalIgnoreCase))
            return (BackupKind.BeforeUpgrade, "Перед обновлением схемы");
        return (BackupKind.Other, "Копия");
    }

    private static string SanitizeTag(string tag)
    {
        var chars = tag.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_').ToArray();
        return chars.Length > 0 ? new string(chars) : "operation";
    }

    private static SqliteConnection OpenReadOnly(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(path),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }

    private static void DeleteOldBackups(string searchPattern, int limit)
    {
        foreach (var file in Directory.EnumerateFiles(BackupDirectory, searchPattern)
                     .Select(path => new FileInfo(path))
                     .OrderByDescending(file => file.LastWriteTimeUtc)
                     .Skip(limit))
        {
            file.Delete();
        }
    }
}
