using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AxePower.Core.Services;
using AxePower.Core.Services.Accounts;
using AxePower.Core.Services.Diagnostics;
using AxePower.Core.Services.Music;
using AxePower.Core.Services.Support;

namespace AxePower.Tests;

public class IssueReportServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"axepower_issue_{Guid.NewGuid():N}");
    private readonly LogService _log = new();

    public IssueReportServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }

    [Fact]
    public void BuildRedactedDiagnosticsSnippet_ExcludesSettingsAndScrubsSecrets()
    {
        var account = new AccountService(new StubApi(), new AccountSessionStore(_log, _tempDir), new SystemClock(), _log);
        using var service = new IssueReportService(account, _log);

        var items = new List<DiagnosticsBundleItem>
        {
            new("system-summary.txt", "summary", "App: 2.1.7\nUserPath: C:\\Users\\secretuser\\AppData"),
            new("settings.json", "settings", "{\"secretKey\":\"should_never_appear\"}"),
            new("logs/axepower.jsonl", "logs",
                "{\"level\":\"INFO\",\"message\":\"normal startup\"}\n" +
                "{\"level\":\"ERROR\",\"message\":\"failed with token ghp_1234567890abcdef123456 and sb_publishable_abc123\"}")
        };

        var snippet = service.BuildRedactedDiagnosticsSnippet(items);

        Assert.Contains("App: 2.1.7", snippet);
        Assert.DoesNotContain("secretuser", snippet);
        Assert.DoesNotContain("should_never_appear", snippet);
        Assert.DoesNotContain("normal startup", snippet);
        Assert.DoesNotContain("ghp_1234567890abcdef123456", snippet);
        Assert.DoesNotContain("sb_publishable_abc123", snippet);
        Assert.Contains("[REDACTED", snippet);
        Assert.Contains("[REDACTED_SB_KEY]", snippet);
    }

    [Fact]
    public async Task SubmitIssue_WhenSignedOut_RequestsSignInWithBrowserFallback()
    {
        var account = new AccountService(new StubApi(), new AccountSessionStore(_log, _tempDir), new SystemClock(), _log);
        using var service = new IssueReportService(account, _log);

        var result = await service.SubmitIssueAsync("Game Mode bug", "Details", Array.Empty<DiagnosticsBundleItem>());

        Assert.False(result.Success);
        Assert.True(result.NeedsSignIn);
        Assert.True(result.CanUseBrowserFallback);
    }

    [Fact]
    public async Task SubmitIssue_WhenSignedIn_PostsToEdgeFunctionAndReturnsIssueUrl()
    {
        var store = new AccountSessionStore(_log, _tempDir);
        store.Save(new StoredAccountSession
        {
            AccessToken = "jwt_access_token_value",
            RefreshToken = "refresh_token_value",
            ExpiresAtUtc = DateTime.UtcNow.AddHours(1),
            UserId = "user-1",
            Email = "user@example.com",
            Provider = "github"
        });

        var account = new AccountService(new StubApi(), store, new SystemClock(), _log);
        await account.InitializeAsync();

        var handler = new StubHttpHandler(HttpStatusCode.Created, "{\"issueNumber\":42,\"issueUrl\":\"https://github.com/mrAbhimanyuVishwakarma/AxePower_Download/issues/42\"}");
        using var service = new IssueReportService(account, _log, SupabaseProject.AxePower, handler);

        var items = new List<DiagnosticsBundleItem>
        {
            new("system-summary.txt", "summary", "App: 2.1.7")
        };

        var result = await service.SubmitIssueAsync("Battery sync check", "Steps", items);

        Assert.True(result.Success);
        Assert.Equal(42, result.IssueNumber);
        Assert.Equal("https://github.com/mrAbhimanyuVishwakarma/AxePower_Download/issues/42", result.IssueUrl);
    }

    private sealed class StubHttpHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
    }

    private sealed class StubApi : IAccountApi
    {
        public Task<AuthSession?> SignUpAsync(string email, string password, IReadOnlyDictionary<string, string> metadata, CancellationToken ct) => Task.FromResult<AuthSession?>(null);
        public Task<AuthSession> SignInWithPasswordAsync(string email, string password, CancellationToken ct) => throw new NotImplementedException();
        public Task<AuthSession> RefreshAsync(string refreshToken, CancellationToken ct) => Task.FromResult(new AuthSession("jwt_access_token_value", refreshToken, DateTime.UtcNow.AddHours(1), "user-1", "user@example.com", "github", new Dictionary<string, string>()));
        public Uri BuildSignInUrl(AccountProvider provider, Uri redirect, string codeChallenge) => new("https://example.invalid");
        public Task<AuthSession> ExchangeCodeAsync(AccountProvider provider, string code, string codeVerifier, CancellationToken ct) => throw new NotImplementedException();
        public Task RequestPasswordResetAsync(string email, CancellationToken ct) => Task.CompletedTask;
        public Task SignOutAsync(string accessToken, CancellationToken ct) => Task.CompletedTask;
        public Task<AccountProfile?> GetProfileAsync(string accessToken, string userId, CancellationToken ct) => Task.FromResult<AccountProfile?>(null);
        public Task<AccountProfile> CreateProfileAsync(string accessToken, string userId, string username, string displayName, string? avatarUrl, CancellationToken ct) => throw new NotImplementedException();
        public Task<AccountProfile> UpdateProfileAsync(string accessToken, string userId, string? displayName, string? username, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> IsUsernameAvailableAsync(string username, CancellationToken ct) => Task.FromResult(true);
        public Task DeleteAccountAsync(string accessToken, CancellationToken ct) => Task.CompletedTask;
    }
}
