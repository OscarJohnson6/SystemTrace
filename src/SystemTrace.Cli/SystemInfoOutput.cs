using System.Globalization;
using SystemTrace.Core.Models;

namespace SystemTrace.Cli;

internal static class SystemInfoOutput
{
    public static void WriteText(TextWriter writer, SystemInfo info)
    {
        var os = info.OperatingSystem;
        TextFormat.Field(writer, "Machine", info.MachineName);
        TextFormat.Field(writer, "Hardware", info.HardwareModel);
        TextFormat.Field(writer, "OS", os.Name);
        TextFormat.Field(writer, "OS version", os.Version);
        TextFormat.Field(writer, "Kernel", os.KernelVersion);
        TextFormat.Field(writer, "Architecture", os.Architecture);
        TextFormat.Field(writer, "CPU", info.Cpu.Model);
        TextFormat.Field(writer, "Logical CPUs", info.Cpu.LogicalProcessorCount.ToString(CultureInfo.InvariantCulture));
        TextFormat.Field(writer, "Memory", TextFormat.Bytes(info.Memory.TotalPhysicalBytes));
        TextFormat.Field(writer, "Collected", info.CollectedAt.ToString("O", CultureInfo.InvariantCulture));
    }
}
