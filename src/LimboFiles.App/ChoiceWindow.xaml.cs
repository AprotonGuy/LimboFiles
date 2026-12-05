using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace LimboFiles.App;

/// <summary>One option in a <see cref="ChoiceWindow"/>: a short label and a line explaining what it does.</summary>
public sealed record Choice(string Label, string Explanation);

/// <summary>A small dialog with clearly labelled choices (instead of a Yes/No box where it isn't obvious what Yes means).</summary>
public partial class ChoiceWindow : Window
{
    public ChoiceWindow(string title, string message, IReadOnlyList<Choice> choices)
    {
        InitializeComponent();
        Controls.LogoTitleBar.Apply(this);
        Title = title;
        HeaderText.Text = title;
        MessageText.Text = message;
        for (var i = 0; i < choices.Count; i++)
        {
            var index = i;
            var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left };
            content.Children.Add(new TextBlock { Text = choices[i].Label, FontWeight = FontWeights.SemiBold });
            content.Children.Add(new TextBlock { Text = choices[i].Explanation, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), Opacity = 0.85 });
            var button = new Button
            {
                Content = content,
                Style = (Style)FindResource(i == 0 ? "Limbo.PrimaryButton" : "Limbo.Button"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 8),
                IsDefault = i == 0,
            };
            AutomationProperties.SetName(button, choices[i].Label);
            button.Click += (_, _) =>
            {
                Selected = index;
                DialogResult = true;
            };
            Choices.Children.Add(button);
        }
    }

    /// <summary>The chosen option's index, or null when cancelled.</summary>
    public int? Selected { get; private set; }
}
