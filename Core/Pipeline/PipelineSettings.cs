namespace Iris.Core.Pipeline;

public sealed record PipelineSettings
{
    public static PipelineSettings Default { get; } = new();

    public double ScanHz { get; init; } = 4.0;

    public double PlateHz { get; init; } = 12.0;

    public int MaxReadsPerTick { get; init; } = 10;

    public int ConfirmReads { get; init; } = 3;

    public double ConfirmSpanMs { get; init; } = 150.0;

    public int ConfirmWindowReads { get; init; } = 3;

    public double StableWidthLines { get; init; } = 0.3;

    public double StableWidthMinPx { get; init; } = 2.0;

    public int StopReads { get; init; } = 3;

    public int LabelReads { get; init; } = 2;

    public double LabelRowsApartMs { get; init; } = 150.0;

    public double LabelOneRowApartMs { get; init; } = 60.0;

    public double LabelWithinMs { get; init; } = 30_000.0;

    public double LabelHoldMs { get; init; } = 3000.0;

    public int WrappedRowLetters { get; init; } = 17;

    public double ConfirmedReadHz { get; init; } = 4.0;

    public double DisputedReadHz { get; init; } = 12.0;

    public int UnnamedFastReads { get; init; } = 3;

    public double UnnamedReadHz { get; init; } = 4.0;

    public double PixelNameMinMarginNats { get; init; } = 5.0;

    public double PixelDistanceMinMarginNats { get; init; } = 5.0;

    public double PixelWindowWidthLines { get; init; } = 27.0;

    public double PixelWindowAboveLines { get; init; } = 7.5;

    public double PixelWindowBelowLines { get; init; } = 3.0;

    public double PixelMatchCentreLines { get; init; } = 1.5;

    public double PixelMatchTopLines { get; init; } = 1.0;

    public double PixelMatchHeightShare { get; init; } = 0.4;

    public int FinderBirthsPerPass { get; init; } = 3;

    public double BirthCropHoldMs { get; init; } = 150.0;

    public double UnsureLetterMarginNats { get; init; } = 2.0;

    public double StrongLetterMarginNats { get; init; } = 5.0;

    public int StrongDisproofLetters { get; init; } = 3;

    public double DisputeEndMs { get; init; } = 500.0;

    public int UnconfirmedCheckFails { get; init; } = 2;

    public int ConfirmedCheckFails { get; init; } = 2;

    public int ConfirmedNoTrackChecks { get; init; } = 3;

    public double StoppedTrackHz { get; init; } = 24.0;

    public double SearchBaseLines { get; init; } = 2.5;

    public double SearchGrowLinesPerSec { get; init; } = 6.0;

    public double SearchMaxLines { get; init; } = 12.0;

    public double LostAfterMs { get; init; } = 100.0;

    public double LostSearchGrowLinesPerSec { get; init; } = 30.0;

    public double LostSearchMaxLines { get; init; } = 10.0;

    public int MaxPatchPixels { get; init; } = 150000;

    public int MaxTickPixels { get; init; } = 400000;

    public const double PixelReferenceHeight = 1440.0;

    public long PatchPixelsAt(int windowHeight) => ScaledArea(MaxPatchPixels, windowHeight);

    public long TickPixelsAt(int windowHeight) => ScaledArea(MaxTickPixels, windowHeight);

    private static long ScaledArea(int pixels, int windowHeight)
    {
        if (windowHeight <= 0)
            return pixels;
        var scale = windowHeight / PixelReferenceHeight;
        return Math.Max(1L, (long)Math.Round(pixels * scale * scale));
    }

    public double MaxPatchWindowShare { get; init; } = 0.10;

    public double VelocityGain { get; init; } = 0.3;

    public double MaxSpeedLinesPerMs { get; init; } = 0.33;

    public double MaxLookAheadMs { get; init; } = 400.0;

    public double VelocityWindowMs { get; init; } = 0.0;

    public double VelocityWindowFrames { get; init; } = 5.0;

