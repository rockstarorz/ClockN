using System.Collections.ObjectModel;

namespace ClassicDeskClock;

/// <summary>Lightweight modal dialog for choosing System, Fixed GMT±N (0.5h step), or Standard (auto-DST) timezone.</summary>
internal sealed class TimeZoneDialog : Form
{
    private readonly ReadOnlyCollection<TimeZoneInfo> _allZones = TimeZoneInfo.GetSystemTimeZones();
    private readonly List<int> _offsetValues = new();

    private readonly RadioButton _rbSystem;
    private readonly RadioButton _rbFixed;
    private readonly RadioButton _rbStandard;
    private readonly ComboBox _cbOffset;
    private readonly Button _btnMinus;
    private readonly Button _btnPlus;
    private readonly TextBox _txtSearch;
    private readonly ListBox _lstZones;
    private readonly Label _lblPreview;
    private readonly System.Windows.Forms.Timer _previewTimer = new() { Interval = 500 };

    public TimeZoneMode SelectedMode { get; private set; }
    public string? SelectedTimeZoneId { get; private set; }
    public int SelectedOffsetMinutes { get; private set; }

    public TimeZoneDialog(AppSettings s)
    {
        SelectedMode = s.TimeZoneMode;
        SelectedTimeZoneId = s.TimeZoneId;
        SelectedOffsetMinutes = s.FixedOffsetMinutes;

        Text = "时区设置 - ClassicDesk Clock";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9f);
        ClientSize = new Size(440, 400);

        _rbSystem = new RadioButton { Text = "跟随系统时区（自动同步系统与夏冬令时）", Left = 16, Top = 14, Width = 408, AutoSize = true };
        _rbFixed = new RadioButton { Text = "自定义固定偏移（GMT±N，半小时步进，无夏令时）", Left = 16, Top = 44, Width = 408, AutoSize = true };

        _btnMinus = new Button { Text = "-0.5h", Left = 36, Top = 72, Width = 58, Height = 26 };
        _cbOffset = new ComboBox { Left = 100, Top = 73, Width = 170, DropDownStyle = ComboBoxStyle.DropDownList };
        _btnPlus = new Button { Text = "+0.5h", Left = 276, Top = 72, Width = 58, Height = 26 };

        for (int min = -720; min <= 840; min += 30)
        {
            _offsetValues.Add(min);
            _cbOffset.Items.Add(TimeService.FormatOffset("GMT", TimeSpan.FromMinutes(min)));
        }

        _rbStandard = new RadioButton { Text = "标准时区（自动切换夏冬令时）", Left = 16, Top = 112, Width = 408, AutoSize = true };
        _txtSearch = new TextBox { Left = 36, Top = 140, Width = 384, PlaceholderText = "搜索城市、地区或偏移（如 Beijing / Tokyo / +8 / Pacific）" };
        _lstZones = new ListBox { Left = 36, Top = 170, Width = 384, Height = 140, IntegralHeight = false };

        _lblPreview = new Label { Left = 16, Top = 320, Width = 408, Height = 24, ForeColor = Color.FromArgb(40, 80, 140) };

