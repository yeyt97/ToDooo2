using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.Text;

namespace ToDooo.Helpers;

public static class Bind
{
    private static readonly SolidColorBrush TransparentBrush = new(Color.FromArgb(0, 0, 0, 0));
    private static readonly SolidColorBrush DarkGlyphBrush = new(Color.FromArgb(255, 28, 28, 30));
    private static readonly SolidColorBrush LightGlyphBrush = new(Color.FromArgb(255, 255, 255, 255));

    // 统一取应用级共享画刷：主题切换时 ThemePalette 直接改这些实例的颜色，列表会跟着变。
    private static Brush Palette(string key) => (Brush)Application.Current.Resources[key];
    public static TextDecorations Deco(bool done) =>
        done ? TextDecorations.Strikethrough : TextDecorations.None;

    public static Brush TitleBrush(bool done) => done ? Palette("TextMutedBrush") : Palette("TextPrimaryBrush");

    public static Brush SelectionStroke(bool selected) =>
        Palette(selected ? "AccentBrush" : "ItemCardStrokeBrush");

    public static Visibility MetadataVisible(string due, string tags) =>
        VisibleWhen(due.Length > 0 || tags.Length > 0);

    public static Brush TabBackground(bool selected) =>
        selected ? Palette("SegmentSelectedBrush") : TransparentBrush;

    public static Brush TabForeground(bool selected) =>
        selected ? Palette("TextPrimaryBrush") : Palette("TextSecondaryBrush");

    public static string GroupChevron(bool expanded) => expanded ? "\uE70D" : "\uE76C";

    public static Brush DueBrush(bool overdue) => overdue ? Palette("OverdueBrush") : Palette("TextSecondaryBrush");

    public static Visibility Visible(string? text) =>
        string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility VisibleWhen(bool condition) =>
        condition ? Visibility.Visible : Visibility.Collapsed;

    public static bool Not(bool value) => !value;

    public static Visibility VisibleUnless(bool condition) => VisibleWhen(!condition);

    // 需要同时满足两个条件时才显示的场景（如「有子任务内容」且「已展开」）。
    public static Visibility VisibleWhen(bool condition, bool condition2) =>
        VisibleWhen(condition && condition2);

    public static Brush CloudListBrush(string? hex) => MainWindow.ParseAppleBrush(hex) ?? TransparentBrush;

    public static Brush CloudListOrAccentBrush(string? hex) =>
        MainWindow.ParseAppleBrush(hex) ?? Palette("AccentBrush");

    public static Brush CloudListForeground(string? hex)
    {
        if (MainWindow.ParseAppleBrush(hex) is not SolidColorBrush { Color: var color })
        {
            return LightGlyphBrush;
        }

        var brightness = (0.299 * color.R) + (0.587 * color.G) + (0.114 * color.B);
        return brightness > 170 ? DarkGlyphBrush : LightGlyphBrush;
    }

    public static Brush CheckFill(bool done) => done ? Palette("NeutralCheckFillBrush") : TransparentBrush;

    public static Brush CheckBorder(bool done) => done ? TransparentBrush : Palette("CheckBorderBrush");

    public static double CheckOpacity(bool done) => done ? 1 : 0;

    public static double DoneOpacity(bool done) => done ? 0.55 : 1.0;

    public static double DueOpacity(bool done) => done ? 0.5 : 1.0;

    // 收藏星标只在已收藏的任务上显示：实心星并点亮。
    public static string ImportantGlyph(bool important) => important ? "\uE735" : "\uE734";

    public static Brush ImportantForeground(bool important) =>
        important ? Palette("AccentBrush") : Palette("TextMutedBrush");

    public static string ChevronGlyph(bool expanded) => expanded ? "\uE70E" : "\uE70D";

    public static Brush SubtaskBrush(bool done) => done ? Palette("TextMutedBrush") : Palette("TextSecondaryBrush");
}
