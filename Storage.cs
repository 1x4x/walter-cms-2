using System.Text.Json;
using System.Xml.Linq;

interface IEntity { Guid Id { get; set; } }
record Page(string Title, string Slug, Guid TemplateId, string Content, bool Published) : IEntity
{ public Guid Id { get; set; } }
record Template(string Name, string Layout, Guid ColorId) : IEntity
{ public Guid Id { get; set; } }
record Palette(string Name, string Background, string Surface, string Text, string Accent) : IEntity
{ public Guid Id { get; set; } }
record CmsUser(Guid InitialId, string Name, string Role, string PasswordHash, Guid Version) : IEntity
{ public Guid Id { get; set; } = InitialId; }
record Credentials(string? Name, string? Password, string? Key);
record UserInput(Guid Id, string? Name, string? Role, string? Password);
record CmsData(List<Page> Pages, List<Template> Templates, List<Palette> Colors, List<CmsUser> Users);

sealed class JsonStore
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string path;
    private readonly object gate = new();
    private CmsData data;

    public JsonStore(string directory)
    {
        Directory.CreateDirectory(directory);
        path = Path.Combine(directory, "cms.json");
        if (File.Exists(path))
        {
            data = JsonSerializer.Deserialize<CmsData>(File.ReadAllText(path), Options)
                ?? throw new InvalidDataException("The CMS JSON store is empty.");
            return;
        }
        var color = new Palette("Midnight", "#14151f", "#1e2030", "#eeedf9", "#b8a5ff") { Id = Guid.NewGuid() };
        var template = new Template("Standard article", "article", color.Id) { Id = Guid.NewGuid() };
        var page = new Page("Welcome to Walter", "welcome", template.Id,
            "<p>This is your first draft. Add your own content, then publish when you're ready.</p>", false) { Id = Guid.NewGuid() };
        data = new([page], [template], [color], []);
        Write(data);
    }

    public T Read<T>(Func<CmsData, T> action)
    {
        lock (gate) return action(data);
    }

    public IResult Change(Func<CmsData, IResult> action)
    {
        lock (gate)
        {
            var candidate = new CmsData([.. data.Pages], [.. data.Templates], [.. data.Colors], [.. data.Users]);
            var result = action(candidate);
            if (result is IStatusCodeHttpResult { StatusCode: >= 400 }) return result;
            Write(candidate);
            data = candidate;
            return result;
        }
    }

    private void Write(CmsData candidate)
    {
        var temporary = path + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, candidate, Options);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

static class Markup
{
    private static readonly HashSet<string> Tags =
        ["p", "div", "br", "strong", "b", "em", "i", "u", "s", "strike", "h2", "h3", "ul", "ol", "li", "blockquote", "a", "span"];
    private static readonly HashSet<string> Discard = ["script", "style", "iframe", "object", "svg", "math", "template"];

    public static bool TryClean(string? input, out string content)
    {
        content = "";
        if (input is null || input.Length > 250_000) return false;
        try
        {
            var root = XElement.Parse("<root>" + input + "</root>", LoadOptions.PreserveWhitespace);
            content = string.Concat(Clean(root.Nodes(), 0).Select(node => node is XText text
                ? System.Text.Encodings.Web.HtmlEncoder.Default.Encode(text.Value)
                : node.ToString(SaveOptions.DisableFormatting)));
            return true;
        }
        catch (Exception exception) when (exception is System.Xml.XmlException or InvalidDataException)
        {
            return false;
        }
    }

    private static IEnumerable<XNode> Clean(IEnumerable<XNode> nodes, int depth)
    {
        if (depth > 80) throw new InvalidDataException("Content is nested too deeply.");
        foreach (var node in nodes)
        {
            if (node is XText text)
            {
                yield return new XText(text.Value);
                continue;
            }
            if (node is not XElement element) continue;
            var tag = element.Name.LocalName.ToLowerInvariant();
            if (Discard.Contains(tag)) continue;
            var children = Clean(element.Nodes(), depth + 1);
            if (!Tags.Contains(tag))
            {
                foreach (var child in children) yield return child;
                continue;
            }
            var cleaned = new XElement(tag);
            if (tag == "a" && SafeLink((string?)element.Attribute("href")) is { } href)
                cleaned.SetAttributeValue("href", href);
            if (tag != "br")
            {
                cleaned.Add(children);
                if (cleaned.IsEmpty) cleaned.Add("");
            }
            yield return cleaned;
        }
    }

    private static string? SafeLink(string? href)
    {
        href = href?.Trim();
        if (string.IsNullOrEmpty(href) || href.Any(c => char.IsControl(c) || c == '\\')) return null;
        if (href.StartsWith('#') || (href.StartsWith('/') && !href.StartsWith("//"))) return href;
        return Uri.TryCreate(href, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" or "mailto"
            ? href : null;
    }
}
