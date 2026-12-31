using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AntigravitySyncTool
{
    public class BackupItem
    {
        public string FolderPath { get; set; }
        public string FolderName { get; set; }
        public string DisplayTime { get; set; }
        public string Reason { get; set; }
        public string ConvCount { get; set; }
        public bool HasDb { get; set; }

        public override string ToString()
        {
            string dbFlag = HasDb ? "含索引DB" : "仅对话目录";
            return string.Format("{0}    |    {1}    |    {2} 个对话    |    {3}", DisplayTime, Reason, ConvCount, dbFlag);
        }
    }

    public class SyncMeta
    {
        public string ExportTime = "";
        public string Machine = "";
        public string ConvCount = "";
        public string SyncId = "";
    }

    public class SyncDiffStats
    {
        public int LocalOnly = 0;
        public int RelayOnly = 0;
        public int LocalNewer = 0;
        public int RelayNewer = 0;
        public int Same = 0;
        public List<string> SampleRelayFiles = new List<string>();

        public void AddRelaySample(string path)
        {
            if (SampleRelayFiles.Count >= 3 || string.IsNullOrEmpty(path)) return;
            string label = path;
            try
            {
                string trimmed = path.TrimEnd('\\', '/');
                string name = System.IO.Path.GetFileName(trimmed);
                string parent = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(trimmed));
                if (!string.IsNullOrEmpty(parent) && !string.IsNullOrEmpty(name))
                    label = parent + "\\" + name;
                else if (!string.IsNullOrEmpty(name))
                    label = name;
            }
            catch { }
            if (!SampleRelayFiles.Contains(label))
                SampleRelayFiles.Add(label);
        }
    }

    internal static class NativeGlass
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS
        {
            public int cxLeftWidth;
            public int cxRightWidth;
            public int cyTopHeight;
            public int cyBottomHeight;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

        public static void TryEnableWin11Backdrop(Window win, Border rootSurface)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(win).Handle;
                if (hwnd == IntPtr.Zero) return;

                // Ensure light titlebar & rounded corners on Win11
                int darkMode = 0;
                DwmSetWindowAttribute(hwnd, 20, ref darkMode, sizeof(int));
                int cornerPref = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(hwnd, 33, ref cornerPref, sizeof(int));

                // DWMWA_SYSTEMBACKDROP_TYPE = 38; 3 = Acrylic (TransientWindow), 2 = Mica
                int backdropType = 3;
                int hr = DwmSetWindowAttribute(hwnd, 38, ref backdropType, sizeof(int));
                if (hr != 0)
                {
                    backdropType = 2;
                    hr = DwmSetWindowAttribute(hwnd, 38, ref backdropType, sizeof(int));
                }

                if (hr == 0)
                {
                    HwndSource src = HwndSource.FromHwnd(hwnd);
                    if (src != null && src.CompositionTarget != null)
                    {
                        src.CompositionTarget.BackgroundColor = Colors.Transparent;
                    }
                    win.Background = Brushes.Transparent;
                    MARGINS m = new MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
                    DwmExtendFrameIntoClientArea(hwnd, ref m);

                    // Soft translucent crystal tint over real Win11 Acrylic/Mica
                    if (rootSurface != null)
                    {
                        rootSurface.Background = new SolidColorBrush(Color.FromArgb(165, 241, 246, 252));
                    }
                }
            }
            catch { }
        }
    }

    public class AppController
    {
        private readonly Window _win;
        private readonly string _localAgyDir;
        private readonly string _localProjectsDir;
        private readonly string _toolDataDir;
        private readonly string _configPath;
        private readonly string _backupsDir;
        private readonly string _logFilePath;
        private readonly object _logLock = new object();
        private readonly string[] _syncSubDirs = new string[] { "conversations", "brain", "annotations" };
        private readonly string[] _dbFiles = new string[] {
            "conversation_summaries.db",
            "conversation_summaries.db-wal",
            "conversation_summaries.db-shm"
        };

        // Header & Tabs
        private readonly Border _rootSurface;
        private readonly Border _bdProcPill;
        private readonly Ellipse _dotProcPulse;
        private readonly Ellipse _dotProcSolid;
        private readonly TextBlock _txtProcStatus;
        private readonly Button _btnCloseClient;

        private readonly RadioButton _tabBtnSync;
        private readonly RadioButton _tabBtnBackup;
        private readonly Border _tabSlider;
        private readonly TranslateTransform _tabSliderTransform;
        private readonly Grid _panelSync;
        private readonly Grid _panelBackup;

        // Tab 1 controls
        private readonly TextBlock _txtLocalPath;
        private readonly TextBlock _txtLocalSummary;
        private readonly Button _btnOpenLocal;

        private readonly TextBox _txtRelayPath;
        private readonly Button _btnBrowse;
        private readonly Button _btnOpenRelay;
        private readonly Border _bdRelayHighlight;
        private readonly TextBlock _txtRelayHighlight;
        private readonly TextBlock _txtRelayCount;
        private readonly TextBlock _txtSmartHint;
        private readonly Button _btnRefreshStatus;

        private readonly CheckBox _chkIncludeDb;
        private readonly CheckBox _chkExportMirror;
        private readonly RadioButton _rbMerge;
        private readonly RadioButton _rbOverwrite;
        private readonly Button _btnExport;
        private readonly Button _btnImport;

        private readonly CheckBox _chkAutoExport;
        private readonly ComboBox _cboAutoInterval;
        private readonly TextBlock _txtAutoCountdown;
        private readonly int[] _autoIntervals = new int[] { 5, 10, 20, 30, 45, 60, 90, 120 };
        private int _autoRemainingSec = 0;
        private readonly DispatcherTimer _autoTimer;
        private bool _isLoadingConfig = false;

        private readonly ToggleButton _tglAutoStart;
        private readonly ToggleButton _tglTrayResident;
        private readonly ToggleButton _tglShutdownAfterExport;
        private System.Windows.Forms.NotifyIcon _notifyIcon;
        private bool _reallyExit = false;
        private bool _shownTrayBalloon = false;
        private bool _startMinimized = false;
        private bool _pauseAutoTimer = false;
        private EventWaitHandle _showWindowEvent;
        private volatile bool _disposing = false;

        private readonly ProgressBar _progressSync;
        private readonly TextBox _txtMiniLog;
        private readonly Button _btnJumpLog;

        // Sync tracking
        private string _lastSyncedId = "";
        private string _lastSyncedRelay = "";
        private string _clientExePath = "";
        private DateTime _lastLaunchUtc = DateTime.MinValue;
        private int _hintVersion = 0;
        private DateTime _lastAutoRefreshUtc = DateTime.MinValue;

        // Tab 2 controls
        private readonly ListBox _lstBackups;
        private readonly TextBlock _txtNoBackups;
        private readonly Button _btnRestore;
        private readonly Button _btnManualBackup;
        private readonly Button _btnDeleteBackup;
        private readonly Button _btnOpenBackups;

        private readonly ProgressBar _progressBackup;
        private readonly TextBox _txtFullLog;
        private readonly Button _btnCopyLog;
        private readonly Button _btnClearLog;

        private readonly DispatcherTimer _statusTimer;
        private bool _isBusy = false;
        private int _currentTab = 0;

        public AppController(Window win, bool startMinimized, EventWaitHandle showWindowEvent)
        {
            _win = win;
            _startMinimized = startMinimized;
            _showWindowEvent = showWindowEvent;
            _localAgyDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity");
            _localProjectsDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "config", "projects");
            _toolDataDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AntigravitySyncTool");
            _configPath = System.IO.Path.Combine(_toolDataDir, "config.ini");
            _backupsDir = System.IO.Path.Combine(_toolDataDir, "backups");
            _logFilePath = System.IO.Path.Combine(_toolDataDir, "sync.log");

            EnsureDir(_toolDataDir);
            EnsureDir(_backupsDir);

            // Bind Header & Tabs
            _rootSurface = (Border)_win.FindName("RootSurface");
            _bdProcPill = (Border)_win.FindName("BdProcPill");
            _dotProcPulse = (Ellipse)_win.FindName("DotProcPulse");
            _dotProcSolid = (Ellipse)_win.FindName("DotProcSolid");
            _txtProcStatus = (TextBlock)_win.FindName("TxtProcStatus");
            _btnCloseClient = (Button)_win.FindName("BtnCloseClient");

            _tabBtnSync = (RadioButton)_win.FindName("TabBtnSync");
            _tabBtnBackup = (RadioButton)_win.FindName("TabBtnBackup");
            _tabSlider = (Border)_win.FindName("TabSlider");
            _tabSliderTransform = (TranslateTransform)_win.FindName("TabSliderTransform");
            _panelSync = (Grid)_win.FindName("PanelSync");
            _panelBackup = (Grid)_win.FindName("PanelBackup");

            // Bind Tab 1
            _txtLocalPath = (TextBlock)_win.FindName("TxtLocalPath");
            _txtLocalSummary = (TextBlock)_win.FindName("TxtLocalSummary");
            _btnOpenLocal = (Button)_win.FindName("BtnOpenLocal");

            _txtRelayPath = (TextBox)_win.FindName("TxtRelayPath");
            _btnBrowse = (Button)_win.FindName("BtnBrowse");
            _btnOpenRelay = (Button)_win.FindName("BtnOpenRelay");
            _bdRelayHighlight = (Border)_win.FindName("BdRelayHighlight");
            _txtRelayHighlight = (TextBlock)_win.FindName("TxtRelayHighlight");
            _txtRelayCount = (TextBlock)_win.FindName("TxtRelayCount");
            _txtSmartHint = (TextBlock)_win.FindName("TxtSmartHint");
            _btnRefreshStatus = (Button)_win.FindName("BtnRefreshStatus");

            _chkIncludeDb = (CheckBox)_win.FindName("ChkIncludeDb");
            _chkExportMirror = (CheckBox)_win.FindName("ChkExportMirror");
            _rbMerge = (RadioButton)_win.FindName("RbMerge");
            _rbOverwrite = (RadioButton)_win.FindName("RbOverwrite");
            _btnExport = (Button)_win.FindName("BtnExport");
            _btnImport = (Button)_win.FindName("BtnImport");

            _chkAutoExport = (CheckBox)_win.FindName("ChkAutoExport");
            _cboAutoInterval = (ComboBox)_win.FindName("CboAutoInterval");
            _txtAutoCountdown = (TextBlock)_win.FindName("TxtAutoCountdown");

            _tglAutoStart = (ToggleButton)_win.FindName("TglAutoStart");
            _tglTrayResident = (ToggleButton)_win.FindName("TglTrayResident");
            _tglShutdownAfterExport = (ToggleButton)_win.FindName("TglShutdownAfterExport");

            _progressSync = (ProgressBar)_win.FindName("ProgressSync");
            _txtMiniLog = (TextBox)_win.FindName("TxtMiniLog");
            _btnJumpLog = (Button)_win.FindName("BtnJumpLog");

            // Bind Tab 2
            _lstBackups = (ListBox)_win.FindName("LstBackups");
            _txtNoBackups = (TextBlock)_win.FindName("TxtNoBackups");
            _btnRestore = (Button)_win.FindName("BtnRestore");
            _btnManualBackup = (Button)_win.FindName("BtnManualBackup");
            _btnDeleteBackup = (Button)_win.FindName("BtnDeleteBackup");
            _btnOpenBackups = (Button)_win.FindName("BtnOpenBackups");

            _progressBackup = (ProgressBar)_win.FindName("ProgressBackup");
            _txtFullLog = (TextBox)_win.FindName("TxtFullLog");
            _btnCopyLog = (Button)_win.FindName("BtnCopyLog");
            _btnClearLog = (Button)_win.FindName("BtnClearLog");

            _txtLocalPath.Text = _localAgyDir;

            _win.SourceInitialized += delegate { NativeGlass.TryEnableWin11Backdrop(_win, _rootSurface); };
            _win.Loaded += delegate {
                UpdateTabSlider(false);
                StartAmbientAnimations();
                if (_startMinimized && _tglTrayResident.IsChecked == true)
                {
                    EnsureTrayIconVisible();
                    _win.Hide();
                    _win.ShowInTaskbar = true;
                }
            };
            _win.SizeChanged += delegate { UpdateTabSlider(false); };
            _win.Activated += OnWindowActivated;
            _win.Closing += OnWindowClosing;

            // Populate auto-export intervals
            foreach (int mins in _autoIntervals)
            {
                _cboAutoInterval.Items.Add(mins + " 分钟");
            }
            _cboAutoInterval.SelectedIndex = 2; // default 20 分钟

            // Tab switching
            _tabBtnSync.Checked += delegate { SwitchTab(0); };
            _tabBtnBackup.Checked += delegate { SwitchTab(1); };
            _btnJumpLog.Click += delegate { _tabBtnBackup.IsChecked = true; };

            // Events
            _btnOpenLocal.Click += OnOpenLocal;
            _btnCloseClient.Click += OnCloseClientClick;
            _btnBrowse.Click += OnBrowseRelay;
            _btnOpenRelay.Click += OnOpenRelay;
            _btnRefreshStatus.Click += OnRefreshStatusClick;
            _txtRelayPath.LostFocus += delegate { SaveConfig(); RefreshRelayMeta(); };

            _chkIncludeDb.Checked += delegate { SaveConfig(); UpdateSmartHintAsync(); };
            _chkIncludeDb.Unchecked += delegate { SaveConfig(); UpdateSmartHintAsync(); };
            _chkExportMirror.Checked += delegate { SaveConfig(); };
            _chkExportMirror.Unchecked += delegate { SaveConfig(); };
            _rbMerge.Checked += delegate { SaveConfig(); };
            _rbOverwrite.Checked += delegate { SaveConfig(); };

            _btnExport.Click += OnExportClick;
            _btnImport.Click += OnImportClick;

            _chkAutoExport.Checked += delegate { if (!_isLoadingConfig) { SaveConfig(); ResetAutoExportCountdown(); Log("已开启定时导出（每 " + GetSelectedAutoIntervalMinutes() + " 分钟执行一次）。"); } };
            _chkAutoExport.Unchecked += delegate { if (!_isLoadingConfig) { SaveConfig(); ResetAutoExportCountdown(); Log("已关闭定时导出。"); } };
            _cboAutoInterval.SelectionChanged += delegate { if (!_isLoadingConfig) { SaveConfig(); ResetAutoExportCountdown(); } };

            _tglAutoStart.Checked += OnAutoStartToggled;
            _tglAutoStart.Unchecked += OnAutoStartToggled;
            _tglTrayResident.Checked += delegate { if (!_isLoadingConfig) { SaveConfig(); EnsureTrayIconVisible(); Log("已开启【托盘常驻】：关闭窗口将最小化到右下角托盘。"); } };
            _tglTrayResident.Unchecked += delegate { if (!_isLoadingConfig) { SaveConfig(); Log("已关闭【托盘常驻】：点击关闭按钮将直接退出程序。"); } };
            _tglShutdownAfterExport.Checked += delegate { Log("已开启【收工延时关机】：下次手动导出完成后将倒计时 60 秒自动关机。"); };
            _tglShutdownAfterExport.Unchecked += delegate { Log("已取消【收工延时关机】。"); };

            _btnRestore.Click += OnRestoreClick;
            _btnManualBackup.Click += OnManualBackupClick;
            _btnDeleteBackup.Click += OnDeleteBackupClick;
            _btnOpenBackups.Click += OnOpenBackupsClick;

            _btnCopyLog.Click += OnCopyLogClick;
            _btnClearLog.Click += OnClearLogClick;

            _isLoadingConfig = true;
            LoadConfig();
            _tglAutoStart.IsChecked = IsAutoStartEnabled();
            _isLoadingConfig = false;

            InitTrayIcon();
            if (_startMinimized && _tglTrayResident.IsChecked == true)
            {
                _win.ShowInTaskbar = false;
                _win.WindowState = WindowState.Minimized;
            }

            RefreshLocalStatus();
            RefreshRelayMeta();
            _lastAutoRefreshUtc = DateTime.UtcNow;
            RefreshBackupList();
            ResetAutoExportCountdown();

            _statusTimer = new DispatcherTimer();
            _statusTimer.Interval = TimeSpan.FromSeconds(2);
            _statusTimer.Tick += delegate { if (!_isBusy) RefreshProcessIndicatorOnly(); };
            _statusTimer.Start();

            _autoTimer = new DispatcherTimer();
            _autoTimer.Interval = TimeSpan.FromSeconds(1);
            _autoTimer.Tick += OnAutoTimerTick;
            _autoTimer.Start();

            if (_showWindowEvent != null)
            {
                Thread wakeThread = new Thread((ThreadStart)delegate {
                    while (!_disposing)
                    {
                        try
                        {
                            if (_showWindowEvent != null && _showWindowEvent.WaitOne())
                            {
                                if (_disposing) break;
                                InvokeUI(delegate { ShowMainWindow(); });
                            }
                        }
                        catch { break; }
                    }
                });
                wakeThread.IsBackground = true;
                wakeThread.Start();
            }

            Log("工具已就绪，本机目录已自动锁定。");
            if (_chkAutoExport.IsChecked == true)
            {
                Log(string.Format("定时导出已记住为开启状态（每 {0} 分钟），将在本轮倒计时结束后首次执行。", GetSelectedAutoIntervalMinutes()));
            }
            if (string.IsNullOrEmpty(_txtRelayPath.Text.Trim()))
            {
                Log("提示：首次使用请先点击【浏览...】选择中转站目录（OneDrive 或 U 盘目录）。");
            }
        }

        private void StartAmbientAnimations()
        {
            // Breathing pulse on status dot
            DoubleAnimation pulseOpacity = new DoubleAnimation(0.85, 0.15, TimeSpan.FromSeconds(1.2));
            pulseOpacity.AutoReverse = true;
            pulseOpacity.RepeatBehavior = RepeatBehavior.Forever;
            _dotProcPulse.BeginAnimation(UIElement.OpacityProperty, pulseOpacity);

            ScaleTransform st = _dotProcPulse.RenderTransform as ScaleTransform;
            if (st != null)
            {
                DoubleAnimation pulseScale = new DoubleAnimation(1.0, 1.85, TimeSpan.FromSeconds(1.2));
                pulseScale.AutoReverse = true;
                pulseScale.RepeatBehavior = RepeatBehavior.Forever;
                pulseScale.EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut };
                st.BeginAnimation(ScaleTransform.ScaleXProperty, pulseScale);
                st.BeginAnimation(ScaleTransform.ScaleYProperty, pulseScale);
            }

            // Gentle drift on background crystal orbs
            TranslateTransform orb1 = _win.FindName("Orb1Transform") as TranslateTransform;
            if (orb1 != null)
            {
                DoubleAnimation a1 = new DoubleAnimation(0, 26, TimeSpan.FromSeconds(9));
                a1.AutoReverse = true;
                a1.RepeatBehavior = RepeatBehavior.Forever;
                a1.EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut };
                orb1.BeginAnimation(TranslateTransform.XProperty, a1);

                DoubleAnimation a2 = new DoubleAnimation(0, -18, TimeSpan.FromSeconds(11));
                a2.AutoReverse = true;
                a2.RepeatBehavior = RepeatBehavior.Forever;
                a2.EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut };
                orb1.BeginAnimation(TranslateTransform.YProperty, a2);
            }

            TranslateTransform orb2 = _win.FindName("Orb2Transform") as TranslateTransform;
            if (orb2 != null)
            {
                DoubleAnimation b1 = new DoubleAnimation(0, -24, TimeSpan.FromSeconds(10));
                b1.AutoReverse = true;
                b1.RepeatBehavior = RepeatBehavior.Forever;
                b1.EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut };
                orb2.BeginAnimation(TranslateTransform.XProperty, b1);

                DoubleAnimation b2 = new DoubleAnimation(0, 20, TimeSpan.FromSeconds(12));
                b2.AutoReverse = true;
                b2.RepeatBehavior = RepeatBehavior.Forever;
                b2.EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut };
                orb2.BeginAnimation(TranslateTransform.YProperty, b2);
            }
        }

        private void SwitchTab(int index)
        {
            if (_panelSync == null || _panelBackup == null) return;
            _currentTab = index;
            Grid target = (index == 0) ? _panelSync : _panelBackup;
            Grid other = (index == 0) ? _panelBackup : _panelSync;

            other.Visibility = Visibility.Collapsed;
            target.Visibility = Visibility.Visible;

            // Smooth fade + gentle lift entrance
            target.Opacity = 0;
            TranslateTransform tt = target.RenderTransform as TranslateTransform;
            if (tt == null)
            {
                tt = new TranslateTransform(0, 8);
                target.RenderTransform = tt;
            }
            else
            {
                tt.Y = 8;
            }

            CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            DoubleAnimation fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };
            DoubleAnimation slideUp = new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease };
            target.BeginAnimation(UIElement.OpacityProperty, fadeIn);
            tt.BeginAnimation(TranslateTransform.YProperty, slideUp);

            UpdateTabSlider(true);
            if (index == 1) _txtFullLog.ScrollToEnd();
        }

        private void UpdateTabSlider(bool animate)
        {
            if (_tabSlider == null || _tabBtnSync == null || _tabBtnBackup == null) return;
            _tabBtnSync.UpdateLayout();
            _tabBtnBackup.UpdateLayout();

            RadioButton activeBtn = (_currentTab == 0) ? _tabBtnSync : _tabBtnBackup;
            double targetW = activeBtn.ActualWidth;
            double targetX = (_currentTab == 0) ? 0 : (_tabBtnSync.ActualWidth + 4);
            if (targetW <= 0) return;

            if (!animate)
            {
                _tabSlider.BeginAnimation(FrameworkElement.WidthProperty, null);
                _tabSliderTransform.BeginAnimation(TranslateTransform.XProperty, null);
                _tabSlider.Width = targetW;
                _tabSliderTransform.X = targetX;
            }
            else
            {
                CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                DoubleAnimation animW = new DoubleAnimation(targetW, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease };
                DoubleAnimation animX = new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease };
                _tabSlider.BeginAnimation(FrameworkElement.WidthProperty, animW);
                _tabSliderTransform.BeginAnimation(TranslateTransform.XProperty, animX);
            }
        }

        private void LoadConfig()
        {
            if (!File.Exists(_configPath)) return;
            try
            {
                string[] lines = File.ReadAllLines(_configPath, Encoding.UTF8);
                foreach (string raw in lines)
                {
                    int idx = raw.IndexOf('=');
                    if (idx <= 0) continue;
                    string key = raw.Substring(0, idx).Trim();
                    string val = raw.Substring(idx + 1).Trim();
                    if (key == "RelayPath") _txtRelayPath.Text = val;
                    else if (key == "IncludeDb") _chkIncludeDb.IsChecked = (val != "0");
                    else if (key == "ExportMirror") _chkExportMirror.IsChecked = (val != "0");
                    else if (key == "AutoExportEnabled") _chkAutoExport.IsChecked = (val == "1");
                    else if (key == "AutoExportInterval")
                    {
                        int mins;
                        if (int.TryParse(val, out mins))
                        {
                            int foundIdx = Array.IndexOf(_autoIntervals, mins);
                            if (foundIdx >= 0) _cboAutoInterval.SelectedIndex = foundIdx;
                        }
                    }
                    else if (key == "TrayResident") _tglTrayResident.IsChecked = (val == "1");
                    else if (key == "LastSyncedId") _lastSyncedId = val;
                    else if (key == "LastSyncedRelay") _lastSyncedRelay = val;
                    else if (key == "ClientExePath") _clientExePath = val;
                    else if (key == "ImportMode")
                    {
                        if (val == "overwrite") _rbOverwrite.IsChecked = true;
                        else _rbMerge.IsChecked = true;
                    }
                }
            }
            catch { }
        }

        private void SaveConfig()
        {
            if (_isLoadingConfig) return;
            try
            {
                EnsureDir(_toolDataDir);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("RelayPath=" + _txtRelayPath.Text.Trim());
                sb.AppendLine("IncludeDb=" + (_chkIncludeDb.IsChecked == true ? "1" : "0"));
                sb.AppendLine("ExportMirror=" + (_chkExportMirror.IsChecked == true ? "1" : "0"));
                sb.AppendLine("AutoExportEnabled=" + (_chkAutoExport.IsChecked == true ? "1" : "0"));
                sb.AppendLine("AutoExportInterval=" + GetSelectedAutoIntervalMinutes());
                sb.AppendLine("TrayResident=" + (_tglTrayResident.IsChecked == true ? "1" : "0"));
                sb.AppendLine("ImportMode=" + (_rbOverwrite.IsChecked == true ? "overwrite" : "merge"));
                sb.AppendLine("LastSyncedId=" + _lastSyncedId);
                sb.AppendLine("LastSyncedRelay=" + _lastSyncedRelay);
                sb.AppendLine("ClientExePath=" + _clientExePath);
                File.WriteAllText(_configPath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        private List<Process> GetAntigravityProcesses()
        {
            List<Process> result = new List<Process>();
            int myId = Process.GetCurrentProcess().Id;
            try
            {
                foreach (Process p in Process.GetProcesses())
                {
                    try
                    {
                        if (p.Id == myId) continue;
                        string name = p.ProcessName;
                        if (name.IndexOf("antigravity", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            name.IndexOf("SyncTool", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            result.Add(p);
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return result;
        }

        private bool IsAntigravityRunning(out List<string> matchedNames)
        {
            matchedNames = new List<string>();
            foreach (Process p in GetAntigravityProcesses())
            {
                try
                {
                    string name = p.ProcessName;
                    if (!matchedNames.Contains(name))
                        matchedNames.Add(name);
                }
                catch { }
            }
            return matchedNames.Count > 0;
        }

        private void TryRememberClientExePath(List<Process> procs)
        {
            if (procs == null || procs.Count == 0) return;
            foreach (Process p in procs)
            {
                try
                {
                    if (p.MainModule == null) continue;
                    string exe = p.MainModule.FileName;
                    if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) continue;
                    if (string.Equals(System.IO.Path.GetFileName(exe), "Antigravity.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.Equals(_clientExePath, exe, StringComparison.OrdinalIgnoreCase))
                        {
                            _clientExePath = exe;
                            SaveConfig();
                        }
                        return;
                    }
                }
                catch { }
            }
        }

        private string FindAntigravityLaunchTarget()
        {
            if (!string.IsNullOrEmpty(_clientExePath) && File.Exists(_clientExePath))
                return _clientExePath;

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string[] candidates = new string[] {
                System.IO.Path.Combine(localAppData, "Programs", "antigravity", "Antigravity.exe"),
                System.IO.Path.Combine(localAppData, "Antigravity", "Antigravity.exe"),
                System.IO.Path.Combine(programFiles, "Antigravity", "Antigravity.exe"),
                System.IO.Path.Combine(programFilesX86, "Antigravity", "Antigravity.exe")
            };
            foreach (string c in candidates)
            {
                if (!string.IsNullOrEmpty(c) && File.Exists(c))
                {
                    _clientExePath = c;
                    SaveConfig();
                    return c;
                }
            }

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string[] shortcuts = new string[] {
                System.IO.Path.Combine(appData, "Microsoft", "Windows", "Start Menu", "Programs", "Antigravity.lnk"),
                System.IO.Path.Combine(appData, "Microsoft", "Windows", "Start Menu", "Programs", "Antigravity", "Antigravity.lnk")
            };
            foreach (string lnk in shortcuts)
            {
                if (!string.IsNullOrEmpty(lnk) && File.Exists(lnk))
                    return lnk;
            }
            return "";
        }

        private void OnLaunchClient()
        {
            if (_isBusy || _pauseAutoTimer) return;
            if ((DateTime.UtcNow - _lastLaunchUtc).TotalSeconds < 2.5) return;

            string target = FindAntigravityLaunchTarget();
            if (string.IsNullOrEmpty(target))
            {
                _pauseAutoTimer = true;
                try
                {
                    OpenFileDialog dlg = new OpenFileDialog();
                    dlg.Title = "请选择 Antigravity.exe 客户端程序";
                    dlg.Filter = "Antigravity 客户端 (*.exe)|*.exe|所有文件 (*.*)|*.*";
                    if (dlg.ShowDialog(_win) == true && File.Exists(dlg.FileName))
                    {
                        _clientExePath = dlg.FileName;
                        SaveConfig();
                        target = _clientExePath;
                    }
                    else
                    {
                        return;
                    }
                }
                finally { _pauseAutoTimer = false; }
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(target);
                psi.UseShellExecute = true;
                Process.Start(psi);
                _lastLaunchUtc = DateTime.UtcNow;
                Log("正在启动 Antigravity 客户端...");
            }
            catch (Exception ex)
            {
                Log("[错误] 启动客户端失败：" + FormatExceptionDetail(ex));
                MessageBox.Show(_win, "启动 Antigravity 客户端失败：\n" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void RefreshProcessIndicatorOnly()
        {
            List<Process> procs = GetAntigravityProcesses();
            List<string> names = new List<string>();
            foreach (Process p in procs)
            {
                try
                {
                    string name = p.ProcessName;
                    if (!names.Contains(name))
                        names.Add(name);
                }
                catch { }
            }
            bool running = names.Count > 0;
            if (running)
            {
                if (string.IsNullOrEmpty(_clientExePath) || !File.Exists(_clientExePath))
                    TryRememberClientExePath(procs);
                _txtProcStatus.Text = "客户端运行中 (" + string.Join(", ", names.ToArray()) + ")";
                _txtProcStatus.Foreground = BrushFromHex("#B91C1C");
                _bdProcPill.Background = BrushFromHex("#E6FEF2F2");
                _bdProcPill.BorderBrush = BrushFromHex("#FECACA");
                _dotProcPulse.Fill = BrushFromHex("#F87171");
                _dotProcSolid.Fill = BrushFromHex("#DC2626");
                if (_btnCloseClient != null)
                {
                    _btnCloseClient.Content = "一键关闭客户端";
                    _btnCloseClient.Background = BrushFromHex("#FFF1F2");
                    _btnCloseClient.BorderBrush = BrushFromHex("#FCA5A5");
                    _btnCloseClient.Foreground = BrushFromHex("#B91C1C");
                    _btnCloseClient.ToolTip = "安全关闭正在运行的 Antigravity 客户端";
                    _btnCloseClient.IsEnabled = !_isBusy;
                }
            }
            else
            {
                _txtProcStatus.Text = "客户端已关闭 · 可安全操作";
                _txtProcStatus.Foreground = BrushFromHex("#047857");
                _bdProcPill.Background = BrushFromHex("#E6ECFDF5");
                _bdProcPill.BorderBrush = BrushFromHex("#A7F3D0");
                _dotProcPulse.Fill = BrushFromHex("#34D399");
                _dotProcSolid.Fill = BrushFromHex("#059669");
                if (_btnCloseClient != null)
                {
                    _btnCloseClient.Content = "重启客户端";
                    _btnCloseClient.Background = BrushFromHex("#ECFDF5");
                    _btnCloseClient.BorderBrush = BrushFromHex("#6EE7B7");
                    _btnCloseClient.Foreground = BrushFromHex("#047857");
                    _btnCloseClient.ToolTip = "重新启动 Antigravity 客户端";
                    _btnCloseClient.IsEnabled = !_isBusy;
                }
            }
        }

        private void OnCloseClientClick(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _pauseAutoTimer) return;
            List<string> names;
            if (!IsAntigravityRunning(out names))
            {
                OnLaunchClient();
                return;
            }

            MessageBoxResult confirm;
            _pauseAutoTimer = true;
            try
            {
                confirm = MessageBox.Show(_win,
                    "确认一键关闭正在运行的 Antigravity 客户端吗？\n检测到的进程：" + string.Join(", ", names.ToArray()) +
                    "\n\n工具会先尝试正常关闭窗口以安全保存数据，若 3 秒内未退出则强制结束进程。",
                    "确认关闭客户端", MessageBoxButton.YesNo, MessageBoxImage.Question);
            }
            finally { _pauseAutoTimer = false; }
            if (confirm != MessageBoxResult.Yes) return;

            SetBusy(true);
            RunBackground(delegate {
                try
                {
                    Log("正在尝试正常关闭 Antigravity 客户端...");
                    foreach (Process p in GetAntigravityProcesses())
                    {
                        try { p.CloseMainWindow(); } catch { }
                    }

                    List<string> remaining = new List<string>();
                    for (int i = 0; i < 12; i++)
                    {
                        Thread.Sleep(250);
                        if (!IsAntigravityRunning(out remaining)) break;
                    }

                    if (IsAntigravityRunning(out remaining))
                    {
                        Log("部分进程未响应正常退出，正在强制结束...");
                        foreach (Process p in GetAntigravityProcesses())
                        {
                            try { p.Kill(); } catch { }
                        }
                        Thread.Sleep(400);
                    }

                    if (!IsAntigravityRunning(out remaining))
                    {
                        Log("已成功关闭 Antigravity 客户端，现在可以安全执行导出或导入。");
                    }
                    else
                    {
                        string msg = "以下进程未能关闭（可能需要管理员权限）：" + string.Join(", ", remaining.ToArray());
                        Log("[警告] " + msg);
                        InvokeUI(delegate { MessageBox.Show(_win, msg, "未能完全关闭", MessageBoxButton.OK, MessageBoxImage.Warning); });
                    }
                }
                catch (Exception ex)
                {
                    Log("[错误] 关闭客户端失败：" + ex.Message);
                    InvokeUI(delegate { MessageBox.Show(_win, "关闭客户端失败：\n" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error); });
                }
                finally
                {
                    InvokeUI(delegate { SetBusy(false); RefreshLocalStatus(); UpdateSmartHintAsync(); });
                }
            });
        }

        private void RefreshLocalStatus()
        {
            RefreshProcessIndicatorOnly();
            if (!Directory.Exists(_localAgyDir))
            {
                _txtLocalSummary.Text = "未找到本机 .gemini\\antigravity 目录";
                return;
            }
            int convCount = CountConversations(_localAgyDir);
            int brainCount = CountDirectories(System.IO.Path.Combine(_localAgyDir, "brain"));
            int projCount = CountUserProjects(_localProjectsDir);
            bool hasDb = File.Exists(System.IO.Path.Combine(_localAgyDir, "conversation_summaries.db"));
            _txtLocalSummary.Text = string.Format("项目：{0} 个    |    对话：{1} 个    |    Brain 目录：{2} 个    |    索引 DB：{3}",
                projCount, convCount, brainCount, hasDb ? "存在" : "无");
        }

        private SyncMeta ReadSyncMeta(string relayDir)
        {
            SyncMeta meta = new SyncMeta();
            if (string.IsNullOrEmpty(relayDir) || !Directory.Exists(relayDir)) return meta;
            string metaFile = System.IO.Path.Combine(relayDir, "sync_meta.txt");
            if (!File.Exists(metaFile)) return meta;
            try
            {
                foreach (string line in File.ReadAllLines(metaFile, Encoding.UTF8))
                {
                    if (line.StartsWith("ExportTime=")) meta.ExportTime = line.Substring(11).Trim();
                    else if (line.StartsWith("Machine=")) meta.Machine = line.Substring(8).Trim();
                    else if (line.StartsWith("ConvCount=")) meta.ConvCount = line.Substring(10).Trim();
                    else if (line.StartsWith("SyncId=")) meta.SyncId = line.Substring(7).Trim();
                }
            }
            catch { }
            return meta;
        }

        private string GetRelaySyncKey(SyncMeta meta)
        {
            if (meta == null) return "";
            if (!string.IsNullOrEmpty(meta.SyncId)) return meta.SyncId;
            if (!string.IsNullOrEmpty(meta.ExportTime)) return meta.ExportTime + "_" + meta.Machine;
            return "";
        }

        private bool IsSelfSyncedRelay(string relay, SyncMeta meta, string savedId, string savedRelay)
        {
            string relayKey = GetRelaySyncKey(meta);
            if (string.IsNullOrEmpty(relayKey)) return false;
            if (string.Equals(savedId, "RESTORED", StringComparison.Ordinal)) return false;
            bool idMatched = string.Equals(savedRelay, relay, StringComparison.OrdinalIgnoreCase) &&
                             string.Equals(savedId, relayKey, StringComparison.Ordinal);
            if (idMatched) return true;
            return !string.IsNullOrEmpty(meta.Machine) &&
                   string.Equals(meta.Machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase);
        }

        private void OnRefreshStatusClick(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _pauseAutoTimer) return;
            RefreshAllStatus(true);
        }

        private void OnWindowActivated(object sender, EventArgs e)
        {
            TryAutoRefreshOnActivate();
        }

        private void TryAutoRefreshOnActivate()
        {
            if (_isBusy || _pauseAutoTimer || _disposing) return;
            if ((DateTime.UtcNow - _lastAutoRefreshUtc).TotalSeconds < 3.0) return;
            RefreshAllStatus(false);
        }

        private void RefreshAllStatus(bool isManual)
        {
            _lastAutoRefreshUtc = DateTime.UtcNow;
            RefreshLocalStatus();
            RefreshRelayMeta(isManual);
        }

        private void RefreshRelayMeta(bool showRefreshingState = false)
        {
            string relay = _txtRelayPath.Text.Trim();
            if (string.IsNullOrEmpty(relay))
            {
                _bdRelayHighlight.Visibility = Visibility.Collapsed;
                _txtRelayCount.Text = "尚未选择中转站目录（首次请点击右侧【浏览...】选择）";
                UpdateSmartHintAsync(showRefreshingState);
                return;
            }
            if (!Directory.Exists(relay))
            {
                _bdRelayHighlight.Visibility = Visibility.Collapsed;
                _txtRelayCount.Text = "目录当前不可访问或尚未创建：" + relay;
                UpdateSmartHintAsync(showRefreshingState);
                return;
            }
            SyncMeta meta = ReadSyncMeta(relay);
            int projCount = CountUserProjects(System.IO.Path.Combine(relay, "projects"));
            if (!string.IsNullOrEmpty(meta.ExportTime) || !string.IsNullOrEmpty(meta.Machine))
            {
                _bdRelayHighlight.Visibility = Visibility.Visible;
                _txtRelayHighlight.Text = string.Format("最新导出：{0}   |   来源电脑：{1}", meta.ExportTime, meta.Machine);
                string countText = string.IsNullOrEmpty(meta.ConvCount) ? CountConversations(relay).ToString() : meta.ConvCount;
                if (projCount > 0)
                    _txtRelayCount.Text = string.Format("中转站含 {0} 个对话文件 · {1} 个项目配置", countText, projCount);
                else
                    _txtRelayCount.Text = string.Format("中转站含 {0} 个对话文件", countText);
            }
            else
            {
                _bdRelayHighlight.Visibility = Visibility.Collapsed;
                int c = CountConversations(relay);
                if (projCount > 0)
                    _txtRelayCount.Text = string.Format("中转站目录已就绪（当前含 {0} 个对话文件 · {1} 个项目配置，尚无导出记录）", c, projCount);
                else
                    _txtRelayCount.Text = string.Format("中转站目录已就绪（当前含 {0} 个对话文件，尚无导出记录）", c);
            }
            UpdateSmartHintAsync(showRefreshingState);
        }

        private void UpdateSmartHintAsync(bool showRefreshingState = false)
        {
            if (_txtSmartHint == null) return;
            string relay = _txtRelayPath.Text.Trim();
            bool includeDb = (_chkIncludeDb.IsChecked == true);
            string savedId = _lastSyncedId;
            string savedRelay = _lastSyncedRelay;
            int myVersion = Interlocked.Increment(ref _hintVersion);

            if (string.IsNullOrEmpty(relay) || !Directory.Exists(relay))
            {
                _txtSmartHint.Text = "请先选择有效的中转站目录";
                if (_btnRefreshStatus != null)
                {
                    _btnRefreshStatus.Content = "↻ 刷新状态";
                    _btnRefreshStatus.IsEnabled = !_isBusy;
                    _btnRefreshStatus.ToolTip = "重新检测本机与中转站的最新状态及差异";
                }
                return;
            }

            if (showRefreshingState)
            {
                _txtSmartHint.Text = "正在对比本机与中转站...";
                if (_btnRefreshStatus != null)
                {
                    _btnRefreshStatus.IsEnabled = false;
                    _btnRefreshStatus.Content = "刷新中...";
                }
            }

            RunBackground(delegate {
                string hint = "正在对比本机与中转站...";
                try
                {
                    bool hasRelayData = false;
                    foreach (string sub in _syncSubDirs)
                    {
                        if (Directory.Exists(System.IO.Path.Combine(relay, sub))) { hasRelayData = true; break; }
                    }
                    if (!hasRelayData && Directory.Exists(System.IO.Path.Combine(relay, "projects")))
                    {
                        hasRelayData = true;
                    }
                    if (!hasRelayData)
                    {
                        hint = "中转站暂无数据，建议先【导出到中转站】";
                    }
                    else
                    {
                        SyncMeta meta = ReadSyncMeta(relay);
                        string relayKey = GetRelaySyncKey(meta);
                        bool hasRelayMeta = !string.IsNullOrEmpty(relayKey);
                        bool isSelfRelay = IsSelfSyncedRelay(relay, meta, savedId, savedRelay);
                        bool unsyncedFromOther = hasRelayMeta
                            && !string.IsNullOrEmpty(meta.Machine)
                            && !string.Equals(meta.Machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase)
                            && !isSelfRelay;

                        SyncDiffStats stats = CompareDirectories(_localAgyDir, relay, includeDb);
                        int relayChanges = stats.RelayNewer + stats.RelayOnly;
                        int localChanges = stats.LocalNewer + stats.LocalOnly;

                        if (isSelfRelay && stats.RelayNewer == 0 && stats.RelayOnly > 0)
                        {
                            if (localChanges > 0)
                                hint = string.Format("本机较新（+{0} 改动 / 已删 {1} 项），完工后建议【导出到中转站】", localChanges, stats.RelayOnly);
                            else
                                hint = string.Format("本机已删除 {0} 项，完工后建议【导出到中转站】同步清理", stats.RelayOnly);
                        }
                        else if (relayChanges > 0 && localChanges > 0)
                        {
                            if (stats.RelayNewer > 0)
                                hint = string.Format("本机改动 +{0} / 中转站较新 +{1}，建议先【增量导入本机】", localChanges, relayChanges);
                            else
                                hint = string.Format("本机改动 +{0} / 中转站待导入 {1}，建议先【增量导入本机】", localChanges, stats.RelayOnly);
                        }
                        else if (relayChanges > 0)
                        {
                            if (!string.IsNullOrEmpty(meta.Machine) && !string.Equals(meta.Machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                                hint = string.Format("中转站有来自 {0} 的待导入内容（{1} 项），建议先【导入本机】", meta.Machine, relayChanges);
                            else
                                hint = string.Format("中转站有待导入内容（{0} 项），建议先【导入本机】", relayChanges);
                        }
                        else if (localChanges > 0)
                        {
                            hint = string.Format("本机较新（+{0} 项改动），完工后建议【导出到中转站】", localChanges);
                        }
                        else
                        {
                            hint = "本机与中转站已同步一致";
                        }
                    }
                }
                catch (IOException)
                {
                    hint = "部分文件正在同步或被占用，请稍后点击【刷新状态】重试";
                }
                catch (UnauthorizedAccessException)
                {
                    hint = "部分文件正在同步或被占用，请稍后点击【刷新状态】重试";
                }
                catch
                {
                    hint = "就绪（导出或导入前请先关闭客户端）";
                }

                InvokeUI(delegate {
                    if (myVersion == _hintVersion && _txtSmartHint != null)
                    {
                        _txtSmartHint.Text = hint;
                        if (_btnRefreshStatus != null)
                        {
                            _btnRefreshStatus.Content = "↻ 刷新状态";
                            _btnRefreshStatus.IsEnabled = !_isBusy;
                            _btnRefreshStatus.ToolTip = "重新检测本机与中转站的最新状态及差异（上次检测：" + DateTime.Now.ToString("HH:mm:ss") + "）";
                        }
                    }
                });
            });
        }

        private SyncDiffStats CompareDirectories(string localRoot, string relayRoot, bool includeDb)
        {
            SyncDiffStats stats = new SyncDiffStats();
            foreach (string sub in _syncSubDirs)
            {
                string lDir = System.IO.Path.Combine(localRoot, sub);
                string rDir = System.IO.Path.Combine(relayRoot, sub);
                CompareDirRecursive(lDir, rDir, stats);
            }
            if (includeDb)
            {
                string lDb = System.IO.Path.Combine(localRoot, "conversation_summaries.db");
                string rDb = System.IO.Path.Combine(relayRoot, "conversation_summaries.db");
                CompareSingleFile(lDb, rDb, stats);
            }
            CompareProjectsDir(_localProjectsDir, System.IO.Path.Combine(relayRoot, "projects"), stats);
            return stats;
        }

        private bool IsSidecarProjectFile(string filePath)
        {
            try
            {
                string content = File.ReadAllText(filePath, Encoding.UTF8);
                return content.IndexOf("\"sidecar\"", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return false;
            }
        }

        private bool IsUserProjectFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !filePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return false;
            return !IsSidecarProjectFile(filePath);
        }

        private int CountUserProjects(string projectsDir)
        {
            if (string.IsNullOrEmpty(projectsDir) || !Directory.Exists(projectsDir)) return 0;
            int count = 0;
            try
            {
                foreach (string f in Directory.GetFiles(projectsDir, "*.json"))
                {
                    if (IsUserProjectFile(f)) count++;
                }
            }
            catch { }
            return count;
        }

        private void CompareProjectsDir(string localProjDir, string relayProjDir, SyncDiffStats stats)
        {
            bool lExists = Directory.Exists(localProjDir);
            bool rExists = Directory.Exists(relayProjDir);
            if (!lExists && !rExists) return;

            if (lExists && !rExists)
            {
                stats.LocalOnly += CountUserProjects(localProjDir);
                return;
            }
            if (!lExists && rExists)
            {
                stats.RelayOnly += CountUserProjects(relayProjDir);
                stats.AddRelaySample(relayProjDir);
                return;
            }

            foreach (string lFile in Directory.GetFiles(localProjDir, "*.json"))
            {
                if (!IsUserProjectFile(lFile)) continue;
                string name = System.IO.Path.GetFileName(lFile);
                string rFile = System.IO.Path.Combine(relayProjDir, name);
                if (!File.Exists(rFile) || !IsUserProjectFile(rFile))
                    stats.LocalOnly++;
                else
                    CompareSingleFile(lFile, rFile, stats);
            }
            foreach (string rFile in Directory.GetFiles(relayProjDir, "*.json"))
            {
                if (!IsUserProjectFile(rFile)) continue;
                string name = System.IO.Path.GetFileName(rFile);
                string lFile = System.IO.Path.Combine(localProjDir, name);
                if (!File.Exists(lFile) || !IsUserProjectFile(lFile))
                {
                    stats.RelayOnly++;
                    stats.AddRelaySample(rFile);
                }
            }
        }

        private void SyncProjectsDirectory(string srcDir, string dstDir, bool mirrorMode, bool forceOverwrite, bool hotReadShared, ref int copied, ref int skipped, ref int deleted)
        {
            if (string.IsNullOrEmpty(srcDir) || !Directory.Exists(srcDir)) return;

            List<string> userFiles = new List<string>();
            foreach (string f in Directory.GetFiles(srcDir, "*.json"))
            {
                if (IsUserProjectFile(f)) userFiles.Add(f);
            }

            if (userFiles.Count == 0 && !Directory.Exists(dstDir)) return;
            EnsureDir(dstDir);

            foreach (string file in userFiles)
            {
                string fileName = System.IO.Path.GetFileName(file);
                string destFile = System.IO.Path.Combine(dstDir, fileName);
                bool shouldCopy = true;
                if (!forceOverwrite && File.Exists(destFile))
                {
                    if (IsFileSame(file, destFile))
                    {
                        shouldCopy = false;
                    }
                    else if (!mirrorMode)
                    {
                        FileInfo fiSrc = new FileInfo(file);
                        FileInfo fiDst = new FileInfo(destFile);
                        if (fiSrc.LastWriteTimeUtc > fiDst.LastWriteTimeUtc ||
                            (Math.Abs((fiSrc.LastWriteTimeUtc - fiDst.LastWriteTimeUtc).TotalSeconds) <= 2.0 && fiSrc.Length != fiDst.Length))
                        {
                            shouldCopy = true;
                        }
                        else
                        {
                            shouldCopy = false;
                        }
                    }
                }
                if (shouldCopy)
                {
                    if (hotReadShared)
                    {
                        try { CopyFileReadShared(file, destFile); copied++; }
                        catch { skipped++; }
                    }
                    else
                    {
                        File.Copy(file, destFile, true);
                        copied++;
                    }
                }
                else
                {
                    skipped++;
                }
            }

            if (mirrorMode && Directory.Exists(dstDir))
            {
                foreach (string dstFile in Directory.GetFiles(dstDir, "*.json"))
                {
                    if (!IsUserProjectFile(dstFile)) continue;
                    string fileName = System.IO.Path.GetFileName(dstFile);
                    string correspondingSrc = System.IO.Path.Combine(srcDir, fileName);
                    if (!File.Exists(correspondingSrc) || !IsUserProjectFile(correspondingSrc))
                    {
                        try
                        {
                            SafeDeleteFile(dstFile);
                            deleted++;
                        }
                        catch
                        {
                            if (!hotReadShared) throw;
                        }
                    }
                }
            }
        }

        private void CompareDirRecursive(string localDir, string relayDir, SyncDiffStats stats)
        {
            bool lExists = Directory.Exists(localDir);
            bool rExists = Directory.Exists(relayDir);
            if (!lExists && !rExists) return;

            if (lExists && !rExists)
            {
                stats.LocalOnly += CountFilesRecursive(localDir, true);
                return;
            }
            if (!lExists && rExists)
            {
                stats.RelayOnly += CountFilesRecursive(relayDir, true);
                stats.AddRelaySample(relayDir);
                return;
            }

            foreach (string lFile in Directory.GetFiles(localDir))
            {
                string name = System.IO.Path.GetFileName(lFile);
                if (IsTempSyncFile(name)) continue;
                string rFile = System.IO.Path.Combine(relayDir, name);
                if (!File.Exists(rFile))
                    stats.LocalOnly++;
                else
                    CompareSingleFile(lFile, rFile, stats);
            }
            foreach (string rFile in Directory.GetFiles(relayDir))
            {
                string name = System.IO.Path.GetFileName(rFile);
                if (IsTempSyncFile(name)) continue;
                string lFile = System.IO.Path.Combine(localDir, name);
                if (!File.Exists(lFile))
                {
                    stats.RelayOnly++;
                    stats.AddRelaySample(rFile);
                }
            }

            foreach (string lSub in Directory.GetDirectories(localDir))
            {
                string name = System.IO.Path.GetFileName(lSub);
                CompareDirRecursive(lSub, System.IO.Path.Combine(relayDir, name), stats);
            }
            foreach (string rSub in Directory.GetDirectories(relayDir))
            {
                string name = System.IO.Path.GetFileName(rSub);
                string lSub = System.IO.Path.Combine(localDir, name);
                if (!Directory.Exists(lSub))
                {
                    stats.RelayOnly += CountFilesRecursive(rSub, true);
                    stats.AddRelaySample(rSub);
                }
            }
        }

        private void CompareSingleFile(string localFile, string relayFile, SyncDiffStats stats)
        {
            bool lExists = File.Exists(localFile);
            bool rExists = File.Exists(relayFile);
            if (!lExists && !rExists) return;
            if (lExists && !rExists) { stats.LocalOnly++; return; }
            if (!lExists && rExists) { stats.RelayOnly++; stats.AddRelaySample(relayFile); return; }

            if (IsFileSame(localFile, relayFile))
            {
                stats.Same++;
                return;
            }

            FileInfo fiL = new FileInfo(localFile);
            FileInfo fiR = new FileInfo(relayFile);
            if (fiL.LastWriteTimeUtc > fiR.LastWriteTimeUtc)
                stats.LocalNewer++;
            else if (fiR.LastWriteTimeUtc > fiL.LastWriteTimeUtc)
            {
                stats.RelayNewer++;
                stats.AddRelaySample(relayFile);
            }
            else
                stats.LocalNewer++;
        }

        private bool ShowDangerConfirmDialog(string title, string headline, string detailText, string checkboxLabel, string proceedBtnText)
        {
            Window dlg = new Window();
            dlg.Title = title;
            dlg.Owner = _win;
            dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            dlg.Width = 520;
            dlg.SizeToContent = SizeToContent.Height;
            dlg.ResizeMode = ResizeMode.NoResize;
            dlg.ShowInTaskbar = false;
            dlg.Background = Brushes.White;
            dlg.FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");

            DockPanel root = new DockPanel();

            Border header = new Border();
            header.Background = BrushFromHex("#FFF1F2");
            header.BorderBrush = BrushFromHex("#FECACA");
            header.BorderThickness = new Thickness(0, 0, 0, 1);
            header.Padding = new Thickness(22, 14, 22, 14);
            TextBlock tbHead = new TextBlock();
            tbHead.Text = headline;
            tbHead.FontSize = 15;
            tbHead.FontWeight = FontWeights.Bold;
            tbHead.Foreground = BrushFromHex("#B91C1C");
            tbHead.TextWrapping = TextWrapping.Wrap;
            header.Child = tbHead;
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            StackPanel body = new StackPanel();
            body.Margin = new Thickness(22, 16, 22, 18);

            Border detailBox = new Border();
            detailBox.Background = BrushFromHex("#F8FAFC");
            detailBox.BorderBrush = BrushFromHex("#E2E8F0");
            detailBox.BorderThickness = new Thickness(1);
            detailBox.CornerRadius = new CornerRadius(8);
            detailBox.Padding = new Thickness(14, 11, 14, 11);
            TextBlock tbDetail = new TextBlock();
            tbDetail.Text = detailText;
            tbDetail.FontSize = 12.5;
            tbDetail.LineHeight = 20;
            tbDetail.Foreground = BrushFromHex("#334155");
            tbDetail.TextWrapping = TextWrapping.Wrap;
            detailBox.Child = tbDetail;
            body.Children.Add(detailBox);

            CheckBox chkConfirm = new CheckBox();
            chkConfirm.HorizontalAlignment = HorizontalAlignment.Left;
            chkConfirm.IsChecked = false;
            chkConfirm.Margin = new Thickness(0, 14, 0, 0);
            TextBlock tbChk = new TextBlock();
            tbChk.Text = checkboxLabel;
            tbChk.FontSize = 12.5;
            tbChk.FontWeight = FontWeights.SemiBold;
            tbChk.Foreground = BrushFromHex("#991B1B");
            tbChk.TextWrapping = TextWrapping.Wrap;
            chkConfirm.Content = tbChk;
            body.Children.Add(chkConfirm);

            StackPanel btnRow = new StackPanel();
            btnRow.Orientation = Orientation.Horizontal;
            btnRow.HorizontalAlignment = HorizontalAlignment.Right;
            btnRow.Margin = new Thickness(0, 18, 0, 0);

            Button btnCancel = new Button();
            btnCancel.Content = "取消操作（推荐）";
            btnCancel.IsDefault = true;
            btnCancel.IsCancel = true;
            btnCancel.Height = 34;
            btnCancel.Padding = new Thickness(18, 0, 18, 0);
            btnCancel.Margin = new Thickness(0, 0, 10, 0);
            btnCancel.FontSize = 12.5;
            btnCancel.FontWeight = FontWeights.SemiBold;
            btnCancel.Background = BrushFromHex("#F1F5F9");
            btnCancel.BorderBrush = BrushFromHex("#CBD5E1");
            btnCancel.Foreground = BrushFromHex("#1E293B");
            btnCancel.Cursor = System.Windows.Input.Cursors.Hand;
            btnCancel.Click += delegate { dlg.DialogResult = false; };
            btnRow.Children.Add(btnCancel);

            Button btnForce = new Button();
            btnForce.Content = proceedBtnText;
            btnForce.IsEnabled = false;
            btnForce.Height = 34;
            btnForce.Padding = new Thickness(18, 0, 18, 0);
            btnForce.FontSize = 12.5;
            btnForce.FontWeight = FontWeights.Bold;
            btnForce.Background = BrushFromHex("#DC2626");
            btnForce.BorderBrush = BrushFromHex("#DC2626");
            btnForce.Foreground = Brushes.White;
            btnForce.Opacity = 0.45;
            btnForce.Cursor = System.Windows.Input.Cursors.Hand;
            btnForce.Click += delegate { dlg.DialogResult = true; };
            btnRow.Children.Add(btnForce);

            chkConfirm.Checked += delegate { btnForce.IsEnabled = true; btnForce.Opacity = 1.0; };
            chkConfirm.Unchecked += delegate { btnForce.IsEnabled = false; btnForce.Opacity = 0.45; };

            body.Children.Add(btnRow);
            root.Children.Add(body);
            dlg.Content = root;

            return dlg.ShowDialog() == true;
        }

        private void RefreshBackupList()
        {
            _lstBackups.Items.Clear();
            EnsureDir(_backupsDir);
            List<BackupItem> list = new List<BackupItem>();
            foreach (string dir in Directory.GetDirectories(_backupsDir))
            {
                string name = System.IO.Path.GetFileName(dir);
                BackupItem item = new BackupItem();
                item.FolderPath = dir;
                item.FolderName = name;
                item.DisplayTime = name;
                item.Reason = "自动备份";
                item.ConvCount = CountConversations(dir).ToString();
                item.HasDb = File.Exists(System.IO.Path.Combine(dir, "conversation_summaries.db"));

                string meta = System.IO.Path.Combine(dir, "backup_meta.txt");
                if (File.Exists(meta))
                {
                    try
                    {
                        foreach (string line in File.ReadAllLines(meta, Encoding.UTF8))
                        {
                            if (line.StartsWith("Time=")) item.DisplayTime = line.Substring(5).Trim();
                            else if (line.StartsWith("Reason=")) item.Reason = line.Substring(7).Trim();
                            else if (line.StartsWith("ConvCount=")) item.ConvCount = line.Substring(10).Trim();
                            else if (line.StartsWith("HasDb=")) item.HasDb = (line.Substring(6).Trim() == "1");
                        }
                    }
                    catch { }
                }
                list.Add(item);
            }
            list.Sort(delegate(BackupItem a, BackupItem b) { return string.Compare(b.FolderName, a.FolderName, StringComparison.OrdinalIgnoreCase); });
            foreach (BackupItem item in list)
            {
                _lstBackups.Items.Add(item);
            }
            if (_lstBackups.Items.Count > 0)
            {
                _lstBackups.SelectedIndex = 0;
                _txtNoBackups.Visibility = Visibility.Collapsed;
            }
            else
            {
                _txtNoBackups.Visibility = Visibility.Visible;
            }
            _tabBtnBackup.Content = string.Format("备份回退与日志 ({0})", _lstBackups.Items.Count);
            InvokeUI(delegate { UpdateTabSlider(false); });
        }

        private void OnOpenLocal(object sender, RoutedEventArgs e)
        {
            if (Directory.Exists(_localAgyDir))
                Process.Start("explorer.exe", "\"" + _localAgyDir + "\"");
            else
                MessageBox.Show(_win, "本机目录不存在：\n" + _localAgyDir, "提示", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void OnBrowseRelay(object sender, RoutedEventArgs e)
        {
            using (System.Windows.Forms.FolderBrowserDialog dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = "请选择中转站文件夹（例如 OneDrive 中的文件夹，或 U 盘目录）：";
                dlg.ShowNewFolderButton = true;
                string current = _txtRelayPath.Text.Trim();
                if (!string.IsNullOrEmpty(current) && Directory.Exists(current))
                {
                    dlg.SelectedPath = current;
                }
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    _txtRelayPath.Text = dlg.SelectedPath;
                    SaveConfig();
                    RefreshRelayMeta();
                    Log("已选择中转站目录：" + dlg.SelectedPath);
                }
            }
        }

        private void OnOpenRelay(object sender, RoutedEventArgs e)
        {
            string relay = _txtRelayPath.Text.Trim();
            if (string.IsNullOrEmpty(relay) || !Directory.Exists(relay))
            {
                MessageBox.Show(_win, "中转站目录不存在或尚未选择。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            Process.Start("explorer.exe", "\"" + relay + "\"");
        }

        private void OnOpenBackupsClick(object sender, RoutedEventArgs e)
        {
            EnsureDir(_backupsDir);
            Process.Start("explorer.exe", "\"" + _backupsDir + "\"");
        }

        private void OnCopyLogClick(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!string.IsNullOrEmpty(_txtFullLog.Text))
                {
                    Clipboard.SetText(_txtFullLog.Text);
                    Log("已复制全部日志到剪贴板。");
                }
            }
            catch { }
        }

        private void OnClearLogClick(object sender, RoutedEventArgs e)
        {
            _txtFullLog.Clear();
            _txtMiniLog.Clear();
            Log("日志已清空。");
        }

        private bool EnsureClientClosed()
        {
            List<string> names;
            if (IsAntigravityRunning(out names))
            {
                MessageBox.Show(_win,
                    "检测到 Antigravity 客户端正在运行：\n" + string.Join(", ", names.ToArray()) +
                    "\n\n为防止文件被占用或数据损坏，请先完全关闭 Antigravity 客户端后再执行此操作。",
                    "请先关闭客户端", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            return true;
        }

        private bool ValidateRelayPath(out string relay, bool mustHaveData)
        {
            relay = _txtRelayPath.Text.Trim();
            if (string.IsNullOrEmpty(relay))
            {
                MessageBox.Show(_win, "请先点击【浏览...】选择中转站目录。", "未选择中转站", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            SaveConfig();
            if (!Directory.Exists(relay))
            {
                if (mustHaveData)
                {
                    MessageBox.Show(_win, "中转站目录不存在或无法访问：\n" + relay, "目录不可用", MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }
                try { Directory.CreateDirectory(relay); }
                catch (Exception ex)
                {
                    MessageBox.Show(_win, "无法创建中转站目录：\n" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }
            }
            if (mustHaveData)
            {
                bool hasAny = false;
                foreach (string sub in _syncSubDirs)
                {
                    if (Directory.Exists(System.IO.Path.Combine(relay, sub))) { hasAny = true; break; }
                }
                if (!hasAny)
                {
                    MessageBox.Show(_win, "所选中转站目录中未找到 conversations / brain 等对话数据文件夹。\n请确认路径是否正确，或先在另一台电脑执行【导出到中转站】。", "未找到数据", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return false;
                }
            }
            return true;
        }

        private void OnExportClick(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _pauseAutoTimer) return;
            if (!EnsureClientClosed()) return;
            if (!Directory.Exists(_localAgyDir))
            {
                MessageBox.Show(_win, "未找到本机 Antigravity 目录：\n" + _localAgyDir, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            string relay;
            if (!ValidateRelayPath(out relay, false)) return;

            bool includeDb = (_chkIncludeDb.IsChecked == true);
            bool exportMirror = (_chkExportMirror.IsChecked == true);

            // Pre-check to prevent accidental reverse export
            SyncMeta metaPre = ReadSyncMeta(relay);
            string relayKey = GetRelaySyncKey(metaPre);
            bool hasRelayMeta = !string.IsNullOrEmpty(relayKey);
            bool isSelfRelay = IsSelfSyncedRelay(relay, metaPre, _lastSyncedId, _lastSyncedRelay);
            bool unsyncedFromOther = hasRelayMeta
                && !string.IsNullOrEmpty(metaPre.Machine)
                && !string.Equals(metaPre.Machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase)
                && !isSelfRelay;

            SyncDiffStats statsPre = CompareDirectories(_localAgyDir, relay, includeDb);
            int willOverwriteNewer = exportMirror ? statsPre.RelayNewer : 0;
            int willDelete = exportMirror ? statsPre.RelayOnly : 0;
            bool relayActuallyHasNewerData = (statsPre.RelayNewer > 0 || statsPre.RelayOnly > 0);

            if (willOverwriteNewer > 0 || (willDelete > 0 && !isSelfRelay) || (unsyncedFromOther && relayActuallyHasNewerData))
            {
                StringBuilder sbWarn = new StringBuilder();
                if (hasRelayMeta)
                {
                    sbWarn.AppendLine(string.Format("中转站最新导出：{0}（来源电脑：{1}）", metaPre.ExportTime, metaPre.Machine));
                }
                if (unsyncedFromOther && relayActuallyHasNewerData)
                {
                    sbWarn.AppendLine("• 本机尚未导入过中转站的这次更新！");
                }
                if (willOverwriteNewer > 0)
                {
                    sbWarn.AppendLine(string.Format("• 将用本机旧文件覆盖中转站中 {0} 个更新的文件", willOverwriteNewer));
                }
                else if (!exportMirror && statsPre.RelayNewer > 0)
                {
                    sbWarn.AppendLine(string.Format("• 检测到中转站有 {0} 个更新的文件（未勾选删除多余文件时将被保留）", statsPre.RelayNewer));
                }
                if (willDelete > 0)
                {
                    sbWarn.AppendLine(string.Format("• 将删除中转站中 {0} 个本机不存在的多余文件", willDelete));
                }
                sbWarn.AppendLine("• 提示：如果你刚换到这台电脑准备开工，应该先点【从中转站导入本机】。");

                bool forceExport;
                _pauseAutoTimer = true;
                try
                {
                    forceExport = ShowDangerConfirmDialog(
                        "防误导出警告",
                        "⚠ 检测到中转站数据可能比本机更新！",
                        sbWarn.ToString().TrimEnd(),
                        "我已知晓风险，确认以本机数据强制覆盖中转站",
                        "强制覆盖中转站");
                }
                finally { _pauseAutoTimer = false; }
                if (!forceExport)
                {
                    Log("已取消导出操作（防误导出保护）。");
                    return;
                }
            }

            SetBusy(true);
            RunBackground(delegate {
                try
                {
                    Log("====== 开始导出到中转站 (" + (exportMirror ? "增量镜像" : "增量追加") + ") ======");
                    Log("目标：" + relay);
                    int copied = 0;
                    int skipped = 0;
                    int deleted = 0;
                    foreach (string sub in _syncSubDirs)
                    {
                        string src = System.IO.Path.Combine(_localAgyDir, sub);
                        string dst = System.IO.Path.Combine(relay, sub);
                        if (!Directory.Exists(src)) continue;
                        SyncDirectory(src, dst, exportMirror, false, false, ref copied, ref skipped, ref deleted);
                    }
                    if (includeDb)
                    {
                        CopyDbFiles(_localAgyDir, relay, false, ref copied, ref skipped);
                    }
                    if (Directory.Exists(_localProjectsDir))
                    {
                        SyncProjectsDirectory(_localProjectsDir, System.IO.Path.Combine(relay, "projects"), exportMirror, false, false, ref copied, ref skipped, ref deleted);
                    }

                    int convCount = CountConversations(relay);
                    string syncId = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Environment.MachineName;
                    string meta = string.Format("ExportTime={0}\r\nMachine={1}\r\nConvCount={2}\r\nSyncId={3}\r\n",
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), Environment.MachineName, convCount, syncId);
                    File.WriteAllText(System.IO.Path.Combine(relay, "sync_meta.txt"), meta, Encoding.UTF8);
                    _lastSyncedId = syncId;
                    _lastSyncedRelay = relay;

                    Log(string.Format("导出完成！新增/更新 {0} 个，删除多余 {1} 个，跳过未变化 {2} 个文件。", copied, deleted, skipped));
                    InvokeUI(delegate {
                        SaveConfig();
                        RefreshRelayMeta();
                        ResetAutoExportCountdown();
                        if (_tglShutdownAfterExport.IsChecked == true)
                        {
                            ShowShutdownCountdownDialog(60, copied, deleted, skipped);
                        }
                        else
                        {
                            MessageBox.Show(_win,
                                string.Format("导出完成！\n新增/更新：{0} 个文件\n删除多余：{1} 个文件\n跳过未变化：{2} 个文件（OneDrive 无需重复上传）\n中转站当前对话数：{3}\n\n若使用 OneDrive，请等待同步图标变为绿色对勾后再切换电脑。", copied, deleted, skipped, convCount),
                                "导出成功", MessageBoxButton.OK, MessageBoxImage.Information);
                        }
                    });
                }
                catch (Exception ex)
                {
                    Log("[错误] 导出失败：" + FormatExceptionDetail(ex));
                    InvokeUI(delegate { MessageBox.Show(_win, "导出失败：\n" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error); });
                }
                finally
                {
                    InvokeUI(delegate { SetBusy(false); });
                }
            });
        }

        private void OnImportClick(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _pauseAutoTimer) return;
            if (!EnsureClientClosed()) return;
            string relay;
            if (!ValidateRelayPath(out relay, true)) return;

            bool overwrite = (_rbOverwrite.IsChecked == true);
            bool includeDb = (_chkIncludeDb.IsChecked == true);
            string modeText = overwrite ? "完全覆盖本机（以中转站为准，先自动备份）" : "增量导入本机（保留本机的对话，先自动备份）";

            // Pre-check to prevent accidental reverse import
            SyncMeta metaPre = ReadSyncMeta(relay);
            string relayKey = GetRelaySyncKey(metaPre);
            bool hasRelayMeta = !string.IsNullOrEmpty(relayKey);
            bool isSameRelay = string.Equals(_lastSyncedRelay, relay, StringComparison.OrdinalIgnoreCase);
            bool relayAlreadySynced = hasRelayMeta && isSameRelay && string.Equals(_lastSyncedId, relayKey, StringComparison.Ordinal);

            SyncDiffStats statsPre = CompareDirectories(_localAgyDir, relay, includeDb);
            _pauseAutoTimer = true;
            try
            {
                if (overwrite && (relayAlreadySynced || statsPre.LocalNewer > 0 || statsPre.LocalOnly > 0))
                {
                    StringBuilder sbWarn = new StringBuilder();
                    if (relayAlreadySynced)
                    {
                        sbWarn.AppendLine("• 中转站数据已是本机上次同步过的版本，你可能是想点【导出到中转站】！");
                    }
                    if (statsPre.LocalNewer > 0)
                    {
                        sbWarn.AppendLine(string.Format("• 将用中转站旧文件覆盖本机 {0} 个更新的文件", statsPre.LocalNewer));
                    }
                    if (statsPre.LocalOnly > 0)
                    {
                        sbWarn.AppendLine(string.Format("• 将删除本机中 {0} 个中转站没有的新文件", statsPre.LocalOnly));
                    }
                    sbWarn.AppendLine("• （如确认继续，导入前仍会自动为你创建一份本机备份点）");

                    bool forceImport = ShowDangerConfirmDialog(
                        "防误导入警告",
                        "⚠ 检测到本机数据比中转站更新（防误导入）！",
                        sbWarn.ToString().TrimEnd(),
                        "我已知晓风险，确认仍要以中转站覆盖本机",
                        "仍要强制导入");
                    if (!forceImport)
                    {
                        Log("已取消导入操作（防误导入保护）。");
                        return;
                    }
                }
                else if (!overwrite && statsPre.RelayNewer == 0 && statsPre.RelayOnly == 0 && (statsPre.LocalNewer > 0 || statsPre.LocalOnly > 0 || relayAlreadySynced))
                {
                    StringBuilder sbWarn = new StringBuilder();
                    sbWarn.AppendLine("• 中转站里没有比本机更新的文件（不会改写你现有的新对话）。");
                    if (statsPre.LocalNewer > 0 || statsPre.LocalOnly > 0)
                    {
                        sbWarn.AppendLine(string.Format("• 检测到本机有 {0} 个更新或新增的文件，你是不是想点【导出到中转站】？", statsPre.LocalNewer + statsPre.LocalOnly));
                    }

                    bool forceImport = ShowDangerConfirmDialog(
                        "导入方向提醒",
                        "⚠ 中转站没有比本机更新的内容",
                        sbWarn.ToString().TrimEnd(),
                        "我确认仍要执行一次增量导入",
                        "仍要导入");
                    if (!forceImport)
                    {
                        Log("已取消导入操作（方向提醒）。");
                        return;
                    }
                }
                else
                {
                    MessageBoxResult confirm = MessageBox.Show(_win,
                        "即将执行【从中转站导入本机】。\n模式：" + modeText + "\n\n工具会先自动创建本机备份点，导入后如有异常可随时在【备份回退与日志】页一键回退。\n是否继续？",
                        "确认导入", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (confirm != MessageBoxResult.Yes) return;
                }
            }
            finally { _pauseAutoTimer = false; }

            SetBusy(true);
            RunBackground(delegate {
                try
                {
                    Log("====== 开始从中转站导入本机 ======");
                    string backupPath = CreateBackupSnapshot("before_import", "导入前自动备份");
                    Log("已创建导入前备份点：" + System.IO.Path.GetFileName(backupPath));

                    EnsureDir(_localAgyDir);
                    int copied = 0;
                    int skipped = 0;
                    int deleted = 0;

                    foreach (string sub in _syncSubDirs)
                    {
                        string src = System.IO.Path.Combine(relay, sub);
                        string dst = System.IO.Path.Combine(_localAgyDir, sub);
                        if (!Directory.Exists(src)) continue;
                        SyncDirectory(src, dst, overwrite, false, false, ref copied, ref skipped, ref deleted);
                    }

                    if (includeDb)
                    {
                        CopyDbFiles(relay, _localAgyDir, false, ref copied, ref skipped);
                    }
                    string relayProjDir = System.IO.Path.Combine(relay, "projects");
                    if (Directory.Exists(relayProjDir))
                    {
                        SyncProjectsDirectory(relayProjDir, _localProjectsDir, overwrite, false, false, ref copied, ref skipped, ref deleted);
                    }

                    SyncMeta importedMeta = ReadSyncMeta(relay);
                    string importedKey = GetRelaySyncKey(importedMeta);
                    if (!string.IsNullOrEmpty(importedKey))
                    {
                        _lastSyncedId = importedKey;
                        _lastSyncedRelay = relay;
                    }

                    Log(string.Format("导入完成！新增/更新 {0} 个，删除多余 {1} 个，跳过未变化 {2} 个文件。", copied, deleted, skipped));
                    InvokeUI(delegate {
                        SaveConfig();
                        RefreshBackupList();
                        RefreshLocalStatus();
                        RefreshRelayMeta();
                        ResetAutoExportCountdown();
                        MessageBox.Show(_win,
                            string.Format("导入完成！\n新增/更新：{0} 个文件\n删除多余：{1} 个文件\n跳过未变化：{2} 个文件\n\n导入前已自动创建备份点，若打开 Antigravity 发现任何异常，可切换到【备份回退与日志】页一键退回。", copied, deleted, skipped),
                            "导入成功", MessageBoxButton.OK, MessageBoxImage.Information);
                    });
                }
                catch (Exception ex)
                {
                    Log("[错误] 导入失败：" + FormatExceptionDetail(ex));
                    InvokeUI(delegate { MessageBox.Show(_win, "导入失败：\n" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error); });
                }
                finally
                {
                    InvokeUI(delegate { SetBusy(false); });
                }
            });
        }

        private void OnManualBackupClick(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _pauseAutoTimer) return;
            if (!EnsureClientClosed()) return;
            if (!Directory.Exists(_localAgyDir))
            {
                MessageBox.Show(_win, "未找到本机 Antigravity 目录。", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            SetBusy(true);
            RunBackground(delegate {
                try
                {
                    Log("正在手动创建本机备份点...");
                    string backupPath = CreateBackupSnapshot("manual", "手动备份");
                    Log("手动备份完成：" + System.IO.Path.GetFileName(backupPath));
                    InvokeUI(delegate {
                        RefreshBackupList();
                        MessageBox.Show(_win, "备份点创建成功！\n" + System.IO.Path.GetFileName(backupPath), "备份完成", MessageBoxButton.OK, MessageBoxImage.Information);
                    });
                }
                catch (Exception ex)
                {
                    Log("[错误] 手动备份失败：" + FormatExceptionDetail(ex));
                    InvokeUI(delegate { MessageBox.Show(_win, "备份失败：\n" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error); });
                }
                finally
                {
                    InvokeUI(delegate { SetBusy(false); });
                }
            });
        }

        private void OnRestoreClick(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _pauseAutoTimer) return;
            if (!EnsureClientClosed()) return;
            BackupItem selected = _lstBackups.SelectedItem as BackupItem;
            if (selected == null)
            {
                MessageBox.Show(_win, "请先在列表中选中一个备份点。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            MessageBoxResult confirm;
            _pauseAutoTimer = true;
            try
            {
                confirm = MessageBox.Show(_win,
                    string.Format("确认将本机对话记录回退到以下备份点吗？\n\n时间：{0}\n类型：{1}\n对话数：{2}\n\n（回退前工具还会自动再保存一份【回退前自动备份】，防止误操作）",
                        selected.DisplayTime, selected.Reason, selected.ConvCount),
                    "确认一键回退", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            }
            finally { _pauseAutoTimer = false; }
            if (confirm != MessageBoxResult.Yes) return;

            SetBusy(true);
            RunBackground(delegate {
                try
                {
                    Log("====== 开始回退到备份点 ======");
                    Log("目标备份：" + selected.FolderName);
                    string safety = CreateBackupSnapshot("before_restore", "回退前自动备份");
                    Log("已创建安全备份：" + System.IO.Path.GetFileName(safety));

                    EnsureDir(_localAgyDir);
                    int copied = 0;
                    int skipped = 0;
                    int deleted = 0;
                    foreach (string sub in _syncSubDirs)
                    {
                        string src = System.IO.Path.Combine(selected.FolderPath, sub);
                        string dst = System.IO.Path.Combine(_localAgyDir, sub);
                        if (Directory.Exists(src))
                        {
                            SyncDirectory(src, dst, true, false, false, ref copied, ref skipped, ref deleted);
                        }
                    }

                    if (File.Exists(System.IO.Path.Combine(selected.FolderPath, "conversation_summaries.db")))
                    {
                        CopyDbFiles(selected.FolderPath, _localAgyDir, true, ref copied, ref skipped);
                    }
                    string backupProjDir = System.IO.Path.Combine(selected.FolderPath, "projects");
                    if (Directory.Exists(backupProjDir))
                    {
                        SyncProjectsDirectory(backupProjDir, _localProjectsDir, true, false, false, ref copied, ref skipped, ref deleted);
                    }

                    Log(string.Format("回退完成！已恢复/更新 {0} 个，删除多余 {1} 个，跳过未变化 {2} 个文件。", copied, deleted, skipped));
                    InvokeUI(delegate {
                        _lastSyncedId = "RESTORED";
                        SaveConfig();
                        RefreshBackupList();
                        RefreshLocalStatus();
                        UpdateSmartHintAsync();
                        ResetAutoExportCountdown();
                        MessageBox.Show(_win, "已成功回退到所选备份点！现在可以重新打开 Antigravity 查看。", "回退成功", MessageBoxButton.OK, MessageBoxImage.Information);
                    });
                }
                catch (Exception ex)
                {
                    Log("[错误] 回退失败：" + FormatExceptionDetail(ex));
                    InvokeUI(delegate { MessageBox.Show(_win, "回退失败：\n" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error); });
                }
                finally
                {
                    InvokeUI(delegate { SetBusy(false); });
                }
            });
        }

        private void OnDeleteBackupClick(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _pauseAutoTimer) return;
            BackupItem selected = _lstBackups.SelectedItem as BackupItem;
            if (selected == null)
            {
                MessageBox.Show(_win, "请先选中要删除的备份点。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            MessageBoxResult confirm = MessageBox.Show(_win,
                "确定要永久删除该备份点吗？\n" + selected.ToString(),
                "删除备份点", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            try
            {
                ClearDirectory(selected.FolderPath);
                SafeDeleteDirectory(selected.FolderPath);
                Log("已删除备份点：" + selected.FolderName);
                RefreshBackupList();
            }
            catch (Exception ex)
            {
                MessageBox.Show(_win, "删除失败：\n" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private string CreateBackupSnapshot(string tag, string reason)
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string folder = System.IO.Path.Combine(_backupsDir, stamp + "_" + tag);
            int idx = 1;
            while (Directory.Exists(folder))
            {
                folder = System.IO.Path.Combine(_backupsDir, stamp + "_" + tag + "_" + idx);
                idx++;
            }
            Directory.CreateDirectory(folder);

            int copied = 0;
            int skipped = 0;
            int dummyDeleted = 0;
            foreach (string sub in _syncSubDirs)
            {
                string src = System.IO.Path.Combine(_localAgyDir, sub);
                if (!Directory.Exists(src)) continue;
                SyncDirectory(src, System.IO.Path.Combine(folder, sub), false, true, false, ref copied, ref skipped, ref dummyDeleted);
            }
            bool hasDb = File.Exists(System.IO.Path.Combine(_localAgyDir, "conversation_summaries.db"));
            if (hasDb)
            {
                CopyDbFiles(_localAgyDir, folder, true, ref copied, ref skipped);
            }
            if (Directory.Exists(_localProjectsDir))
            {
                SyncProjectsDirectory(_localProjectsDir, System.IO.Path.Combine(folder, "projects"), false, true, false, ref copied, ref skipped, ref dummyDeleted);
            }

            int convCount = CountConversations(folder);
            string meta = string.Format("Time={0}\r\nReason={1}\r\nConvCount={2}\r\nHasDb={3}\r\n",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), reason, convCount, hasDb ? "1" : "0");
            File.WriteAllText(System.IO.Path.Combine(folder, "backup_meta.txt"), meta, Encoding.UTF8);
            return folder;
        }

        private bool IsFileSame(string srcFile, string dstFile)
        {
            FileInfo fiSrc = new FileInfo(srcFile);
            FileInfo fiDst = new FileInfo(dstFile);
            return fiSrc.Length == fiDst.Length &&
                   Math.Abs((fiSrc.LastWriteTimeUtc - fiDst.LastWriteTimeUtc).TotalSeconds) <= 2.0;
        }

        private bool IsTempSyncFile(string pathOrName)
        {
            if (string.IsNullOrEmpty(pathOrName)) return false;
            return pathOrName.EndsWith(".db-wal", StringComparison.OrdinalIgnoreCase) ||
                   pathOrName.EndsWith(".db-shm", StringComparison.OrdinalIgnoreCase) ||
                   pathOrName.EndsWith(".db-journal", StringComparison.OrdinalIgnoreCase);
        }

        private bool ShouldSkipTempOnSync(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return false;
            if (filePath.EndsWith(".db-shm", StringComparison.OrdinalIgnoreCase) ||
                filePath.EndsWith(".db-journal", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (filePath.EndsWith(".db-wal", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    FileInfo fi = new FileInfo(filePath);
                    return fi.Exists && fi.Length == 0;
                }
                catch
                {
                    return false;
                }
            }
            return false;
        }

        private int CountFilesRecursive(string dir, bool ignoreTemp = false)
        {
            try
            {
                string[] files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories);
                if (!ignoreTemp) return files.Length;
                int count = 0;
                foreach (string f in files)
                {
                    if (!IsTempSyncFile(f)) count++;
                }
                return count;
            }
            catch
            {
                return 0;
            }
        }

        private void CopyDbFiles(string srcDir, string dstDir, bool forceOverwrite, ref int copied, ref int skipped)
        {
            EnsureDir(dstDir);
            foreach (string f in _dbFiles)
            {
                string src = System.IO.Path.Combine(srcDir, f);
                string dst = System.IO.Path.Combine(dstDir, f);
                if (File.Exists(src))
                {
                    if (!forceOverwrite && File.Exists(dst) && IsFileSame(src, dst))
                    {
                        skipped++;
                    }
                    else
                    {
                        File.Copy(src, dst, true);
                        copied++;
                    }
                }
                else if (f.EndsWith("-wal") || f.EndsWith("-shm"))
                {
                    if (File.Exists(dst))
                    {
                        try { File.Delete(dst); } catch { }
                    }
                }
            }
        }

        private void CopyFileReadShared(string srcFile, string dstFile)
        {
            byte[] buffer = new byte[81920];
            DateTime lastWriteUtc = File.GetLastWriteTimeUtc(srcFile);
            using (FileStream fsIn = new FileStream(srcFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (FileStream fsOut = new FileStream(dstFile, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                int read;
                while ((read = fsIn.Read(buffer, 0, buffer.Length)) > 0)
                {
                    fsOut.Write(buffer, 0, read);
                }
            }
            try { File.SetLastWriteTimeUtc(dstFile, lastWriteUtc); } catch { }
        }

        private int GetSelectedAutoIntervalMinutes()
        {
            int idx = _cboAutoInterval.SelectedIndex;
            if (idx < 0 || idx >= _autoIntervals.Length) return 20;
            return _autoIntervals[idx];
        }

        private void ResetAutoExportCountdown()
        {
            if (_chkAutoExport.IsChecked == true)
            {
                _autoRemainingSec = GetSelectedAutoIntervalMinutes() * 60;
                UpdateAutoCountdownLabel();
            }
            else
            {
                _autoRemainingSec = 0;
                _txtAutoCountdown.Text = "";
            }
        }

        private void UpdateAutoCountdownLabel()
        {
            if (_autoRemainingSec < 0) _autoRemainingSec = 0;
            int mins = _autoRemainingSec / 60;
            int secs = _autoRemainingSec % 60;
            _txtAutoCountdown.Text = string.Format("{0:D2}:{1:D2}", mins, secs);
            _txtAutoCountdown.Foreground = BrushFromHex("#2563EB");
        }

        private void OnAutoTimerTick(object sender, EventArgs e)
        {
            if (_chkAutoExport.IsChecked != true)
            {
                if (!string.IsNullOrEmpty(_txtAutoCountdown.Text)) _txtAutoCountdown.Text = "";
                return;
            }
            if (_isBusy || _pauseAutoTimer) return;

            _autoRemainingSec--;
            if (_autoRemainingSec <= 0)
            {
                _autoRemainingSec = GetSelectedAutoIntervalMinutes() * 60;
                RunScheduledAutoExport();
            }
            else
            {
                UpdateAutoCountdownLabel();
            }
        }

        private void RunScheduledAutoExport()
        {
            string relay = _txtRelayPath.Text.Trim();
            if (string.IsNullOrEmpty(relay) || !Directory.Exists(relay))
            {
                Log("[定时导出跳过] 中转站目录未设置或不可访问。");
                return;
            }

            bool exportMirror = (_chkExportMirror.IsChecked == true);
            bool includeDb = (_chkIncludeDb.IsChecked == true);
            SetBusy(true);
            RunBackground(delegate {
                try
                {
                    List<string> runningNames;
                    bool clientRunning = IsAntigravityRunning(out runningNames);
                    SyncMeta metaPre = ReadSyncMeta(relay);
                    bool isSelfRelay = IsSelfSyncedRelay(relay, metaPre, _lastSyncedId, _lastSyncedRelay);
                    SyncDiffStats stats = CompareDirectories(_localAgyDir, relay, includeDb && !clientRunning);

                    if (stats.RelayNewer > 0 || (stats.RelayOnly > 0 && !isSelfRelay))
                    {
                        string sampleText = stats.SampleRelayFiles.Count > 0
                            ? "，示例：" + string.Join(" | ", stats.SampleRelayFiles.ToArray())
                            : "";
                        Log(string.Format("[定时导出已拦截] 中转站有更新或独有文件（更新 {0} / 独有 {1}；来源={2}，SyncId={3}，已同步={4}{5}），为防旧覆盖新已跳过本次自动导出！",
                            stats.RelayNewer, stats.RelayOnly,
                            string.IsNullOrEmpty(metaPre.Machine) ? "未知" : metaPre.Machine,
                            string.IsNullOrEmpty(metaPre.SyncId) ? "无" : metaPre.SyncId,
                            isSelfRelay ? "是" : "否",
                            sampleText));
                        InvokeUI(delegate {
                            _txtAutoCountdown.Text = "已拦截";
                            _txtAutoCountdown.Foreground = BrushFromHex("#B91C1C");
                            UpdateSmartHintAsync();
                        });
                        return;
                    }

                    if (stats.LocalNewer == 0 && stats.LocalOnly == 0 && !(exportMirror && isSelfRelay && stats.RelayOnly > 0))
                    {
                        Log("[定时导出] 本机与中转站无差异，跳过本次写入。");
                        return;
                    }

                    int copied = 0;
                    int skipped = 0;
                    int deleted = 0;
                    foreach (string sub in _syncSubDirs)
                    {
                        string src = System.IO.Path.Combine(_localAgyDir, sub);
                        string dst = System.IO.Path.Combine(relay, sub);
                        if (!Directory.Exists(src)) continue;
                        SyncDirectory(src, dst, exportMirror, false, true, ref copied, ref skipped, ref deleted);
                    }
                    if (includeDb && !clientRunning)
                    {
                        CopyDbFiles(_localAgyDir, relay, false, ref copied, ref skipped);
                    }
                    if (Directory.Exists(_localProjectsDir))
                    {
                        SyncProjectsDirectory(_localProjectsDir, System.IO.Path.Combine(relay, "projects"), exportMirror, false, true, ref copied, ref skipped, ref deleted);
                    }

                    int convCount = CountConversations(relay);
                    string syncId = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Environment.MachineName;
                    string meta = string.Format("ExportTime={0}\r\nMachine={1}\r\nConvCount={2}\r\nSyncId={3}\r\n",
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), Environment.MachineName, convCount, syncId);
                    File.WriteAllText(System.IO.Path.Combine(relay, "sync_meta.txt"), meta, Encoding.UTF8);
                    _lastSyncedId = syncId;
                    _lastSyncedRelay = relay;

                    string dbNote = (includeDb && clientRunning) ? "（客户端运行中，索引 DB 待关闭后补同步）" : "";
                    Log(string.Format("[定时导出完成] 新增/更新 {0} 个，删除多余 {1} 个，跳过 {2} 个{3}", copied, deleted, skipped, dbNote));
                    InvokeUI(delegate {
                        SaveConfig();
                        RefreshRelayMeta();
                    });
                }
                catch (Exception ex)
                {
                    Log("[定时导出错误] " + FormatExceptionDetail(ex));
                }
                finally
                {
                    InvokeUI(delegate { SetBusy(false); });
                }
            });
        }

        private bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    if (key == null) return false;
                    object val = key.GetValue("AntigravitySyncTool");
                    return val != null && !string.IsNullOrEmpty(val.ToString());
                }
            }
            catch { return false; }
        }

        private void OnAutoStartToggled(object sender, RoutedEventArgs e)
        {
            if (_isLoadingConfig) return;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key == null) return;
                    if (_tglAutoStart.IsChecked == true)
                    {
                        string exePath = Process.GetCurrentProcess().MainModule.FileName;
                        key.SetValue("AntigravitySyncTool", "\"" + exePath + "\" --minimized");
                        Log("已开启【开机自启动】（开机将自动静默启动）。");
                    }
                    else
                    {
                        key.DeleteValue("AntigravitySyncTool", false);
                        Log("已关闭【开机自启动】。");
                    }
                }
            }
            catch (Exception ex)
            {
                Log("[错误] 设置开机自启动失败：" + ex.Message);
            }
        }

        private void InitTrayIcon()
        {
            try
            {
                _notifyIcon = new System.Windows.Forms.NotifyIcon();
                string exePath = Process.GetCurrentProcess().MainModule.FileName;
                System.Drawing.Icon ico = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
                if (ico != null) _notifyIcon.Icon = ico;
                _notifyIcon.Text = "Antigravity 对话中转工具";

                System.Windows.Forms.ContextMenu menu = new System.Windows.Forms.ContextMenu();
                menu.MenuItems.Add("显示主窗口", delegate { InvokeUI(delegate { ShowMainWindow(); }); });
                menu.MenuItems.Add("-");
                menu.MenuItems.Add("退出程序", delegate { InvokeUI(delegate { _reallyExit = true; _win.Close(); }); });
                _notifyIcon.ContextMenu = menu;
                _notifyIcon.DoubleClick += delegate { InvokeUI(delegate { ShowMainWindow(); }); };
            }
            catch { }
        }

        private void EnsureTrayIconVisible()
        {
            if (_notifyIcon != null) _notifyIcon.Visible = true;
        }

        private void ShowMainWindow()
        {
            _win.ShowInTaskbar = true;
            _win.Show();
            if (_win.WindowState == WindowState.Minimized)
                _win.WindowState = WindowState.Normal;
            _win.Activate();
            TryAutoRefreshOnActivate();
        }

        private void OnWindowClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!_reallyExit && _tglTrayResident.IsChecked == true && _notifyIcon != null)
            {
                e.Cancel = true;
                _win.Hide();
                EnsureTrayIconVisible();
                if (!_shownTrayBalloon)
                {
                    _shownTrayBalloon = true;
                    try { _notifyIcon.ShowBalloonTip(2500, "Antigravity 对话中转工具", "已最小化到系统托盘，定时导出将在后台继续运行。", System.Windows.Forms.ToolTipIcon.Info); } catch { }
                }
                return;
            }
            _disposing = true;
            if (_showWindowEvent != null)
            {
                try { _showWindowEvent.Set(); _showWindowEvent.Dispose(); } catch { }
                _showWindowEvent = null;
            }
            if (_notifyIcon != null)
            {
                try { _notifyIcon.Visible = false; _notifyIcon.Dispose(); } catch { }
                _notifyIcon = null;
            }
        }

        private void ShowShutdownCountdownDialog(int seconds, int copied, int deleted, int skipped)
        {
            Window dlg = new Window();
            dlg.Title = "收工延时自动关机";
            dlg.Owner = _win;
            dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            dlg.Width = 460;
            dlg.SizeToContent = SizeToContent.Height;
            dlg.ResizeMode = ResizeMode.NoResize;
            dlg.ShowInTaskbar = true;
            dlg.Background = Brushes.White;
            dlg.FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");

            int left = seconds;
            bool shouldShutdown = false;

            DockPanel root = new DockPanel();
            Border hdr = new Border();
            hdr.Background = BrushFromHex("#FFF1F2");
            hdr.BorderBrush = BrushFromHex("#FECACA");
            hdr.BorderThickness = new Thickness(0, 0, 0, 1);
            hdr.Padding = new Thickness(22, 14, 22, 14);
            TextBlock tbTitle = new TextBlock();
            tbTitle.Text = "导出完成 · 等待 OneDrive 同步后自动关机";
            tbTitle.FontSize = 14.5;
            tbTitle.FontWeight = FontWeights.Bold;
            tbTitle.Foreground = BrushFromHex("#B91C1C");
            hdr.Child = tbTitle;
            DockPanel.SetDock(hdr, Dock.Top);
            root.Children.Add(hdr);

            StackPanel body = new StackPanel();
            body.Margin = new Thickness(22, 16, 22, 18);

            TextBlock tbStats = new TextBlock();
            tbStats.Text = string.Format("新增/更新：{0} 个  |  删除多余：{1} 个  |  跳过：{2} 个", copied, deleted, skipped);
            tbStats.FontSize = 12.5;
            tbStats.Foreground = BrushFromHex("#475569");
            body.Children.Add(tbStats);

            TextBlock tbCount = new TextBlock();
            tbCount.Text = string.Format("将在 {0} 秒后自动关闭电脑...", left);
            tbCount.FontSize = 18;
            tbCount.FontWeight = FontWeights.Bold;
            tbCount.Foreground = BrushFromHex("#0F172A");
            tbCount.Margin = new Thickness(0, 12, 0, 6);
            body.Children.Add(tbCount);

            TextBlock tbTip = new TextBlock();
            tbTip.Text = "如已看到 OneDrive 同步完成，可点击【立即关机】；如需继续使用请点击【取消关机】。";
            tbTip.FontSize = 12;
            tbTip.Foreground = BrushFromHex("#64748B");
            tbTip.TextWrapping = TextWrapping.Wrap;
            body.Children.Add(tbTip);

            StackPanel row = new StackPanel();
            row.Orientation = Orientation.Horizontal;
            row.HorizontalAlignment = HorizontalAlignment.Right;
            row.Margin = new Thickness(0, 18, 0, 0);

            DispatcherTimer t = new DispatcherTimer();
            t.Interval = TimeSpan.FromSeconds(1);

            Button btnCancel = new Button();
            btnCancel.Content = "取消关机";
            btnCancel.IsDefault = true;
            btnCancel.IsCancel = true;
            btnCancel.Height = 34;
            btnCancel.Padding = new Thickness(18, 0, 18, 0);
            btnCancel.Margin = new Thickness(0, 0, 10, 0);
            btnCancel.FontSize = 12.5;
            btnCancel.FontWeight = FontWeights.SemiBold;
            btnCancel.Background = BrushFromHex("#F1F5F9");
            btnCancel.BorderBrush = BrushFromHex("#CBD5E1");
            btnCancel.Foreground = BrushFromHex("#1E293B");
            btnCancel.Cursor = System.Windows.Input.Cursors.Hand;
            btnCancel.Click += delegate { t.Stop(); shouldShutdown = false; dlg.Close(); };
            row.Children.Add(btnCancel);

            Button btnNow = new Button();
            btnNow.Content = "立即关机";
            btnNow.Height = 34;
            btnNow.Padding = new Thickness(18, 0, 18, 0);
            btnNow.FontSize = 12.5;
            btnNow.FontWeight = FontWeights.Bold;
            btnNow.Background = BrushFromHex("#DC2626");
            btnNow.BorderBrush = BrushFromHex("#DC2626");
            btnNow.Foreground = Brushes.White;
            btnNow.Cursor = System.Windows.Input.Cursors.Hand;
            btnNow.Click += delegate { t.Stop(); shouldShutdown = true; dlg.Close(); };
            row.Children.Add(btnNow);

            t.Tick += delegate {
                left--;
                if (left <= 0)
                {
                    t.Stop();
                    shouldShutdown = true;
                    dlg.Close();
                }
                else
                {
                    tbCount.Text = string.Format("将在 {0} 秒后自动关闭电脑...", left);
                }
            };
            dlg.Closed += delegate { t.Stop(); };
            t.Start();

            body.Children.Add(row);
            root.Children.Add(body);
            dlg.Content = root;
            dlg.ShowDialog();

            if (shouldShutdown)
            {
                Log("正在执行收工自动关机...");
                try { Process.Start("shutdown", "/s /t 0"); } catch (Exception ex) { Log("[错误] 自动关机失败：" + ex.Message); }
            }
            else
            {
                _tglShutdownAfterExport.IsChecked = false;
                Log("已取消收工自动关机。");
            }
        }

        private void SyncDirectory(string srcDir, string dstDir, bool mirrorMode, bool forceOverwrite, bool hotReadShared, ref int copied, ref int skipped, ref int deleted)
        {
            EnsureDir(dstDir);
            foreach (string file in Directory.GetFiles(srcDir))
            {
                if (ShouldSkipTempOnSync(file)) continue;
                string fileName = System.IO.Path.GetFileName(file);
                string destFile = System.IO.Path.Combine(dstDir, fileName);
                bool shouldCopy = true;
                if (!forceOverwrite && File.Exists(destFile))
                {
                    if (IsFileSame(file, destFile))
                    {
                        shouldCopy = false;
                    }
                    else if (!mirrorMode)
                    {
                        FileInfo fiSrc = new FileInfo(file);
                        FileInfo fiDst = new FileInfo(destFile);
                        if (fiSrc.LastWriteTimeUtc > fiDst.LastWriteTimeUtc ||
                            (Math.Abs((fiSrc.LastWriteTimeUtc - fiDst.LastWriteTimeUtc).TotalSeconds) <= 2.0 && fiSrc.Length != fiDst.Length))
                        {
                            shouldCopy = true;
                        }
                        else
                        {
                            shouldCopy = false;
                        }
                    }
                }
                if (shouldCopy)
                {
                    if (hotReadShared)
                    {
                        try { CopyFileReadShared(file, destFile); copied++; }
                        catch { skipped++; }
                    }
                    else
                    {
                        File.Copy(file, destFile, true);
                        copied++;
                    }
                }
                else
                {
                    skipped++;
                }
            }

            if (mirrorMode)
            {
                foreach (string dstFile in Directory.GetFiles(dstDir))
                {
                    string fileName = System.IO.Path.GetFileName(dstFile);
                    string correspondingSrc = System.IO.Path.Combine(srcDir, fileName);
                    if (!File.Exists(correspondingSrc) || ShouldSkipTempOnSync(correspondingSrc))
                    {
                        try
                        {
                            SafeDeleteFile(dstFile);
                            deleted++;
                        }
                        catch
                        {
                            if (!hotReadShared) throw;
                        }
                    }
                }
            }

            foreach (string sub in Directory.GetDirectories(srcDir))
            {
                string name = System.IO.Path.GetFileName(sub);
                SyncDirectory(sub, System.IO.Path.Combine(dstDir, name), mirrorMode, forceOverwrite, hotReadShared, ref copied, ref skipped, ref deleted);
            }

            if (mirrorMode)
            {
                foreach (string dstSub in Directory.GetDirectories(dstDir))
                {
                    string name = System.IO.Path.GetFileName(dstSub);
                    if (!Directory.Exists(System.IO.Path.Combine(srcDir, name)))
                    {
                        try
                        {
                            int count = CountFilesRecursive(dstSub);
                            deleted += (count > 0 ? count : 1);
                            ClearDirectory(dstSub);
                            SafeDeleteDirectory(dstSub);
                        }
                        catch
                        {
                            if (!hotReadShared) throw;
                        }
                    }
                }
            }
        }

        private void SafeDeleteFile(string filePath)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (!File.Exists(filePath)) return;
                try
                {
                    FileAttributes attr = File.GetAttributes(filePath);
                    if ((attr & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(filePath, attr & ~FileAttributes.ReadOnly);
                    }
                    File.Delete(filePath);
                    return;
                }
                catch (Exception ex)
                {
                    if ((ex is IOException || ex is UnauthorizedAccessException) && attempt < 2)
                    {
                        Thread.Sleep(150);
                        continue;
                    }
                    throw;
                }
            }
        }

        private void SafeDeleteDirectory(string dirPath)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (!Directory.Exists(dirPath)) return;
                try
                {
                    FileAttributes attr = File.GetAttributes(dirPath);
                    if ((attr & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(dirPath, attr & ~FileAttributes.ReadOnly);
                    }
                    Directory.Delete(dirPath, false);
                    return;
                }
                catch (Exception ex)
                {
                    if ((ex is IOException || ex is UnauthorizedAccessException) && attempt < 2)
                    {
                        Thread.Sleep(150);
                        continue;
                    }
                    throw;
                }
            }
        }

        private void ClearDirectory(string dir)
        {
            if (!Directory.Exists(dir)) return;
            foreach (string file in Directory.GetFiles(dir))
            {
                SafeDeleteFile(file);
            }
            foreach (string sub in Directory.GetDirectories(dir))
            {
                ClearDirectory(sub);
                SafeDeleteDirectory(sub);
            }
        }

        private int CountConversations(string rootDir)
        {
            string convDir = System.IO.Path.Combine(rootDir, "conversations");
            if (!Directory.Exists(convDir)) return 0;
            try
            {
                int count = 0;
                foreach (string f in Directory.GetFiles(convDir))
                {
                    if (!IsTempSyncFile(f)) count++;
                }
                return count;
            }
            catch
            {
                return 0;
            }
        }

        private int CountDirectories(string dir)
        {
            if (!Directory.Exists(dir)) return 0;
            try { return Directory.GetDirectories(dir).Length; } catch { return 0; }
        }

        private void EnsureDir(string path)
        {
            if (!Directory.Exists(path)) Directory.CreateDirectory(path);
        }

        private void SetBusy(bool busy)
        {
            _isBusy = busy;
            _btnExport.IsEnabled = !busy;
            _btnImport.IsEnabled = !busy;
            _btnRestore.IsEnabled = !busy;
            _btnManualBackup.IsEnabled = !busy;
            _btnDeleteBackup.IsEnabled = !busy;
            _btnBrowse.IsEnabled = !busy;
            if (_btnRefreshStatus != null) _btnRefreshStatus.IsEnabled = !busy;
            _chkIncludeDb.IsEnabled = !busy;
            _chkExportMirror.IsEnabled = !busy;
            _rbMerge.IsEnabled = !busy;
            _rbOverwrite.IsEnabled = !busy;
            _progressSync.IsIndeterminate = busy;
            _progressBackup.IsIndeterminate = busy;
            if (busy)
            {
                if (_btnCloseClient != null) _btnCloseClient.IsEnabled = false;
            }
            else
            {
                _progressSync.Value = 0;
                _progressBackup.Value = 0;
                RefreshProcessIndicatorOnly();
            }
        }

        private void RunBackground(ThreadStart work)
        {
            Thread t = new Thread(work);
            t.IsBackground = true;
            t.Start();
        }

        private void InvokeUI(Action action)
        {
            _win.Dispatcher.BeginInvoke(action);
        }

        private string FormatExceptionDetail(Exception ex)
        {
            if (ex == null) return "未知错误";
            string msg = string.Format("({0}) {1}", ex.GetType().Name, ex.Message);
            if (ex.InnerException != null)
            {
                msg += string.Format(" -> ({0}) {1}", ex.InnerException.GetType().Name, ex.InnerException.Message);
            }
            return msg;
        }

        private void Log(string msg)
        {
            string nowUi = DateTime.Now.ToString("HH:mm:ss");
            string nowFile = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            string line = string.Format("[{0}] {1}\r\n", nowUi, msg);
            string fileLine = string.Format("[{0}] {1}\r\n", nowFile, msg);

            lock (_logLock)
            {
                try
                {
                    EnsureDir(_toolDataDir);
                    if (File.Exists(_logFilePath))
                    {
                        FileInfo fi = new FileInfo(_logFilePath);
                        if (fi.Length > 512 * 1024)
                        {
                            string[] lines = File.ReadAllLines(_logFilePath, Encoding.UTF8);
                            int keep = Math.Min(lines.Length, 1000);
                            int start = lines.Length - keep;
                            StringBuilder sb = new StringBuilder();
                            for (int i = start; i < lines.Length; i++) sb.AppendLine(lines[i]);
                            File.WriteAllText(_logFilePath, sb.ToString(), Encoding.UTF8);
                        }
                    }
                    File.AppendAllText(_logFilePath, fileLine, Encoding.UTF8);
                }
                catch { }
            }

            InvokeUI(delegate {
                _txtFullLog.AppendText(line);
                _txtFullLog.ScrollToEnd();
                _txtMiniLog.AppendText(line);
                _txtMiniLog.ScrollToEnd();
            });
        }

        private static SolidColorBrush BrushFromHex(string hex)
        {
            return (SolidColorBrush)(new BrushConverter().ConvertFromString(hex));
        }
    }

    static class Program
    {
        private const string MainWindowXaml = @"
<Window xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
        xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml""
        Title=""Antigravity 对话中转工具""
        Width=""860"" Height=""790"" MinWidth=""780"" MinHeight=""730""
        WindowStartupLocation=""CenterScreen""
        Background=""#EEF3F9""
        FontFamily=""Microsoft YaHei UI, Segoe UI""
        TextOptions.TextFormattingMode=""Display""
        UseLayoutRounding=""True"">

    <Window.Resources>
        <!-- Frosted Crystal Glass Card -->
        <Style x:Key=""GlassCardStyle"" TargetType=""Border"">
            <Setter Property=""Background"" Value=""#D9FFFFFF""/>
            <Setter Property=""CornerRadius"" Value=""14""/>
            <Setter Property=""BorderBrush"" Value=""#E6FFFFFF""/>
            <Setter Property=""BorderThickness"" Value=""1.2""/>
            <Setter Property=""Padding"" Value=""20,16""/>
            <Setter Property=""Effect"">
                <Setter.Value>
                    <DropShadowEffect BlurRadius=""18"" ShadowDepth=""3"" Direction=""270"" Color=""#0F172A"" Opacity=""0.06""/>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- High-Contrast Sliding Segmented Tab Button -->
        <Style x:Key=""GlassTabBtn"" TargetType=""RadioButton"">
            <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
            <Setter Property=""Cursor"" Value=""Hand""/>
            <Setter Property=""FontSize"" Value=""13.5""/>
            <Setter Property=""FontWeight"" Value=""SemiBold""/>
            <Setter Property=""Foreground"" Value=""#334155""/>
            <Setter Property=""Padding"" Value=""22,8""/>
            <Setter Property=""Template"">
                <Setter.Value>
                    <ControlTemplate TargetType=""RadioButton"">
                        <Border x:Name=""bd"" Background=""Transparent"" CornerRadius=""8"" Padding=""{TemplateBinding Padding}"">
                            <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property=""IsMouseOver"" Value=""True"">
                                <Setter Property=""Foreground"" Value=""#0F172A""/>
                            </Trigger>
                            <Trigger Property=""IsChecked"" Value=""True"">
                                <Setter Property=""Foreground"" Value=""#1D4ED8""/>
                                <Setter Property=""FontWeight"" Value=""Bold""/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Crystal Input Box -->
        <Style x:Key=""GlassTextBox"" TargetType=""TextBox"">
            <Setter Property=""Height"" Value=""36""/>
            <Setter Property=""Padding"" Value=""12,0""/>
            <Setter Property=""VerticalContentAlignment"" Value=""Center""/>
            <Setter Property=""FontSize"" Value=""13""/>
            <Setter Property=""Foreground"" Value=""#0F172A""/>
            <Setter Property=""Background"" Value=""#EBFFFFFF""/>
            <Setter Property=""BorderBrush"" Value=""#CBD5E1""/>
            <Setter Property=""BorderThickness"" Value=""1""/>
            <Setter Property=""Template"">
                <Setter.Value>
                    <ControlTemplate TargetType=""TextBox"">
                        <Border x:Name=""bd"" Background=""{TemplateBinding Background}"" BorderBrush=""{TemplateBinding BorderBrush}"" BorderThickness=""{TemplateBinding BorderThickness}"" CornerRadius=""9"">
                            <ScrollViewer x:Name=""PART_ContentHost"" Margin=""2,0"" VerticalAlignment=""Center""/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property=""IsKeyboardFocused"" Value=""True"">
                                <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#2563EB""/>
                                <Setter TargetName=""bd"" Property=""BorderThickness"" Value=""1.5""/>
                                <Setter TargetName=""bd"" Property=""Background"" Value=""#FFFFFFFF""/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <!-- Animated Lift Button Base -->
        <Style x:Key=""BaseBtn"" TargetType=""Button"">
            <Setter Property=""Height"" Value=""36""/>
            <Setter Property=""Padding"" Value=""16,0""/>
            <Setter Property=""FontSize"" Value=""13""/>
            <Setter Property=""Cursor"" Value=""Hand""/>
            <Setter Property=""BorderThickness"" Value=""1""/>
            <Setter Property=""RenderTransformOrigin"" Value=""0.5,0.5""/>
            <Setter Property=""Template"">
                <Setter.Value>
                    <ControlTemplate TargetType=""Button"">
                        <Border x:Name=""bd"" Background=""{TemplateBinding Background}"" BorderBrush=""{TemplateBinding BorderBrush}"" BorderThickness=""{TemplateBinding BorderThickness}"" CornerRadius=""9"" Padding=""{TemplateBinding Padding}"">
                            <Border.RenderTransform>
                                <TranslateTransform x:Name=""tt"" Y=""0""/>
                            </Border.RenderTransform>
                            <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <EventTrigger RoutedEvent=""MouseEnter"">
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""tt"" Storyboard.TargetProperty=""Y"" To=""-1.5"" Duration=""0:0:0.14""/>
                                    </Storyboard>
                                </BeginStoryboard>
                            </EventTrigger>
                            <EventTrigger RoutedEvent=""MouseLeave"">
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""tt"" Storyboard.TargetProperty=""Y"" To=""0"" Duration=""0:0:0.16""/>
                                    </Storyboard>
                                </BeginStoryboard>
                            </EventTrigger>
                            <Trigger Property=""IsMouseOver"" Value=""True"">
                                <Setter TargetName=""bd"" Property=""Opacity"" Value=""0.93""/>
                            </Trigger>
                            <Trigger Property=""IsPressed"" Value=""True"">
                                <Setter TargetName=""bd"" Property=""Opacity"" Value=""0.82""/>
                            </Trigger>
                            <Trigger Property=""IsEnabled"" Value=""False"">
                                <Setter TargetName=""bd"" Property=""Opacity"" Value=""0.45""/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <Style x:Key=""SecondaryBtn"" TargetType=""Button"" BasedOn=""{StaticResource BaseBtn}"">
            <Setter Property=""Background"" Value=""#E8FFFFFF""/>
            <Setter Property=""BorderBrush"" Value=""#CBD5E1""/>
            <Setter Property=""Foreground"" Value=""#1E293B""/>
        </Style>

        <Style x:Key=""PillToggleBtn"" TargetType=""ToggleButton"">
            <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
            <Setter Property=""Height"" Value=""26""/>
            <Setter Property=""FontSize"" Value=""12.5""/>
            <Setter Property=""FontWeight"" Value=""Medium""/>
            <Setter Property=""Foreground"" Value=""#334155""/>
            <Setter Property=""Cursor"" Value=""Hand""/>
            <Setter Property=""Template"">
                <Setter.Value>
                    <ControlTemplate TargetType=""ToggleButton"">
                        <Border Background=""Transparent"" Padding=""4,0"">
                            <Grid>
                                <Grid.ColumnDefinitions>
                                    <ColumnDefinition Width=""*""/>
                                    <ColumnDefinition Width=""Auto""/>
                                </Grid.ColumnDefinitions>
                                <ContentPresenter Grid.Column=""0"" VerticalAlignment=""Center"" HorizontalAlignment=""Left""/>
                                <Border x:Name=""track"" Grid.Column=""1"" Width=""38"" Height=""20"" CornerRadius=""10"" Background=""#CBD5E1"" VerticalAlignment=""Center"" Margin=""10,0,0,0"">
                                    <Ellipse x:Name=""thumb"" Width=""14"" Height=""14"" Fill=""#FFFFFF"" HorizontalAlignment=""Left"" VerticalAlignment=""Center"" Margin=""3,0,0,0"">
                                        <Ellipse.RenderTransform>
                                            <TranslateTransform x:Name=""thumbTx"" X=""0""/>
                                        </Ellipse.RenderTransform>
                                        <Ellipse.Effect>
                                            <DropShadowEffect BlurRadius=""4"" ShadowDepth=""1"" Direction=""270"" Color=""#0F172A"" Opacity=""0.22""/>
                                        </Ellipse.Effect>
                                    </Ellipse>
                                </Border>
                            </Grid>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property=""IsMouseOver"" Value=""True"">
                                <Setter Property=""Foreground"" Value=""#0F172A""/>
                            </Trigger>
                            <Trigger Property=""IsChecked"" Value=""True"">
                                <Setter TargetName=""track"" Property=""Background"" Value=""#2563EB""/>
                                <Setter Property=""Foreground"" Value=""#0F172A""/>
                                <Setter Property=""FontWeight"" Value=""SemiBold""/>
                            </Trigger>
                            <EventTrigger RoutedEvent=""ToggleButton.Checked"">
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""thumbTx"" Storyboard.TargetProperty=""X"" To=""18"" Duration=""0:0:0.16"">
                                            <DoubleAnimation.EasingFunction>
                                                <CubicEase EasingMode=""EaseOut""/>
                                            </DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </EventTrigger>
                            <EventTrigger RoutedEvent=""ToggleButton.Unchecked"">
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""thumbTx"" Storyboard.TargetProperty=""X"" To=""0"" Duration=""0:0:0.16"">
                                            <DoubleAnimation.EasingFunction>
                                                <CubicEase EasingMode=""EaseOut""/>
                                            </DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </EventTrigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <Style x:Key=""PillShutdownBtn"" TargetType=""ToggleButton"">
            <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
            <Setter Property=""Height"" Value=""26""/>
            <Setter Property=""FontSize"" Value=""12.5""/>
            <Setter Property=""FontWeight"" Value=""Medium""/>
            <Setter Property=""Foreground"" Value=""#334155""/>
            <Setter Property=""Cursor"" Value=""Hand""/>
            <Setter Property=""Template"">
                <Setter.Value>
                    <ControlTemplate TargetType=""ToggleButton"">
                        <Border Background=""Transparent"" Padding=""4,0"">
                            <Grid>
                                <Grid.ColumnDefinitions>
                                    <ColumnDefinition Width=""*""/>
                                    <ColumnDefinition Width=""Auto""/>
                                </Grid.ColumnDefinitions>
                                <ContentPresenter Grid.Column=""0"" VerticalAlignment=""Center"" HorizontalAlignment=""Left""/>
                                <Border x:Name=""track"" Grid.Column=""1"" Width=""38"" Height=""20"" CornerRadius=""10"" Background=""#CBD5E1"" VerticalAlignment=""Center"" Margin=""10,0,0,0"">
                                    <Ellipse x:Name=""thumb"" Width=""14"" Height=""14"" Fill=""#FFFFFF"" HorizontalAlignment=""Left"" VerticalAlignment=""Center"" Margin=""3,0,0,0"">
                                        <Ellipse.RenderTransform>
                                            <TranslateTransform x:Name=""thumbTx"" X=""0""/>
                                        </Ellipse.RenderTransform>
                                        <Ellipse.Effect>
                                            <DropShadowEffect BlurRadius=""4"" ShadowDepth=""1"" Direction=""270"" Color=""#0F172A"" Opacity=""0.22""/>
                                        </Ellipse.Effect>
                                    </Ellipse>
                                </Border>
                            </Grid>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property=""IsMouseOver"" Value=""True"">
                                <Setter Property=""Foreground"" Value=""#0F172A""/>
                            </Trigger>
                            <Trigger Property=""IsChecked"" Value=""True"">
                                <Setter TargetName=""track"" Property=""Background"" Value=""#E11D48""/>
                                <Setter Property=""Foreground"" Value=""#BE123C""/>
                                <Setter Property=""FontWeight"" Value=""SemiBold""/>
                            </Trigger>
                            <EventTrigger RoutedEvent=""ToggleButton.Checked"">
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""thumbTx"" Storyboard.TargetProperty=""X"" To=""18"" Duration=""0:0:0.16"">
                                            <DoubleAnimation.EasingFunction>
                                                <CubicEase EasingMode=""EaseOut""/>
                                            </DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </EventTrigger>
                            <EventTrigger RoutedEvent=""ToggleButton.Unchecked"">
                                <BeginStoryboard>
                                    <Storyboard>
                                        <DoubleAnimation Storyboard.TargetName=""thumbTx"" Storyboard.TargetProperty=""X"" To=""0"" Duration=""0:0:0.16"">
                                            <DoubleAnimation.EasingFunction>
                                                <CubicEase EasingMode=""EaseOut""/>
                                            </DoubleAnimation.EasingFunction>
                                        </DoubleAnimation>
                                    </Storyboard>
                                </BeginStoryboard>
                            </EventTrigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <Style x:Key=""LinkBtn"" TargetType=""Button"">
            <Setter Property=""Background"" Value=""Transparent""/>
            <Setter Property=""BorderThickness"" Value=""0""/>
            <Setter Property=""Foreground"" Value=""#2563EB""/>
            <Setter Property=""FontSize"" Value=""12.5""/>
            <Setter Property=""FontWeight"" Value=""SemiBold""/>
            <Setter Property=""Cursor"" Value=""Hand""/>
            <Setter Property=""Template"">
                <Setter.Value>
                    <ControlTemplate TargetType=""Button"">
                        <TextBlock x:Name=""tb"" Text=""{TemplateBinding Content}"" Foreground=""{TemplateBinding Foreground}""/>
                        <ControlTemplate.Triggers>
                            <Trigger Property=""IsMouseOver"" Value=""True"">
                                <Setter TargetName=""tb"" Property=""TextDecorations"" Value=""Underline""/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <Style x:Key=""CloseClientBtn"" TargetType=""Button"" BasedOn=""{StaticResource BaseBtn}"">
            <Setter Property=""Height"" Value=""28""/>
            <Setter Property=""Padding"" Value=""14,0""/>
            <Setter Property=""FontSize"" Value=""12""/>
            <Setter Property=""FontWeight"" Value=""SemiBold""/>
            <Setter Property=""Background"" Value=""#FFF1F2""/>
            <Setter Property=""BorderBrush"" Value=""#FCA5A5""/>
            <Setter Property=""Foreground"" Value=""#B91C1C""/>
        </Style>

        <Style x:Key=""PrimaryBlueBtn"" TargetType=""Button"" BasedOn=""{StaticResource BaseBtn}"">
            <Setter Property=""Height"" Value=""40""/>
            <Setter Property=""FontSize"" Value=""13.5""/>
            <Setter Property=""FontWeight"" Value=""Bold""/>
            <Setter Property=""BorderBrush"" Value=""#3B82F6""/>
            <Setter Property=""Foreground"" Value=""#FFFFFF""/>
            <Setter Property=""Background"">
                <Setter.Value>
                    <LinearGradientBrush StartPoint=""0,0"" EndPoint=""1,1"">
                        <GradientStop Color=""#3B82F6"" Offset=""0""/>
                        <GradientStop Color=""#1D4ED8"" Offset=""1""/>
                    </LinearGradientBrush>
                </Setter.Value>
            </Setter>
            <Setter Property=""Effect"">
                <Setter.Value>
                    <DropShadowEffect BlurRadius=""14"" ShadowDepth=""4"" Direction=""270"" Color=""#2563EB"" Opacity=""0.28""/>
                </Setter.Value>
            </Setter>
        </Style>

        <Style x:Key=""PrimaryGreenBtn"" TargetType=""Button"" BasedOn=""{StaticResource BaseBtn}"">
            <Setter Property=""Height"" Value=""40""/>
            <Setter Property=""FontSize"" Value=""13.5""/>
            <Setter Property=""FontWeight"" Value=""Bold""/>
            <Setter Property=""BorderBrush"" Value=""#10B981""/>
            <Setter Property=""Foreground"" Value=""#FFFFFF""/>
            <Setter Property=""Background"">
                <Setter.Value>
                    <LinearGradientBrush StartPoint=""0,0"" EndPoint=""1,1"">
                        <GradientStop Color=""#10B981"" Offset=""0""/>
                        <GradientStop Color=""#047857"" Offset=""1""/>
                    </LinearGradientBrush>
                </Setter.Value>
            </Setter>
            <Setter Property=""Effect"">
                <Setter.Value>
                    <DropShadowEffect BlurRadius=""14"" ShadowDepth=""4"" Direction=""270"" Color=""#059669"" Opacity=""0.28""/>
                </Setter.Value>
            </Setter>
        </Style>

        <Style x:Key=""DangerBtn"" TargetType=""Button"" BasedOn=""{StaticResource BaseBtn}"">
            <Setter Property=""FontWeight"" Value=""Bold""/>
            <Setter Property=""BorderBrush"" Value=""#EF4444""/>
            <Setter Property=""Foreground"" Value=""#FFFFFF""/>
            <Setter Property=""Background"">
                <Setter.Value>
                    <LinearGradientBrush StartPoint=""0,0"" EndPoint=""1,1"">
                        <GradientStop Color=""#EF4444"" Offset=""0""/>
                        <GradientStop Color=""#B91C1C"" Offset=""1""/>
                    </LinearGradientBrush>
                </Setter.Value>
            </Setter>
            <Setter Property=""Effect"">
                <Setter.Value>
                    <DropShadowEffect BlurRadius=""12"" ShadowDepth=""3"" Direction=""270"" Color=""#DC2626"" Opacity=""0.25""/>
                </Setter.Value>
            </Setter>
        </Style>

        <Style x:Key=""BackupListItem"" TargetType=""ListBoxItem"">
            <Setter Property=""Padding"" Value=""12,9""/>
            <Setter Property=""FontSize"" Value=""13""/>
            <Setter Property=""Foreground"" Value=""#1E293B""/>
            <Setter Property=""Cursor"" Value=""Hand""/>
            <Setter Property=""Template"">
                <Setter.Value>
                    <ControlTemplate TargetType=""ListBoxItem"">
                        <Border x:Name=""bd"" Background=""Transparent"" BorderBrush=""Transparent"" BorderThickness=""1"" CornerRadius=""8"" Padding=""{TemplateBinding Padding}"" Margin=""2,2"">
                            <ContentPresenter VerticalAlignment=""Center""/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property=""IsMouseOver"" Value=""True"">
                                <Setter TargetName=""bd"" Property=""Background"" Value=""#CCEFF6FF""/>
                            </Trigger>
                            <Trigger Property=""IsSelected"" Value=""True"">
                                <Setter TargetName=""bd"" Property=""Background"" Value=""#DBEAFE""/>
                                <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#93C5FD""/>
                                <Setter Property=""Foreground"" Value=""#1D4ED8""/>
                                <Setter Property=""FontWeight"" Value=""Bold""/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
    </Window.Resources>

    <!-- Crystal Backdrop Canvas -->
    <Border x:Name=""RootSurface"">
        <Border.Background>
            <LinearGradientBrush StartPoint=""0,0"" EndPoint=""1,1"">
                <GradientStop Color=""#E6F2FE"" Offset=""0""/>
                <GradientStop Color=""#F1F5F9"" Offset=""0.5""/>
                <GradientStop Color=""#E8EDFE"" Offset=""1""/>
            </LinearGradientBrush>
        </Border.Background>

        <Grid ClipToBounds=""True"">
            <!-- Subtle Ambient Floating Crystal Orbs -->
            <Ellipse Width=""380"" Height=""380"" HorizontalAlignment=""Left"" VerticalAlignment=""Top"" Margin=""-100,-120,0,0"" Opacity=""0.28"" IsHitTestVisible=""False"">
                <Ellipse.RenderTransform>
                    <TranslateTransform x:Name=""Orb1Transform""/>
                </Ellipse.RenderTransform>
                <Ellipse.Fill>
                    <RadialGradientBrush>
                        <GradientStop Color=""#38BDF8"" Offset=""0""/>
                        <GradientStop Color=""#0038BDF8"" Offset=""1""/>
                    </RadialGradientBrush>
                </Ellipse.Fill>
            </Ellipse>

            <Ellipse Width=""420"" Height=""420"" HorizontalAlignment=""Right"" VerticalAlignment=""Bottom"" Margin=""0,0,-120,-130"" Opacity=""0.26"" IsHitTestVisible=""False"">
                <Ellipse.RenderTransform>
                    <TranslateTransform x:Name=""Orb2Transform""/>
                </Ellipse.RenderTransform>
                <Ellipse.Fill>
                    <RadialGradientBrush>
                        <GradientStop Color=""#818CF8"" Offset=""0""/>
                        <GradientStop Color=""#00818CF8"" Offset=""1""/>
                    </RadialGradientBrush>
                </Ellipse.Fill>
            </Ellipse>

            <!-- Foreground Content -->
            <DockPanel LastChildFill=""True"">
                <!-- Frosted Glass Header -->
                <Border DockPanel.Dock=""Top"" Background=""#B8FFFFFF"" BorderBrush=""#CCCBD5E1"" BorderThickness=""0,0,0,1"" Padding=""24,14,24,14"">
                    <Grid>
                        <Grid.ColumnDefinitions>
                            <ColumnDefinition Width=""*""/>
                            <ColumnDefinition Width=""Auto""/>
                        </Grid.ColumnDefinitions>

                        <StackPanel Grid.Column=""0"">
                            <StackPanel Orientation=""Horizontal"" VerticalAlignment=""Center"" Margin=""0,0,0,12"">
                                <TextBlock Text=""Antigravity 对话记录中转工具"" FontSize=""19"" FontWeight=""Bold"" Foreground=""#0F172A"" VerticalAlignment=""Center""/>
                                <Border Background=""#DBEAFE"" BorderBrush=""#BFDBFE"" BorderThickness=""1"" CornerRadius=""6"" Padding=""7,2"" Margin=""10,2,0,0"" VerticalAlignment=""Center"">
                                    <TextBlock Text=""v1.4.1"" FontSize=""11.5"" FontWeight=""SemiBold"" Foreground=""#1D4ED8""/>
                                </Border>
                            </StackPanel>

                            <!-- Prominent Deeper-Contrast Sliding Tab Bar -->
                            <Border HorizontalAlignment=""Left"" Background=""#C2CFE0"" BorderBrush=""#A9B9CE"" BorderThickness=""1"" CornerRadius=""11"" Padding=""4"">
                                <Grid>
                                    <Border x:Name=""TabSlider"" HorizontalAlignment=""Left"" VerticalAlignment=""Stretch"" Width=""108"" Background=""#FFFFFF"" CornerRadius=""8"">
                                        <Border.RenderTransform>
                                            <TranslateTransform x:Name=""TabSliderTransform"" X=""0""/>
                                        </Border.RenderTransform>
                                        <Border.Effect>
                                            <DropShadowEffect BlurRadius=""8"" ShadowDepth=""2"" Direction=""270"" Color=""#0F172A"" Opacity=""0.14""/>
                                        </Border.Effect>
                                    </Border>
                                    <StackPanel Orientation=""Horizontal"">
                                        <RadioButton x:Name=""TabBtnSync"" GroupName=""MainTabs"" Content=""同步中转"" IsChecked=""True"" Style=""{StaticResource GlassTabBtn}""/>
                                        <RadioButton x:Name=""TabBtnBackup"" GroupName=""MainTabs"" Content=""备份回退与日志 (0)"" Style=""{StaticResource GlassTabBtn}"" Margin=""4,0,0,0""/>
                                    </StackPanel>
                                </Grid>
                            </Border>
                        </StackPanel>

                        <!-- Breathing Status Pill + One-Click Close Client Button -->
                        <StackPanel Grid.Column=""1"" VerticalAlignment=""Center"" HorizontalAlignment=""Right"" Margin=""16,0,0,0"">
                            <Border x:Name=""BdProcPill"" HorizontalAlignment=""Right"" Background=""#E6ECFDF5"" BorderBrush=""#A7F3D0"" BorderThickness=""1"" CornerRadius=""16"" Padding=""14,7"">
                                <StackPanel Orientation=""Horizontal"" VerticalAlignment=""Center"">
                                    <Grid Width=""12"" Height=""12"" Margin=""0,0,8,0"" VerticalAlignment=""Center"">
                                        <Ellipse x:Name=""DotProcPulse"" Width=""8"" Height=""8"" Fill=""#34D399"" RenderTransformOrigin=""0.5,0.5"">
                                            <Ellipse.RenderTransform>
                                                <ScaleTransform ScaleX=""1"" ScaleY=""1""/>
                                            </Ellipse.RenderTransform>
                                        </Ellipse>
                                        <Ellipse x:Name=""DotProcSolid"" Width=""8"" Height=""8"" Fill=""#059669""/>
                                    </Grid>
                                    <TextBlock x:Name=""TxtProcStatus"" Text=""检测中..."" FontSize=""12.5"" FontWeight=""SemiBold"" Foreground=""#047857"" VerticalAlignment=""Center""/>
                                </StackPanel>
                            </Border>
                            <Button x:Name=""BtnCloseClient"" Content=""一键关闭客户端"" Style=""{StaticResource CloseClientBtn}"" HorizontalAlignment=""Right"" Margin=""0,8,0,0""/>
                        </StackPanel>
                    </Grid>
                </Border>

                <!-- Main Body -->
                <Grid Margin=""24,16,24,18"">

                    <!-- TAB 1: Sync Panel -->
                    <Grid x:Name=""PanelSync"" Visibility=""Visible"">
                        <Grid.RowDefinitions>
                            <RowDefinition Height=""Auto""/>
                            <RowDefinition Height=""14""/>
                            <RowDefinition Height=""Auto""/>
                            <RowDefinition Height=""14""/>
                            <RowDefinition Height=""*""/>
                        </Grid.RowDefinitions>

                        <!-- Card 1: Local + Relay Paths -->
                        <Border Grid.Row=""0"" Style=""{StaticResource GlassCardStyle}"">
                            <StackPanel>
                                <StackPanel Orientation=""Horizontal"" Margin=""0,0,0,10"">
                                    <Border Width=""4"" Height=""16"" CornerRadius=""2"" Background=""#2563EB"" Margin=""0,0,9,0""/>
                                    <TextBlock Text=""本机与中转站路径"" FontSize=""15"" FontWeight=""Bold"" Foreground=""#0F172A"" VerticalAlignment=""Center""/>
                                    <TextBlock Text=""本机自动识别 · 中转站首次选择后自动记住"" FontSize=""12"" Foreground=""#64748B"" VerticalAlignment=""Center"" Margin=""12,1,0,0""/>
                                </StackPanel>

                                <Grid Margin=""0,0,0,8"">
                                    <Grid.ColumnDefinitions>
                                        <ColumnDefinition Width=""78""/>
                                        <ColumnDefinition Width=""*""/>
                                        <ColumnDefinition Width=""Auto""/>
                                    </Grid.ColumnDefinitions>
                                    <TextBlock Grid.Column=""0"" Text=""本机目录"" FontSize=""13"" FontWeight=""SemiBold"" Foreground=""#334155"" VerticalAlignment=""Center""/>
                                    <Border Grid.Column=""1"" Background=""#B8F1F5F9"" BorderBrush=""#CBD5E1"" BorderThickness=""1"" CornerRadius=""9"" Padding=""12,7"">
                                        <TextBlock x:Name=""TxtLocalPath"" FontFamily=""Consolas, Microsoft YaHei UI"" FontSize=""12.5"" Foreground=""#334155"" TextTrimming=""CharacterEllipsis""/>
                                    </Border>
                                    <Button x:Name=""BtnOpenLocal"" Grid.Column=""2"" Content=""打开"" Style=""{StaticResource SecondaryBtn}"" Height=""34"" Margin=""8,0,0,0""/>
                                </Grid>

                                <Border Background=""#B8F1F5F9"" CornerRadius=""7"" Padding=""10,6"" Margin=""78,0,0,12"">
                                    <TextBlock x:Name=""TxtLocalSummary"" Text=""项目：-    |    对话：-    |    Brain 目录：-    |    索引 DB：-"" FontSize=""12"" Foreground=""#475569"" TextTrimming=""CharacterEllipsis""/>
                                </Border>

                                <Border Height=""1"" Background=""#B8CBD5E1"" Margin=""0,0,0,12""/>

                                <Grid Margin=""0,0,0,8"">
                                    <Grid.ColumnDefinitions>
                                        <ColumnDefinition Width=""78""/>
                                        <ColumnDefinition Width=""*""/>
                                        <ColumnDefinition Width=""Auto""/>
                                        <ColumnDefinition Width=""Auto""/>
                                    </Grid.ColumnDefinitions>
                                    <TextBlock Grid.Column=""0"" Text=""中转目录"" FontSize=""13"" FontWeight=""SemiBold"" Foreground=""#334155"" VerticalAlignment=""Center""/>
                                    <TextBox x:Name=""TxtRelayPath"" Grid.Column=""1"" Style=""{StaticResource GlassTextBox}""/>
                                    <Button x:Name=""BtnBrowse"" Grid.Column=""2"" Content=""浏览..."" Style=""{StaticResource SecondaryBtn}"" Margin=""8,0,0,0""/>
                                    <Button x:Name=""BtnOpenRelay"" Grid.Column=""3"" Content=""打开"" Style=""{StaticResource SecondaryBtn}"" Margin=""8,0,0,0""/>
                                </Grid>

                                <StackPanel Orientation=""Horizontal"" Margin=""78,0,0,0"" VerticalAlignment=""Center"">
                                    <Border x:Name=""BdRelayHighlight"" Background=""#FFF1F2"" BorderBrush=""#FCA5A5"" BorderThickness=""1"" CornerRadius=""7"" Padding=""10,4"" Margin=""0,0,10,0"" Visibility=""Collapsed"">
                                        <TextBlock x:Name=""TxtRelayHighlight"" FontSize=""12"" FontWeight=""SemiBold"" Foreground=""#B91C1C""/>
                                    </Border>
                                    <TextBlock x:Name=""TxtRelayCount"" Text=""尚未选择中转站目录（首次请点击右侧【浏览...】选择）"" FontSize=""12"" Foreground=""#475569"" VerticalAlignment=""Center"" TextTrimming=""CharacterEllipsis""/>
                                </StackPanel>
                            </StackPanel>
                        </Border>

                        <!-- Card 2: Export / Import -->
                        <Border Grid.Row=""2"" Style=""{StaticResource GlassCardStyle}"">
                            <StackPanel>
                                <Grid Margin=""0,0,0,12"">
                                    <Grid.ColumnDefinitions>
                                        <ColumnDefinition Width=""*""/>
                                        <ColumnDefinition Width=""Auto""/>
                                    </Grid.ColumnDefinitions>
                                    <StackPanel Grid.Column=""0"" Orientation=""Horizontal"" VerticalAlignment=""Center"">
                                        <Border Width=""4"" Height=""16"" CornerRadius=""2"" Background=""#059669"" Margin=""0,0,9,0""/>
                                        <TextBlock Text=""导出与导入"" FontSize=""15"" FontWeight=""Bold"" Foreground=""#0F172A"" VerticalAlignment=""Center""/>
                                        <Border x:Name=""BdSmartHint"" Background=""#CCEDE9FE"" CornerRadius=""7"" Padding=""10,4"" Margin=""12,0,0,0"" VerticalAlignment=""Center"">
                                            <TextBlock x:Name=""TxtSmartHint"" Text=""正在对比本机与中转站..."" FontSize=""12"" FontWeight=""SemiBold"" Foreground=""#6D28D9""/>
                                        </Border>
                                    </StackPanel>
                                    <Button x:Name=""BtnRefreshStatus"" Grid.Column=""1"" Content=""↻ 刷新状态"" Style=""{StaticResource SecondaryBtn}"" Height=""28"" Padding=""12,0"" FontSize=""12"" FontWeight=""SemiBold"" Margin=""10,0,0,0"" VerticalAlignment=""Center"" ToolTip=""重新检测本机与中转站的最新状态及差异""/>
                                </Grid>

                                <Grid>
                                    <Grid.ColumnDefinitions>
                                        <ColumnDefinition Width=""*""/>
                                        <ColumnDefinition Width=""24""/>
                                        <ColumnDefinition Width=""*""/>
                                    </Grid.ColumnDefinitions>

                                    <!-- Left Column: Export -->
                                    <Grid Grid.Column=""0"">
                                        <Grid.RowDefinitions>
                                            <RowDefinition Height=""*""/>
                                            <RowDefinition Height=""12""/>
                                            <RowDefinition Height=""Auto""/>
                                        </Grid.RowDefinitions>

                                        <Border Grid.Row=""0"" Background=""#B8F1F5F9"" CornerRadius=""10"" Padding=""14,10"">
                                            <StackPanel VerticalAlignment=""Center"">
                                                <CheckBox x:Name=""ChkIncludeDb"" HorizontalAlignment=""Left"" IsChecked=""True"" VerticalContentAlignment=""Top"" Margin=""0,0,0,8"">
                                                    <StackPanel Margin=""3,-1,0,0"">
                                                        <TextBlock Text=""包含 [对话列表索引] 文件"" FontSize=""13"" FontWeight=""SemiBold"" Foreground=""#1E293B""/>
                                                        <TextBlock Text=""(conversation_summaries.db)"" FontSize=""11.5"" Foreground=""#64748B"" Margin=""0,2,0,0""/>
                                                    </StackPanel>
                                                </CheckBox>
                                                <CheckBox x:Name=""ChkExportMirror"" HorizontalAlignment=""Left"" IsChecked=""True"" VerticalContentAlignment=""Top"">
                                                    <StackPanel Margin=""3,-1,0,0"">
                                                        <TextBlock Text=""删除中转站里的多余文件（推荐）"" FontSize=""13"" FontWeight=""SemiBold"" Foreground=""#1E293B""/>
                                                        <TextBlock Text=""跳过未变化文件，保持中转站与本机一致"" FontSize=""11.5"" Foreground=""#64748B"" Margin=""0,2,0,0""/>
                                                    </StackPanel>
                                                </CheckBox>
                                            </StackPanel>
                                        </Border>

                                        <StackPanel Grid.Row=""2"" Orientation=""Horizontal"" HorizontalAlignment=""Center"" VerticalAlignment=""Center"">
                                            <Button x:Name=""BtnExport"" Content=""导出到中转站"" Width=""142"" Style=""{StaticResource PrimaryBlueBtn}""/>
                                            <StackPanel Orientation=""Horizontal"" VerticalAlignment=""Center"" Margin=""10,0,0,0"">
                                                <CheckBox x:Name=""ChkAutoExport"" Content=""定时"" VerticalAlignment=""Center"" FontSize=""12"" FontWeight=""SemiBold"" Foreground=""#334155""/>
                                                <ComboBox x:Name=""CboAutoInterval"" Width=""74"" Height=""28"" Margin=""5,0,0,0"" FontSize=""12"" VerticalContentAlignment=""Center""/>
                                                <TextBlock x:Name=""TxtAutoCountdown"" Text="""" FontSize=""11.5"" FontWeight=""SemiBold"" Foreground=""#2563EB"" VerticalAlignment=""Center"" Margin=""6,0,0,0""/>
                                            </StackPanel>
                                        </StackPanel>
                                    </Grid>

                                    <!-- Center Divider -->
                                    <Border Grid.Column=""1"" Width=""1"" Background=""#B8CBD5E1"" HorizontalAlignment=""Center"" Margin=""0,4""/>

                                    <!-- Right Column: Import -->
                                    <Grid Grid.Column=""2"">
                                        <Grid.RowDefinitions>
                                            <RowDefinition Height=""*""/>
                                            <RowDefinition Height=""12""/>
                                            <RowDefinition Height=""Auto""/>
                                        </Grid.RowDefinitions>

                                        <Border Grid.Row=""0"" Background=""#B8F1F5F9"" CornerRadius=""10"" Padding=""14,10"">
                                            <StackPanel VerticalAlignment=""Center"">
                                                <RadioButton x:Name=""RbMerge"" HorizontalAlignment=""Left"" GroupName=""ImportMode"" IsChecked=""True"" VerticalContentAlignment=""Top"" Margin=""0,0,0,8"">
                                                    <StackPanel Margin=""3,-1,0,0"">
                                                        <TextBlock Text=""增量导入本机（保留本机的对话）"" FontSize=""13"" FontWeight=""SemiBold"" Foreground=""#1E293B""/>
                                                        <TextBlock Text=""合并中转站新内容，同文件按最新更新"" FontSize=""11.5"" Foreground=""#64748B"" Margin=""0,2,0,0""/>
                                                    </StackPanel>
                                                </RadioButton>
                                                <RadioButton x:Name=""RbOverwrite"" HorizontalAlignment=""Left"" GroupName=""ImportMode"" VerticalContentAlignment=""Top"">
                                                    <StackPanel Margin=""3,-1,0,0"">
                                                        <TextBlock Text=""完全覆盖本机（以中转站为准）"" FontSize=""13"" FontWeight=""SemiBold"" Foreground=""#1E293B""/>
                                                        <TextBlock Text=""先自动备份，跳过未变化并清理本机多余文件"" FontSize=""11.5"" Foreground=""#64748B"" Margin=""0,2,0,0""/>
                                                    </StackPanel>
                                                </RadioButton>
                                            </StackPanel>
                                        </Border>

                                        <Button Grid.Row=""2"" x:Name=""BtnImport"" Content=""从中转站导入本机"" Width=""190"" HorizontalAlignment=""Center"" Style=""{StaticResource PrimaryGreenBtn}""/>
                                    </Grid>
                                </Grid>
                            </StackPanel>
                        </Border>

                        <!-- Card 3: Lightweight Status Bar + Quick Toggle Switches -->
                        <Border Grid.Row=""4"" Style=""{StaticResource GlassCardStyle}"" Padding=""18,12"">
                            <Grid>
                                <Grid.ColumnDefinitions>
                                    <ColumnDefinition Width=""*""/>
                                    <ColumnDefinition Width=""24""/>
                                    <ColumnDefinition Width=""205""/>
                                </Grid.ColumnDefinitions>

                                <DockPanel Grid.Column=""0"" LastChildFill=""True"">
                                    <Grid DockPanel.Dock=""Top"" Margin=""0,0,0,8"">
                                        <Grid.ColumnDefinitions>
                                            <ColumnDefinition Width=""Auto""/>
                                            <ColumnDefinition Width=""*""/>
                                            <ColumnDefinition Width=""Auto""/>
                                        </Grid.ColumnDefinitions>
                                        <StackPanel Grid.Column=""0"" Orientation=""Horizontal"" VerticalAlignment=""Center"">
                                            <Border Width=""4"" Height=""14"" CornerRadius=""2"" Background=""#64748B"" Margin=""0,0,8,0""/>
                                            <TextBlock Text=""实时状态"" FontSize=""13.5"" FontWeight=""Bold"" Foreground=""#334155""/>
                                        </StackPanel>
                                        <ProgressBar x:Name=""ProgressSync"" Grid.Column=""1"" Height=""6"" Margin=""14,0,14,0"" VerticalAlignment=""Center"" Foreground=""#2563EB"" Background=""#C8CBD5E1"" BorderThickness=""0""/>
                                        <Button x:Name=""BtnJumpLog"" Grid.Column=""2"" Content=""查看详细日志 →"" Style=""{StaticResource LinkBtn}"" VerticalAlignment=""Center""/>
                                    </Grid>
                                    <TextBox x:Name=""TxtMiniLog"" IsReadOnly=""True"" TextWrapping=""Wrap"" VerticalScrollBarVisibility=""Auto""
                                             Padding=""10,6"" FontFamily=""Consolas, Microsoft YaHei UI"" FontSize=""12""
                                             Background=""#B8F8FAFC"" Foreground=""#334155"" BorderBrush=""#CBD5E1"" BorderThickness=""1""/>
                                </DockPanel>

                                <Border Grid.Column=""1"" Width=""1"" Background=""#B8CBD5E1"" HorizontalAlignment=""Center"" Margin=""0,2""/>

                                <StackPanel Grid.Column=""2"" VerticalAlignment=""Center"">
                                    <ToggleButton x:Name=""TglAutoStart"" Content=""开机自启动"" Style=""{StaticResource PillToggleBtn}"" Margin=""0,0,0,6""/>
                                    <ToggleButton x:Name=""TglTrayResident"" Content=""托盘常驻"" Style=""{StaticResource PillToggleBtn}"" Margin=""0,0,0,6""/>
                                    <ToggleButton x:Name=""TglShutdownAfterExport"" Content=""收工延时关机"" Style=""{StaticResource PillShutdownBtn}""/>
                                </StackPanel>
                            </Grid>
                        </Border>
                    </Grid>

                    <!-- TAB 2: Backup & Detailed Log Panel -->
                    <Grid x:Name=""PanelBackup"" Visibility=""Collapsed"">
                        <Grid.RowDefinitions>
                            <RowDefinition Height=""*""/>
                            <RowDefinition Height=""14""/>
                            <RowDefinition Height=""220""/>
                        </Grid.RowDefinitions>

                        <Border Grid.Row=""0"" Style=""{StaticResource GlassCardStyle}"">
                            <DockPanel LastChildFill=""True"">
                                <StackPanel DockPanel.Dock=""Top"" Orientation=""Horizontal"" Margin=""0,0,0,12"">
                                    <Border Width=""4"" Height=""16"" CornerRadius=""2"" Background=""#DC2626"" Margin=""0,0,9,0""/>
                                    <TextBlock Text=""本机备份点列表"" FontSize=""15"" FontWeight=""Bold"" Foreground=""#0F172A"" VerticalAlignment=""Center""/>
                                    <TextBlock Text=""导入前自动创建快照；如导入后异常，选中任意备份点即可一键回退"" FontSize=""12"" Foreground=""#64748B"" VerticalAlignment=""Center"" Margin=""12,1,0,0""/>
                                </StackPanel>

                                <DockPanel DockPanel.Dock=""Bottom"" LastChildFill=""False"" Margin=""0,12,0,0"">
                                    <Button x:Name=""BtnRestore"" DockPanel.Dock=""Left"" Content=""一键回退到此备份点"" Style=""{StaticResource DangerBtn}"" Margin=""0,0,10,0""/>
                                    <Button x:Name=""BtnManualBackup"" DockPanel.Dock=""Left"" Content=""手动创建备份"" Style=""{StaticResource SecondaryBtn}"" Margin=""0,0,10,0""/>
                                    <Button x:Name=""BtnDeleteBackup"" DockPanel.Dock=""Left"" Content=""删除选中备份"" Style=""{StaticResource SecondaryBtn}""/>
                                    <Button x:Name=""BtnOpenBackups"" DockPanel.Dock=""Right"" Content=""打开备份目录"" Style=""{StaticResource SecondaryBtn}""/>
                                </DockPanel>

                                <Grid>
                                    <ListBox x:Name=""LstBackups"" ItemContainerStyle=""{StaticResource BackupListItem}""
                                             BorderBrush=""#CBD5E1"" BorderThickness=""1"" Background=""#B8F8FAFC"" Padding=""4""/>
                                    <TextBlock x:Name=""TxtNoBackups"" Text=""暂无本机备份点（执行导入或点击【手动创建备份】后会显示在这里）""
                                               FontSize=""13"" Foreground=""#64748B"" HorizontalAlignment=""Center"" VerticalAlignment=""Center"" IsHitTestVisible=""False""/>
                                </Grid>
                            </DockPanel>
                        </Border>

                        <Border Grid.Row=""2"" Style=""{StaticResource GlassCardStyle}"" Padding=""20,14"">
                            <DockPanel LastChildFill=""True"">
                                <Grid DockPanel.Dock=""Top"" Margin=""0,0,0,8"">
                                    <Grid.ColumnDefinitions>
                                        <ColumnDefinition Width=""Auto""/>
                                        <ColumnDefinition Width=""*""/>
                                        <ColumnDefinition Width=""Auto""/>
                                    </Grid.ColumnDefinitions>
                                    <StackPanel Grid.Column=""0"" Orientation=""Horizontal"" VerticalAlignment=""Center"">
                                        <Border Width=""4"" Height=""16"" CornerRadius=""2"" Background=""#64748B"" Margin=""0,0,9,0""/>
                                        <TextBlock Text=""详细运行日志"" FontSize=""15"" FontWeight=""Bold"" Foreground=""#0F172A"" VerticalAlignment=""Center""/>
                                    </StackPanel>
                                    <ProgressBar x:Name=""ProgressBackup"" Grid.Column=""1"" Height=""6"" Margin=""16,0,16,0"" VerticalAlignment=""Center"" Foreground=""#2563EB"" Background=""#C8CBD5E1"" BorderThickness=""0""/>
                                    <StackPanel Grid.Column=""2"" Orientation=""Horizontal"">
                                        <Button x:Name=""BtnCopyLog"" Content=""复制日志"" Style=""{StaticResource SecondaryBtn}"" Height=""28"" Padding=""12,0"" FontSize=""12"" Margin=""0,0,6,0""/>
                                        <Button x:Name=""BtnClearLog"" Content=""清空"" Style=""{StaticResource SecondaryBtn}"" Height=""28"" Padding=""12,0"" FontSize=""12""/>
                                    </StackPanel>
                                </Grid>
                                <TextBox x:Name=""TxtFullLog"" IsReadOnly=""True"" TextWrapping=""Wrap"" VerticalScrollBarVisibility=""Auto""
                                         Padding=""10,8"" FontFamily=""Consolas, Microsoft YaHei UI"" FontSize=""12""
                                         Background=""#B8F8FAFC"" Foreground=""#334155"" BorderBrush=""#CBD5E1"" BorderThickness=""1""/>
                            </DockPanel>
                        </Border>
                    </Grid>

                </Grid>
            </DockPanel>
        </Grid>
    </Border>
</Window>";

        [STAThread]
        static void Main(string[] args)
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, @"Local\AntigravitySyncTool_SingleInstance_Mutex", out createdNew))
            {
                if (!createdNew)
                {
                    try
                    {
                        using (EventWaitHandle existing = EventWaitHandle.OpenExisting(@"Local\AntigravitySyncTool_ShowWindow_Event"))
                        {
                            existing.Set();
                        }
                    }
                    catch { }
                    return;
                }

                bool startMinimized = false;
                if (args != null)
                {
                    foreach (string a in args)
                    {
                        if (string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase))
                            startMinimized = true;
                    }
                }

                EventWaitHandle showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\AntigravitySyncTool_ShowWindow_Event");
                Application app = new Application();
                Window win = (Window)XamlReader.Parse(MainWindowXaml);
                try
                {
                    string exePath = Process.GetCurrentProcess().MainModule.FileName;
                    using (System.Drawing.Icon ico = System.Drawing.Icon.ExtractAssociatedIcon(exePath))
                    {
                        if (ico != null)
                        {
                            win.Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                                ico.Handle,
                                Int32Rect.Empty,
                                System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                        }
                    }
                }
                catch { }
                new AppController(win, startMinimized, showEvent);
                app.Run(win);
            }
        }
    }
}
