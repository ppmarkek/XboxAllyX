using AllyFlow.Core.Contracts;

namespace AllyFlow.Core.Adlx;

public static class GpuSelection
{
    public const string AmdVendorId = "1002";

    public static bool IsAmd(GpuInfo gpu) =>
        gpu.VendorId.Contains(AmdVendorId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Integrated AMD (vendor 1002) first, then the first AMD GPU, else null.</summary>
    public static GpuInfo? SelectTarget(IReadOnlyList<GpuInfo> gpus) =>
        gpus.FirstOrDefault(g => IsAmd(g) && g.IsIntegrated) ?? gpus.FirstOrDefault(IsAmd);
}
