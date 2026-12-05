using Microsoft.Data.Sqlite;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PanelHaven.Web;

public sealed record EbookInfo(string Id, string Title, string Author, string Category, string Format, bool Cover);
public sealed record EbookMetadata(string Title, string Author, string Category);
public sealed record EbookPosition([property: JsonRequired] int Page, [property: JsonRequired] double Offset);

public sealed partial class EbookLibrary
{
    private sealed record Entry(string Root, string Path, long Length, long Modified, EbookInfo Detected)
    {
        public EbookInfo Info { get; set; } = Detected;
    }
    private sealed class Shelf(string[] roots)
    {
        public string[] Roots { get; } = roots;
        public Dictionary<string, Entry> Catalog = [];
        public long RefreshAfter;
    }
    private readonly Shelf sorted, incoming;
    private readonly string connectionString;
    private readonly object gate = new();
    private readonly object filingGate = new();
    private static string BookId(string path) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)));

    public EbookLibrary(string databasePath, IEnumerable<string> roots, string? unsortedRoot = null)
    {
        sorted = new(roots.Select(root => DataRelocation.SafePath(Path.GetFullPath(root))).Distinct().ToArray());
        incoming = new(string.IsNullOrWhiteSpace(unsortedRoot) ? [] : [DataRelocation.SafePath(Path.GetFullPath(unsortedRoot))]);
        if (incoming.Roots.Any(queue => sorted.Roots.Any(root => DataRelocation.Overlaps(queue, root))))
            throw new ArgumentException("Ebook Unsorted must not overlap an ebook library.");
        connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, ForeignKeys = true }.ToString();
        using var db = new SqliteConnection(connectionString);
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS ebook_positions (
                user_id TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                book_id TEXT NOT NULL, page INTEGER NOT NULL CHECK(page >= 0),
                offset REAL NOT NULL CHECK(offset BETWEEN 0 AND 1), PRIMARY KEY(user_id, book_id)
            );
            CREATE TABLE IF NOT EXISTS ebook_metadata (
                book_id TEXT PRIMARY KEY NOT NULL, title TEXT NOT NULL, author TEXT NOT NULL, category TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    private static bool Unavailable(Exception ex) => ex is IOException or UnauthorizedAccessException;

    private Dictionary<string, Entry> Snapshot(Shelf shelf)
    {
        lock (gate)
        {
            if (Environment.TickCount64 < shelf.RefreshAfter) return shelf.Catalog;
            var next = new Dictionary<string, Entry>(StringComparer.Ordinal);
            int remaining = 50_000;
            foreach (var root in shelf.Roots)
                Scan(root, root, 0);
            if (next.Count != 0) LoadCatalogMetadata(next);
            shelf.RefreshAfter = Environment.TickCount64 + 60_000;
            return shelf.Catalog = next;

            void Scan(string root, string directory, int depth)
            {
                if (remaining <= 0 || next.Count >= 10_000 || depth > 32) return;
                try
                {
                    LibraryStore.EnsureSafePath(root, directory);
                    foreach (var item in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                    {
                        if (--remaining < 0 || next.Count >= 10_000) break;
                        if ((item.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (item is DirectoryInfo) { Scan(root, item.FullName, depth + 1); continue; }
                        if (item is not FileInfo file) continue;
                        var format = file.Extension.ToLowerInvariant();
                        if (format is not (".pdf" or ".epub")) continue;
                        try
                        {
                            LibraryStore.EnsureSafePath(root, file.FullName);
                            var length = file.Length;
                            if (length == 0) continue;
                            var id = BookId(file.FullName);
                            var modified = file.LastWriteTimeUtc.Ticks;
                            if (shelf.Catalog.TryGetValue(id, out var entry) && entry.Length == length && entry.Modified == modified)
                            {
                                next[id] = entry;
                                continue;
                            }
                            var (title, author, category, cover) = format == ".epub" ? EpubBook.Metadata(root, file.FullName) : ("", "", "", false);
                            if (string.IsNullOrWhiteSpace(title)) title = Path.GetFileNameWithoutExtension(file.Name);
                            next[id] = new(root, file.FullName, length, modified, new(id, title, author, category, format[1..], cover));
                        }
                        catch (Exception ex) when (Unavailable(ex) || ex is InvalidDataException) { }
                    }
                }
                catch (Exception ex) when (Unavailable(ex)) { }
            }
        }
    }

    private void LoadCatalogMetadata(Dictionary<string, Entry> catalog)
    {
        using var db = new SqliteConnection(connectionString);
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT ids.value,m.title,m.author,m.category FROM json_each($ids) ids
            LEFT JOIN ebook_metadata m ON m.book_id=ids.value
            """;
        cmd.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(catalog.Keys));
        using var rows = cmd.ExecuteReader();
        while (rows.Read())
        {
            var entry = catalog[rows.GetString(0)];
            entry.Info = rows.IsDBNull(1) ? entry.Detected : entry.Detected with
            {
                Title = rows.GetString(1), Author = rows.GetString(2), Category = rows.GetString(3)
            };
        }
    }

    private static EbookMetadata Reviewed(string? title, string? author, string? category)
    {
        static string Field(string? value)
        {
            if (value is null || value.Length > 512 || value.Any(char.IsControl))
                throw new ArgumentException("Title, author and category must be single-line text, at most 512 characters each.");
            return value.Trim();
        }
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("Enter a title.");
        return new(Field(title), Field(author), Field(category));
    }

    private static EbookMetadata? ReadMetadata(SqliteConnection db, string id, SqliteTransaction? tx = null)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT title,author,category FROM ebook_metadata WHERE book_id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        using var row = cmd.ExecuteReader();
        return row.Read() ? new(row.GetString(0), row.GetString(1), row.GetString(2)) : null;
    }

    private static void WriteMetadata(SqliteConnection db, SqliteTransaction? tx, string id, string title, string author, string category)
    {
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO ebook_metadata(book_id,title,author,category) VALUES($id,$title,$author,$category)
            ON CONFLICT(book_id) DO UPDATE SET title=excluded.title,author=excluded.author,category=excluded.category
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$title", title);
        cmd.Parameters.AddWithValue("$author", author);
        cmd.Parameters.AddWithValue("$category", category);
        cmd.ExecuteNonQuery();
    }

    public EbookInfo EditMetadata(string id, EbookMetadata request)
    {
        var value = Reviewed(request.Title, request.Author, request.Category);
        lock (filingGate)
        lock (gate)
        {
            var entry = Resolve(id);
            using var db = new SqliteConnection(connectionString);
            db.Open();
            WriteMetadata(db, null, id, value.Title, value.Author, value.Category);
            return entry.Info = entry.Detected with { Title = value.Title, Author = value.Author, Category = value.Category };
        }
    }

    public EbookInfo[] Search(string? query, bool unsorted = false)
    {
        var text = query?.Trim();
        lock (gate) return Snapshot(unsorted ? incoming : sorted).Values.Select(entry => entry.Info).Where(book => string.IsNullOrEmpty(text)
            || book.Title.Contains(text, StringComparison.OrdinalIgnoreCase) || book.Author.Contains(text, StringComparison.OrdinalIgnoreCase)
            || book.Category.Contains(text, StringComparison.OrdinalIgnoreCase))
            .OrderBy(book => book.Title, StringComparer.OrdinalIgnoreCase).ThenBy(book => book.Id, StringComparer.Ordinal).ToArray();
    }

    private Entry? Find(Shelf shelf, string id)
    {
        lock (gate) return Snapshot(shelf).GetValueOrDefault(id);
    }

    private Entry Resolve(string id, string? format = null)
    {
        var entry = Find(sorted, id) ?? Find(incoming, id);
        if (entry == null || (format != null && entry.Info.Format != format)) throw new FileNotFoundException();
        LibraryStore.EnsureSafePath(entry.Root, entry.Path);
        if (new FileInfo(entry.Path).Length == 0) throw new FileNotFoundException();
        return entry;
    }

    public Stream OpenPdf(string id)
    {
        var entry = Resolve(id, "pdf");
        var stream = File.OpenRead(entry.Path);
        try { LibraryStore.EnsureSafePath(entry.Root, entry.Path); return stream; }
        catch { stream.Dispose(); throw; }
    }

    public EbookPosition Position(string user, string id, EbookPosition? save = null)
    {
        lock (filingGate) return ReadWritePosition(user, id, save);
    }

    private EbookPosition ReadWritePosition(string user, string id, EbookPosition? save)
    {
        Resolve(id);
        if (save != null && (save.Page < 0 || !double.IsFinite(save.Offset) || save.Offset is < 0 or > 1))
            throw new ArgumentOutOfRangeException(nameof(save));
        using var db = new SqliteConnection(connectionString);
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.Parameters.AddWithValue("$user", user);
        cmd.Parameters.AddWithValue("$id", id);
        if (save != null)
        {
            cmd.CommandText = """
                INSERT INTO ebook_positions(user_id,book_id,page,offset) VALUES($user,$id,$page,$offset)
                ON CONFLICT(user_id,book_id) DO UPDATE SET page=excluded.page,offset=excluded.offset
                """;
            cmd.Parameters.AddWithValue("$page", save.Page);
            cmd.Parameters.AddWithValue("$offset", save.Offset);
            cmd.ExecuteNonQuery();
            return save;
        }
        cmd.CommandText = "SELECT page,offset FROM ebook_positions WHERE user_id=$user AND book_id=$id";
        using var row = cmd.ExecuteReader();
        return row.Read() ? new(row.GetInt32(0), row.GetDouble(1)) : new(0, 0);
    }

    public static void MapEndpoints(WebApplication app)
    {
        var api = app.MapGroup("/api/ebooks").RequireAuthorization();
        api.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (FileOperationConflictException ex) { return Results.Conflict(new { error = ex.Message }); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
            catch (InvalidDataException) { return Results.UnprocessableEntity(new { error = "The ebook is damaged or unsupported." }); }
            catch (Exception ex) when (Unavailable(ex)) { return Results.NotFound(new { error = "Ebook unavailable." }); }
            catch (SqliteException) { return Results.Json(new { error = "Ebook state unavailable." }, statusCode: 503); }
        });
        api.MapGet("", (string? q, string? location, EbookLibrary books) => location switch
        {
            null or "sorted" => Results.Ok(books.Search(q)),
            "unsorted" => Results.Ok(books.Search(q, unsorted: true)),
            _ => (IResult)Results.BadRequest(new { error = "Unknown ebook location." })
        });
        EbookMatches.Map(api);
        api.MapPut("/{id}/metadata", (string id, EbookMetadata request, EbookLibrary books) => books.EditMetadata(id, request))
            .RequireAuthorization(policy => policy.RequireRole("admin"));
        var intake = api.MapGroup("/{id}/intake").RequireAuthorization(policy => policy.RequireRole("admin"));
        intake.MapPost("/preview", (string id, EbookFilingRequest? request, EbookLibrary books, CancellationToken token) =>
            books.PreviewIntake(id, request, token));
        intake.MapPost("/process", (string id, EbookFilingRequest request, EbookLibrary books, CancellationToken token) =>
            Results.Ok(new { id = books.ProcessIntake(id, request, token) }));
        api.MapGet("/{id}/pdf", (string id, EbookLibrary books) => Results.File(books.OpenPdf(id), "application/pdf", enableRangeProcessing: true));
        api.MapGet("/{id}/cover", (string id, EbookLibrary books) =>
        {
            var entry = books.Resolve(id, "epub");
            return EpubBook.Cover(entry.Root, entry.Path) is { } cover ? Results.File(cover.Bytes, cover.ContentType) : Results.NotFound();
        });
        api.MapGet("/{id}/chapter/{index:int}", (string id, int index, EbookLibrary books) =>
        {
            var entry = books.Resolve(id, "epub");
            try { return Results.Ok(EpubBook.Chapter(entry.Root, entry.Path, index)); }
            catch (ArgumentOutOfRangeException) { return Results.NotFound(); }
        });
        api.MapGet("/{id}/position", (string id, ClaimsPrincipal user, EbookLibrary books) => books.Position(user.FindFirstValue(ClaimTypes.NameIdentifier)!, id));
        api.MapPut("/{id}/position", (string id, EbookPosition position, ClaimsPrincipal user, EbookLibrary books) =>
        {
            try { return Results.Ok(books.Position(user.FindFirstValue(ClaimTypes.NameIdentifier)!, id, position)); }
            catch (ArgumentOutOfRangeException) { return Results.BadRequest(new { error = "Invalid reading position." }); }
        });
    }
}
