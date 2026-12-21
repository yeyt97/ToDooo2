using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using ToDooo.Helpers;
using ToDooo.Models;
using Windows.Foundation;
using Windows.UI;

namespace ToDooo;

public sealed partial class MainWindow
{
    private Border? _todoMorphGhost;
    private Border? _todoMorphRealCard;
    private Grid? _todoMorphInputLayer;
    private Grid? _todoMorphCardLayer;
    private readonly Stopwatch _todoMorphClock = new();
    private double _todoMorphElapsedSeconds;
    private double _todoMorphLastFrameSeconds;
    private double _todoMorphDurationSeconds = 0.32;
    private bool _todoMorphRenderingHooked;
    private Rect _todoMorphFrom;
    private Rect _todoMorphTo;
    private double _todoMorphFromRadius;
    private double _todoMorphToRadius;
    private Color _todoMorphFromColor;
    private Color _todoMorphToColor;
    private Color _todoMorphFromStroke;
    private Color _todoMorphToStroke;

    private Rect BoundsInRoot(FrameworkElement element)
    {
        var origin = element.TransformToVisual(Root).TransformPoint(new Point(0, 0));
        return new Rect(origin.X, origin.Y, element.ActualWidth, element.ActualHeight);
    }

    private bool TryStartComposerToTodoMorph(TodoItem item, Rect startRect)
    {
        CancelTodoMorph();
        if (startRect.Width <= 0 || startRect.Height <= 0)
        {
            return false;
        }

        TodoList.UpdateLayout();
        var container = TodoList.ContainerFromItem(item) as FrameworkElement;
        if (container is null)
        {
            TodoList.ScrollIntoView(item);
            TodoList.UpdateLayout();
            container = TodoList.ContainerFromItem(item) as FrameworkElement;
        }

        Border? card = null;
        if (container is not null)
        {
            card = FindTaggedChild<Border>(container, "TodoCard");
        }

        if (card is null || card.ActualWidth <= 0 || card.ActualHeight <= 0)
        {
            return false;
        }

        var targetRect = BoundsInRoot(card);
        if (targetRect.Width <= 0 || targetRect.Height <= 0)
        {
            return false;
        }

        var accentColor = ParseAppleBrush(item.CloudListColor) is SolidColorBrush { Color: var color }
            ? color
            : TabComposerBaseColor();
        var accentBrush = new SolidColorBrush(accentColor);
        var accentForeground = Bind.CloudListForeground(item.CloudListColor);
        var textPrimary = (Brush)Application.Current.Resources["TextPrimaryBrush"];
        var cardBackground = (Application.Current.Resources["ItemCardBrush"] as SolidColorBrush)?.Color
            ?? Color.FromArgb(18, 255, 255, 255);
        var cardStroke = (Application.Current.Resources["ItemCardStrokeBrush"] as SolidColorBrush)?.Color
            ?? Color.FromArgb(12, 255, 255, 255);
        var fromColor = TabAddCard.Background is SolidColorBrush surface
            ? surface.Color
            : TabComposerSurfaceColor(accentColor);
        var strokeBase = Color.FromArgb(0, cardStroke.R, cardStroke.G, cardStroke.B);

        var ghost = new Border
        {
            Width = startRect.Width,
            Height = startRect.Height,
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(fromColor),
            BorderBrush = new SolidColorBrush(strokeBase),
            IsHitTestVisible = false,
        };

        var root = new Grid();
        var inputLayer = new Grid();
        inputLayer.Children.Add(new TextBlock
        {
            Text = item.Title,
            FontSize = 13,
            Foreground = textPrimary,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 50, 0),
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        });

