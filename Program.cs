using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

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

    public class AppController
    {
        private readonly Window _win;
        private readonly string _localAgyDir;
        private readonly string _toolDataDir;
        private readonly string _configPath;
        private readonly string _backupsDir;
        private readonly string[] _syncSubDirs = new string[] { "conversations", "brain", "annotations" };
        private readonly string[] _dbFiles = new string[] {
            "conversation_summaries.db",
            "conversation_summaries.db-wal",
            "conversation_summaries.db-shm"
        };

        // Header & Tabs
        private readonly Border _bdProcPill;
        private readonly TextBlock _txtProcStatus;
        private readonly RadioButton _tabBtnSync;
        private readonly RadioButton _tabBtnBackup;
        private readonly UIElement _panelSync;
        private readonly UIElement _panelBackup;

        // Tab 1 controls
        private readonly TextBlock _txtLocalPath;
        private readonly TextBlock _txtStatConv;
        private readonly TextBlock _txtStatBrain;
        private readonly TextBlock _txtStatDb;
        private readonly Button _btnOpenLocal;

        private readonly TextBox _txtRelayPath;
        private readonly Button _btnBrowse;
        private readonly Button _btnOpenRelay;
        private readonly TextBlock _txtRelayMeta;

        private readonly CheckBox _chkIncludeDb;
        private readonly RadioButton _rbMerge;
        private readonly RadioButton _rbOverwrite;
        private readonly Button _btnExport;
        private readonly Button _btnImport;

        private readonly ProgressBar _progressSync;
        private readonly TextBox _txtMiniLog;
        private readonly Button _btnJumpLog;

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

        public AppController(Window win)
        {
            _win = win;
            _localAgyDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity");
            _toolDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AntigravitySyncTool");
            _configPath = Path.Combine(_toolDataDir, "config.ini");
            _backupsDir = Path.Combine(_toolDataDir, "backups");

            EnsureDir(_toolDataDir);
            EnsureDir(_backupsDir);

            // Bind Header & Tabs
            _bdProcPill = (Border)_win.FindName("BdProcPill");
            _txtProcStatus = (TextBlock)_win.FindName("TxtProcStatus");
            _tabBtnSync = (RadioButton)_win.FindName("TabBtnSync");
            _tabBtnBackup = (RadioButton)_win.FindName("TabBtnBackup");
            _panelSync = (UIElement)_win.FindName("PanelSync");
            _panelBackup = (UIElement)_win.FindName("PanelBackup");

            // Bind Tab 1
            _txtLocalPath = (TextBlock)_win.FindName("TxtLocalPath");
            _txtStatConv = (TextBlock)_win.FindName("TxtStatConv");
            _txtStatBrain = (TextBlock)_win.FindName("TxtStatBrain");
            _txtStatDb = (TextBlock)_win.FindName("TxtStatDb");
            _btnOpenLocal = (Button)_win.FindName("BtnOpenLocal");

            _txtRelayPath = (TextBox)_win.FindName("TxtRelayPath");
            _btnBrowse = (Button)_win.FindName("BtnBrowse");
            _btnOpenRelay = (Button)_win.FindName("BtnOpenRelay");
            _txtRelayMeta = (TextBlock)_win.FindName("TxtRelayMeta");

            _chkIncludeDb = (CheckBox)_win.FindName("ChkIncludeDb");
            _rbMerge = (RadioButton)_win.FindName("RbMerge");
            _rbOverwrite = (RadioButton)_win.FindName("RbOverwrite");
            _btnExport = (Button)_win.FindName("BtnExport");
            _btnImport = (Button)_win.FindName("BtnImport");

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

            // Tab switching
            _tabBtnSync.Checked += delegate { SwitchTab(0); };
            _tabBtnBackup.Checked += delegate { SwitchTab(1); };
            _btnJumpLog.Click += delegate { _tabBtnBackup.IsChecked = true; };

            // Events
            _btnOpenLocal.Click += OnOpenLocal;
            _btnBrowse.Click += OnBrowseRelay;
            _btnOpenRelay.Click += OnOpenRelay;
            _txtRelayPath.LostFocus += delegate { SaveConfig(); RefreshRelayMeta(); };

            _chkIncludeDb.Checked += delegate { SaveConfig(); };
            _chkIncludeDb.Unchecked += delegate { SaveConfig(); };
            _rbMerge.Checked += delegate { SaveConfig(); };
            _rbOverwrite.Checked += delegate { SaveConfig(); };

            _btnExport.Click += OnExportClick;
            _btnImport.Click += OnImportClick;

            _btnRestore.Click += OnRestoreClick;
            _btnManualBackup.Click += OnManualBackupClick;
            _btnDeleteBackup.Click += OnDeleteBackupClick;
            _btnOpenBackups.Click += OnOpenBackupsClick;

            _btnCopyLog.Click += OnCopyLogClick;
            _btnClearLog.Click += OnClearLogClick;

            LoadConfig();
            RefreshLocalStatus();
            RefreshRelayMeta();
            RefreshBackupList();

            _statusTimer = new DispatcherTimer();
            _statusTimer.Interval = TimeSpan.FromSeconds(2);
            _statusTimer.Tick += delegate { if (!_isBusy) RefreshProcessIndicatorOnly(); };
            _statusTimer.Start();

            Log("工具已就绪，本机目录已自动锁定。");
            if (string.IsNullOrEmpty(_txtRelayPath.Text.Trim()))
            {
                Log("提示：首次使用请先点击【浏览...】选择中转站目录（OneDrive 或 U 盘目录）。");
            }
        }

        private void SwitchTab(int index)
        {
            if (_panelSync == null || _panelBackup == null) return;
            _panelSync.Visibility = (index == 0) ? Visibility.Visible : Visibility.Collapsed;
            _panelBackup.Visibility = (index == 1) ? Visibility.Visible : Visibility.Collapsed;
            if (index == 1)
            {
                _txtFullLog.ScrollToEnd();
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
            try
            {
                EnsureDir(_toolDataDir);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("RelayPath=" + _txtRelayPath.Text.Trim());
                sb.AppendLine("IncludeDb=" + (_chkIncludeDb.IsChecked == true ? "1" : "0"));
                sb.AppendLine("ImportMode=" + (_rbOverwrite.IsChecked == true ? "overwrite" : "merge"));
                File.WriteAllText(_configPath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        private bool IsAntigravityRunning(out List<string> matchedNames)
        {
            matchedNames = new List<string>();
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
                            if (!matchedNames.Contains(name))
                                matchedNames.Add(name);
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return matchedNames.Count > 0;
        }

        private void RefreshProcessIndicatorOnly()
        {
            List<string> names;
            bool running = IsAntigravityRunning(out names);
            if (running)
            {
                _txtProcStatus.Text = "● 客户端运行中 (" + string.Join(", ", names.ToArray()) + ")";
                _txtProcStatus.Foreground = BrushFromHex("#B91C1C");
                _bdProcPill.Background = BrushFromHex("#FEF2F2");
                _bdProcPill.BorderBrush = BrushFromHex("#FECACA");
            }
            else
            {
                _txtProcStatus.Text = "● 客户端已关闭 · 可安全操作";
                _txtProcStatus.Foreground = BrushFromHex("#047857");
                _bdProcPill.Background = BrushFromHex("#ECFDF5");
                _bdProcPill.BorderBrush = BrushFromHex("#A7F3D0");
            }
        }

        private void RefreshLocalStatus()
        {
            RefreshProcessIndicatorOnly();
            if (!Directory.Exists(_localAgyDir))
            {
                _txtStatConv.Text = "对话：未找到";
                _txtStatBrain.Text = "Brain：-";
                _txtStatDb.Text = "索引DB：-";
                return;
            }
            int convCount = CountConversations(_localAgyDir);
            int brainCount = CountDirectories(Path.Combine(_localAgyDir, "brain"));
            bool hasDb = File.Exists(Path.Combine(_localAgyDir, "conversation_summaries.db"));
            _txtStatConv.Text = string.Format("对话文件：{0} 个", convCount);
            _txtStatBrain.Text = string.Format("Brain 目录：{0} 个", brainCount);
            _txtStatDb.Text = string.Format("索引 DB：{0}", hasDb ? "存在" : "无");
        }

        private void RefreshRelayMeta()
        {
            string relay = _txtRelayPath.Text.Trim();
            if (string.IsNullOrEmpty(relay))
            {
                _txtRelayMeta.Text = "尚未选择中转站目录（首次请点击右侧【浏览...】选择）";
                return;
            }
            if (!Directory.Exists(relay))
            {
                _txtRelayMeta.Text = "目录当前不可访问或尚未创建：" + relay;
                return;
            }
            string metaFile = Path.Combine(relay, "sync_meta.txt");
            if (File.Exists(metaFile))
            {
                try
                {
                    string time = "";
                    string machine = "";
                    string count = "";
                    foreach (string line in File.ReadAllLines(metaFile, Encoding.UTF8))
                    {
                        if (line.StartsWith("ExportTime=")) time = line.Substring(11).Trim();
                        else if (line.StartsWith("Machine=")) machine = line.Substring(8).Trim();
                        else if (line.StartsWith("ConvCount=")) count = line.Substring(10).Trim();
                    }
                    _txtRelayMeta.Text = string.Format("最新导出：{0}    |    来源电脑：{1}    |    中转站含 {2} 个对话文件", time, machine, count);
                    return;
                }
                catch { }
            }
            int c = CountConversations(relay);
            _txtRelayMeta.Text = string.Format("中转站目录已就绪（当前含 {0} 个对话文件，尚无导出记录）", c);
        }

        private void RefreshBackupList()
        {
            _lstBackups.Items.Clear();
            EnsureDir(_backupsDir);
            List<BackupItem> list = new List<BackupItem>();
            foreach (string dir in Directory.GetDirectories(_backupsDir))
            {
                string name = Path.GetFileName(dir);
                BackupItem item = new BackupItem();
                item.FolderPath = dir;
                item.FolderName = name;
                item.DisplayTime = name;
                item.Reason = "自动备份";
                item.ConvCount = CountConversations(dir).ToString();
                item.HasDb = File.Exists(Path.Combine(dir, "conversation_summaries.db"));

                string meta = Path.Combine(dir, "backup_meta.txt");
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
                    if (Directory.Exists(Path.Combine(relay, sub))) { hasAny = true; break; }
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
            if (_isBusy) return;
            if (!EnsureClientClosed()) return;
            if (!Directory.Exists(_localAgyDir))
            {
                MessageBox.Show(_win, "未找到本机 Antigravity 目录：\n" + _localAgyDir, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            string relay;
            if (!ValidateRelayPath(out relay, false)) return;

            bool includeDb = (_chkIncludeDb.IsChecked == true);
            SetBusy(true);
            RunBackground(delegate {
                try
                {
                    Log("====== 开始导出到中转站 ======");
                    Log("目标：" + relay);
                    int copied = 0;
                    int skipped = 0;
                    foreach (string sub in _syncSubDirs)
                    {
                        string src = Path.Combine(_localAgyDir, sub);
                        string dst = Path.Combine(relay, sub);
                        if (!Directory.Exists(src)) continue;
                        CopyDirectoryRecursive(src, dst, false, ref copied, ref skipped);
                    }
                    if (includeDb)
                    {
                        CopyDbFiles(_localAgyDir, relay, ref copied);
                    }

                    int convCount = CountConversations(relay);
                    string meta = string.Format("ExportTime={0}\r\nMachine={1}\r\nConvCount={2}\r\n",
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), Environment.MachineName, convCount);
                    File.WriteAllText(Path.Combine(relay, "sync_meta.txt"), meta, Encoding.UTF8);

                    Log(string.Format("导出完成！复制/更新 {0} 个文件，跳过未变化 {1} 个文件。", copied, skipped));
                    InvokeUI(delegate {
                        RefreshRelayMeta();
                        MessageBox.Show(_win,
                            string.Format("导出完成！\n复制/更新文件：{0}\n跳过未变化：{1}\n中转站当前对话数：{2}\n\n若使用 OneDrive，请等待同步图标变为绿色对勾后再切换电脑。", copied, skipped, convCount),
                            "导出成功", MessageBoxButton.OK, MessageBoxImage.Information);
                    });
                }
                catch (Exception ex)
                {
                    Log("[错误] 导出失败：" + ex.Message);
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
            if (_isBusy) return;
            if (!EnsureClientClosed()) return;
            string relay;
            if (!ValidateRelayPath(out relay, true)) return;

            bool overwrite = (_rbOverwrite.IsChecked == true);
            bool includeDb = (_chkIncludeDb.IsChecked == true);
            string modeText = overwrite ? "完全覆盖（先备份本机，再以中转站为准覆盖）" : "增量合并（先备份本机，保留双方独有对话，同文件取最新）";

            MessageBoxResult confirm = MessageBox.Show(_win,
                "即将执行【从中转站导入本机】。\n模式：" + modeText + "\n\n工具会先自动创建本机备份点，导入后如有异常可随时在【备份回退与日志】页一键回退。\n是否继续？",
                "确认导入", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            SetBusy(true);
            RunBackground(delegate {
                try
                {
                    Log("====== 开始从中转站导入本机 ======");
                    string backupPath = CreateBackupSnapshot("before_import", "导入前自动备份");
                    Log("已创建导入前备份点：" + Path.GetFileName(backupPath));

                    EnsureDir(_localAgyDir);
                    int copied = 0;
                    int skipped = 0;

                    foreach (string sub in _syncSubDirs)
                    {
                        string src = Path.Combine(relay, sub);
                        string dst = Path.Combine(_localAgyDir, sub);
                        if (!Directory.Exists(src)) continue;
                        if (overwrite && Directory.Exists(dst))
                        {
                            ClearDirectory(dst);
                        }
                        CopyDirectoryRecursive(src, dst, overwrite, ref copied, ref skipped);
                    }

                    if (includeDb)
                    {
                        CopyDbFiles(relay, _localAgyDir, ref copied);
                    }

                    Log(string.Format("导入完成！更新 {0} 个文件，跳过 {1} 个文件。", copied, skipped));
                    InvokeUI(delegate {
                        RefreshBackupList();
                        RefreshLocalStatus();
                        MessageBox.Show(_win,
                            string.Format("导入完成！\n更新文件：{0}\n跳过文件：{1}\n\n导入前已自动创建备份点，若打开 Antigravity 发现任何异常，可切换到【备份回退与日志】页一键退回。", copied, skipped),
                            "导入成功", MessageBoxButton.OK, MessageBoxImage.Information);
                    });
                }
                catch (Exception ex)
                {
                    Log("[错误] 导入失败：" + ex.Message);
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
            if (_isBusy) return;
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
                    Log("手动备份完成：" + Path.GetFileName(backupPath));
                    InvokeUI(delegate {
                        RefreshBackupList();
                        MessageBox.Show(_win, "备份点创建成功！\n" + Path.GetFileName(backupPath), "备份完成", MessageBoxButton.OK, MessageBoxImage.Information);
                    });
                }
                catch (Exception ex)
                {
                    Log("[错误] 手动备份失败：" + ex.Message);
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
            if (_isBusy) return;
            if (!EnsureClientClosed()) return;
            BackupItem selected = _lstBackups.SelectedItem as BackupItem;
            if (selected == null)
            {
                MessageBox.Show(_win, "请先在列表中选中一个备份点。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            MessageBoxResult confirm = MessageBox.Show(_win,
                string.Format("确认将本机对话记录回退到以下备份点吗？\n\n时间：{0}\n类型：{1}\n对话数：{2}\n\n（回退前工具还会自动再保存一份【回退前自动备份】，防止误操作）",
                    selected.DisplayTime, selected.Reason, selected.ConvCount),
                "确认一键回退", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            SetBusy(true);
            RunBackground(delegate {
                try
                {
                    Log("====== 开始回退到备份点 ======");
                    Log("目标备份：" + selected.FolderName);
                    string safety = CreateBackupSnapshot("before_restore", "回退前自动备份");
                    Log("已创建安全备份：" + Path.GetFileName(safety));

                    EnsureDir(_localAgyDir);
                    int copied = 0;
                    int skipped = 0;
                    foreach (string sub in _syncSubDirs)
                    {
                        string src = Path.Combine(selected.FolderPath, sub);
                        string dst = Path.Combine(_localAgyDir, sub);
                        if (Directory.Exists(src))
                        {
                            if (Directory.Exists(dst)) ClearDirectory(dst);
                            CopyDirectoryRecursive(src, dst, true, ref copied, ref skipped);
                        }
                    }

                    if (File.Exists(Path.Combine(selected.FolderPath, "conversation_summaries.db")))
                    {
                        CopyDbFiles(selected.FolderPath, _localAgyDir, ref copied);
                    }

                    Log(string.Format("回退完成！已恢复 {0} 个文件。", copied));
                    InvokeUI(delegate {
                        RefreshBackupList();
                        RefreshLocalStatus();
                        MessageBox.Show(_win, "已成功回退到所选备份点！现在可以重新打开 Antigravity 查看。", "回退成功", MessageBoxButton.OK, MessageBoxImage.Information);
                    });
                }
                catch (Exception ex)
                {
                    Log("[错误] 回退失败：" + ex.Message);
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
            if (_isBusy) return;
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
                Directory.Delete(selected.FolderPath, true);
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
            string folder = Path.Combine(_backupsDir, stamp + "_" + tag);
            int idx = 1;
            while (Directory.Exists(folder))
            {
                folder = Path.Combine(_backupsDir, stamp + "_" + tag + "_" + idx);
                idx++;
            }
            Directory.CreateDirectory(folder);

            int copied = 0;
            int skipped = 0;
            foreach (string sub in _syncSubDirs)
            {
                string src = Path.Combine(_localAgyDir, sub);
                if (!Directory.Exists(src)) continue;
                CopyDirectoryRecursive(src, Path.Combine(folder, sub), true, ref copied, ref skipped);
            }
            bool hasDb = File.Exists(Path.Combine(_localAgyDir, "conversation_summaries.db"));
            if (hasDb)
            {
                CopyDbFiles(_localAgyDir, folder, ref copied);
            }

            int convCount = CountConversations(folder);
            string meta = string.Format("Time={0}\r\nReason={1}\r\nConvCount={2}\r\nHasDb={3}\r\n",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), reason, convCount, hasDb ? "1" : "0");
            File.WriteAllText(Path.Combine(folder, "backup_meta.txt"), meta, Encoding.UTF8);
            return folder;
        }

        private void CopyDbFiles(string srcDir, string dstDir, ref int copied)
        {
            EnsureDir(dstDir);
            foreach (string f in _dbFiles)
            {
                string src = Path.Combine(srcDir, f);
                string dst = Path.Combine(dstDir, f);
                if (File.Exists(src))
                {
                    File.Copy(src, dst, true);
                    copied++;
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

        private void CopyDirectoryRecursive(string srcDir, string dstDir, bool forceOverwrite, ref int copied, ref int skipped)
        {
            EnsureDir(dstDir);
            foreach (string file in Directory.GetFiles(srcDir))
            {
                string fileName = Path.GetFileName(file);
                string destFile = Path.Combine(dstDir, fileName);
                bool shouldCopy = true;
                if (!forceOverwrite && File.Exists(destFile))
                {
                    FileInfo fiSrc = new FileInfo(file);
                    FileInfo fiDst = new FileInfo(destFile);
                    if (fiSrc.LastWriteTimeUtc <= fiDst.LastWriteTimeUtc && fiSrc.Length == fiDst.Length)
                        shouldCopy = false;
                    else if (fiSrc.LastWriteTimeUtc < fiDst.LastWriteTimeUtc)
                        shouldCopy = false;
                }
                if (shouldCopy)
                {
                    File.Copy(file, destFile, true);
                    copied++;
                }
                else
                {
                    skipped++;
                }
            }
            foreach (string sub in Directory.GetDirectories(srcDir))
            {
                string name = Path.GetFileName(sub);
                CopyDirectoryRecursive(sub, Path.Combine(dstDir, name), forceOverwrite, ref copied, ref skipped);
            }
        }

        private void ClearDirectory(string dir)
        {
            foreach (string file in Directory.GetFiles(dir))
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
            }
            foreach (string sub in Directory.GetDirectories(dir))
            {
                ClearDirectory(sub);
                Directory.Delete(sub, false);
            }
        }

        private int CountConversations(string rootDir)
        {
            string convDir = Path.Combine(rootDir, "conversations");
            if (!Directory.Exists(convDir)) return 0;
            try { return Directory.GetFiles(convDir).Length; } catch { return 0; }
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
            _progressSync.IsIndeterminate = busy;
            _progressBackup.IsIndeterminate = busy;
            if (!busy)
            {
                _progressSync.Value = 0;
                _progressBackup.Value = 0;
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

        private void Log(string msg)
        {
            string line = string.Format("[{0}] {1}\r\n", DateTime.Now.ToString("HH:mm:ss"), msg);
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
        Width=""860"" Height=""760"" MinWidth=""780"" MinHeight=""700""
        WindowStartupLocation=""CenterScreen""
        Background=""#F3F5F8""
        FontFamily=""Microsoft YaHei UI, Segoe UI""
        TextOptions.TextFormattingMode=""Display""
        UseLayoutRounding=""True"">

    <Window.Resources>
        <Style x:Key=""CardStyle"" TargetType=""Border"">
            <Setter Property=""Background"" Value=""#FFFFFF""/>
            <Setter Property=""CornerRadius"" Value=""12""/>
            <Setter Property=""BorderBrush"" Value=""#E5E7EB""/>
            <Setter Property=""BorderThickness"" Value=""1""/>
            <Setter Property=""Padding"" Value=""20,16""/>
            <Setter Property=""Effect"">
                <Setter.Value>
                    <DropShadowEffect BlurRadius=""12"" ShadowDepth=""2"" Direction=""270"" Color=""#0F172A"" Opacity=""0.04""/>
                </Setter.Value>
            </Setter>
        </Style>

        <Style x:Key=""TabNavStyle"" TargetType=""RadioButton"">
            <Setter Property=""Cursor"" Value=""Hand""/>
            <Setter Property=""FontSize"" Value=""13.5""/>
            <Setter Property=""FontWeight"" Value=""SemiBold""/>
            <Setter Property=""Foreground"" Value=""#475569""/>
            <Setter Property=""Padding"" Value=""22,10""/>
            <Setter Property=""Margin"" Value=""0,0,6,0""/>
            <Setter Property=""Template"">
                <Setter.Value>
                    <ControlTemplate TargetType=""RadioButton"">
                        <Border x:Name=""bd"" Background=""#E2E8F0"" BorderBrush=""#CBD5E1"" BorderThickness=""1,1,1,0"" CornerRadius=""9,9,0,0"" Margin=""0,2,0,0"">
                            <Grid>
                                <Border x:Name=""topBar"" Height=""3"" VerticalAlignment=""Top"" Background=""Transparent"" CornerRadius=""9,9,0,0""/>
                                <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center"" Margin=""{TemplateBinding Padding}""/>
                            </Grid>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property=""IsMouseOver"" Value=""True"">
                                <Setter TargetName=""bd"" Property=""Background"" Value=""#EDF2F7""/>
                                <Setter Property=""Foreground"" Value=""#0F172A""/>
                            </Trigger>
                            <Trigger Property=""IsChecked"" Value=""True"">
                                <Setter TargetName=""bd"" Property=""Background"" Value=""#F3F5F8""/>
                                <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#CBD5E1""/>
                                <Setter TargetName=""bd"" Property=""Margin"" Value=""0,0,0,-1""/>
                                <Setter TargetName=""topBar"" Property=""Background"" Value=""#2563EB""/>
                                <Setter Property=""Foreground"" Value=""#1D4ED8""/>
                                <Setter Property=""FontWeight"" Value=""Bold""/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <Style x:Key=""ModernTextBox"" TargetType=""TextBox"">
            <Setter Property=""Height"" Value=""36""/>
            <Setter Property=""Padding"" Value=""12,0""/>
            <Setter Property=""VerticalContentAlignment"" Value=""Center""/>
            <Setter Property=""FontSize"" Value=""13""/>
            <Setter Property=""Foreground"" Value=""#111827""/>
            <Setter Property=""Background"" Value=""#FFFFFF""/>
            <Setter Property=""BorderBrush"" Value=""#D1D5DB""/>
            <Setter Property=""BorderThickness"" Value=""1""/>
            <Setter Property=""Template"">
                <Setter.Value>
                    <ControlTemplate TargetType=""TextBox"">
                        <Border x:Name=""bd"" Background=""{TemplateBinding Background}"" BorderBrush=""{TemplateBinding BorderBrush}"" BorderThickness=""{TemplateBinding BorderThickness}"" CornerRadius=""8"">
                            <ScrollViewer x:Name=""PART_ContentHost"" Margin=""2,0"" VerticalAlignment=""Center""/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property=""IsKeyboardFocused"" Value=""True"">
                                <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""#2563EB""/>
                                <Setter TargetName=""bd"" Property=""BorderThickness"" Value=""1.5""/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>

        <Style x:Key=""BaseBtn"" TargetType=""Button"">
            <Setter Property=""Height"" Value=""36""/>
            <Setter Property=""Padding"" Value=""16,0""/>
            <Setter Property=""FontSize"" Value=""13""/>
            <Setter Property=""Cursor"" Value=""Hand""/>
            <Setter Property=""BorderThickness"" Value=""1""/>
            <Setter Property=""Template"">
                <Setter.Value>
                    <ControlTemplate TargetType=""Button"">
                        <Border x:Name=""bd"" Background=""{TemplateBinding Background}"" BorderBrush=""{TemplateBinding BorderBrush}"" BorderThickness=""{TemplateBinding BorderThickness}"" CornerRadius=""8"" Padding=""{TemplateBinding Padding}"">
                            <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property=""IsMouseOver"" Value=""True"">
                                <Setter TargetName=""bd"" Property=""Opacity"" Value=""0.88""/>
                            </Trigger>
                            <Trigger Property=""IsPressed"" Value=""True"">
                                <Setter TargetName=""bd"" Property=""Opacity"" Value=""0.76""/>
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
            <Setter Property=""Background"" Value=""#F9FAFB""/>
            <Setter Property=""BorderBrush"" Value=""#D1D5DB""/>
            <Setter Property=""Foreground"" Value=""#1F2937""/>
        </Style>

        <Style x:Key=""LinkBtn"" TargetType=""Button"">
            <Setter Property=""Background"" Value=""Transparent""/>
            <Setter Property=""BorderThickness"" Value=""0""/>
            <Setter Property=""Foreground"" Value=""#2563EB""/>
            <Setter Property=""FontSize"" Value=""12.5""/>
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

        <Style x:Key=""PrimaryBlueBtn"" TargetType=""Button"" BasedOn=""{StaticResource BaseBtn}"">
            <Setter Property=""Height"" Value=""44""/>
            <Setter Property=""FontSize"" Value=""14""/>
            <Setter Property=""FontWeight"" Value=""SemiBold""/>
            <Setter Property=""Background"" Value=""#2563EB""/>
            <Setter Property=""BorderBrush"" Value=""#2563EB""/>
            <Setter Property=""Foreground"" Value=""#FFFFFF""/>
        </Style>

        <Style x:Key=""PrimaryGreenBtn"" TargetType=""Button"" BasedOn=""{StaticResource BaseBtn}"">
            <Setter Property=""Height"" Value=""44""/>
            <Setter Property=""FontSize"" Value=""14""/>
            <Setter Property=""FontWeight"" Value=""SemiBold""/>
            <Setter Property=""Background"" Value=""#059669""/>
            <Setter Property=""BorderBrush"" Value=""#059669""/>
            <Setter Property=""Foreground"" Value=""#FFFFFF""/>
        </Style>

        <Style x:Key=""DangerBtn"" TargetType=""Button"" BasedOn=""{StaticResource BaseBtn}"">
            <Setter Property=""FontWeight"" Value=""SemiBold""/>
            <Setter Property=""Background"" Value=""#DC2626""/>
            <Setter Property=""BorderBrush"" Value=""#DC2626""/>
            <Setter Property=""Foreground"" Value=""#FFFFFF""/>
        </Style>

        <Style x:Key=""BackupListItem"" TargetType=""ListBoxItem"">
            <Setter Property=""Padding"" Value=""12,9""/>
            <Setter Property=""FontSize"" Value=""13""/>
            <Setter Property=""Foreground"" Value=""#1E293B""/>
            <Setter Property=""Cursor"" Value=""Hand""/>
            <Setter Property=""Template"">
                <Setter.Value>
                    <ControlTemplate TargetType=""ListBoxItem"">
                        <Border x:Name=""bd"" Background=""Transparent"" CornerRadius=""6"" Padding=""{TemplateBinding Padding}"" Margin=""2,1"">
                            <ContentPresenter VerticalAlignment=""Center""/>
                        </Border>
                        <ControlTemplate.Triggers>
                            <Trigger Property=""IsMouseOver"" Value=""True"">
                                <Setter TargetName=""bd"" Property=""Background"" Value=""#F1F5F9""/>
                            </Trigger>
                            <Trigger Property=""IsSelected"" Value=""True"">
                                <Setter TargetName=""bd"" Property=""Background"" Value=""#EFF6FF""/>
                                <Setter Property=""Foreground"" Value=""#1D4ED8""/>
                                <Setter Property=""FontWeight"" Value=""SemiBold""/>
                            </Trigger>
                        </ControlTemplate.Triggers>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>
    </Window.Resources>

    <DockPanel LastChildFill=""True"">
        <!-- Top Header + Browser-style Tab Strip -->
        <StackPanel DockPanel.Dock=""Top"">
            <Border Background=""#FFFFFF"" Padding=""24,14,24,12"">
                <Grid>
                    <Grid.ColumnDefinitions>
                        <ColumnDefinition Width=""*""/>
                        <ColumnDefinition Width=""Auto""/>
                    </Grid.ColumnDefinitions>
                    <StackPanel Grid.Column=""0"" VerticalAlignment=""Center"">
                        <TextBlock Text=""Antigravity 对话记录中转工具"" FontSize=""19"" FontWeight=""Bold"" Foreground=""#0F172A""/>
                        <TextBlock Text=""支持 OneDrive、U 盘或任意中转目录 · 安全导出 / 导入 / 一键回退"" FontSize=""12"" Foreground=""#64748B"" Margin=""0,3,0,0""/>
                    </StackPanel>
                    <Border x:Name=""BdProcPill"" Grid.Column=""1"" VerticalAlignment=""Center"" Background=""#ECFDF5"" BorderBrush=""#A7F3D0"" BorderThickness=""1"" CornerRadius=""15"" Padding=""13,6"">
                        <TextBlock x:Name=""TxtProcStatus"" Text=""● 检测中..."" FontSize=""12.5"" FontWeight=""SemiBold"" Foreground=""#047857""/>
                    </Border>
                </Grid>
            </Border>
            <Border Background=""#EAEEF4"" BorderBrush=""#CBD5E1"" BorderThickness=""0,1,0,1"" Padding=""24,8,24,0"">
                <StackPanel Orientation=""Horizontal"">
                    <RadioButton x:Name=""TabBtnSync"" GroupName=""MainTabs"" Content=""同步中转"" IsChecked=""True"" Style=""{StaticResource TabNavStyle}""/>
                    <RadioButton x:Name=""TabBtnBackup"" GroupName=""MainTabs"" Content=""备份回退与日志 (0)"" Style=""{StaticResource TabNavStyle}""/>
                </StackPanel>
            </Border>
        </StackPanel>

        <!-- Main Body (Zero outer scrolling!) -->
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
                <Border Grid.Row=""0"" Style=""{StaticResource CardStyle}"">
                    <StackPanel>
                        <StackPanel Orientation=""Horizontal"" Margin=""0,0,0,10"">
                            <Border Width=""4"" Height=""16"" CornerRadius=""2"" Background=""#2563EB"" Margin=""0,0,9,0""/>
                            <TextBlock Text=""本机与中转站路径"" FontSize=""15"" FontWeight=""Bold"" Foreground=""#111827"" VerticalAlignment=""Center""/>
                            <TextBlock Text=""本机自动识别 · 中转站首次选择后自动记住"" FontSize=""12"" Foreground=""#6B7280"" VerticalAlignment=""Center"" Margin=""12,1,0,0""/>
                        </StackPanel>

                        <!-- Local row -->
                        <Grid Margin=""0,0,0,8"">
                            <Grid.ColumnDefinitions>
                                <ColumnDefinition Width=""78""/>
                                <ColumnDefinition Width=""*""/>
                                <ColumnDefinition Width=""Auto""/>
                            </Grid.ColumnDefinitions>
                            <TextBlock Grid.Column=""0"" Text=""本机目录"" FontSize=""13"" FontWeight=""SemiBold"" Foreground=""#334155"" VerticalAlignment=""Center""/>
                            <Border Grid.Column=""1"" Background=""#F8FAFC"" BorderBrush=""#E2E8F0"" BorderThickness=""1"" CornerRadius=""8"" Padding=""11,7"">
                                <TextBlock x:Name=""TxtLocalPath"" FontFamily=""Consolas, Microsoft YaHei UI"" FontSize=""12.5"" Foreground=""#334155"" TextTrimming=""CharacterEllipsis""/>
                            </Border>
                            <Button x:Name=""BtnOpenLocal"" Grid.Column=""2"" Content=""打开"" Style=""{StaticResource SecondaryBtn}"" Height=""34"" Margin=""8,0,0,0""/>
                        </Grid>

                        <!-- Local inline stats -->
                        <StackPanel Orientation=""Horizontal"" Margin=""78,0,0,12"">
                            <Border Background=""#EFF6FF"" CornerRadius=""6"" Padding=""10,4"" Margin=""0,0,8,0"">
                                <TextBlock x:Name=""TxtStatConv"" Text=""对话文件：-"" FontSize=""12"" FontWeight=""SemiBold"" Foreground=""#1D4ED8""/>
                            </Border>
                            <Border Background=""#F5F3FF"" CornerRadius=""6"" Padding=""10,4"" Margin=""0,0,8,0"">
                                <TextBlock x:Name=""TxtStatBrain"" Text=""Brain 目录：-"" FontSize=""12"" FontWeight=""SemiBold"" Foreground=""#6D28D9""/>
                            </Border>
                            <Border Background=""#ECFDF5"" CornerRadius=""6"" Padding=""10,4"">
                                <TextBlock x:Name=""TxtStatDb"" Text=""索引 DB：-"" FontSize=""12"" FontWeight=""SemiBold"" Foreground=""#047857""/>
                            </Border>
                        </StackPanel>

                        <Border Height=""1"" Background=""#F1F5F9"" Margin=""0,0,0,12""/>

                        <!-- Relay row -->
                        <Grid Margin=""0,0,0,8"">
                            <Grid.ColumnDefinitions>
                                <ColumnDefinition Width=""78""/>
                                <ColumnDefinition Width=""*""/>
                                <ColumnDefinition Width=""Auto""/>
                                <ColumnDefinition Width=""Auto""/>
                            </Grid.ColumnDefinitions>
                            <TextBlock Grid.Column=""0"" Text=""中转目录"" FontSize=""13"" FontWeight=""SemiBold"" Foreground=""#334155"" VerticalAlignment=""Center""/>
                            <TextBox x:Name=""TxtRelayPath"" Grid.Column=""1"" Style=""{StaticResource ModernTextBox}""/>
                            <Button x:Name=""BtnBrowse"" Grid.Column=""2"" Content=""浏览..."" Style=""{StaticResource SecondaryBtn}"" Margin=""8,0,0,0""/>
                            <Button x:Name=""BtnOpenRelay"" Grid.Column=""3"" Content=""打开"" Style=""{StaticResource SecondaryBtn}"" Margin=""8,0,0,0""/>
                        </Grid>

                        <Border Background=""#F8FAFC"" CornerRadius=""6"" Padding=""10,6"" Margin=""78,0,0,0"">
                            <TextBlock x:Name=""TxtRelayMeta"" Text=""检测中..."" FontSize=""12"" Foreground=""#475569"" TextTrimming=""CharacterEllipsis""/>
                        </Border>
                    </StackPanel>
                </Border>

                <!-- Card 2: Export / Import -->
                <Border Grid.Row=""2"" Style=""{StaticResource CardStyle}"">
                    <StackPanel>
                        <StackPanel Orientation=""Horizontal"" Margin=""0,0,0,12"">
                            <Border Width=""4"" Height=""16"" CornerRadius=""2"" Background=""#059669"" Margin=""0,0,9,0""/>
                            <TextBlock Text=""导出与导入"" FontSize=""15"" FontWeight=""Bold"" Foreground=""#111827"" VerticalAlignment=""Center""/>
                            <TextBlock Text=""请在关闭 Antigravity 客户端后执行"" FontSize=""12"" Foreground=""#6B7280"" VerticalAlignment=""Center"" Margin=""12,1,0,0""/>
                        </StackPanel>

                        <Border Background=""#F8FAFC"" CornerRadius=""8"" Padding=""14,10"" Margin=""0,0,0,14"">
                            <StackPanel>
                                <CheckBox x:Name=""ChkIncludeDb"" Content=""同时同步对话列表索引 (conversation__summaries.db)"" IsChecked=""True"" FontSize=""13"" Foreground=""#1E293B"" Margin=""0,0,0,8""/>
                                <StackPanel Orientation=""Horizontal"" Margin=""0,0,0,5"">
                                    <TextBlock Text=""导入策略："" FontSize=""13"" FontWeight=""SemiBold"" Foreground=""#334155"" VerticalAlignment=""Center"" Margin=""0,0,10,0""/>
                                    <RadioButton x:Name=""RbMerge"" GroupName=""ImportMode"" Content=""增量合并（推荐：保留双方独有对话，同文件按最新时间更新）"" IsChecked=""True"" FontSize=""13"" Foreground=""#1E293B"" VerticalAlignment=""Center""/>
                                </StackPanel>
                                <RadioButton x:Name=""RbOverwrite"" GroupName=""ImportMode"" Content=""完全覆盖（先自动备份本机，再以中转站内容为准覆盖本机）"" FontSize=""13"" Foreground=""#1E293B"" Margin=""75,0,0,0""/>
                            </StackPanel>
                        </Border>

                        <Grid>
                            <Grid.ColumnDefinitions>
                                <ColumnDefinition Width=""*""/>
                                <ColumnDefinition Width=""14""/>
                                <ColumnDefinition Width=""*""/>
                            </Grid.ColumnDefinitions>
                            <Button x:Name=""BtnExport"" Grid.Column=""0"" Content=""导出到中转站  (本机 → 中转站)"" Style=""{StaticResource PrimaryBlueBtn}""/>
                            <Button x:Name=""BtnImport"" Grid.Column=""2"" Content=""从中转站导入本机  (先自动备份 → 再导入)"" Style=""{StaticResource PrimaryGreenBtn}""/>
                        </Grid>
                    </StackPanel>
                </Border>

                <!-- Card 3: Lightweight Status Bar -->
                <Border Grid.Row=""4"" Style=""{StaticResource CardStyle}"" Padding=""20,12"">
                    <DockPanel LastChildFill=""True"">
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
                            <ProgressBar x:Name=""ProgressSync"" Grid.Column=""1"" Height=""6"" Margin=""16,0,16,0"" VerticalAlignment=""Center"" Foreground=""#2563EB"" Background=""#E2E8F0"" BorderThickness=""0""/>
                            <Button x:Name=""BtnJumpLog"" Grid.Column=""2"" Content=""查看详细日志 →"" Style=""{StaticResource LinkBtn}"" VerticalAlignment=""Center""/>
                        </Grid>
                        <TextBox x:Name=""TxtMiniLog"" IsReadOnly=""True"" TextWrapping=""Wrap"" VerticalScrollBarVisibility=""Auto""
                                 Padding=""10,6"" FontFamily=""Consolas, Microsoft YaHei UI"" FontSize=""12""
                                 Background=""#F8FAFC"" Foreground=""#475569"" BorderBrush=""#E2E8F0"" BorderThickness=""1""/>
                    </DockPanel>
                </Border>
            </Grid>

            <!-- TAB 2: Backup & Detailed Log Panel -->
            <Grid x:Name=""PanelBackup"" Visibility=""Collapsed"">
                <Grid.RowDefinitions>
                    <RowDefinition Height=""*""/>
                    <RowDefinition Height=""14""/>
                    <RowDefinition Height=""220""/>
                </Grid.RowDefinitions>

                <!-- Card 1: Backup Points List -->
                <Border Grid.Row=""0"" Style=""{StaticResource CardStyle}"">
                    <DockPanel LastChildFill=""True"">
                        <StackPanel DockPanel.Dock=""Top"" Orientation=""Horizontal"" Margin=""0,0,0,12"">
                            <Border Width=""4"" Height=""16"" CornerRadius=""2"" Background=""#DC2626"" Margin=""0,0,9,0""/>
                            <TextBlock Text=""本机备份点列表"" FontSize=""15"" FontWeight=""Bold"" Foreground=""#111827"" VerticalAlignment=""Center""/>
                            <TextBlock Text=""导入前自动创建快照；如导入后异常，选中任意备份点即可一键回退"" FontSize=""12"" Foreground=""#6B7280"" VerticalAlignment=""Center"" Margin=""12,1,0,0""/>
                        </StackPanel>

                        <DockPanel DockPanel.Dock=""Bottom"" LastChildFill=""False"" Margin=""0,12,0,0"">
                            <Button x:Name=""BtnRestore"" DockPanel.Dock=""Left"" Content=""一键回退到此备份点"" Style=""{StaticResource DangerBtn}"" Margin=""0,0,10,0""/>
                            <Button x:Name=""BtnManualBackup"" DockPanel.Dock=""Left"" Content=""手动创建备份"" Style=""{StaticResource SecondaryBtn}"" Margin=""0,0,10,0""/>
                            <Button x:Name=""BtnDeleteBackup"" DockPanel.Dock=""Left"" Content=""删除选中备份"" Style=""{StaticResource SecondaryBtn}""/>
                            <Button x:Name=""BtnOpenBackups"" DockPanel.Dock=""Right"" Content=""打开备份目录"" Style=""{StaticResource SecondaryBtn}""/>
                        </DockPanel>

                        <Grid>
                            <ListBox x:Name=""LstBackups"" ItemContainerStyle=""{StaticResource BackupListItem}""
                                     BorderBrush=""#E2E8F0"" BorderThickness=""1"" Background=""#FAFBFC"" Padding=""4""/>
                            <TextBlock x:Name=""TxtNoBackups"" Text=""暂无本机备份点（执行导入或点击【手动创建备份】后会显示在这里）""
                                       FontSize=""13"" Foreground=""#94A3B8"" HorizontalAlignment=""Center"" VerticalAlignment=""Center"" IsHitTestVisible=""False""/>
                        </Grid>
                    </DockPanel>
                </Border>

                <!-- Card 2: Detailed Log -->
                <Border Grid.Row=""2"" Style=""{StaticResource CardStyle}"" Padding=""20,14"">
                    <DockPanel LastChildFill=""True"">
                        <Grid DockPanel.Dock=""Top"" Margin=""0,0,0,8"">
                            <Grid.ColumnDefinitions>
                                <ColumnDefinition Width=""Auto""/>
                                <ColumnDefinition Width=""*""/>
                                <ColumnDefinition Width=""Auto""/>
                            </Grid.ColumnDefinitions>
                            <StackPanel Grid.Column=""0"" Orientation=""Horizontal"" VerticalAlignment=""Center"">
                                <Border Width=""4"" Height=""16"" CornerRadius=""2"" Background=""#64748B"" Margin=""0,0,9,0""/>
                                <TextBlock Text=""详细运行日志"" FontSize=""15"" FontWeight=""Bold"" Foreground=""#111827"" VerticalAlignment=""Center""/>
                            </StackPanel>
                            <ProgressBar x:Name=""ProgressBackup"" Grid.Column=""1"" Height=""6"" Margin=""16,0,16,0"" VerticalAlignment=""Center"" Foreground=""#2563EB"" Background=""#E2E8F0"" BorderThickness=""0""/>
                            <StackPanel Grid.Column=""2"" Orientation=""Horizontal"">
                                <Button x:Name=""BtnCopyLog"" Content=""复制日志"" Style=""{StaticResource SecondaryBtn}"" Height=""28"" Padding=""12,0"" FontSize=""12"" Margin=""0,0,6,0""/>
                                <Button x:Name=""BtnClearLog"" Content=""清空"" Style=""{StaticResource SecondaryBtn}"" Height=""28"" Padding=""12,0"" FontSize=""12""/>
                            </StackPanel>
                        </Grid>
                        <TextBox x:Name=""TxtFullLog"" IsReadOnly=""True"" TextWrapping=""Wrap"" VerticalScrollBarVisibility=""Auto""
                                 Padding=""10,8"" FontFamily=""Consolas, Microsoft YaHei UI"" FontSize=""12""
                                 Background=""#F8FAFC"" Foreground=""#334155"" BorderBrush=""#E2E8F0"" BorderThickness=""1""/>
                    </DockPanel>
                </Border>
            </Grid>

        </Grid>
    </DockPanel>
</Window>";

        [STAThread]
        static void Main()
        {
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
            new AppController(win);
            app.Run(win);
        }
    }
}
