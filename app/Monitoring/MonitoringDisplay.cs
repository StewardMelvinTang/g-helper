using GHelper.Helpers;
using GHelper.Properties;
using GHelper.UI;
using System.ComponentModel;

namespace GHelper.Monitoring;

internal sealed class MonitoringDisplay : Component
{
    private readonly HardwareControl.CpuUsageSampler cpuSampler = new();
    private readonly DiskMonitor diskMonitor = new();
    private readonly System.Windows.Forms.Timer usageTimer = new() { Interval = 1000 };
    private readonly System.Windows.Forms.Timer disksTimer = new() { Interval = 1500 };
    private readonly ToolTip toolTip;
    private readonly TableLayoutPanel diskGrid = new() { Dock = DockStyle.Top, ColumnCount = 2 };
    private readonly Label diskStatus = new ReadingLabel { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly List<DiskTile> diskTiles = new();
    private readonly Label cpuUsage = new ReadingLabel();
    private readonly Label gpuUsage = new ReadingLabel();
    private readonly Label vramUsage = new ReadingLabel();
    private readonly Bitmap diskIcon;
    private readonly Font boldFont;
    private readonly int diskRowHeight;
    private readonly int diskIconWidth;
    private readonly int diskUsageWidth;
    private readonly int tileGap;
    private readonly Padding tilePadding;
    private bool active, usagePending, disksPending;
    private string? gpuName;
    private (long usedMb, long totalMb)? visibleVram;
    private bool missedVramSample;

    public Panel DiskSection { get; }
    public TableLayoutPanel UsageSection { get; }

    public MonitoringDisplay(Control owner, ToolTip toolTip)
    {
        this.toolTip = toolTip;
        int Scale(int value) => owner.LogicalToDeviceUnits(value);
        diskRowHeight = Scale(44);
        diskIconWidth = Scale(20);
        diskUsageWidth = Scale(31);
        tileGap = Scale(4);
        tilePadding = new Padding(Scale(4), Scale(2), Scale(4), Scale(2));
        boldFont = new Font(owner.Font, FontStyle.Bold);
        using var icon = SystemIcons.GetStockIcon(StockIconId.DriveFixed, StockIconOptions.SmallIcon);
        diskIcon = icon.ToBitmap();

        DiskSection = new Panel
        {
            Dock = DockStyle.Top, Padding = new Padding(Scale(10), Scale(8), Scale(10), Scale(4)),
            AccessibleName = Strings.MonitoringDisks
        };
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        diskGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        diskGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        diskStatus.Text = Strings.MonitoringLoadingDisks;
        diskStatus.Margin = new Padding(tileGap, 0, tileGap, 0);
        diskGrid.Controls.Add(diskStatus, 0, 0);
        diskGrid.SetColumnSpan(diskStatus, 2);
        ResizeDiskGrid(1);
        scroll.Controls.Add(diskGrid);
        DiskSection.Controls.Add(scroll);

        UsageSection = new TableLayoutPanel
        {
            Dock = DockStyle.Top, Height = Scale(48), ColumnCount = 3, RowCount = 1,
            Padding = new Padding(Scale(10), Scale(5), Scale(10), Scale(5))
        };
        UsageSection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 29));
        UsageSection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 29));
        UsageSection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        UsageSection.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        AddUsageReading(0, Strings.MonitoringCpu, cpuUsage);
        AddUsageReading(1, Strings.MonitoringGpu, gpuUsage);
        AddUsageReading(2, "VRAM", vramUsage);
        ApplyTheme();

        usageTimer.Tick += async (_, _) => await RefreshUsage();
        disksTimer.Tick += async (_, _) => await RefreshDisks();
    }

    private void AddUsageReading(int column, string name, Label label)
    {
        var tile = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
            Margin = new Padding(tileGap, 0, tileGap, 0), Padding = tilePadding
        };
        tile.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        tile.RowStyles.Add(new RowStyle(SizeType.Percent, 43));
        tile.RowStyles.Add(new RowStyle(SizeType.Percent, 57));
        tile.Controls.Add(new Label
        {
            Text = name, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Margin = Padding.Empty
        }, 0, 0);
        label.Text = Strings.MonitoringUnavailable;
        label.AccessibleDescription = name;
        label.Dock = DockStyle.Fill;
        label.AutoEllipsis = true;
        label.TextAlign = ContentAlignment.MiddleCenter;
        label.Margin = Padding.Empty;
        label.Font = boldFont;
        tile.Controls.Add(label, 0, 1);
        UsageSection.Controls.Add(tile, column, 0);
    }

    public void ApplyTheme()
    {
        foreach (Control tile in UsageSection.Controls) tile.BackColor = RForm.buttonSecond;
        foreach (var disk in diskTiles) disk.BackColor = RForm.buttonSecond;
    }

    public void SetVisible(bool visible)
    {
        active = visible;
        usageTimer.Enabled = visible;
        disksTimer.Enabled = visible;
        if (visible)
        {
            _ = RefreshUsage();
            _ = RefreshDisks();
        }
    }

    private async Task RefreshUsage()
    {
        if (usagePending) return;
        usagePending = true;
        try
        {
            var sample = await Task.Run(() => (Cpu: cpuSampler.Read(), Gpu: HardwareControl.ReadMonitoringGpu()));
            if (!active) return;
            SetText(cpuUsage, FormatPercent(sample.Cpu));
            SetText(gpuUsage, FormatPercent(sample.Gpu.Usage));

            var vram = sample.Gpu.Vram is { usedMb: >= 0, totalMb: > 0 } ? sample.Gpu.Vram : null;
            if (sample.Gpu.Name != gpuName)
            {
                gpuName = sample.Gpu.Name;
                toolTip.SetToolTip(gpuUsage, gpuName);
                visibleVram = vram;
            }
            else if (vram is not null || missedVramSample)
            {
                visibleVram = vram;
            }
            // Keep the previous value through one missed sample from the same adapter.
            missedVramSample = vram is null;

            string vramText = Strings.MonitoringUnavailable;
            if (visibleVram is { } memory)
            {
                int percent = (int)Math.Round(100.0 * memory.usedMb / memory.totalMb);
                string amount = string.Format(Strings.MonitoringMemory, memory.usedMb / 1024.0, memory.totalMb / 1024.0);
                vramText = $"{FormatPercent(percent)} · {amount}";
            }
            SetText(vramUsage, vramText);
        }
        finally
        {
            usagePending = false;
        }
    }

    private async Task RefreshDisks()
    {
        if (disksPending) return;
        disksPending = true;
        try
        {
            var disks = await Task.Run(diskMonitor.Read);
            if (!active) return;
            if (diskTiles.Count != disks.Count || diskStatus.Text == Strings.MonitoringLoadingDisks)
                SyncDiskTiles(disks.Count);
            for (int index = 0; index < disks.Count; index++)
                diskTiles[index].Update(disks[index]);
        }
        finally
        {
            disksPending = false;
        }
    }

    private void SyncDiskTiles(int count)
    {
        DiskSection.SuspendLayout();
        diskGrid.SuspendLayout();
        try
        {
            diskStatus.Visible = count == 0;
            diskStatus.Text = Strings.MonitoringNoDisks;
            while (diskTiles.Count > count)
            {
                diskTiles[^1].Dispose();
                diskTiles.RemoveAt(diskTiles.Count - 1);
            }
            ResizeDiskGrid(Math.Max(1, (count + 1) / 2));
            for (int index = diskTiles.Count; index < count; index++)
            {
                var tile = new DiskTile(this);
                diskGrid.Controls.Add(tile, index % 2, index / 2);
                diskTiles.Add(tile);
            }
        }
        finally
        {
            diskGrid.ResumeLayout();
            DiskSection.ResumeLayout();
        }
    }

    private void ResizeDiskGrid(int rows)
    {
        diskGrid.RowCount = rows;
        diskGrid.RowStyles.Clear();
        for (int row = 0; row < rows; row++)
            diskGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, diskRowHeight));
        diskGrid.Height = rows * diskRowHeight;
        DiskSection.Height = DiskSection.Padding.Vertical + Math.Min(rows, 2) * diskRowHeight;
    }

    private static void SetText(Label label, string text)
    {
        if (label.Text != text) label.Text = text;
    }

    private static string FormatPercent(int? value) =>
        value is int percent ? $"{Math.Clamp(percent, 0, 100)}%" : Strings.MonitoringUnavailable;

    private static string FormatCapacity(long bytes)
    {
        const double gibibyte = 1024 * 1024 * 1024;
        return bytes >= gibibyte * 1024 ? $"{bytes / (gibibyte * 1024):0.##} TiB" : $"{bytes / gibibyte:0.#} GiB";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            active = false;
            usageTimer.Dispose();
            disksTimer.Dispose();
            diskIcon.Dispose();
            boldFont.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class ReadingLabel : Label
    {
        public ReadingLabel() => DoubleBuffered = true;
    }

    private sealed class DiskTile : TableLayoutPanel
    {
        private readonly Label name = new ReadingLabel();
        private readonly Label details = new ReadingLabel();
        private readonly Label usage = new ReadingLabel();
        private readonly ToolTip toolTip;

        public DiskTile(MonitoringDisplay owner)
        {
            toolTip = owner.toolTip;
            Dock = DockStyle.Fill;
            BackColor = RForm.buttonSecond;
            Margin = new Padding(owner.tileGap, 0, owner.tileGap, owner.tileGap);
            Padding = owner.tilePadding;
            ColumnCount = 3;
            RowCount = 2;
            ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, owner.diskIconWidth));
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, owner.diskUsageWidth));
            RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            RowStyles.Add(new RowStyle(SizeType.Percent, 50));

            var icon = new PictureBox
            {
                Image = owner.diskIcon, Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.CenterImage,
                Margin = Padding.Empty
            };
            Controls.Add(icon, 0, 0);
            SetRowSpan(icon, 2);

            foreach (var label in new[] { name, details, usage })
            {
                label.Dock = DockStyle.Fill;
                label.Margin = Padding.Empty;
                label.AutoEllipsis = true;
                label.TextAlign = ContentAlignment.MiddleLeft;
            }
            name.Font = owner.boldFont;
            usage.Font = owner.boldFont;
            usage.TextAlign = ContentAlignment.MiddleRight;
            toolTip.SetToolTip(usage, Strings.MonitoringDiskUsage);
            Controls.Add(name, 1, 0);
            SetColumnSpan(name, 2);
            Controls.Add(usage, 2, 1);
            Controls.Add(details, 1, 1);
        }

        public void Update(DiskReading disk)
        {
            string title = string.IsNullOrWhiteSpace(disk.Name) ? string.Format(Strings.MonitoringDiskNumber, disk.Number) : disk.Name.Trim();
            if (name.Text != title)
            {
                name.Text = title;
                AccessibleName = title;
            }
            string temperature = disk.Temperature is int celsius ? TempHelper.FormatTemp(celsius) : Strings.MonitoringUnavailable;
            string freeSpace = disk.TotalBytes > 0
                ? string.Format(Strings.MonitoringDiskFree, FormatCapacity(disk.FreeBytes))
                : Strings.MonitoringCapacityUnavailable;
            string diskIdentity = string.IsNullOrEmpty(disk.Volumes) ? title : $"{title} ({disk.Volumes})";
            if (toolTip.GetToolTip(name) != diskIdentity) toolTip.SetToolTip(name, diskIdentity);
            SetText(details, $"{temperature} · {freeSpace}");
            string activityPercent = FormatPercent(disk.ActivePercent);
            if (usage.Text != activityPercent)
            {
                usage.Text = activityPercent;
                usage.AccessibleName = $"{Strings.MonitoringDiskUsage} {activityPercent}";
            }
        }
    }
}
