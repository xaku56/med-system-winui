using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MedSystem.App.UI;
using MedSystem.Core;
using MedSystem.Core.Models;
using MedSystem.Core.Validation;
using MedSystem.Data.Repositories;

namespace MedSystem.App.Pages
{
    /// <summary>Параметр навигации: новое обращение из карточки студента.</summary>
    public sealed class NewAppealForStudent
    {
        public long StudentId { get; init; }
    }

    /// <summary>Форма добавления/редактирования обращения.
    /// Параметр навигации: long id (0 — новое) или <see cref="NewAppealForStudent"/>.</summary>
    public sealed partial class AppealFormPage : Page
    {
        private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

        private long _appealId;
        private InlineEditRequest? _inlineEdit;
        /// <summary>Студент, к карточке которого относится обращение.</summary>
        private long? _studentId;
        private PersonOption? _chosenSender;
        private CancellationTokenSource? _personSearchCancellation;
        private CancellationTokenSource? _diagnosisSearchCancellation;

        public AppealFormPage()
        {
            InitializeComponent();
            Unloaded += (_, _) => CancelSearches();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _appealId = e.Parameter is long id ? id : 0;

            if (_appealId > 0)
            {
                TitleText.Text = "Редактирование обращения";
                var a = AppealRepository.GetById(_appealId);
                if (a != null)
                    FillForm(a);
            }
            else
            {
                NumberBox.Value = AppealRepository.GetNextNumber();
                CreatedAtBox.Text = DateTime.Now.ToString(ExpirationRules.DateFormat);
                CreatedTimeBox.PlaceholderText = "при сохранении";

                if (e.Parameter is NewAppealForStudent { StudentId: > 0 } request
                    && StudentRepository.GetById(request.StudentId) is { } student)
                {
                    SenderBox.Text = student.FullName;
                    BirthDateBox.Text = student.BirthDate;
                    GroupNameBox.Text = student.GroupName;
                    _studentId = student.Id;
                }
            }
            UpdateStudentLinkText();
            LoadTemplates();
        }

        internal void ShowInlineEdit(InlineEditRequest request)
        {
            _inlineEdit = request;
            _appealId = request.Id;
            if (AppealRepository.GetById(request.Id) is not { } appeal)
            {
                SaveButton.IsEnabled = false;
                InlineFieldEditor.Configure(request, this, EditorFooter);
                request.ShowError("Обращение больше недоступно.");
                return;
            }

            FillForm(appeal);
            UpdateStudentLinkText();
            ConfigureInlineField(request, appeal);
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            CancelSearches();
            base.OnNavigatedFrom(e);
        }

        private void CancelSearches()
        {
            _personSearchCancellation?.Cancel();
            _diagnosisSearchCancellation?.Cancel();
        }

        private void ConfigureInlineField(InlineEditRequest request, Appeal original)
        {
            var field = request.Field;
            if (field == RecordFieldKey.Vitals)
            {
                WeightBox.MaxLength = TemperatureBox.MaxLength = 0;
                WeightBox.Text = original.WeightKg?.ToString(Russian) ?? "";
                TemperatureBox.Text = original.Temperature?.ToString(Russian) ?? "";
                BloodPressureSystolicBox.Header = "Верхнее давление, мм рт. ст.";
                BloodPressureDiastolicBox.Header = "Нижнее давление, мм рт. ст.";
            }
            else if (field == RecordFieldKey.Diagnosis)
            {
                DiagnosisPickerButton.Visibility = Visibility.Collapsed;
                DiagnosisSection.Unloaded += (_, _) => CancelSearches();
                DiagnosisBox.Loaded += (_, _) => DiagnosisBox.Focus(FocusState.Programmatic);
            }
            else if (field == RecordFieldKey.Sender)
            {
                request.WatchRelatedValue(() => (_studentId,
                    _chosenSender?.BirthDate.Trim() ?? original.BirthDate,
                    _chosenSender?.GroupName.Trim() ?? original.GroupName));
                SenderSection.Unloaded += (_, _) => CancelSearches();
                SenderBox.Loaded += (_, _) => SenderBox.Focus(FocusState.Programmatic);
            }

            FrameworkElement[] fields = field switch
            {
                RecordFieldKey.Number => [NumberBox],
                RecordFieldKey.AppealDateTime => [CreatedAtBox, CreatedTimeBox],
                RecordFieldKey.Sender => [SenderSection],
                RecordFieldKey.BirthDate => [BirthDateBox],
                RecordFieldKey.ParentPhone => [ParentPhoneBox],
                RecordFieldKey.AppealGroup => [GroupNameBox],
                RecordFieldKey.Complaints => [ComplaintsBox],
                RecordFieldKey.Vitals => [HeightBox, WeightBox, TemperatureBox, BloodPressureSystolicBox,
                    BloodPressureDiastolicBox, PulseBox, SaturationBox],
                RecordFieldKey.Diagnosis => [DiagnosisSection],
                RecordFieldKey.Recommendations => [ActionsBox],
                RecordFieldKey.Ambulance => [AmbulanceCheckBox],
                _ => throw new ArgumentOutOfRangeException(nameof(field)),
            };
            InlineFieldEditor.Configure(request, this, EditorFooter, fields);
        }

