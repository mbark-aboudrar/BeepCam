using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Windows.ApplicationModel.Activation;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace BeepCam
{
    sealed partial class App : Application
    {
        public App()
        {
            UnhandledException += (s, e) => Log.Write("UNHANDLED: " + e.Exception);
            TaskScheduler.UnobservedTaskException += (s, e) => Log.Write("TASK: " + e.Exception);
            Log.Write("App ctor");
            InitializeComponent();
            Log.Write("App xaml ok");
        }

        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            Log.Write("OnLaunched");
            var frame = Window.Current.Content as Frame;
            if (frame == null) Window.Current.Content = frame = new Frame();
            frame.NavigationFailed += (s, e) => Log.Write("NAV FAILED: " + e.Exception);
            if (frame.Content == null) frame.Navigate(typeof(MainPage));
            Log.Write("navigated");
            Window.Current.Activate();
        }
    }

    static class Log
    {
        public static void Write(string line)
        {
            var text = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + line + "\r\n";
            Debug.WriteLine(text);
            try
            {
                File.AppendAllText(
                    Path.Combine(ApplicationData.Current.LocalFolder.Path, "log.txt"), text);
            }
            catch { }
        }
    }
}
