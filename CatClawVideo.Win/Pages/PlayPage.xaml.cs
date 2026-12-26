using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace CatClawVideo.Win.Pages;

public sealed partial class PlayPage : Page
{
    public PlayPage()
    {
        InitializeComponent();
    }

    private void GoHome_Click(object sender, RoutedEventArgs e)
    {
        App.MainWindow?.NavigateRoot("home");
    }
}
