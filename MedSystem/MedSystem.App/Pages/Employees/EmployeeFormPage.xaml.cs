using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MedSystem.App.UI;
using MedSystem.Core.Models;
using MedSystem.Core.Validation;
using MedSystem.Data.Repositories;

namespace MedSystem.App.Pages
{
    /// <summary>Форма добавления/редактирования сотрудника.
    /// Параметр навигации: long id сотрудника; 0 — новый.</summary>
    public sealed partial class EmployeeFormPage : Page
    {
        private long _employeeId;
        private InlineEditRequest? _inlineEdit;

        public EmployeeFormPage()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _employeeId = e.Parameter is long id ? id : 0;

            if (_employeeId > 0)
            {
                TitleText.Text = "Редактирование сотрудника";
                var emp = EmployeeRepository.GetById(_employeeId);
                if (emp != null)
                    FillForm(emp);
            }
        }

        internal void ShowInlineEdit(InlineEditRequest request)
        {
            _inlineEdit = request;
            _employeeId = request.Id;
            var employee = EmployeeRepository.GetById(_employeeId);
            if (employee != null)
                FillForm(employee);

            InlineFieldEditor.Configure(request, this, EditorFooter, ControlsFor(request.Field));
            if (employee == null)
            {
                SaveButton.IsEnabled = false;
                request.ShowError("Сотрудник больше не доступен для редактирования.");
            }
        }

        private void FillForm(Employee e)
        {
            LastNameBox.Text = e.LastName;
            FirstNameBox.Text = e.FirstName;
            MiddleNameBox.Text = e.MiddleName;
            BirthDateBox.Text = e.BirthDate;
            AffiliationBox.SelectedIndex = e.Affiliation switch
            {
                "основной" => 1,
                "внешний" => 2,
                _ => 0,
            };
            OmsBox.Text = e.Oms;
            AddressBox.Text = e.Address;
            PassportSeriesBox.Text = e.PassportSeries;
            PassportNumberBox.Text = e.PassportNumber;
            PassportIssueDateBox.Text = e.PassportIssueDate;
            PassportDeptCodeBox.Text = e.PassportDepartmentCode;
            PassportIssuedByBox.Text = e.PassportIssuedBy;
            SanminimumBox.Text = e.SanminimumDate;
            MedicalExamBox.Text = e.MedicalExamDate;
            FluorographyBox.Text = e.FluorographyDate;
        }

        private Employee CollectForm() => new()
        {
            Id = _employeeId,
            LastName = LastNameBox.Text.Trim(),
            FirstName = FirstNameBox.Text.Trim(),
            MiddleName = MiddleNameBox.Text.Trim(),
            BirthDate = BirthDateBox.Text.Trim(),
            Affiliation = AffiliationBox.SelectedIndex switch
            {
                1 => "основной",
                2 => "внешний",
                _ => "",
            },
            Oms = OmsBox.Text.Trim(),
            Address = AddressBox.Text.Trim(),
            PassportSeries = PassportSeriesBox.Text.Trim(),
            PassportNumber = PassportNumberBox.Text.Trim(),
            PassportIssueDate = PassportIssueDateBox.Text.Trim(),
            PassportDepartmentCode = PassportDeptCodeBox.Text.Trim(),
            PassportIssuedBy = PassportIssuedByBox.Text.Trim(),
            SanminimumDate = SanminimumBox.Text.Trim(),
            MedicalExamDate = MedicalExamBox.Text.Trim(),
            FluorographyDate = FluorographyBox.Text.Trim(),
        };

        private FrameworkElement[] ControlsFor(RecordFieldKey editedField) => editedField switch
        {
            RecordFieldKey.Name => [LastNameBox, FirstNameBox, MiddleNameBox],
            RecordFieldKey.BirthDate => [BirthDateBox],
            RecordFieldKey.Affiliation => [AffiliationBox],
            RecordFieldKey.Oms => [OmsBox],
            RecordFieldKey.Address => [AddressBox],
            RecordFieldKey.PassportSeries => [PassportSeriesBox],
            RecordFieldKey.PassportNumber => [PassportNumberBox],
            RecordFieldKey.PassportIssuedBy => [PassportIssuedByBox],
            RecordFieldKey.PassportIssueDate => [PassportIssueDateBox],
            RecordFieldKey.PassportDepartmentCode => [PassportDeptCodeBox],
            RecordFieldKey.Sanminimum => [SanminimumBox],
            RecordFieldKey.MedicalExam => [MedicalExamBox],
            RecordFieldKey.Fluorography => [FluorographyBox],
            _ => throw new ArgumentOutOfRangeException(nameof(editedField)),
        };

