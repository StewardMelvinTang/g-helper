using GHelper.Helpers;
using GHelper.Properties;
using GHelper.UI;

namespace GHelper.Monitoring;

internal sealed class MonitoringForm : RForm
{
    private readonly HardwareControl.CpuUsageSampler cpuSampler = new();
    private readonly DiskMonitor diskMonitor = new();
    private readonly System.Windows.Forms.Timer usageTimer = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer disksTimer = new() { Interval = 1500 };
    private readonly Label cpuUsage = new();
    private readonly Label gpuUsage = new();
    private readonly Label vramUsage = new();
    private readonly Label vramAmount = new();
    private readonly Label gpuName = new();
    private readonly TableLayoutPanel diskList = new();
    private readonly Label diskStatus = new();
    private readonly Dictionary<uint, DiskRow> diskRows = new();
    private readonly Bitmap driveImage;
    private readonly Font boldFont;
    private readonly Font metricFont;

    public MonitoringForm()
    {
        Text = Strings.Monitoring;
        StartPosition = FormStartPosition.CenterParent;
        ShowIcon = false;
        ShowInTaskbar = false;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(520, 590);
        MinimumSize = new Size(400, 330);
        Font = SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont;
        boldFont = new Font(Font, FontStyle.Bold);
        metricFont = new Font(Font.FontFamily, Font.Size + 5, FontStyle.Bold);
        using var driveIcon = SystemIcons.GetStockIcon(StockIconId.DriveFixed, StockIconOptions.Default);
        driveImage = driveIcon.ToBitmap();

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), ColumnCount = 1, RowCount = 4 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int row = 0; row < 3; row++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var metrics = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Margin = Padding.Empty };
        for (int column = 0; column < 3; column++) metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
        metrics.Controls.Add(CreateMetric(Strings.MonitoringCpu, cpuUsage), 0, 0);
        metrics.Controls.Add(CreateMetric(Strings.MonitoringGpu, gpuUsage), 1, 0);
        var vramCard = CreateMetric("VRAM", vramUsage);
        vramAmount.AutoSize = true;
        vramAmount.Margin = Padding.Empty;
        vramCard.Controls.Add(vramAmount, 0, 2);
        metrics.Controls.Add(vramCard, 2, 0);
        layout.Controls.Add(metrics, 0, 0);

        gpuName.AutoSize = true;
        gpuName.Margin = new Padding(3, 5, 3, 9);
        gpuName.Text = Strings.MonitoringUnavailable;
        layout.Controls.Add(gpuName, 0, 1);
        layout.Controls.Add(new Label { Text = Strings.MonitoringDisks, Font = boldFont, AutoSize = true, Margin = new Padding(3, 4, 3, 6) }, 0, 2);

        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
        diskList.Dock = DockStyle.Top;
        diskList.AutoSize = true;
        diskList.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        diskList.ColumnCount = 1;
        diskList.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        diskStatus.AutoSize = true;
        diskStatus.Text = Strings.MonitoringLoadingDisks;
        diskList.Controls.Add(diskStatus);
        scroll.Controls.Add(diskList);
        layout.Controls.Add(scroll, 0, 3);
        Controls.Add(layout);

        usageTimer.Tick += async (_, _) => await RefreshUsage();
        disksTimer.Tick += async (_, _) => await RefreshDisks();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        InitTheme();
        foreach (TableLayoutPanel card in new[] { cpuUsage.Parent, gpuUsage.Parent, vramUsage.Parent }.OfType<TableLayoutPanel>())
            card.BackColor = buttonSecond;
        var workingArea = Screen.FromControl(Owner ?? this).WorkingArea;
        Size = new Size(Math.Min(Width, workingArea.Width), Math.Min(Height, workingArea.Height - LogicalToDeviceUnits(24)));
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _ = RefreshUsage();
        _ = RefreshDisks();
    }

    private TableLayoutPanel CreateMetric(string title, Label value)
    {
        var card = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, Padding = new Padding(9, 6, 9, 6) };
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        card.Controls.Add(new Label { Text = title, AutoSize = true, Margin = Padding.Empty }, 0, 0);
        value.AutoSize = true;
        value.AccessibleName = title;
        value.Text = Strings.MonitoringUnavailable;
        value.Font = metricFont;
        value.Margin = Padding.Empty;
        card.Controls.Add(value, 0, 1);
        return card;
    }

    private async Task RefreshUsage()
    {
        usageTimer.Stop();
        try
        {
            var sample = await Task.Run(() => (Cpu: cpuSampler.Read(), Gpu: HardwareControl.ReadMonitoringGpu()));
            if (IsDisposed) return;
            cpuUsage.Text = FormatPercent(sample.Cpu);
            gpuUsage.Text = FormatPercent(sample.Gpu.Usage);
            gpuName.Text = sample.Gpu.Name ?? Strings.MonitoringUnavailable;
            vramUsage.Text = Strings.MonitoringUnavailable;
            vramAmount.Text = "";
            if (sample.Gpu.Vram is { usedMb: >= 0, totalMb: > 0 } vram)
            {
                vramUsage.Text = FormatPercent((int)Math.Round(100.0 * vram.usedMb / vram.totalMb));
                vramAmount.Text = string.Format(Strings.MonitoringMemory,
                    vram.usedMb / 1024.0, vram.totalMb / 1024.0);
            }
        }
        finally
        {
            if (!IsDisposed) usageTimer.Start();
        }
    }

    private async Task RefreshDisks()
    {
        disksTimer.Stop();
        try
        {
            var disks = await Task.Run(diskMonitor.Read);
            if (IsDisposed) return;
            diskList.SuspendLayout();
            try
            {
                var numbers = disks.Select(disk => disk.Number).ToHashSet();
                foreach (uint number in diskRows.Keys.Where(number => !numbers.Contains(number)).ToArray())
                {
                    diskRows[number].Dispose();
                    diskRows.Remove(number);
                }
                for (int index = 0; index < disks.Count; index++)
                {
                    var disk = disks[index];
                    if (!diskRows.TryGetValue(disk.Number, out var row))
                    {
                        row = new DiskRow(this);
                        diskRows.Add(disk.Number, row);
                        diskList.Controls.Add(row);
                    }
                    if (diskList.Controls.GetChildIndex(row) != index)
                        diskList.Controls.SetChildIndex(row, index);
                    row.Update(disk);
                }
                diskStatus.Text = Strings.MonitoringNoDisks;
                diskStatus.Visible = disks.Count == 0;
            }
            finally
            {
                diskList.ResumeLayout();
            }
        }
        finally
        {
            if (!IsDisposed) disksTimer.Start();
        }
    }

    private static string FormatPercent(int? value) =>
        value is int percent ? $"{Math.Clamp(percent, 0, 100)}%" : Strings.MonitoringUnavailable;

    private static string FormatCapacity(long bytes)
    {
        const double gibibyte = 1024 * 1024 * 1024;
        return bytes >= gibibyte * 1024 ? $"{bytes / (gibibyte * 1024):0.##} TiB" : $"{bytes / gibibyte:0.##} GiB";
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            usageTimer.Dispose();
            disksTimer.Dispose();
            driveImage.Dispose();
            boldFont.Dispose();
            metricFont.Dispose();
        }
    }

    private sealed class DiskRow : TableLayoutPanel
    {
        private readonly Label diskName = new();
        private readonly Label capacity = new();
        private readonly Label temperature = new();
        private readonly Label activity = new();
        private readonly ProgressBar freeSpace = new();

        public DiskRow(MonitoringForm owner)
        {
            int Scale(int value) => owner.LogicalToDeviceUnits(value);
            Dock = DockStyle.Top;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            BackColor = buttonSecond;
            Margin = new Padding(3, 0, 3, Scale(7));
            Padding = new Padding(Scale(8));
            ColumnCount = 3;
            ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Scale(37)));
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));

            var icon = new PictureBox { Image = owner.driveImage, SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(Scale(27), Scale(27)) };
            Controls.Add(icon, 0, 0);
            SetRowSpan(icon, 2);
            diskName.AutoSize = true;
            diskName.Font = owner.boldFont;
            Controls.Add(diskName, 1, 0);
            SetColumnSpan(diskName, 2);
            capacity.AutoSize = true;
            Controls.Add(capacity, 1, 1);
            SetColumnSpan(capacity, 2);

            freeSpace.AccessibleName = Strings.MonitoringFreeSpace;
            freeSpace.AccessibleRole = AccessibleRole.ProgressBar;
            freeSpace.Dock = DockStyle.Top;
            freeSpace.Height = Scale(9);
            freeSpace.Margin = new Padding(3, Scale(4), 3, Scale(4));
            Controls.Add(freeSpace, 1, 2);
            SetColumnSpan(freeSpace, 2);

            temperature.AutoSize = true;
            Controls.Add(temperature, 1, 3);
            activity.AutoSize = true;
            activity.Anchor = AnchorStyles.Right;
            Controls.Add(activity, 2, 3);
        }

        public void Update(DiskReading disk)
        {
            string name = string.IsNullOrWhiteSpace(disk.Name) ? string.Format(Strings.MonitoringDiskNumber, disk.Number) : disk.Name.Trim();
            diskName.Text = string.IsNullOrEmpty(disk.Volumes) ? name : $"{name}  ({disk.Volumes})";
            AccessibleName = diskName.Text;
            capacity.Text = disk.TotalBytes > 0
                ? string.Format(Strings.MonitoringCapacity, FormatCapacity(disk.FreeBytes), FormatCapacity(disk.TotalBytes))
                : Strings.MonitoringCapacityUnavailable;
            freeSpace.Visible = disk.TotalBytes > 0;
            freeSpace.Value = disk.TotalBytes > 0 ? (int)Math.Clamp(Math.Round(100.0 * disk.FreeBytes / disk.TotalBytes), 0, 100) : 0;
            temperature.Text = string.Format(Strings.MonitoringTemperature,
                disk.Temperature is int celsius ? TempHelper.FormatTemp(celsius) : Strings.MonitoringUnavailable);
            activity.Text = string.Format(Strings.MonitoringActiveTime, FormatPercent(disk.ActivePercent));
        }
    }
}
