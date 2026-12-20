using Iris.Core.Config;

namespace Iris.Core.Mining;

public sealed record MiningSettings
{
    public static MiningSettings Default { get; } = new();

    public double LockHz { get; init; } = 12.0;

    public double HoldMs { get; init; } = 1000.0;

    public int OffTableReads { get; init; } = 2;

    public int ChangeReads { get; init; } = 2;

    public double PixelMinMarginNats { get; init; } = 1.5;

    public int MaxDigits { get; init; } = 7;

    public double FinderTau { get; init; } = 0.15;

    public double HasNumberTau { get; init; } = 0.1;

    public double EndTau { get; init; } = 0.2;

    public double EndSecondTau { get; init; } = 0.1;

    public int HalveFromHeight { get; init; } = 4320;

    public int FinderPadMaxPx { get; init; } = 128;

    public double PinBoxShare { get; init; } = 1.0;

    public double PinBoxLeftPins { get; init; } = 0.44;

    public double PinBoxRightPins { get; init; } = 2.6;

    public int ReadMaxPixels { get; init; } = 400000;

    public double TwoReadsShare { get; init; } = 0.20;

    public double ThreeReadsShare { get; init; } = 0.50;

    public int SearchReads(double share) => share >= ThreeReadsShare ? 3 : share >= TwoReadsShare ? 2 : 1;

    public double SearchLeft { get; init; } = 0.0;

    public double SearchRight { get; init; } = 1.0;

    public double SearchTop { get; init; } = 0.0;

    public double SearchBottom { get; init; } = 1.0;

    public double TrackWidth { get; init; } = 640.0;

    public double TrackHeight { get; init; } = 320.0;

    public double TrackNormalHz { get; init; } = 40.0;

    public double TrackHighHz { get; init; } = 60.0;

    public double TrackUltraHz { get; init; } = 90.0;

    public double TrackMaxHz(CpuUsage usage) => usage switch
    {
        CpuUsage.High => TrackHighHz,
        CpuUsage.Ultra => TrackUltraHz,
        _ => TrackNormalHz,
    };

    public double ReadNormalHz { get; init; } = 20.0;

    public double ReadHighHz { get; init; } = 30.0;

    public double ReadUltraHz { get; init; } = 40.0;

    public double ReadMaxHz(CpuUsage usage) => usage switch
    {
        CpuUsage.High => ReadHighHz,
        CpuUsage.Ultra => ReadUltraHz,
        _ => ReadNormalHz,
    };

    public double LockRateStepHz { get; init; } = 5.0;

    public double CpuTraceMs { get; init; } = 1000.0;

    public double PoseMinCutoffHz { get; init; } = 1.0;

    public double PoseBeta { get; init; } = 0.01;

    public double PoseSizeMinCutoffHz { get; init; } = 0.5;

    public double PoseSizeBeta { get; init; } = 0.02;

    public double PoseResetMs { get; init; } = 300.0;

    public int InkRefLooks { get; init; } = 10;

    public double InkLengthChangeShare { get; init; } = 0.08;

    public double InkMinContrast { get; init; } = 40.0;

    public double InkWeightMinShare { get; init; } = 0.6;

    public double InkWeightMaxShare { get; init; } = 1.6;

    public double InkMaxShiftLines { get; init; } = 0.5;

    public double LabelSizeHoldShare { get; init; } = 0.25;

    public int LabelSizeSettleLooks { get; init; } = 10;

    public int LabelSizeMedianLooks { get; init; } = 9;

    public int LabelSizeBeyondLooks { get; init; } = 4;

    public double LabelGlideMs { get; init; } = 150.0;

    public double LabelSnapHoldPx { get; init; } = 0.75;

    public double HudElevationDegrees { get; init; } = 18.25;

    public double FovGlideMs { get; init; } = 1000.0;

    public double DefaultFovDegrees { get; init; } = 70.0;

    public double LabelDeadBandPx { get; init; } = 3.0;

    public int LabelMedianLooks { get; init; } = 3;

    public int LabelSlowLooks { get; init; } = 5;

    public double LabelSlowMs { get; init; } = 100.0;

    public double LabelArrivePx { get; init; } = 0.5;

    public double LabelFastPx { get; init; } = 8.0;

    public int LabelFastLooks { get; init; } = 4;

    public double LabelFastMinSpeed { get; init; } = 0.1;

    public double LabelFastHoldMs { get; init; } = 30.0;

    public double LabelLeadMaxMs { get; init; } = 100.0;

    public double LabelLeadMaxLines { get; init; } = 8.0;

    public double LabelNumberLostMs { get; init; } = 200.0;

    public double LabelBoxLostMs { get; init; } = 100.0;

    public double TrackMinScore { get; init; } = 0.4;

    public double MinDigitPx { get; init; } = 4.0;

    public double TrackGateLines { get; init; } = 8.0;

    public double TrackGateGrowPxPerMs { get; init; } = 3.0;

    public double LabelFitMaxLines { get; init; } = 1.0;

    public double TrackSizeRatio { get; init; } = 1.6;

    public double TrackRequestMs { get; init; } = 250.0;

    public double LabelGapLines { get; init; } = 1.2;

    public double LabelPadXLines { get; init; } = 0.5;

    public double LabelPadYLines { get; init; } = 0.25;

    public byte LabelBackAlpha { get; init; } = 0x80;

    public double ColourBlend { get; init; } = 0.3;

    public int ColourStep { get; init; } = 12;

    public double ColourUpdateMs { get; init; } = 250.0;

    public double MinContrast { get; init; } = 3.0;

    public int KeptCropsPerRun { get; init; } = 2000;

    public double CropUnsureGapMs { get; init; } = 500.0;

    public double CropSteadyGapMs { get; init; } = 2000.0;

    public double CropHardGapMs { get; init; } = 2000.0;

    public double CropSizeShare { get; init; } = 0.25;

    public int CropSizeLooks { get; init; } = 15;

    public double CropMissWithinMs { get; init; } = 100.0;

    public int LossStreakReads { get; init; } = 3;

    public int LossAfterReads { get; init; } = 2;

    public double LossCropMarginLines { get; init; } = 1.0;

    public double LossCooldownMs { get; init; } = 10000.0;
}
