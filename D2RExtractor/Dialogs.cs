namespace D2RExtractor;

/// <summary>Questions and notices, kept behind an interface so the logic can be tested alone.</summary>
public interface IDialogs
{
    /// <summary>Asks before doing something. False means no, including closing the dialog.</summary>
    Task<bool> ConfirmAsync(string title, string message, string yes, bool danger = false);

    Task AlertAsync(string title, string message);
}
