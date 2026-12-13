using System.Diagnostics;
using System.Text;
using Glasstake.Publish;

namespace Glasstake.Publish.Tests;

/// <summary>
/// A docs "remote" (local bare repository with a main branch) and a checkout of it, in a temp folder. Stands in for
/// GitHub's git side; <see cref="FakePullRequests"/> stands in for its API.
/// </summary>
public sealed class DocsRemote : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "glasstake-publish-tests", Guid.NewGuid().ToString("N")[..10]);

    public string Bare => Path.Combine(Root, "docs.git");

    /// <summary>
    /// The user's checkout of the docs repository (the registry lives in it).
    /// </summary>
    public string Checkout => Path.Combine(Root, "docs");

    /// <summary>
    /// Where the "check run" wrote its files.
    /// </summary>
    public string Out => Path.Combine(Root, "out");

    public DocsRemote()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Out);
        Git(Root, "init", "--quiet", "--bare", "--initial-branch=main", Bare);
        Git(Root, "clone", "--quiet", Bare, Checkout);
        Git(Checkout, "checkout", "--quiet", "-b", "main");
        File.WriteAllText(Path.Combine(Checkout, "README.md"), "# Docs\n");
        Directory.CreateDirectory(Path.Combine(Checkout, "docs", "videos"));
        File.WriteAllBytes(Path.Combine(Checkout, "docs", "videos", "export.mp4"), Bytes("old video"));
        Commit(Checkout, "Initial docs");
        Git(Checkout, "push", "--quiet", "-u", "origin", "main");
    }

    public static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    /// <summary>
    /// Writes a file under <see cref="Out"/> and returns its full path.
    /// </summary>
    public string Write(string relative, string content)
    {
        var path = Path.Combine(Out, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Bytes(content));
        return path;
    }

    /// <summary>
    /// The content of a file on a branch of the remote, or null when the branch or file does not exist.
    /// </summary>
    public string? OnRemote(string branch, string path)
    {
        var result = TryGit(Bare, "show", $"{branch}:{path}");
        return result.Code == 0 ? result.Output : null;
    }

    public bool BranchExists(string branch) => TryGit(Bare, "rev-parse", "--verify", "--quiet", "refs/heads/" + branch).Code == 0;

    public int CommitsAhead(string branch) => int.Parse(Git(Bare, "rev-list", "--count", $"main..{branch}"));

    public static void Commit(string folder, string message)
    {
        Git(folder, "add", "--all");
        Git(folder, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--quiet", "-m", message);
    }

    public static string Git(string folder, params string[] args)
    {
        var result = TryGit(folder, args);
        return result.Code == 0 ? result.Output : throw new InvalidOperationException($"git {string.Join(' ', args)}: {result.Error}");
    }

    public static (int Code, string Output, string Error) TryGit(string folder, params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };

        foreach (var arg in args)
            info.ArgumentList.Add(arg);

        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output.Result.TrimEnd('\r', '\n'), error.Trim());
    }

    public void Dispose()
    {
        try
        {
            //git marks pack files read-only, which Directory.Delete refuses on Windows.
            foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);

            Directory.Delete(Root, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>
/// Records pull request calls and keeps open pull requests in memory, like GitHub would.
/// </summary>
public sealed class FakePullRequests : IPullRequestApi
{
    public sealed record Created(string Repository, string Branch, string Base, string Title, string Body, bool Draft);

    public List<Created> Creates { get; } = [];

    public List<(int Number, string Title, string Body)> Updates { get; } = [];

    public Dictionary<string, PullRequest> Open { get; } = [];

    public int Finds { get; private set; }

    public Task<PullRequest?> FindOpenAsync(string repository, string branch, CancellationToken cancellationToken = default)
    {
        Finds++;
        return Task.FromResult(Open.GetValueOrDefault(repository + ":" + branch));
    }

    public Task<PullRequest> CreateAsync(string repository, string branch, string baseBranch, string title, string body, bool draft, CancellationToken cancellationToken = default)
    {
        Creates.Add(new Created(repository, branch, baseBranch, title, body, draft));
        var number = Creates.Count + 40;
        var pr = new PullRequest(number, $"https://github.com/{repository}/pull/{number}", title, body);
        Open[repository + ":" + branch] = pr;
        return Task.FromResult(pr);
    }

    public Task<PullRequest> UpdateAsync(string repository, int number, string title, string body, CancellationToken cancellationToken = default)
    {
        Updates.Add((number, title, body));
        var key = Open.First(f => f.Value.Number == number).Key;
        var pr = Open[key] with { Title = title, Body = body };
        Open[key] = pr;
        return Task.FromResult(pr);
    }
}
