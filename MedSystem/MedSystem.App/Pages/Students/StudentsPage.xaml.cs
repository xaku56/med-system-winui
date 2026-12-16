using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.IO;
using Microsoft.Windows.Storage.Pickers;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using MedSystem.App.UI;
using MedSystem.Core;
using MedSystem.Core.Models;
using MedSystem.Data.Repositories;

namespace MedSystem.App.Pages
{
    public sealed class StudentsPageParameters
    {
        public long GroupId { get; init; }
        public bool ShowArchived { get; init; }
        public int? StatusFilter { get; init; }
    }

    public class StudentRow
    {
        public long Id { get; set; }
        public string FullName { get; set; } = "";
        public string GroupName { get; set; } = "";
        public string ArchiveReason { get; set; } = "";
        public string MedicalExam { get; set; } = "";
        public string Fluorography { get; set; } = "";
        public string Dispensary { get; set; } = "";
        public Visibility ArchiveVisibility { get; set; }
        public Visibility RestoreVisibility { get; set; }
        public Microsoft.UI.Xaml.Media.Brush MedicalExamBg { get; set; } = Badges.TransparentBg;
        public Microsoft.UI.Xaml.Media.Brush MedicalExamFg { get; set; } = Badges.NormalFg;
        public Microsoft.UI.Xaml.Media.Brush FluorographyBg { get; set; } = Badges.TransparentBg;
        public Microsoft.UI.Xaml.Media.Brush FluorographyFg { get; set; } = Badges.NormalFg;
    }

    public sealed partial class StudentsPage : Page, IRecordRefresh, IPageShortcuts
    {
        private const int PageSize = Pagination.DefaultPageSize;

        private List<Group> _groupOptions = new();
        private long _selectedGroupId;
        private long _totalCount;
        private int _page = 1;
        private bool _suppressFilterChange;
        private bool _isPageActive;
        private readonly LatestLoad _loader = new();
        public ObservableCollection<StudentRow> Rows { get; } = new();

        public StudentsPage()
        {
            InitializeComponent();
            // Страница кэшируется: поиск и фильтр сохраняются между переходами,
            // данные всё равно перезагружаются в OnNavigatedTo
            NavigationCacheMode = NavigationCacheMode.Required;
            StudentsList.ItemsSource = Rows;
        }

        void IRecordRefresh.RefreshRecords() => _ = LoadDataAsync();

        void IPageShortcuts.FocusSearch()
        {
            SearchBox.Focus(FocusState.Programmatic);
            SearchBox.SelectAll();
        }

        void IPageShortcuts.CreateNew() => Frame.Navigate(typeof(StudentFormPage), 0L);

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _isPageActive = true;
            _suppressFilterChange = true;
            long? requestedGroupId = e.Parameter is long groupId ? groupId : null;
            if (e.Parameter is StudentsPageParameters parameters)
            {
                LifecycleBox.SelectedIndex = parameters.ShowArchived ? 1 : 0;
                if (parameters.StatusFilter is { } filter)
                    FilterBox.SelectedIndex = filter;
                requestedGroupId = parameters.GroupId;
            }
            LoadGroupFilter(requestedGroupId);
            _suppressFilterChange = false;
            _page = 1;
            _ = LoadDataAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _isPageActive = false;
            _loader.Cancel();
            base.OnNavigatedFrom(e);
        }

        private void LoadGroupFilter(long? requestedGroupId)
        {
            _groupOptions = GroupRepository.GetAll(archived: LifecycleBox.SelectedIndex == 1);
            _groupOptions.Insert(0, new Group { Id = -1, Name = "Без группы" });

            if (requestedGroupId.HasValue)
                SelectGroup(requestedGroupId.Value);
            else if (_selectedGroupId != 0)
                SelectGroup(_selectedGroupId);
            else
                UpdateGroupSuggestions(GroupFilterBox.Text);
        }

        private Task LoadDataAsync(bool debounce = false)
        {
            (App.CurrentWindow as MainWindow)?.RefreshPreview();
            if (!_isPageActive || SearchBox == null)
                return Task.CompletedTask;

            return _loader.RunAsync(async token =>
            {
                ErrorBar.IsOpen = false;
                var request = new StudentPageRequest
                {
                    SearchText = SearchBox.Text ?? "",
                    GroupId = _selectedGroupId,
                    GroupSearchText = _selectedGroupId == 0 ? GroupFilterBox.Text ?? "" : "",
                    StatusFilter = FilterBox.SelectedIndex,
                    Archived = LifecycleBox.SelectedIndex == 1,
                    Page = _page,
                    PageSize = PageSize,
                };
                var result = await Task.Run(
                    () => StudentRepository.GetPage(request), token);
                token.ThrowIfCancellationRequested();

                _page = result.Page;
                _totalCount = result.TotalCount;
                var showArchived = request.Archived;
                var dark = ActualTheme == Microsoft.UI.Xaml.ElementTheme.Dark;
                Rows.Clear();
                foreach (var student in result.Items)
                    Rows.Add(CreateRow(student, showArchived, dark));

                AddButton.IsEnabled = !showArchived;
                ImportButton.IsEnabled = !showArchived;
                UpdatePagination();
            }, SetLoading, ex =>
            {
                ErrorBar.Message = $"Не удалось загрузить студентов. {ex.Message}";
                ErrorBar.IsOpen = true;
            }, debounce ? 300 : 0);
        }

