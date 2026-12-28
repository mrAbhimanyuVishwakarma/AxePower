using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AxePower.Core.Services.Accounts;
using AxePower.Core.Services.Diagnostics;

namespace AxePower.Core.Services.Support;

public sealed record IssueReportResult(
    bool Success,
    string Message,
    int? IssueNumber = null,
    string? IssueUrl = null,
    bool NeedsSignIn = false,
    bool CanUseBrowserFallback = false);

public interface IIssueReportService
{
    string BuildRedactedDiagnosticsSnippet(IReadOnlyList<DiagnosticsBundleItem> items);
    string BuildPrefilledGitHubIssueUrl(string title, string description, IReadOnlyList<DiagnosticsBundleItem> items);
    Task<IssueReportResult> SubmitIssueAsync(string title, string description, IReadOnlyList<DiagnosticsBundleItem> items, CancellationToken ct = default);
}

/// <summary>
/// Submits redacted diagnostics (only system-summary and recent error/warning lines — never
/// settings, personal paths, or secrets) to the authenticated Supabase <c>create-github-issue</c>
/// Edge Function. No GitHub token ever ships inside the client app.
/// </summary>
public sealed partial class IssueReportService : IIssueReportService, IDisposable
{
    public const string DefaultRepo = "mrAbhimanyuVishwakarma/AxePower_Download";
    private const int MaxDiagnosticsChars = 6000;
    private const int MaxErrorLines = 40;

    private readonly AccountService _accountService;
    private readonly SupabaseProject _project;
    private readonly HttpClient _http;
    private readonly LogService? _log;

    public IssueReportService(
        AccountService accountService,
        LogService? log = null,
        SupabaseProject? project = null,
        HttpMessageHandler? handler = null)
    {
        _accountService = accountService;
        _log = log;
        _project = project ?? SupabaseProject.AxePower;
        _http = new HttpClient(handler ?? new SocketsHttpHandler(), disposeHandler: true)
        {
            BaseAddress = _project.Url,
            Timeout = TimeSpan.FromSeconds(20)
        };
    }

    public void Dispose() => _http.Dispose();

