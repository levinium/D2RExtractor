using Avalonia.Controls;
using Avalonia.Interactivity;

namespace D2RExtractor.Views;

/// <summary>A one-line text prompt. Returns the text, or null when cancelled.</summary>
public partial class TextPromptWindow : Window
{
    public TextPromptWindow() => InitializeComponent();

    public TextPromptWindow(string title, string prompt, string initial) : this()
    {
        Title = title;
        Prompt.Text = prompt;
        Value.Text = initial;
        // Selected as well as focused: renaming usually means replacing.
        Opened += (_, _) => { Value.Focus(); Value.SelectAll(); };
    }

    private void Ok_Click(object? sender, RoutedEventArgs e) => Close(Value.Text ?? string.Empty);
    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