        var btnOk = new Button { Text = "确定", DialogResult = DialogResult.OK, Left = 256, Top = 356, Width = 78, Height = 28 };
        var btnCancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, Left = 342, Top = 356, Width = 78, Height = 28 };

        AcceptButton = btnOk;
        CancelButton = btnCancel;

        Controls.AddRange(new Control[]
        {
            _rbSystem, _rbFixed, _btnMinus, _cbOffset, _btnPlus,
            _rbStandard, _txtSearch, _lstZones, _lblPreview, btnOk, btnCancel,
        });

        // Initial selection
        int offsetIdx = _offsetValues.IndexOf(s.FixedOffsetMinutes);
        _cbOffset.SelectedIndex = offsetIdx >= 0 ? offsetIdx : _offsetValues.IndexOf(480);

        PopulateZones("");
        SelectZoneInList(s.TimeZoneId ?? TimeZoneInfo.Local.Id);

        _rbSystem.Checked = s.TimeZoneMode == TimeZoneMode.System;
        _rbFixed.Checked = s.TimeZoneMode == TimeZoneMode.FixedOffset;
        _rbStandard.Checked = s.TimeZoneMode == TimeZoneMode.Standard;

        // Wire events
        _rbSystem.CheckedChanged += (_, _) => UpdateState();
        _rbFixed.CheckedChanged += (_, _) => UpdateState();
        _rbStandard.CheckedChanged += (_, _) => UpdateState();
        _btnMinus.Click += (_, _) => NudgeOffset(-1);
        _btnPlus.Click += (_, _) => NudgeOffset(+1);
        _cbOffset.SelectedIndexChanged += (_, _) => UpdatePreview();
        _txtSearch.TextChanged += (_, _) => PopulateZones(_txtSearch.Text);
        _lstZones.SelectedIndexChanged += (_, _) => UpdatePreview();
        _lstZones.DoubleClick += (_, _) => { if (_rbStandard.Checked && _lstZones.SelectedItem != null) { DialogResult = DialogResult.OK; Close(); } };

        btnOk.Click += (_, _) => CommitSelection();

        _previewTimer.Tick += (_, _) => UpdatePreview();
        _previewTimer.Start();
        UpdateState();
    }

    private void NudgeOffset(int delta)
    {
        int next = Math.Clamp(_cbOffset.SelectedIndex + delta, 0, _offsetValues.Count - 1);
        _cbOffset.SelectedIndex = next;
    }

    private void PopulateZones(string query)
    {
        var currentId = (_lstZones.SelectedItem as ZoneItem)?.Zone.Id ?? SelectedTimeZoneId;
        var q = query.Trim();
        _lstZones.BeginUpdate();
        _lstZones.Items.Clear();
        foreach (var z in _allZones)
        {
            if (q.Length == 0 || Matches(z, q))
                _lstZones.Items.Add(new ZoneItem(z));
        }
        _lstZones.EndUpdate();

        if (!SelectZoneInList(currentId) && _lstZones.Items.Count > 0)
            _lstZones.SelectedIndex = 0;
        UpdatePreview();
    }

    private static bool Matches(TimeZoneInfo z, string q)
    {
        if (z.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        if (z.StandardName.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        if (z.Id.Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        if (TimeService.FormatOffset("UTC", z.BaseUtcOffset).Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        if (TimeService.FormatOffset("GMT", z.BaseUtcOffset).Contains(q, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private bool SelectZoneInList(string? id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        for (int i = 0; i < _lstZones.Items.Count; i++)
        {
            if (_lstZones.Items[i] is ZoneItem zi && zi.Zone.Id == id)
            {
                _lstZones.SelectedIndex = i;
                return true;
            }
        }
        return false;
    }

    private void UpdateState()
    {
        bool isFixed = _rbFixed.Checked;
        bool isStd = _rbStandard.Checked;
        _btnMinus.Enabled = _cbOffset.Enabled = _btnPlus.Enabled = isFixed;
        _txtSearch.Enabled = _lstZones.Enabled = isStd;
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        var utc = TimeService.UtcNow;
        TimeZoneInfo z;
        string note;
        if (_rbFixed.Checked && _cbOffset.SelectedIndex >= 0)
        {
            int mins = _offsetValues[_cbOffset.SelectedIndex];
            z = TimeService.CreateFixedZone(mins);
            note = $"{TimeService.FormatOffset("GMT", z.BaseUtcOffset)}（固定偏移，无夏令时）";
        }
        else if (_rbStandard.Checked && _lstZones.SelectedItem is ZoneItem zi)
        {
            z = zi.Zone;
            bool dst = z.IsDaylightSavingTime(utc);
            note = $"{TimeService.FormatOffset("UTC", z.GetUtcOffset(utc))}（{(dst ? "当前为夏令时 DST" : "标准时间")}）";
        }
        else
        {
            z = TimeZoneInfo.Local;
            bool dst = z.IsDaylightSavingTime(utc);
            note = $"系统时区 {TimeService.FormatOffset("UTC", z.GetUtcOffset(utc))}（{(dst ? "夏令时 DST" : "标准时间")}）";
        }

        var local = TimeZoneInfo.ConvertTimeFromUtc(utc, z);
        _lblPreview.Text = $"预览：{local:yyyy-MM-dd HH:mm:ss}  {note}";
    }

    private void CommitSelection()
    {
        if (_rbFixed.Checked)
        {
            SelectedMode = TimeZoneMode.FixedOffset;
            SelectedOffsetMinutes = _cbOffset.SelectedIndex >= 0 ? _offsetValues[_cbOffset.SelectedIndex] : 480;
        }
        else if (_rbStandard.Checked && _lstZones.SelectedItem is ZoneItem zi)
        {
            SelectedMode = TimeZoneMode.Standard;
            SelectedTimeZoneId = zi.Zone.Id;
        }
        else
        {
            SelectedMode = TimeZoneMode.System;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _previewTimer.Dispose();
        base.Dispose(disposing);
    }

    private sealed class ZoneItem
    {
        public TimeZoneInfo Zone { get; }
        public ZoneItem(TimeZoneInfo zone) => Zone = zone;
        public override string ToString() => Zone.DisplayName;
    }
}
