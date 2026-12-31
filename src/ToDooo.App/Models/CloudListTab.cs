using CommunityToolkit.Mvvm.ComponentModel;

namespace ToDooo.Models;

public sealed record CloudListTabInfo(string Id, string Title, string? Color, int Rank);

public sealed partial class CloudListGroupHeader(string id) : ObservableObject
{
    public string Id { get; } = id;

    [ObservableProperty]
    private string title = string.Empty;

    [ObservableProperty]
    private string? color;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText), nameof(HasItems))]
    private int count;

    [ObservableProperty]
    private bool isExpanded;

    public string CountText => $"{Count} 项";

    public bool HasItems => Count > 0;
}

public partial class CloudListTab : ObservableObject
{
    public string Id { get; init; } = string.Empty;

    [ObservableProperty]
    private string title = string.Empty;

    [ObservableProperty]
    private string? color;

    [ObservableProperty]
    private bool isSelected;

    [ObservableProperty]
    private int count;

    public int Rank { get; init; }

    public TodoItem CreateItem(string title, DateTime? dueAt, TodoRecurrence recurrence, bool important) => new()
    {
        Title = title,
        DueAt = dueAt,
        Recurrence = recurrence,
        IsImportant = important,
        CloudListId = Id,
        CloudListTitle = Title,
        CloudListColor = Color,
        CloudListRank = Rank,
    };
}
