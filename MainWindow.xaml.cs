using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ScreenRecorderLib;
using SharpDX.DXGI;

namespace ProStudio
{
    public partial class MainWindow : Window
    {
        private Recorder? _recorder;
        private string? _lastOutputFilePath;
        private DispatcherTimer _timer;
        private TimeSpan _timeElapsed;
        private bool _isRecording = false;
        private DoubleAnimation _blinkAnim;
        private string _currentSavePath;
        private Key _hotkey = Key.F9;

        private const int HOTKEY_ID = 9000;
        private const uint WM_HOTKEY = 0x0312;

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public MainWindow()
        {
            InitializeComponent();
            _currentSavePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "ProStudio");
            if (!Directory.Exists(_currentSavePath)) Directory.CreateDirectory(_currentSavePath);
            txtFolder.Text = _currentSavePath;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += Timer_Tick;
            _blinkAnim = new DoubleAnimation { From = 1.0, To = 0.2, Duration = new Duration(TimeSpan.FromSeconds(0.6)), AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
            LoadAudioDevices();
            LoadEncoders();
            btnChangeHotkey.Content = $"KISAYOL: {_hotkey}";
            ToggleManualMode(chkCustomMode.IsChecked == true);
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            IntPtr handle = new WindowInteropHelper(this).Handle;
            HwndSource source = HwndSource.FromHwnd(handle);
            source.AddHook(HwndHook);
            UpdateGlobalHotkey();
        }

