using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MedSystem.App.UI;
using MedSystem.Data;
using MedSystem.Data.Repositories;
using Windows.Storage.Pickers;

namespace MedSystem.App.Pages
{
    public sealed class BackupRow
    {
        public string FullPath { get; init; } = "";
        public string KindLabel { get; init; } = "";
        public string Details { get; init; } = "";
    }

    public sealed partial class SettingsPage : Page
    {
        private bool _loading;

        public SettingsPage()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _loading = true;
            ThemeRadios.SelectedIndex = ThemeHelper.Current switch
            {
                ElementTheme.Light => 1,
                ElementTheme.Dark => 2,
                _ => 0,
            };
            var retentionDays = TrashRepository.GetRetentionDays();
            NeverDeleteTrashCheckBox.IsChecked = retentionDays == 0;
            TrashRetentionBox.Value = retentionDays == 0
                ? TrashRepository.DefaultRetentionDays
                : retentionDays;
            TrashRetentionBox.IsEnabled = retentionDays != 0;
            _loading = false;
            var version = Windows.ApplicationModel.Package.Current.Id.Version;
            VersionText.Text = $"Версия: {version.Major}.{version.Minor}.{version.Build}.{version.Revision}";
            DbPathText.Text = $"База данных: {Db.DbPath}";
            UpdateBackupStatus();
        }

        private void NeverDeleteTrashCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading)
                return;

            TrashRetentionBox.IsEnabled = NeverDeleteTrashCheckBox.IsChecked != true;
        }

        private async void SaveTrashRetentionButton_Click(object sender, RoutedEventArgs e)
        {
            if (NeverDeleteTrashCheckBox.IsChecked != true &&
                (double.IsNaN(TrashRetentionBox.Value) ||
                 TrashRetentionBox.Value != Math.Truncate(TrashRetentionBox.Value)))
            {
                await Dialogs.MessageAsync(this, "Проверьте срок хранения", "Количество дней должно быть целым числом.");
                return;
            }

            var retentionDays = NeverDeleteTrashCheckBox.IsChecked == true
                ? 0
                : (int)TrashRetentionBox.Value;

            try
            {
                TrashRepository.SetRetentionDays(retentionDays);
                await Dialogs.MessageAsync(this,
                    "Настройки сохранены",
                    retentionDays == 0
                        ? "Автоматическая очистка корзины отключена."
                        : $"Записи будут храниться в корзине {retentionDays} дн.");
            }
            catch (Exception ex)
            {
                await Dialogs.MessageAsync(this, "Не удалось сохранить настройку", ex.Message);
            }
        }

        private void ThemeRadios_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading)
                return;

            ThemeHelper.Apply(ThemeRadios.SelectedIndex switch
            {
                1 => ElementTheme.Light,
                2 => ElementTheme.Dark,
                _ => ElementTheme.Default,
            });
        }

        private async void CreateBackupButton_Click(object sender, RoutedEventArgs e)
        {
            var picker = new FileSavePicker
            {
                SuggestedFileName = $"med_system_{DateTime.Now:yyyy-MM-dd_HH-mm}",
            };
            picker.FileTypeChoices.Add("База данных SQLite", new List<string> { ".db" });
            InitializePicker(picker);

            var file = await picker.PickSaveFileAsync();
            if (file == null)
                return;

            SetBackupBusy(true);
            try
            {
                await Task.Run(() => BackupService.CreateManualBackup(file.Path));
                UpdateBackupStatus();
                await Dialogs.MessageAsync(this, "Резервная копия создана", $"Копия сохранена:\n{file.Path}");
            }
            catch (Exception ex)
            {
                await Dialogs.MessageAsync(this, "Не удалось создать копию", ex.Message);
            }
            finally
            {
                SetBackupBusy(false);
            }
        }

        private async void RestoreBackupButton_Click(object sender, RoutedEventArgs e)
        {
            var picker = new FileOpenPicker();
            picker.FileTypeFilter.Add(".db");
            InitializePicker(picker);

            var file = await picker.PickSingleFileAsync();
            if (file == null)
                return;

            await RestoreFromPathAsync(file.Path);
        }

        private async void RestoreFromListButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: string path })
                await RestoreFromPathAsync(path);
        }

        private async Task RestoreFromPathAsync(string backupPath)
        {
            if (!await Dialogs.ConfirmAsync(this, "Восстановить базу данных?",
                "Текущая база будет сохранена в страховочную копию, затем заменена выбранной. После восстановления приложение закроется.", "Восстановить"))
                return;

            SetBackupBusy(true);
            try
            {
                var safetyBackup = await Task.Run(() => BackupService.RestoreBackup(backupPath));
                await Dialogs.MessageAsync(this,
                    "База восстановлена",
                    $"Перед восстановлением создана страховочная копия:\n{safetyBackup}\n\nПриложение сейчас закроется. Запустите его снова.");
                App.CurrentWindow?.Close();
            }
            catch (Exception ex)
            {
                await Dialogs.MessageAsync(this, "Не удалось восстановить базу", ex.Message);
            }
            finally
            {
                SetBackupBusy(false);
            }
        }

        private void UpdateBackupStatus()
        {
            var entries = BackupService.GetAvailableBackups();
            if (entries.Count == 0)
            {
                BackupStatusText.Text = "Внутренних копий пока нет.";
                BackupList.ItemsSource = null;
                BackupListHeader.Visibility = Visibility.Collapsed;
                BackupListBorder.Visibility = Visibility.Collapsed;
                return;
            }

            var latest = entries[0];
            BackupStatusText.Text = $"Последняя копия: {latest.CreatedAtLocal:dd.MM.yyyy HH:mm} ({latest.KindLabel})";
            BackupList.ItemsSource = entries.Select(entry => new BackupRow
            {
                FullPath = entry.FullPath,
                KindLabel = entry.KindLabel,
                Details = $"{entry.CreatedAtLocal:dd.MM.yyyy HH:mm} · {FormatSize(entry.SizeBytes)}",
            }).ToList();
            BackupListHeader.Visibility = Visibility.Visible;
            BackupListBorder.Visibility = Visibility.Visible;
        }

        private static string FormatSize(long bytes) => bytes switch
        {
            >= 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):0.#} МБ",
            >= 1024 => $"{Math.Max(1, bytes / 1024)} КБ",
            _ => $"{bytes} Б",
        };

        private void SetBackupBusy(bool isBusy)
        {
            CreateBackupButton.IsEnabled = !isBusy;
            RestoreBackupButton.IsEnabled = !isBusy;
            BackupList.IsEnabled = !isBusy;
            BackupProgress.IsActive = isBusy;
            BackupProgress.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
        }

        private void InitializePicker(object picker)
        {
            if (App.CurrentWindow == null)
                throw new InvalidOperationException("Главное окно приложения ещё не создано.");

            var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(App.CurrentWindow);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, windowHandle);
        }
    }
}
