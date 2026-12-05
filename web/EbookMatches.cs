using System.Net;
using System.Text.Json;

namespace PanelHaven.Web;

public static class EbookMatches
{
    private static readonly OpenLibrarySearch Provider = new();

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/matches", async (string? title, string? author, CancellationToken token) =>
        {
            try { return Results.Ok(await Provider.SearchAsync(title, author, token)); }
            catch (MetadataProviderException ex) { return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode); }
        }).RequireAuthorization(policy => policy.RequireRole("admin"));
    }
}

public sealed class OpenLibrarySearch : IDisposable
{
    private const int Limit = 5;
    private readonly HttpClient client;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<string, (EbookMetadata[] Books, DateTimeOffset Expires)> cache = new();
    private DateTimeOffset nextRequest, blockedUntil;

    public OpenLibrarySearch(HttpMessageHandler? handler = null)
    {
        client = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri("https://openlibrary.org/"),
            MaxResponseContentBufferSize = 512 * 1024,
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PanelHaven/1.0 (+https://github.com/batman-2099/PanelHaven/issues)");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    public async Task<EbookMetadata[]> SearchAsync(string? title, string? author, CancellationToken token = default)
    {
        title = title?.Trim();
        author = author?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > 512 || title.Any(char.IsControl) || author is { Length: > 512 } || author?.Any(char.IsControl) == true)
            throw new MetadataProviderException(400, "Enter a title and optionally an author, up to 512 characters each, without control characters.");
        var path = $"search.json?fields=title,author_name,subject&limit={Limit}&title={Uri.EscapeDataString(title)}";
        if (!string.IsNullOrEmpty(author)) path += "&author=" + Uri.EscapeDataString(author);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var entered = false;
        try
        {
            await gate.WaitAsync(timeout.Token);
            entered = true;
            var now = DateTimeOffset.UtcNow;
            if (cache.TryGetValue(path, out var cached) && cached.Expires > now) return cached.Books;
            if (blockedUntil > now) throw RateLimited();
            if (nextRequest > now) await Task.Delay(nextRequest - now, timeout.Token);
            nextRequest = DateTimeOffset.UtcNow.AddSeconds(1); // Use Open Library's default limit, not its higher email-identified limit.
            using var response = await client.GetAsync(path, timeout.Token);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retry = response.Headers.RetryAfter;
                blockedUntil = retry?.Date ?? DateTimeOffset.UtcNow.Add(retry?.Delta ?? TimeSpan.FromMinutes(1));
                throw RateLimited();
            }
            response.EnsureSuccessStatusCode();
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(timeout.Token), cancellationToken: timeout.Token);
            var books = Parse(json.RootElement);
            if (cache.Count >= 32) cache.Remove(cache.MinBy(entry => entry.Value.Expires).Key);
            cache[path] = (books, DateTimeOffset.UtcNow.AddMinutes(5));
            return books;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new MetadataProviderException(504, "Open Library took too long to respond. Try again later or enter metadata manually.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException)
        {
            throw new MetadataProviderException(502, "Open Library is unavailable or returned an invalid response. Try again later or enter metadata manually.");
        }
        finally { if (entered) gate.Release(); }
    }

    private static MetadataProviderException RateLimited() => new(429, "Open Library is rate limited. Wait before searching again.");

    private static EbookMetadata[] Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("docs", out var docs) || docs.ValueKind != JsonValueKind.Array)
            throw new JsonException();
        var books = new List<EbookMetadata>(Limit);
        foreach (var doc in docs.EnumerateArray())
        {
            if (doc.ValueKind != JsonValueKind.Object || !doc.TryGetProperty("title", out var field) || Text(field) is not { } title) continue;
            var author = string.Join(", ", Values(doc, "author_name"));
            books.Add(new(title, author, Values(doc, "subject").FirstOrDefault() ?? ""));
            if (books.Count == Limit) break;
        }
        return books.ToArray();
    }

    private static IEnumerable<string> Values(JsonElement doc, string field)
    {
        if (!doc.TryGetProperty(field, out var values) || values.ValueKind != JsonValueKind.Array) yield break;
        var remaining = 512;
        foreach (var value in values.EnumerateArray())
        {
            if (Text(value) is not { } text) continue;
            if (text.Length > remaining) yield break;
            yield return text;
            remaining -= text.Length + 2; // Joined fields use ", " between values.
        }
    }

    private static string? Text(JsonElement value) => value.ValueKind == JsonValueKind.String && value.GetString()?.Trim() is { Length: > 0 and <= 512 } text && !text.Any(char.IsControl) ? text : null;

    public void Dispose() { client.Dispose(); gate.Dispose(); }
}
