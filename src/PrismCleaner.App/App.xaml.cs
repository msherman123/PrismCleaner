using System.Windows;

namespace PrismCleaner.App;

public partial class App : Application
{
    public App() => DispatcherUnhandledException += (_, e) =>
    {
        MessageBox.Show("Something went wrong, and Prism Cleaner has to close. History shows anything it had already removed.\n\n" + e.Exception.Message, "Prism Cleaner", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
        Shutdown(1);
    };
}
