using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace Peyk;

/// <summary>
/// Tek pencere: üstte aktarım ağı seçimi, solda gönderim, sağda alım, altta günlük.
/// Pencere açık olduğu sürece bilgisayar alıcıdır; gönderim aynı pencereden başlatılır.
/// </summary>
sealed class MainForm : Form
{
    static readonly string AutoFind = Lang.T("(Otomatik bul)", "(Find automatically)");

    readonly AppOptions _options;
    readonly ReceiverHost _host;
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 300 };
    readonly System.Windows.Forms.Timer _networkDebounce = new() { Interval = 1500 };
    readonly StringBuilder _logText = new();
    readonly RateMeter _sendMeter = new(), _recvMeter = new();

    readonly ComboBox _network = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly Button _refresh = MakeButton(Lang.T("Yenile", "Refresh"));
    readonly Button _switch = MakeButton(Lang.T("Şimdi bu ağa geç", "Switch to this network now"));
    // Dil seçimi: genişlik %100 ölçek içindir; üst kenar boşluğu ağ kutusuyla aynı, böylece ikisi aynı hizada durur.
    readonly ComboBox _language = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 95, Margin = new Padding(3, 5, 0, 3) };
    readonly Label _hint = new() { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 2, 3, 0) };
    readonly CheckBox _returnAfter = new()
    {
        Text = Lang.T("Gönderim bitince önceki Wi-Fi ağına dön", "Return to the previous Wi-Fi network when done"), AutoSize = true, Margin = new Padding(3, 0, 3, 0),
    };

    readonly ListView _items = new() { View = View.Details, FullRowSelect = true, HideSelection = false, Dock = DockStyle.Fill, AllowDrop = true };
    readonly Label _dropHint = new()
    {
        Text = Lang.T("Dosya ve klasörleri buraya sürükle\nya da aşağıdaki düğmelerle ekle", "Drag files and folders here\nor add them with the buttons below"),
        AutoSize = true, ForeColor = SystemColors.GrayText, BackColor = SystemColors.Window, TextAlign = ContentAlignment.MiddleCenter, AllowDrop = true,
    };
    readonly Button _addFiles = MakeButton(Lang.T("Dosya ekle...", "Add files...")), _addFolder = MakeButton(Lang.T("Klasör ekle...", "Add folders...")),
        _remove = MakeButton(Lang.T("Kaldır", "Remove")), _clear = MakeButton(Lang.T("Temizle", "Clear"));
    readonly ComboBox _receiver = new() { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill };
    readonly Button _find = MakeButton(Lang.T("Ara", "Find"));
    readonly Button _send = MakeButton(Lang.T("Gönder", "Send")), _cancel = MakeButton(Lang.T("Durdur", "Stop")), _speed = MakeButton(Lang.T("Hız testi", "Speed test"));
    readonly ProgressBar _sendBar = new() { Maximum = 1000, Height = 16, Dock = DockStyle.Fill, Margin = new Padding(3, 8, 3, 3) };

    // Durum yazılarının yüksekliği sabit piksel değil, yazının kendisinden gelir: ekran ölçeği ya da Windows'un
    // "metin boyutu" ayarı büyük olan bilgisayarlarda sabit yükseklik ikinci satırı kırpıyordu.
    readonly Label _sendStatus = new() { AutoSize = true, Dock = DockStyle.Fill };

    readonly Label _recvState = new() { AutoSize = true, Font = new Font(DefaultFont, FontStyle.Bold) };
    readonly Label _recvCode = new() { AutoSize = true, Font = new Font(DefaultFont.FontFamily, DefaultFont.SizeInPoints * 2f, FontStyle.Bold), Margin = new Padding(3, 0, 3, 6) };
    readonly TextBox _recvRoot = new() { ReadOnly = true, Dock = DockStyle.Fill };
    readonly Button _changeRoot = MakeButton(Lang.T("Değiştir...", "Change...")), _openRoot = MakeButton(Lang.T("Klasörü aç", "Open folder"));
    readonly ProgressBar _recvBar = new() { Maximum = 1000, Height = 16, Dock = DockStyle.Fill, Margin = new Padding(3, 8, 3, 3) };
    readonly Label _recvStatus = new() { AutoSize = true, Dock = DockStyle.Fill };

    readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = SystemColors.Window };

    // Panellerin iç düzeni: gönderimde 0. satır (liste), alımda son satır (boşluk) esner; diğerleri içeriği kadardır.
    readonly TableLayoutPanel _sendTable = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6 };
    readonly TableLayoutPanel _recvTable = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 9 };

    static readonly Color ProblemColor = Color.FromArgb(170, 40, 30);

    bool _busy, _loadingNetworks, _closing, _fitting, _fitQueued, _showcaseApplied;
    CancellationTokenSource? _cts;

    /// <summary>Süren gönderimin sayaçları; yalnızca aktarım çalışırken doludur.</summary>
    Stats? _sendStats;

    /// <summary>Durum yazılarının dolgu satırları eklenmemiş hali (otomatik sınama günlüğü için).</summary>
    string _sendText = "", _recvText = "";

    /// <summary>Süren alımlar, başlama sırasıyla. Ekranda <see cref="_recvSession"/> gösterilir.</summary>
    readonly List<Session> _recvActive = [];
    Session? _recvSession;

    /// <summary>Uygulamanın Wi-Fi'ı geçirdiği ve henüz geri almadığı ağ; ayarlara da yazılır ki kapanıp açılınca unutulmasın.</summary>
    Switched? _stay;

    public int ExitCode { get; private set; }

    public MainForm(AppOptions options)
    {
        _options = options;
        // Sürüm başlıkta görünür: iki bilgisayarda aynı sürümün çalıştığı bir bakışta anlaşılsın.
        Text = $"Peyk {typeof(MainForm).Assembly.GetName().Version?.ToString(2)} - {(options.Showcase ? Lang.T("MASAUSTU", "DESKTOP") : Environment.MachineName)}";
        if (AppIcon.Load() is { } icon) Icon = icon;
        // Aşağıdaki piksel değerleri %100 ölçek (96 dpi) içindir. Windows Forms bunları ekranın ölçeğine çevirir,
        // ama yalnızca çevirme anında var olan denetimleri: düzen askıya alınmazsa çevirme pencere daha boşken
        // yapılır ve %125-%150 ölçekli ekranlarda yazılar büyürken pencere ve kutular küçük kalır.
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f / options.AutoScale, 96f / options.AutoScale);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1040, 700);
        MinimumSize = new Size(900, 620);
        StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true;

        BuildUi();
        SetSendStatus(Lang.T("Hazır.", "Ready."));
        SetRecvStatus(Lang.T("Henüz bir şey alınmadı.", "Nothing received yet."));
        ResumeLayout(false);
        PerformLayout();

        _host = new ReceiverHost(options.AutoRoot ?? Config.Get("klasor") ?? Config.DefaultRoot, Config.ReceiverCode(), options.Port);
        _host.SessionStarted += s => Ui(() => OnSessionStarted(s));
        _host.SessionEnded += s => Ui(() => OnSessionEnded(s));
        _host.BadCodeAttempt += remote => Log(Lang.T($"Yanlış kod denemesi: {remote}", $"Wrong code attempt: {remote}"));

        _stay = Switched.Parse(Config.Get("donus"));
        _returnAfter.Checked = Config.Get("geriDon") != "0";
        _returnAfter.CheckedChanged += (_, _) => Config.Set("geriDon", _returnAfter.Checked ? "1" : "0");

        foreach (Control target in new Control[] { this, _items, _dropHint })
        {
            target.DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
            target.DragDrop += (_, e) => AddPaths(e.Data?.GetData(DataFormats.FileDrop) as string[] ?? []);
        }

        _timer.Tick += (_, _) => UpdateProgress();
        _networkDebounce.Tick += async (_, _) =>
        {
            _networkDebounce.Stop();
            if (!_busy) await RefreshNetworksAsync();
        };
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        Shown += OnShown;
        FormClosing += OnFormClosing;
    }

    // ---------------------------------------------------------------- arayüz kurulumu

    static Button MakeButton(string text) => new()
    {
        Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(10, 3, 10, 3), Margin = new Padding(3, 3, 5, 3),
    };

    void BuildUi()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(12) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 170));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(root);

        // Üst şerit: aktarım ağı
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 5, RowCount = 2, Margin = new Padding(0, 0, 0, 8) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(new Label { Text = Lang.T("Aktarım ağı:", "Transfer network:"), AutoSize = true, Anchor = AnchorStyles.Left, Font = new Font(DefaultFont, FontStyle.Bold) }, 0, 0);
        _network.Margin = new Padding(3, 5, 8, 3);
        header.Controls.Add(_network, 1, 0);
        header.Controls.Add(_refresh, 2, 0);
        header.Controls.Add(_switch, 3, 0);
        // Dil adları çevrilmez: her biri kendi dilinde yazılır. İlk seçim olay bağlanmadan önce yapılır ki bildirim göstermesin.
        _language.Items.AddRange(["Türkçe", "English"]);
        _language.SelectedIndex = Lang.English ? 1 : 0;
        header.Controls.Add(_language, 4, 0);
        header.Controls.Add(_hint, 1, 1);
        header.Controls.Add(_returnAfter, 2, 1);
        header.SetColumnSpan(_returnAfter, 3);
        root.Controls.Add(header, 0, 0);

        var main = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        main.Controls.Add(BuildSendPanel(), 0, 0);
        main.Controls.Add(BuildReceivePanel(), 1, 0);
        root.Controls.Add(main, 0, 1);

        var logBox = new GroupBox { Text = Lang.T("Günlük", "Log"), Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 8), Margin = new Padding(0, 8, 0, 0) };
        logBox.Controls.Add(_log);
        root.Controls.Add(logBox, 0, 2);

        _network.SelectedIndexChanged += (_, _) =>
        {
            if (_loadingNetworks) return;
            Config.Set("ag", SelectedNetworkKey);
            UpdateNetworkHint();
        };
        _refresh.Click += async (_, _) => await RefreshNetworksAsync();
        _switch.Click += async (_, _) => await ToggleStayAsync();

        // Dil çalışırken değiştirilmez: seçim ayara yazılır ve sonraki açılışta geçerli olur. Bildirim yeni seçilen dilde gösterilir.
        int languageIndex = _language.SelectedIndex;
        _language.SelectedIndexChanged += (_, _) =>
        {
            if (_language.SelectedIndex == languageIndex) return; // aynı satır yeniden seçildi
            languageIndex = _language.SelectedIndex;
            bool english = languageIndex == 1;
            Config.Set("dil", english ? "en" : "tr");
            MessageBox.Show(this,
                english ? "The language change takes effect after you close and reopen Peyk." : "Dil değişikliği Peyk'i kapatıp yeniden açınca geçerli olur.",
                "Peyk", MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
    }

    Control BuildSendPanel()
    {
        var box = new GroupBox { Text = Lang.T("Gönder", "Send"), Dock = DockStyle.Fill, Padding = new Padding(10, 6, 10, 10), Margin = new Padding(0, 0, 6, 0) };
        var table = _sendTable;
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 0; i < 5; i++) table.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _items.Columns.Add(Lang.T("Ad", "Name"), 230);
        _items.Columns.Add(Lang.T("Tür", "Type"), 70);
        _items.Columns.Add(Lang.T("Konum", "Location"), 300);
        // İpucu listenin kendi içinde durur; böylece her zaman listenin üstünde çizilir.
        _items.Controls.Add(_dropHint);
        _items.Resize += (_, _) => PlaceDropHint();
        table.Controls.Add(_items, 0, 0);

        var itemButtons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 2, 0, 6) };
        itemButtons.Controls.AddRange([_addFiles, _addFolder, _remove, _clear]);
        table.Controls.Add(itemButtons, 0, 1);

        var receiverRow = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0) };
        receiverRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        receiverRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        receiverRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        receiverRow.Controls.Add(new Label { Text = Lang.T("Alıcı:", "Receiver:"), AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        _receiver.Margin = new Padding(3, 5, 8, 3);
        _receiver.Items.Add(AutoFind);
        _receiver.SelectedIndex = 0;
        receiverRow.Controls.Add(_receiver, 1, 0);
        receiverRow.Controls.Add(_find, 2, 0);
        table.Controls.Add(receiverRow, 0, 2);

        _send.Font = new Font(DefaultFont.FontFamily, DefaultFont.SizeInPoints + 0.75f, FontStyle.Bold);
        _send.MinimumSize = new Size(150, 38);
        _cancel.MinimumSize = _speed.MinimumSize = new Size(0, 38);
        _cancel.Enabled = false;
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 8, 0, 0) };
        actions.Controls.AddRange([_send, _cancel, _speed]);
        table.Controls.Add(actions, 0, 3);
        table.Controls.Add(_sendBar, 0, 4);
        table.Controls.Add(_sendStatus, 0, 5);
        box.Controls.Add(table);

        _addFiles.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Multiselect = true, Title = Lang.T("Gönderilecek dosyaları seç", "Choose files to send"), CheckFileExists = true };
            if (dialog.ShowDialog(this) == DialogResult.OK) AddPaths(dialog.FileNames);
        };
        _addFolder.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog
            {
                Multiselect = true, Description = Lang.T("Gönderilecek klasörleri seç", "Choose folders to send"), UseDescriptionForTitle = true,
            };
            if (dialog.ShowDialog(this) == DialogResult.OK) AddPaths(dialog.SelectedPaths);
        };
        _remove.Click += (_, _) => RemoveSelected();
        _clear.Click += (_, _) =>
        {
            _items.Items.Clear();
            ItemsChanged();
        };
        _items.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete) RemoveSelected();
        };
        _find.Click += async (_, _) => await FindReceiversAsync();
        _send.Click += async (_, _) => await SendFlowAsync(speedTest: false);
        _speed.Click += async (_, _) => await SendFlowAsync(speedTest: true);
        _cancel.Click += (_, _) =>
        {
            if (_cts is not { IsCancellationRequested: false } cts) return;
            cts.Cancel();
            _cancel.Enabled = false;
            _sendStats = null; // sayaç satırı "Durduruluyor"un üstüne yazmasın; son durumu gönderim akışı yazar
            SetSendStatus(Lang.T("Durduruluyor...", "Stopping..."));
        };
        return box;
    }

    Control BuildReceivePanel()
    {
        var box = new GroupBox { Text = Lang.T("Al", "Receive"), Dock = DockStyle.Fill, Padding = new Padding(10, 6, 10, 10), Margin = new Padding(6, 0, 0, 0) };
        var table = _recvTable;
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 8; i++) table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        table.Controls.Add(_recvState, 0, 0);
        table.Controls.Add(new Label
        {
            Text = Lang.T("Gönderen bilgisayar bu kodu bir kez sorar:", "The sending computer asks for this code once:"),
            AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(3, 8, 3, 0),
        }, 0, 1);
        table.Controls.Add(_recvCode, 0, 2);
        table.Controls.Add(new Label { Text = Lang.T("Gelenlerin yazıldığı klasör:", "Incoming files are saved to:"), AutoSize = true, Margin = new Padding(3, 4, 3, 2) }, 0, 3);
        table.Controls.Add(_recvRoot, 0, 4);
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, 2, 0, 0) };
        buttons.Controls.AddRange([_changeRoot, _openRoot]);
        table.Controls.Add(buttons, 0, 5);
        table.Controls.Add(_recvBar, 0, 6);
        table.Controls.Add(_recvStatus, 0, 7);
        box.Controls.Add(table);

        _changeRoot.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = Lang.T("Gelen dosyaların yazılacağı klasör", "Folder for incoming files"), UseDescriptionForTitle = true, SelectedPath = _host.Root,
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            _host.Root = dialog.SelectedPath;
            Config.Set("klasor", _host.Root);
            _recvRoot.Text = _host.Root;
            Log(Lang.T($"Kayıt klasörü: {_host.Root} (sonraki alımdan itibaren).", $"Save folder: {_host.Root} (from the next transfer on)."));
        };
        _openRoot.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(_host.Root);
                Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { _host.Root } })?.Dispose();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                Log(Lang.T("Klasör açılamadı: ", "Could not open the folder: ") + ex.Message);
            }
        };
        return box;
    }

    void PlaceDropHint()
    {
        var area = _items.ClientSize;
        _dropHint.Location = new Point((area.Width - _dropHint.Width) / 2, (area.Height - _dropHint.Height) / 2 + 10);
        if (_items.Columns.Count == 3)
            _items.Columns[2].Width = Math.Max(120, _items.ClientSize.Width - _items.Columns[0].Width - _items.Columns[1].Width - 4);
    }

    // ---------------------------------------------------------------- açılış ve kapanış

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        FitToContent();
        CenterToScreen();
        ActiveControl = _send;

        // Sonradan bir yazı uzar (alt satıra kayar) ya da üst şerit büyüyüp panelleri daraltırsa pencere yine içeriğe göre uzar.
        // Boyut olayı düzen hesabının ortasında gelir; pencere o an büyütülürse sonuç uygulanmaz, bu yüzden iş ertelenir.
        foreach (Control watched in new Control[] { _sendStatus, _recvStatus, _sendTable, _recvTable })
        {
            watched.SizeChanged += (_, _) =>
            {
                if (_fitQueued || IsDisposed || !IsHandleCreated) return;
                _fitQueued = true;
                BeginInvoke(() =>
                {
                    _fitQueued = false;
                    FitToContent();
                });
            };
        }
    }

    /// <summary>Durum yazısı, panelinin alt kenarından ne kadar taşıyor (piksel).</summary>
    static int Overflow(TableLayoutPanel table, Control last) => Math.Max(0, last.Bottom + last.Margin.Bottom - table.ClientSize.Height);

    /// <summary>
    /// Paneller içeriklerine sığmıyorsa pencereyi ekranın izin verdiği kadar uzatır. Ekran ölçeğinde düzen de birlikte
    /// büyüdüğü için buna gerek kalmaz; bu, yazının düzenden bağımsız büyüdüğü durum içindir (Windows'un
    /// Erişilebilirlik > Metin boyutu ayarı). Pencere yalnızca uzatılır, kısaltılmaz.
    /// </summary>
    void FitToContent()
    {
        if (_fitting || WindowState != FormWindowState.Normal) return;
        _fitting = true;
        try
        {
            PerformLayout();
            int listShortfall = Math.Max(0, _items.Font.Height * 6 - _items.Height); // listede en az birkaç satır görünsün
            int shortfall = Math.Max(Overflow(_sendTable, _sendStatus) + listShortfall, Overflow(_recvTable, _recvStatus));
            int height = Math.Min(Height + shortfall, Screen.FromControl(this).WorkingArea.Height);
            if (shortfall <= 0 || height <= Height) return;
            MinimumSize = new Size(MinimumSize.Width, height);
            Height = height;
        }
        finally
        {
            _fitting = false;
        }
    }

    async void OnShown(object? sender, EventArgs e)
    {
        _recvRoot.Text = _options.Showcase ? Lang.T(@"C:\Users\kullanici\Downloads\Peyk\", @"C:\Users\user\Downloads\Peyk\") : _host.Root;
        _recvCode.Text = _options.Showcase ? "482 915" : Config.DisplayCode(_host.Code);
        try
        {
            _host.Start(_options.BindLoopback ? IPAddress.Loopback : IPAddress.Any);
            _recvState.Text = Lang.T("Alıcı açık - bu pencere açıkken dosya alabilirsin", "Receiver is on - this computer can receive while this window is open");
            _recvState.ForeColor = Color.FromArgb(0, 110, 50);
            if (!_host.Discoverable)
                Log(Lang.T(
                    "Not: otomatik bulunma kapalı (UDP portu kullanımda); gönderen bu bilgisayarın adresini elle yazmalı.",
                    "Note: automatic discovery is off (UDP port in use); the sender has to type this computer's address by hand."));
        }
        catch (SocketException)
        {
            _recvState.Text = Lang.T("Alıcı kapalı", "Receiver is off");
            _recvState.ForeColor = Color.FromArgb(170, 40, 30);
            Log(Lang.T(
                $"Alıcı başlatılamadı: {_host.Port} numaralı port kullanımda. Başka bir Peyk ya da konsol alıcısı açık olabilir; onu kapatıp bu pencereyi yeniden aç. Gönderim yine çalışır.",
                $"Could not start the receiver: port {_host.Port} is in use. Another Peyk or console receiver may be open; close it and reopen this window. Sending still works."));
        }

        Log(Program.HostedByDotnet
            ? Lang.T("Hızlı kip: uygulama .NET üzerinden çalışıyor.", "Fast mode: the app is running on .NET.")
            : Lang.T(
                "Not: hızlı kip kapalı (yanında 'hizli' klasörü ya da bilgisayarda .NET 10 Desktop Runtime yok). Çok dosyalı ALIMLAR daha yavaş olabilir; gönderim etkilenmez.",
                "Note: fast mode is off (no 'hizli' folder next to the app, or no .NET 10 Desktop Runtime on this computer). RECEIVING many files may be slower; sending is not affected."));
        if (_stay != null)
            Log(Lang.T(
                $"Wi-Fi daha önce bu uygulama tarafından '{_stay.Profile}' ağına alınmıştı. Önceki ağa dönmek için üstteki düğmeyi kullan.",
                $"This app moved Wi-Fi to the '{_stay.Profile}' network earlier. Use the button at the top to return to the previous network."));

        AddPaths(_options.DroppedPaths);
        _timer.Start();
        await RefreshNetworksAsync();
        if (_options.Showcase) ApplyShowcase();
        if (_options.Automated) await RunAutomationAsync();
    }

    /// <summary>
    /// --oto-vitrin: tanıtım görüntüsü için bu bilgisayara ait bilgilerin (ağ adları, adresler) yerine örnek değerler
    /// koyar ve pencereyi kullanım anındaki gibi doldurur. Hiçbir ayar yazılmaz, hiçbir şey gönderilmez.
    /// </summary>
    void ApplyShowcase()
    {
        _showcaseApplied = true;
        var cable = IPAddress.Parse("192.168.50.10");
        string home = Lang.T("Ev", "Home"), router = Lang.T("Aktarım modemi", "Transfer router");
        NetOption[] options =
        [
            new(Networks.Auto, Lang.T("Otomatik  ·  bağlı ağların en hızlısı", "Automatic  ·  fastest connected network"), true, null, 0, default, null),
            new("eth:ornek", $"{Lang.T("Kablo", "Wired")}  ·  Ethernet  ·  {cable}  ·  1000 Mbps", true, cable, 1000, default, null),
            new("wifi:" + home, $"Wi-Fi  ·  {home}  ·  192.168.1.24  ·  1201 Mbps", true, IPAddress.Parse("192.168.1.24"), 1201, default, home),
            new("wifi:" + router, $"Wi-Fi  ·  {router}  ·  {Lang.T("bağlı değil, gerektiğinde geçilir", "not connected, switched to when needed")}", false, null, 0, default, router),
        ];
        _loadingNetworks = true; // seçim değişikliği ayarlara yazılmasın
        _network.Items.Clear();
        _network.Items.AddRange(options);
        _network.SelectedIndex = options.Length - 1;
        _loadingNetworks = false;
        UpdateNetworkHint();

        string folder = Lang.T("Klasör", "Folder");
        (string Name, string Kind, string Where)[] rows =
        [
            (Lang.T("Fotoğraflar 2024", "Photos 2024"), folder, Lang.T(@"D:\Arşiv", @"D:\Archive")),
            (Lang.T("Proje dosyaları", "Project files"), folder, Lang.T(@"D:\İşler", @"D:\Work")),
            (Lang.T("yedek.zip", "backup.zip"), Lang.T("Dosya", "File"), Lang.T(@"C:\Users\kullanici\Desktop", @"C:\Users\user\Desktop")),
        ];
        _items.Items.Clear();
        foreach (var (name, kind, where) in rows)
            _items.Items.Add(new ListViewItem([name, kind, where]) { Tag = Path.Combine(where, name) });
        ItemsChanged();

        var laptop = new Found(Lang.T("DIZUSTU", "LAPTOP"), IPAddress.Parse("192.168.50.21"), TargetPort, "Ethernet", cable, 1000);
        _receiver.Items.Add(laptop);
        _receiver.SelectedItem = laptop;
        ActiveControl = _send;
    }

    void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_closing) return;
        if (_busy && !_options.Automated)
        {
            if (MessageBox.Show(this, Lang.T("Bir işlem sürüyor. Yine de kapatılsın mı?", "Something is still running. Close anyway?"),
                    "Peyk", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }
        _cts?.Cancel();

        if (_stay is { PreviousProfile: not null } stay && !_options.Automated)
        {
            var answer = MessageBox.Show(this,
                Lang.T(
                    $"Wi-Fi şu an '{stay.Profile}' ağında. Kapatmadan önce '{stay.PreviousProfile}' ağına dönülsün mü?",
                    $"Wi-Fi is on the '{stay.Profile}' network right now. Return to the '{stay.PreviousProfile}' network before closing?"),
                "Peyk", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Cancel)
            {
                e.Cancel = true;
                return;
            }
            if (answer == DialogResult.Yes)
            {
                Cursor = Cursors.WaitCursor;
                try
                {
                    Networks.Restore(stay, _ => { }, CancellationToken.None);
                    SetStay(null);
                }
                catch (IOException ex)
                {
                    MessageBox.Show(this, Lang.T("Önceki ağa dönülemedi: ", "Could not return to the previous network: ") + ex.Message,
                        "Peyk", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        _closing = true;
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        _timer.Stop();
        _host.Dispose();
    }

    void OnNetworkAddressChanged(object? sender, EventArgs e) => Ui(() =>
    {
        _networkDebounce.Stop();
        _networkDebounce.Start();
    });

    // ---------------------------------------------------------------- ağ seçimi

    string SelectedNetworkKey => (_network.SelectedItem as NetOption)?.Key ?? Networks.Auto;

    async Task RefreshNetworksAsync()
    {
        if (_showcaseApplied) return; // tanıtım kipinde örnek ağ listesi yerinde kalır
        List<NetOption> options;
        try
        {
            options = await Task.Run(Networks.List);
        }
        catch (Exception ex) when (ex is NetworkInformationException or IOException)
        {
            Log(Lang.T("Ağlar okunamadı: ", "Could not read the networks: ") + ex.Message);
            return;
        }
        if (IsDisposed) return;

        string wanted = Config.Get("ag") ?? Networks.Auto;
        if (options.All(o => o.Key != wanted))
        {
            // Kayıtlı seçim şu an yok (kablo çıkmış ya da Wi-Fi profili silinmiş); seçimi kaybetmeden göster.
            bool wifi = wanted.StartsWith("wifi:", StringComparison.Ordinal);
            string label = wifi
                ? $"Wi-Fi  ·  {wanted[5..]}  ·  {Lang.T("bu bilgisayarda kayıtlı değil", "not saved on this computer")}"
                : Lang.T("Kablo  ·  seçili ağ şu an bağlı değil", "Wired  ·  the selected network is not connected right now");
            options.Add(new NetOption(wanted, label, false, null, 0, default, wifi ? wanted[5..] : null));
        }

        _loadingNetworks = true;
        _network.BeginUpdate();
        _network.Items.Clear();
        foreach (var option in options) _network.Items.Add(option);
        _network.SelectedIndex = options.FindIndex(o => o.Key == wanted);
        _network.EndUpdate();
        _loadingNetworks = false;
        UpdateNetworkHint();
    }

    void UpdateNetworkHint()
    {
        var option = _network.SelectedItem as NetOption;
        if (_stay != null)
        {
            _switch.Text = _stay.PreviousProfile != null
                ? Lang.T($"Önceki ağa dön ({_stay.PreviousProfile})", $"Back to previous network ({_stay.PreviousProfile})")
                : Lang.T("Geçişi unut", "Forget the switch");
            _switch.Enabled = !_busy;
            _hint.Text = Lang.T(
                $"Wi-Fi bu uygulama tarafından '{_stay.Profile}' ağına alındı; sen geri alana kadar orada kalır.",
                $"This app moved Wi-Fi to the '{_stay.Profile}' network; it stays there until you switch back.");
            return;
        }

        _switch.Text = Lang.T("Şimdi bu ağa geç", "Switch to this network now");
        bool switchable = option is { IsWifi: true, Connected: false };
        _switch.Enabled = switchable && !_busy;
        _hint.Text = option == null || option.Key == Networks.Auto
            ? Lang.T("Gönderim, alıcının bulunduğu en hızlı ağdan yapılır.", "Sending uses the fastest network the receiver is on.")
            : switchable
                ? Lang.T(
                    "Bu ağa bağlı değilsin. Gönderirken kendiliğinden geçilir; alıcı olarak beklemek için şimdi geç.",
                    "Not connected to this network. Sending switches to it automatically; switch now to receive.")
                : Lang.T(
                    "Gönderim bu ağ üzerinden yapılır. Alıcı olarak bu bilgisayar bağlı olduğu her ağdan kabul eder.",
                    "Sending uses this network. Receiving works on every network this computer is on.");
    }

    void SetStay(Switched? stay)
    {
        _stay = stay;
        Config.Set("donus", stay?.Serialize());
    }

    /// <summary>"Şimdi bu ağa geç" / "Önceki ağa dön": Wi-Fi'ı kullanıcı isteğiyle geçirir ve orada bırakır.</summary>
    async Task ToggleStayAsync()
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            if (_stay is { } stay)
            {
                await Task.Run(() => Networks.Restore(stay, Log, CancellationToken.None));
                SetStay(null);
            }
            else
            {
                string key = SelectedNetworkKey;
                var (_, switched) = await Task.Run(() => Networks.Ensure(key, Log, CancellationToken.None));
                if (switched != null) SetStay(switched);
            }
        }
        catch (IOException ex)
        {
            Log(Lang.T("Hata: ", "Error: ") + ex.Message);
        }
        finally
        {
            SetBusy(false);
            await RefreshNetworksAsync();
        }
    }

    // ---------------------------------------------------------------- gönderilecekler listesi

    void AddPaths(IEnumerable<string> paths)
    {
        var existing = _items.Items.Cast<ListViewItem>().Select(i => (string)i.Tag!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in paths)
        {
            string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
            bool isDirectory = Directory.Exists(path);
            if (!isDirectory && !File.Exists(path)) continue;
            if (!existing.Add(path)) continue;
            string name = Path.GetFileName(path) is { Length: > 0 } n ? n : path;
            _items.Items.Add(new ListViewItem([name, isDirectory ? Lang.T("Klasör", "Folder") : Lang.T("Dosya", "File"), Path.GetDirectoryName(path) ?? ""]) { Tag = path });
        }
        ItemsChanged();
    }

    void RemoveSelected()
    {
        foreach (ListViewItem item in _items.SelectedItems.Cast<ListViewItem>().ToList()) _items.Items.Remove(item);
        ItemsChanged();
    }

    void ItemsChanged() => _dropHint.Visible = _items.Items.Count == 0;

    // ---------------------------------------------------------------- alıcı bulma

    int TargetPort => _options.Port;

    async Task FindReceiversAsync()
    {
        if (_busy) return;
        var option = _network.SelectedItem as NetOption;
        if (option is { Connected: false })
        {
            Log(Lang.T(
                "Seçili ağa bağlı değilsin; arama için önce 'Şimdi bu ağa geç' de ya da doğrudan Gönder'e bas.",
                "You are not connected to the selected network; to search, first click 'Switch to this network now', or just click Send."));
            return;
        }
        SetBusy(true);
        try
        {
            IPAddress? local = option?.Address;
            var found = await Task.Run(() => Discovery.Find(TargetPort, local));
            ShowReceivers(found);
            string names = string.Join(", ", found.Select(f => f.Name + " " + f.Address));
            Log(found.Count == 0
                ? Lang.T("Alıcı bulunamadı. Karşı bilgisayarda Peyk açık ve aynı ağda mı?", "No receiver found. Is Peyk open on the other computer, and on the same network?")
                : Lang.T($"{found.Count} alıcı bulundu: {names}", $"Receivers found ({found.Count}): {names}"));
        }
        finally
        {
            SetBusy(false);
        }
    }

    void ShowReceivers(List<Found> found)
    {
        _receiver.BeginUpdate();
        _receiver.Items.Clear();
        _receiver.Items.Add(AutoFind);
        foreach (var f in found) _receiver.Items.Add(f);
        _receiver.SelectedIndex = found.Count == 1 ? 1 : 0;
        _receiver.EndUpdate();
    }

    /// <summary>Alıcıyı belirler: listeden seçilen, elle yazılan adres ya da ağda arama.</summary>
    async Task<Found?> ResolveReceiverAsync(Found? picked, string typed, IPAddress? local, CancellationToken ct)
    {
        if (picked != null)
        {
            // Listedeki adres eskimiş olabilir: alıcı o ağdan ayrılmış ya da adresi değişmiş olabilir.
            // Bu yüzden listedeki satır "o adlı bilgisayar" sayılır ve güncel adresi yeniden sorulur.
            var fresh = await FindByNameAsync(picked.Name, local, ct);
            if (fresh != null)
            {
                if (!fresh.Address.Equals(picked.Address))
                {
                    Log(Lang.T(
                        $"{picked.Name} artık {fresh.Address} adresinde (listedeki {picked.Address} geçersiz); yeni adres kullanılıyor.",
                        $"{picked.Name} is now at {fresh.Address} (the listed {picked.Address} is out of date); using the new address."));
                    int index = _receiver.Items.IndexOf(picked);
                    if (index >= 0)
                    {
                        _receiver.Items[index] = fresh;
                        _receiver.SelectedIndex = index;
                    }
                }
                return fresh;
            }
            if (local == null || picked.LocalAddress.Equals(local)) return picked; // yanıt gelmedi; eldeki adres denenir
        }
        if (picked == null && typed.Length > 0 && typed != AutoFind)
        {
            if (!IPEndPoint.TryParse(typed, out var endPoint))
            {
                Log(Lang.T($"'{typed}' geçerli bir adres değil. Örnek: 192.168.1.25", $"'{typed}' is not a valid address. Example: 192.168.1.25"));
                return null;
            }
            return new Found(endPoint.Address.ToString(), endPoint.Address, endPoint.Port == 0 ? TargetPort : endPoint.Port, "", local ?? IPAddress.Any, 0);
        }

        Log(Lang.T("Alıcı aranıyor...", "Looking for the receiver..."));
        List<Found> found = [];
        for (int attempt = 0; attempt < 6 && found.Count == 0; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            found = await Task.Run(() => Discovery.Find(TargetPort, local), ct);
        }
        ShowReceivers(found);
        if (found.Count == 0)
        {
            Log(Lang.T(
                "Alıcı bulunamadı. Karşı bilgisayarda Peyk açık ve aynı ağda mı? Adresini 'Alıcı' kutusuna elle de yazabilirsin.",
                "No receiver found. Is Peyk open on the other computer, and on the same network? You can also type its address into the 'Receiver' box."));
            return null;
        }
        if (found.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1) return found[0];

        using var dialog = new ChooseDialog(found);
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.Selected : null;
    }

    /// <summary>Adı bilinen alıcının şu anki en iyi adresi; yanıt vermezse null.</summary>
    async Task<Found?> FindByNameAsync(string name, IPAddress? local, CancellationToken ct)
    {
        var found = await Task.Run(() => Discovery.Find(TargetPort, local, untilName: name), ct);
        return found.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    // ---------------------------------------------------------------- gönderim

    /// <summary>
    /// Gönderimin ya da hız testinin tamamı: seçili ağa geç (gerekirse), alıcıyı bul, kodu al, aktar, önceki ağa dön.
    /// </summary>
    async Task<bool> SendFlowAsync(bool speedTest)
    {
        if (_busy) return false;
        var paths = _items.Items.Cast<ListViewItem>().Select(i => (string)i.Tag!).ToList();
        if (!speedTest && paths.Count == 0)
        {
            Log(Lang.T(
                "Önce gönderilecek dosya ya da klasör ekle; pencereye sürükleyebilirsin.",
                "First add files or folders to send; you can drag them onto the window."));
            return false;
        }

        // Yalnızca 127.0.0.1 üzerinde çalışan otomatik sınamada kayıtlı ağ seçimi kullanılmaz: o ağın adresinden kendine bağlanılamaz.
        string networkKey = _options.BindLoopback ? Networks.Auto : SelectedNetworkKey;
        var picked = _receiver.SelectedItem as Found;
        string typed = _receiver.Text.Trim();

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        SetBusy(true);
        ShowSendIdle(Lang.T("Hazırlanıyor...", "Preparing..."));
        Switched? switched = null;
        try
        {
            var (local, justSwitched) = await Task.Run(() => Networks.Ensure(networkKey, Log, ct), ct);
            if (justSwitched != null)
            {
                switched = justSwitched;
                SetStay(justSwitched); // çökme ya da kapanma olursa geri dönüş bilgisi kaybolmasın
            }

            var target = await ResolveReceiverAsync(picked, typed, local, ct);
            if (target == null)
            {
                ShowSendIdle(Lang.T("Alıcı belirlenemedi (günlüğe bak).", "No receiver to send to (see the log)."), problem: true);
                return false;
            }

            string? code = _options.AutoCode ?? Config.SavedCode(target.Name);
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                code ??= PromptCode(target.Name);
                if (code == null)
                {
                    Log(Lang.T("Kod girilmedi; vazgeçildi.", "No code entered; cancelled."));
                    ShowSendIdle(Lang.T("Hazır.", "Ready."));
                    return false;
                }

                // Otomatik kipte, alıcıyı bulan arayüzden gönderilir; böylece bulunan adres ile çıkış yolu hep aynı ağdadır.
                IPAddress? source = local ?? (target.LocalAddress.Equals(IPAddress.Any) ? null : target.LocalAddress);
                var job = new SendJob
                {
                    Host = target.Address.ToString(), Port = target.Port, Code = code, Paths = paths,
                    Connections = speedTest ? 4 : 8, LocalAddress = source,
                };
                var (ok, badCode) = speedTest ? await RunSpeedTestAsync(job, target, ct) : await RunTransferAsync(job, target, networkKey, ct);
                if (badCode)
                {
                    Log(Lang.T("Kod yanlış.", "Wrong code."));
                    ShowSendIdle(Lang.T("Kod yanlış.", "Wrong code."), problem: true);
                    code = null;
                    if (_options.AutoCode != null) return false;
                    continue;
                }
                if (ok && _options.AutoCode == null) Config.SaveCode(target.Name, code);
                return ok;
            }
            return false;
        }
        catch (OperationCanceledException)
        {
            Log(Lang.T("Durduruldu.", "Stopped."));
            ShowSendIdle(Lang.T("Durduruldu.", "Stopped."));
            return false;
        }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException)
        {
            Log(Lang.T("Hata: ", "Error: ") + ex.Message);
            ShowSendIdle(Lang.T("Yapılamadı: ", "Failed: ") + ex.Message, problem: true);
            return false;
        }
        finally
        {
            if (switched != null && _returnAfter.Checked)
            {
                try
                {
                    await Task.Run(() => Networks.Restore(switched, Log, CancellationToken.None));
                    SetStay(null);
                }
                catch (IOException ex)
                {
                    Log(Lang.T("Önceki ağa dönülemedi: ", "Could not return to the previous network: ") + ex.Message +
                        Lang.T(" Üstteki düğmeyle yeniden deneyebilirsin.", " You can try again with the button at the top."));
                }
            }
            _cts.Dispose();
            _cts = null;
            SetBusy(false);
            if (!_closing) await RefreshNetworksAsync();
        }
    }

    /// <summary>Aktarımı çalıştırır; bağlantı koparsa ağı yeniden kurup kaldığı yerden en çok üç kez dener.</summary>
    async Task<(bool Ok, bool BadCode)> RunTransferAsync(SendJob job, Found target, string networkKey, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            var stats = new Stats();
            _sendMeter.Reset();
            _sendStats = stats;
            UpdateProgress();
            var outcome = await Task.Run(() => Sender.Run(job, stats, ct));
            _sendStats = null; // bundan sonrası son durumdur; zamanlayıcı üstüne yazmaz

            switch (outcome.Result)
            {
                case SendResult.BadCode:
                    return (false, true);
                case SendResult.ConnectFailed:
                    Log(outcome.Failure ?? Lang.T("Alıcıya bağlanılamadı.", "Could not connect to the receiver."));
                    ShowSendIdle(Lang.T(
                        "Alıcıya bağlanılamadı. Karşı bilgisayarda Peyk açık mı?",
                        "Could not connect to the receiver. Is Peyk open on the other computer?"), problem: true);
                    if (attempt == 1 || attempt >= 3) return (false, false);
                    break;
                case SendResult.Cancelled when !stats.Started:
                    Log(Lang.T("Durduruldu.", "Stopped."));
                    ShowSendIdle(Lang.T("Durduruldu.", "Stopped."));
                    return (false, false);
                default:
                    Report.Sender(stats, outcome).ForEach(Log);
                    ShowSendResult(stats, outcome);
                    if (outcome.Result == SendResult.Ok) return (true, false);
                    // Yalnızca dosya hataları varsa yeniden denemek bir şey değiştirmez; kopan bağlantı için dene.
                    if (outcome.Result == SendResult.Cancelled || outcome.BrokenLinks == 0 || attempt >= 3) return (false, false);
                    break;
            }

            Log(Lang.T(
                $"{attempt + 1}. deneme 3 saniye sonra; tamamlanan dosyalar atlanır...",
                $"Attempt {attempt + 1} in 3 seconds; completed files are skipped..."));
            await Task.Delay(3000, ct);
            var (local, _) = await Task.Run(() => Networks.Ensure(networkKey, Log, ct), ct);

            // Alıcının adresi de değişmiş olabilir (ör. Wi-Fi'ını başka ağa döndürmüş, kablodaki adresi kalmış).
            // Elle yazılan adreste arayüz adı boştur; o adres olduğu gibi yeniden denenir.
            var fresh = target.LocalInterface.Length > 0 ? await FindByNameAsync(target.Name, local, ct) : null;
            if (fresh != null && fresh.Address.ToString() != job.Host)
                Log(Lang.T($"{fresh.Name} artık {fresh.Address} adresinde; oradan sürdürülüyor.", $"{fresh.Name} is now at {fresh.Address}; continuing from there."));
            job = job.With(fresh?.Address.ToString() ?? job.Host, fresh?.Port ?? job.Port, local ?? fresh?.LocalAddress ?? job.LocalAddress);
        }
    }

    async Task<(bool Ok, bool BadCode)> RunSpeedTestAsync(SendJob job, Found target, CancellationToken ct)
    {
        try
        {
            Log(Lang.T(
                $"Hız testi: {target.Name} ({target.Address}) ile 4 saniye veri akıtılıyor...",
                $"Speed test: sending data to {target.Name} ({target.Address}) for 4 seconds..."));
            SetSendStatus(Lang.T("Hız testi sürüyor...", "Speed test running..."));
            _sendBar.Style = ProgressBarStyle.Marquee;
            var result = await Task.Run(() => Sender.SpeedTest(job, 4, ct));
            string megabytes = result.MegabytesPerSecond.ToString("N1", Fmt.Culture), megabits = (result.MegabytesPerSecond * 8).ToString("N0", Fmt.Culture);
            string seconds = result.Seconds.ToString("N1", Fmt.Culture);
            string text = Lang.T($"Hat hızı: {megabytes} MB/sn ({megabits} Mbps)", $"Link speed: {megabytes} MB/s ({megabits} Mbps)");
            Log(Lang.T(
                $"{text} | {Fmt.Bytes(result.Bytes)}, {seconds} sn, {result.Links} bağlantı. Dosya yazılmadı; bu ağın taşıyabildiği üst sınırdır.",
                $"{text} | {Fmt.Bytes(result.Bytes)}, {seconds} s, {result.Links} connections. No file was written; this is the most this network can carry."));
            SetSendStatus(Lang.T(
                $"{text}\n{target.Name} ({target.Address}), {result.Links} bağlantı; dosya yazılmadı.",
                $"{text}\n{target.Name} ({target.Address}), {result.Links} connections; no file was written."));
            return (result.Bytes > 0, false);
        }
        catch (BadCodeException)
        {
            return (false, true);
        }
        finally
        {
            _sendBar.Style = ProgressBarStyle.Blocks;
            _sendBar.Value = 0;
        }
    }

    /// <summary>Gönderim panelini "çalışmıyor" durumuna getirir ve verilen yazıyı gösterir.</summary>
    void ShowSendIdle(string text, bool problem = false)
    {
        _sendStats = null;
        _sendBar.Style = ProgressBarStyle.Blocks;
        _sendBar.Value = 0;
        SetSendStatus(text, problem);
    }

    /// <summary>Biten (ya da yarıda kalan) gönderimin son durumunu yazar. Başarı ölçüsü alıcının yazdığı dosyalardır.</summary>
    void ShowSendResult(Stats s, SendOutcome o)
    {
        long bytes = Interlocked.Read(ref s.BytesDone), errors = Interlocked.Read(ref s.Errors);
        long handledFiles = Interlocked.Read(ref s.FilesDone) + Interlocked.Read(ref s.FilesSkipped), handledBytes = bytes + Interlocked.Read(ref s.BytesSkipped);
        long foundFiles = Interlocked.Read(ref s.FilesFound), foundBytes = Interlocked.Read(ref s.BytesFound), unwritten = o.Unwritten(s);

        _sendBar.Style = ProgressBarStyle.Blocks;
        _sendBar.Value = o.Result == SendResult.Ok ? 1000 : Permille(handledBytes, foundBytes, handledFiles, foundFiles);

        (string text, bool problem) = o.Result switch
        {
            SendResult.Ok when bytes == 0 && handledFiles > 0 => (Lang.T(
                "Bitti: dosyaların hepsi alıcıda zaten vardı, yeniden gönderilmedi.",
                "Done: all files were already on the receiver, nothing was sent again."), false),
            SendResult.Ok => (Lang.T(
                $"Bitti: {Fmt.Duration(s.Clock.Elapsed)}, ortalama {Fmt.Rate(bytes, s.Clock.Elapsed)}",
                $"Done: {Fmt.Duration(s.Clock.Elapsed)}, average {Fmt.Rate(bytes, s.Clock.Elapsed)}"), false),
            SendResult.Cancelled => (Lang.T("Durduruldu. Gönder'e basınca kaldığı yerden sürer.", "Stopped. Click Send to continue where it left off."), false),
            _ when unwritten > 0 => (Lang.T(
                $"TAMAMLANMADI: alıcı {Fmt.Count(unwritten)} dosyayı diske yazamadı (günlüğe bak).",
                $"NOT COMPLETED: the receiver could not write {Fmt.Files(unwritten)} to disk (see the log)."), true),
            _ when o.BrokenLinks > 0 => (Lang.T("Bağlantı koptu; tamamlanmadı.", "Connection lost; not completed."), true),
            _ => (Lang.T(
                $"Bitti ama {Fmt.Count(errors + o.RemoteErrors)} dosya aktarılamadı (günlüğe bak).",
                $"Done, but {Fmt.Files(errors + o.RemoteErrors)} could not be transferred (see the log)."), true),
        };
        string counts = Lang.T($"{Fmt.Count(handledFiles)} / {Fmt.Count(foundFiles)} dosya", $"{Fmt.Count(handledFiles)} / {Fmt.Files(foundFiles)}");
        SetSendStatus($"{counts}   ·   {Fmt.Bytes(handledBytes)} / {Fmt.Bytes(foundBytes)}\n{text}", problem);
    }

    static int Permille(long doneBytes, long allBytes, long doneFiles, long allFiles) =>
        allBytes > 0 ? (int)Math.Clamp(doneBytes * 1000 / allBytes, 0, 1000)
        : allFiles > 0 ? (int)Math.Clamp(doneFiles * 1000 / allFiles, 0, 1000) : 0;

    string? PromptCode(string receiver)
    {
        using var dialog = new CodeDialog(receiver);
        return dialog.ShowDialog(this) == DialogResult.OK && dialog.Code.Length > 0 ? dialog.Code : null;
    }

    // ---------------------------------------------------------------- alım

    void OnSessionStarted(Session session)
    {
        // Her zaman en son başlayan oturum gösterilir. Gönderen bağlantısı kopup yeniden denediğinde eski oturum
        // bir süre daha açık görünür; ekran onda kalırsa alım durmuş sanılır.
        _recvActive.Add(session);
        ShowReceiving(session);
    }

    void ShowReceiving(Session session)
    {
        _recvSession = session;
        _recvMeter.Reset();
        _recvBar.Style = ProgressBarStyle.Marquee;
        SetRecvStatus(Lang.T($"{session.Remote} bağlandı...", $"{session.Remote} connected..."));
    }

    void OnSessionEnded(Session session)
    {
        _recvActive.Remove(session);
        bool speedOnly = session.IsSpeedTest && session.Stats.FilesDone == 0;
        string summary = "";
        if (speedOnly)
        {
            Log(Lang.T($"{session.Remote} hız testi yaptı.", $"{session.Remote} ran a speed test."));
        }
        else
        {
            var lines = Report.Receiver(session);
            summary = lines[0];
            Log(Lang.T($"{session.Remote} adresinden gelen aktarım bitti.", $"The transfer from {session.Remote} has finished."));
            lines.ForEach(Log);
        }

        if (_recvSession != null && _recvSession != session) return; // ekranda süren başka bir alım var
        if (_recvActive.Count > 0)
        {
            ShowReceiving(_recvActive[^1]);
            return;
        }

        _recvSession = null;
        _recvBar.Style = ProgressBarStyle.Blocks;
        _recvBar.Value = 0;
        if (speedOnly)
        {
            SetRecvStatus(Lang.T("Hız testi alındı.", "Speed test received."));
            return;
        }

        // Özet satırı "Alındı: ... | süre ... | ortalama ..." biçimindedir; sorun varsa son satırın yerini sorun alır.
        string[] parts = summary.Split(" | ");
        long errors = Interlocked.Read(ref session.Stats.Errors);
        bool problem = errors > 0 || session.Broken > 0;
        string last = errors > 0 ? Lang.T($"YAZILAMAYAN: {Fmt.Count(errors)} dosya (günlüğe bak)", $"COULD NOT BE WRITTEN: {Fmt.Files(errors)} (see the log)")
            : session.Broken > 0 ? Lang.T("Bağlantı yarıda koptu; gönderen sürdürünce tamamlanır.", "Connection dropped; it completes when the sender resumes.")
            : parts[^1];
        SetRecvStatus($"{parts[0]}\n{(parts.Length > 2 ? parts[1] : "")}\n{last}", problem);
    }

    // ---------------------------------------------------------------- ilerleme ve günlük

    void UpdateProgress()
    {
        if (_sendStats is { } s)
        {
            if (!s.Started)
            {
                _sendBar.Style = ProgressBarStyle.Marquee;
                SetSendStatus(Lang.T("Alıcıya bağlanılıyor...", "Connecting to the receiver..."));
            }
            else
            {
                long files = Interlocked.Read(ref s.FilesDone), bytes = Interlocked.Read(ref s.BytesDone);
                long handledFiles = files + Interlocked.Read(ref s.FilesSkipped), handledBytes = bytes + Interlocked.Read(ref s.BytesSkipped);
                long foundFiles = Interlocked.Read(ref s.FilesFound), foundBytes = Interlocked.Read(ref s.BytesFound);
                _sendMeter.Sample(bytes, files, s.Clock.Elapsed.TotalSeconds);

                if (!s.EnumDone)
                {
                    _sendBar.Style = ProgressBarStyle.Marquee;
                }
                else
                {
                    _sendBar.Style = ProgressBarStyle.Blocks;
                    _sendBar.Value = Permille(handledBytes, foundBytes, handledFiles, foundFiles);
                }

                // Dosyalar sayılırken toplamın yanına "+" konur; İngilizcede tekil/çoğul ancak sayım bitince ayırt edilir.
                string plus = s.EnumDone ? "" : "+";
                string counts = Lang.T(
                    $"{Fmt.Count(handledFiles)} / {Fmt.Count(foundFiles)}{plus} dosya",
                    $"{Fmt.Count(handledFiles)} / {(s.EnumDone ? Fmt.Files(foundFiles) : Fmt.Count(foundFiles) + "+ files")}");
                string line = $"{counts}   ·   {Fmt.Bytes(handledBytes)} / {Fmt.Bytes(foundBytes)}{plus}" +
                              $"\n{Fmt.Bytes((long)_sendMeter.BytesPerSecond)}{Fmt.PerSecond}   ·   {Fmt.Count((long)_sendMeter.FilesPerSecond)} {Fmt.FilesPerSecond}";
                long left = foundBytes - handledBytes;
                if (s.EnumDone && left > 0 && _sendMeter.BytesPerSecond > 1)
                {
                    string remaining = Fmt.Duration(TimeSpan.FromSeconds(left / _sendMeter.BytesPerSecond));
                    line += "   ·   " + Lang.T($"kalan ~{remaining}", $"~{remaining} left");
                }
                SetSendStatus(line);
            }
        }

        if (_recvSession is { } r && !(r.IsSpeedTest && r.Stats.FilesDone == 0))
        {
            long files = Interlocked.Read(ref r.Stats.FilesDone), bytes = Interlocked.Read(ref r.Stats.BytesDone);
            _recvMeter.Sample(bytes, files, r.Stats.Clock.Elapsed.TotalSeconds);
            string sending = Lang.T($"{r.Remote} gönderiyor", $"{r.Remote} is sending");
            SetRecvStatus($"{sending}\n{Fmt.Files(files)}   ·   {Fmt.Bytes(bytes)}\n" +
                          $"{Fmt.Bytes((long)_recvMeter.BytesPerSecond)}{Fmt.PerSecond}   ·   {Fmt.Count((long)_recvMeter.FilesPerSecond)} {Fmt.FilesPerSecond}");
        }
    }

    // Durum yazıları hep aynı satır sayısında tutulur (gönderimde 2, alımda 3); böylece yazı değiştikçe düzen oynamaz.
    void SetSendStatus(string text, bool problem = false) => SetStatus(_sendStatus, ref _sendText, text, 2, problem);

    void SetRecvStatus(string text, bool problem = false) => SetStatus(_recvStatus, ref _recvText, text, 3, problem);

    static void SetStatus(Label label, ref string raw, string text, int lines, bool problem)
    {
        raw = text;
        int have = text.Count(c => c == '\n') + 1;
        string padded = have >= lines ? text : text + string.Concat(Enumerable.Repeat("\n ", lines - have));
        if (label.Text != padded) label.Text = padded;
        label.ForeColor = problem ? ProblemColor : SystemColors.ControlText;
    }

    void SetBusy(bool busy)
    {
        _busy = busy;
        _send.Enabled = _speed.Enabled = _find.Enabled = _network.Enabled = _refresh.Enabled = _receiver.Enabled = !busy;
        _cancel.Enabled = busy && _cts != null; // yalnızca durdurulabilir bir iş (gönderim, hız testi) sürerken
        UpdateNetworkHint();

        // Düğmeler kapanınca odak sıradaki denetime (klasör kutusuna) kayıyordu; iş bitince Gönder'e döner.
        if (!busy) ActiveControl = _send;
    }

    void Ui(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired) BeginInvoke(action);
        else action();
    }

    /// <summary>Günlüğe satır ekler; her iş parçacığından çağrılabilir.</summary>
    void Log(string message) => Ui(() =>
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        _logText.AppendLine(line);
        _log.AppendText(line + Environment.NewLine);
    });

    // ---------------------------------------------------------------- otomatik sınama

    /// <summary>
    /// --goruntu: pencerenin görüntüsünü dosyaya yazar. --oto-gonder / --oto-hiz: düğmelerle aynı akışı
    /// insan olmadan çalıştırır. Yalnızca geliştirme sırasında doğrulama içindir.
    /// </summary>
    async Task RunAutomationAsync()
    {
        try
        {
            if (_options.AutoPaths.Count > 0 || _options.AutoSpeed)
            {
                AddPaths(_options.AutoPaths);
                if (_options.AutoAddress != null) _receiver.Text = _options.AutoAddress;
                bool ok = await SendFlowAsync(_options.AutoSpeed);
                ExitCode = ok ? 0 : 2;
                await Task.Delay(400); // son günlük satırları ve ilerleme yazısı ekrana insin
                UpdateProgress();
            }
            else
            {
                await Task.Delay(_options.AutoWaitMs);
                UpdateProgress();
            }

            if (_options.Screenshot != null)
            {
                using var bitmap = _options.Showcase ? await CaptureWindowAsync() : DrawWindow();
                bitmap.Save(_options.Screenshot, ImageFormat.Png);
            }
            if (_options.AutoLog != null)
                File.WriteAllText(_options.AutoLog, _logText +
                    "GONDERIM DURUMU: " + _sendText.Replace("\n", " | ") + Environment.NewLine +
                    "ALIM DURUMU: " + _recvText.Replace("\n", " | ") + Environment.NewLine +
                    // Düzen denetimi: durum yazıları panellerinden taşıyorsa (kırpılıyorsa) sıfırdan büyük olur.
                    $"TASMA: gonderim {Overflow(_sendTable, _sendStatus)} px, alim {Overflow(_recvTable, _recvStatus)} px, pencere {Width}x{Height}" + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException)
        {
            ExitCode = 3;
        }
        Close();
    }

    /// <summary>Pencereyi ekrana bakmadan çizer; sınamalarda kullanılır (başlık çubuğu eski görünümde çıkar).</summary>
    Bitmap DrawWindow()
    {
        var bitmap = new Bitmap(Width, Height);
        DrawToBitmap(bitmap, new Rectangle(Point.Empty, Size));
        return bitmap;
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out NativeRect value, int size);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll")]
    static extern bool PrintWindow(IntPtr window, IntPtr deviceContext, uint flags);

    struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    /// <summary>
    /// Pencerenin Windows'un çizdiği başlık çubuğuyla birlikte görüntüsü; tanıtım görüntüsü için.
    /// Ekrandan kopyalanmaz, pencereye kendini çizdirir: pencere başka bir şeyin arkasında kalsa bile
    /// görüntüye yalnızca bu pencere girer, ekrandaki başka hiçbir şey girmez.
    /// </summary>
    async Task<Bitmap> CaptureWindowAsync()
    {
        Activate();
        await Task.Delay(600); // pencere çizimini bitirsin

        const int ExtendedFrameBounds = 9;   // gölge ve görünmez boyutlandırma kenarı hariç, görünen çerçeve
        const uint RenderFullContent = 2;    // başlık çubuğu dahil, ekranda göründüğü haliyle
        if (!GetWindowRect(Handle, out NativeRect outer) ||
            DwmGetWindowAttribute(Handle, ExtendedFrameBounds, out NativeRect frame, Marshal.SizeOf<NativeRect>()) != 0)
            return DrawWindow();

        using var whole = new Bitmap(outer.Right - outer.Left, outer.Bottom - outer.Top, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(whole))
        {
            IntPtr dc = g.GetHdc();
            bool printed = PrintWindow(Handle, dc, RenderFullContent);
            g.ReleaseHdc(dc);
            if (!printed) return DrawWindow();
        }

        // Görünen çerçeveye kırp ve yuvarlak köşelerin dışını saydam bırak.
        var visible = Rectangle.FromLTRB(frame.Left - outer.Left, frame.Top - outer.Top, frame.Right - outer.Left, frame.Bottom - outer.Top);
        var result = new Bitmap(visible.Width, visible.Height, PixelFormat.Format32bppArgb);
        using var canvas = Graphics.FromImage(result);
        canvas.SmoothingMode = SmoothingMode.AntiAlias;
        int d = (int)Math.Round(16 * DeviceDpi / 96.0); // Windows 11 pencere köşesi: 8 piksel yarıçap
        using var path = new GraphicsPath();
        path.AddArc(0, 0, d, d, 180, 90);
        path.AddArc(visible.Width - d, 0, d, d, 270, 90);
        path.AddArc(visible.Width - d, visible.Height - d, d, d, 0, 90);
        path.AddArc(0, visible.Height - d, d, d, 90, 90);
        path.CloseFigure();
        using var brush = new TextureBrush(whole);
        brush.TranslateTransform(-visible.Left, -visible.Top);
        canvas.FillPath(brush, path);
        return result;
    }
}
