using System.Collections.ObjectModel;
using OhMyLockScreen.Models;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace OhMyLockScreen.Controls.Settings;

public sealed partial class ThirdPartyLibrariesDrawer : UserControl
{
    public ObservableCollection<NuGetLicenseInfo> Libraries { get; } = [];

    public ThirdPartyLibrariesDrawer()
    {
        InitializeComponent();
    }

    public void SetLibraries(IReadOnlyList<NuGetLicenseInfo> libraries)
    {
        Libraries.Clear();
        foreach (var library in libraries)
        {
            library.IsSelected = false;
            Libraries.Add(library);
        }

        var isEmpty = Libraries.Count == 0;
        EmptyState.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        LibrariesList.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        foreach (var item in args.RemovedItems)
        {
            if (item is NuGetLicenseInfo library)
            {
                library.IsSelected = false;
            }
        }

        foreach (var item in args.AddedItems)
        {
            if (item is NuGetLicenseInfo library)
            {
                library.IsSelected = true;
            }
        }
    }
}
