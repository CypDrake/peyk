namespace Peyk;

/// <summary>Alıcının ekranındaki kodu soran küçük pencere.</summary>
sealed class CodeDialog : Form
{
    readonly TextBox _code = new() { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 14f), TextAlign = HorizontalAlignment.Center };

    public string Code => Config.NormalizeCode(_code.Text);

    public CodeDialog(string receiver)
    {
        Text = "Alıcı kodu";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(14);

        var ok = new Button { Text = "Tamam", DialogResult = DialogResult.OK, AutoSize = true, Padding = new Padding(12, 3, 12, 3) };
        var cancel = new Button { Text = "Vazgeç", DialogResult = DialogResult.Cancel, AutoSize = true, Padding = new Padding(12, 3, 12, 3) };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);

        var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label
        {
            Text = $"\"{receiver}\" bilgisayarındaki Peyk penceresinde yazan kodu gir.\nBir kez girmen yeterli; sonra hatırlanır.",
            AutoSize = true, Margin = new Padding(0, 0, 0, 10), MaximumSize = new Size(420, 0),
        });
        layout.Controls.Add(_code);
        layout.Controls.Add(buttons);
        Controls.Add(layout);

        AcceptButton = ok;
        CancelButton = cancel;
    }
}

/// <summary>Ağda birden fazla alıcı bulunduğunda birini seçtirir.</summary>
sealed class ChooseDialog : Form
{
    readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false, MinimumSize = new Size(440, 160) };

    public Found? Selected => _list.SelectedItem as Found;

    public ChooseDialog(IEnumerable<Found> found)
    {
        Text = "Alıcı seç";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(14);

        foreach (var f in found) _list.Items.Add(f);
        if (_list.Items.Count > 0) _list.SelectedIndex = 0;

        var ok = new Button { Text = "Gönder", DialogResult = DialogResult.OK, AutoSize = true, Padding = new Padding(12, 3, 12, 3) };
        var cancel = new Button { Text = "Vazgeç", DialogResult = DialogResult.Cancel, AutoSize = true, Padding = new Padding(12, 3, 12, 3) };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 10, 0, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);

        var layout = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label { Text = "Bu ağda birden fazla alıcı var. Hangisine gönderilsin?", AutoSize = true, Margin = new Padding(0, 0, 0, 8) });
        layout.Controls.Add(_list);
        layout.Controls.Add(buttons);
        Controls.Add(layout);

        _list.DoubleClick += (_, _) => DialogResult = DialogResult.OK;
        AcceptButton = ok;
        CancelButton = cancel;
    }
}

/// <summary>Ardışık örneklerden yumuşatılmış hız hesaplar.</summary>
sealed class RateMeter
{
    long _bytes, _files;
    double _time, _byteRate, _fileRate;
    bool _started;

    public double BytesPerSecond => _byteRate;
    public double FilesPerSecond => _fileRate;

    public void Reset() => (_bytes, _files, _time, _byteRate, _fileRate, _started) = (0, 0, 0, 0, 0, false);

    public void Sample(long bytes, long files, double seconds)
    {
        double dt = seconds - _time;
        if (dt < 0.2) return;
        double b = (bytes - _bytes) / dt, f = (files - _files) / dt;
        _byteRate = _started ? (_byteRate + b) / 2 : b;
        _fileRate = _started ? (_fileRate + f) / 2 : f;
        (_bytes, _files, _time, _started) = (bytes, files, seconds, true);
    }
}