    public double VelocityWindowMinMs { get; init; } = 60.0;

    public double LostAfterFrames { get; init; } = 6.0;

    public double LostAfterMinMs { get; init; } = 100.0;

    public double LostAfterMaxMs { get; init; } = 250.0;

    public double LookAheadFrames { get; init; } = 6.0;

    public double LookAheadMinMs { get; init; } = 100.0;

    public double PredictionErrorGain { get; init; } = 2.0;

    public double PredictionErrorSmoothing { get; init; } = 0.5;

    public double BracketKeepAfterLostMs { get; init; } = 50.0;

    public double BracketKeepMaxMs { get; init; } = 500.0;

    public double RenderLookAheadMaxMs { get; init; } = 120.0;

    public PipelineSettings Adapt(double frameIntervalMs)
    {
        if (!(frameIntervalMs > 0.0) || !double.IsFinite(frameIntervalMs))
            return this;
        return this with
        {
            VelocityWindowMs = Math.Max(VelocityWindowMinMs, VelocityWindowFrames * frameIntervalMs),
            LostAfterMs = LostAfterAt(frameIntervalMs),
            MaxLookAheadMs = Math.Clamp(LookAheadFrames * frameIntervalMs, Math.Min(LookAheadMinMs, MaxLookAheadMs), MaxLookAheadMs),
        };
    }

    public double LostAfterAt(double frameIntervalMs) =>
        frameIntervalMs > 0.0 && double.IsFinite(frameIntervalMs)
            ? Math.Clamp(LostAfterFrames * frameIntervalMs, LostAfterMinMs, Math.Max(LostAfterMinMs, LostAfterMaxMs))
            : LostAfterMs;

    public double BracketKeepAt(double frameIntervalMs) => LostAfterAt(frameIntervalMs) + BracketKeepAfterLostMs;

    public double MaxLoopGapMs { get; init; } = 250.0;

    public double CheckMarginLines { get; init; } = 3.0;

    public int ReadMarginPx { get; init; } = 8;

    public double LineHeightTolerance { get; init; } = 0.3;

    public double ClaimedOverlap { get; init; } = 0.3;

    public double ClaimedOverlapCheck { get; init; } = 0.5;

    public double ScanCenterX { get; init; } = 0.5;

    public double ScanCenterY { get; init; } = 0.40;

    public int MaxTrackedMarkers { get; init; } = 48;

    public int MaxConfirmedPlates { get; init; } = 12;

    public double ConfirmedCapMarginLines { get; init; } = 2.0;

    public int BirthPauseUndecided { get; init; } = 2;

    public double BirthDecideMs { get; init; } = 1000.0;

    public int FollowEvery { get; init; } = 4;

    public double FollowMarginLines { get; init; } = 1.0;

    public double FollowMinScore { get; init; } = 0.8;

    public double FollowMaxDrop { get; init; } = 0.1;

    public double FollowMaxAgeMs { get; init; } = 250.0;

    public double FollowJumpLines { get; init; } = 0.75;

    public double FollowCarryLines { get; init; } = 0.15;

    public double FollowCarryPull { get; init; } = 0.2;

    public int FollowCutMinWidthPx { get; init; } = 8;

    public int FollowCutMinHeightPx { get; init; } = 4;

    public double FollowCutMinShare { get; init; } = 0.5;

    public double StoppedFollowAboveLines { get; init; } = 1.25;

    public double StoppedFollowPadLines { get; init; } = 0.25;

    public double StoppedRecutMinScore { get; init; } = 0.9;

    public PipelineSettings WithPixelPath() =>
        this with { ReadBacked = true, NewbornMissEnds = true };

    public int OffsetMedianReads { get; init; } = 5;

    public double OffsetMoveMinPx { get; init; } = 0.5;

    public bool FinderVotes { get; init; } = true;

    public double FinderLostLookMs { get; init; } = 250.0;

    public bool NewbornMissEnds { get; init; }

