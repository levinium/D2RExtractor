using Avalonia.Controls;
using Avalonia.Interactivity;

namespace D2RExtractor.Views;

public partial class MessageWindow : Window
{
    public MessageWindow() => InitializeComponent();

    /// <param name="yes">The button that goes ahead, or null for a notice with only OK.</param>
    public MessageWindow(string title, string message, string? yes, bool danger) : this()
    {
        Title = title;
        Heading.Text = title;
        Message.Text = message;
        YesButton.IsVisible = yes is not null;
        YesButton.Content = yes;
        YesButton.Classes.Add(danger ? "danger" : "primary");
        NoButton.Content = yes is null ? "OK" : "Cancel";

        // Enter goes ahead, except where that deletes something.
        YesButton.IsDefault = yes is not null && !danger;
        NoButton.IsDefault = !YesButton.IsDefault;
        Opened += (_, _) => (YesButton.IsDefault ? YesButton : NoButton).Focus();
    }

    private void Yes_Click(object? sender, RoutedEventArgs e) => Close(true);
    private void No_Click(object? sender, RoutedEventArgs e) => Close(false);
}

public sealed class MessageDialogs(Window owner) : IDialogs
{
    public async Task<bool> ConfirmAsync(string title, string message, string yes, bool danger = false) =>
        await new MessageWindow(title, message, yes, danger).ShowDialog<bool?>(owner) == true;

    public Task AlertAsync(string title, string message) => new MessageWindow(title, message, null, false).ShowDialog(owner);
}
