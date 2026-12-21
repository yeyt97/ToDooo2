namespace ToDooo.Models;

public sealed class AppleTagEditorState
{
    private readonly List<string> _known = new();
    private readonly List<string> _selected = new();

    public AppleTagEditorState(IEnumerable<string>? selected = null, IEnumerable<string>? known = null)
    {
        Reset(selected, known);
    }

    public IReadOnlyList<string> Tags => _selected.ToArray();

    public void Reset(IEnumerable<string>? selected, IEnumerable<string>? known)
    {
        _selected.Clear();
        _selected.AddRange(NormalizeExisting(selected));
        _known.Clear();
        _known.AddRange(NormalizeExisting(known).Concat(_selected)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(tag => tag, StringComparer.OrdinalIgnoreCase));
    }

    public void SetSelected(IEnumerable<string>? selected)
    {
        _selected.Clear();
        _selected.AddRange(NormalizeExisting(selected));
        AddKnownTags(_selected);
    }

    public void AddKnownTags(IEnumerable<string>? tags)
    {
        foreach (var tag in NormalizeExisting(tags))
        {
            if (!_known.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                _known.Add(tag);
            }
        }

        _known.Sort(StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<string> Suggestions(string? query)
    {
        var term = (query ?? string.Empty).Trim().TrimStart('#').Trim();
        return _known
            .Where(tag => !_selected.Contains(tag, StringComparer.OrdinalIgnoreCase))
            .Where(tag => term.Length == 0 || tag.Contains(term, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    public bool TryAddInput(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var names = new List<string>();
        foreach (var part in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                     .SelectMany(value => value.Split([',', '，'], StringSplitOptions.RemoveEmptyEntries)))
        {
            if (!TryNormalizeNew(part, out var name))
            {
                return false;
            }

            names.Add(name);
        }

        foreach (var name in names)
        {
            AddNormalized(name);
        }

        return true;
    }

    public bool TryAdd(string? raw)
    {
        if (!TryNormalizeNew(raw, out var name))
        {
            return false;
        }

        AddNormalized(name);
        return true;
    }

    public bool Remove(string? raw)
    {
        var name = (raw ?? string.Empty).Trim().TrimStart('#').Trim();
        var index = _selected.FindIndex(tag =>
            string.Equals(tag, name, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return false;
        }

        _selected.RemoveAt(index);
        return true;
    }

    private void AddNormalized(string name)
    {
        if (!_selected.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            _selected.Add(name);
        }

        AddKnownTags([name]);
    }

    private static IEnumerable<string> NormalizeExisting(IEnumerable<string>? tags) =>
        (tags ?? Array.Empty<string>())
            .Select(tag => (tag ?? string.Empty).Trim().TrimStart('#').Trim())
            .Where(tag => tag.Length is > 0 and <= 128)
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private static bool TryNormalizeNew(string? raw, out string name)
    {
        name = (raw ?? string.Empty).Trim().TrimStart('#').Trim();
        return name.Length is > 0 and <= 128
            && name.All(character => char.IsLetterOrDigit(character) || character is '_' or '-');
    }
}