    public string BuildRedactedDiagnosticsSnippet(IReadOnlyList<DiagnosticsBundleItem> items)
    {
        var sb = new StringBuilder();

        var summary = items.FirstOrDefault(i => i.Name == "system-summary.txt");
        if (summary != null)
        {
            sb.AppendLine("=== System Summary ===");
            sb.AppendLine(ScrubSecrets(LogRedactor.Redact(summary.Content)).Trim());
        }

        // Only include recent ERROR / WARN lines from daily logs; never include settings.json or UninstallLogs.
        var errorLines = new List<string>();
        foreach (var logItem in items.Where(i => i.Name.StartsWith("logs/", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var line in logItem.Content.Split('\n'))
            {
                if (line.Contains("\"ERROR\"", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("\"WARN", StringComparison.OrdinalIgnoreCase))
                {
                    errorLines.Add(ScrubSecrets(LogRedactor.Redact(line.Trim())));
                }
            }
        }

        if (errorLines.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("=== Recent Errors & Warnings ===");
            foreach (var line in errorLines.TakeLast(MaxErrorLines))
                sb.AppendLine(line);
        }

        var result = sb.ToString().Trim();
        return result.Length > MaxDiagnosticsChars ? result[..MaxDiagnosticsChars] : result;
    }

    public string BuildPrefilledGitHubIssueUrl(string title, string description, IReadOnlyList<DiagnosticsBundleItem> items)
    {
        string cleanTitle = ScrubSecrets((title ?? string.Empty).Trim());
        if (cleanTitle.Length > 120) cleanTitle = cleanTitle[..120];

        string cleanDesc = ScrubSecrets((description ?? string.Empty).Trim());
        string snippet = BuildRedactedDiagnosticsSnippet(items);
        if (snippet.Length > 2800) snippet = snippet[..2800];

        string body = string.Join("\n", new[]
        {
            "### Description",
            string.IsNullOrWhiteSpace(cleanDesc) ? "_Describe what happened_" : cleanDesc,
            "",
            "### Redacted System & Error Summary",
            "```text",
            snippet,
            "```"
        });

        return $"https://github.com/{DefaultRepo}/issues/new" +
               $"?title={Uri.EscapeDataString($"[App Report] {cleanTitle}")}" +
               $"&body={Uri.EscapeDataString(body)}";
    }

    public async Task<IssueReportResult> SubmitIssueAsync(
        string title,
        string description,
        IReadOnlyList<DiagnosticsBundleItem> items,
        CancellationToken ct = default)
    {
        string cleanTitle = ScrubSecrets((title ?? string.Empty).Trim());
        if (cleanTitle.Length < 4)
            return new IssueReportResult(false, "Please enter an issue title (at least 4 characters).");

        string? token = await _accountService.TryGetAccessTokenAsync(ct);
        if (string.IsNullOrWhiteSpace(token))
        {
            return new IssueReportResult(
                false,
                "Sign in on the Profile page to submit issues automatically, or use Open in Browser.",
                NeedsSignIn: true,
                CanUseBrowserFallback: true);
        }

        string diagnostics = BuildRedactedDiagnosticsSnippet(items);
        string cleanDesc = ScrubSecrets((description ?? string.Empty).Trim());

        var payload = new JsonObject
        {
            ["title"] = cleanTitle.Length > 120 ? cleanTitle[..120] : cleanTitle,
            ["description"] = cleanDesc.Length > 3000 ? cleanDesc[..3000] : cleanDesc,
            ["diagnostics"] = diagnostics
        };

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "functions/v1/create-github-issue");
            req.Headers.Add("apikey", _project.PublishableKey);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");

            using var res = await _http.SendAsync(req, ct);
            string bodyText = await res.Content.ReadAsStringAsync(ct);

            if (res.StatusCode == HttpStatusCode.Created || res.IsSuccessStatusCode)
            {
                var json = JsonNode.Parse(bodyText);
                int? number = json?["issueNumber"]?.GetValue<int>();
                string? url = json?["issueUrl"]?.GetValue<string>();
                _log?.LogInfo($"[Diagnostics] Submitted redacted GitHub issue #{number}.");
                return new IssueReportResult(true, $"Issue #{number} created on GitHub.", number, url);
            }

            if (res.StatusCode == HttpStatusCode.TooManyRequests)
                return new IssueReportResult(false, "Rate limit reached (max 3 issues per hour). Try again later.");

            if (res.StatusCode == HttpStatusCode.Unauthorized)
                return new IssueReportResult(false, "Session expired. Sign in again or use Open in Browser.", NeedsSignIn: true, CanUseBrowserFallback: true);

            return new IssueReportResult(
                false,
                "Automatic issue proxy is unavailable right now. You can open the pre-filled issue in your browser instead.",
                CanUseBrowserFallback: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _log?.LogWarning($"[Diagnostics] Issue submit network error: {ex.Message}");
            return new IssueReportResult(
                false,
                "Could not reach the issue service. Use Open in Browser or save the redacted bundle.",
                CanUseBrowserFallback: true);
        }
    }

    internal static string ScrubSecrets(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        string s = GhTokenRegex().Replace(input, "[REDACTED_GH_TOKEN]");
        s = GhPatRegex().Replace(s, "[REDACTED_GH_PAT]");
        s = SbKeyRegex().Replace(s, "[REDACTED_SB_KEY]");
        s = JwtRegex().Replace(s, "[REDACTED_JWT]");
        s = UserPathRegex().Replace(s, @"C:\Users\[USER]");
        return s;
    }

    [GeneratedRegex(@"(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9_]{16,}")]
    private static partial Regex GhTokenRegex();

    [GeneratedRegex(@"github_pat_[A-Za-z0-9_]{20,}")]
    private static partial Regex GhPatRegex();

    [GeneratedRegex(@"sb_(?:publishable|secret)_[A-Za-z0-9_\-]+")]
    private static partial Regex SbKeyRegex();

    [GeneratedRegex(@"eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}")]
    private static partial Regex JwtRegex();

    [GeneratedRegex(@"[A-Za-z]:\\Users\\[^\\\r\n]+", RegexOptions.IgnoreCase)]
    private static partial Regex UserPathRegex();
}
