namespace Iris.Core.Assay;

public sealed record AssaySettings
{
    public static AssaySettings Default { get; } = new();

    public int FinderHeight { get; init; } = 480;

    public double FinderTau { get; init; } = 0.1;

    public double PointTau { get; init; } = 0.05;

    public double FieldTau { get; init; } = 0.3;

    public int MostFinds { get; init; } = 3;

    public double ListCutNats { get; init; } = 2.0;

    public double AlarmCutNats { get; init; } = 1.0;

    public double MostBarShare { get; init; } = 1.0;

    public int MostPanelPixels { get; init; } = 4_000_000;

    public int MostCropWidth { get; init; } = 2048;

    public int MostCropHeight { get; init; } = 128;

    public double LeastBarPx { get; init; } = 170.0;

    public double ConfirmSpanMs { get; init; } = 200.0;

    public double SameScanMs { get; init; } = 5_000.0;

    public double FirstLooksMs { get; init; } = 3_000.0;

    public double RereadMs { get; init; } = 1_000.0;

    public double RowCutNats { get; init; } = 3.0;

    public int LeastRowNumber { get; init; } = 100;

    public double RowSame { get; init; } = 0.25;

    public double RowApart { get; init; } = 0.75;

    public int KeptPanelsPerRun { get; init; } = 300;
}
