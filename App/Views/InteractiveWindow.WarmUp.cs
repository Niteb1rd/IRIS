
using System;
using System.Collections.Generic;
using System.Windows;
using Iris.App.Services;
using Iris.Core.Config;
using Iris.Core.Overlay;
using Iris.Core.Pipeline;
using Iris.Core.Telemetry;

namespace Iris.App.Views;

public sealed partial class InteractiveWindow
{
    public static void WarmUp(AppSettings settings, SocialConfig config, PixelRect bounds)
    {
        var orgs = new PanelOrgs(new[] { new OrgMembership("IRISWARM", true, "Organization", new[] { "Exploration" }, "Warm Up") }, null);
        var identity = new MarkerIdentity("WARM_UP_A", MatchKind.NoMatch, OverlayColor.Grey, orgs, RsiState.Verified);
        var roster = new[]
        {
            new RosterEntry("WARM_UP_A", identity, 0, Recent: true),
            new RosterEntry("WARM_UP_B", identity with { Handle = "WARM_UP_B" }, 0, Recent: false),
        };
        var window = new InteractiveWindow(new WarmUpHost(settings, config), bounds, roster);
        try
        {
            window.BuildContent();
            window.ShowDossier(new DossierView("WARM_UP_A", "Warm Up", "n/a", identity, orgs.Orgs!, Loading: false, NoteText: string.Empty));
            window.LayOutForWarmUp();
            foreach (var page in window.Pages)
            {
                window.SwitchTo(page);
                window.LayOutForWarmUp();
            }
            window.StartEditor(EditKind.InfoPanel);
            window.LayOutForWarmUp();
            window.CancelEditor();
        }
        finally
        {
            window._closing = true;
            window.Close();
        }
    }

    private void LayOutForWarmUp()
    {
        var size = new Size(_root.Width, _root.Height);
        _stage.Measure(size);
        _stage.Arrange(new Rect(size));
        _stage.UpdateLayout();
    }

    private sealed class WarmUpHost(AppSettings settings, SocialConfig config) : IInteractiveHost
    {
        public AppSettings Settings => settings;

        public SocialConfig Config => config;

        public bool IsOpening => false;

        public bool Edit(Func<SocialConfig, SocialConfig> change) => false;

        public MarkerIdentity IdentityOf(RosterEntry entry) => entry.Identity;

        public void OpenDossier(RosterEntry entry) { }

        public void Exit(bool returnToGame) { }

        public void OpenRsiPage(string url) { }

        public void CloseDossier() { }

        public IReadOnlyList<SearchHit> Search(string text) => Array.Empty<SearchHit>();

        public void OpenDossierFor(string handle) { }

        public void LookUp(string handle) { }

        public bool SaveNote(string handle, string? citizenRecord, string text) => true;

        public void RefreshDossier() { }

        public string? NoteFor(string handle) => null;

        public bool ChangeSettings(Func<AppSettings, AppSettings> change) => false;

        public string? HotkeyError(HotkeyAction action) => null;

        public void OpenTraySettings() { }

        public void ReopenOnSettings() { }

        public SoundConfig SoundSettings => SoundConfig.Defaults;

        public bool ChangeSoundSettings(Func<SoundConfig, SoundConfig> change) => false;

        public void PreviewSound(string name) { }

        public void PreviewMasterVolume() { }

        public string? AddUserSound(string path) => null;

        public bool RemoveUserSound(UserSound sound) => false;

        public TelemetryView TelemetryView => TelemetryView.Defaults;

        public bool ChangeTelemetryView(Func<TelemetryView, TelemetryView> change) => false;

        public TelemetrySnapshot? Telemetry => null;

        public TelemetryState TelemetryState => TelemetryState.Off;

        public IReadOnlyList<string> MiningOres() => Array.Empty<string>();
    }
}
