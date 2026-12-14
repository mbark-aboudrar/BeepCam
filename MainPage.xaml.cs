using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Graphics.Display;
using Windows.Media.Capture;
using Windows.Media.Devices;
using Windows.Media.MediaProperties;
using Windows.Phone.UI.Input;
using Windows.Storage;
using Windows.System.Display;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace BeepCam
{
    public sealed partial class MainPage : Page
    {
        MediaCapture camera;
        readonly DisplayRequest keepScreenOn = new DisplayRequest();
        Task focusTask;
        bool starting, capturing;

        public MainPage()
        {
            InitializeComponent();
            DisplayInformation.AutoRotationPreferences = DisplayOrientations.Landscape;
            Beep.SetSource(MakeBeep().AsRandomAccessStream(), "audio/wav");

            HardwareButtons.CameraHalfPressed += (s, e) => focusTask = FocusAndBeep();
            HardwareButtons.CameraPressed += async (s, e) => await TakePhoto();
            HardwareButtons.CameraReleased += async (s, e) => await Unlock();

            Window.Current.VisibilityChanged += async (s, e) =>
            {
                if (e.Visible) await Start(); else Stop();
            };
            Loaded += async (s, e) =>
            {
                await StatusBar.GetForCurrentView().HideAsync();
                await Start();
            };
        }

        async Task Start()
        {
            if (camera != null || starting) return;
            starting = true;
            try
            {
                var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
                var back = devices.First(d => d.EnclosureLocation?.Panel == Windows.Devices.Enumeration.Panel.Back);
                var mc = new MediaCapture();
                await mc.InitializeAsync(new MediaCaptureInitializationSettings
                {
                    VideoDeviceId = back.Id,
                    StreamingCaptureMode = StreamingCaptureMode.Video
                });
                var best = mc.VideoDeviceController
                    .GetAvailableMediaStreamProperties(MediaStreamType.Photo)
                    .OfType<VideoEncodingProperties>()
                    .OrderByDescending(p => (long)p.Width * p.Height).FirstOrDefault();
                if (best != null)
                    await mc.VideoDeviceController.SetMediaStreamPropertiesAsync(MediaStreamType.Photo, best);

                Preview.Source = mc;
                await mc.StartPreviewAsync();
                camera = mc;
                keepScreenOn.RequestActive();
                Status.Text = "Ready";
            }
            catch (Exception ex) { Status.Text = "Camera error: " + ex.Message; }
            finally { starting = false; }
        }

        void Stop()
        {
            if (camera == null) return;
            Preview.Source = null;
            camera.Dispose();
            camera = null;
            keepScreenOn.RequestRelease();
        }

        async Task FocusAndBeep()
        {
            if (camera == null) return;
            try
            {
                var focus = camera.VideoDeviceController.FocusControl;
                if (!focus.Supported) return;
                var mode = focus.SupportedFocusModes.Contains(FocusMode.Single) ? FocusMode.Single : FocusMode.Auto;
                focus.Configure(new FocusSettings { Mode = mode });
                Status.Text = "Focusing...";
                await focus.FocusAsync();
                if (focus.FocusState == MediaCaptureFocusState.Focused)
                {
                    Status.Text = "Focused";
                    Beep.Stop();
                    Beep.Play();
                }
                else Status.Text = "Focus failed";
            }
            catch (Exception ex) { Status.Text = ex.Message; }
        }

        async Task TakePhoto()
        {
            if (camera == null || capturing) return;
            capturing = true;
            try
            {
                if (focusTask != null) await focusTask;
                var file = await KnownFolders.CameraRoll.CreateFileAsync(
                    "BeepCam_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".jpg",
                    CreationCollisionOption.GenerateUniqueName);
                await camera.CapturePhotoToStorageFileAsync(ImageEncodingProperties.CreateJpeg(), file);
                Status.Text = "Saved " + file.Name;
            }
            catch (Exception ex) { Status.Text = ex.Message; }
            finally { capturing = false; }
        }

        async Task Unlock()
        {
            try
            {
                if (focusTask != null) await focusTask;
                if (camera != null && camera.VideoDeviceController.FocusControl.Supported)
                    await camera.VideoDeviceController.FocusControl.UnlockAsync();
            }
            catch (Exception) { /* focus was not locked */ }
        }

        // Two short 2 kHz beeps, built in memory as a 16-bit mono WAV
        static MemoryStream MakeBeep()
        {
            const int rate = 44100;
            int samples = rate * 18 / 100;
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(Encoding.ASCII.GetBytes("RIFF"));
            w.Write(36 + samples * 2);
            w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data"));
            w.Write(samples * 2);
            for (int i = 0; i < samples; i++)
            {
                double t = (double)i / rate;
                bool on = t < 0.06 || t > 0.11;
                w.Write((short)(on ? Math.Sin(2 * Math.PI * 2000 * t) * 16000 : 0));
            }
            w.Flush();
            ms.Position = 0;
            return ms;
        }
    }
}
