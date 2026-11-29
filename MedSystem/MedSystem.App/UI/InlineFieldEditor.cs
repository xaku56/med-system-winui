using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace MedSystem.App.UI;

internal sealed class InlineEditRequest(long id, RecordFieldKey field, ContentControl host, Action<bool> complete)
{
    private string? _duplicateMessage;
    private FrameworkElement[] _fields = [];
    private object?[] _initialValues = [];
    private Button? _applyButton;
    private Func<object?>? _readRelatedValue;

    public long Id { get; } = id;
    public RecordFieldKey Field { get; } = field;
    public Action<bool> Complete { get; } = complete;
    public ContentControl Host { get; } = host;
    public InfoBar Feedback { get; } = new() { IsClosable = false };
    public bool IsSaving { get; set; }
    public bool HasChanges => !_initialValues.SequenceEqual(ReadValues());

    public void WatchRelatedValue(Func<object?> read) => _readRelatedValue = read;

    public void TrackFields(FrameworkElement[] fields, Button applyButton)
    {
        _fields = fields;
        _applyButton = applyButton;
        CaptureValues();
    }

    public void CaptureValues() => _initialValues = ReadValues().ToArray();

    private IEnumerable<object?> ReadValues()
    {
        foreach (var field in _fields)
        {
            foreach (var value in ReadField(field))
                yield return value;
        }
        if (_readRelatedValue != null)
            yield return _readRelatedValue();
    }

    private static IEnumerable<object?> ReadField(FrameworkElement field)
    {
        if (field.Visibility == Visibility.Collapsed)
            yield break;

        switch (field)
        {
            case TextBox box: yield return box.Text; break;
            case AutoSuggestBox box: yield return box.Text; break;
            case NumberBox box: yield return (box.Value, box.Text); break;
            case ComboBox box: yield return box.SelectedIndex; break;
            case CheckBox box: yield return box.IsChecked; break;
            case ToggleSwitch toggle: yield return toggle.IsOn; break;
            case Panel panel:
                foreach (var child in panel.Children.OfType<FrameworkElement>())
                    foreach (var value in ReadField(child))
                        yield return value;
                break;
            case Border { Child: FrameworkElement child }:
                foreach (var value in ReadField(child))
                    yield return value;
                break;
            case UserControl { Content: FrameworkElement content }:
                foreach (var value in ReadField(content))
                    yield return value;
                break;
        }
    }

    public void HandlePreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is not (VirtualKey.Enter or VirtualKey.Escape))
            return;

        var multiline = false;
        for (var element = args.OriginalSource as DependencyObject; element != null; element = VisualTreeHelper.GetParent(element))
        {
            if (element is ComboBox { IsDropDownOpen: true } or AutoSuggestBox { IsSuggestionListOpen: true })
                return;
            multiline |= element is TextBox { AcceptsReturn: true };
            if (ReferenceEquals(element, sender))
                break;
        }

        if (args.Key == VirtualKey.Enter && multiline
            && InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down))
            return;

        args.Handled = true;
        if (args.KeyStatus.WasKeyDown || IsSaving)
            return;

        if (args.Key == VirtualKey.Escape)
            Complete(false);
        else if (_applyButton is { IsEnabled: true } button)
        {
            // Перевод фокуса применяет незавершённый ввод NumberBox, как при щелчке по галочке.
            button.Focus(FocusState.Keyboard);
            var peer = new ButtonAutomationPeer(button);
            if (peer.GetPattern(PatternInterface.Invoke) is IInvokeProvider action)
                action.Invoke();
        }
    }

    public void ShowErrors(IEnumerable<string> errors) => ShowError(string.Join("\n", errors));

    public void ShowError(string message)
    {
        _duplicateMessage = null;
        if (Host.Content == null)
        {
            var cancel = new Button();
            InlineFieldEditor.SetIcon(cancel, Symbol.Cancel, "Отменить изменение");
            cancel.Click += (_, _) => Complete(false);
            Host.Content = new StackPanel { Spacing = 6, Children = { Feedback, cancel } };
        }
        ShowFeedback(message, InfoBarSeverity.Error);
    }

    public bool ConfirmDuplicates(IEnumerable<string> duplicates)
    {
        var list = string.Join("\n", duplicates);
        if (list.Length == 0 || _duplicateMessage == list)
            return true;

        _duplicateMessage = list;
        ShowFeedback($"Найдены похожие записи. Нажмите галочку ещё раз, чтобы применить изменение.\n{list}",
            InfoBarSeverity.Warning);
        return false;
    }

    public void ResetFeedback()
    {
        _duplicateMessage = null;
        Feedback.IsOpen = false;
    }

    public void ShowPendingEdit()
    {
        if (!Feedback.IsOpen)
            ShowFeedback("Примените изменение галочкой или отмените крестиком.", InfoBarSeverity.Informational);
    }

    private void ShowFeedback(string message, InfoBarSeverity severity)
    {
        Feedback.Message = message;
        Feedback.Severity = severity;
        Feedback.IsOpen = true;
    }
}

