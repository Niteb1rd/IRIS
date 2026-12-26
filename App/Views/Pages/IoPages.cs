
namespace Iris.App.Views.Pages;

internal static class IoPages
{
    public static IIoPage[] Create(IoPageKit kit) =>
    [
        new SettingsPage(kit),
        new SoundPage(kit),
        new TelemetryPage(kit),
    ];
}
