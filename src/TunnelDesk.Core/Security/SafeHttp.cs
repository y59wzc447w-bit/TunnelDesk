using System.Net;

namespace TunnelDesk.Core.Security;

public static class SafeHttp
{
    // Redirects are handled explicitly so HTTPS can never be downgraded.
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }) { Timeout = TimeSpan.FromSeconds(90) };
    static SafeHttp()
    {
        Client.DefaultRequestHeaders.UserAgent.ParseAdd("TunnelDesk-Client");
        Client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        Client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
    }
    public static Uri RequireHttps(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.UserInfo.Length != 0)
            throw new InvalidDataException("Для загрузок требуется HTTPS без логина в URL.");
        return uri;
    }
    public static async Task DownloadAsync(string url, Stream target, long limit, CancellationToken ct = default)
    {
        var uri = RequireHttps(url);
        for (var redirects = 0; redirects <= 5; redirects++)
        {
            using var response = await Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                uri = RequireHttps(new Uri(uri, response.Headers.Location ?? throw new InvalidDataException("Нет Location.")).AbsoluteUri);
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("Превышен лимит загрузки.");
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[65536]; long total = 0; int count;
            while ((count = await input.ReadAsync(buffer, ct)) > 0)
            {
                total += count;
                if (total > limit) throw new InvalidDataException("Превышен лимит загрузки.");
                await target.WriteAsync(buffer.AsMemory(0, count), ct);
            }
            return;
        }
        throw new InvalidDataException("Слишком много перенаправлений.");
    }
    public static async Task<string> TextAsync(string url, int limit, CancellationToken ct = default)
    {
        using var stream = new MemoryStream();
        await DownloadAsync(url, stream, limit, ct);
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }
}
