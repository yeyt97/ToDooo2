using System.Globalization;

namespace ToDooo.Helpers;

internal static class StickyCaret
{
    internal readonly record struct Edge(double Left, double Top, double Height);

    internal static int? FindCorrection(string text, int caret, double horizontal, double vertical,
        Func<int, bool, Edge> measure)
    {
        if (text.Length == 0 || caret < 0 || caret > text.Length)
        {
            return null;
        }

        var lastIndex = text.Length - 1;
        if (lastIndex > 0 && (char.IsLowSurrogate(text[lastIndex]) || text.EndsWith("\r\n", StringComparison.Ordinal)))
        {
            lastIndex--;
        }

        var last = measure(lastIndex, false);
        if (last.Height <= 0 || vertical < 0)
        {
            return null;
        }

        if (vertical >= last.Top + last.Height)
        {
            return caret == text.Length ? null : text.Length;
        }

        var endsWithBreak = text[^1] is '\r' or '\n';
        if (caret < text.Length || !endsWithBreak)
        {
            var current = caret == text.Length ? last : measure(caret, false);
            if (vertical >= current.Top && vertical < current.Top + current.Height)
            {
                if (vertical >= last.Top && caret != text.Length && !endsWithBreak && horizontal > last.Left &&
                    horizontal >= measure(lastIndex, true).Left)
                {
                    return text.Length;
                }
                return null;
            }
        }

        var boundaries = StringInfo.ParseCombiningCharacters(text);
        var first = 0;
        var limit = boundaries.Length;
        while (first < limit)
        {
            var middle = first + (limit - first) / 2;
            var index = boundaries[middle];
            var edge = measure(index, false);
            if (edge.Height <= 0)
            {
                return null;
            }
            if (vertical >= edge.Top + edge.Height ||
                (vertical >= edge.Top && text[index] is not ('\r' or '\n') &&
                 horizontal > (edge.Left + measure(index, true).Left) / 2))
            {
                first = middle + 1;
            }
            else
            {
                limit = middle;
            }
        }

        var target = first == boundaries.Length ? text.Length : boundaries[first];
        return target == caret ? null : target;
    }
}
