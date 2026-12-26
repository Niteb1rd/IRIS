
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Iris.App.Views.Pages;
using Iris.Core.Config;
using Iris.Core.Overlay;

namespace Iris.App.Views;

public sealed partial class InteractiveWindow : IIoPageSurface
{
    private IoPageKit? _kit;
    private IIoPage[]? _pages;
    private IIoPage? _shownPage;
    private FrameworkElement? _pageFrame;

    private IoPageKit Kit => _kit ??= new IoPageKit(this);

    private IReadOnlyList<IIoPage> Pages => _pages ??= IoPages.Create(Kit);

    public bool IsShowingDialog { get; private set; }

    public void ShowPage(string id)
    {
        foreach (var page in Pages)
        {
            if (page.Id == id && page.IsAvailable(_host.Settings))
            {
                SwitchTo(page);
                return;
            }
        }
    }

    public void RefreshPage() => Dispatcher.BeginInvoke(new Action(() => _shownPage?.Rebuild()), System.Windows.Threading.DispatcherPriority.Background);

    private void SwitchTo(IIoPage? page)
    {
        if (ReferenceEquals(page, _shownPage) && (page is null || _pageFrame is not null))
            return;
        if (_shownPage is null)
            FlushNotes();
        HideShownPage();
        _shownPage = page;
        if (_dossier is not null)
            _dossier.Visibility = page is null ? Visibility.Visible : Visibility.Collapsed;
        if (_searchPopup is not null)
            _searchPopup.IsOpen = false;
        if (page is not null)
        {
            _pageFrame = page.Build();
            _dossierHost.Children.Add(_pageFrame);
            FadeRise(_pageFrame, 0, PanelMotion.DossierMs, 0);
            page.Shown();
        }
        PaintRail();
    }

    private void HideShownPage()
    {
        if (_pageFrame is null)
            return;
        _dossierHost.Children.Remove(_pageFrame);
        _pageFrame = null;
        _shownPage?.Hidden();
    }


    IInteractiveHost IIoPageSurface.Host => _host;

    AppSettings IIoPageSurface.Opened => _opened;

    double IIoPageSurface.Font => FontPx;

    double IIoPageSurface.Look => Look;

    Brush IIoPageSurface.AccentBrush => AccentBrush;

    double IIoPageSurface.BoundsWidth => _bounds.Width;

    double IIoPageSurface.BoundsHeight => _bounds.Height;

    DossierPlacement IIoPageSurface.Place => DossierPx();

    Border IIoPageSurface.Header(string titleText)
    {
        var font = FontPx;
        var title = Text(titleText, font * DossierTitleScale);
        title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        title.LineHeight = HeaderTextHeight(font);
        title.VerticalAlignment = VerticalAlignment.Center;
        return GlassParts.Pill(title, null, font * PillLines / Scale, Look, AccentColour);
    }

    FrameworkElement IIoPageSurface.Frame(UIElement content)
    {
        var place = DossierPx();
        var framed = GlassParts.Framed(content, Look, AccentColour);
        framed.Width = place.Width / Scale;
        framed.Height = (place.Bottom - place.Top) / Scale;
        Canvas.SetLeft(framed, DossierHostLeft(place.Left / Scale));
        Canvas.SetTop(framed, DossierHostTop(place.Top / Scale));
        return framed;
    }

    void IIoPageSurface.ShowMenu(ContextMenu menu) => ShowMenu(menu);

    void IIoPageSurface.StartEditor(EditKind kind) => StartEditor(kind);

    void IIoPageSurface.StartArranging() => StartArranging();

    void IIoPageSurface.OpenPage(string id) => ShowPage(id);

    void IIoPageSurface.RefreshRail() => RefreshRail();

    void IIoPageSurface.RefreshList() => RefreshRows();

    bool IIoPageSurface.Rebuild(IIoPage page)
    {
        if (!ReferenceEquals(page, _shownPage) || _pageFrame is null)
            return false;
        _dossierHost.Children.Remove(_pageFrame);
        _pageFrame = page.Build();
        _dossierHost.Children.Add(_pageFrame);
        return true;
    }

    bool? IIoPageSurface.ShowDialog(Microsoft.Win32.CommonDialog dialog)
    {
        bool? chosen;
        IsShowingDialog = true;
        try
        {
            chosen = dialog.ShowDialog(this);
        }
        finally
        {
            IsShowingDialog = false;
        }
        Activate();
        return chosen;
    }

    void IIoPageSurface.RunLater(Action action) => Dispatcher.BeginInvoke(action, System.Windows.Threading.DispatcherPriority.Background);
}
