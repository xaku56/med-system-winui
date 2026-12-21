using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using MedSystem.Core;
using MedSystem.Data;
using MedSystem.Data.Repositories;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MedSystem.App.Pages;

public sealed class StudentImportGroup : List<StudentImportRow>, INotifyPropertyChanged
{
    public StudentImportGroup(string key, string name, IEnumerable<StudentImportRow> rows) : base(rows)
    {
        Key = key;
        Name = name;
    }

    public string Key { get; }
    public string Name { get; }

    /// <summary>
    /// true — выбраны все допустимые студенты группы (без выбывших, дубликатов и ошибок);
    /// false — не выбран ни один студент; null — выбрана часть группы.
    /// </summary>
    public bool? IsAllSelected
    {
        get
        {
            var includedCount = this.Count(r => r.Included);
            if (includedCount == 0)
                return false;
            var eligibleCount = this.Count(r => r.IsEligibleForBulkInclude);
            var eligibleIncludedCount = this.Count(r => r.Included && r.IsEligibleForBulkInclude);
            return eligibleCount > 0 && eligibleIncludedCount == eligibleCount ? true : null;
        }
    }

    public bool CanBulkSelect => this.Any(r => r.IsEligibleForBulkInclude || r.Included);

    public string CounterText => $"({this.Count(r => r.Included)} / {Count})";

    public event PropertyChangedEventHandler? PropertyChanged;

    public void NotifyStateChanged() =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
}

public sealed partial class StudentImportDialog : ContentDialog
{
    private sealed record GroupFilterOption(string Key, string Label);

    private readonly StudentImport _preview;
    private readonly List<string> _groups;
    private List<StudentImportRow> _visibleRows = [];
    private List<StudentImportGroup> _visibleGroups = [];
    private string _selectedGroupFilterKey = "";
    private bool _updating = true;
    public int Imported { get; private set; }

    public static Visibility VisibleWhenNonEmpty(string text) =>
        string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;

    public StudentImportDialog(Page parent, StudentImport preview, List<string> groups)
    {
        _preview = preview;
        _groups = groups;
        InitializeComponent();
        XamlRoot = parent.XamlRoot;
        RequestedTheme = parent.ActualTheme;
        Layout.Width = Math.Clamp(XamlRoot.Size.Width - 100, 240, 880);
        Layout.Height = Math.Clamp(XamlRoot.Size.Height - 200, 240, 580);
        GroupBox.Text = preview.GroupName;
        if (preview.IsMultiGroup)
        {
            var hasMissingGroup = preview.Rows.Any(r => string.IsNullOrWhiteSpace(r.Student.GroupName));
            GroupBox.Header = "Группа по умолчанию (для строк без группы)";
            GroupBox.Visibility = hasMissingGroup ? Visibility.Visible : Visibility.Collapsed;
            RowGroupBox.Visibility = Visibility.Visible;
            GroupFilterBox.Visibility = Visibility.Visible;
        }
        else
        {
            RowGroupBox.Visibility = Visibility.Collapsed;
            GroupFilterBox.Visibility = Visibility.Collapsed;
        }
        LegacyFieldsExpander.IsExpanded = preview.Rows.Any(r =>
            r.Student.Oms.Length > 0 || r.Student.MedicalExamDate.Length > 0 ||
            r.Student.FluorographyDate.Length > 0 || r.Student.HealthGroup.Length > 0);
        IgnoredText.Text = preview.IgnoredColumns.Count > 0
            ? "Пропущенные колонки: " + string.Join(", ", preview.IgnoredColumns)
            : "";
        IgnoredText.Visibility = IgnoredText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        RefreshGroupFilterOptions();
        ApplyRowFilter();
        _updating = false;
        if (_visibleRows.Count > 0)
            Students.SelectedItem = _visibleRows[0];
        UpdateSummary();
    }

