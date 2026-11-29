using System.Threading.Tasks;
using MedSystem.App.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace MedSystem.App.Pages;

public sealed partial class EmployeeCardPage : Page
{
    private readonly LatestLoad _loader = new();
    private long _employeeId;

    public EmployeeCardPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _employeeId = e.Parameter is long id ? id : 0;
        var employeeId = _employeeId;
        _ = _loader.RunAsync(async token =>
        {
            var details = await Task.Run(() => RecordDetails.Load(RecordKind.Employee, employeeId), token);
            token.ThrowIfCancellationRequested();
            if (details == null)
            {
                ErrorBar.Title = "Сотрудник не найден";
                ErrorBar.IsOpen = true;
                return;
            }

            TitleText.Text = details.Title;
            Details.Show(details);
            EditButton.IsEnabled = true;
        }, loading =>
        {
            LoadingRing.IsActive = loading;
            LoadingRing.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        }, ex =>
        {
            ErrorBar.Title = "Не удалось загрузить карточку сотрудника";
            ErrorBar.Message = ex.Message;
            ErrorBar.IsOpen = true;
        });
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _loader.Cancel();
        base.OnNavigatedFrom(e);
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack)
            Frame.GoBack();
        else
            Frame.Navigate(typeof(EmployeesPage));
    }

    private void Edit_Click(object sender, RoutedEventArgs e) =>
        Frame.Navigate(typeof(EmployeeFormPage), _employeeId);
}
