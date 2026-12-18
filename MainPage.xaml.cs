using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Graphics.Display;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.Devices;
using Windows.Media.MediaProperties;
using Windows.Phone.UI.Input;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System.Display;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace BeepCam
{
    public sealed partial class MainPage : Page
    {
        MediaCapture camera;
        readonly DisplayRequest keepScreenOn = new DisplayRequest();
        Task focusTask;
        bool starting, capturing;
        int flash;
        bool muted;
        static readonly string[] FlashNames = { "off", "auto", "on" };
        static readonly string[] Modes = { "AUTO", "P", "S", "M" };
        static readonly string[] AfNames = { "AF-S", "AF-C", "MF" };
        static readonly int[] Isos = { 0, 50, 100, 200, 400, 800, 1600, 3200 };
        static readonly double[] Speeds = { 16000, 8000, 4000, 2000, 1000, 500, 250, 125, 60, 30, 15, 8, 4, 2, 1, 0.5, 0.25 };
        int mode, iso, speed = 7, wb, ev, af, focusPos = 500, zoom = 1;
        bool peaking, applying, pending, settingDial, peakBusy;
        string param;
        readonly DispatcherTimer peakTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };

        ImageEncodingProperties dngProps;
        ImageEncodingProperties photoProps;
        bool raw;

        public MainPage()
        {
            Log.Write("MainPage ctor");
            try { InitializeComponent(); Log.Write("xaml loaded"); }
            catch (Exception ex) { Log.Write("XAML EX: " + ex); throw; }

            var saved = ApplicationData.Current.LocalSettings.Values;
            flash = Clamp(saved["flash"] as int? ?? 0, 2);
            muted = saved["muted"] as bool? ?? false;
            mode = Clamp(saved["mode"] as int? ?? 0, 3);
            iso = Clamp(saved["iso"] as int? ?? 0, Isos.Length - 1);
            speed = Clamp(saved["speed"] as int? ?? 7, Speeds.Length - 1);
            wb = Clamp(saved["wb"] as int? ?? 0, 53);
            ev = Math.Max(-9, Math.Min(9, saved["ev"] as int? ?? 0));
            af = Clamp(saved["af"] as int? ?? 0, 2);
            focusPos = Clamp(saved["focus"] as int? ?? 500, 1000);
            peaking = saved["peak"] as bool? ?? false;
            raw = saved["raw"] as bool? ?? false;
            peakTimer.Tick += async (s, e) => await DrawPeaks();
            ShowSettings();
            Log.Write("settings shown");

            HardwareButtons.CameraHalfPressed += (s, e) => focusTask = FocusAndBeep();
            HardwareButtons.CameraPressed += async (s, e) => await TakePhoto();
            HardwareButtons.CameraReleased += async (s, e) => await Unlock();

            Window.Current.VisibilityChanged += async (s, e) =>
            {
                if (e.Visible) await Start(); else Stop();
            };

            Loaded += async (s, e) =>
            {
                Log.Write("Loaded");
                try { DisplayInformation.AutoRotationPreferences = DisplayOrientations.Landscape; }
                catch (Exception ex) { Log.Write("orient: " + ex.Message); }
                try { Beep.SetSource(MakeBeep().AsRandomAccessStream(), "audio/wav"); Log.Write("beep loaded"); }
                catch (Exception ex) { Log.Write("beep EX: " + ex.Message); }
                try { await StatusBar.GetForCurrentView().HideAsync(); }
                catch (Exception ex) { Log.Write("statusbar: " + ex.Message); }
                await Start();
            };
            Log.Write("ctor done");
        }

        static int Clamp(int v, int max) => v < 0 ? 0 : v > max ? max : v;
        static string Safe(string[] a, int i) => a[Math.Max(0, Math.Min(a.Length - 1, i))];
        static int Safe(int[] a, int i) => a[Math.Max(0, Math.Min(a.Length - 1, i))];
        static double Safe(double[] a, int i) => a[Math.Max(0, Math.Min(a.Length - 1, i))];

        async Task Start()
        {
            if (camera != null || starting) return;
            starting = true;
            Log.Write("Start begin");
            try
            {
                var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
                Log.Write("devices: " + devices.Count);
                var back = devices.FirstOrDefault(d => d.EnclosureLocation?.Panel == Windows.Devices.Enumeration.Panel.Back)
                           ?? devices.FirstOrDefault();
                if (back == null) { Status.Text = "No camera found"; Log.Write("no camera"); return; }

                var mc = new MediaCapture();
                await mc.InitializeAsync(new MediaCaptureInitializationSettings
                {
                    VideoDeviceId = back.Id,
                    StreamingCaptureMode = StreamingCaptureMode.Video,
                    PhotoCaptureSource = PhotoCaptureSource.Photo
                });
                Log.Write("init ok");

                try
                {
                    dngProps = mc.VideoDeviceController
                        .GetAvailableMediaStreamProperties(MediaStreamType.Photo)
                        .OfType<ImageEncodingProperties>()
                        .FirstOrDefault(p => IsSubtype(p, "DNG"));
                }
                catch (Exception ex) { Log.Write("dng lookup EX: " + ex.Message); dngProps = null; }
                Log.Write("dng lookup: " + (dngProps == null ? "none" : dngProps.Width + "x" + dngProps.Height));

                var view = mc.VideoDeviceController
                    .GetAvailableMediaStreamProperties(MediaStreamType.VideoPreview)
                    .OfType<VideoEncodingProperties>()
                    .Where(p => p.Width <= 1440 && p.Width * 3 == p.Height * 4)
                    .OrderByDescending(Pixels).FirstOrDefault();
                if (view != null)
                    await mc.VideoDeviceController.SetMediaStreamPropertiesAsync(MediaStreamType.VideoPreview, view);
                Log.Write("preview format set");
                Preview.Source = mc;
                await mc.StartPreviewAsync();
                Log.Write("preview started");
                camera = mc;
                ApplyFlash();
                await SelectPhotoFormat();
                await Apply();
                await ApplyFocus();
                peakTimer.Start();
                keepScreenOn.RequestActive();
                Status.Text = dngProps != null ? "Ready" : "Ready - no DNG stream";
                Log.Write("Start done");
            }
            catch (Exception ex)
            {
                Log.Write("START EX: " + ex);
                Status.Text = "Camera error: " + ex.Message;
            }
            finally { starting = false; }
        }

        void Stop()
        {
            if (camera == null) return;
            Log.Write("Stop");
            peakTimer.Stop();
            Peaks.Source = null;
            Preview.Source = null;
            camera.Dispose();
            camera = null;
            try { keepScreenOn.RequestRelease(); } catch (Exception) { }
        }

        async Task SelectPhotoFormat()
        {
            if (camera == null) return;
            try
            {
                if (raw && dngProps != null) photoProps = dngProps;
                else
                    photoProps = camera.VideoDeviceController
                        .GetAvailableMediaStreamProperties(MediaStreamType.Photo)
                        .OfType<ImageEncodingProperties>()
                        .Where(p => IsSubtype(p, "JPEG"))
                        .OrderByDescending(Pixels).FirstOrDefault();

                if (photoProps != null)
                    await camera.VideoDeviceController
                        .SetMediaStreamPropertiesAsync(MediaStreamType.Photo, photoProps);
                Log.Write("photo format: " + (photoProps == null ? "none" : photoProps.Subtype + " " + photoProps.Width + "x" + photoProps.Height));
            }
            catch (Exception ex) { Log.Write("format EX: " + ex.Message); Status.Text = "Format: " + ex.Message; }
            ShowSettings();
        }

        async Task FocusAndBeep()
        {
            if (camera == null || af == 2) return;
            try
            {
                var focus = camera.VideoDeviceController.FocusControl;
                Status.Text = "Focusing...";
                if (af == 0) await focus.FocusAsync();
                else for (int i = 0; i < 20 && focus.FocusState != MediaCaptureFocusState.Focused; i++)
                    await Task.Delay(100);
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
            bool resumePeaks = peakTimer.IsEnabled;
            try
            {
                peakTimer.Stop();
                if (focusTask != null) await focusTask;

                bool useRaw = raw && dngProps != null;
                var props = useRaw ? dngProps : photoProps;
                if (props == null) { Status.Text = "No photo format"; return; }

                var file = await KnownFolders.CameraRoll.CreateFileAsync(
                    "Zonex_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + (useRaw ? ".dng" : ".jpg"),
                    CreationCollisionOption.GenerateUniqueName);

                var sw = Stopwatch.StartNew();
                await camera.CapturePhotoToStorageFileAsync(props, file);
                sw.Stop();
                Log.Write("shot " + file.Name + " " + sw.ElapsedMilliseconds + "ms");
                Status.Text = "Saved " + file.Name + " in " + sw.ElapsedMilliseconds + " ms";
            }
            catch (Exception ex) { Log.Write("shot EX: " + ex.Message); Status.Text = ex.Message; }
            finally
            {
                capturing = false;
                if (resumePeaks && peaking) peakTimer.Start();
            }
        }

        async Task Unlock()
        {
            try
            {
                if (focusTask != null) await focusTask;
                if (camera != null && af == 0)
                    await camera.VideoDeviceController.FocusControl.UnlockAsync();
            }
            catch (Exception) { }
        }

        static bool IsSubtype(IMediaEncodingProperties p, string subtype) =>
            p.Subtype != null && p.Subtype.Trim().Equals(subtype, StringComparison.OrdinalIgnoreCase);

        static long Pixels(IMediaEncodingProperties p)
        {
            var v = p as VideoEncodingProperties;
            if (v != null) return (long)v.Width * v.Height;
            var i = p as ImageEncodingProperties;
            return i == null ? 0 : (long)i.Width * i.Height;
        }

        async Task Apply()
        {
            ShowSettings();
            if (camera == null) return;
            if (applying) { pending = true; return; }
            applying = true;
            try
            {
                do
                {
                    pending = false;
                    var v = camera.VideoDeviceController;
                    int i = mode == 1 || mode == 3 ? Safe(Isos, iso) : 0;
                    if (i == 0) await v.IsoSpeedControl.SetAutoAsync();
                    else await v.IsoSpeedControl.SetValueAsync((uint)i);

                    bool manualShutter = mode >= 2;
                    await v.ExposureControl.SetAutoAsync(!manualShutter);
                    if (manualShutter)
                        await v.ExposureControl.SetValueAsync(TimeSpan.FromTicks((long)(TimeSpan.TicksPerSecond / Safe(Speeds, speed))));
                    else
                        await v.ExposureCompensationControl.SetValueAsync(mode == 1 ? ev / 3f : 0f);

                    if (mode == 0 || wb == 0) await v.WhiteBalanceControl.SetPresetAsync(ColorTemperaturePreset.Auto);
                    else await v.WhiteBalanceControl.SetValueAsync((uint)(2300 + (wb - 1) * 100));
                } while (pending && camera != null);
            }
            catch (Exception ex) { Status.Text = "Setting refused: " + ex.Message; }
            finally { applying = false; }
        }

        async Task ApplyFocus()
        {
            if (camera == null) return;
            try
            {
                var f = camera.VideoDeviceController.FocusControl;
                await f.UnlockAsync();
                var m = af == 0 ? FocusMode.Single : af == 1 ? FocusMode.Continuous : FocusMode.Manual;
                f.Configure(new FocusSettings { Mode = m });
                if (af == 1) await f.FocusAsync();
                if (af == 2) await f.SetValueAsync((uint)focusPos);
            }
            catch (Exception ex) { Status.Text = "Focus: " + ex.Message; }
        }

        void OnParam(object s, RoutedEventArgs e)
        {
            var p = (string)((Button)s).Tag;
            param = param == p ? null : p;
            ShowDial();
        }

        void ShowDial()
        {
            Dial.Visibility = param == null ? Visibility.Collapsed : Visibility.Visible;
            if (param == null) return;
            settingDial = true;
            Dial.Minimum = param == "ev" ? -9 : 0;
            Dial.Maximum = param == "iso" ? Isos.Length - 1 : param == "shutter" ? Speeds.Length - 1
                : param == "wb" ? 53 : param == "ev" ? 9 : 1000;
            Dial.Value = param == "iso" ? iso : param == "shutter" ? speed : param == "wb" ? wb
                : param == "ev" ? ev : focusPos;
            settingDial = false;
        }

        async void OnDial(object s, RangeBaseValueChangedEventArgs e)
        {
            if (settingDial) return;
            int n = (int)e.NewValue;
            if (param == "focus")
            {
                focusPos = n;
                Save();
                try { await camera?.VideoDeviceController.FocusControl.SetValueAsync((uint)n).AsTask(); }
                catch (Exception ex) { Status.Text = "Focus: " + ex.Message; }
                return;
            }
            if (param == "iso") iso = n; else if (param == "shutter") speed = n;
            else if (param == "wb") wb = n; else ev = n;
            Save();
            await Apply();
        }

        async void OnMode(object s, RoutedEventArgs e) { mode = (mode + 1) % 4; param = null; ShowDial(); Save(); await Apply(); }

        async void OnAf(object s, RoutedEventArgs e) { af = (af + 1) % 3; param = null; ShowDial(); Save(); await ApplyFocus(); }

        void OnPeak(object s, RoutedEventArgs e) { peaking = !peaking; if (!peaking) Peaks.Source = null; Save(); }

        void OnZoom(object s, RoutedEventArgs e)
        {
            zoom = zoom == 1 ? 3 : zoom == 3 ? 5 : 1;
            var t = new ScaleTransform { ScaleX = zoom, ScaleY = zoom };
            Preview.RenderTransform = t;
            Peaks.RenderTransform = t;
            ZoomButton.Content = zoom + "x";
        }

        async void OnTap(object s, TappedRoutedEventArgs e)
        {
            if (camera == null || af == 2 || zoom != 1) return;
            var roi = camera.VideoDeviceController.RegionsOfInterestControl;
            if (!roi.AutoFocusSupported || roi.MaxRegions < 1) { Status.Text = "Tap focus not supported"; return; }
            var p = e.GetPosition(View);
            double h = Math.Min(View.ActualHeight, View.ActualWidth * 3 / 4), w = h * 4 / 3;
            double x = (p.X - (View.ActualWidth - w) / 2) / w, y = (p.Y - (View.ActualHeight - h) / 2) / h;
            if (x < 0 || x > 1 || y < 0 || y > 1) return;
            try
            {
                var region = new RegionOfInterest
                {
                    AutoFocusEnabled = true, BoundsNormalized = true, Weight = 100,
                    Bounds = new Rect(Math.Max(0, Math.Min(0.9, x - 0.05)), Math.Max(0, Math.Min(0.9, y - 0.05)), 0.1, 0.1)
                };
                await roi.SetRegionsAsync(new[] { region }, true);
                await FocusAndBeep();
                await Unlock();
            }
            catch (Exception ex) { Status.Text = "Tap focus: " + ex.Message; }
        }

        async Task DrawPeaks()
        {
            if (!peaking || peakBusy || camera == null) return;
            peakBusy = true;
            try
            {
                const int w = 480, h = 360;
                var src = new byte[w * h * 4];
                var dst = new byte[w * h * 4];
                using (var frame = new VideoFrame(BitmapPixelFormat.Bgra8, w, h))
                using (var got = await camera.GetPreviewFrameAsync(frame))
                    got.SoftwareBitmap.CopyToBuffer(src.AsBuffer());
                for (int y = 0; y < h - 1; y++)
                    for (int x = 0; x < w - 1; x++)
                    {
                        int i = (y * w + x) * 4 + 1;
                        if (Math.Abs(src[i] - src[i + 4]) + Math.Abs(src[i] - src[i + w * 4]) > 40)
                            dst[i + 1] = dst[i + 2] = 255;
                    }
                using (var bmp = new SoftwareBitmap(BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Premultiplied))
                {
                    bmp.CopyFromBuffer(dst.AsBuffer());
                    var source = new SoftwareBitmapSource();
                    await source.SetBitmapAsync(bmp);
                    if (peaking) Peaks.Source = source;
                }
            }
            catch (Exception) { }
            finally { peakBusy = false; }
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
            ModeButton.Content = Safe(Modes, mode);
            FlashButton.Content = "Flash " + Safe(FlashNames, flash);
            SoundButton.Content = muted ? "Beep off" : "Beep on";
            RawButton.IsEnabled = dngProps != null;
            RawButton.Content = dngProps == null ? "RAW n/a" : raw ? "RAW on" : "RAW off";
            bool isoOn = mode == 1 || mode == 3, shutterOn = mode >= 2;
            IsoButton.IsEnabled = isoOn;
            ShutterSpeedButton.IsEnabled = shutterOn;
            WbButton.IsEnabled = mode != 0;
            EvButton.IsEnabled = mode == 1;
            IsoButton.Content = "ISO " + (isoOn && iso > 0 ? Safe(Isos, iso).ToString() : "A");
            ShutterSpeedButton.Content = !shutterOn ? "S A" : Safe(Speeds, speed) > 1 ? "1/" + Safe(Speeds, speed) : (1 / Safe(Speeds, speed)) + "s";
            WbButton.Content = mode != 0 && wb > 0 ? (2300 + (wb - 1) * 100) + "K" : "WB A";
            EvButton.Content = "EV " + (mode == 1 ? (ev / 3.0).ToString("+0.0;-0.0;0") : "0");
            AfButton.Content = Safe(AfNames, af);
            FocusButton.IsEnabled = af == 2;
            FocusButton.Content = "Focus";
            PeakButton.Content = peaking ? "Peak on" : "Peak";
        }

        void Save()
        {
            var saved = ApplicationData.Current.LocalSettings.Values;
            saved["flash"] = flash;
            saved["muted"] = muted;
            saved["mode"] = mode;
            saved["iso"] = iso;
            saved["speed"] = speed;
            saved["wb"] = wb;
            saved["ev"] = ev;
            saved["af"] = af;
            saved["focus"] = focusPos;
            saved["peak"] = peaking;
            saved["raw"] = raw;
            ShowSettings();
        }

        void OnFlash(object s, RoutedEventArgs e) { flash = (flash + 1) % 3; ApplyFlash(); Save(); }

        void OnSound(object s, RoutedEventArgs e) { muted = !muted; Save(); }

        async void OnRaw(object s, RoutedEventArgs e)
        {
            if (dngProps == null) { Status.Text = "This driver offers no DNG stream"; return; }
            raw = !raw;
            Save();
            await SelectPhotoFormat();
            Status.Text = raw ? "RAW on - DNG only, expect seconds" : "RAW off";
        }

        async void OnShutter(object s, RoutedEventArgs e)
        {
            focusTask = FocusAndBeep();
            await TakePhoto();
            await Unlock();
        }

        async void OnInfo(object s, RoutedEventArgs e)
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
            add("DNG stream offered", dngProps != null, dngProps != null ? dngProps.Width + "x" + dngProps.Height : "");
            var blocked = ReadDngDisabled();
            add("Registry readable (interopServices)", blocked.HasValue, blocked.HasValue ? "DNGDisabled=" + blocked : "no access");
            t.AppendLine("Photo formats:");
            foreach (var line in v.GetAvailableMediaStreamProperties(MediaStreamType.Photo)
                         .OrderByDescending(Pixels).Select(Describe).Distinct())
                t.AppendLine("  " + line);
            try
            {
                t.AppendLine("Frame sources:");
                foreach (var src in camera.FrameSources.Values)
                {
                    t.AppendLine("SOURCE " + src.Info.SourceKind + " / " + src.Info.MediaStreamType);
                    foreach (var line in src.SupportedFormats
                                 .Select(m => m.MajorType + " " + m.Subtype + " " + m.VideoFormat?.Width + "x" + m.VideoFormat?.Height)
                                 .Distinct())
                        t.AppendLine("  " + line);
                }
                t.AppendLine("Source groups:");
                foreach (var g in await MediaFrameSourceGroup.FindAllAsync())
                    t.AppendLine("  " + g.DisplayName + ": " + string.Join(", ",
                        g.SourceInfos.Select(i => i.SourceKind + "/" + i.MediaStreamType)));
                foreach (var type in new[] { MediaStreamType.VideoPreview, MediaStreamType.VideoRecord })
                    t.AppendLine(type + " subtypes: " + string.Join(", ",
                        v.GetAvailableMediaStreamProperties(type).Select(p => p.Subtype).Distinct()));
            }
            catch (Exception error) { t.AppendLine("Frame check error: " + error.Message); }

            Report.Text = t.ToString();
            ReportBox.Visibility = Visibility.Visible;

            try
            {
                var picker = new FileSavePicker { SuggestedFileName = "info", SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                picker.FileTypeChoices.Add("Text file", new[] { ".txt" });
                var file = await picker.PickSaveFileAsync();
                if (file != null) await FileIO.WriteTextAsync(file, t.ToString());
                Status.Text = file == null ? "info.txt not saved" : "Saved " + file.Name;
            }
            catch (Exception error) { Status.Text = "Save failed: " + error.Message; }
        }

        static string Describe(IMediaEncodingProperties p)
        {
            var v = p as VideoEncodingProperties;
            var i = p as ImageEncodingProperties;
            return p.Subtype + " " + (v != null ? v.Width + "x" + v.Height : i != null ? i.Width + "x" + i.Height : "");
        }

        [DllImport("api-ms-win-core-registry-l1-1-0.dll", EntryPoint = "RegOpenKeyExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int RegOpenKeyExW(IntPtr hKey, string subKey, uint options, uint samDesired, out IntPtr result);
        [DllImport("api-ms-win-core-registry-l1-1-0.dll", EntryPoint = "RegQueryValueExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int RegQueryValueExW(IntPtr hKey, string valueName, IntPtr reserved, out uint type, byte[] data, ref uint size);
        [DllImport("api-ms-win-core-registry-l1-1-0.dll", EntryPoint = "RegCloseKey", ExactSpelling = true)]
        static extern int RegCloseKey(IntPtr hKey);
        const uint KEY_READ = 0x20019;
        static readonly IntPtr HKLM = unchecked((IntPtr)0x80000002);

        static int? ReadDngDisabled()
        {
            IntPtr key = IntPtr.Zero;
            try
            {
                if (RegOpenKeyExW(HKLM, @"SOFTWARE\OEM\Nokia\Camera\Barc", 0, KEY_READ, out key) != 0)
                    return null;
                uint type = 0, size = 4;
                var data = new byte[4];
                if (RegQueryValueExW(key, "DNGDisabled", IntPtr.Zero, out type, data, ref size) != 0)
                    return null;
                return BitConverter.ToInt32(data, 0);
            }
            catch (Exception) { return null; }
            finally { if (key != IntPtr.Zero) RegCloseKey(key); }
        }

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
