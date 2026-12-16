using System.Diagnostics;
using Microsoft.Win32;

namespace ZHome;

/// <summary>Graphics memory of the biggest adapter, from Windows' own counters (no admin, no driver library).</summary>
static class GpuMemory
{
    static readonly double TotalGb = ReadTotal();

    /// <summary>"13.4 / 16 GB", or "" when Windows doesn't report it.</summary>
    public static string Read()
    {
        try
        {
            var data = new PerformanceCounterCategory("GPU Adapter Memory").ReadCategory()["Dedicated Usage"];
            double used = data == null ? 0 : data.Values.Cast<InstanceData>().Max(i => (double)i.RawValue) / (1 << 30);
            return TotalGb > 0 ? $"{used:0.0} / {TotalGb:0} GB" : $"{used:0.0} GB";
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return ""; }
    }

    static double ReadTotal()
    {
        double best = 0;
        using var adapters = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        foreach (var name in adapters?.GetSubKeyNames() ?? [])
            try
            {
                using var key = adapters!.OpenSubKey(name);
                if (key?.GetValue("HardwareInformation.qwMemorySize") is long bytes) best = Math.Max(best, bytes / (double)(1 << 30));
            }
            catch (System.Security.SecurityException) { } // the "Properties" subkey is off limits
        return best;
    }
}
