using System;
using System.Collections.Generic;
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
    /// <summary>Форма добавления/редактирования лекарства.
    /// Параметр навигации: long id; 0 — новое.</summary>
    public sealed partial class MedicineFormPage : Page
    {
        private long _medicineId;
        private InlineEditRequest? _inlineEdit;

        public MedicineFormPage()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _medicineId = e.Parameter is long id ? id : 0;

            if (_medicineId > 0)
            {
                TitleText.Text = "Редактирование лекарства";
                if (MedicineRepository.GetById(_medicineId) is { } medicine)
                    FillForm(medicine);
            }
        }

        internal void ShowInlineEdit(InlineEditRequest request)
        {
            _inlineEdit = request;
            _medicineId = request.Id;
            var medicine = MedicineRepository.GetById(_medicineId);
            if (medicine != null)
                FillForm(medicine);

            FrameworkElement control = request.Field switch
            {
                RecordFieldKey.Name => NameBox,
                RecordFieldKey.Dosage => DosageBox,
                RecordFieldKey.Quantity => QuantityBox,
                RecordFieldKey.ExpirationDate => ExpirationBox,
                _ => throw new ArgumentOutOfRangeException(nameof(request), request.Field, null),
            };
            InlineFieldEditor.Configure(request, this, EditorFooter, control);
            if (medicine == null)
            {
                SaveButton.IsEnabled = false;
                request.ShowError("Лекарство больше не доступно для редактирования.");
            }
        }

        private void FillForm(Medicine medicine)
        {
            NameBox.Text = medicine.Name;
            DosageBox.Text = medicine.Dosage;
            QuantityBox.Value = medicine.Quantity;
            ExpirationBox.Text = medicine.ExpirationDate;
        }

        private Medicine CollectForm() => new()
        {
            Id = _medicineId,
            Name = NameBox.Text.Trim(),
            Dosage = DosageBox.Text.Trim(),
            Quantity = double.IsNaN(QuantityBox.Value) ? 0 : (long)QuantityBox.Value,
            ExpirationDate = ExpirationBox.Text.Trim(),
        };

        private async void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            var editedField = _inlineEdit?.Field;
            if ((editedField is null or RecordFieldKey.Quantity)
                && (double.IsNaN(QuantityBox.Value) || QuantityBox.Value != Math.Truncate(QuantityBox.Value)))
            {
                await ShowErrorsAsync(new[] { "Количество должно быть целым числом." });
                return;
            }

            try
            {
                var medicine = CollectForm();
                if (editedField is { } selected)
                {
                    var current = MedicineRepository.GetById(_medicineId)
                        ?? throw new InvalidOperationException("Лекарство больше не доступно для редактирования.");
                    switch (selected)
                    {
                        case RecordFieldKey.Name: current.Name = medicine.Name; break;
                        case RecordFieldKey.Dosage: current.Dosage = medicine.Dosage; break;
                        case RecordFieldKey.Quantity: current.Quantity = medicine.Quantity; break;
                        case RecordFieldKey.ExpirationDate: current.ExpirationDate = medicine.ExpirationDate; break;
                    }
                    medicine = current;
                }

                List<string> errors = editedField switch
                {
                    RecordFieldKey.ExpirationDate => Validators.ValidateMedicineStock(0, medicine.ExpirationDate),
                    RecordFieldKey.Quantity => [],
                    _ => Validators.ValidateMedicine(medicine),
                };
                if (errors.Count > 0)
                {
                    await ShowErrorsAsync(errors);
                    return;
                }

                if (editedField is RecordFieldKey.Quantity or RecordFieldKey.ExpirationDate)
                {
                    if (!MedicineRepository.UpdateStock(_medicineId, medicine.Quantity, medicine.ExpirationDate))
                        throw new InvalidOperationException("Лекарство больше не доступно для редактирования.");
                }
                else if (_medicineId > 0)
                    MedicineRepository.Update(medicine);
                else
                    MedicineRepository.Insert(medicine);
            }
            catch (Exception ex)
            {
                await ShowErrorsAsync(new[] { $"Ошибка базы данных: {ex.Message}" });
                return;
            }

            CompleteEdit(true);
        }

        private Task ShowErrorsAsync(IEnumerable<string> errors)
        {
            if (_inlineEdit is not { } request)
                return Dialogs.ErrorsAsync(this, errors);

            request.ShowErrors(errors);
            return Task.CompletedTask;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e) => CompleteEdit(false);

        private void CompleteEdit(bool saved)
        {
            if (_inlineEdit is { } request)
                request.Complete(saved);
            else if (Frame.CanGoBack)
                Frame.GoBack();
        }
    }
}
