using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using PanelHaven.Web;

internal static class EbookMatchChecks
{
    public static async Task RunAsync()
    {
        const string title = "A & B?limit=100";
        const string author = "Renée + Co";
        var longName = new string('a', 512);
        var calls = new List<long>();
        using var provider = new OpenLibrarySearch(new Handler(request =>
        {
            calls.Add(Stopwatch.GetTimestamp());
            var uri = request.RequestUri!;
            var query = QueryHelpers.ParseQuery(uri.Query);
            if (uri.GetLeftPart(UriPartial.Path) != "https://openlibrary.org/search.json" || query["title"] != title
                || query["fields"] != "title,author_name,subject" || query["limit"] != "5" || request.Method != HttpMethod.Get
                || !request.Headers.UserAgent.ToString().Contains("PanelHaven/") || request.Headers.Authorization != null)
                throw new Exception("Unexpected Open Library endpoint, fields, limit, title or identification.");
            if (calls.Count == 1 && query["author"] == author)
                return Json(new { docs = new object[] {
                    new { title = "   " }, new { title = " Book ", author_name = new[] { "One", "Two" }, subject = new[] { "", " Fiction ", "Other" } },
                    new { title = "Sparse" }, new { title = "Long", author_name = new[] { longName, "Overflow" } },
                    new { title = "Fourth" }, new { title = "Fifth" }, new { title = "Extra" } } });
            if (calls.Count == 2 && !query.ContainsKey("author")) return Json(new { docs = Array.Empty<object>() });
            throw new Exception("Open Library match made an extra request or encoded the author incorrectly.");
        }));
        var results = await provider.SearchAsync(title, author);
        if (!results.SequenceEqual(new EbookMetadata[] { new("Book", "One, Two", "Fiction"), new("Sparse", "", ""),
            new("Long", longName, ""), new("Fourth", "", ""), new("Fifth", "", "") }))
            throw new Exception("Open Library suggestions lost metadata, ordering or the five-book cap.");
        await provider.SearchAsync(" " + title, author);
        if ((await provider.SearchAsync(title, null)).Length != 0 || calls.Count != 2 || Stopwatch.GetElapsedTime(calls[0], calls[1]) < TimeSpan.FromMilliseconds(950))
            throw new Exception("Repeated requests were not cached or paced, or an empty search was misreported.");
        await Error(() => provider.SearchAsync("  ", null), 400);
        await Error(() => provider.SearchAsync(title, "embedded\ncontrol"), 400);
        await Error(() => provider.SearchAsync(new string('x', 513), null), 400);

        var limitedCalls = 0;
        using var limited = new OpenLibrarySearch(new Handler(_ =>
        {
            limitedCalls++;
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(2));
            return response;
        }));
        await Error(() => limited.SearchAsync(title, null), 429);
        await Error(() => limited.SearchAsync("Another book", null), 429);
        if (limitedCalls != 1) throw new Exception("Open Library Retry-After was ignored.");

        foreach (var response in new Func<HttpResponseMessage>[] {
            () => new(HttpStatusCode.BadGateway) { Content = new StringContent("private upstream detail") },
            () => Json(new { docs = "private upstream detail" }),
            () => new(HttpStatusCode.OK) { Content = new StringContent("{\"docs\":[]}" + new string(' ', 512 * 1024)) },
            () => throw new HttpRequestException("private upstream detail") })
        {
            using var unavailable = new OpenLibrarySearch(new Handler(_ => response()));
            await Error(() => unavailable.SearchAsync(title, null), 502);
        }
        using var slow = new OpenLibrarySearch(new Handler(_ => throw new TaskCanceledException()));
        await Error(() => slow.SearchAsync(title, null), 504);
    }

    private static HttpResponseMessage Json(object data) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(data)) };
    private static async Task Error(Func<Task> action, int status)
    {
        try { await action(); }
        catch (MetadataProviderException ex) when (ex.StatusCode == status && ex.InnerException == null && !ex.Message.Contains("private upstream detail")) { return; }
        throw new Exception($"Expected sanitized Open Library error {status}.");
    }
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(respond(request));
    }
}
