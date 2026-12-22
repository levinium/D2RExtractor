using Avalonia.Controls;
using Avalonia.Interactivity;
using D2RExtractor.Services;

namespace D2RExtractor.Views;

/// <summary>The one place the app asks for anything, behind a heart nobody has to press.</summary>
public partial class SponsorWindow : Window
{
    private readonly string _template = string.Empty;
    private readonly bool _picksAmount;
    private decimal? _amount = SponsorLink.Default;
    private bool _other;

    public SponsorWindow() => InitializeComponent();

    public SponsorWindow(string template) : this()
    {
        _template = template;
        // Only where the link takes an amount. Picking $5 and landing on a page that never heard
        // of it is worse than not being asked.
        _picksAmount = SponsorLink.CarriesAmount(template);
        Amounts.IsVisible = _picksAmount;
        foreach (decimal amount in SponsorLink.Suggested)
            AddChip(SponsorLink.Describe(amount), amount);
        AddChip("Other", null);
        Refresh();
    }

    private void AddChip(string text, decimal? amount)
    {
        var chip = new Button { Content = text, Tag = amount, MinWidth = 54 };
        chip.Click += (_, _) =>
        {
            _other = amount is null;
            _amount = amount;
            Other.IsVisible = _other;
            if (_other) Other.Focus();
            Refresh();
        };
        Amounts.Children.Add(chip);
    }

    private void Other_TextChanged(object? sender, TextChangedEventArgs e) => Refresh();

    private void Refresh()
    {
        if (_other) _amount = SponsorLink.Parse(Other.Text);
        foreach (var chip in Amounts.Children.OfType<Button>())
            chip.Classes.Set("primary", _other ? chip.Tag is null : chip.Tag is decimal value && value == _amount);

        GoButton.IsEnabled = !_picksAmount || _amount is not null;
        GoButton.Content = !_picksAmount ? "Open the sponsor page"
            : _amount is { } amount ? $"Sponsor {SponsorLink.Describe(amount)}"
            : SponsorLink.HasCents(Other.Text) ? "Whole amounts only" : "Enter an amount";
    }

    private async void Go_Click(object? sender, RoutedEventArgs e)
    {
        string url = _picksAmount && _amount is { } amount ? SponsorLink.For(_template, amount) : _template;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri)) await Launcher.LaunchUriAsync(uri);
        Close();
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
