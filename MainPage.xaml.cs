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
        int flash; // 0 off, 1 auto, 2 on
        bool muted;
        static readonly string[] FlashNames = { "off", "auto", "on" };

        public MainPage()
        {
            InitializeComponent();
            var saved = ApplicationData.Current.LocalSettings.Values;
            flash = saved["flash"] as int? ?? 0;
            muted = saved["muted"] as bool? ?? false;
            ShowSettings();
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
                    .OrderByDescending(Pixels).FirstOrDefault();
                if (best != null)
                    await mc.VideoDeviceController.SetMediaStreamPropertiesAsync(MediaStreamType.Photo, best);

                await SetAuto(mc.VideoDeviceController);
                Preview.Source = mc;
                await mc.StartPreviewAsync();
                camera = mc;
                ApplyFlash();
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
                    if (!muted) { Beep.Stop(); Beep.Play(); }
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
                    "Zonex_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".jpg",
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

        static long Pixels(IMediaEncodingProperties p)
        {
            var v = p as VideoEncodingProperties;
            if (v != null) return (long)v.Width * v.Height;
            var i = p as ImageEncodingProperties;
            return i == null ? 0 : (long)i.Width * i.Height;
        }

        // Auto mode: let the camera driver choose everything
        static async Task SetAuto(VideoDeviceController v)
        {
            if (v.IsoSpeedControl.Supported) await v.IsoSpeedControl.SetAutoAsync();
            if (v.ExposureControl.Supported) await v.ExposureControl.SetAutoAsync(true);
            if (v.ExposureCompensationControl.Supported) await v.ExposureCompensationControl.SetValueAsync(0);
            if (v.WhiteBalanceControl.Supported) await v.WhiteBalanceControl.SetPresetAsync(ColorTemperaturePreset.Auto);
        }

        void ApplyFlash()
        {
            var f = camera?.VideoDeviceController.FlashControl;
            if (f == null || !f.Supported) return;
            f.Enabled = flash != 0;
            f.Auto = flash == 1;
        }

        void ShowSettings()
        {
            FlashButton.Content = "Flash " + FlashNames[flash];
            SoundButton.Content = muted ? "Beep off" : "Beep on";
        }

        void Save()
        {
            var saved = ApplicationData.Current.LocalSettings.Values;
            saved["flash"] = flash;
            saved["muted"] = muted;
            ShowSettings();
        }

        void OnFlash(object s, RoutedEventArgs e) { flash = (flash + 1) % 3; ApplyFlash(); Save(); }

        void OnSound(object s, RoutedEventArgs e) { muted = !muted; Save(); }

        async void OnShutter(object s, RoutedEventArgs e)
        {
            focusTask = FocusAndBeep();
            await TakePhoto();
            await Unlock();
        }

        // What this phone's driver really reports
        void OnInfo(object s, RoutedEventArgs e)
        {
            if (ReportBox.Visibility == Visibility.Visible) { ReportBox.Visibility = Visibility.Collapsed; return; }
            if (camera == null) return;
            var v = camera.VideoDeviceController;
            var t = new StringBuilder("CAMERA REPORT\n");
            Action<string, bool, object> add = (name, ok, range) =>
                t.AppendLine(name + ": " + (ok ? "yes " + range : "no"));
            var iso = v.IsoSpeedControl;
            add("ISO", iso.Supported, iso.Supported ? iso.Min + " to " + iso.Max : "");
            var ex = v.ExposureControl;
            add("Shutter", ex.Supported, ex.Supported ? ex.Min.TotalSeconds + " s to " + ex.Max.TotalSeconds + " s" : "");
            var ev = v.ExposureCompensationControl;
            add("EV", ev.Supported, ev.Supported ? ev.Min + " to " + ev.Max + " step " + ev.Step : "");
            var wb = v.WhiteBalanceControl;
            add("White balance", wb.Supported, wb.Supported ? wb.Min + "K to " + wb.Max + "K" : "");
            var f = v.FocusControl;
            add("Focus", f.Supported, f.Supported ? f.Min + " to " + f.Max + " step " + f.Step + ", modes " + string.Join("/", f.SupportedFocusModes) : "");
            add("Flash", v.FlashControl.Supported, "");
            add("Bracketing (variable sequence)", v.VariablePhotoSequenceController.Supported, "");
            add("Burst (low lag sequence)", v.LowLagPhotoSequence.Supported, "");
            t.AppendLine("Photo formats:");
            foreach (var line in v.GetAvailableMediaStreamProperties(MediaStreamType.Photo)
                         .OrderByDescending(Pixels).Select(Describe).Distinct())
                t.AppendLine("  " + line);
            Report.Text = t.ToString();
            ReportBox.Visibility = Visibility.Visible;
        }

        static string Describe(IMediaEncodingProperties p)
        {
            var v = p as VideoEncodingProperties;
            var i = p as ImageEncodingProperties;
            return p.Subtype + " " + (v != null ? v.Width + "x" + v.Height : i != null ? i.Width + "x" + i.Height : "");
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
