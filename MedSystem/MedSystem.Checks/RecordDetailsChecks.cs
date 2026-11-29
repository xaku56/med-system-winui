using MedSystem.App.UI;
using MedSystem.Core.Models;
using MedSystem.Data.Repositories;

internal static class RecordDetailsChecks
{
    public static int Run()
    {
        const string name = "Предпросмотр";
        EmployeeRepository.Insert(new Employee
        {
            LastName = name, FirstName = "Сотрудник", PassportNumber = "123456", Oms = "1234567890123456",
        });
        var employeeId = EmployeeRepository.GetPage(new() { SearchText = name }).Items.Single().Id;
        var employee = RecordDetails.Load(RecordKind.Employee, employeeId);
        Require(employee?.Title == $"{name} Сотрудник"
            && Value(employee, "Номер паспорта") == "123456"
            && Value(employee, "Полис ОМС") == "1234567890123456",
            "Employee preview reads full record, including fields absent from the table");

        StudentRepository.Insert(new Student { LastName = name, FirstName = "Студент", HealthGroup = "II" });
        var studentId = StudentRepository.GetPage(new() { SearchText = name }).Items.Single().Id;
        var student = RecordDetails.Load(RecordKind.Student, studentId);
        Require(student?.Title == $"{name} Студент" && Value(student, "Группа здоровья") == "II"
            && Value(student, "Адрес проживания") == "—", "Student preview shows saved and empty fields");

        MedicineRepository.Insert(new Medicine { Name = name, Dosage = "100 мг", Quantity = 7 });
        var medicineId = MedicineRepository.GetPage(new() { SearchText = name }).Items.Single().Id;
        var medicine = RecordDetails.Load(RecordKind.Medicine, medicineId);
        Require(medicine?.Title == name && Value(medicine, "Дозировка") == "100 мг"
            && Value(medicine, "Количество") == "7", "Medicine preview retains dosage and quantity");

        var number = AppealRepository.GetNextNumber();
        AppealRepository.Insert(new Appeal
        {
            Number = number, CreatedAt = "02.01.2000", CreatedTime = "09:10", Sender = name,
            StudentId = studentId, Pulse = 80, ActionsRecommendations = "Рекомендация",
        });
        var appealId = AppealRepository.GetByDay(new DateOnly(2000, 1, 2)).Single(a => a.Number == number).Id;
        var appeal = RecordDetails.Load(RecordKind.Appeal, appealId);
        Require(appeal?.Title == $"Обращение № {number}" && Value(appeal, "Дата и время обращения") == "02.01.2000 09:10"
            && Value(appeal, "Показатели") == "Пульс 80" && Value(appeal, "Действия и рекомендации") == "Рекомендация",
            "Appeal preview includes date, time, vital signs and recommendations");

        EmployeeRepository.MoveToTrash(employeeId);
        Require(RecordDetails.Load(RecordKind.Employee, employeeId) == null,
            "Deleted records cannot be opened in the preview or employee card");
        return 5;
    }

    private static string Value(RecordDetails details, string label) =>
        details.Fields.Single(field => field.Label == label).DisplayValue;

    private static void Require(bool condition, string scenario)
    {
        if (!condition)
            throw new InvalidOperationException(scenario);
    }
}