        private void FillForm(Appeal a)
        {
            NumberBox.Value = a.Number;
            CreatedAtBox.Text = a.CreatedAt;
            CreatedTimeBox.Text = a.CreatedTime;
            SenderBox.Text = a.Sender;
            _studentId = a.StudentId;
            BirthDateBox.Text = a.BirthDate;
            ParentPhoneBox.Text = a.ParentPhone;
            GroupNameBox.Text = a.GroupName;
            ComplaintsBox.Text = a.Complaints;
            HeightBox.Text = a.HeightCm?.ToString(CultureInfo.InvariantCulture) ?? "";
            WeightBox.Text = a.WeightKg?.ToString("0.#", Russian) ?? "";
            TemperatureBox.Text = a.Temperature?.ToString("0.0", Russian) ?? "";
            BloodPressureSystolicBox.Text = a.BloodPressureSystolic?.ToString(CultureInfo.InvariantCulture) ?? "";
            BloodPressureDiastolicBox.Text = a.BloodPressureDiastolic?.ToString(CultureInfo.InvariantCulture) ?? "";
            PulseBox.Text = a.Pulse?.ToString(CultureInfo.InvariantCulture) ?? "";
            SaturationBox.Text = a.Saturation?.ToString(CultureInfo.InvariantCulture) ?? "";
            DiagnosisBox.Text = a.Diagnosis;
            ActionsBox.Text = a.ActionsRecommendations;
            AmbulanceCheckBox.IsChecked = a.AmbulanceCalled;
        }

        /// <summary>Собирает форму; ошибки разбора чисел добавляются в <paramref name="errors"/>.</summary>
        private Appeal CollectForm(List<string> errors)
        {
            var appeal = new Appeal
            {
                Id = _appealId,
                Number = double.IsNaN(NumberBox.Value) ? 0 : (long)NumberBox.Value,
                CreatedAt = CreatedAtBox.Text.Trim(),
                CreatedTime = CreatedTimeBox.Text.Trim(),
                StudentId = _studentId,
                Sender = StripPersonSuffix(SenderBox.Text.Trim()),
                BirthDate = BirthDateBox.Text.Trim(),
                ParentPhone = ParentPhoneBox.Text.Trim(),
                GroupName = GroupNameBox.Text.Trim(),
                Complaints = ComplaintsBox.Text.Trim(),
                HeightCm = ReadInteger(HeightBox, "Рост, см", errors),
                WeightKg = ReadNumber(WeightBox, "Вес, кг", errors),
                Temperature = ReadNumber(TemperatureBox, "Температура, °C", errors),
                BloodPressureSystolic = ReadInteger(BloodPressureSystolicBox, "Давление: верхнее", errors),
                BloodPressureDiastolic = ReadInteger(BloodPressureDiastolicBox, "Давление: нижнее", errors),
                Pulse = ReadInteger(PulseBox, "Пульс, уд/мин", errors),
                Saturation = ReadInteger(SaturationBox, "Сатурация, %", errors),
                Diagnosis = DiagnosisBox.Text.Trim(),
                ActionsRecommendations = ActionsBox.Text.Trim(),
                AmbulanceCalled = AmbulanceCheckBox.IsChecked == true,
            };

            // Новое обращение без указанного вручную времени получает время сохранения.
            // У старых записей пустое время не подменяется временем редактирования.
            if (_appealId == 0 && appeal.CreatedTime.Length == 0)
                appeal.CreatedTime = DateTime.Now.ToString(Validators.TimeFormat, CultureInfo.InvariantCulture);

            return appeal;
        }