        private static StudentRow CreateRow(Student s, bool showArchived, bool dark)
        {
            var medStatus = ExpirationRules.GetSingleCheckupStatus(s.MedicalExamDate);
            var fluStatus = ExpirationRules.GetSingleCheckupStatus(s.FluorographyDate);
            var (medBg, medFg) = Badges.For(medStatus.IsExpired, medStatus.IsExpiring, dark);
            var (fluBg, fluFg) = Badges.For(fluStatus.IsExpired, fluStatus.IsExpiring, dark);
            return new StudentRow
            {
                Id = s.Id,
                FullName = s.FullName,
                GroupName = s.GroupName,
                ArchiveReason = string.IsNullOrWhiteSpace(s.ArchiveReason)
                    ? "Причина не указана"
                    : $"Причина: {s.ArchiveReason}",
                MedicalExam = s.MedicalExamDate,
                Fluorography = s.FluorographyDate,
                Dispensary = s.DispensaryDisplay,
                ArchiveVisibility = showArchived ? Visibility.Collapsed : Visibility.Visible,
                RestoreVisibility = showArchived ? Visibility.Visible : Visibility.Collapsed,
                MedicalExamBg = medBg,
                MedicalExamFg = medFg,
                FluorographyBg = fluBg,
                FluorographyFg = fluFg,
            };
        }

        private void SetLoading(bool isLoading)
        {
            LoadingRing.IsActive = isLoading;
            LoadingRing.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
            if (isLoading)
            {
                PreviousPageButton.IsEnabled = false;
                NextPageButton.IsEnabled = false;
            }
            else
            {
                UpdatePagination();
            }
        }

