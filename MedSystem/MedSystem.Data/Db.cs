using Microsoft.Data.Sqlite;
using MedSystem.Core;

namespace MedSystem.Data;

/// <summary>
/// Единая точка подключения к базе данных.
/// Использует файл med_system.db и актуальную схему приложения.
/// </summary>
public static class Db
{
    /// <summary>
    /// Путь к файлу базы. По умолчанию — рядом с исполняемым файлом.
    /// Упакованное (MSIX) приложение должно переопределить путь на папку
    /// LocalFolder при старте — см. App.xaml.cs.
    /// </summary>
    public static string DbPath { get; set; } =
        Path.Combine(AppContext.BaseDirectory, "med_system.db");

    /// <summary>Открывает соединение с включёнными внешними ключами,
    /// ожиданием разблокировки (busy_timeout) и оптимизацией записи под WAL.</summary>
    public static SqliteConnection Open(bool pooling = true)
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            ForeignKeys = true,
            Pooling = pooling,
            DefaultTimeout = 5,
        }.ToString());
        conn.CreateFunction<string?, string?, bool>(
            "contains_ci",
            (value, query) => !string.IsNullOrEmpty(value)
                && !string.IsNullOrEmpty(query)
                && value.Contains(query, StringComparison.OrdinalIgnoreCase));
        conn.CreateFunction<string?, string?, bool>(
            "equals_ci",
            (left, right) => left is not null
                && right is not null
                && string.Equals(left, right, StringComparison.OrdinalIgnoreCase));
        conn.CreateFunction<string?, string?, string?, int>(
            "person_status",
            (sanminimum, medicalExam, fluorography) =>
            {
                var (isExpired, isExpiring) = ExpirationRules.GetPersonStatus(
                    new[] { sanminimum ?? "", medicalExam ?? "", fluorography ?? "" });
                return (isExpired ? 1 : 0) | (isExpiring ? 2 : 0);
            });
        // Студенты: санминимум не ведётся, статус по медосмотру и флюорографии.
        conn.CreateFunction<string?, string?, int>(
            "person_status",
            (medicalExam, fluorography) =>
            {
                var (isExpired, isExpiring) = ExpirationRules.GetPersonStatus(
                    new[] { medicalExam ?? "", fluorography ?? "" });
                return (isExpired ? 1 : 0) | (isExpiring ? 2 : 0);
            });
        conn.CreateFunction<string?, int>(
            "medicine_status",
            expirationDate =>
            {
                var (isExpired, isExpiring) = ExpirationRules.GetMedicineStatus(
                    expirationDate ?? "");
                return (isExpired ? 1 : 0) | (isExpiring ? 2 : 0);
            });
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000; PRAGMA synchronous = NORMAL;";
        pragma.ExecuteNonQuery();
        return conn;
    }
}
