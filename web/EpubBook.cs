using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace PanelHaven.Web;

public static class EpubBook
{
    public sealed record ChapterText(string Title, string[] Paragraphs, int Count);

    private const int MaxXml = 4 * 1024 * 1024, MaxCover = 16 * 1024 * 1024;
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";

    public static (string Title, string Author, string Category, bool Cover) Metadata(string root, string path)
    {
        using var zip = Open(root, path);
        var (package, location) = Package(zip);
        var metadata = package.Element(package.Name.Namespace + "metadata");
        var title = metadata?.Elements(Dc + "title").Select(Text).FirstOrDefault(t => t.Length > 0);
        var authors = metadata?.Elements(Dc + "creator").Select(Text).Where(t => t.Length > 0) ?? [];
        var category = metadata?.Elements(Dc + "subject").Select(Text).FirstOrDefault(t => t.Length > 0);
        return (title ?? Path.GetFileNameWithoutExtension(path), string.Join(", ", authors), category ?? "", CoverEntry(zip, package, location) != null);
    }

    public static ChapterText Chapter(string root, string path, int index)
    {
        using var zip = Open(root, path);
        var (package, location) = Package(zip);
        var ns = package.Name.Namespace;
        var spine = package.Element(ns + "spine")?.Elements(ns + "itemref").ToArray();
        if (spine == null || spine.Length == 0) throw new InvalidDataException("EPUB has no reading order.");
        if ((uint)index >= (uint)spine.Length) throw new ArgumentOutOfRangeException(nameof(index));
        var id = (string?)spine[index].Attribute("idref") ?? throw new InvalidDataException("EPUB chapter has no item reference.");
        var item = package.Element(ns + "manifest")?.Elements(ns + "item").FirstOrDefault(e => (string?)e.Attribute("id") == id);
        var html = Xml(Entry(zip, location, (string?)item?.Attribute("href")));
        var body = html.Element(html.Name.Namespace + "body") ?? throw new InvalidDataException("EPUB chapter has no text body.");
        var paragraphs = new List<string>();
        var buffer = new StringBuilder();
        string? heading = null;
        void Flush()
        {
            if (buffer.Length == 0) return;
            var paragraph = Normalize(buffer.ToString());
            if (paragraph.Length > 0) paragraphs.Add(paragraph);
            buffer.Clear();
        }
        void Visit(XElement element, int depth)
        {
            if (depth > 128) throw new InvalidDataException("EPUB chapter markup is too deeply nested.");
            var name = element.Name.LocalName;
            if (element.Name.Namespace != body.Name.Namespace || element.Attribute("hidden") != null || name is
                "script" or "style" or "svg" or "math" or "iframe" or "object" or "template" or "noscript" or "audio" or "video") return;
            var isHeading = name is "h1" or "h2" or "h3" or "h4" or "h5" or "h6";
            var block = isHeading || name is "p" or "div" or "li" or "dt" or "dd" or "br" or "hr" or "pre" or "blockquote"
                or "section" or "article" or "aside" or "figcaption" or "td" or "th" or "header" or "footer";
            if (block) Flush();
            var start = paragraphs.Count;
            foreach (var node in element.Nodes())
                if (node is XText text) buffer.Append(text.Value);
                else if (node is XElement child) Visit(child, depth + 1);
            if (block) Flush();
            if (isHeading && heading == null && paragraphs.Count > start) heading = paragraphs[start];
        }
        Visit(body, 0);
        Flush();
        var headTitle = html.Element(html.Name.Namespace + "head")?.Element(html.Name.Namespace + "title");
        var title = heading ?? (headTitle == null ? "" : Text(headTitle));
        return new(title.Length == 0 ? $"Chapter {index + 1}" : title, paragraphs.ToArray(), spine.Length);
    }

