using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MedSystem.App.UI;

public sealed partial class RecordFieldsView : UserControl
{
    internal event Action<RecordFieldKey, Button, ContentControl>? EditRequested;

    public RecordFieldsView() => InitializeComponent();

    internal void Show(RecordDetails? details, bool canEdit = false) =>
        Fields.ItemsSource = details?.Fields.Select(field => new RecordFieldRow(field, canEdit)).ToArray();

    private void EditField_Click(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: RecordField { EditField: { } field }, Parent: Grid row } button
            && row.Children.OfType<ContentControl>().FirstOrDefault(control => control is not Button) is { } editor)
            EditRequested?.Invoke(field, button, editor);
    }
}

public sealed class RecordFieldRow(RecordField field, bool canEdit)
{
    private bool CanEdit => canEdit && Field.EditField != null;
    public RecordField Field { get; } = field;
    public Visibility ReadVisibility => CanEdit ? Visibility.Collapsed : Visibility.Visible;
    public Visibility EditVisibility => CanEdit ? Visibility.Visible : Visibility.Collapsed;
    public Thickness ReadPadding => canEdit ? new Thickness(8, 6, 8, 6) : new Thickness(0, 0, 0, 12);
    public string EditName => $"Изменить {Field.Label}: {Field.DisplayValue}";
}
