using System.Reflection;
using Markdig;

namespace MoneyWeb.Blazor.Services;

public record HelpArticle(string Slug, string Title, string Summary, int Order, string Html);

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

        return new HelpArticle(
            slug,
            fields.GetValueOrDefault("title") ?? slug.Replace('-', ' '),
            fields.GetValueOrDefault("summary") ?? "",
            int.TryParse(fields.GetValueOrDefault("order"), out var order) ? order : 100,
            Markdown.ToHtml(text, Pipeline));
    }
}
