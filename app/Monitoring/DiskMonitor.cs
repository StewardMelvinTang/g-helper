using GHelper.Helpers;
using System.Globalization;
using System.Management;

namespace GHelper.Monitoring;

internal sealed record DiskReading(
    uint Number, string Name, string Volumes, long TotalBytes, long FreeBytes, int? Temperature, int? ActivePercent);

internal sealed class DiskMonitor
{
    private const string StorageNamespace = @"root\Microsoft\Windows\Storage";
    private const int DetailsIntervalMs = 10000;
    private List<DiskReading> disks = new();
    private Dictionary<uint, (ulong Idle, ulong Time)> counters = new();
    private long lastDetails = -DetailsIntervalMs;

    public IReadOnlyList<DiskReading> Read()
    {
        long now = Environment.TickCount64;
        if (now - lastDetails >= DetailsIntervalMs)
        {
            disks = ReadDetails();
            lastDetails = now;
        }

        var previous = counters;
        counters = ReadCounters();
        return disks.Select(disk => disk with
        {
            ActivePercent = previous.TryGetValue(disk.Number, out var before)
                && counters.TryGetValue(disk.Number, out var after)
                && after.Time > before.Time && after.Idle >= before.Idle
                    ? (int)Math.Clamp(Math.Round(100 - 100.0 * (after.Idle - before.Idle) / (after.Time - before.Time)), 0, 100)
                    : null
        }).ToArray();
    }

    private static List<DiskReading> ReadDetails()
    {
        var volumes = ReadVolumes();
        var disks = new List<DiskReading>();
        try
        {
            using var query = new ManagementObjectSearcher(StorageNamespace, "SELECT * FROM MSFT_Disk");
            using var results = query.Get();
            foreach (ManagementObject disk in results)
            {
                using (disk)
                {
                    if (disk["Number"] is not uint number) continue;
                    var letters = volumes[number].Order().ToArray();
                    long total = 0;
                    long free = 0;
                    foreach (string letter in letters)
                    {
                        try
                        {
                            var drive = new DriveInfo(letter);
                            long driveTotal = drive.TotalSize;
                            long driveFree = drive.TotalFreeSpace;
                            total += driveTotal;
                            free += driveFree;
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                    disks.Add(new DiskReading(number, (string?)disk["FriendlyName"] ?? "", string.Join("  ", letters),
                        total, free, DiskTemperature.Read(number) ?? ReadReliabilityTemperature(disk), null));
                }
            }
        }
        catch (ManagementException) { }
        catch (UnauthorizedAccessException) { }

        return disks.OrderBy(disk => disk.Number).ToList();
    }

    private static ILookup<uint, string> ReadVolumes()
    {
        var volumes = new HashSet<(uint Number, string Letter)>();
        try
        {
            using var query = new ManagementObjectSearcher(StorageNamespace, "SELECT DiskNumber, DriveLetter FROM MSFT_Partition");
            using var results = query.Get();
            foreach (ManagementObject partition in results)
            {
                using (partition)
                {
                    if (partition["DiskNumber"] is not uint number) continue;
                    string? letter = partition["DriveLetter"]?.ToString();
                    if (letter is { Length: 1 } && char.IsAsciiLetter(letter[0]))
                        volumes.Add((number, letter + ":"));
                }
            }
        }
        catch (ManagementException) { }
        catch (UnauthorizedAccessException) { }

        return volumes.ToLookup(volume => volume.Number, volume => volume.Letter);
    }

    private static Dictionary<uint, (ulong Idle, ulong Time)> ReadCounters()
    {
        var counters = new Dictionary<uint, (ulong Idle, ulong Time)>();
        try
        {
            using var query = new ManagementObjectSearcher(
                "SELECT Name, PercentIdleTime, PercentIdleTime_Base FROM Win32_PerfRawData_PerfDisk_PhysicalDisk");
            using var results = query.Get();
            foreach (ManagementObject disk in results)
            {
                using (disk)
                {
                    if (disk["Name"] is not string name) continue;
                    var numberText = name.AsSpan();
                    int separator = numberText.IndexOf(' ');
                    if (separator >= 0) numberText = numberText[..separator];
                    if (uint.TryParse(numberText, NumberStyles.None, CultureInfo.InvariantCulture, out uint number)
                        && disk["PercentIdleTime"] is ulong idle && disk["PercentIdleTime_Base"] is ulong time)
                        counters[number] = (idle, time);
                }
            }
        }
        catch (ManagementException) { }
        catch (UnauthorizedAccessException) { }

        return counters;
    }

    private static int? ReadReliabilityTemperature(ManagementObject disk)
    {
        try
        {
            using var readings = disk.GetRelated("MSFT_StorageReliabilityCounter", "MSFT_DiskToStorageReliabilityCounter",
                null, null, null, null, false, null);
            foreach (ManagementObject reading in readings)
            {
                using (reading)
                {
                    if (reading["Temperature"] is byte temperature && temperature > 0) return temperature;
                }
            }
        }
        catch (ManagementException) { }
        catch (UnauthorizedAccessException) { }
        catch (InvalidOperationException) { }

        return null;
    }
}