        private static int? ReadInteger(TextBox box, string label, List<string> errors)
        {
            if (Validators.TryParseOptionalInteger(box.Text, out var value))
                return value;
            errors.Add($"Поле '{label}' должно быть целым числом.");
            return null;
        }

        private static double? ReadNumber(TextBox box, string label, List<string> errors)
        {
            if (Validators.TryParseOptionalNumber(box.Text, out var value))
                return value;
            errors.Add($"Поле '{label}' должно быть числом.");
            return null;
        }

        /// <summary>«Иванов Пётр (Группа 11-ИС-А)» → «Иванов Пётр».</summary>
        private static string StripPersonSuffix(string value)
        {
            var idx = value.IndexOf(" (", StringComparison.Ordinal);
            return idx > 0 ? value[..idx] : value;
        }

        private void UpdateStudentLinkText()
        {
            StudentLinkText.Text = _studentId is > 0
                ? "✓ Обращение будет сохранено в карточке студента."
                : string.IsNullOrWhiteSpace(SenderBox.Text)
                    ? "Выберите студента из подсказок, чтобы обращение попало в его карточку."
                    : "Не привязано к карточке студента. Чтобы привязать, выберите студента из подсказок.";
        }

        // ── Автодополнение отправителя ───────────────────────────────

        private async void SenderBox_TextChanged(
            AutoSuggestBox sender,
            AutoSuggestBoxTextChangedEventArgs args)
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
                return;

            // ФИО изменили вручную — прежняя привязка к студенту больше не достоверна.
            _studentId = null;
            _chosenSender = null;
            UpdateStudentLinkText();

            _personSearchCancellation?.Cancel();
            var query = sender.Text.Trim();
            if (query.Length == 0)
            {
                sender.ItemsSource = null;
                SenderSearchRing.IsActive = false;
                SenderSearchRing.Visibility = Visibility.Collapsed;
                return;
            }

            var cancellation = new CancellationTokenSource();
            _personSearchCancellation = cancellation;
            try
            {
                await Task.Delay(250, cancellation.Token);
                SenderSearchRing.IsActive = true;
                SenderSearchRing.Visibility = Visibility.Visible;
                var persons = await Task.Run(
                    () => AppealRepository.SearchPersons(query), cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                sender.ItemsSource = persons;
            }
            catch (OperationCanceledException)
            {
                // Продолжаем только с последней введённой строкой.
            }
            catch
            {
                sender.ItemsSource = null;
            }
            finally
            {
                if (ReferenceEquals(_personSearchCancellation, cancellation))
                {
                    _personSearchCancellation = null;
                    SenderSearchRing.IsActive = false;
                    SenderSearchRing.Visibility = Visibility.Collapsed;
                }
                cancellation.Dispose();
            }
        }

        private void SenderBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
        {
            if (args.SelectedItem is PersonOption person)
            {
                BirthDateBox.Text = person.BirthDate;
                GroupNameBox.Text = person.GroupName;
                _studentId = person.StudentId > 0 ? person.StudentId : null;
                _chosenSender = person;
                UpdateStudentLinkText();
            }
        }

        private void LoadTemplates(string? selected = null)
        {
            try
            {
                TemplateBox.ItemsSource = ComplaintTemplateRepository.GetAll();
                TemplateBox.SelectedItem = selected;
                TemplateErrorBar.IsOpen = false;
            }
            catch (Exception ex)
            {
                TemplateErrorBar.Message = ex.Message;
                TemplateErrorBar.IsOpen = true;
            }
        }

        private void TemplateBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var selected = TemplateBox.SelectedItem is string;
            InsertTemplateButton.IsEnabled = selected;
            EditTemplateItem.IsEnabled = selected;
            DeleteTemplateItem.IsEnabled = selected;
        }

        private async void InsertTemplate_Click(object sender, RoutedEventArgs e)
        {
            if (TemplateBox.SelectedItem is not string text)
                return;
            try
            {
                ComplaintsBox.Text = ComplaintTemplates.Append(ComplaintsBox.Text, text);
                ComplaintsBox.SelectionStart = ComplaintsBox.Text.Length;
                ComplaintsBox.Focus(FocusState.Programmatic);
            }
            catch (ArgumentException ex)
            {
                await Dialogs.MessageAsync(this, "Не удалось вставить шаблон", ex.Message);
            }
        }

