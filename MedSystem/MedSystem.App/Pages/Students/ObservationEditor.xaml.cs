using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MedSystem.App.UI;
using MedSystem.Core.Models;
using MedSystem.Data.Repositories;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MedSystem.App.Pages;

public sealed partial class ObservationEditor : UserControl
{
    private IcdCode? _diagnosis;
    private IReadOnlyList<IcdCode> _suggestedDiagnoses = Array.Empty<IcdCode>();
    private readonly LatestLoad _diagnosisSearch = new();
    private Page _owner = null!;
    private IReadOnlyList<string> _specialties = Array.Empty<string>();

    public ObservationEditor()
    {
        InitializeComponent();
        Unloaded += (_, _) => _diagnosisSearch.Cancel();
    }

    public event EventHandler? RemoveRequested;

    internal void Initialize(Page owner, IReadOnlyList<string> specialties, DispensaryObservation item, bool compact)
    {
        _owner = owner;
        _specialties = specialties;
        if (compact)
        {
            DiagnosisLabel.Visibility = DiagnosisText.Visibility = PickDiagnosisButton.Visibility = Visibility.Collapsed;
            InlineDiagnosisBox.Visibility = Visibility.Visible;
        }
        SpecialtyBox.Text = item.Specialty;
        if (item.IcdCode.Length > 0)
            _diagnosis = new IcdCode { Code = item.IcdCode, Name = item.Diagnosis };
        ShowDiagnosis();
    }

    internal DispensaryObservation Collect() => new()
    {
        Specialty = SpecialtyBox.Text.Trim(),
        IcdCode = _diagnosis?.Code ?? "",
        Diagnosis = _diagnosis?.Name ?? "",
    };

    private void OpenList_Click(object sender, RoutedEventArgs e)
    {
        SpecialtyBox.Focus(FocusState.Programmatic);
        SpecialtyBox.ItemsSource = _specialties.ToList();
        SpecialtyBox.IsSuggestionListOpen = true;
    }

    private void SpecialtyBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
            sender.ItemsSource = _specialties.Where(name =>
                name.Contains(sender.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void SpecialtyBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is string name) sender.Text = name;
    }

    private async void PickDiagnosis_Click(object sender, RoutedEventArgs e)
    {
        var diagnosis = await DiagnosisPicker.PickAsync(_owner);
        if (diagnosis == null) return;
        _diagnosis = diagnosis;
        ShowDiagnosis();
    }

    private void ShowDiagnosis()
    {
        var display = _diagnosis == null ? "" : FormatDiagnosis(_diagnosis);
        DiagnosisText.Text = display.Length == 0 ? "Не выбран" : display;
        InlineDiagnosisBox.Text = display;
    }

    private static string FormatDiagnosis(IcdCode code) => $"{code.Code} {code.Name}";

    private void InlineDiagnosisBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
            return;

        var query = sender.Text.Trim();
        _diagnosis = null;
        _suggestedDiagnoses = Array.Empty<IcdCode>();
        sender.ItemsSource = null;
        if (query.Length == 0)
        {
            _diagnosisSearch.Cancel();
            return;
        }

        _ = _diagnosisSearch.RunAsync(async token =>
        {
            var codes = await Task.Run(() => IcdRepository.Search(query), token);
            token.ThrowIfCancellationRequested();
            _suggestedDiagnoses = codes;
            sender.ItemsSource = codes.Select(FormatDiagnosis).ToList();
        }, _ => { }, _ => sender.ItemsSource = null, delayMilliseconds: 200);
    }

    private void InlineDiagnosisBox_SuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is string display)
            _diagnosis = _suggestedDiagnoses.FirstOrDefault(code => FormatDiagnosis(code) == display);
    }

    private void Remove_Click(object sender, RoutedEventArgs e) => RemoveRequested?.Invoke(this, EventArgs.Empty);
}
