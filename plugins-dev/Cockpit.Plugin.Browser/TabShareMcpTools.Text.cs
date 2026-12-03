using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Cockpit.Plugin.Browser;

internal sealed partial class TabShareMcpTools
{
    private const int DefaultPassageLength = 2048;
    private const int MaxPassageLength = 4096;

    private static string _ReadPassage(TabShareAnswer answer, string? query, int offset, int limit, string? expectedVersion)
    {
        var text = answer.Text.AsSpan();
        if (!text.IsEmpty && char.IsHighSurrogate(text[^1]))
        {
            text = text[..^1];
        }

        var textVersion = Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(text)));
        if (expectedVersion is not null && expectedVersion != textVersion)
        {
            return _Refusal("text_changed: Read again without the previous textVersion.");
        }

        int? start = query is null ? offset : text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (start == -1)
        {
            start = null;
        }

        int? nextOffset = null;
        var passage = "";
        if (start is int position)
        {
            if (position > text.Length || _SplitsSurrogatePair(text, position))
            {
                return _Refusal("invalid_argument: Offset is outside the readable text or splits a surrogate pair.");
            }

            var end = position + Math.Min(limit, text.Length - position);
            if (_SplitsSurrogatePair(text, end))
            {
                end--;
            }

            passage = text[position..end].ToString();
            if (end < text.Length)
            {
                nextOffset = end;
            }
        }

        return _Serialize(new
        {
            ok = true,
            url = answer.Url,
            title = answer.Title,
            note = UntrustedNote,
            content = _UntrustedContent(passage),
            offset = start,
            nextOffset,
            textLength = text.Length,
            textVersion,
        });
    }

    private static bool _SplitsSurrogatePair(ReadOnlySpan<char> text, int offset) =>
        offset > 0 && offset < text.Length && char.IsSurrogatePair(text[offset - 1], text[offset]);
}