    public static (byte[] Bytes, string ContentType)? Cover(string root, string path)
    {
        using var zip = Open(root, path);
        var (package, location) = Package(zip);
        if (CoverEntry(zip, package, location) is not { } cover) return null;
        var bytes = new byte[(int)cover.Entry.Length];
        using var input = cover.Entry.Open();
        try { input.ReadExactly(bytes); }
        catch (EndOfStreamException ex) { throw new InvalidDataException("Truncated EPUB cover.", ex); }
        var valid = cover.ContentType switch
        {
            "image/jpeg" => bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xff, 0xd8, 0xff]),
            "image/png" => bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]),
            "image/gif" => bytes.AsSpan().StartsWith("GIF87a"u8) || bytes.AsSpan().StartsWith("GIF89a"u8),
            "image/webp" => bytes.Length >= 12 && bytes.AsSpan().StartsWith("RIFF"u8) && bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8),
            _ => false
        };
        if (!valid || input.ReadByte() != -1) throw new InvalidDataException("Invalid EPUB cover image.");
        return (bytes, cover.ContentType);
    }

    private static (ZipArchiveEntry Entry, string ContentType)? CoverEntry(ZipArchive zip, XElement package, string location)
    {
        var ns = package.Name.Namespace;
        var items = package.Element(ns + "manifest")?.Elements(ns + "item");
        var cover = items?.FirstOrDefault(e => ((string?)e.Attribute("properties"))?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains("cover-image") == true);
        var legacy = package.Element(ns + "metadata")?.Elements(ns + "meta").FirstOrDefault(e => (string?)e.Attribute("name") == "cover");
        if (cover == null && (string?)legacy?.Attribute("content") is string id)
            cover = items?.FirstOrDefault(e => (string?)e.Attribute("id") == id);
        var type = (string?)cover?.Attribute("media-type");
        // Serve only inert raster images, never publisher-supplied SVG or HTML.
        if (type is not ("image/jpeg" or "image/png" or "image/gif" or "image/webp")) return null;
        try
        {
            var entry = Entry(zip, location, (string?)cover?.Attribute("href"));
            return entry.Length is > 0 and <= MaxCover ? (entry, type) : null;
        }
        catch (InvalidDataException) { return null; } // A broken optional cover does not invalidate the package.
    }

    private static ZipArchive Open(string root, string path)
    {
        var file = LibraryStore.OpenArchive(root, path, ".epub");
        try
        {
            if (file.Length > 512L * 1024 * 1024) throw new InvalidDataException("EPUB exceeds 512 MiB.");
            return new ZipArchive(file, ZipArchiveMode.Read);
        }
        catch { file.Dispose(); throw; }
    }

    private static (XElement Package, string Location) Package(ZipArchive zip)
    {
        if (zip.GetEntry("META-INF/encryption.xml") is { } encryption)
        {
            // Embedded font obfuscation is not book DRM. No decryption or font loading is needed to read the text.
            XNamespace enc = "http://www.w3.org/2001/04/xmlenc#";
            var encrypted = Xml(encryption).Descendants(enc + "EncryptedData").ToArray();
            if (encrypted.Length == 0 || encrypted.Any(e => (string?)e.Element(enc + "EncryptionMethod")?.Attribute("Algorithm") is not
                ("http://www.idpf.org/2008/embedding" or "http://ns.adobe.com/pdf/enc#RC")))
                throw new InvalidDataException("DRM-protected EPUBs are not supported.");
        }
        var container = Xml(Entry(zip, "", "META-INF/container.xml"));
        var ns = container.Name.Namespace;
        var roots = container.Element(ns + "rootfiles")?.Elements(ns + "rootfile");
        var root = roots?.FirstOrDefault(e => (string?)e.Attribute("media-type") == "application/oebps-package+xml") ?? roots?.FirstOrDefault();
        var entry = Entry(zip, "", (string?)root?.Attribute("full-path"));
        var package = Xml(entry);
        if (package.Name.LocalName != "package") throw new InvalidDataException("Invalid EPUB package document.");
        return (package, entry.FullName);
    }

    private static ZipArchiveEntry Entry(ZipArchive zip, string relativeTo, string? href)
    {
        href ??= "";
        var suffix = href.AsSpan().IndexOfAny('#', '?');
        var path = Uri.UnescapeDataString(suffix < 0 ? href : href[..suffix]);
        if (path.Length == 0 || path.StartsWith('/') || path.Contains('\\') || path.Contains(':') || path.Any(char.IsControl))
            throw new InvalidDataException("EPUB resource must be an archive-relative path.");
        var directory = relativeTo[..(relativeTo.LastIndexOf('/') + 1)];
        var parts = new List<string>();
        foreach (var part in (directory + path).Split('/'))
        {
            if (part is "" or ".") continue;
            if (part != "..") parts.Add(part);
            else if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
            else throw new InvalidDataException("EPUB resource path escapes its archive.");
        }
        return zip.GetEntry(string.Join('/', parts)) ?? throw new InvalidDataException("EPUB resource is missing.");
    }

    private static XElement Xml(ZipArchiveEntry entry)
    {
        if (entry.Length is <= 0 or > MaxXml) throw new InvalidDataException("EPUB XML size is outside the supported range.");
        try
        {
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = MaxXml });
            return XElement.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException ex) { throw new InvalidDataException("Malformed EPUB XML.", ex); }
    }

    private static string Text(XElement element) => Normalize(string.Concat(element.DescendantNodes().OfType<XText>().Select(t => t.Value)));
    private static string Normalize(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
