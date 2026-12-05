using System.IO.Compression;
using System.Text;
using PanelHaven.Web;

public static class EpubChecks
{
    public static void Run()
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        var path = Path.Combine(root, $"panelhaven-{Guid.NewGuid():N}.epub");
        const string location = "OPS/package/main.opf", chapterPath = "OPS/text/Some words.xhtml";
        const string package = """
            <package xmlns="http://www.idpf.org/2007/opf" xmlns:dc="http://purl.org/dc/elements/1.1/">
              <metadata><dc:title>Un Été</dc:title><dc:creator>A. B.</dc:creator><dc:creator>C.</dc:creator><dc:subject>Fiction</dc:subject></metadata>
              <manifest><item id="z" href="../text/last.xhtml" media-type="application/xhtml+xml"/>
                <item id="a" href="../text/Some%20words.xhtml#opening" media-type="application/xhtml+xml"/>
                <item id="pic" href="../cover.gif" properties="cover-image" media-type="image/gif"/></manifest>
              <spine><itemref idref="a"/><itemref idref="z"/></spine>
            </package>
            """;
        var gif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==");
        const string font = "http://www.idpf.org/2008/embedding";
        const string encryption = """
            <encryption xmlns="urn:oasis:names:tc:opendocument:xmlns:container" xmlns:e="http://www.w3.org/2001/04/xmlenc#">
                <e:EncryptedData><e:EncryptionMethod Algorithm="http://www.idpf.org/2008/embedding"/>
                <e:CipherData><e:CipherReference URI="OPS/type.otf"/></e:CipherData></e:EncryptedData>
            </encryption>
            """;
        static void Put(ZipArchive zip, string entry, string value, Encoding? encoding = null)
        {
            if (zip.Mode == ZipArchiveMode.Update) zip.GetEntry(entry)?.Delete();
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open(), encoding ?? Encoding.UTF8);
            writer.Write(value);
        }
        void Replace(string entry, string value)
        {
            using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
            Put(zip, entry, value);
        }
        static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new Exception($"EPUB check expected {typeof(T).Name}.");
        }
        try
        {
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                Put(zip, "META-INF/container.xml", $"<container xmlns='urn:oasis:names:tc:opendocument:xmlns:container'><rootfiles><rootfile full-path='{location}' media-type='application/oebps-package+xml'/></rootfiles></container>");
                Put(zip, location, package, Encoding.Unicode);
                Put(zip, chapterPath, """
                    <!DOCTYPE html><html xmlns="http://www.w3.org/1999/xhtml"><head><title>Generic</title></head>
                    <body><section><h1>Ouverture</h1><p>Un <em>été</em> &amp; <b>deux</b>.</p>
                    <script>alert(1)</script><div hidden="hidden">secret</div><style>body{}</style>
                    <div><span>Encore</span> <span>ici</span><br/>Fin.</div></section></body></html>
                    """, Encoding.Unicode);
                Put(zip, "OPS/text/last.xhtml", "<html><head><title>End</title></head><body>Last words.</body></html>");
                Put(zip, "META-INF/encryption.xml", encryption);
                using var image = zip.CreateEntry("OPS/cover.gif").Open();
                image.Write(gif);
            }
            Reject<UnauthorizedAccessException>(() => EpubBook.Metadata(Path.Combine(root, "other"), path));
            if (EpubBook.Metadata(root, path) != ("Un Été", "A. B., C.", "Fiction", true)) throw new Exception("EPUB metadata did not round-trip.");
            if (EpubBook.Cover(root, path) is not { ContentType: "image/gif" } cover || !cover.Bytes.SequenceEqual(gif))
                throw new Exception("EPUB raster cover did not round-trip.");
            var first = EpubBook.Chapter(root, path, 0);
            if (first.Title != "Ouverture" || first.Count != 2 || !first.Paragraphs.SequenceEqual(["Ouverture", "Un été & deux.", "Encore ici", "Fin."]))
                throw new Exception("EPUB chapter did not preserve reading order, inline text or safe paragraph boundaries.");
            var last = EpubBook.Chapter(root, path, 1);
            if (last.Title != "End" || !last.Paragraphs.SequenceEqual(["Last words."])) throw new Exception("Wrong final EPUB chapter.");
            Reject<ArgumentOutOfRangeException>(() => EpubBook.Chapter(root, path, 2));
            var legacy = package.Replace("properties=\"cover-image\"", "").Replace("</metadata>", "<meta name='cover' content='pic'/></metadata>");
            Replace(location, legacy);
            if (!EpubBook.Metadata(root, path).Cover) throw new Exception("EPUB 2 cover metadata ignored.");
            Replace(location, legacy.Replace("image/gif", "image/svg+xml"));
            if (EpubBook.Metadata(root, path).Cover || EpubBook.Cover(root, path) != null) throw new Exception("Active cover format accepted.");
            Replace(location, package.Replace("../cover.gif", "../../../outside.gif"));
            if (EpubBook.Metadata(root, path).Cover || EpubBook.Cover(root, path) != null || EpubBook.Chapter(root, path, 0).Count != 2)
                throw new Exception("A broken optional cover hid readable EPUB content.");
            var metadataStart = package.IndexOf("<metadata>", StringComparison.Ordinal);
            var metadataEnd = package.IndexOf("</metadata>", StringComparison.Ordinal) + "</metadata>".Length;
            Replace(location, package.Remove(metadataStart, metadataEnd - metadataStart));
            if (EpubBook.Metadata(root, path) != (Path.GetFileNameWithoutExtension(path), "", "", true) || EpubBook.Chapter(root, path, 0).Count != 2)
                throw new Exception("An EPUB without descriptive tags must remain catalogable and readable.");
            Replace(location, package.Replace("../text/Some%20words.xhtml#opening", "../../../outside.xhtml"));
            Reject<InvalidDataException>(() => EpubBook.Chapter(root, path, 0));
            Replace(location, package);
            Replace(chapterPath, "<!DOCTYPE html [<!ENTITY ext SYSTEM 'file:///private'>]><html><body>&ext;</body></html>");
            Reject<InvalidDataException>(() => EpubBook.Chapter(root, path, 0));
            Replace(chapterPath, "<html><body>" + new string('z', 4 * 1024 * 1024) + "</body></html>");
            Reject<InvalidDataException>(() => EpubBook.Chapter(root, path, 0));
            Replace("META-INF/encryption.xml", encryption.Replace(font, "http://www.w3.org/2001/04/xmlenc#aes256-cbc"));
            Reject<InvalidDataException>(() => EpubBook.Metadata(root, path));
            Reject<InvalidDataException>(() => EpubBook.Cover(root, path));
        }
        finally { File.Delete(path); }
    }
}