        private static Employee ApplyFieldEdit(Employee current, Employee edited, RecordFieldKey editedField)
        {
            switch (editedField)
            {
                case RecordFieldKey.Name:
                    current.LastName = edited.LastName;
                    current.FirstName = edited.FirstName;
                    current.MiddleName = edited.MiddleName;
                    break;
                case RecordFieldKey.BirthDate: current.BirthDate = edited.BirthDate; break;
                case RecordFieldKey.Affiliation: current.Affiliation = edited.Affiliation; break;
                case RecordFieldKey.Oms: current.Oms = edited.Oms; break;
                case RecordFieldKey.Address: current.Address = edited.Address; break;
                case RecordFieldKey.PassportSeries: current.PassportSeries = edited.PassportSeries; break;
                case RecordFieldKey.PassportNumber: current.PassportNumber = edited.PassportNumber; break;
                case RecordFieldKey.PassportIssuedBy: current.PassportIssuedBy = edited.PassportIssuedBy; break;
                case RecordFieldKey.PassportIssueDate: current.PassportIssueDate = edited.PassportIssueDate; break;
                case RecordFieldKey.PassportDepartmentCode: current.PassportDepartmentCode = edited.PassportDepartmentCode; break;
                case RecordFieldKey.Sanminimum: current.SanminimumDate = edited.SanminimumDate; break;
                case RecordFieldKey.MedicalExam: current.MedicalExamDate = edited.MedicalExamDate; break;
                case RecordFieldKey.Fluorography: current.FluorographyDate = edited.FluorographyDate; break;
            }
            return current;
        }

        private async void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            var employee = CollectForm();
            var inlineEdit = _inlineEdit;
            var editedField = inlineEdit?.Field;

            if (inlineEdit != null)
                inlineEdit.IsSaving = true;
            SaveButton.IsEnabled = false;
            try
            {
                if (editedField is { } selected)
                {
                    var current = await Task.Run(() => EmployeeRepository.GetById(_employeeId));
                    if (current == null)
                        throw new InvalidOperationException("Сотрудник больше не доступен для редактирования.");
                    employee = ApplyFieldEdit(current, employee, selected);
                }

                var errors = editedField switch
                {
                    RecordFieldKey.Sanminimum => Validators.ValidateCheckupDates("", "", employee.SanminimumDate),
                    RecordFieldKey.MedicalExam => Validators.ValidateCheckupDates(employee.MedicalExamDate, ""),
                    RecordFieldKey.Fluorography => Validators.ValidateCheckupDates("", employee.FluorographyDate),
                    _ => Validators.ValidateEmployee(employee),
                };
                if (errors.Count > 0)
                {
                    if (_inlineEdit is { } request)
                        request.ShowErrors(errors);
                    else
                        await Dialogs.ErrorsAsync(this, errors);
                    return;
                }

                if (editedField is null or RecordFieldKey.Name or RecordFieldKey.BirthDate or RecordFieldKey.Oms
                    or RecordFieldKey.PassportSeries or RecordFieldKey.PassportNumber)
                {
                    var duplicates = await Task.Run(() => EmployeeRepository.FindDuplicates(employee));
                    if (duplicates.Count > 0)
                    {
                        var confirmed = _inlineEdit is { } request
                            ? request.ConfirmDuplicates(duplicates)
                            : await Dialogs.ConfirmDuplicatesAsync(this, duplicates, "Сохранить сотрудника всё равно?");
                        if (!confirmed)
                            return;
                    }
                }

                await Task.Run(() =>
                {
                    if (editedField is RecordFieldKey.Sanminimum or RecordFieldKey.MedicalExam or RecordFieldKey.Fluorography)
                    {
                        if (!EmployeeRepository.UpdateCheckupDates(_employeeId, employee.SanminimumDate,
                                employee.MedicalExamDate, employee.FluorographyDate))
                            throw new InvalidOperationException("Сотрудник больше не доступен для редактирования.");
                    }
                    else if (_employeeId > 0)
                        EmployeeRepository.Update(employee);
                    else
                        EmployeeRepository.Insert(employee);
                });
            }
            catch (Exception ex)
            {
                var error = $"Ошибка базы данных: {ex.Message}";
                if (_inlineEdit is { } request)
                    request.ShowError(error);
                else
                    await Dialogs.ErrorsAsync(this, new[] { error });
                return;
            }
            finally
            {
                SaveButton.IsEnabled = true;
                if (inlineEdit != null)
                    inlineEdit.IsSaving = false;
            }

            CompleteEdit(true);
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            if (_inlineEdit == null || SaveButton.IsEnabled)
                CompleteEdit(false);
        }

        private void CompleteEdit(bool saved)
        {
            if (_inlineEdit is { } request)
                request.Complete(saved);
            else if (Frame.CanGoBack)
                Frame.GoBack();
        }
    }
}
