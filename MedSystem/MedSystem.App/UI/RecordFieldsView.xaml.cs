using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace MedSystem.App.UI;

public sealed partial class RecordFieldsView : UserControl
{
    internal event Action<RecordFieldKey, Button, ContentControl>? EditRequested;

    public RecordFieldsView() => InitializeComponent();

    internal void Show(RecordDetails? details, bool canEdit = false, bool isPreview = false) =>
        Fields.ItemsSource = details?.Fields.Select(field => new RecordFieldRow(field, canEdit, isPreview)).ToArray();

    private void EditField_Click(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: RecordField { EditField: { } field }, Parent: Grid row } button
            && row.Children.OfType<ContentControl>().FirstOrDefault(control => control is not Button) is { } editor)
            EditRequested?.Invoke(field, button, editor);
    }

    private void EditField_PointerEntered(object sender, PointerRoutedEventArgs e) => SetEditIconOpacity(sender, 0.9);

    private void EditField_PointerExited(object sender, PointerRoutedEventArgs e) => SetEditIconOpacity(sender, 0.3);

    private static void SetEditIconOpacity(object sender, double opacity)
    {
        if (sender is Button { Content: Grid grid }
            && grid.Children.OfType<FontIcon>().FirstOrDefault() is { } icon)
            icon.Opacity = opacity;
    }
}

public sealed class RecordFieldRow(RecordField field, bool canEdit, bool isPreview)
{
    private bool CanEdit => canEdit && Field.EditField != null;
    public RecordField Field { get; } = field;
    public Visibility ReadVisibility => CanEdit ? Visibility.Collapsed : Visibility.Visible;
    public Visibility EditVisibility => CanEdit ? Visibility.Visible : Visibility.Collapsed;
    public Thickness ReadPadding => (canEdit || isPreview) ? new Thickness(8, 6, 8, 6) : new Thickness(0, 0, 0, 12);
    public string EditName => $"Изменить {Field.Label}: {Field.DisplayValue}";
}
