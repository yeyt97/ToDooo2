using ToDooo.Models;
using Xunit;

namespace ToDooo.Tests;

public sealed class AppleTagEditorTests
{
    [Fact]
    public void AddInput_ParsesChineseTagsCommasAndLeadingHashes()
    {
        var editor = new AppleTagEditorState();

        Assert.True(editor.TryAddInput("#工作, 紧急 #工作"));

        Assert.Equal(["工作", "紧急"], editor.Tags);
    }

    [Fact]
    public void AddInput_RejectsInvalidNameWithoutChangingSelection()
    {
        var editor = new AppleTagEditorState(["保留"]);

        Assert.False(editor.TryAddInput("新标签, bad/tag"));

        Assert.Equal(["保留"], editor.Tags);
    }

    [Fact]
    public void Suggestions_FilterKnownTagsAndExcludeSelected()
    {
        var editor = new AppleTagEditorState(["工作"], ["工作", "紧急", "家里"]);

        var all = editor.Suggestions(string.Empty);
        var filtered = editor.Suggestions("#紧");

        Assert.Equal(2, all.Count);
        Assert.DoesNotContain("工作", all);
        Assert.Equal(["紧急"], filtered);
    }

    [Fact]
    public void SelectAndRemove_UpdatesSelectedTags()
    {
        var editor = new AppleTagEditorState([], ["紧急", "工作"]);

        Assert.True(editor.TryAdd("紧急"));
        Assert.True(editor.TryAdd("工作"));
        Assert.True(editor.Remove("#工作"));
        Assert.False(editor.Remove("不存在"));

        Assert.Equal(["紧急"], editor.Tags);
    }
}
