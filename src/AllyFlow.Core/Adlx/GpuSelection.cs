using AllyFlow.Core.Contracts;

namespace AllyFlow.Core.Adlx;

/// <summary>
/// Optional capability of an <see cref="IFluidMotionController"/>: a stable adapter id (ADLX UniqueId) so a
/// journaled session can find the same GPU after sleep/re-enumeration even if indices shift.
/// </summary>
public interface IGpuIdentityProvider
{
    int? GetGpuUniqueId(int gpuIndex);
}

public static class GpuSelection
{
    public const string AmdVendorId = "1002";

    public static bool IsAmd(GpuInfo gpu) =>
        gpu.VendorId.Contains(AmdVendorId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Integrated AMD (vendor 1002) first, then the first AMD GPU, else null.</summary>
    public static GpuInfo? SelectTarget(IReadOnlyList<GpuInfo> gpus) =>
        gpus.FirstOrDefault(g => IsAmd(g) && g.IsIntegrated) ?? gpus.FirstOrDefault(IsAmd);
}