    private void RefreshGroupFilterOptions()
    {
        if (!_preview.IsMultiGroup)
            return;

        var wasUpdating = _updating;
        _updating = true;
        var grouped = _preview.Rows
            .GroupBy(r => StudentDocxReader.NormalizeGroupKey(_preview.GetRowGroup(r)), StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var options = new List<GroupFilterOption>
        {
            new("", $"Все группы ({grouped.Count})"),
        };
        foreach (var group in grouped)
        {
            var displayName = ResolveGroupDisplayName(group);
            var included = group.Count(r => r.Included);
            options.Add(new(group.Key, $"{displayName} ({included}/{group.Count()})"));
        }

        GroupFilterBox.DisplayMemberPath = nameof(GroupFilterOption.Label);
        GroupFilterBox.ItemsSource = options;
        var selectedIndex = options.FindIndex(o => string.Equals(o.Key, _selectedGroupFilterKey, StringComparison.OrdinalIgnoreCase));
        if (selectedIndex < 0)
        {
            selectedIndex = 0;
            _selectedGroupFilterKey = "";
        }
        GroupFilterBox.SelectedIndex = selectedIndex;
        _updating = wasUpdating;
    }

    private void ApplyRowFilter()
    {
        var previous = Students.SelectedItem as StudentImportRow;
        _visibleRows = string.IsNullOrEmpty(_selectedGroupFilterKey)
            ? _preview.Rows.ToList()
            : _preview.Rows
                .Where(r => string.Equals(
                    StudentDocxReader.NormalizeGroupKey(_preview.GetRowGroup(r)),
                    _selectedGroupFilterKey,
                    StringComparison.OrdinalIgnoreCase))
                .ToList();

        _visibleGroups = _visibleRows
            .GroupBy(r => StudentDocxReader.NormalizeGroupKey(_preview.GetRowGroup(r)), StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new StudentImportGroup(g.Key, ResolveGroupDisplayName(g), g))
            .ToList();

        GroupedStudentsSource.Source = _visibleGroups;
        if (previous != null && _visibleRows.Contains(previous))
            Students.SelectedItem = previous;
        else if (_visibleRows.Count > 0)
            Students.SelectedItem = _visibleRows[0];
    }

    private string ResolveGroupDisplayName(IEnumerable<StudentImportRow> rows)
    {
        var raw = rows.Select(_preview.GetRowGroup).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
        return string.IsNullOrWhiteSpace(raw) ? "Без группы" : StudentDocxReader.FormatGroupName(raw);
    }

    private void NotifyGroupsChanged()
    {
        foreach (var group in _visibleGroups)
            group.NotifyStateChanged();
    }

    private void GroupFilter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || GroupFilterBox.SelectedItem is not GroupFilterOption option)
            return;
        _selectedGroupFilterKey = option.Key;
        ApplyRowFilter();
    }

    private void GroupCheck_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: StudentImportGroup group } box)
            return;

        var eligibleCount = group.Count(r => r.IsEligibleForBulkInclude);
        var eligibleIncludedCount = group.Count(r => r.Included && r.IsEligibleForBulkInclude);
        var shouldSelect = eligibleCount > 0 && eligibleIncludedCount < eligibleCount;

        _preview.IncludeMany(group, shouldSelect);
        NotifyGroupsChanged();
        box.IsChecked = group.IsAllSelected;
        RefreshGroupFilterOptions();
        UpdateSummary();
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        _preview.IncludeMany(_visibleRows, true);
        NotifyGroupsChanged();
        RefreshGroupFilterOptions();
        UpdateSummary();
    }

    private void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        _preview.IncludeMany(_visibleRows, false);
        NotifyGroupsChanged();
        RefreshGroupFilterOptions();
        UpdateSummary();
    }

    private void Group_Changed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (_updating) return;
        _preview.GroupName = sender.Text;
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
            sender.ItemsSource = _groups.Where(g => g.Contains(sender.Text.Trim(), StringComparison.OrdinalIgnoreCase)).Take(20).ToList();
        _preview.Refresh();
        ApplyRowFilter();
        RefreshGroupFilterOptions();
        UpdateSummary();
    }

    private void Group_Chosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is string group)
            sender.Text = group;
    }

    private void RowGroup_Changed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (_updating || Students.SelectedItem is not StudentImportRow row) return;
        row.Student.GroupName = sender.Text.Trim();
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
            sender.ItemsSource = _groups.Where(g => g.Contains(sender.Text.Trim(), StringComparison.OrdinalIgnoreCase)).Take(20).ToList();
        _preview.Refresh();
        NotifyGroupsChanged();
        RefreshGroupFilterOptions();
        UpdateSummary();
    }

    private void Row_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || Students.SelectedItem is not StudentImportRow row) return;
        _updating = true;
        var s = row.Student;
        RowGroupBox.Text = s.GroupName;
        LastNameBox.Text = s.LastName;
        FirstNameBox.Text = s.FirstName;
        MiddleNameBox.Text = s.MiddleName;
        AddressBox.Text = s.Address;
        BirthBox.Text = s.BirthDate;
        OmsBox.Text = s.Oms;
        ExamBox.Text = s.MedicalExamDate;
        FluoroBox.Text = s.FluorographyDate;
        HealthBox.Text = s.HealthGroup;
        _updating = false;
    }

    private void Field_Changed(object sender, TextChangedEventArgs e)
    {
        if (_updating || Students.SelectedItem is not StudentImportRow row) return;
        var s = row.Student;
        s.LastName = LastNameBox.Text.Trim();
        s.FirstName = FirstNameBox.Text.Trim();
        s.MiddleName = MiddleNameBox.Text.Trim();
        s.Address = AddressBox.Text.Trim();
        s.BirthDate = BirthBox.Text.Trim();
        s.Oms = OmsBox.Text.Trim();
        s.MedicalExamDate = ExamBox.Text.Trim();
        s.FluorographyDate = FluoroBox.Text.Trim();
        s.HealthGroup = HealthBox.Text.Trim();
        _preview.Refresh();
        NotifyGroupsChanged();
        RefreshGroupFilterOptions();
        UpdateSummary();
    }

    private void Include_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: StudentImportRow row } box) return;
        _preview.Include(row, box.IsChecked == true);
        NotifyGroupsChanged();
        RefreshGroupFilterOptions();
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        var count = _preview.Rows.Count(r => r.Included);
        PrimaryButtonText = $"Импортировать ({count})";
        var groupInfo = _preview.IsMultiGroup ? $" (групп: {_preview.SelectedGroupCount})" : "";
        Summary.Text = $"Выбрано {count} из {_preview.Rows.Count}{groupInfo}. Выбывшие и совпадения сняты автоматически — их можно отметить вручную.";
        ErrorText.Text = "";
        IsPrimaryButtonEnabled = _preview.CanSave;
    }

    private void Import_Click(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        try
        {
            BackupService.CreateOperationBackup("import_students");
            Imported = _preview.Save();
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            NotifyGroupsChanged();
            RefreshGroupFilterOptions();
            UpdateSummary();
            ErrorText.Text = ex.Message;
        }
    }
}
