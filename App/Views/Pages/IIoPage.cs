
using System.Collections.Generic;
using System.Windows;
using Iris.Core.Config;

namespace Iris.App.Views.Pages;

internal interface IIoPage
{
    string Id { get; }

    string Label { get; }

    IReadOnlyList<string> Icon { get; }

    bool IsAvailable(AppSettings settings);

    FrameworkElement Build();

    void Rebuild();

    void Shown();

    void Hidden();
}
