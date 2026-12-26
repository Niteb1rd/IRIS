using Iris.Core.Overlay;

namespace Iris.Core.Telemetry;

public enum PassphraseState
{
    Found,

    Missing,

    Invalid,

    NoFile,
}

public readonly record struct PassphraseLookup(PassphraseState State, string? Value)
{
    public override string ToString() => State.ToString();
}

public static class TelemetryPassphrase
{
    public const string AttributeName = "GameTelemetryPassphrase";

    public const int MaxLength = 128;

    public static bool IsIn(string text, string passphrase, int maxChars)
    {
        if (passphrase.Length == 0)
            return false;
        var sought = passphrase.Length > maxChars ? passphrase[..maxChars] : passphrase;
        return text.Contains(sought, StringComparison.Ordinal);
    }

    public static PassphraseLookup Parse(string? xmlText)
    {
        if (string.IsNullOrWhiteSpace(xmlText))
            return new PassphraseLookup(PassphraseState.NoFile, null);
        if (!StarCitizenDisplaySettings.TryFindAttribute(xmlText, AttributeName, out var value) || value is null)
            return new PassphraseLookup(PassphraseState.Missing, null);

        var trimmed = value.Trim();
        if (trimmed.Length == 0)
            return new PassphraseLookup(PassphraseState.Missing, null);
        if (trimmed.Length > MaxLength)
            return new PassphraseLookup(PassphraseState.Invalid, null);
        foreach (var c in trimmed)
        {
            if (c is < (char)0x20 or > (char)0x7E)
                return new PassphraseLookup(PassphraseState.Invalid, null);
        }
        return new PassphraseLookup(PassphraseState.Found, trimmed);
    }
}
