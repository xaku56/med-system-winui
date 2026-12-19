using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using MedSystem.App.Pages;
using MedSystem.App.UI;
using MedSystem.Data;
using MedSystem.Data.Repositories;
using Windows.Storage;
using Windows.System;

namespace MedSystem.App
{
    public sealed partial class MainWindow : Window
    {
        private const string PreviewOpenSetting = "PreviewPaneOpen";
        private readonly LatestLoad _previewLoader = new();
        private (RecordKind Kind, long Id, Type Page, object? Parameter)? _previewTarget;
        private object? _pageParameter;
        private RecordDetails? _displayedPreview;
        private object? _currentNavItem;
        private InlineEditRequest? _inlineEdit;
        private Button? _editedPreviewButton;
        private bool _previewPreferredOpen;
        private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _quickBackupTimer;

        internal event Action<bool>? PreviewVisibilityChanged;
        internal bool IsPreviewOpen => DetailsSplit.IsPaneOpen;

        public MainWindow()
        {
            InitializeComponent();
            PreviewFields.EditRequested += StartInlineEdit;
            RootLayout.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(RootLayout_PointerPressed), true);
            Title = "Медицинская система";

            // Mica-фон и контент под заголовком окна (Fluent Design)
            SystemBackdrop = new MicaBackdrop();
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);

            AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 820));

            // SettingsItem создаётся при применении шаблона NavigationView,
            // а в конструкторе он ещё null — переводим по событию Loaded.
            Nav.Loaded += (_, _) =>
            {
                if (Nav.SettingsItem is NavigationViewItem settingsItem)
                {
                    settingsItem.Content = "Настройки";
                    ToolTipService.SetToolTip(settingsItem, "Настройки");
                }
            };

            ThemeHelper.Initialize(this);
            _previewPreferredOpen = ApplicationData.Current.LocalSettings.Values[PreviewOpenSetting] is true;
            ApplyPreviewVisibility(false);
            ContentFrame.Navigate(typeof(HomePage));

            if (!string.IsNullOrWhiteSpace(App.StartupWarning))
            {
                StartupInfoBar.Title = "Резервное копирование";
                StartupInfoBar.Message = App.StartupWarning;
                StartupInfoBar.Severity = InfoBarSeverity.Warning;
                StartupInfoBar.IsOpen = true;
            }

            // Автоперевод групп на следующий курс (раз в год после 15 августа)
            DispatcherQueue.TryEnqueue(CheckAcademicYear);
            DispatcherQueue.TryEnqueue(CleanupTrash);

            // Фоновые частые точки отката (раз в 15 минут, только если БД менялась)
            _quickBackupTimer = DispatcherQueue.CreateTimer();
            _quickBackupTimer.Interval = BackupService.QuickBackupInterval;
            _quickBackupTimer.Tick += (_, _) => _ = RunQuickBackupAsync();
            _quickBackupTimer.Start();
            Closed += (_, _) => _quickBackupTimer.Stop();
        }

        private static async Task RunQuickBackupAsync()
        {
            try
            {
                await Task.Run(() => BackupService.CreateQuickBackupIfChanged());
            }
            catch
            {
                // Фоновая точка отката не должна прерывать работу оператора.
            }
        }

        private async void CleanupTrash()
        {
            try
            {
                await Task.Run(TrashRepository.PurgeExpired);
            }
            catch (Exception ex)
            {
                StartupInfoBar.Title = "Корзина";
                StartupInfoBar.Message = $"Не удалось выполнить автоматическую очистку: {ex.Message}";
                StartupInfoBar.Severity = InfoBarSeverity.Warning;
                StartupInfoBar.IsOpen = true;
            }
        }

        private async void CheckAcademicYear()
        {
            try
            {
                var count = await Task.Run(GroupRepository.CheckAndAutoIncrementGroups);
                if (count > 0)
                {
                    StartupInfoBar.Title = "Новый учебный год";
                    StartupInfoBar.Message =
                        $"Начался новый учебный год! Выполнено переводов и выпусков групп: {count}.";
                    StartupInfoBar.Severity = InfoBarSeverity.Informational;
                    StartupInfoBar.IsOpen = true;
                }
            }
            catch (Exception ex)
            {
                StartupInfoBar.Title = "Учебные группы";
                StartupInfoBar.Message = $"Не удалось проверить перевод на следующий курс: {ex.Message}";
                StartupInfoBar.Severity = InfoBarSeverity.Warning;
                StartupInfoBar.IsOpen = true;
            }
        }

        private void Nav_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
        {
            var pageType = args.IsSettingsInvoked
                ? typeof(SettingsPage)
                : GetPageType(args.InvokedItemContainer?.Tag as string);
            if (pageType != null && ContentFrame.CurrentSourcePageType != pageType)
                ContentFrame.Navigate(pageType);
        }

        private void ContentFrame_Navigating(object sender, NavigatingCancelEventArgs args)
        {
            if (KeepInlineEditor())
            {
                args.Cancel = true;
                DispatcherQueue.TryEnqueue(() => Nav.SelectedItem = _currentNavItem);
                return;
            }
        }

        private void ContentFrame_Navigated(object sender, NavigationEventArgs args)
        {
            _pageParameter = args.Parameter;
            ApplyPreviewVisibility(_previewPreferredOpen && SupportsPreview(args.SourcePageType));
            RefreshPreview(resetContent: true);
            var selected = args.SourcePageType == typeof(SettingsPage)
                ? Nav.SettingsItem
                : Nav.MenuItems.OfType<NavigationViewItem>()
                    .FirstOrDefault(item => GetPageType(item.Tag as string) == args.SourcePageType);
            if (selected != null)
            {
                _currentNavItem = selected;
                Nav.SelectedItem = selected;
            }
        }

        private static bool SupportsPreview(Type? page) =>
            page == typeof(EmployeesPage)
            || page == typeof(StudentsPage)
            || page == typeof(MedicinesPage)
            || page == typeof(AppealsPage)
            || page == typeof(JournalPage)
            || page == typeof(StudentCardPage);

        private static Type? GetPageType(string? tag) => tag switch
        {
            "home" => typeof(HomePage),
            "employees" => typeof(EmployeesPage),
            "students" => typeof(StudentsPage),
            "medicines" => typeof(MedicinesPage),
            "appeals" => typeof(AppealsPage),
            "journal" => typeof(JournalPage),
            "trash" => typeof(TrashPage),
            _ => null,
        };

        private bool _quickSearchOpen;

        private void SearchShortcut_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (ContentFrame.Content is IPageShortcuts page)
            {
                page.FocusSearch();
                args.Handled = true;
            }
        }

        private void NewRecordShortcut_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            if (!KeepInlineEditor() && ContentFrame.Content is IPageShortcuts page)
            {
                page.CreateNew();
                args.Handled = true;
            }
        }

        private async void QuickSearchShortcut_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
        {
            args.Handled = true;
            if (_quickSearchOpen || RootLayout.XamlRoot == null || KeepInlineEditor())
                return;

            _quickSearchOpen = true;
            try
            {
                var selection = await QuickSearchDialog.ShowAsync(RootLayout.XamlRoot);
                if (selection == null)
                    return;

                if (selection.CreateAppeal && selection.Kind == RecordKind.Student)
                {
                    ContentFrame.Navigate(typeof(AppealFormPage), new NewAppealForStudent { StudentId = selection.Id });
                    return;
                }

                switch (selection.Kind)
                {
                    case RecordKind.Student:
                        ContentFrame.Navigate(typeof(StudentCardPage), selection.Id);
                        break;
                    case RecordKind.Employee:
                        ContentFrame.Navigate(typeof(EmployeeCardPage), selection.Id);
                        break;
                    case RecordKind.Medicine:
                        ContentFrame.Navigate(typeof(MedicineFormPage), selection.Id);
                        break;
                }
            }
            finally
            {
                _quickSearchOpen = false;
            }
        }

        private void RootLayout_KeyDown(object sender, KeyRoutedEventArgs args)
        {
            if (args.Key != VirtualKey.Escape || args.KeyStatus.WasKeyDown)
                return;

            if (_inlineEdit is { } edit)
            {
                args.Handled = true;
                if (!edit.IsSaving)
                    CompleteInlineEdit(false);
                return;
            }

            if (ContentFrame.CanGoBack)
            {
                args.Handled = true;
                ContentFrame.GoBack();
            }
        }

        private void RootLayout_PointerPressed(object sender, PointerRoutedEventArgs args)
        {
            switch (args.GetCurrentPoint(RootLayout).Properties.PointerUpdateKind)
            {
                case PointerUpdateKind.XButton1Pressed when ContentFrame.CanGoBack:
                    args.Handled = true;
                    ContentFrame.GoBack();
                    break;
                case PointerUpdateKind.XButton2Pressed when ContentFrame.CanGoForward:
                    args.Handled = true;
                    ContentFrame.GoForward();
                    break;
            }
        }

        private void DetailsSplit_SizeChanged(object sender, SizeChangedEventArgs args)
        {
            DetailsSplit.OpenPaneLength = Math.Min(340, args.NewSize.Width * 0.40);
        }

        internal void ShowPreview(RecordKind kind, long id)
        {
            if (ContentFrame.CurrentSourcePageType is not { } page)
                return;

            if (KeepInlineEditor())
                return;

            _previewTarget = (kind, id, page, _pageParameter);
            RefreshPreview(resetContent: true);
        }

        private bool IsPreviewContext(RecordKind kind, long id, Type originPage, object? originParameter)
        {
            var page = ContentFrame.CurrentSourcePageType;
            return (page == originPage && Equals(_pageParameter, originParameter))
                || (_pageParameter is long recordId && recordId == id
                    && (page == GetEditorPage(kind) || page == GetCardPage(kind)));
        }

        internal void RefreshPreview(bool resetContent = false)
        {
            if (_inlineEdit != null)
                return;

            _previewLoader.Cancel();
            PreviewError.Visibility = Visibility.Collapsed;

            if (!DetailsSplit.IsPaneOpen)
            {
                ClearPreview();
                return;
            }

            if (_previewTarget is not { } target || !IsPreviewContext(target.Kind, target.Id, target.Page, target.Parameter))
            {
                ClearPreview();
                ShowPreviewError("Выберите запись для просмотра.");
                return;
            }

            var (kind, id, _, _) = target;
            if (resetContent)
            {
                ClearPreview();
                PreviewScroll.ChangeView(null, 0, null, true);
            }

            _ = _previewLoader.RunAsync(async token =>
            {
                (RecordDetails? Details, long? AppealStudentId, long? MedicineQuantity) loaded;
                try
                {
                    loaded = await Task.Run(() =>
                    {
                        var details = RecordDetails.Load(kind, id);
                        long? appealStudentId = kind == RecordKind.Appeal
                            ? AppealRepository.GetById(id)?.StudentId
                            : null;
                        long? medicineQuantity = kind == RecordKind.Medicine
                            ? MedicineRepository.GetById(id)?.Quantity
                            : null;
                        return (details, appealStudentId, medicineQuantity);
                    }, token);
                }
                catch (Exception) when (token.IsCancellationRequested)
                {
                    return;
                }
                token.ThrowIfCancellationRequested();

                if (loaded.Details == null)
                {
                    ClearPreview();
                    ShowPreviewError("Запись не найдена.");
                    return;
                }

                _displayedPreview = loaded.Details;
                var canEdit = ContentFrame.CurrentSourcePageType == target.Page;
                ShowPreviewTitle(loaded.Details.Title, canEdit);
                BuildPreviewActions(kind, id, loaded.AppealStudentId, loaded.MedicineQuantity);
                PreviewFields.Show(loaded.Details, canEdit, isPreview: true);
            }, loading =>
            {
                var showProgress = loading && _displayedPreview == null;
                PreviewProgress.IsActive = showProgress;
                PreviewProgress.Visibility = showProgress ? Visibility.Visible : Visibility.Collapsed;
            }, ex =>
            {
                ClearPreview();
                ShowPreviewError($"Не удалось открыть запись. {ex.Message}");
            });
        }

        private void ClearPreview()
        {
            _displayedPreview = null;
            ShowPreviewTitle("Предпросмотр", canEdit: false);
            PreviewActions.Children.Clear();
            PreviewActions.Visibility = Visibility.Collapsed;
            PreviewFields.Show(null, isPreview: true);
        }

        private void BuildPreviewActions(RecordKind kind, long id, long? appealStudentId, long? medicineQuantity)
        {
            PreviewActions.Children.Clear();

            switch (kind)
            {
                case RecordKind.Student:
                    PreviewActions.Children.Add(CreatePreviewAction("+ Обращение", isAccent: true,
                        () => NavigateFromPreview(typeof(AppealFormPage), new NewAppealForStudent { StudentId = id })));
                    PreviewActions.Children.Add(CreatePreviewAction("Карточка", isAccent: false,
                        () => NavigateFromPreview(typeof(StudentCardPage), id)));
                    break;
                case RecordKind.Employee:
                    PreviewActions.Children.Add(CreatePreviewAction("Карточка", isAccent: false,
                        () => NavigateFromPreview(typeof(EmployeeCardPage), id)));
                    PreviewActions.Children.Add(CreatePreviewAction("Изменить", isAccent: false,
                        () => NavigateFromPreview(typeof(EmployeeFormPage), id)));
                    break;
                case RecordKind.Medicine:
                    var minusBtn = CreatePreviewAction("−1", isAccent: false, () => _ = AdjustMedicineQuantityAsync(id, -1));
                    minusBtn.IsEnabled = medicineQuantity is > 0;
                    ToolTipService.SetToolTip(minusBtn, "Списать 1 шт.");
                    var plusBtn = CreatePreviewAction("+1", isAccent: false, () => _ = AdjustMedicineQuantityAsync(id, 1));
                    ToolTipService.SetToolTip(plusBtn, "Добавить 1 шт.");
                    PreviewActions.Children.Add(minusBtn);
                    PreviewActions.Children.Add(plusBtn);
                    PreviewActions.Children.Add(CreatePreviewAction("Изменить", isAccent: false,
                        () => NavigateFromPreview(typeof(MedicineFormPage), id)));
                    break;
                case RecordKind.Appeal:
                    PreviewActions.Children.Add(CreatePreviewAction("Открыть", isAccent: false,
                        () => NavigateFromPreview(typeof(AppealFormPage), id)));
                    if (appealStudentId is > 0 && ContentFrame.CurrentSourcePageType != typeof(StudentCardPage))
                    {
                        PreviewActions.Children.Add(CreatePreviewAction("Студент", isAccent: false,
                            () => NavigateFromPreview(typeof(StudentCardPage), appealStudentId.Value)));
                    }
                    break;
            }

            PreviewActions.Visibility = PreviewActions.Children.Count > 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private Button CreatePreviewAction(string text, bool isAccent, Action onClick)
        {
            var button = new Button
            {
                Content = text,
                Padding = new Thickness(10, 4, 10, 4),
            };
            if (isAccent && Application.Current.Resources.TryGetValue("AccentButtonStyle", out var style) && style is Style accentStyle)
                button.Style = accentStyle;
            button.Click += (_, _) => onClick();
            return button;
        }

        private void NavigateFromPreview(Type pageType, object parameter)
        {
            if (KeepInlineEditor())
                return;

            ContentFrame.Navigate(pageType, parameter);
        }

        private async Task AdjustMedicineQuantityAsync(long id, long delta)
        {
            if (KeepInlineEditor())
                return;

            try
            {
                var updated = await Task.Run(() =>
                {
                    if (MedicineRepository.GetById(id) is not { } medicine)
                        return false;
                    var next = medicine.Quantity + delta;
                    if (next < 0)
                        return false;
                    return MedicineRepository.UpdateStock(id, next, medicine.ExpirationDate);
                });
                if (!updated)
                    return;

                if (ContentFrame.Content is IRecordRefresh page)
                    page.RefreshRecords();
                else
                    RefreshPreview();
            }
            catch (Exception ex)
            {
                ShowPreviewError($"Не удалось изменить количество. {ex.Message}");
            }
        }

        private void ShowPreviewError(string message)
        {
            PreviewError.Text = message;
            PreviewError.Visibility = Visibility.Visible;
        }

        internal void SetPreviewOpen(bool open)
        {
            if (KeepInlineEditor())
                return;

            _previewPreferredOpen = open;
            ApplicationData.Current.LocalSettings.Values[PreviewOpenSetting] = open;
            ApplyPreviewVisibility(open && SupportsPreview(ContentFrame.CurrentSourcePageType));
            RefreshPreview();
        }

        private void ApplyPreviewVisibility(bool open)
        {
            DetailsSplit.IsPaneOpen = open;
            CenterSurface.CornerRadius = new CornerRadius(8, open ? 8 : 0, 0, 0);
            CenterSurface.BorderThickness = new Thickness(1, 1, open ? 1 : 0, 0);
            PreviewVisibilityChanged?.Invoke(open);
        }

        private void ClosePreview_Click(object sender, RoutedEventArgs args) => SetPreviewOpen(false);

        private void ShowPreviewTitle(string title, bool canEdit)
        {
            PreviewTitle.Text = title;
            PreviewTitle.Visibility = canEdit ? Visibility.Collapsed : Visibility.Visible;
            PreviewTitleEditText.Text = title;
            PreviewTitleEdit.Visibility = canEdit ? Visibility.Visible : Visibility.Collapsed;
        }

        private void PreviewTitleEdit_Click(object sender, RoutedEventArgs args)
        {
            if (_displayedPreview is { } details)
                StartInlineEdit(details.TitleField, PreviewTitleEdit, PreviewTitleEditor);
        }

        private void PreviewTitleEdit_PointerEntered(object sender, PointerRoutedEventArgs e) =>
            PreviewTitleEditIcon.Opacity = 0.9;

        private void PreviewTitleEdit_PointerExited(object sender, PointerRoutedEventArgs e) =>
            PreviewTitleEditIcon.Opacity = 0.3;

        private void StartInlineEdit(RecordFieldKey field, Button fieldButton, ContentControl host)
        {
            if (_previewTarget is not { } target || _displayedPreview == null
                || ContentFrame.CurrentSourcePageType != target.Page || KeepInlineEditor())
                return;

            _previewLoader.Cancel();
            var request = new InlineEditRequest(target.Id, field, host, CompleteInlineEdit);
            _inlineEdit = request;
            _editedPreviewButton = fieldButton;
            host.Visibility = Visibility.Visible;
            fieldButton.Visibility = Visibility.Collapsed;
            try
            {
                switch (target.Kind)
                {
                    case RecordKind.Employee: new EmployeeFormPage().ShowInlineEdit(request); break;
                    case RecordKind.Student: new StudentFormPage().ShowInlineEdit(request); break;
                    case RecordKind.Medicine: new MedicineFormPage().ShowInlineEdit(request); break;
                    case RecordKind.Appeal: new AppealFormPage().ShowInlineEdit(request); break;
                }
            }
            catch (Exception ex)
            {
                request.ShowError($"Не удалось открыть редактор поля. {ex.Message}");
            }
        }

        private bool KeepInlineEditor()
        {
            if (_inlineEdit is not { } edit)
                return false;

            if (!edit.IsSaving && !edit.HasChanges)
            {
                CompleteInlineEdit(false, restoreFocus: false);
                return false;
            }

            edit.ShowPendingEdit();
            return true;
        }

        private void CompleteInlineEdit(bool saved) => CompleteInlineEdit(saved, restoreFocus: true);

        private void CompleteInlineEdit(bool saved, bool restoreFocus)
        {
            if (_inlineEdit is not { } edit)
                return;

            _inlineEdit = null;
            edit.Host.Content = null;
            edit.Host.Visibility = Visibility.Collapsed;
            if (_editedPreviewButton is { } fieldButton)
            {
                _editedPreviewButton = null;
                fieldButton.Visibility = Visibility.Visible;
                if (!saved && restoreFocus)
                    fieldButton.Focus(FocusState.Programmatic);
            }

            if (!saved)
                return;

            if (ContentFrame.Content is IRecordRefresh page)
                page.RefreshRecords();
            else
                RefreshPreview();
        }

        private static Type? GetCardPage(RecordKind kind) => kind switch
        {
            RecordKind.Employee => typeof(EmployeeCardPage),
            RecordKind.Student => typeof(StudentCardPage),
            _ => null,
        };

        private static Type? GetEditorPage(RecordKind kind) => kind switch
        {
            RecordKind.Employee => typeof(EmployeeFormPage),
            RecordKind.Student => typeof(StudentFormPage),
            RecordKind.Medicine => typeof(MedicineFormPage),
            RecordKind.Appeal => typeof(AppealFormPage),
            _ => null,
        };
    }
}