        var inputButton = new Grid
        {
            Width = 34,
            Height = 34,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
        };
        inputButton.Children.Add(new Ellipse { Fill = accentBrush });
        inputButton.Children.Add(new FontIcon
        {
            Glyph = "\uE73E",
            FontSize = 14,
            Foreground = accentForeground,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        inputLayer.Children.Add(inputButton);

        var cardLayer = new Grid
        {
            Margin = new Thickness(9, 7, 9, 7),
            ColumnSpacing = 2,
            Opacity = 0,
        };
        cardLayer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        cardLayer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        cardLayer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        cardLayer.Children.Add(new CheckBox
        {
            Style = (Style)Application.Current.Resources["TodoCompletionCheckBoxStyle"],
            IsHitTestVisible = false,
            IsTabStop = false,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 0, 0),
        });

        if (ParseAppleBrush(item.CloudListColor) is { } listBrush)
        {
            var bar = new Border
            {
                Width = 3,
                Height = 20,
                Margin = new Thickness(0, 8, 5, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Background = listBrush,
                CornerRadius = new CornerRadius(1.5),
            };
            Grid.SetColumn(bar, 1);
            cardLayer.Children.Add(bar);
        }

        var titleHost = new Grid
        {
            Margin = new Thickness(0, 8, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
        };
        titleHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        if (item.IsImportant)
        {
            var starHost = new Grid
            {
                Height = 20,
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Top,
            };
            starHost.Children.Add(new FontIcon
            {
                Glyph = Bind.ImportantGlyph(true),
                FontSize = 11,
                Foreground = accentBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
            titleHost.Children.Add(starHost);
        }

        var title = new TextBlock
        {
            Text = item.Title,
            FontSize = 13,
            LineHeight = 20,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.Wrap,
            Foreground = textPrimary,
            VerticalAlignment = VerticalAlignment.Top,
        };
        Grid.SetColumn(title, 1);
        titleHost.Children.Add(title);

        Grid.SetColumn(titleHost, 2);
        cardLayer.Children.Add(titleHost);

        root.Children.Add(inputLayer);
        root.Children.Add(cardLayer);
        ghost.Child = root;

        _todoMorphGhost = ghost;
        _todoMorphRealCard = card;
        _todoMorphInputLayer = inputLayer;
        _todoMorphCardLayer = cardLayer;
        _todoMorphFrom = startRect;
        _todoMorphTo = targetRect;
        _todoMorphFromRadius = 14;
        _todoMorphToRadius = 6;
        _todoMorphFromColor = fromColor;
        _todoMorphToColor = cardBackground;
        _todoMorphFromStroke = strokeBase;
        _todoMorphToStroke = cardStroke;
        _todoMorphDurationSeconds = 0.32;
        _todoMorphElapsedSeconds = 0;
        _todoMorphLastFrameSeconds = 0;
        _todoMorphClock.Restart();

        if (card is not null)
        {
            card.Opacity = 0;
        }

        TodoMorphOverlay.Children.Add(ghost);
        ApplyTodoMorphFrame(0);
        if (!_todoMorphRenderingHooked)
        {
            _todoMorphRenderingHooked = true;
            CompositionTarget.Rendering += TodoMorph_Rendering;
        }
        return true;
    }

    private void TodoMorph_Rendering(object? sender, object e)
    {
        var now = _todoMorphClock.Elapsed.TotalSeconds;
        var dt = Math.Clamp(now - _todoMorphLastFrameSeconds, 0.001, 0.05);
        _todoMorphLastFrameSeconds = now;
        _todoMorphElapsedSeconds += dt;
        var progress = Math.Clamp(_todoMorphElapsedSeconds / _todoMorphDurationSeconds, 0, 1);
        ApplyTodoMorphFrame(progress);

        if (progress >= 1)
        {
            FinishTodoMorph();
        }
    }

    private void ApplyTodoMorphFrame(double progress)
    {
        if (_todoMorphGhost is not { } ghost)
        {
            return;
        }

        var morph = EaseInOutCubic(progress);
        var slide = 1 - Math.Pow(1 - progress, 3);
        var left = Lerp(_todoMorphFrom.X, _todoMorphTo.X, slide);
        var top = Lerp(_todoMorphFrom.Y, _todoMorphTo.Y, slide) - (Math.Sin(morph * Math.PI) * 4);
        var width = Lerp(_todoMorphFrom.Width, _todoMorphTo.Width, morph);
        var height = Lerp(_todoMorphFrom.Height, _todoMorphTo.Height, morph) +
            (Math.Sin(morph * Math.PI) * 3);

        Canvas.SetLeft(ghost, left);
        Canvas.SetTop(ghost, top);
        ghost.Width = width;
        ghost.Height = height;
        ghost.CornerRadius = new CornerRadius(Lerp(_todoMorphFromRadius, _todoMorphToRadius, morph));

        if (ghost.Background is SolidColorBrush background)
        {
            background.Color = LerpColor(_todoMorphFromColor, _todoMorphToColor, morph);
        }

        if (ghost.BorderBrush is SolidColorBrush border)
        {
            border.Color = LerpColor(_todoMorphFromStroke, _todoMorphToStroke, morph);
        }

        if (_todoMorphInputLayer is { } inputLayer)
        {
            inputLayer.Opacity = 1 - EaseInOutCubic(Math.Clamp(progress / 0.35, 0, 1));
        }

        if (_todoMorphCardLayer is { } cardLayer)
        {
            cardLayer.Opacity = EaseOutCubic(Math.Clamp((progress - 0.42) / 0.38, 0, 1));
        }

        var handoff = Math.Clamp((progress - 0.90) / 0.10, 0, 1);
        ghost.Opacity = 1 - handoff;
        if (_todoMorphRealCard is { } realCard)
        {
            realCard.Opacity = handoff;
        }
    }

    private void FinishTodoMorph()
    {
        if (_todoMorphRenderingHooked)
        {
            _todoMorphRenderingHooked = false;
            CompositionTarget.Rendering -= TodoMorph_Rendering;
        }
        _todoMorphClock.Stop();

        if (_todoMorphGhost is { } ghost)
        {
            TodoMorphOverlay.Children.Remove(ghost);
        }
        if (_todoMorphRealCard is { } realCard)
        {
            realCard.Opacity = 1;
        }

        _todoMorphGhost = null;
        _todoMorphRealCard = null;
        _todoMorphInputLayer = null;
        _todoMorphCardLayer = null;
    }

    private void CancelTodoMorph() => FinishTodoMorph();
}
