using System.IO.Compression;
using Microsoft.Data.Sqlite;
using PanelHaven.Web;

public static class EbookLibraryChecks
{
    public static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("panelhaven-ebooks-");
        try
        {
            var root = temp.CreateSubdirectory("books").FullName;
            var shelf = Directory.CreateDirectory(Path.Combine(root, "shelf")).FullName;
            var path = Path.Combine(shelf, "A Novel.PDF");
            var outside = Path.Combine(temp.FullName, "Other.pdf");
            File.WriteAllText(path, "%PDF-1.7");
            File.WriteAllText(outside, "outside");
            File.WriteAllText(Path.Combine(root, "comic.cbz"), "comic");
            File.WriteAllText(Path.Combine(root, "bad.epub"), "not a zip");
            if (!OperatingSystem.IsWindows()) File.CreateSymbolicLink(Path.Combine(root, "link.pdf"), outside);
            var dbPath = Path.Combine(temp.FullName, "panelhaven.sqlite");
            var accounts = new Accounts(dbPath);
            var reader = accounts.Create("reader", "reader-password-123", "reader").Id;
            var other = accounts.Create("other", "another-password-123", "reader").Id;
            var books = new EbookLibrary(dbPath, [root]);
            var item = books.Search(null).Single();
            if (item.Title != "A Novel" || item.Format != "pdf" || item.Cover || books.Search("nOvEl").Single() != item || books.Search("absent").Length != 0)
                throw new Exception("Only ebooks from the configured root should appear in search.");
            using (var pdf = new StreamReader(books.OpenPdf(item.Id)))
                if (pdf.ReadToEnd() != "%PDF-1.7") throw new Exception("ID resolved to the wrong source.");
            Reject<FileNotFoundException>(() => books.OpenPdf(outside));
            Reject<ArgumentException>(() => books.EditMetadata(item.Id, new(" ", "", "")));
            Reject<ArgumentException>(() => books.EditMetadata(item.Id, new("OK", "two\nlines", "")));
            Reject<ArgumentException>(() => books.EditMetadata(item.Id, new("OK", "", new string('x', 513))));
            Reject<FileNotFoundException>(() => books.EditMetadata("not-an-ebook", new("OK", "", "")));
            var edited = books.EditMetadata(item.Id, new("  Library title  ", "An Author", "Sci-Fi"));
            if (edited != item with { Title = "Library title", Author = "An Author", Category = "Sci-Fi" } ||
                books.Search("sci-fi").Single() != edited || books.Search("novel").Length != 0 || File.ReadAllText(path) != "%PDF-1.7")
                throw new Exception("Catalog edits must replace the filename suggestion immediately without changing the source.");
            books.Position(reader, item.Id, new(7, 0.5));
            var reopened = new EbookLibrary(dbPath, [root]);
            if (reopened.Search("SCI-FI").Single() != edited) throw new Exception("Edited PDF metadata did not survive restart.");
            if (reopened.Position(reader, item.Id) != new EbookPosition(7, 0.5) || books.Position(other, item.Id) != new EbookPosition(0, 0))
                throw new Exception("Reading position must survive restart without leaking between users.");
            Reject<ArgumentOutOfRangeException>(() => books.Position(reader, item.Id, new(-1, 0)));
            Reject<ArgumentOutOfRangeException>(() => books.Position(reader, item.Id, new(0, 1.1)));
            using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, ForeignKeys = true }.ToString()))
            {
                db.Open();
                using var cmd = db.CreateCommand();
                cmd.CommandText = "DELETE FROM users WHERE id=$id; SELECT COUNT(*) FROM ebook_positions";
                cmd.Parameters.AddWithValue("$id", reader);
                if (Convert.ToInt64(cmd.ExecuteScalar()) != 0) throw new Exception("Account deletion left private ebook progress behind.");
            }
            File.Delete(path);
            if (!OperatingSystem.IsWindows())
            {
                File.CreateSymbolicLink(path, outside);
                Reject<UnauthorizedAccessException>(() => books.OpenPdf(item.Id));
            }
            else Reject<FileNotFoundException>(() => books.OpenPdf(item.Id));
            CheckFiling(temp, dbPath, root, other, accounts);
        }
        finally { temp.Delete(true); }
    }

    private static void CheckFiling(DirectoryInfo temp, string dbPath, string sorted, string reader, Accounts accounts)
    {
        var queue = temp.CreateSubdirectory("incoming").FullName;
        var later = temp.CreateSubdirectory("second-sorted").FullName;
        var folder = Directory.CreateDirectory(Path.Combine(queue, "delivery")).FullName;
        var source = Path.Combine(folder, "original.pdf");
        const string original = "%PDF-1.4 identical bytes";
        File.WriteAllText(source, original);
        Reject<ArgumentException>(() => new EbookLibrary(dbPath, [sorted], Path.Combine(sorted, "child")));
        Reject<ArgumentException>(() => new EbookLibrary(dbPath, [folder], queue));
        var books = new EbookLibrary(dbPath, [sorted, later], queue);
        var book = books.Search("original", unsorted: true).Single();
        if (books.Search("original").Length != 0) throw new Exception("Incoming ebook appeared on a sorted shelf.");
        using (var pdf = new StreamReader(books.OpenPdf(book.Id)))
            if (pdf.ReadToEnd() != original) throw new Exception("Incoming PDF cannot be read.");
        if (!OperatingSystem.IsLinux())
        {
            Reject<FileOperationConflictException>(() => books.PreviewIntake(book.Id));
            return;
        }
        var second = accounts.Create("filing", "filing-password-123", "reader").Id;
        var previous = accounts.Create("previous", "previous-password-123", "reader").Id;
        var dest = Path.Combine(sorted, "filed.pdf");
        File.WriteAllText(dest, "previous occupant");
        var occupied = new EbookLibrary(dbPath, [sorted, later], queue);
        var former = occupied.Search("filed").Single();
        occupied.Position(previous, former.Id, new(12, 0));
        occupied.EditMetadata(former.Id, new("Former occupant", "", "Former category"));
        books.EditMetadata(book.Id, new("original", "", "Intake only"));
        var edit = new EbookFilingRequest("filed", "", "Reviewed category");
        Reject<FileOperationConflictException>(() => books.PreviewIntake(book.Id, edit));
        if (File.ReadAllText(dest) != "previous occupant") throw new Exception("Preview disturbed an existing destination.");
        File.Delete(dest);
        var defaultPreview = books.PreviewIntake(book.Id);
        var preview = books.PreviewIntake(book.Id, edit);
        if (defaultPreview.Source != Path.Combine("delivery", "original.pdf") || defaultPreview.Destination != "original.pdf"
            || defaultPreview.Category != "Intake only" || preview.Destination != "filed.pdf" || preview.Category != "Reviewed category")
            throw new Exception("Unexpected ebook filing plan.");
        Reject<FileOperationConflictException>(() => books.ProcessIntake(book.Id, edit with { Revision = defaultPreview.Revision }));
        Reject<FileOperationConflictException>(() => books.ProcessIntake(book.Id, edit with { Title = "filed.", Revision = preview.Revision }));
        Reject<FileOperationConflictException>(() => books.ProcessIntake(book.Id, edit with { Category = "", Revision = preview.Revision }));
        occupied.EditMetadata(book.Id, new("original", "", "New intake category"));
        Reject<FileOperationConflictException>(() => books.ProcessIntake(book.Id, edit with { Revision = preview.Revision }));
        preview = books.PreviewIntake(book.Id, edit);
        var stamp = File.GetLastWriteTimeUtc(source);
        File.WriteAllText(source, original.Replace('4', '5'));
        File.SetLastWriteTimeUtc(source, stamp);
        Reject<FileOperationConflictException>(() => books.ProcessIntake(book.Id, edit with { Revision = preview.Revision }));
        File.WriteAllText(source, original);
        books.Position(reader, book.Id, new(7, 0.5));
        books.Position(second, book.Id, new(1, 0.25));
        preview = books.PreviewIntake(book.Id, edit);
        File.WriteAllText(dest, "arrived after preview");
        Reject<FileOperationConflictException>(() => books.ProcessIntake(book.Id, edit with { Revision = preview.Revision }));
        if (File.ReadAllText(dest) != "arrived after preview" || File.ReadAllText(source) != original) throw new Exception("A collision lost bytes.");
        File.Delete(dest);
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString()))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "CREATE TRIGGER refuse_filing BEFORE UPDATE ON ebook_metadata BEGIN SELECT RAISE(ABORT,'busy'); END";
            cmd.ExecuteNonQuery();
            Reject<SqliteException>(() => books.ProcessIntake(book.Id, edit with { Revision = preview.Revision }));
            cmd.CommandText = "DROP TRIGGER refuse_filing";
            cmd.ExecuteNonQuery();
        }
        if (File.Exists(dest) || File.ReadAllText(source) != original || books.Position(reader, book.Id).Page != 7
            || new EbookLibrary(dbPath, [sorted], queue).Search("New intake category", true).Single().Id != book.Id)
            throw new Exception("Failed metadata migration did not roll back ebook, progress and catalog together.");
        var id = books.ProcessIntake(book.Id, edit with { Revision = preview.Revision });
        if (id != books.Search("filed").Single().Id || File.Exists(source) || File.ReadAllText(dest) != original
            || books.Search(null, true).Length != 0 || books.Position(reader, id) != new EbookPosition(7, 0.5)
            || books.Position(second, id) != new EbookPosition(1, 0.25) || books.Position(previous, id) != new EbookPosition(0, 0))
            throw new Exception("Filing did not preserve the ebook and exactly its readers' progress.");

        File.WriteAllText(source, "new arrival");
        var epub = Path.Combine(queue, "download.epub");
        using (var zip = ZipFile.Open(epub, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("META-INF/container.xml").Open()))
                writer.Write("<container><rootfiles><rootfile full-path='package.opf'/></rootfiles></container>");
            using var opf = new StreamWriter(zip.CreateEntry("package.opf").Open());
            opf.Write("<package xmlns:dc='http://purl.org/dc/elements/1.1/'><metadata><dc:title>A/B</dc:title><dc:creator>../Author</dc:creator></metadata></package>");
        }
        var bytes = File.ReadAllBytes(epub);
        var reopened = new EbookLibrary(dbPath, [sorted, later], queue);
        var filed = reopened.Search("Reviewed category").Single();
        if (filed.Id != id || filed.Title != "filed" || reopened.Search("Former category").Length != 0 ||
            reopened.Search("original", true).Single().Category != "")
            throw new Exception("Filing lost reviewed metadata or leaked it to a replacement ebook.");
        if (reopened.Position(reader, book.Id) != new EbookPosition(0, 0)) throw new Exception("Reused source path inherited previous ebook progress.");
        var incoming = reopened.Search("Author", true).Single();
        var epubPlan = reopened.PreviewIntake(incoming.Id);
        if (epubPlan.Destination != Path.Combine("_Author", "A_B.epub")) throw new Exception("Unsafe metadata-derived ebook path.");
        var authorDir = Path.Combine(sorted, "_Author");
        Directory.CreateSymbolicLink(authorDir, later);
        Reject<FileOperationConflictException>(() => reopened.ProcessIntake(incoming.Id, new(Revision: epubPlan.Revision)));
        Directory.Delete(authorDir);
        var epubId = reopened.ProcessIntake(incoming.Id, new(Revision: epubPlan.Revision));
        if (!File.ReadAllBytes(Path.Combine(sorted, epubPlan.Destination)).SequenceEqual(bytes) || File.Exists(epub)
            || reopened.Search("A/B").Single().Id != epubId)
            throw new Exception("EPUB filing must preserve the archive and its reviewed, unsanitized title.");
        var manual = reopened.EditMetadata(epubId, new("Manual title", "", "Manually assigned"));
        if (new EbookLibrary(dbPath, [sorted], queue).Search("Manually assigned").Single() != manual
            || manual.Author != "" || !File.ReadAllBytes(Path.Combine(sorted, epubPlan.Destination)).SequenceEqual(bytes))
            throw new Exception("Saved EPUB metadata was overridden by publisher tags or written to the book.");
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }
}
