using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MedSystem.Data.Repositories;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace MedSystem.App.UI;

internal sealed record QuickSearchSelection(RecordKind Kind, long Id, bool CreateAppeal = false);

internal static class QuickSearchDialog
{
    private sealed record SearchHit(RecordKind Kind, long Id, string TypeLabel, string Title, string Subtitle);

    public static async Task<QuickSearchSelection?> ShowAsync(XamlRoot xamlRoot)
    {
        var loader = new LatestLoad();
        QuickSearchSelection? chosen = null;

        var queryBox = new TextBox
        {
            PlaceholderText = "Введите ФИО, ОМС или название лекарства…",
        };

        var resultsList = new ListView
        {
            Height = 300,
            SelectionMode = ListViewSelectionMode.Single,
            IsItemClickEnabled = true,
        };

        var statusText = new TextBlock
        {
            Text = "Начните ввод для поиска по студентам, сотрудникам и лекарствам.",
            Opacity = 0.6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(16),
        };

        var progress = new ProgressRing
        {
            Width = 28,
            Height = 28,
            IsActive = false,
            Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var listHost = new Grid();
        listHost.Children.Add(resultsList);
        listHost.Children.Add(statusText);
        listHost.Children.Add(progress);

        var content = new StackPanel
        {
            Spacing = 12,
            Width = 460,
        };
        content.Children.Add(queryBox);
        content.Children.Add(listHost);

        var dialog = new ContentDialog
        {
            Title = "Быстрый поиск",
            Content = content,
            PrimaryButtonText = "Открыть",
            SecondaryButtonText = "+ Обращение",
            CloseButtonText = "Закрыть",
            IsPrimaryButtonEnabled = false,
            IsSecondaryButtonEnabled = false,
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = xamlRoot,
        };

        void SyncButtons()
        {
            var hit = resultsList.SelectedItem is ListViewItem { Tag: SearchHit h } ? h : null;
            dialog.IsPrimaryButtonEnabled = hit != null;
            dialog.IsSecondaryButtonEnabled = hit?.Kind == RecordKind.Student;
        }

        void RenderHits(IReadOnlyList<SearchHit> hits)
        {
            resultsList.Items.Clear();
            foreach (var hit in hits)
            {
                var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(0, 4, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var typeText = new TextBlock
                {
                    Text = hit.TypeLabel,
                    FontSize = 12,
                    Opacity = 0.6,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var info = new StackPanel { Spacing = 2 };
                info.Children.Add(new TextBlock
                {
                    Text = hit.Title,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                if (!string.IsNullOrWhiteSpace(hit.Subtitle))
                {
                    info.Children.Add(new TextBlock
                    {
                        Text = hit.Subtitle,
                        FontSize = 12,
                        Opacity = 0.65,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    });
                }

                Grid.SetColumn(typeText, 0);
                Grid.SetColumn(info, 1);
                row.Children.Add(typeText);
                row.Children.Add(info);

                resultsList.Items.Add(new ListViewItem
                {
                    Tag = hit,
                    Content = row,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                });
            }

            if (resultsList.Items.Count > 0)
            {
                resultsList.SelectedIndex = 0;
                statusText.Visibility = Visibility.Collapsed;
            }
            else
            {
                statusText.Text = "Ничего не найдено.";
                statusText.Visibility = Visibility.Visible;
            }
            SyncButtons();
        }

        void RunSearch()
        {
            var text = (queryBox.Text ?? "").Trim();
            if (text.Length == 0)
            {
                loader.Cancel();
                resultsList.Items.Clear();
                statusText.Text = "Начните ввод для поиска по студентам, сотрудникам и лекарствам.";
                statusText.Visibility = Visibility.Visible;
                SyncButtons();
                return;
            }

            _ = loader.RunAsync(async token =>
            {
                var hits = await Task.Run(() =>
                {
                    var list = new List<SearchHit>();
                    var students = StudentRepository.GetPage(new StudentPageRequest
                    {
                        SearchText = text,
                        Page = 1,
                        PageSize = 6,
                    });
                    foreach (var s in students.Items)
                        list.Add(new(RecordKind.Student, s.Id, "Студент", s.FullName, s.GroupName));

                    var employees = EmployeeRepository.GetPage(new EmployeePageRequest
                    {
                        SearchText = text,
                        Page = 1,
                        PageSize = 6,
                    });
                    foreach (var emp in employees.Items)
                        list.Add(new(RecordKind.Employee, emp.Id, "Сотрудник", emp.FullName, emp.Affiliation));

                    var medicines = MedicineRepository.GetPage(new MedicinePageRequest
                    {
                        SearchText = text,
                        Page = 1,
                        PageSize = 6,
                    });
                    foreach (var m in medicines.Items)
                        list.Add(new(RecordKind.Medicine, m.Id, "Лекарство", m.Name,
                            string.IsNullOrWhiteSpace(m.Dosage) ? $"Остаток: {m.Quantity}" : $"{m.Dosage} · остаток: {m.Quantity}"));

                    return list;
                }, token);
                token.ThrowIfCancellationRequested();
                RenderHits(hits);
            }, loading =>
            {
                progress.IsActive = loading;
                progress.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
                if (loading)
                    statusText.Visibility = Visibility.Collapsed;
            }, ex =>
            {
                resultsList.Items.Clear();
                statusText.Text = $"Ошибка поиска: {ex.Message}";
                statusText.Visibility = Visibility.Visible;
                SyncButtons();
            }, delayMilliseconds: 150);
        }

        queryBox.TextChanged += (_, _) => RunSearch();
        queryBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Down && resultsList.Items.Count > 0)
            {
                resultsList.SelectedIndex = Math.Min(resultsList.SelectedIndex + 1, resultsList.Items.Count - 1);
                e.Handled = true;
            }
            else if (e.Key == VirtualKey.Up && resultsList.Items.Count > 0)
            {
                resultsList.SelectedIndex = Math.Max(resultsList.SelectedIndex - 1, 0);
                e.Handled = true;
            }
        };

        resultsList.SelectionChanged += (_, _) => SyncButtons();
        resultsList.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is ListViewItem { Tag: SearchHit hit })
            {
                chosen = new QuickSearchSelection(hit.Kind, hit.Id);
                dialog.Hide();
            }
        };

        dialog.Opened += (_, _) => queryBox.Focus(FocusState.Programmatic);

        var result = await dialog.ShowAsync();
        loader.Cancel();

        if (chosen != null)
            return chosen;

        if (resultsList.SelectedItem is ListViewItem { Tag: SearchHit selected })
        {
            if (result == ContentDialogResult.Primary)
                return new QuickSearchSelection(selected.Kind, selected.Id);
            if (result == ContentDialogResult.Secondary && selected.Kind == RecordKind.Student)
                return new QuickSearchSelection(selected.Kind, selected.Id, CreateAppeal: true);
        }

        return null;
    }
}
