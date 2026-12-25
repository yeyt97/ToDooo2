using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using ToDooo.Models;
using Windows.System;
using Windows.UI;

namespace ToDooo.Controls;

internal sealed class AppleTagEditor
{
    private const string DefaultHint = "";
    private readonly WrapPanel _selectedPanel;
    private readonly WrapPanel _suggestionsPanel;
    private readonly TextBox _input;
    private readonly TextBlock _hint;
    private readonly TextBlock _suggestionsTitle;
    private readonly AppleTagEditorState _state;
    private readonly Brush _accent;
    private readonly Brush _secondary;
    private bool _updating;
    private bool _composing;

    public AppleTagEditor(
        WrapPanel selectedPanel,
        WrapPanel suggestionsPanel,
        TextBox input,
        TextBlock hint,
        TextBlock suggestionsTitle,
        IEnumerable<string>? selected,
        IEnumerable<string>? known)
    {
        _selectedPanel = selectedPanel;
        _suggestionsPanel = suggestionsPanel;
        _input = input;
        _hint = hint;
        _suggestionsTitle = suggestionsTitle;
        _state = new AppleTagEditorState(selected, known);
        _accent = Brush("AccentBrush");
        _secondary = Brush("TextSecondaryBrush");
        _input.TextChanged += Input_TextChanged;
        _input.KeyDown += Input_KeyDown;
        _input.TextCompositionStarted += (_, _) => _composing = true;
        _input.TextCompositionEnded += (_, _) =>
        {
            _composing = false;
            QueueCommitIfFocusLeft();
        };
        _input.LosingFocus += TagArea_LosingFocus;
        _selectedPanel.LosingFocus += TagArea_LosingFocus;
        _suggestionsPanel.LosingFocus += TagArea_LosingFocus;
        Render();
    }

    public IReadOnlyList<string> Tags => _state.Tags;

    public void SetSelected(IEnumerable<string>? selected)
    {
        _state.SetSelected(selected);
        Render();
    }

    public void AddKnownTags(IEnumerable<string>? tags)
    {
        _state.AddKnownTags(tags);
        RenderSuggestions(_input.Text);
    }

    public bool TryCommitInput()
    {
        if (string.IsNullOrWhiteSpace(_input.Text))
        {
            return true;
        }

        if (!_state.TryAddInput(_input.Text))
        {
            SetHint("标签仅支持文字、数字、下划线和连字符，最长 128 个字符");
            return false;
        }

        _updating = true;
        _input.Text = string.Empty;
        _updating = false;
        SetHint(DefaultHint);
        Render();
        return true;
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating)
        {
            return;
        }

        if (!_composing && _input.Text.IndexOfAny([',', '，']) >= 0)
        {
            TryCommitInput();
            return;
        }

        SetHint(DefaultHint);
        RenderSuggestions(_input.Text);
    }

    private void SetHint(string text)
    {
        _hint.Text = text;
        _hint.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Input_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_composing || e.Key != VirtualKey.Enter)
        {
            return;
        }

        e.Handled = true;
        TryCommitInput();
    }

    private void TagArea_LosingFocus(UIElement sender, LosingFocusEventArgs args)
    {
        if (!IsInTagArea(args.NewFocusedElement))
        {
            QueueCommitIfFocusLeft();
        }
    }

    private void QueueCommitIfFocusLeft()
    {
        _input.DispatcherQueue.TryEnqueue(() =>
        {
            if (!_composing && _input.XamlRoot is { } root && !IsInTagArea(FocusManager.GetFocusedElement(root)))
            {
                TryCommitInput();
            }
        });
    }

    private bool IsInTagArea(object? focusedElement)
    {
        var element = focusedElement as DependencyObject;
        while (element is not null)
        {
            if (element == _input || element == _selectedPanel || element == _suggestionsPanel)
            {
                return true;
            }

            element = VisualTreeHelper.GetParent(element);
        }

        return false;
    }

    private void Render()
    {
        _selectedPanel.Children.Clear();
        foreach (var tag in _state.Tags)
        {
            _selectedPanel.Children.Add(BuildSelectedChip(tag));
        }

        RenderSuggestions(_input.Text);
    }

    private void RenderSuggestions(string? query)
    {
        _suggestionsPanel.Children.Clear();
        var suggestions = _state.Suggestions(query);
        foreach (var tag in suggestions)
        {
            _suggestionsPanel.Children.Add(BuildSuggestionChip(tag));
        }

        var visibility = suggestions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _suggestionsTitle.Visibility = Visibility.Collapsed;
        _suggestionsPanel.Visibility = visibility;
    }

    private Button BuildSelectedChip(string tag)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
        };
        content.Children.Add(new TextBlock
        {
            Text = "#" + tag,
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = _accent,
            VerticalAlignment = VerticalAlignment.Center,
        });
        content.Children.Add(new FontIcon
        {
            Glyph = "\uE711",
            FontSize = 8,
            Foreground = _accent,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var button = new Button
        {
            Content = content,
            Padding = new Thickness(9, 4, 7, 4),
            MinWidth = 0,
            MinHeight = 0,
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(0),
            Background = Tint(_accent),
            HorizontalAlignment = HorizontalAlignment.Left,
            AllowFocusOnInteraction = false,
        };
        AutomationProperties.SetName(button, $"移除标签 {tag}");
        button.Click += (_, _) =>
        {
            _state.Remove(tag);
            Render();
        };
        return button;
    }

    private Button BuildSuggestionChip(string tag)
    {
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 3,
        };
        content.Children.Add(new FontIcon
        {
            Glyph = "\uE710",
            FontSize = 9,
            Foreground = _secondary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        content.Children.Add(new TextBlock
        {
            Text = tag,
            FontSize = 12,
            Foreground = _secondary,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var button = new Button
        {
            Content = content,
            Style = (Style)Application.Current.Resources["TagSuggestionChipStyle"],
            HorizontalAlignment = HorizontalAlignment.Left,
            AllowFocusOnInteraction = false,
        };
        AutomationProperties.SetName(button, $"选择已有标签 {tag}");
        button.Click += (_, _) =>
        {
            if (!_state.TryAdd(tag))
            {
                return;
            }

            _updating = true;
            _input.Text = string.Empty;
            _updating = false;
            SetHint(DefaultHint);
            Render();
        };
        return button;
    }

    private static Brush Brush(string key) =>
        (Brush)Application.Current.Resources[key];

    private static SolidColorBrush Tint(Brush brush)
    {
        if (brush is not SolidColorBrush solid)
        {
            return new SolidColorBrush(Colors.Transparent);
        }

        var color = solid.Color;
        return new SolidColorBrush(Color.FromArgb(30, color.R, color.G, color.B));
    }
}
