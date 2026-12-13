using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Glasstake.Publish;

/// <param name="Url">The pull request's web page.</param>
public sealed record PullRequest(int Number, string Url, string Title, string Body);

/// <summary>
/// The pull request part of a forge (GitHub today). <c>repository</c> is owner/name.
/// </summary>
public interface IPullRequestApi
{
    /// <summary>
    /// The open pull request from <paramref name="branch"/> (in the same repository) into any base, or null.
    /// </summary>
    Task<PullRequest?> FindOpenAsync(string repository, string branch, CancellationToken cancellationToken = default);

    Task<PullRequest> CreateAsync(string repository, string branch, string baseBranch, string title, string body, bool draft, CancellationToken cancellationToken = default);

    Task<PullRequest> UpdateAsync(string repository, int number, string title, string body, CancellationToken cancellationToken = default);
}

/// <summary>
/// GitHub's REST API for pull requests. The token comes from the environment (never from a file) and is only sent to
/// the API host.
/// </summary>
public sealed class GitHubPullRequests : IPullRequestApi
{
    public const string DefaultApi = "https://api.github.com";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private readonly HttpClient _http;

    public GitHubPullRequests(string token, string? apiUrl = null, HttpMessageHandler? handler = null)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new ArgumentException("A token is needed to open pull requests.", nameof(token));

        _http = handler == null ? new HttpClient() : new HttpClient(handler);
        _http.BaseAddress = new Uri((string.IsNullOrWhiteSpace(apiUrl) ? DefaultApi : apiUrl).TrimEnd('/') + "/");
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Glasstake", "0.1"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        _http.Timeout = TimeSpan.FromSeconds(60);
    }

    public async Task<PullRequest?> FindOpenAsync(string repository, string branch, CancellationToken cancellationToken = default)
    {
        var owner = repository.Split('/')[0];
        var list = await SendAsync<List<Pr>>(HttpMethod.Get, $"repos/{repository}/pulls?state=open&head={Uri.EscapeDataString(owner + ":" + branch)}&per_page=10", null, cancellationToken);

        return list?.Select(s => s.ToPullRequest()).FirstOrDefault();
    }

    public async Task<PullRequest> CreateAsync(string repository, string branch, string baseBranch, string title, string body, bool draft, CancellationToken cancellationToken = default)
    {
        var pr = await SendAsync<Pr>(HttpMethod.Post, $"repos/{repository}/pulls", new { title, head = branch, @base = baseBranch, body, draft, maintainer_can_modify = true }, cancellationToken);
        return pr?.ToPullRequest() ?? throw new PublishException("GitHub returned no pull request.");
    }

    public async Task<PullRequest> UpdateAsync(string repository, int number, string title, string body, CancellationToken cancellationToken = default)
    {
        var pr = await SendAsync<Pr>(HttpMethod.Patch, $"repos/{repository}/pulls/{number}", new { title, body }, cancellationToken);
        return pr?.ToPullRequest() ?? throw new PublishException("GitHub returned no pull request.");
    }

    private async Task<T?> SendAsync<T>(HttpMethod method, string path, object? content, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);

        if (content != null)
            request.Content = JsonContent.Create(content, options: Json);

        HttpResponseMessage response;

        try
        {
            response = await _http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new PublishException($"GitHub could not be reached ({_http.BaseAddress}): {ex.Message}", ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var text = await response.Content.ReadAsStringAsync(cancellationToken);
                var hint = text.Contains("not permitted to create or approve pull requests", StringComparison.OrdinalIgnoreCase)
                    ? " The branch is pushed. A repository admin must allow it: Settings > Actions > General > Workflow permissions > \"Allow GitHub Actions to create and approve pull requests\" (or use a token that is not GITHUB_TOKEN)."
                    : (int)response.StatusCode is 401 or 403 or 404
                        ? " Check that the token can write pull requests and contents of this repository."
                        : "";
                throw new PublishException($"GitHub {method} {path.Split('?')[0]} failed: {(int)response.StatusCode} {Message(text)}{hint}");
            }

            return await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken);
        }
    }

    private static string Message(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var message = doc.RootElement.TryGetProperty("message", out var m) ? m.GetString() : null;

            if (doc.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
                message += " " + string.Join("; ", errors.EnumerateArray().Select(s => s.TryGetProperty("message", out var e) ? e.GetString() : s.ToString()));

            return message?.Trim() ?? body;
        }
        catch (JsonException)
        {
            return body.Length > 200 ? body[..200] : body;
        }
    }

    private sealed record Pr(int Number, [property: JsonPropertyName("html_url")] string HtmlUrl, string? Title, string? Body)
    {
        public PullRequest ToPullRequest() => new(Number, HtmlUrl, Title ?? "", Body ?? "");
    }

    /// <summary>
    /// owner/name of a GitHub remote URL (https, ssh or scp-like), or null for other hosts.
    /// </summary>
    public static string? RepositoryOf(string remoteUrl, string host = "github.com")
    {
        var match = Regex.Match(remoteUrl.Trim(), @"^(?:https?://(?:[^@/]+@)?|ssh://(?:[^@/]+@)?|[^@/]+@)" + Regex.Escape(host) + @"(?::\d+)?[:/]([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+?)(?:\.git)?/?$", RegexOptions.IgnoreCase);
        return match.Success ? $"{match.Groups[1].Value}/{match.Groups[2].Value}" : null;
    }
}
