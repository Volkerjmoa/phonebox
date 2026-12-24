using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace PhoneBox.Agent;

/// <summary>One task of an issue's task list, as the phone gets it: its text without Markdown, and whether it is ticked.</summary>
public sealed record TaskLine(string Text, bool Done);

/// <summary>
/// The task lines (<c>- [ ]</c>, <c>- [x]</c>, also with <c>*</c>, <c>+</c> or a number) of an issue's Markdown, without
/// those inside code blocks and HTML comments, where GitHub shows no checkbox either.
/// </summary>
internal static partial class TaskLines
{
    /// <summary>The longest line looked at: a task's text is cut to <see cref="TrelloMonitor.MaxName"/> characters anyway.</summary>
    private const int MaxLine = 2000;

    public static List<TaskLine> Parse(string? body)
    {
        var tasks = new List<TaskLine>();
        var content = -1;        // the column where the last list item's text starts; -1 outside a list
        var fence = "";          // the marks that opened the code block we are in; empty outside one
        var fenceColumn = 0;     // the text column of the list item that holds that block, 0 without one
        string? until = null;    // inside an HTML comment or <pre>: what ends it
        foreach (var raw in (body ?? "").Split('\n'))
        {
            var (indent, line) = Unindent(raw.Length > MaxLine ? raw[..MaxLine] : raw);
            if (until != null)
            {
                if (raw.Contains(until, StringComparison.OrdinalIgnoreCase)) until = null;
                continue;
            }
            if (line.Length == 0) continue;
            if (fence.Length > 0)
            {
                // a line left of the list item that holds the block ends the item, and the block with it
                if (indent >= fenceColumn)
                {
                    if (indent < fenceColumn + 4 && line.Length >= fence.Length && line.All(ch => ch == fence[0])) fence = "";
                    continue;
                }
                fence = "";
            }
            // four columns past the text around it is an indented code block (or the rest of a paragraph): never a task
            if (indent >= Math.Max(content, 0) + 4) continue;
            if (FencePattern().Match(line) is { Success: true } open)
            {
                fence = open.Groups[1].Value;
                fenceColumn = content >= 0 && indent >= content ? content : 0;
                continue;
            }
            if (line.StartsWith("<!--", StringComparison.Ordinal))
            {
                if (!raw.Contains("-->", StringComparison.Ordinal)) until = "-->";
                continue;
            }
            if (PrePattern().IsMatch(line))
            {
                if (!raw.Contains("</pre>", StringComparison.OrdinalIgnoreCase)) until = "</pre>";
                continue;
            }
            if (ItemPattern().Match(line) is not { Success: true } item)
            {
                if (content >= 0 && indent < content) content = -1; // text left of the item: the list is over
                continue;
            }
            content = indent + item.Groups["mark"].Length + (item.Groups["gap"].Length is > 0 and <= 4 and var gap ? gap : 1);
            // five spaces or more after the mark: the item holds an indented code block
            if (item.Groups["gap"].Length > 4) continue;
            if (TaskPattern().Match(item.Groups["rest"].Value) is { Success: true } task && PlainText(task.Groups[2].Value) is { } text)
                tasks.Add(new(text, task.Groups[1].Value != " "));
        }
        return tasks;
    }

    /// <summary>The columns of white space before a line (a tab goes to the next multiple of 4) and the line without it.</summary>
    private static (int Indent, string Line) Unindent(string raw)
    {
        int columns = 0, i = 0;
        for (; i < raw.Length && raw[i] is ' ' or '\t'; i++) columns += raw[i] == '\t' ? 4 - columns % 4 : 1;
        return (columns, raw[i..].TrimEnd());
    }

    /// <summary>A task's text without Markdown marks, HTML tags and link addresses, on one line and cut; null when nothing is left.</summary>
    internal static string? PlainText(string markdown)
    {
        // code spans and escaped characters are kept as they are written: set aside while the marks go
        var kept = new List<string>();
        string Keep(string text) { kept.Add(text); return $"\uE000{kept.Count - 1}\uE001"; }
        var s = markdown.Replace("\uE000", "").Replace("\uE001", "");
        s = CodeSpan().Replace(s, m => Keep(m.Groups[2].Value.Trim()));
        s = Escaped().Replace(s, m => Keep(m.Groups[1].Value));
        s = Comment().Replace(s, "");
        s = Link().Replace(s, "$1");
        s = AutoLink().Replace(s, "$1");
        s = Tag().Replace(s, "");
        s = Stars().Replace(s, "");
        s = Underscores().Replace(s, "$1");
        s = WebUtility.HtmlDecode(s);
        s = Kept().Replace(s, m => int.TryParse(m.Groups[1].Value, out var i) && i < kept.Count ? kept[i] : "");
        return TrelloMonitor.Clean(s);
    }

    [GeneratedRegex(@"^(`{3,}(?=[^`]*$)|~{3,})")] private static partial Regex FencePattern();
    [GeneratedRegex(@"^<pre(?:[\s>]|$)", RegexOptions.IgnoreCase)] private static partial Regex PrePattern();
    [GeneratedRegex(@"^(?<mark>[-*+]|[0-9]{1,9}[.)])(?:(?<gap>[ \t]+)(?<rest>.*))?$")] private static partial Regex ItemPattern();
    [GeneratedRegex(@"^\[([ xX])\][ \t]+(.+)$")] private static partial Regex TaskPattern();
    [GeneratedRegex(@"(?<!`)(`{1,8})(?!`)(.+?)(?<!`)\1(?!`)")] private static partial Regex CodeSpan();
    [GeneratedRegex(@"\\([!-/:-@\[-`{-~])")] private static partial Regex Escaped();
    [GeneratedRegex(@"<!--.*?(?:-->|$)")] private static partial Regex Comment();
    [GeneratedRegex(@"!?\[([^\[\]]*)\](?:\([^()]*(?:\([^()]*\)[^()]*)*\)|\[[^\[\]]*\])")] private static partial Regex Link();
    [GeneratedRegex(@"<((?:https?://|mailto:)[^<>\s]+)>")] private static partial Regex AutoLink();
    [GeneratedRegex(@"</?[A-Za-z][^<>]*>")] private static partial Regex Tag();
    // a mark that touches text on one side: "2 * 3" and "a ~ b" stay
    [GeneratedRegex(@"(?:\*{1,3}|~~)(?=\S)|(?<=\S)(?:\*{1,3}|~~)")] private static partial Regex Stars();
    [GeneratedRegex(@"(?<![\p{L}\p{N}_])_{1,3}(?=\S)(.+?)(?<=\S)_{1,3}(?![\p{L}\p{N}_])")] private static partial Regex Underscores();
    [GeneratedRegex("\uE000([0-9]+)\uE001")] private static partial Regex Kept();
}