        private async void AddTemplate_Click(object sender, RoutedEventArgs e) =>
            await EditTemplateAsync(null);

        private async void EditTemplate_Click(object sender, RoutedEventArgs e)
        {
            if (TemplateBox.SelectedItem is string text)
                await EditTemplateAsync(text);
        }

        private async Task EditTemplateAsync(string? original)
        {
            var box = new TextBox
            {
                Header = "Текст жалобы", Text = original ?? "", MinWidth = 280,
                AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = ComplaintTemplates.MaxLength,
            };
            if (!await Dialogs.ConfirmAsync(this, original == null ? "Новый шаблон" : "Изменение шаблона",
                box, "Сохранить"))
                return;
            try
            {
                ComplaintTemplateRepository.Save(original, box.Text);
                LoadTemplates(box.Text.Trim());
            }
            catch (Exception ex)
            {
                await Dialogs.MessageAsync(this, "Не удалось сохранить шаблон", ex.Message);
            }
        }

        private async void DeleteTemplate_Click(object sender, RoutedEventArgs e)
        {
            if (TemplateBox.SelectedItem is not string text ||
                !await Dialogs.ConfirmAsync(this, "Удаление шаблона", $"Удалить шаблон «{text}»?", "Удалить"))
                return;
            try
            {
                ComplaintTemplateRepository.Delete(text);
                LoadTemplates();
            }
            catch (Exception ex)
            {
                await Dialogs.MessageAsync(this, "Не удалось удалить шаблон", ex.Message);
            }
        }

        // ── Автодополнение диагноза по МКБ ───────────────────────────

        private async void ChooseDiagnosis_Click(object sender, RoutedEventArgs e)
        {
            if (await DiagnosisPicker.PickAsync(this) is { } code)
            {
                _diagnosisSearchCancellation?.Cancel();
                DiagnosisBox.ItemsSource = null;
                DiagnosisBox.IsSuggestionListOpen = false;
                DiagnosisBox.Text = $"{code.Code} - {code.Name}";
            }
        }

        private async void DiagnosisBox_TextChanged(
            AutoSuggestBox sender,
            AutoSuggestBoxTextChangedEventArgs args)
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
                return;

            _diagnosisSearchCancellation?.Cancel();
            var query = sender.Text.Trim();
            if (query.Length == 0)
            {
                sender.ItemsSource = null;
                DiagnosisSearchRing.IsActive = false;
                DiagnosisSearchRing.Visibility = Visibility.Collapsed;
                return;
            }

            var cancellation = new CancellationTokenSource();
            _diagnosisSearchCancellation = cancellation;
            try
            {
                await Task.Delay(250, cancellation.Token);
                DiagnosisSearchRing.IsActive = true;
                DiagnosisSearchRing.Visibility = Visibility.Visible;
                var codes = await Task.Run(
                    () => IcdRepository.Search(query), cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                sender.ItemsSource = codes.Select(c => $"{c.Code} - {c.Name}").ToList();
            }
            catch (OperationCanceledException)
            {
                // Продолжаем только с последней введённой строкой.
            }
            catch
            {
                sender.ItemsSource = null;
            }
            finally
            {
                if (ReferenceEquals(_diagnosisSearchCancellation, cancellation))
                {
                    _diagnosisSearchCancellation = null;
                    DiagnosisSearchRing.IsActive = false;
                    DiagnosisSearchRing.Visibility = Visibility.Collapsed;
                }
                cancellation.Dispose();
            }
        }

        // ── Сохранение ───────────────────────────────────────────────

        private async void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            if (_inlineEdit is { } inlineEdit)
            {
                SaveInlineField(inlineEdit);
                return;
            }

            if (double.IsNaN(NumberBox.Value) || NumberBox.Value != Math.Truncate(NumberBox.Value))
            {
                await Dialogs.ErrorsAsync(this, new[] { "Номер обращения должен быть целым числом." });
                return;
            }

            var errors = new List<string>();
            var appeal = CollectForm(errors);
            errors.AddRange(Validators.ValidateAppeal(appeal));
            if (errors.Count > 0)
            {
                await Dialogs.ErrorsAsync(this, errors.Distinct());
                return;
            }

            try
            {
                if (_appealId > 0)
                    AppealRepository.Update(appeal);
                else
                    AppealRepository.Insert(appeal);
            }
            catch (Exception ex)
            {
                await Dialogs.ErrorsAsync(this, new[] { $"Ошибка базы данных: {ex.Message}" });
                return;
            }

