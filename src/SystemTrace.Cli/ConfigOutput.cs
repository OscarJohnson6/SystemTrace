using System.Globalization;
using SystemTrace.Core.Models;

namespace SystemTrace.Cli;

internal static class ConfigOutput
{
    public static void WriteText(TextWriter writer, ConfigurationSnapshot snapshot)
    {
        SystemInfoOutput.WriteText(writer, snapshot.System);
        writer.WriteLine();

        var firmware = snapshot.Firmware;
        TextFormat.Field(writer, "Firmware", firmware is null
            ? null
            : Join(firmware.Vendor, firmware.Version, firmware.ReleaseDate is { } date ? $"({TextFormat.Date(date)})" : null));

        var totalBytes = snapshot.MemoryModules.Aggregate(0UL, (sum, m) => sum + (m.CapacityBytes ?? 0));
        TextFormat.Field(writer, "Memory", snapshot.MemoryModules.Count == 0
            ? null
            : $"{snapshot.MemoryModules.Count} module(s), {TextFormat.Bytes(totalBytes)} total");
        foreach (var module in snapshot.MemoryModules)
        {
            writer.WriteLine($"  {module.Slot ?? "?",-16} {DescribeModule(module)}");
        }

        TextFormat.Field(writer, "GPU", snapshot.Gpus.Count == 0 ? null : $"{snapshot.Gpus.Count} adapter(s)");
        foreach (var gpu in snapshot.Gpus)
        {
            var driver = gpu.VendorDriverVersion is null
                ? gpu.DriverVersion
                : $"{gpu.VendorDriverVersion} ({gpu.DriverVersion})";
            var dated = gpu.DriverDate is { } d ? $"dated {TextFormat.Date(d)}" : null;
            writer.WriteLine($"  {gpu.Name ?? TextFormat.Unavailable}: driver {driver ?? TextFormat.Unavailable} {dated}".TrimEnd());
        }
    }

    private static string DescribeModule(MemoryModule module)
    {
        var running = module.ConfiguredSpeedMts is { } configured
            ? string.Create(CultureInfo.InvariantCulture, $"running {configured} MT/s")
            : "running speed unavailable";
        // Only worth showing when it disagrees with the running speed; it is not a reliable rating.
        var smbios = module.SmbiosSpeedMts is { } s && s != module.ConfiguredSpeedMts
            ? string.Create(CultureInfo.InvariantCulture, $"(SMBIOS speed {s})")
            : null;
        var voltage = module.ConfiguredVoltageMillivolts is { } mv
            ? string.Create(CultureInfo.InvariantCulture, $"{mv} mV as reported")
            : null;

        return Join(module.MemoryType, TextFormat.Bytes(module.CapacityBytes), running, smbios, voltage, module.Manufacturer, module.PartNumber)
            ?? TextFormat.Unavailable;
    }

    private static string? Join(params string?[] parts)
    {
        var present = parts.Where(p => !string.IsNullOrEmpty(p)).ToList();
        return present.Count == 0 ? null : string.Join(' ', present);
    }
}
