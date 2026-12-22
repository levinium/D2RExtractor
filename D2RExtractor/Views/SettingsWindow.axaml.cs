using Avalonia.Controls;
using Avalonia.Interactivity;
using D2RExtractor.Models;

namespace D2RExtractor.Views;

/// <summary>Returns the edited preferences, or null when cancelled.</summary>
public partial class SettingsWindow : Window
{
    private readonly AppPreferences _current = new();

    public SettingsWindow() => InitializeComponent();

    public SettingsWindow(AppPreferences current) : this()
    {
        _current = current;
        Language.ItemsSource = AppPreferences.AvailableLanguages.Select(l => $"{l.Name}  [{l.Code}]").ToList();
        Language.SelectedIndex = Math.Max(0, Array.FindIndex(AppPreferences.AvailableLanguages, l => l.Code == current.InternationalLanguage));
        International.IsChecked = current.ExtractInternationalFiles;
        Verify.IsChecked = current.VerifyFileContents;
        Updates.IsChecked = current.CheckForUpdatesAutomatically;
    }

    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        bool international = International.IsChecked == true;
        // A new object, so Cancel changes nothing. Every field is carried over, including the one
        // not shown here, because this replaces the saved preferences whole.
        Close(new AppPreferences
        {
            ExtractInternationalFiles = international,
            InternationalLanguage = international ? AppPreferences.AvailableLanguages[Language.SelectedIndex].Code : null,
            VerifyFileContents = Verify.IsChecked == true,
            CheckForUpdatesAutomatically = Updates.IsChecked == true,
            LastUpdateCheckUtc = _current.LastUpdateCheckUtc,
        });
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