    public double NewbornGateScale { get; init; } = 1.41;

    public double VoteRead { get; init; } = 1.0;

    public double VoteShape { get; init; }

    public double VoteAgree { get; init; } = 0.5;

    public double VoteCapFrame { get; init; } = 1.0;

    public double VoteDecayMs { get; init; } = 1000.0;

    public double VoteHide { get; init; } = 1.5;

    public double VoteShow { get; init; } = 0.75;

    public double VoteWiderLines { get; init; } = 1.0;

    public int MaxPlateReadHistory { get; init; } = 8;

    public int DuplicateWindowTicks { get; init; } = 3;

    public int IgnoredReadsLimit { get; init; } = 20;

    public double RequestMinMs { get; init; } = 10.0;

    public double RequestMaxMs { get; init; } = 100.0;

    public double FirstRequestMs { get; init; } = 100.0;

    public double ExpiryIntervalFactor { get; init; } = 2.5;

    public double RequestCapMs { get; init; } = 250.0;

    public double FirstRegionMarginLines { get; init; } = 5.0;

    public double ReadRequestMs { get; init; } = 83.0;

    public double ReadPendingMaxMs { get; init; } = 250.0;

    public double ScanRequestMs { get; init; } = 250.0;

    public double FreshnessMinMs { get; init; } = 60.0;

    public double FreshnessMaxMs { get; init; } = 150.0;

    public double PanelStaleMs { get; init; } = 5000.0;

    public double DiagnosticKeepMs { get; init; } = 1000.0;

    public int DiagnosticMaxEntries { get; init; } = 8;

    public double PanelKeepMaxMs { get; init; } = 30000.0;

    public double FreshnessIntervalFactor { get; init; } = 3.0;

    public int TrackingTimesKept { get; init; } = 64;

    public int MaxSessionMemory { get; init; } = 64;

    public double NewMarkerOverlap { get; init; } = 0.2;

    public double DuplicateNameReachLines { get; init; } = 16.0;

    public double LostDuplicateEndMs { get; init; } = 1000.0;

    public double PatchPadPx { get; init; } = 8.0;

    public double PatchMinWidthPx { get; init; } = 40.0;

    public double PatchSpeedGrowLines { get; init; } = 1.5;

    public double CropHalfWidthPx { get; init; } = 110.0;

    public double CropHalfWidthLines { get; init; } = 3.0;

    public double CropSlackPx { get; init; } = 12.0;

    public double CropAboveLines { get; init; } = 7.0;

    public double CropBelowLines { get; init; } = 2.0;

    public double TrackedLineOverlap { get; init; } = 0.3;

    public double TrackedLineOffsetLines { get; init; } = 0.5;

    public const double TickSlackMs = 1.0;

    public const double TickSlackFraction = 0.15;

    public static double SlackMs(double periodMs) => Math.Max(TickSlackMs, periodMs * TickSlackFraction);

    public double MatchSlackPx { get; init; } = 2.0;

    public double LineHeightMinTolerancePx { get; init; } = 2.0;

    public double MissCost { get; init; } = 3.0;

    public int MovedUnseenMissedFrames { get; init; } = 1;

    public bool ReadBacked { get; init; }

    public double ReadBackedMs { get; init; } = 1000.0;

    public int ReadBackedDisagreeReads { get; init; } = 12;

    public double CheckSkipAgreedMs { get; init; } = 1000.0;

    public int ReadCropsPerPlate { get; init; } = 6;

    public int ReadCropsPerRun { get; init; } = 600;

    public int ReadCropsUnknownPerRun { get; init; } = 80;

    public int UnknownReadDistance { get; init; } = 2;

    public int VerifiedCropsPerName { get; init; } = 4;

    public int VerifiedCropsPerRun { get; init; } = 800;

    public int LossGroupsPerFolder { get; init; } = 1000;

    public double MinTemplateSpread { get; init; } = 6.0;

    public int ScanReadWaitMs { get; init; } = 500;