        private void UpdatePagination()
        {
            var totalPages = Pagination.GetTotalPages(_totalCount, PageSize);
            var first = _totalCount == 0 ? 0 : (_page - 1) * PageSize + 1;
            var last = Math.Min((long)_page * PageSize, _totalCount);
            CountText.Text = $"Найдено: {_totalCount}";
            PageText.Text = _totalCount == 0
                ? "Нет записей"
                : $"{first}–{last} из {_totalCount} · страница {_page} из {totalPages}";
            PreviousPageButton.IsEnabled = _page > 1;
            NextPageButton.IsEnabled = _page < totalPages;
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressFilterChange || !_isPageActive)
                return;
            _page = 1;
            _ = LoadDataAsync(debounce: true);
        }

        private void GroupFilterBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
                return;

            _selectedGroupId = 0;
            UpdateGroupSuggestions(sender.Text);
            _page = 1;
            _ = LoadDataAsync(debounce: true);
        }

        private void GroupFilterBox_SuggestionChosen(
            AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
        {
            if (args.SelectedItem is Group group)
                SelectGroup(group.Id);
        }

        private void GroupFilterBox_QuerySubmitted(
            AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        {
            if (args.ChosenSuggestion is Group group)
            {
                SelectGroup(group.Id);
                return;
            }

            var exactMatch = _groupOptions.FirstOrDefault(g =>
                string.Equals(g.Name, sender.Text.Trim(), StringComparison.OrdinalIgnoreCase));
            if (exactMatch != null)
                SelectGroup(exactMatch.Id);
            else
            {
                _page = 1;
                _ = LoadDataAsync();
            }
        }

        private void UpdateGroupSuggestions(string? query)
        {
            var text = query?.Trim() ?? "";
            GroupFilterBox.ItemsSource = string.IsNullOrEmpty(text)
                ? null
                : _groupOptions.Where(g =>
                    g.Name.Contains(text, StringComparison.OrdinalIgnoreCase)).Take(20).ToList();
        }

        private void SelectGroup(long groupId)
        {
            var group = _groupOptions.FirstOrDefault(g => g.Id == groupId);
            _selectedGroupId = group?.Id ?? 0;
            GroupFilterBox.Text = group?.Name ?? "";
            GroupFilterBox.ItemsSource = null;
            if (!_suppressFilterChange && _isPageActive)
            {
                _page = 1;
                _ = LoadDataAsync();
            }
        }

        private void FilterBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressFilterChange || !_isPageActive)
                return;
            _page = 1;
            _ = LoadDataAsync();
        }

        private void LifecycleBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressFilterChange || GroupFilterBox == null || !_isPageActive)
                return;

            _suppressFilterChange = true;
            _selectedGroupId = 0;
            GroupFilterBox.Text = "";
            LoadGroupFilter(null);
            _suppressFilterChange = false;
            _page = 1;
            _ = LoadDataAsync();
        }

        private async void PreviousPageButton_Click(object sender, RoutedEventArgs e)
        {
            if (_page <= 1)
                return;
            _page--;
            await LoadDataAsync();
        }

        private async void NextPageButton_Click(object sender, RoutedEventArgs e)
        {
            var totalPages = Pagination.GetTotalPages(_totalCount, PageSize);
            if (_page >= totalPages)
                return;
            _page++;
            await LoadDataAsync();
        }

        // ── Действия ─────────────────────────────────────────────────

        private async void ImportButton_Click(object sender, RoutedEventArgs e)
        {
            if (App.CurrentWindow == null) return;
            ImportButton.IsEnabled = false;
            try
            {
                var picker = new FileOpenPicker(App.CurrentWindow.AppWindow.Id);
                picker.FileTypeFilter.Add(".docx");
                var file = await picker.PickSingleFileAsync();
                if (file == null || !_isPageActive) return;
                var preview = await Task.Run(() =>
                {
                    using var stream = File.OpenRead(file.Path);
                    return new StudentImport(StudentDocxReader.Read(stream));
                });
                if (!_isPageActive) return;
                var dialog = new StudentImportDialog(this, preview, _groupOptions.Where(g => g.Id > 0).Select(g => g.Name).ToList());
                await dialog.ShowAsync();
                if (dialog.Imported > 0 && _isPageActive)
                {
                    LoadGroupFilter(null);
                    await LoadDataAsync();
                    await Dialogs.MessageAsync(this, "Импорт завершён", $"Добавлено студентов: {dialog.Imported}.");
                }
            }
            catch (Exception ex)
            {
                if (_isPageActive) await Dialogs.MessageAsync(this, "Не удалось выполнить импорт", ex.Message);
            }
            finally
            {
                ImportButton.IsEnabled = LifecycleBox.SelectedIndex != 1;
            }
        }

        private void AddButton_Click(object sender, RoutedEventArgs e) =>
            Frame.Navigate(typeof(StudentFormPage), 0L);

        private void GroupsButton_Click(object sender, RoutedEventArgs e) =>
            Frame.Navigate(typeof(GroupsPage));

        private void StudentsList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is StudentRow row)
                (App.CurrentWindow as MainWindow)?.ShowPreview(RecordKind.Student, row.Id);
        }

        private void StudentsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (StudentsList.SelectedItem is StudentRow row)
                (App.CurrentWindow as MainWindow)?.ShowPreview(RecordKind.Student, row.Id);
        }

        private void StudentsList_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == Windows.System.VirtualKey.Enter && StudentsList.SelectedItem is StudentRow row)
            {
                e.Handled = true;
                Frame.Navigate(typeof(StudentCardPage), row.Id);
            }
        }

        private void StudentsList_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (StudentsList.SelectedItem is StudentRow row)
                Frame.Navigate(typeof(StudentCardPage), row.Id);
        }

        private void OpenMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: long id })
                Frame.Navigate(typeof(StudentCardPage), id);
        }

        private void EditMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: long id })
                Frame.Navigate(typeof(StudentFormPage), id);
        }

        private async void ArchiveMenuItem_Click(object sender, RoutedEventArgs e)
        {
            await RecordAction.RunAsync(async () =>
            {
                if (sender is not FrameworkElement { Tag: long id })
                    return;

                var reason = await Dialogs.ArchiveReasonAsync(this, "Архивировать студента?",
                    new[] { "Не указано", "Выпуск", "Отчисление", "Перевод", "Другое" });
                if (reason != null)
                {
                    StudentRepository.Archive(id, reason);
                    await LoadDataAsync();
                }
            }, ex => Dialogs.MessageAsync(this, "Не удалось архивировать студента", ex.Message));
        }

        private async void RestoreArchiveMenuItem_Click(object sender, RoutedEventArgs e)
        {
            await RecordAction.RunAsync(async () =>
            {
                if (sender is FrameworkElement { Tag: long id })
                {
                    StudentRepository.RestoreFromArchive(id);
                    await LoadDataAsync();
                }
            }, ex => Dialogs.MessageAsync(this, "Не удалось восстановить студента из архива", ex.Message));
        }

        private async void DeleteMenuItem_Click(object sender, RoutedEventArgs e)
        {
            await RecordAction.RunAsync(async () =>
            {
                if (sender is not FrameworkElement { Tag: long id })
                    return;

                var row = Rows.FirstOrDefault(r => r.Id == id);
                if (await Dialogs.ConfirmAsync(this, "Перемещение в корзину",
                    $"Переместить студента «{row?.FullName}» в корзину?", "В корзину"))
                {
                    StudentRepository.MoveToTrash(id);
                    await LoadDataAsync();
                }
            }, ex => Dialogs.MessageAsync(this, "Не удалось переместить студента в корзину", ex.Message));
        }
    }
}