            if (Frame.CanGoBack)
                Frame.GoBack();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            if (_inlineEdit is { } inlineEdit)
                inlineEdit.Complete(false);
            else if (Frame.CanGoBack)
                Frame.GoBack();
        }

        private void SaveInlineField(InlineEditRequest request)
        {
            try
            {
                var appeal = AppealRepository.GetById(request.Id);
                if (appeal == null)
                    throw new InvalidOperationException("Обращение больше недоступно для редактирования.");

                var errors = new List<string>();
                ApplyInlineField(appeal, request.Field, errors);
                var isNotes = request.Field is RecordFieldKey.Complaints or RecordFieldKey.Recommendations;
                errors.AddRange(isNotes
                    ? Validators.ValidateAppealNotes(appeal.Complaints, appeal.ActionsRecommendations)
                    : Validators.ValidateAppeal(appeal));
                if (errors.Count > 0)
                {
                    request.ShowErrors(errors.Distinct());
                    return;
                }

                if (isNotes)
                {
                    if (!AppealRepository.UpdateNotes(appeal.Id, appeal.Complaints, appeal.ActionsRecommendations))
                        throw new InvalidOperationException("Обращение больше недоступно для редактирования.");
                }
                else
                {
                    AppealRepository.Update(appeal);
                }
            }
            catch (Exception ex)
            {
                request.ShowError($"Ошибка базы данных: {ex.Message}");
                return;
            }

            request.Complete(true);
        }

        private void ApplyInlineField(Appeal appeal, RecordFieldKey field, List<string> errors)
        {
            switch (field)
            {
                case RecordFieldKey.Number:
                    if (double.IsNaN(NumberBox.Value) || NumberBox.Value != Math.Truncate(NumberBox.Value))
                        errors.Add("Номер обращения должен быть целым числом.");
                    else
                        appeal.Number = (long)NumberBox.Value;
                    break;
                case RecordFieldKey.AppealDateTime:
                    appeal.CreatedAt = CreatedAtBox.Text.Trim();
                    appeal.CreatedTime = CreatedTimeBox.Text.Trim();
                    break;
                case RecordFieldKey.Sender:
                    appeal.Sender = StripPersonSuffix(SenderBox.Text.Trim());
                    appeal.StudentId = _studentId;
                    if (_chosenSender is { } person)
                    {
                        appeal.BirthDate = person.BirthDate.Trim();
                        appeal.GroupName = person.GroupName.Trim();
                    }
                    break;
                case RecordFieldKey.BirthDate:
                    appeal.BirthDate = BirthDateBox.Text.Trim();
                    break;
                case RecordFieldKey.ParentPhone:
                    appeal.ParentPhone = ParentPhoneBox.Text.Trim();
                    break;
                case RecordFieldKey.AppealGroup:
                    appeal.GroupName = GroupNameBox.Text.Trim();
                    break;
                case RecordFieldKey.Complaints:
                    appeal.Complaints = ComplaintsBox.Text.Trim();
                    break;
                case RecordFieldKey.Vitals:
                    appeal.HeightCm = ReadInteger(HeightBox, "Рост, см", errors);
                    appeal.WeightKg = ReadNumber(WeightBox, "Вес, кг", errors);
                    appeal.Temperature = ReadNumber(TemperatureBox, "Температура, °C", errors);
                    appeal.BloodPressureSystolic = ReadInteger(BloodPressureSystolicBox, "Давление: верхнее", errors);
                    appeal.BloodPressureDiastolic = ReadInteger(BloodPressureDiastolicBox, "Давление: нижнее", errors);
                    appeal.Pulse = ReadInteger(PulseBox, "Пульс, уд/мин", errors);
                    appeal.Saturation = ReadInteger(SaturationBox, "Сатурация, %", errors);
                    break;
                case RecordFieldKey.Diagnosis:
                    appeal.Diagnosis = DiagnosisBox.Text.Trim();
                    break;
                case RecordFieldKey.Recommendations:
                    appeal.ActionsRecommendations = ActionsBox.Text.Trim();
                    break;
                case RecordFieldKey.Ambulance:
                    appeal.AmbulanceCalled = AmbulanceCheckBox.IsChecked == true;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(field));
            }
        }
    }
}