internal static class InlineFieldEditor
{
    public static void Configure(InlineEditRequest request, Page page, StackPanel footer, params FrameworkElement[] fields)
    {
        if (footer.Children.ToArray() is not [Button cancel, Button apply])
            throw new InvalidOperationException("В форме отсутствуют кнопки применения и отмены.");
        if (page.Content is not Grid form)
            throw new InvalidOperationException("В форме отсутствует область редактирования.");

        foreach (var field in fields)
            if (field is TextBox textBox)
                textBox.TextChanged += (_, _) => request.ResetFeedback();

        SetIcon(apply, Symbol.Accept, "Применить изменение");
        SetIcon(cancel, Symbol.Cancel, "Отменить изменение");
        footer.FlowDirection = FlowDirection.RightToLeft;
        footer.HorizontalAlignment = HorizontalAlignment.Right;
        footer.VerticalAlignment = VerticalAlignment.Top;
        footer.Spacing = 4;
        footer.Margin = new Thickness(4, 0, 0, 0);

        var header = TakeHeader(fields.FirstOrDefault());
        var inputRow = header == null ? 0 : 1;

        // Именованные элементы XAML сохраняют исходных родителей и область ресурсов формы.
        var selected = fields.ToHashSet();
        foreach (var child in form.Children)
        {
            if (ReferenceEquals(child, footer))
                continue;

            if (child is FrameworkElement section && HasSelectedFields(section, selected))
                PlaceInCell(section, inputRow, 0);
            else
                child.Visibility = Visibility.Collapsed;
        }

        form.Padding = new Thickness(8, 4, 0, 4);
        form.RowDefinitions.Clear();
        form.ColumnDefinitions.Clear();
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Auto) });
        if (header != null)
        {
            form.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });
            form.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });
            var label = new TextBlock { Text = header, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
            Grid.SetColumnSpan(label, 2);
            form.Children.Add(label);
        }
        PlaceInCell(footer, inputRow, 1);
        page.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        request.TrackFields(fields, apply);
        page.PreviewKeyDown += request.HandlePreviewKeyDown;
        page.Loaded += EditorLoaded;
        request.Host.Content = new StackPanel { Spacing = 4, Children = { page, request.Feedback } };

        void EditorLoaded(object sender, RoutedEventArgs args)
        {
            page.Loaded -= EditorLoaded;
            request.CaptureValues();
            if (fields is [Control first, ..])
                first.Focus(FocusState.Programmatic);
        }
    }

    private static string? TakeHeader(FrameworkElement? element)
    {
        var property = element switch
        {
            TextBox => TextBox.HeaderProperty,
            NumberBox => NumberBox.HeaderProperty,
            ComboBox => ComboBox.HeaderProperty,
            AutoSuggestBox => AutoSuggestBox.HeaderProperty,
            ToggleSwitch => ToggleSwitch.HeaderProperty,
            _ => null,
        };
        if (element != null && property != null && element.GetValue(property) is string text && text.Length > 0)
        {
            element.SetValue(property, null);
            AutomationProperties.SetName(element, text);
            return text;
        }

        if (element is Panel panel)
            foreach (var child in panel.Children.OfType<FrameworkElement>())
                if (TakeHeader(child) is { } header)
                    return header;

        return null;
    }

    private static bool HasSelectedFields(FrameworkElement element, HashSet<FrameworkElement> selected)
    {
        if (selected.Contains(element))
            return true;

        if (element is ScrollViewer { Content: FrameworkElement scrollContent } scroll && HasSelectedFields(scrollContent, selected))
        {
            scroll.Margin = new Thickness(0);
            scroll.VerticalScrollMode = ScrollMode.Disabled;
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            return true;
        }

        if (element is not Panel panel)
            return false;

        var visible = new List<FrameworkElement>();
        foreach (var child in panel.Children)
        {
            if (child is FrameworkElement field && HasSelectedFields(field, selected))
                visible.Add(field);
            else
                child.Visibility = Visibility.Collapsed;
        }

        if (panel is StackPanel stack)
            stack.Padding = stack.Margin = new Thickness(0);
        if (panel is Grid grid && visible.Count > 0)
        {
            grid.RowDefinitions.Clear();
            grid.ColumnDefinitions.Clear();
            grid.RowSpacing = 6;
            for (var i = 0; i < visible.Count; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });
                PlaceInCell(visible[i], i, 0);
            }
        }
        return visible.Count > 0;
    }

    private static void PlaceInCell(FrameworkElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        Grid.SetRowSpan(element, 1);
        Grid.SetColumnSpan(element, 1);
    }

    internal static void SetIcon(Button button, Symbol icon, string label)
    {
        button.MinWidth = 0;
        button.MinHeight = 32;
        button.Padding = new Thickness(6, 4, 6, 4);
        button.Content = new SymbolIcon(icon);
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
    }
}
