using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using WindowsDaSiTool.ViewModels;
using WindowsDaSiTool.Views;

namespace WindowsDaSiTool;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainWindowViewModel();
            desktop.MainWindow = new MainWindow
            {
                DataContext = vm
            };

            // Only once the window stands: the dialog belongs to it.
            desktop.MainWindow.Opened += async (_, _) => await vm.ShowWhatsNewAfterUpdate();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
