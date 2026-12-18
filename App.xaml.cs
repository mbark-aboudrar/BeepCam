using System;
using System.Threading;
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
            Log.Write("App ctor");
            InitializeComponent();
            UnhandledException += (s, e) =>
            {
                Log.Write("UNHANDLED: " + e.Exception + " | " + e.Message);
            };
        }

        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            Log.Write("OnLaunched");
            var frame = Window.Current.Content as Frame;
            if (frame == null) Window.Current.Content = frame = new Frame();
            if (frame.Content == null) frame.Navigate(typeof(MainPage));
            Log.Write("navigated");
            Window.Current.Activate();
        }
    }

    static class Log
    {
        static readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);

        public static async void Write(string line)
        {
            await gate.WaitAsync();
            try
            {
                var f = await KnownFolders.CameraRoll.CreateFileAsync(
                    "crash.txt", CreationCollisionOption.OpenIfExists);
                await FileIO.AppendTextAsync(f, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + line + "\r\n");
            }
            catch (Exception) { }
            finally { gate.Release(); }
        }
    }
}
