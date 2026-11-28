using Microsoft.Win32.SafeHandles;
using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace GHelper.Monitoring;

internal static class DiskTemperature
{
    private const uint IoctlStorageQueryProperty = 0x002D1400;
    private const int StorageAdapterTemperatureProperty = 51;
    private const int StorageDeviceTemperatureProperty = 52;
    private const int TemperatureInfoOffset = 24;
    private const int TemperatureInfoSize = 16;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share,
        nint security, FileMode mode, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool DeviceIoControl(SafeFileHandle device, uint code, byte* input, int inputSize,
        byte* output, int outputSize, out int bytesReturned, nint overlapped);

    public static int? Read(uint diskNumber)
    {
        using var disk = CreateFile($@"\\.\PhysicalDrive{diskNumber}", 0, FileShare.ReadWrite,
            0, FileMode.Open, 0, 0);
        if (disk.IsInvalid) return null;
        return ReadProperty(disk, StorageDeviceTemperatureProperty) ?? ReadProperty(disk, StorageAdapterTemperatureProperty);
    }

    private static unsafe int? ReadProperty(SafeFileHandle disk, int property)
    {
        Span<byte> query = stackalloc byte[12];
        query.Clear();
        BinaryPrimitives.WriteInt32LittleEndian(query, property);
        Span<byte> result = stackalloc byte[512];
        int count;
        fixed (byte* input = query, output = result)
        {
            if (!DeviceIoControl(disk, IoctlStorageQueryProperty, input, query.Length, output, result.Length,
                out count, 0) || count < TemperatureInfoOffset + TemperatureInfoSize)
                return null;
        }

        int sensors = BinaryPrimitives.ReadUInt16LittleEndian(result[12..]);
        int? firstValid = null;
        for (int index = 0; index < sensors; index++)
        {
            int offset = TemperatureInfoOffset + index * TemperatureInfoSize;
            if (offset + TemperatureInfoSize > count) break;
            int temperature = BinaryPrimitives.ReadInt16LittleEndian(result[(offset + 2)..]);
            if (temperature == short.MinValue) continue;
            int sensorIndex = BinaryPrimitives.ReadUInt16LittleEndian(result[offset..]);
            if (sensorIndex == 0) return temperature;
            firstValid ??= temperature;
        }
        return firstValid;
    }
}
