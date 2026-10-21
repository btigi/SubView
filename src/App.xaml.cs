using System;
using System.IO;
using System.Windows;

namespace SubView
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            var settings = AppSettings.Instance;
            ThemeManager.ApplyTheme(settings.Theme);

            string? filePath = null;
            if (e.Args.Length > 0 && !string.IsNullOrWhiteSpace(e.Args[0]))
            {
                try
                {
                    filePath = Path.GetFullPath(e.Args[0]);
                }
                catch (Exception)
                {
                    filePath = e.Args[0];
                }
            }

            var mainWindow = new MainWindow(filePath);
            mainWindow.Show();
        }
    }
}