    public int AssayWindowMisses { get; init; } = 3;

    public double AssayWindowFirstRetryMs { get; init; } = 1_000.0;

    public double AssayWindowRetryMs { get; init; } = 10_000.0;

    public string? Validate()
    {
        if (!(ScanHz > 0 && PlateHz >= ScanHz))
            return "ScanHz must be above 0 and at most PlateHz.";
        if (MaxReadsPerTick < 1 || ConfirmReads < 1 || StopReads < 1 || UnconfirmedCheckFails < 1 || ConfirmedCheckFails < 1 || ConfirmedNoTrackChecks < 1 || IgnoredReadsLimit < 1)
            return "The read and check counts must be at least 1.";
        if (!(ConfirmedReadHz > 0 && DisputedReadHz >= ConfirmedReadHz && DisputedReadHz <= PlateHz) || !(UnsureLetterMarginNats >= 0)
            || !(StrongLetterMarginNats > 0) || StrongDisproofLetters < 1 || !(DisputeEndMs > 0))
            return "The identity reads need 0 < ConfirmedReadHz <= DisputedReadHz <= PlateHz, a margin of at least 0, a strong-read margin above 0 and at least 1 strong letter and a dispute end above 0.";
        if (LabelReads < 1 || WrappedRowLetters < 1 || !(LabelHoldMs >= 0) || !(LabelOneRowApartMs >= 0) || !(LabelRowsApartMs >= LabelOneRowApartMs) || !(LabelWithinMs > LabelRowsApartMs))
            return "The label rule needs LabelReads and WrappedRowLetters of at least 1, no negative LabelHoldMs and 0 <= LabelOneRowApartMs <= LabelRowsApartMs < LabelWithinMs.";
        if (ConfirmSpanMs < 0 || StableWidthLines < 0 || !(StoppedTrackHz > 0))
            return "ConfirmSpanMs and StableWidthLines must not be negative and StoppedTrackHz must be above 0.";
        if (!(LostAfterMs >= 0 && MaxPatchPixels >= 1 && MaxTickPixels >= 1 && MaxPatchWindowShare > 0 && MaxPatchWindowShare <= 1))
            return "LostAfterMs must not be negative, the pixel caps must be at least 1 and the window share of a patch in (0, 1].";
        if (!(LostSearchGrowLinesPerSec >= 0 && LostSearchMaxLines >= 0))
            return "The lost search settings must not be negative.";
        if (!(LostDuplicateEndMs > 0))
            return "LostDuplicateEndMs must be above 0.";
        if (!(ReadPendingMaxMs > 0))
            return "ReadPendingMaxMs must be above 0.";
        if (UnnamedFastReads < 1 || !(UnnamedReadHz > 0 && UnnamedReadHz <= PlateHz) || !(PixelNameMinMarginNats >= 0) || !(PixelDistanceMinMarginNats >= 0) || !(PixelWindowWidthLines > 0)
            || !(PixelWindowAboveLines > 0) || !(PixelWindowBelowLines > 0) || !(PixelMatchCentreLines >= 0) || !(PixelMatchTopLines >= 0) || !(PixelMatchHeightShare >= 0))
            return "The pixel read path needs UnnamedFastReads >= 1, 0 < UnnamedReadHz <= PlateHz, a margin of at least 0 and positive window and match sizes.";
        if (MaxConfirmedPlates < 1 || !(ConfirmedCapMarginLines >= 0) || BirthPauseUndecided < 1 || !(BirthDecideMs > 0))
            return "MaxConfirmedPlates and BirthPauseUndecided must be at least 1, ConfirmedCapMarginLines at least 0 and BirthDecideMs above 0.";
        if (!(FollowCarryLines >= 0) || !(FollowCarryPull >= 0 && FollowCarryPull <= 1))
            return "FollowCarryLines must not be negative and FollowCarryPull must lie in [0, 1].";
        if (FollowEvery < 1 || !(FollowMarginLines >= 0) || !(FollowMinScore > 0 && FollowMinScore <= 1) || !(FollowMaxDrop >= 0) || !(FollowMaxAgeMs > 0) || !(FollowJumpLines > 0))
            return "The template follow needs FollowEvery >= 1, FollowMinScore in (0, 1], a positive age and jump limit and no negative margin or drop.";
        if (!(StoppedFollowAboveLines >= 0) || !(StoppedFollowPadLines >= 0) || !(StoppedRecutMinScore > 0 && StoppedRecutMinScore <= 1))
            return "The stopped template follow needs no negative box size and StoppedRecutMinScore in (0, 1].";
        if (!(VoteRead > 0) || !(VoteShape >= 0 && VoteShape <= VoteRead) || !(VoteAgree >= 0 && VoteAgree < VoteRead) || !(VoteCapFrame > 0) || !(VoteDecayMs > 0)
            || !(VoteShow >= 0 && VoteShow < VoteHide) || !(VoteWiderLines >= 0) || !(FinderLostLookMs > 0))
            return "The finder tracking votes need VoteRead > 0, 0 <= VoteShape <= VoteRead, 0 <= VoteAgree < VoteRead, a positive frame cap and decay, 0 <= VoteShow < VoteHide and no negative width.";
        if (!(NewbornGateScale >= 1))
            return "NewbornGateScale must be at least 1.";
        if (OffsetMedianReads < 1 || !(OffsetMoveMinPx >= 0))
            return "OffsetMedianReads must be at least 1 and OffsetMoveMinPx not negative.";
        if (!(ReadBackedMs > 0) || ReadBackedDisagreeReads < 1 || !(CheckSkipAgreedMs >= 0))
            return "The read-backed bracket needs ReadBackedMs above 0, ReadBackedDisagreeReads at least 1 and no negative check skip time.";
        if (FinderBirthsPerPass < 1 || !(BirthCropHoldMs >= 0))
            return "FinderBirthsPerPass must be at least 1 and BirthCropHoldMs at least 0.";
        if (!(BracketKeepAfterLostMs >= 0) || Math.Max(LostAfterMs, LostAfterMaxMs) + BracketKeepAfterLostMs > BracketKeepMaxMs || BracketKeepMaxMs > LostDuplicateEndMs)
            return "BracketKeepAfterLostMs must not be negative, the longest lost time plus it must not exceed BracketKeepMaxMs, and BracketKeepMaxMs must not exceed LostDuplicateEndMs: two lost markers with one name would both draw a bracket.";
        if (MaxTrackedMarkers < 1 || MaxPlateReadHistory < ConfirmReads || MaxPlateReadHistory < StopReads || ConfirmWindowReads < ConfirmReads || MaxPlateReadHistory < ConfirmWindowReads
            || (ConfirmWindowReads - 1) * 1000.0 / PlateHz < ConfirmSpanMs - 1e-6)
            return "MaxTrackedMarkers must be at least 1, and the read history must hold the reads of a decision.";
        if (!(VelocityWindowMs >= 0 && VelocityWindowFrames > 0 && VelocityWindowMinMs > 0 && LostAfterFrames > 0 && LostAfterMinMs >= 0 && LostAfterMaxMs >= LostAfterMinMs
              && LookAheadFrames > 0 && LookAheadMinMs >= 0 && PredictionErrorGain >= 0 && PredictionErrorSmoothing > 0 && PredictionErrorSmoothing <= 1
              && RenderLookAheadMaxMs >= 0))
            return "The adaptive tracking settings must be positive (the error smoothing at most 1) and the lost-time limits in order.";
        if (!(MovedUnseenMissedFrames >= 0 && MaxSpeedLinesPerMs > 0 && MissCost > 1 && LossGroupsPerFolder >= 0))
            return "MovedUnseenMissedFrames and LossGroupsPerFolder must not be negative, MaxSpeedLinesPerMs must be above 0 and MissCost above 1.";
        return null;
    }
}
