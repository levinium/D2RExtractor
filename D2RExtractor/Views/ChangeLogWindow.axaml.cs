using Avalonia.Controls;
using Avalonia.Interactivity;
using D2RExtractor.Services;

namespace D2RExtractor.Views;

public partial class ChangeLogWindow : Window
{
    public ChangeLogWindow()
    {
        InitializeComponent();
        Entries.ItemsSource = ChangeLog.Entries;
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
