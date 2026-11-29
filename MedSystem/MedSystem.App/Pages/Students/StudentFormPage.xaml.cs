using System;
using System.Collections.Generic;
using System.Linq;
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
    /// <summary>Форма добавления/редактирования студента.
    /// При обычной навигации параметр long задаёт ID студента; 0 — новый.</summary>
    public sealed partial class StudentFormPage : Page
    {
        private long _studentId;
        private InlineEditRequest? _inlineEdit;
        private readonly List<string> _specialties = new();
        private bool _allowEmptyRegistration;
        private List<Group> _groups = new();

        public StudentFormPage()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            InitializeForm(e.Parameter is long id ? id : 0);
        }

        internal void ShowInlineEdit(InlineEditRequest request)
        {
            _inlineEdit = request;
            if (!InitializeForm(request.Id))
                throw new InvalidOperationException("Студент больше не доступен для редактирования.");

            if (request.Field == RecordFieldKey.Dispensary)
            {
                ConvertLegacyButton.Visibility = Visibility.Collapsed;
                SpecialtyCatalogButton.Visibility = Visibility.Collapsed;
            }

            FrameworkElement[] inputs = request.Field switch
            {
                RecordFieldKey.Name => [LastNameBox, FirstNameBox, MiddleNameBox],
                RecordFieldKey.BirthDate => [BirthDateBox],
                RecordFieldKey.Group => [GroupBox],
                RecordFieldKey.Oms => [OmsBox],
                RecordFieldKey.Address => [AddressBox],
                RecordFieldKey.MedicalExam => [MedicalExamBox],
                RecordFieldKey.Fluorography => [FluorographyBox],
                RecordFieldKey.HealthGroup => [HealthGroupBox],
                RecordFieldKey.Dispensary => [DispensaryToggle, ObservationsPanel],
                _ => throw new ArgumentOutOfRangeException(nameof(request.Field)),
            };
            InlineFieldEditor.Configure(request, this, StudentFormFooter, inputs);
        }

        private bool InitializeForm(long studentId)
        {
            _studentId = studentId;

            _specialties.Clear();
            _specialties.AddRange(SpecialtyRepository.GetAll());
            _groups = GroupRepository.GetAll();
            _groups.Insert(0, new Group { Name = "Не указана" });
            var student = _studentId > 0 ? StudentRepository.GetById(_studentId) : null;
            if (_inlineEdit?.Field == RecordFieldKey.Group && student is { GroupId: > 0 }
                && !_groups.Any(group => group.Id == student.GroupId))
            {
                _groups.Add(new Group { Id = student.GroupId, Name = $"{student.GroupName} (текущая)" });
            }
            GroupBox.ItemsSource = _groups;
            GroupBox.SelectedIndex = 0;

            if (_studentId > 0)
            {
                TitleText.Text = "Редактирование студента";
                if (student != null)
                    FillForm(student);
            }

            return studentId <= 0 || student != null;
        }

        private void FillForm(Student s)
        {
            LastNameBox.Text = s.LastName;
            FirstNameBox.Text = s.FirstName;
            MiddleNameBox.Text = s.MiddleName;
            BirthDateBox.Text = s.BirthDate;
            GroupBox.SelectedValue = s.GroupId;
            OmsBox.Text = s.Oms;
            AddressBox.Text = s.Address;
            MedicalExamBox.Text = s.MedicalExamDate;
            FluorographyBox.Text = s.FluorographyDate;
            var group = HealthGroupBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
                string.Equals(item.Tag as string, s.HealthGroup, StringComparison.Ordinal));
            if (group == null)
            {
                group = new ComboBoxItem { Content = s.HealthGroup, Tag = s.HealthGroup };
                HealthGroupBox.Items.Add(group);
            }
            HealthGroupBox.SelectedItem = group;

            _allowEmptyRegistration = s.IsOnDispensaryRegister && s.Observations.Count == 0 && s.DispensaryDetails.Length == 0;
            LegacyDetailsBox.Text = s.DispensaryDetails;
            LegacyPanel.Visibility = s.DispensaryDetails.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var observation in s.Observations)
                AddObservation(observation);
            DispensaryToggle.IsOn = s.IsOnDispensaryRegister;
        }

        private void DispensaryToggle_Toggled(object sender, RoutedEventArgs e)
        {
            ObservationsPanel.Visibility = DispensaryToggle.IsOn ? Visibility.Visible : Visibility.Collapsed;
            if (DispensaryToggle.IsOn && !_allowEmptyRegistration && ObservationRows.Children.Count == 0
                && LegacyDetailsBox.Text.Length == 0)
                AddObservation(new DispensaryObservation());
        }

        private async void CompleteLegacy_Click(object sender, RoutedEventArgs e)
        {
            var diagnosis = await DiagnosisPicker.PickAsync(this);
            if (diagnosis == null) return;
            AddObservation(new DispensaryObservation
            {
                Specialty = LegacyDetailsBox.Text,
                IcdCode = diagnosis.Code,
                Diagnosis = diagnosis.Name,
            });
            LegacyDetailsBox.Text = "";
            LegacyPanel.Visibility = Visibility.Collapsed;
        }

        private void AddObservation_Click(object sender, RoutedEventArgs e) =>
            AddObservation(new DispensaryObservation());

        private void AddObservation(DispensaryObservation observation)
        {
            var editor = new ObservationEditor();
            editor.Initialize(this, _specialties, observation, compact: _inlineEdit != null);
            editor.RemoveRequested += (_, _) => ObservationRows.Children.Remove(editor);
            ObservationRows.Children.Add(editor);
        }

        private async void EditCatalog_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await SpecialtyCatalog.ShowAsync(this);
                var updated = SpecialtyRepository.GetAll();
                _specialties.Clear();
                _specialties.AddRange(updated);
            }
            catch (Exception ex)
            {
                await Dialogs.MessageAsync(this, "Не удалось открыть каталог", ex.Message);
            }
        }

        private Student CollectForm() => new()
        {
            Id = _studentId,
            GroupId = GroupBox.SelectedValue is long gid ? gid : 0,
            LastName = LastNameBox.Text.Trim(),
            FirstName = FirstNameBox.Text.Trim(),
            MiddleName = MiddleNameBox.Text.Trim(),
            BirthDate = BirthDateBox.Text.Trim(),
            Oms = OmsBox.Text.Trim(),
            Address = AddressBox.Text.Trim(),
            MedicalExamDate = MedicalExamBox.Text.Trim(),
            FluorographyDate = FluorographyBox.Text.Trim(),
            HealthGroup = (HealthGroupBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "",
            IsOnDispensaryRegister = DispensaryToggle.IsOn,
            DispensaryDetails = DispensaryToggle.IsOn ? LegacyDetailsBox.Text : "",
            Observations = DispensaryToggle.IsOn
                ? ObservationRows.Children.OfType<ObservationEditor>().Select(editor => editor.Collect()).ToList()
                : new(),
        };

        private List<string> ValidateStudentForm(Student student)
        {
            var errors = Validators.ValidateStudent(student);
            if (student.IsOnDispensaryRegister && student.Observations.Count == 0 && !_allowEmptyRegistration
                && student.DispensaryDetails.Length == 0)
                errors.Add("Добавьте наблюдение со специальностью врача и диагнозом по МКБ.");
            return errors;
        }

        private async void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            if (_inlineEdit is { } request)
            {
                await SaveInlineAsync(request);
                return;
            }

            var student = CollectForm();
            var errors = ValidateStudentForm(student);
            if (errors.Count > 0)
            {
                await Dialogs.ErrorsAsync(this, errors);
                return;
            }

            SaveButton.IsEnabled = false;
            try
            {
                var duplicates = await Task.Run(() => StudentRepository.FindDuplicates(student));
                if (duplicates.Count > 0 && !await Dialogs.ConfirmDuplicatesAsync(this, duplicates, "Сохранить студента всё равно?"))
                    return;

                await Task.Run(() =>
                {
                    if (_studentId > 0)
                        StudentRepository.Update(student);
                    else
                        StudentRepository.Insert(student);
                });
            }
            catch (Exception ex)
            {
                await Dialogs.ErrorsAsync(this, new[] { $"Ошибка базы данных: {ex.Message}" });
                return;
            }
            finally
            {
                SaveButton.IsEnabled = true;
            }

            if (Frame.CanGoBack)
                Frame.GoBack();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            if (_inlineEdit is { } request)
                request.Complete(false);
            else if (Frame.CanGoBack)
                Frame.GoBack();
        }

        private async Task SaveInlineAsync(InlineEditRequest request)
        {
            request.IsSaving = true;
            SaveButton.IsEnabled = CancelButton.IsEnabled = false;
            var saved = false;
            try
            {
                var student = await Task.Run(() => StudentRepository.GetById(request.Id));
                if (student == null)
                {
                    request.ShowError("Студент больше не доступен для редактирования.");
                    return;
                }

                var field = request.Field;
                var updateCheckup = field is RecordFieldKey.MedicalExam or RecordFieldKey.Fluorography;
                ApplyInlineField(student, field);
                var errors = updateCheckup
                    ? Validators.ValidateCheckupDates(field == RecordFieldKey.MedicalExam ? student.MedicalExamDate : "",
                        field == RecordFieldKey.Fluorography ? student.FluorographyDate : "")
                    : ValidateStudentForm(student);
                if (errors.Count > 0)
                {
                    request.ShowErrors(errors);
                    return;
                }

                if (field is RecordFieldKey.Name or RecordFieldKey.BirthDate or RecordFieldKey.Oms)
                {
                    var duplicates = await Task.Run(() => StudentRepository.FindDuplicates(student));
                    if (duplicates.Count > 0 && !request.ConfirmDuplicates(duplicates))
                        return;
                }

                await Task.Run(() =>
                {
                    if (!updateCheckup)
                        StudentRepository.Update(student, updateDispensary: field == RecordFieldKey.Dispensary);
                    else if (!StudentRepository.UpdateCheckupDates(student.Id, student.MedicalExamDate, student.FluorographyDate))
                        throw new InvalidOperationException("Студент больше не доступен для редактирования.");
                });
                saved = true;
            }
            catch (Exception ex)
            {
                request.ShowError($"Ошибка базы данных: {ex.Message}");
            }
            finally
            {
                SaveButton.IsEnabled = CancelButton.IsEnabled = true;
                request.IsSaving = false;
            }

            if (saved)
                request.Complete(true);
        }

        private void ApplyInlineField(Student student, RecordFieldKey field)
        {
            switch (field)
            {
                case RecordFieldKey.Name:
                    student.LastName = LastNameBox.Text.Trim();
                    student.FirstName = FirstNameBox.Text.Trim();
                    student.MiddleName = MiddleNameBox.Text.Trim();
                    break;
                case RecordFieldKey.BirthDate:
                    student.BirthDate = BirthDateBox.Text.Trim();
                    break;
                case RecordFieldKey.Group:
                    student.GroupId = GroupBox.SelectedValue is long id ? id : 0;
                    break;
                case RecordFieldKey.Oms:
                    student.Oms = OmsBox.Text.Trim();
                    break;
                case RecordFieldKey.Address:
                    student.Address = AddressBox.Text.Trim();
                    break;
                case RecordFieldKey.MedicalExam:
                    student.MedicalExamDate = MedicalExamBox.Text.Trim();
                    break;
                case RecordFieldKey.Fluorography:
                    student.FluorographyDate = FluorographyBox.Text.Trim();
                    break;
                case RecordFieldKey.HealthGroup:
                    student.HealthGroup = (HealthGroupBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
                    break;
                case RecordFieldKey.Dispensary:
                    student.IsOnDispensaryRegister = DispensaryToggle.IsOn;
                    student.DispensaryDetails = DispensaryToggle.IsOn ? LegacyDetailsBox.Text : "";
                    student.Observations = DispensaryToggle.IsOn
                        ? ObservationRows.Children.OfType<ObservationEditor>().Select(editor => editor.Collect()).ToList()
                        : new();
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(field));
            }
        }
    }
}