        private IntPtr HwndHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID) { BtnRecord_Click(this, new RoutedEventArgs()); handled = true; }
            return IntPtr.Zero;
        }

        private void UpdateGlobalHotkey()
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            UnregisterHotKey(handle, HOTKEY_ID);
            uint vk = (uint)KeyInterop.VirtualKeyFromKey(_hotkey);
            RegisterHotKey(handle, HOTKEY_ID, 0, vk);
        }

        private void LoadAudioDevices()
        {
            cmbAudioDevices.Items.Clear();
            cmbAudioDevices.Items.Add(new ComboBoxItem { Content = "Mikrofon Yok (Sadece Sistem Sesi)", Tag = "none", IsSelected = true });
            try
            {
                foreach (var source in Recorder.GetSystemAudioDevices(AudioDeviceSource.InputDevices))
                    cmbAudioDevices.Items.Add(new ComboBoxItem { Content = source.FriendlyName, Tag = source.DeviceName });
            }
            catch { }
        }

        private void LoadEncoders()
        {
            cmbEncoder.Items.Clear();
            string gpuVendor = "GPU";
            try
            {
                using (var factory = new Factory1())
                {
                    var adapter = factory.GetAdapter1(0);
                    int vendorId = adapter.Description.VendorId;
                    
                    if (vendorId == 0x10DE) gpuVendor = "NVIDIA NVENC";
                    else if (vendorId == 0x1002 || vendorId == 0x1022) gpuVendor = "AMD AMF";
                    else if (vendorId == 0x8086) gpuVendor = "Intel QSV";
                    else {
                        string desc = adapter.Description.Description.ToLower();
                        if (desc.Contains("nvidia")) gpuVendor = "NVIDIA NVENC";
                        else if (desc.Contains("amd") || desc.Contains("radeon")) gpuVendor = "AMD AMF";
                        else if (desc.Contains("intel")) gpuVendor = "Intel QSV";
                    }
                }
            }
            catch { }

            cmbEncoder.Items.Add(new ComboBoxItem { Content = $"Donanımsal (GPU) - {gpuVendor}", Tag = "gpu", IsSelected = true });
            cmbEncoder.Items.Add(new ComboBoxItem { Content = "Yazılımsal (CPU) - x264", Tag = "cpu" });
            cmbEncoder.SelectedIndex = 0;
        }

        private void Timer_Tick(object? sender, EventArgs e) { _timeElapsed = _timeElapsed.Add(TimeSpan.FromSeconds(1)); lblTimer.Text = _timeElapsed.ToString(@"hh\:mm\:ss"); }
        private void Border_MouseDown(object sender, MouseButtonEventArgs e) { if (e.ChangedButton == MouseButton.Left) this.DragMove(); }
        private void BtnClose_Click(object sender, RoutedEventArgs e) { if (_isRecording) StopRecording(); Application.Current.Shutdown(); }
        private void BtnMinimize_Click(object sender, RoutedEventArgs e) => this.WindowState = WindowState.Minimized;
        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Klasör Seç", InitialDirectory = _currentSavePath };
            if (dialog.ShowDialog() == true) { _currentSavePath = dialog.FolderName; txtFolder.Text = _currentSavePath; }
        }

        private void BtnRecord_Click(object sender, RoutedEventArgs e)
        {
            if (!_isRecording) StartRecording();
            else StopRecording();
        }

        private void StartRecording()
        {
            if (!Directory.Exists(_currentSavePath)) Directory.CreateDirectory(_currentSavePath);
            string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            _lastOutputFilePath = Path.Combine(_currentSavePath, $"ProStudio_Kayıt_{timestamp}.mp4");
            
            bool isManual = chkCustomMode.IsChecked == true;
            int fps = 30;
            int width = (int)SystemParameters.PrimaryScreenWidth;
            int height = (int)SystemParameters.PrimaryScreenHeight;

            if (isManual)
            {
                int.TryParse(txtCustomFPS.Text, out fps);
                string[] res = txtCustomRes.Text.Split('x');
                if (res.Length == 2) { int.TryParse(res[0], out width); int.TryParse(res[1], out height); }
            }
            else
            {
                fps = int.Parse(((ComboBoxItem)cmbFPS.SelectedItem).Tag?.ToString() ?? "30");
                double scale = sldScale.Value;
                width = (int)(width * scale);
                height = (int)(height * scale);
            }

            string selectedEncoder = ((ComboBoxItem)cmbEncoder.SelectedItem).Tag?.ToString() ?? "gpu";
            string audioSourceId = ((ComboBoxItem)cmbAudioDevices.SelectedItem).Tag?.ToString() ?? "none";
            float sysVol = (float)sldSysVol.Value;
            float micVol = (float)sldMicVol.Value;
            if (chkSchoolMode.IsChecked == true) { sysVol = 0; micVol = 0; }

            var options = new RecorderOptions
            {
                OutputOptions = new OutputOptions { RecorderMode = RecorderMode.Video, OutputFrameSize = new ScreenSize(width, height), Stretch = StretchMode.Uniform },
                VideoEncoderOptions = new VideoEncoderOptions 
                { 
                    IsHardwareEncodingEnabled = selectedEncoder == "gpu", 
                    IsThrottlingDisabled = false, 
                    Framerate = fps, 
                    IsFixedFramerate = false, 
                    Bitrate = 0, // 0 = Otomatik / Akıllı Mod
                    Quality = 70, // Bitrate kontrolden çıkarsa kalite üzerinden dizginle
                    Encoder = new H264VideoEncoder { EncoderProfile = H264Profile.Main } 
                },
                AudioOptions = new AudioOptions { IsAudioEnabled = chkSchoolMode.IsChecked != true, IsOutputDeviceEnabled = true, IsInputDeviceEnabled = audioSourceId != "none", AudioInputDevice = audioSourceId != "none" ? audioSourceId : null, OutputVolume = sysVol, InputVolume = micVol, Bitrate = AudioBitrate.bitrate_192kbps, Channels = AudioChannels.Stereo },
                MouseOptions = new MouseOptions { IsMousePointerEnabled = true }
            };

            _recorder = Recorder.CreateRecorder(options);
            _recorder.OnRecordingComplete += Recorder_OnRecordingComplete;
            _recorder.OnRecordingFailed += Recorder_OnRecordingFailed;
            try { _recorder.Record(_lastOutputFilePath); } catch (Exception ex) { MessageBox.Show($"Hata: {ex.Message}"); return; }

            ToggleUI(false);
            _isRecording = true;
            btnRecord.Content = "KAYDI DURDUR";
            btnRecord.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#ff003c"));
            _timeElapsed = TimeSpan.Zero;
            lblTimer.Text = "00:00:00";
            _timer.Start();
            iconRec.Visibility = Visibility.Visible;
            iconRec.BeginAnimation(UIElement.OpacityProperty, _blinkAnim);
        }

        private void StopRecording()
        {
            if (_recorder != null) _recorder.Stop();
            _isRecording = false;
            _timer.Stop();
            lblTimer.Text = "00:00:00";
            iconRec.BeginAnimation(UIElement.OpacityProperty, null);
            iconRec.Visibility = Visibility.Hidden;
            btnRecord.Content = "KAYDI BAŞLAT";
            LinearGradientBrush mainbtnColor = new LinearGradientBrush();
            mainbtnColor.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#00d2ff"), 0));
            mainbtnColor.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#3a7bd5"), 1));
            btnRecord.Background = mainbtnColor;
            ToggleUI(true);
        }

        private void Recorder_OnRecordingComplete(object? sender, RecordingCompleteEventArgs e)
        {
            string finalPath = e.FilePath;
            Dispatcher.BeginInvoke(new Action(() => { CleanUpRecorder(); var result = MessageBox.Show("Video başarıyla kaydedildi! Klasörü açmak ister misiniz?", "Video Kaydedildi", MessageBoxButton.YesNo, MessageBoxImage.Information); if (result == MessageBoxResult.Yes) { try { Process.Start(new ProcessStartInfo { FileName = Path.GetDirectoryName(finalPath), UseShellExecute = true, Verb = "open" }); } catch { } } }));
        }

        private void Recorder_OnRecordingFailed(object? sender, RecordingFailedEventArgs e) { Dispatcher.BeginInvoke(new Action(() => { MessageBox.Show($"Hata: {e.Error}"); StopRecording(); CleanUpRecorder(); })); }
        private void CleanUpRecorder() { if (_recorder != null) { _recorder.OnRecordingComplete -= Recorder_OnRecordingComplete; _recorder.OnRecordingFailed -= Recorder_OnRecordingFailed; _recorder.Dispose(); _recorder = null; } }

        private void ToggleUI(bool isEnabled)
        {
            chkCustomMode.IsEnabled = isEnabled; btnBrowse.IsEnabled = isEnabled; cmbAudioDevices.IsEnabled = isEnabled; cmbEncoder.IsEnabled = isEnabled; btnChangeHotkey.IsEnabled = isEnabled; chkSchoolMode.IsEnabled = isEnabled; chkBassboost.IsEnabled = isEnabled;
            bool isManual = chkCustomMode.IsChecked == true;
            txtCustomFPS.IsEnabled = isEnabled && isManual; txtCustomRes.IsEnabled = isEnabled && isManual;
            cmbFPS.IsEnabled = isEnabled && !isManual; sldScale.IsEnabled = isEnabled && !isManual;
            sldSysVol.IsEnabled = isEnabled && chkSchoolMode.IsChecked != true; sldMicVol.IsEnabled = isEnabled && chkSchoolMode.IsChecked != true;
        }

        private void ChkCustomMode_CheckedChanged(object sender, RoutedEventArgs e) { ToggleManualMode(chkCustomMode.IsChecked == true); ToggleUI(!_isRecording); }

        private void ToggleManualMode(bool isManual)
        {
            Visibility manualVis = isManual ? Visibility.Visible : Visibility.Collapsed;
            Visibility autoVis = isManual ? Visibility.Collapsed : Visibility.Visible;
            if (txtCustomFPS != null) txtCustomFPS.Visibility = manualVis;
            if (txtCustomRes != null) txtCustomRes.Visibility = manualVis;
            if (cmbFPS != null) cmbFPS.Visibility = autoVis;
            if (sldScale != null) sldScale.Visibility = autoVis;
            if (lblScale != null) lblScale.Visibility = autoVis;
        }

        private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { }
        private void DynamicAudio_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { }
        private void ChkSchoolMode_CheckedChanged(object sender, RoutedEventArgs e) { ToggleUI(!_isRecording); }
        private void ChkBassboost_CheckedChanged(object sender, RoutedEventArgs e) { bool isBass = chkBassboost.IsChecked == true; sldSysVol.Maximum = isBass ? 30.0 : 1.0; sldMicVol.Maximum = isBass ? 30.0 : 1.0; }
        private Key _tempHotkey;
        private void BtnChangeHotkey_Click(object sender, RoutedEventArgs e) { gridHotkeyOverlay.Visibility = Visibility.Visible; stackKeyPress.Visibility = Visibility.Visible; stackConfirm.Visibility = Visibility.Collapsed; }
        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (gridHotkeyOverlay.Visibility != Visibility.Visible) return;

            if (e.Key == Key.Escape) { gridHotkeyOverlay.Visibility = Visibility.Collapsed; e.Handled = true; return; }
            
            // Onay ekranındaysak tuş basımını görmezden gel (sadece Evet/Hayır butonları çalışsın)
            if (stackConfirm.Visibility == Visibility.Visible) return;

            _tempHotkey = e.Key;
            lblNewHotkey.Text = $"TUŞ: {_tempHotkey}";
            stackKeyPress.Visibility = Visibility.Collapsed;
            stackConfirm.Visibility = Visibility.Visible;
            e.Handled = true;
        }
        private void BtnConfirmHotkey_Click(object sender, RoutedEventArgs e) { _hotkey = _tempHotkey; btnChangeHotkey.Content = $"KISAYOL: {_hotkey}"; gridHotkeyOverlay.Visibility = Visibility.Collapsed; UpdateGlobalHotkey(); }
        private void BtnCancelHotkey_Click(object sender, RoutedEventArgs e) { stackConfirm.Visibility = Visibility.Collapsed; stackKeyPress.Visibility = Visibility.Visible; }
        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e) { if (_isRecording) StopRecording(); IntPtr handle = new WindowInteropHelper(this).Handle; UnregisterHotKey(handle, HOTKEY_ID); }
    }
}