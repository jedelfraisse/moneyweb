using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using Markdig;

namespace MoneyWeb.Blazor.Services;

public record HelpArticle(string Slug, string Title, string Summary, int Order, string Html)
{
    /// <summary>The article split at its ## and ### headings, as plain text, for search. The first section (before
    /// any heading) has no anchor and uses the article's title and summary.</summary>
    public IReadOnlyList<HelpSection> Sections { get; init; } = [];
}

/// <summary>One searchable part of an article: its heading, the heading's id (for #links), and its plain text.</summary>
public record HelpSection(string Heading, string? Anchor, string Text);

/// <summary>A search hit: the article, the section within it, and a short snippet around the first match.</summary>
public record HelpSearchResult(HelpArticle Article, HelpSection Section, string Snippet);

/// <summary>
/// The Help section's articles: Markdown files in MoneyWeb.Blazor/Help, built into the app as embedded resources and
/// turned into HTML once at startup. Each starts with a small header:
/// <code>
/// ---
/// title: Paycheck Plan and the set-aside account
/// summary: One sentence for the Help index.
/// order: 10
/// ---
/// </code>
/// The file name (without .md) is the article's address: /help/{file-name}. See Help/README.md.
/// </summary>
public class HelpArticles
{
    private const string Prefix = "Help.";

    // Raw HTML in the Markdown is shown as text, not run: articles are plain Markdown only.
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .DisableHtml()
        .Build();

    public IReadOnlyList<HelpArticle> All { get; }

    public HelpArticles()
    {
        var assembly = Assembly.GetExecutingAssembly();
        All = assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(Prefix) && n.EndsWith(".md"))
            .Select(n =>
            {
                using var reader = new StreamReader(assembly.GetManifestResourceStream(n)!);
                return Parse(n[Prefix.Length..^3], reader.ReadToEnd());
            })
            .OrderBy(a => a.Order).ThenBy(a => a.Title)
            .ToList();
    }

    public HelpArticle? Find(string? slug) =>
        All.FirstOrDefault(a => string.Equals(a.Slug, slug, StringComparison.OrdinalIgnoreCase));

    public static HelpArticle Parse(string slug, string markdown)
    {
        var text = markdown.Replace("\r\n", "\n");
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (text.StartsWith("---\n"))
        {
            var end = text.IndexOf("\n---", 4, StringComparison.Ordinal);
            if (end > 0)
            {
                foreach (var line in text[4..end].Split('\n'))
                {
                    var colon = line.IndexOf(':');
                    if (colon > 0) fields[line[..colon].Trim()] = line[(colon + 1)..].Trim();
                }
                var bodyStart = text.IndexOf('\n', end + 1);
                text = bodyStart < 0 ? "" : text[(bodyStart + 1)..];
            }
        }

        var title = fields.GetValueOrDefault("title") ?? slug.Replace('-', ' ');
        var summary = fields.GetValueOrDefault("summary") ?? "";
        var html = Markdown.ToHtml(text, Pipeline);
        return new HelpArticle(slug, title, summary,
            int.TryParse(fields.GetValueOrDefault("order"), out var order) ? order : 100, html)
        {
            Sections = SplitSections(title, summary, html)
        };
    }

    private static readonly Regex Heading = new(@"<h([23])\s+id=""([^""]+)""[^>]*>(.*?)</h\1>", RegexOptions.Singleline);
    private static readonly Regex Tags = new("<[^>]+>");
    private static readonly Regex Spaces = new(@"\s+");

    private static readonly Regex SpaceBeforePunctuation = new(@"\s+([,.;:!?)])");

    // Tags become spaces (so block elements don't run together); then "due ," from "<strong>due</strong>," is tidied.
    private static string PlainText(string html) =>
        SpaceBeforePunctuation.Replace(Spaces.Replace(WebUtility.HtmlDecode(Tags.Replace(html, " ")), " "), "$1").Trim();

    private static List<HelpSection> SplitSections(string title, string summary, string html)
    {
        var sections = new List<HelpSection>();
        var matches = Heading.Matches(html);
        var introEnd = matches.Count > 0 ? matches[0].Index : html.Length;
        sections.Add(new HelpSection(title, null, (summary + " " + PlainText(html[..introEnd])).Trim()));
        for (var i = 0; i < matches.Count; i++)
        {
            var m = matches[i];
            var end = i + 1 < matches.Count ? matches[i + 1].Index : html.Length;
            var heading = PlainText(m.Groups[3].Value);
            sections.Add(new HelpSection(heading, m.Groups[2].Value, PlainText(html[(m.Index + m.Length)..end])));
        }
        return sections;
    }

    /// <summary>
    /// Sections whose heading or text contain every word searched for (any order, case ignored). Heading matches come
    /// first, then by article order. Each comes with a snippet around the first word found.
    /// </summary>
    public IReadOnlyList<HelpSearchResult> Search(string? query, int max = 20)
    {
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(w => w.ToLowerInvariant()).Distinct().ToList();
        if (words.Count == 0) return [];
        var phrase = string.Join(' ', words);

        return All
            .SelectMany(a => a.Sections.Select(s => (Article: a, Section: s)))
            .Select(x => (x.Article, x.Section, Heading: x.Section.Heading.ToLowerInvariant(),
                          Body: (x.Article.Title + " " + x.Section.Heading + " " + x.Section.Text).ToLowerInvariant()))
            .Where(x => words.All(w => x.Body.Contains(w)))
            .OrderByDescending(x => words.Count(w => Regex.IsMatch(x.Heading, $@"\b{Regex.Escape(w)}\b")))   // whole words: "to" isn't "today"
            .ThenBy(x => x.Article.Slug == WhatsNewSlug)   // how-to articles before the change log
            .ThenByDescending(x => Occurrences(x.Body, phrase))
            .ThenByDescending(x => words.Sum(w => Occurrences(x.Body, w)))
            .Take(max)
            .Select(x => new HelpSearchResult(x.Article, x.Section, Snippet(x.Section.Text, words)))
            .ToList();
    }

    private const string WhatsNewSlug = "whats-new";

    private static int Occurrences(string text, string word)
    {
        int count = 0;
        for (var i = text.IndexOf(word, StringComparison.Ordinal); i >= 0; i = text.IndexOf(word, i + word.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    private static string Snippet(string text, List<string> words, int around = 90)
    {
        // Centre on the whole phrase if it's there, else on the longest word (not an early "to" or "a").
        var at = text.IndexOf(string.Join(' ', words), StringComparison.OrdinalIgnoreCase);
        if (at < 0) at = Math.Max(0, text.IndexOf(words.OrderByDescending(w => w.Length).First(), StringComparison.OrdinalIgnoreCase));
        var start = Math.Max(0, at - around);
        var end = Math.Min(text.Length, at + around * 2);
        if (start > 0) { var space = text.IndexOf(' ', start); if (space > 0 && space < at) start = space + 1; }
        if (end < text.Length) { var space = text.LastIndexOf(' ', end); if (space > at) end = space; }
        return (start > 0 ? "… " : "") + text[start..end] + (end < text.Length ? " …" : "");
    }
}
