namespace Iris.Core.Telemetry;

public static class TelemetrySettings
{
    public const int DefaultPort = 2942;

    public const int PortMin = 1024;

    public const int PortMax = 65535;

    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

    public const int MaxMessageBytes = 1024 * 1024;

    public const int BackoffMinMs = 1000;

    public const int BackoffMaxMs = 30000;

    public const int SessionResetMs = 10000;

    public static readonly TimeSpan IdleConnectionTimeout = TimeSpan.FromSeconds(2);

    public const int NoAnswerNoteMs = 6000;

    public const int LookupRetryMs = 5000;

    public const int RejectedRetryMs = 30000;

    public const int SettingsPollMs = 500;

    public const int LogEveryMs = 5000;

    public const int SilentAfterMs = 5000;

    public const int MaxTextChars = 64;

    public const int MaxLongTextChars = 160;

    public const int MaxPlaceNames = 8;

    public const int MaxShieldSides = 8;


    public const int FieldTableEveryMs = 300000;

    public const int FieldMaxFields = 2000;

    public const int FieldMaxDepth = 8;

    public const int FieldMaxNumber = 2047;

    public const int FieldExamples = 8;

    public const int FieldTextChars = 96;

    public const int FieldBytesShown = 32;

    public const int FieldPartsLineMs = 1000;

    public const int FieldPartsRepeatMs = 30000;

    public const int FieldPartSets = 64;

    public const int FieldPartsShown = 32;

    public const int FieldMaxLinesPerRun = 50000;

    public static int BackoffMs(int attempt)
    {
        if (attempt < 0)
            attempt = 0;
        return attempt >= 5 ? BackoffMaxMs : Math.Min(BackoffMinMs << attempt, BackoffMaxMs);
    }
}
