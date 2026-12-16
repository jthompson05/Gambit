using Gambit.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Gambit.Views;

/// <summary>
/// Lists every shortcut, grouped, with key caps. Built from the same list that
/// registers the shortcuts, so it can't drift out of date.
/// </summary>
public sealed partial class ShortcutsDialog : ContentDialog
{
    public ShortcutsDialog()
    {
        InitializeComponent();

        var first = true;
        foreach (var group in Shortcuts.All.GroupBy(s => s.Group))
        {
            Groups.Children.Add(new TextBlock
            {
                Text = group.Key,
                Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
                Margin = new Thickness(0, first ? 0 : 20, 0, 6),
            });
            first = false;

            // Commands with two shortcuts (Reload: F5 or Ctrl+R) share one row.
            foreach (var command in group.GroupBy(s => (s.Command, s.Label)))
            {
                Groups.Children.Add(BuildRow(command.Key.Label, command.ToList()));
            }
        }

        Groups.Children.Add(new TextBlock
        {
            Text = "Shortcuts work while the Chess.com page has focus, too. Browser shortcuts such as zoom and find are handled by the page.",
            Style = (Style)Application.Current.Resources["SecondaryCaptionStyle"],
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.None,
            Margin = new Thickness(0, 20, 0, 0),
        });
    }

    private static Grid BuildRow(string label, IReadOnlyList<ShortcutInfo> shortcuts)
    {
        var row = new Grid { MinHeight = 36, ColumnSpacing = 16 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });

        var keys = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        for (var i = 0; i < shortcuts.Count; i++)
        {
            if (i > 0)
            {
                keys.Children.Add(new TextBlock
                {
                    Text = "or",
                    Margin = new Thickness(6, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Style = (Style)Application.Current.Resources["SecondaryCaptionStyle"],
                });
            }
            foreach (var key in shortcuts[i].Keys)
            {
                keys.Children.Add(KeyCap(key));
            }
        }
        Grid.SetColumn(keys, 1);
        row.Children.Add(keys);

        AutomationProperties.SetName(row, $"{label}: {string.Join(" or ", shortcuts.Select(s => s.Display))}");
        return row;
    }

    private static Border KeyCap(string key) => new()
    {
        Style = (Style)Application.Current.Resources["KeyCapStyle"],
        Child = new TextBlock
        {
            Text = key switch { "Left" => "←", "Right" => "→", _ => key },
            Style = (Style)Application.Current.Resources["KeyCapTextStyle"],
        },
    };
}
