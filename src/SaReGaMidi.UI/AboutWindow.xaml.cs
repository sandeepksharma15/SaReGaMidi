using System.Windows;

namespace SaReGaMidi.UI;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = App.VersionLabel;
    }

    private void OpenDemo_Click(object sender, RoutedEventArgs e)
        => DialogResult = true;

    private void Close_Click(object sender, RoutedEventArgs e)
        => Close();
}
