using System.Windows;
using System.Windows.Controls;

namespace LimboFiles.App;

/// <summary>A small dialog that asks for one short text, with a live check that explains what's wrong.</summary>
public partial class InputWindow : Window
{
    private readonly Func<string, string?> _problem;

    public InputWindow(string title, string message, string initial, Func<string, string?> problem)
    {
        InitializeComponent();
        Controls.LogoTitleBar.Apply(this);
        _problem = problem;
        Title = title;
        HeaderText.Text = title;
        MessageText.Text = message;
        ValueBox.Text = initial;
        Loaded += (_, _) =>
        {
            ValueBox.Focus();
            ValueBox.SelectAll();
        };
        Check();
    }

    /// <summary>The trimmed text, or null when cancelled.</summary>
    public string? Value { get; private set; }

    private void OnTextChanged(object sender, TextChangedEventArgs e) => Check();

    private bool Check()
    {
        var problem = _problem(ValueBox.Text);
        // Don't nag about an empty box before anything was typed.
        ProblemText.Text = problem ?? "";
        ProblemText.Visibility = problem is null || ValueBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        OkButton.IsEnabled = problem is null;
        return problem is null;
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (!Check()) return;
        Value = ValueBox.Text.Trim();
        DialogResult = true;
    }
}
