using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ToDooo.Models;

namespace ToDooo.Controls;

public sealed class TodoRowTemplateSelector : DataTemplateSelector
{
    public DataTemplate HeaderTemplate { get; set; } = null!;

    public DataTemplate CardTemplate { get; set; } = null!;

    protected override DataTemplate SelectTemplateCore(object item) =>
        item is CloudListGroupHeader ? HeaderTemplate : CardTemplate;

    protected override DataTemplate SelectTemplateCore(object item, DependencyObject container) =>
        SelectTemplateCore(item);
}
