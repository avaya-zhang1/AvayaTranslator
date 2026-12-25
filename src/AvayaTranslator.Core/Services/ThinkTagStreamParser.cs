using System.Text;

namespace AvayaTranslator.Core.Services;

public readonly record struct ThinkParseResult(string AnswerDelta, string ReasoningDelta);

/// <summary>
/// 流式状态机：将模型输出中的 &lt;think&gt;...&lt;/think&gt; 思考块与正式回答分离，
/// 支持标签被任意拆分成多个分片的情况。
/// </summary>
public sealed class ThinkTagStreamParser
{
    private const string OpenTag = "<think>";
    private const string CloseTag = "</think>";

    private readonly StringBuilder _buffer = new();
    private bool _inThink;
    private bool _hasEmittedAnswer;
    private bool _justClosedThink;

    public ThinkParseResult Feed(string? chunk)
    {
        if (string.IsNullOrEmpty(chunk))
        {
            return default;
        }

        _buffer.Append(chunk);
        return Drain(final: false);
    }

    public ThinkParseResult Flush()
    {
        return Drain(final: true);
    }

    private ThinkParseResult Drain(bool final)
    {
        var answer = new StringBuilder();
        var reasoning = new StringBuilder();

        while (_buffer.Length > 0)
        {
            var text = _buffer.ToString();

            if (!_inThink)
            {
                var openIdx = text.IndexOf(OpenTag, StringComparison.OrdinalIgnoreCase);
                if (openIdx >= 0)
                {
                    if (openIdx > 0)
                    {
                        AppendAnswer(answer, text[..openIdx]);
                    }

                    _buffer.Remove(0, openIdx + OpenTag.Length);
                    _inThink = true;
                    continue;
                }

                if (final)
                {
                    AppendAnswer(answer, text);
                    _buffer.Clear();
                    break;
                }

                var keep = FindTrailingPartialTagLength(text, OpenTag);
                var emitLen = text.Length - keep;
                if (emitLen > 0)
                {
                    AppendAnswer(answer, text[..emitLen]);
                    _buffer.Remove(0, emitLen);
                }

                break;
            }
            else
            {
                var closeIdx = text.IndexOf(CloseTag, StringComparison.OrdinalIgnoreCase);
                if (closeIdx >= 0)
                {
                    if (closeIdx > 0)
                    {
                        reasoning.Append(text, 0, closeIdx);
                    }

                    _buffer.Remove(0, closeIdx + CloseTag.Length);
                    _inThink = false;
                    _justClosedThink = true;
                    continue;
                }

                if (final)
                {
                    reasoning.Append(text);
                    _buffer.Clear();
                    break;
                }

                var keep = FindTrailingPartialTagLength(text, CloseTag);
                var emitLen = text.Length - keep;
                if (emitLen > 0)
                {
                    reasoning.Append(text, 0, emitLen);
                    _buffer.Remove(0, emitLen);
                }

                break;
            }
        }

        return new ThinkParseResult(answer.ToString(), reasoning.ToString());
    }

    private void AppendAnswer(StringBuilder target, string segment)
    {
        if (string.IsNullOrEmpty(segment))
        {
            return;
        }

        if (_justClosedThink && !_hasEmittedAnswer)
        {
            segment = segment.TrimStart('\r', '\n');
            if (segment.Length == 0)
            {
                return;
            }

            _justClosedThink = false;
        }

        _hasEmittedAnswer = true;
        target.Append(segment);
    }

    private static int FindTrailingPartialTagLength(string text, string tag)
    {
        var maxCheck = Math.Min(text.Length, tag.Length - 1);
        for (var len = maxCheck; len >= 1; len--)
        {
            var suffix = text.AsSpan(text.Length - len, len);
            var prefix = tag.AsSpan(0, len);
            if (suffix.Equals(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return len;
            }
        }

        return 0;
    }
}
