using System;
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
            InitializeComponent();
            UnhandledException += async (s, e) =>
            {
                try
                {
                    var f = await ApplicationData.Current.LocalFolder
                        .CreateFileAsync("crash.txt", CreationCollisionOption.ReplaceExisting);
                    await FileIO.WriteTextAsync(f, e.Exception + "\n\nMESSAGE: " + e.Message);
                }
                catch (Exception) { }
            };
        }

        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            var frame = Window.Current.Content as Frame;
            if (frame == null) Window.Current.Content = frame = new Frame();
            if (frame.Content == null) frame.Navigate(typeof(MainPage));
            Window.Current.Activate();
        }
    }
}
