using MedSystem.Core;
using MedSystem.Core.Models;
using MedSystem.Core.Validation;
using MedSystem.Data.Repositories;

internal static class QuickEditChecks
{
    public static int Run()
    {
        const string name = "Быстраяправка";
        const string date = "05.04.2026";

        EmployeeRepository.Insert(new Employee
        {
            LastName = name, FirstName = "Сотрудник", PassportNumber = "123456",
        });
        var employeeId = EmployeeRepository.GetPage(new() { SearchText = name }).Items.Single().Id;
        Require(EmployeeRepository.UpdateCheckupDates(employeeId, date, "06.04.2026", date)
            && EmployeeRepository.GetById(employeeId) is
            {
                SanminimumDate: date, MedicalExamDate: "06.04.2026", FluorographyDate: date,
                PassportNumber: "123456",
            }, "Updating employee dates keeps passport data");

        StudentRepository.Insert(new Student
        {
            LastName = name,
            FirstName = "Студент",
            HealthGroup = "II",
            IsOnDispensaryRegister = true,
            Observations = [new() { Specialty = "Врач", IcdCode = "A00", Diagnosis = "Проверка" }],
        });
        var studentId = StudentRepository.GetPage(new() { SearchText = name }).Items.Single().Id;
        Require(StudentRepository.UpdateCheckupDates(studentId, date, "")
            && StudentRepository.GetById(studentId) is
            {
                MedicalExamDate: date, FluorographyDate: "", HealthGroup: "II", Observations: [{ IcdCode: "A00" }],
            }, "Updating student dates keeps health group and dispensary observations");

        MedicineRepository.Insert(new Medicine { Name = name, Dosage = "100 мг", Quantity = 7 });
        var medicineId = MedicineRepository.GetPage(new() { SearchText = name }).Items.Single().Id;
        Require(MedicineRepository.UpdateStock(medicineId, 0, date)
            && MedicineRepository.GetById(medicineId) is { Quantity: 0, ExpirationDate: date, Dosage: "100 мг" },
            "Updating stock accepts zero and keeps the existing dosage");

        var number = AppealRepository.GetNextNumber();
        AppealRepository.Insert(new Appeal
        {
            Number = number, CreatedAt = date, Sender = name, StudentId = studentId, Pulse = 80, Diagnosis = "A00",
        });
        var appeal = AppealRepository.GetByDay(new DateOnly(2026, 4, 5)).Single(a => a.Number == number);
        Require(AppealRepository.UpdateNotes(appeal.Id, "Жалобы уточнены", "Рекомендация")
            && AppealRepository.GetById(appeal.Id) is
            {
                Complaints: "Жалобы уточнены", ActionsRecommendations: "Рекомендация", Pulse: 80, Diagnosis: "A00",
            } updated && updated.StudentId == studentId,
            "Updating notes keeps diagnosis, vital signs and student association");

        EmployeeRepository.MoveToTrash(employeeId);
        StudentRepository.MoveToTrash(studentId);
        MedicineRepository.MoveToTrash(medicineId);
        AppealRepository.MoveToTrash(appeal.Id);
        Require(!EmployeeRepository.UpdateCheckupDates(employeeId, "", "", "")
            && !StudentRepository.UpdateCheckupDates(studentId, "", "")
            && !MedicineRepository.UpdateStock(medicineId, 2, date)
            && !AppealRepository.UpdateNotes(appeal.Id, "Жалоба", ""), "Quick edits cannot change deleted records");

        Require(Validators.ValidateCheckupDates("", "", "").Count == 0
            && Validators.ValidateCheckupDates("31.02.2026", "2026-04-05", "не указано").Count == 3,
            "Optional checkup dates can be cleared, but malformed dates are rejected");
        Require(Validators.ValidateMedicineStock(0, date).Count == 0
            && Validators.ValidateMedicineStock(-1, "").Count == 2,
            "Stock validation rejects negative quantity and requires expiration date");
        Require(Validators.ValidateAppealNotes("Жалоба", "").Count == 0
            && Validators.ValidateAppealNotes("", new string('а', 2001)).Count == 2
            && Validators.ValidateAppealNotes(new string('а', ComplaintTemplates.MaxLength + 1), "").Count == 1,
            "Complaint is required and both notes retain their length limits");
        return 8;
    }

    private static void Require(bool condition, string scenario)
    {
        if (!condition)
            throw new InvalidOperationException(scenario);
    }
}
