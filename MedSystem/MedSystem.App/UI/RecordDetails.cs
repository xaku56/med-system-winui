using MedSystem.Data.Repositories;

namespace MedSystem.App.UI;

internal enum RecordKind { Employee, Student, Medicine, Appeal }

internal enum RecordFieldKey
{
    Name, BirthDate, Affiliation, Oms, Address, PassportSeries, PassportNumber, PassportIssuedBy,
    PassportIssueDate, PassportDepartmentCode, Sanminimum, MedicalExam, Fluorography, Group, HealthGroup,
    Dispensary, Dosage, Quantity, ExpirationDate, Number, AppealDateTime, Sender, ParentPhone,
    AppealGroup, Complaints, Vitals, Diagnosis, Recommendations, Ambulance,
}

public sealed record RecordField(string Label, string Value)
{
    public string DisplayValue => string.IsNullOrWhiteSpace(Value) ? "—" : Value;
    internal RecordFieldKey? EditField { get; init; }
}

internal sealed record RecordDetails(string Title, RecordFieldKey TitleField, RecordField[] Fields)
{
    public static RecordDetails? Load(RecordKind kind, long id) => kind switch
    {
        RecordKind.Employee when EmployeeRepository.GetById(id) is { } employee => new(employee.FullName, RecordFieldKey.Name,
        [
            new("Дата рождения", employee.BirthDate) { EditField = RecordFieldKey.BirthDate },
            new("Принадлежность", employee.Affiliation) { EditField = RecordFieldKey.Affiliation },
            new("Полис ОМС", employee.Oms) { EditField = RecordFieldKey.Oms },
            new("Адрес проживания", employee.Address) { EditField = RecordFieldKey.Address },
            new("Серия паспорта", employee.PassportSeries) { EditField = RecordFieldKey.PassportSeries },
            new("Номер паспорта", employee.PassportNumber) { EditField = RecordFieldKey.PassportNumber },
            new("Кем выдан паспорт", employee.PassportIssuedBy) { EditField = RecordFieldKey.PassportIssuedBy },
            new("Дата выдачи паспорта", employee.PassportIssueDate) { EditField = RecordFieldKey.PassportIssueDate },
            new("Код подразделения", employee.PassportDepartmentCode) { EditField = RecordFieldKey.PassportDepartmentCode },
            new("Санминимум", employee.SanminimumDate) { EditField = RecordFieldKey.Sanminimum },
            new("Медосмотр", employee.MedicalExamDate) { EditField = RecordFieldKey.MedicalExam },
            new("Флюорография", employee.FluorographyDate) { EditField = RecordFieldKey.Fluorography },
            new("Причина архивации", employee.ArchiveReason),
        ]),
        RecordKind.Student when StudentRepository.GetById(id) is { } student => new(student.FullName, RecordFieldKey.Name,
        [
            new("Группа", student.GroupName) { EditField = RecordFieldKey.Group },
            new("Дата рождения", student.BirthDate) { EditField = RecordFieldKey.BirthDate },
            new("Полис ОМС", student.Oms) { EditField = RecordFieldKey.Oms },
            new("Группа здоровья", student.HealthGroup) { EditField = RecordFieldKey.HealthGroup },
            new("Адрес проживания", student.Address) { EditField = RecordFieldKey.Address },
            new("Медосмотр", student.MedicalExamDate) { EditField = RecordFieldKey.MedicalExam },
            new("Флюорография", student.FluorographyDate) { EditField = RecordFieldKey.Fluorography },
            new("Диспансерный учёт", student.DispensaryDisplay) { EditField = RecordFieldKey.Dispensary },
            new("В архиве", student.IsArchived ? "Да" : "Нет"),
            new("Причина архивации", student.ArchiveReason),
        ]),
        RecordKind.Medicine when MedicineRepository.GetById(id) is { } medicine => new(medicine.Name, RecordFieldKey.Name,
        [
            new("Дозировка", medicine.Dosage) { EditField = RecordFieldKey.Dosage },
            new("Количество", medicine.Quantity.ToString()) { EditField = RecordFieldKey.Quantity },
            new("Срок годности", medicine.ExpirationDate) { EditField = RecordFieldKey.ExpirationDate },
        ]),
        RecordKind.Appeal when AppealRepository.GetById(id) is { } appeal => new($"Обращение № {appeal.Number}", RecordFieldKey.Number,
        [
            new("Дата и время обращения", appeal.DateTimeDisplay) { EditField = RecordFieldKey.AppealDateTime },
            new("Отправитель", appeal.Sender) { EditField = RecordFieldKey.Sender },
            new("Дата рождения", appeal.BirthDate) { EditField = RecordFieldKey.BirthDate },
            new("Телефон родителя", appeal.ParentPhone) { EditField = RecordFieldKey.ParentPhone },
            new("Группа / принадлежность", appeal.GroupName) { EditField = RecordFieldKey.AppealGroup },
            new("Жалобы", appeal.Complaints) { EditField = RecordFieldKey.Complaints },
            new("Показатели", appeal.VitalsSummary) { EditField = RecordFieldKey.Vitals },
            new("Диагноз", appeal.Diagnosis) { EditField = RecordFieldKey.Diagnosis },
            new("Действия и рекомендации", appeal.ActionsRecommendations) { EditField = RecordFieldKey.Recommendations },
            new("Вызов скорой помощи", appeal.AmbulanceCalled ? "Да" : "Нет") { EditField = RecordFieldKey.Ambulance },
        ]),
        _ => null,
    };
}
