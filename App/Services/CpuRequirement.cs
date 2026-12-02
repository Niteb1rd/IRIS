using System.Runtime.Intrinsics.X86;

namespace Iris.App.Services;

internal static class CpuRequirement
{
    public static bool IsMet => Avx2.IsSupported;

    public const string Message = "IRIS needs a processor with AVX2, as Star Citizen does. This PC's processor does not report it.\n\nIRIS will close now.";
}
