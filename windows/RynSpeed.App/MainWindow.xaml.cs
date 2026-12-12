using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RynSpeed.AI;
using RynSpeed.Core;
using RynSpeed.Downloads;
using RynSpeed.Network;
using RynSpeed.VPN;

namespace RynSpeed.App;

public partial class MainWindow : Window
{
    private readonly ModuleEventBus _eventBus = new();
    private readonly RynDownloadEngine _downloadEngine;
    private readonly DownloadManager _downloads;
    private readonly ObservableCollection<DownloadRow> _rows = [];
    private readonly DispatcherTimer _uiTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly string _downloadDir;
    private string _lastClipboardUrl = string.Empty;
    private readonly VpnProfileStore _vpnStore = new();
    private readonly VpnConnectionController _vpn;
    private readonly RynNetworkOptimizer _networkOptimizer = new();
    private readonly AiAutoManager _aiAutoManager = new(initialEnabled: true);
    private LatencyReport? _lastLatency;

    public MainWindow()
    {
        InitializeComponent();
        Loc.Arabic = SettingsStore.LoadArabic();
        var dlDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads",
            "RYN-AI-Speed");
        Directory.CreateDirectory(dlDir);
        _downloadDir = dlDir;
        _downloadEngine = new RynDownloadEngine(_eventBus, dlDir);
        var storePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RYN-AI-Speed",
            "downloads.bin");
        _downloads = new DownloadManager(_downloadEngine, storePath);
        DownloadsGrid.ItemsSource = _rows;
        _vpn = new VpnConnectionController(_vpnStore, new WindowsWireGuardService());
        _vpn.Changed += () => Dispatcher.BeginInvoke(RefreshVpn);
        _vpn.RestoreIfUp();
        SpeedLimitCombo.SelectionChanged += SpeedLimitCombo_Changed;
        CategoryList.SelectionChanged += (_, _) => RefreshRows();
        Activated += Window_Activated;
        _uiTimer.Tick += (_, _) => RefreshRows();
        _uiTimer.Start();
        NavList.SelectionChanged += (_, _) =>
        {
            if (NavList.SelectedIndex >= 0) MainTabs.SelectedIndex = NavList.SelectedIndex;
        };
        AiChatList.Items.Add(Loc.T(
            "RYN AI: أهلاً بك! اكتب «افحص الإنترنت» أو «ليش التنزيل بطيء؟» للتشخيص المحلي الفوري.",
            "RYN AI: Welcome! Type \"check my internet\" or \"why is my download slow?\" for an instant local diagnosis."));
        ApplyLanguage();
    }

    private static readonly Dictionary<string, (string Ar, string En)> CategoryLabels = new()
    {
        ["ALL"] = ("📁 الكل", "📁 All"),
        ["ACTIVE"] = ("⬇ قيد التنزيل", "⬇ Active"),
        ["DONE"] = ("✅ مكتمل", "✅ Completed"),
        ["STOPPED"] = ("⏸ متوقف / فاشل", "⏸ Stopped / failed"),
        ["VIDEO"] = ("🎬 فيديو", "🎬 Video"),
        ["AUDIO"] = ("🎵 صوت", "🎵 Audio"),
        ["IMAGES"] = ("🖼 صور", "🖼 Images"),
        ["ARCHIVES"] = ("🗜 أرشيف", "🗜 Archives"),
        ["SOFTWARE"] = ("💿 برامج", "💿 Software"),
        ["DOCUMENTS"] = ("📄 مستندات", "📄 Documents"),
        ["OTHER"] = ("📦 أخرى", "📦 Other")
    };

    private void ApplyLanguage()
    {
        FlowDirection = Loc.Arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        NavHome.Content = Loc.T("⚡ الرئيسية", "⚡ Home");
        NavDownloads.Content = Loc.T("⬇ مدير التنزيلات", "⬇ Download Manager");
        NavNetwork.Content = Loc.T("📶 تحسين الإنترنت", "📶 Network Optimizer");
        NavVpn.Content = "🛡 VPN";
        NavChat.Content = Loc.T("✦ المساعد الذكي", "✦ Smart assistant");
        NavSettings.Content = Loc.T("⚙ الإعدادات", "⚙ Settings");

        HomeTagline.Text = Loc.T("تنزيل أسرع، اتصال أذكى، حماية أقوى", "Faster downloads, smarter connection, stronger protection");
        HomeMapCaption.Text = Loc.T("خريطة السيرفرات (لا توجد سيرفرات VPN بعد)", "Server map (no VPN servers yet)");
        AutoManagerToggle.Content = Loc.T("المدير التلقائي الذكي (AI Auto)", "Smart auto manager (AI Auto)");

        PauseButton.Content = Loc.T("⏸ إيقاف", "⏸ Pause");
        ResumeButton.Content = Loc.T("▶ استئناف", "▶ Resume");
        CancelButton.Content = Loc.T("⏹ إلغاء", "⏹ Cancel");
        RemoveButton.Content = Loc.T("🗑 حذف", "🗑 Remove");
        OpenFolderButton.Content = Loc.T("📂 فتح المجلد", "📂 Open folder");
        AddBtn.Content = Loc.T("＋ إضافة", "＋ Add");
        SpeedLabel.Text = Loc.T("حد السرعة:", "Speed limit:");
        if (SpeedLimitCombo.Items[0] is ComboBoxItem noLimit) noLimit.Content = Loc.T("بدون حد", "No limit");

        foreach (var item in CategoryList.Items.OfType<ListBoxItem>())
        {
            if (item.Tag is string tag && CategoryLabels.TryGetValue(tag, out var label))
                item.Content = Loc.Arabic ? label.Ar : label.En;
        }

        string[] headers = Loc.Arabic
            ? ["الاسم", "الحجم", "التقدم", "السرعة", "المتبقي", "الحالة"]
            : ["Name", "Size", "Progress", "Speed", "Remaining", "Status"];
        for (var i = 0; i < headers.Length && i < DownloadsGrid.Columns.Count; i++)
            DownloadsGrid.Columns[i].Header = headers[i];

        VpnQuickBtn.Content = Loc.T("⚡ اتصال سريع (تلقائي)", "⚡ Quick Connect (auto)");
        VpnConnectBtn.Content = Loc.T("اتصال بالمحدد", "Connect selected");
        VpnDisconnectBtn.Content = Loc.T("قطع الاتصال", "Disconnect");
        VpnImportBtn.Content = Loc.T("＋ إضافة (.conf / .zip)", "＋ Add (.conf / .zip)");
        VpnDeleteBtn.Content = Loc.T("🗑 حذف المحدد", "🗑 Delete selected");
        VpnHelpText.Text = Loc.T(
            "يتطلب تثبيت «WireGuard for Windows» (wireguard.com/install) وموافقة المسؤول (UAC) عند كل اتصال. حمّل ملفات .conf من مزوّد VPN أو أنشئ سيرفراتك بسكربت scripts/vpn-server، وسمِّ كل ملف بكود الدولة (nl-ams-01.conf). قاطع الاتصال مفعّل تلقائياً عندما يكون AllowedIPs = 0.0.0.0/0, ::/0.",
            "Requires «WireGuard for Windows» (wireguard.com/install) and administrator approval (UAC) on every connect. Get .conf files from a VPN provider or build your own servers with scripts/vpn-server, and name each file with its country code (nl-ams-01.conf). The kill switch is on automatically when AllowedIPs = 0.0.0.0/0, ::/0.");
        RefreshVpn();
        SettingsTitle.Text = Loc.T("الإعدادات", "Settings");
        SettingsLanguageLabel.Text = Loc.T("اللغة", "Language");
        SettingsAbout.Text = Loc.T("RYN-AI-Speed • نسخة Windows", "RYN-AI-Speed • Windows edition");
        RefreshRows();
    }

    private string VpnFailureText() => _vpn.FailureCode switch
    {
        "NOT_INSTALLED" => Loc.T("«WireGuard for Windows» غير مثبّت. ثبّته من wireguard.com/install ثم أعد المحاولة.", "«WireGuard for Windows» is not installed. Install it from wireguard.com/install and try again."),
        "ADMIN_DENIED" => Loc.T("تم رفض صلاحية المسؤول (UAC).", "Administrator permission (UAC) was denied."),
        "NO_PROFILE_FILE" => Loc.T("ملف السيرفر غير موجود.", "The server file is missing."),
        "TEST_FAILED" => Loc.T("النفق اشتغل لكن اختبار الاتصال فشل (السيرفر لا يرد).", "The tunnel started but the connection test failed (the server does not answer)."),
        "NO_SERVERS" => Loc.T("أضف سيرفرات WireGuard أولاً.", "Add WireGuard servers first."),
        "" => string.Empty,
        _ => Loc.T("تعذّر الاتصال: ", "Connection failed: ") + _vpn.FailureDetail
    };

    private void RefreshVpn()
    {
        var profiles = _vpnStore.List();
        var selectedId = (VpnServersList.SelectedItem as VpnServerRow)?.Info.Id;
        var rows = profiles
            .OrderBy(p => CountryCatalog.Name(p.CountryCode, true), StringComparer.Ordinal)
            .Select(p => new VpnServerRow(p))
            .ToList();
        VpnServersList.ItemsSource = rows;
        VpnServersList.SelectedItem = rows.FirstOrDefault(r => r.Info.Id == selectedId);

        var busy = _vpn.Phase == VpnPhase.Connecting;
        var connected = _vpn.Phase == VpnPhase.Connected;
        VpnQuickBtn.IsEnabled = !busy && !connected;
        VpnConnectBtn.IsEnabled = !busy;
        VpnDisconnectBtn.IsEnabled = connected;

        VpnWarnText.Text = string.Empty;
        switch (_vpn.Phase)
        {
            case VpnPhase.Connected:
                VpnTitleText.Text = Loc.T("محمي", "Protected");
                VpnTitleText.Foreground = (System.Windows.Media.Brush)FindResource("RynEmeraldBrush");
                var exitName = _vpn.ExitCountry is { } exit ? CountryCatalog.Name(exit, Loc.Arabic) : "—";
                VpnSubText.Text = $"{_vpn.Current?.Name ?? "VPN"}  •  IP: {_vpn.Ip ?? "—"}  •  {Loc.T("الخروج من", "Exit")}: {exitName}  •  {_vpn.LatencyMs} ms";
                if (_vpn.IpUnchanged)
                    VpnWarnText.Text = Loc.T("عنوان IP لم يتغيّر، تحقق من AllowedIPs في ملف السيرفر.", "The IP did not change, check AllowedIPs in the server file.");
                break;
            case VpnPhase.Connecting:
                VpnTitleText.Text = Loc.T("جاري الاتصال...", "Connecting...");
                VpnTitleText.Foreground = System.Windows.Media.Brushes.Orange;
                VpnSubText.Text = _vpn.Current?.Name ?? string.Empty;
                break;
            case VpnPhase.Failed:
                VpnTitleText.Text = Loc.T("فشل الاتصال", "Connection failed");
                VpnTitleText.Foreground = System.Windows.Media.Brushes.IndianRed;
                VpnSubText.Text = VpnFailureText();
                break;
            default:
                VpnTitleText.Text = Loc.T("غير محمي", "Not protected");
                VpnTitleText.Foreground = System.Windows.Media.Brushes.IndianRed;
                VpnSubText.Text = Loc.T("اتصالك مكشوف. أضف سيرفرات ثم اضغط اتصال سريع.", "Your connection is exposed. Add servers, then press Quick Connect.");
                break;
        }
        if (!string.IsNullOrEmpty(_vpn.FailureCode) && _vpn.Phase != VpnPhase.Failed)
            VpnMessageText.Text = VpnFailureText();

        var markers = new List<(string Code, bool Active)>();
        foreach (var code in profiles.Select(p => p.CountryCode).Distinct())
            markers.Add((code, connected && _vpn.Current?.CountryCode == code));
        HomeMap.Markers = markers;
    }

    private static bool EnsureWireGuardInstalled(out string message)
    {
        if (WindowsWireGuardService.FindWireGuardExe() is not null)
        {
            message = string.Empty;
            return true;
        }
        message = Loc.T("«WireGuard for Windows» غير مثبّت. فتحت لك صفحة التحميل الرسمية.", "«WireGuard for Windows» is not installed. I opened the official download page.");
        Process.Start(new ProcessStartInfo("https://www.wireguard.com/install/") { UseShellExecute = true });
        return false;
    }

    private async void VpnQuickBtn_Click(object sender, RoutedEventArgs e)
    {
        VpnMessageText.Text = string.Empty;
        if (!EnsureWireGuardInstalled(out var message))
        {
            VpnMessageText.Text = message;
            return;
        }
        await _vpn.ConnectAutoAsync(_vpnStore.List(), CancellationToken.None);
    }

    private async void VpnConnectBtn_Click(object sender, RoutedEventArgs e)
    {
        VpnMessageText.Text = string.Empty;
        if (VpnServersList.SelectedItem is not VpnServerRow row)
        {
            VpnMessageText.Text = Loc.T("اختر سيرفراً من القائمة أولاً.", "Select a server from the list first.");
            return;
        }
        if (!EnsureWireGuardInstalled(out var message))
        {
            VpnMessageText.Text = message;
            return;
        }
        await _vpn.ConnectAsync(row.Info, CancellationToken.None);
    }

    private async void VpnDisconnectBtn_Click(object sender, RoutedEventArgs e)
    {
        VpnMessageText.Text = string.Empty;
        await _vpn.DisconnectAsync(CancellationToken.None);
    }

    private void VpnDeleteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (VpnServersList.SelectedItem is VpnServerRow row)
        {
            _vpnStore.Delete(row.Info.Id);
            RefreshVpn();
        }
    }

    private void VpnImportBtn_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Filter = "WireGuard (*.conf;*.zip)|*.conf;*.zip|All files|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;

        var imported = 0;
        var errors = new List<string>();
        foreach (var path in dialog.FileNames)
        {
            try
            {
                foreach (var (name, text) in ReadVpnFiles(path))
                {
                    try
                    {
                        _vpnStore.Import(name, text);
                        imported++;
                    }
                    catch (ArgumentException ex)
                    {
                        errors.Add($"{name}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            {
                errors.Add(ex.Message);
            }
        }

        RefreshVpn();
        VpnMessageText.Text = errors.Count == 0
            ? Loc.T($"تمت إضافة {imported} سيرفر", $"{imported} server(s) added")
            : Loc.T($"تمت إضافة {imported} وفشل {errors.Count}: {errors[0]}", $"{imported} added, {errors.Count} failed: {errors[0]}");
    }

    private static List<(string Name, string Text)> ReadVpnFiles(string path)
    {
        const int maxBytes = 20_000;
        var result = new List<(string, string)>();
        if (!path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            if (new FileInfo(path).Length > maxBytes) throw new ArgumentException("الملف كبير جداً ليكون إعداد WireGuard");
            result.Add((Path.GetFileName(path), File.ReadAllText(path)));
            return result;
        }

        using var zip = ZipFile.OpenRead(path);
        foreach (var entry in zip.Entries.Take(200))
        {
            if (!entry.FullName.EndsWith(".conf", StringComparison.OrdinalIgnoreCase) || entry.Length > maxBytes) continue;
            using var reader = new StreamReader(entry.Open());
            result.Add((Path.GetFileName(entry.FullName), reader.ReadToEnd()));
        }
        if (result.Count == 0) throw new ArgumentException("لا يوجد ملف .conf داخل الـzip");
        return result;
    }

    private void LangBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string code })
        {
            Loc.Arabic = code == "ar";
            SettingsStore.Save(Loc.Arabic);
            ApplyLanguage();
        }
    }

    private void AutoManagerToggle_Changed(object sender, RoutedEventArgs e)
    {
        var enabled = AutoManagerToggle.IsChecked == true;
        _aiAutoManager.SetMasterEnabled(enabled);
        if (StatusBannerText is not null)
        {
            StatusBannerText.Text = enabled
                ? Loc.T("المدير التلقائي الذكي مفعّل", "Smart auto manager enabled")
                : Loc.T("تم إيقاف المدير التلقائي الذكي فوراً (Master Switch OFF)", "Smart auto manager stopped immediately (master switch OFF)");
        }
    }

    private void AddBtn_Click(object sender, RoutedEventArgs e) => AddFromBox();

    private void DownloadUrlBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter) AddFromBox();
    }

    private void AddFromBox()
    {
        var url = DownloadUrlBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(url) || url == "https://") return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            StatusBannerText.Text = Loc.T("الرابط غير صالح (يجب أن يبدأ بـ http أو https)", "Invalid link (must start with http or https)");
            return;
        }

        _downloads.Add(url, speedLimitBps: 0L);
        DownloadUrlBox.Text = "https://";
        StatusBannerText.Text = Loc.T("تمت إضافة التنزيل", "Download added");
        RefreshRows();
    }

    private DownloadRow? SelectedRow() => DownloadsGrid.SelectedItem as DownloadRow;

    private void PauseBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow() is { } row) _downloads.Pause(row.Id);
    }

    private void ResumeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow() is { } row) _downloads.Resume(row.Id);
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow() is { } row) _downloads.Cancel(row.Id);
    }

    private void RemoveBtn_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedRow() is not { } row) return;
        var deleteFile = false;
        if (row.RawStatus == "COMPLETED")
        {
            var answer = MessageBox.Show(
                Loc.T("حذف الملف من القرص أيضاً؟\n(نعم = احذف الملف، لا = احذفه من القائمة فقط)", "Delete the file from disk too?\n(Yes = delete the file, No = remove from the list only)"),
                Loc.T("حذف", "Delete"),
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) return;
            deleteFile = answer == MessageBoxResult.Yes;
        }
        _downloads.Remove(row.Id, deleteFile);
        RefreshRows();
    }

    private void OpenFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var path = SelectedRow()?.FinalPath;
        if (!string.IsNullOrEmpty(path) && File.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        else
            Process.Start(new ProcessStartInfo(_downloadDir) { UseShellExecute = true });
    }

    private void SpeedLimitCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        long[] limits = [0L, 512L * 1024L, 1024L * 1024L, 5L * 1024L * 1024L, 10L * 1024L * 1024L];
        var index = SpeedLimitCombo.SelectedIndex;
        _downloads.SetGlobalSpeedLimit(index >= 0 && index < limits.Length ? limits[index] : 0L);
    }

    private void Window_Activated(object? sender, EventArgs e)
    {
        // IDM-style: pick up a copied link automatically.
        try
        {
            if (!Clipboard.ContainsText()) return;
            var text = Clipboard.GetText().Trim();
            var boxIsEmpty = string.IsNullOrEmpty(DownloadUrlBox.Text) || DownloadUrlBox.Text == "https://";
            if (boxIsEmpty && text != _lastClipboardUrl && !text.Contains(' ', StringComparison.Ordinal) &&
                (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            {
                _lastClipboardUrl = text;
                DownloadUrlBox.Text = text;
                StatusBannerText.Text = Loc.T("تم التقاط رابط من الحافظة. اضغط إضافة", "Link picked up from the clipboard. Press Add");
            }
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // the clipboard is briefly locked by another app; try again on the next activation
        }
    }

    private static bool Passes(string filter, DownloadJob job) => filter switch
    {
        "ALL" => true,
        "ACTIVE" => job.Status is "DOWNLOADING" or "QUEUED",
        "DONE" => job.Status == "COMPLETED",
        "STOPPED" => job.Status is "PAUSED" or "FAILED" or "CANCELED",
        _ => job.Category == filter
    };

    private void RefreshRows()
    {
        var jobs = _downloads.Snapshot();
        var filter = (CategoryList.SelectedItem as ListBoxItem)?.Tag as string ?? "ALL";
        var visible = jobs.Where(j => Passes(filter, j)).ToList();

        for (var i = _rows.Count - 1; i >= 0; i--)
        {
            var id = _rows[i].Id;
            if (!visible.Any(j => j.Id == id)) _rows.RemoveAt(i);
        }

        foreach (var job in visible)
        {
            var row = _rows.FirstOrDefault(r => r.Id == job.Id);
            if (row is null)
            {
                row = new DownloadRow(job.Id);
                _rows.Insert(0, row);
            }
            row.Update(job);
        }

        var active = jobs.Count(j => j.Status is "DOWNLOADING" or "QUEUED");
        var done = jobs.Count(j => j.Status == "COMPLETED");
        var totalSpeed = _rows.Sum(r => r.SpeedBps);
        DownloadsStatusText.Text = jobs.Count == 0
            ? Loc.T("لا توجد تنزيلات بعد. الصق رابطاً واضغط إضافة.", "No downloads yet. Paste a link and press Add.")
            : Loc.Arabic
                ? $"{active} قيد التنزيل  •  {done} مكتمل  •  السرعة الكلية: {Fmt.Bytes(totalSpeed)}/s"
                : $"{active} downloading  •  {done} completed  •  Total speed: {Fmt.Bytes(totalSpeed)}/s";

        HomeStatDownloads.Text = Loc.T($"{jobs.Count} تنزيل", $"{jobs.Count} downloads");
        HomeStatPing.Text = _lastLatency is { } latency
            ? $"Ping {latency.AvgPingMs:F0} ms • {latency.PacketLossPct:F0}%"
            : Loc.T("لا يوجد فحص بعد", "No network test yet");
        HomeStatVpn.Text = _vpn.Phase == VpnPhase.Connected
            ? Loc.T("VPN: محمي", "VPN: protected")
            : Loc.T("VPN: غير متصل", "VPN: not connected");
    }

    private async void RunNetTestBtn_Click(object sender, RoutedEventArgs e)
    {
        RunNetTestBtn.IsEnabled = false;
        NetworkReportBox.Text = "جاري تشغيل قياسات TCP Ping و Jitter ومقارنة خوادم DNS فعلياً...";
        try
        {
            var sb = new StringBuilder();
            var pingRes = await RynNetworkOptimizer.MeasureTcpLatencyAsync("1.1.1.1", 443, 5);
            if (pingRes.IsSuccess && pingRes.Value is not null)
            {
                _lastLatency = pingRes.Value;
                sb.AppendLine($"الهدف: {pingRes.Value.Host}:{pingRes.Value.Port}");
                sb.AppendLine($"متوسط Ping: {pingRes.Value.AvgPingMs:F1} ms");
                sb.AppendLine($"تذبذب Jitter: {pingRes.Value.JitterMs:F1} ms");
                sb.AppendLine($"فقدان الحزم: {pingRes.Value.PacketLossPct:F1}%");
                sb.AppendLine();
            }

            var dnsRes = await _networkOptimizer.BenchmarkDnsResolversAsync();
            if (dnsRes.IsSuccess && dnsRes.Value is not null)
            {
                sb.AppendLine("مقارنة خوادم DNS الموثّقة (الأسرع أولاً):");
                foreach (var d in dnsRes.Value)
                {
                    var ms = d.Reachable && d.AvgLatencyMs.HasValue ? $"{d.AvgLatencyMs.Value:F1} ms" : "غير متاح";
                    sb.AppendLine($"- {d.Name} ({d.ResolverIp}): {ms}");
                }
            }
            NetworkReportBox.Text = sb.ToString();
        }
        finally
        {
            RunNetTestBtn.IsEnabled = true;
        }
    }

    private void AiSendBtn_Click(object sender, RoutedEventArgs e)
    {
        var q = AiInputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(q)) return;

        AiChatList.Items.Add($"أنت: {q}");
        var diag = LocalAiRulesEngine.DiagnoseNetworkOffline(
            _lastLatency?.AvgPingMs,
            _lastLatency?.JitterMs,
            _lastLatency?.PacketLossPct ?? 0.0);
        AiChatList.Items.Add($"RYN AI: {diag.TitleAr} — التوصية: {diag.RecommendedConnections} اتصالات تنزيل. ({diag.SuggestedAction})");
        AiInputBox.Clear();
    }

    protected override void OnClosed(EventArgs e)
    {
        _uiTimer.Stop();
        _vpn.Dispose();
        _downloads.Dispose(); // pauses running downloads and writes their final checkpoint
        _downloadEngine.Dispose();
        _networkOptimizer.Dispose();
        base.OnClosed(e);
    }
}
