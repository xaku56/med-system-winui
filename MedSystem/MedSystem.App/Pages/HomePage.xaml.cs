using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using MedSystem.App.UI;
using MedSystem.Core;
using MedSystem.Data.Repositories;

namespace MedSystem.App.Pages
{
    public sealed partial class HomePage : Page
    {
        private CancellationTokenSource? _loadCancellation;
        private DashboardSnapshot? _lastSnapshot;

        public HomePage()
        {
            InitializeComponent();
            ActualThemeChanged += (_, _) => ApplyAttentionBadges();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _ = LoadDashboardAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _loadCancellation?.Cancel();
            base.OnNavigatedFrom(e);
        }

        private async Task LoadDashboardAsync()
        {
            _loadCancellation?.Cancel();
            var cancellation = new CancellationTokenSource();
            _loadCancellation = cancellation;
            DashboardProgress.IsActive = true;
            DashboardProgress.Visibility = Visibility.Visible;
            ErrorBar.IsOpen = false;

            try
            {
                var snapshot = await Task.Run(
                    () => DashboardRepository.GetSnapshot(MedicineRules.LowQuantityThreshold),
                    cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();

                _lastSnapshot = snapshot;
                EmployeesCount.Text = snapshot.Employees.ToString();
                StudentsCount.Text = snapshot.Students.ToString();
                MedicinesCount.Text = snapshot.Medicines.ToString();
                AppealsCount.Text = snapshot.Appeals.ToString();
                EmployeeAttentionText.Text =
                    $"Просрочено: {snapshot.ExpiredEmployees} · истекает: {snapshot.ExpiringEmployees}";
                StudentAttentionText.Text =
                    $"Просрочено: {snapshot.ExpiredStudents} · истекает: {snapshot.ExpiringStudents}";
                MedicineAttentionText.Text =
                    $"Мало: {snapshot.LowMedicines} · просрочено: {snapshot.ExpiredMedicines} · истекает: {snapshot.ExpiringMedicines}";
                TrashAttentionText.Text = $"Записей: {snapshot.Trash}";
                BackupStatusText.Text = snapshot.LatestBackupAt.HasValue
                    ? $"Последняя резервная копия: {snapshot.LatestBackupAt:dd.MM.yyyy HH:mm}"
                    : "Резервных копий пока нет";
                ApplyAttentionBadges();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                ErrorBar.Message = ex.Message;
                ErrorBar.IsOpen = true;
            }
            finally
            {
                if (ReferenceEquals(_loadCancellation, cancellation))
                {
                    _loadCancellation = null;
                    DashboardProgress.IsActive = false;
                    DashboardProgress.Visibility = Visibility.Collapsed;
                }
                cancellation.Dispose();
            }
        }

        private void ApplyAttentionBadges()
        {
            if (_lastSnapshot is not { } snapshot)
                return;

            var isDark = ActualTheme == ElementTheme.Dark;
            SetAttentionBadge(
                EmployeeAttentionBadge,
                EmployeeAttentionBadgeText,
                snapshot.ExpiredEmployees + snapshot.ExpiringEmployees,
                snapshot.ExpiredEmployees > 0,
                snapshot.ExpiringEmployees > 0,
                isDark);
            SetAttentionBadge(
                StudentAttentionBadge,
                StudentAttentionBadgeText,
                snapshot.ExpiredStudents + snapshot.ExpiringStudents,
                snapshot.ExpiredStudents > 0,
                snapshot.ExpiringStudents > 0,
                isDark);
            SetAttentionBadge(
                MedicineAttentionBadge,
                MedicineAttentionBadgeText,
                snapshot.ExpiredMedicines + snapshot.LowMedicines + snapshot.ExpiringMedicines,
                snapshot.ExpiredMedicines > 0,
                snapshot.LowMedicines > 0 || snapshot.ExpiringMedicines > 0,
                isDark);

            TrashAttentionBadgeText.Text = snapshot.Trash.ToString();
            TrashAttentionBadge.Visibility = snapshot.Trash > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static void SetAttentionBadge(
            Border badge,
            TextBlock label,
            long count,
            bool isCritical,
            bool isCaution,
            bool isDark)
        {
            if (count <= 0)
            {
                badge.Visibility = Visibility.Collapsed;
                return;
            }

            var (bg, fg) = Badges.For(isCritical, isCaution, isDark);
            badge.Background = bg;
            label.Foreground = fg;
            label.Text = count.ToString();
            badge.Visibility = Visibility.Visible;
        }

        // ── Быстрые действия ─────────────────────────────────────────

        private void AddEmployee_Click(object sender, RoutedEventArgs e) =>
            Frame.Navigate(typeof(EmployeeFormPage), 0L);

        private async void AddStudent_Click(object sender, RoutedEventArgs e)
        {
            if (GroupRepository.GetAll().Count == 0)
            {
                await Dialogs.MessageAsync(this, "Нет групп", "Сначала добавьте хотя бы одну учебную группу (раздел «Студенты» → «Группы»).");
                return;
            }
            Frame.Navigate(typeof(StudentFormPage), 0L);
        }

        private void AddMedicine_Click(object sender, RoutedEventArgs e) =>
            Frame.Navigate(typeof(MedicineFormPage), 0L);

        private void AddAppeal_Click(object sender, RoutedEventArgs e) =>
            Frame.Navigate(typeof(AppealFormPage), 0L);

        private void OpenEmployees_Click(object sender, RoutedEventArgs e) =>
            Frame.Navigate(typeof(EmployeesPage), new EmployeesPageParameters { StatusFilter = 0, ShowArchived = false });

        private void OpenEmployeeAttention_Click(object sender, RoutedEventArgs e)
        {
            var filter = _lastSnapshot is { ExpiredEmployees: > 0 } ? 1
                : _lastSnapshot is { ExpiringEmployees: > 0 } ? 2
                : 0;
            Frame.Navigate(typeof(EmployeesPage), new EmployeesPageParameters { StatusFilter = filter, ShowArchived = false });
        }

        private void OpenStudents_Click(object sender, RoutedEventArgs e) =>
            Frame.Navigate(typeof(StudentsPage), new StudentsPageParameters { StatusFilter = 0, ShowArchived = false });

        private void OpenStudentAttention_Click(object sender, RoutedEventArgs e)
        {
            var filter = _lastSnapshot is { ExpiredStudents: > 0 } ? 1
                : _lastSnapshot is { ExpiringStudents: > 0 } ? 2
                : 0;
            Frame.Navigate(typeof(StudentsPage), new StudentsPageParameters { StatusFilter = filter, ShowArchived = false });
        }

        private void OpenMedicines_Click(object sender, RoutedEventArgs e) =>
            Frame.Navigate(typeof(MedicinesPage), new MedicinesPageParameters { StatusFilter = 0 });

        private void OpenMedicineAttention_Click(object sender, RoutedEventArgs e)
        {
            var filter = _lastSnapshot is { ExpiredMedicines: > 0 } ? 3
                : _lastSnapshot is { LowMedicines: > 0 } ? 1
                : _lastSnapshot is { ExpiringMedicines: > 0 } ? 2
                : 0;
            Frame.Navigate(typeof(MedicinesPage), new MedicinesPageParameters { StatusFilter = filter });
        }

        private void OpenAppeals_Click(object sender, RoutedEventArgs e) =>
            Frame.Navigate(typeof(AppealsPage));

        private void OpenTrash_Click(object sender, RoutedEventArgs e) =>
            Frame.Navigate(typeof(TrashPage));
    }
}
