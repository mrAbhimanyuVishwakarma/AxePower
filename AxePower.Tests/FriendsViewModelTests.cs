using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AxePower.App.ViewModels;
using AxePower.Core.Models.Friends;
using AxePower.Core.Services;
using AxePower.Core.Services.Accounts;
using AxePower.Core.Services.Friends;
using AxePower.Core.Services.Music;

namespace AxePower.Tests;

public class FriendsViewModelTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"axepower_friends_vm_{Guid.NewGuid():N}");
    private readonly LogService _log = new();
    private readonly AccountService _accountService;
    private readonly SettingsService _settingsService;
    private readonly NotificationService _notifications;
    private readonly FriendsService _friendsService;
    private readonly FriendsViewModel _vm;

    public FriendsViewModelTests()
    {
        Directory.CreateDirectory(_tempDir);
        _accountService = new AccountService(
            new StubAccountApi(),
            new AccountSessionStore(_log, _tempDir),
            new SystemClock(),
            _log);
        _settingsService = new SettingsService(_log, _tempDir);
        _notifications = new NotificationService(_settingsService);
        _friendsService = new FriendsService(_log, _tempDir);
        _vm = new FriendsViewModel(_friendsService, _accountService, _notifications);
    }

    public void Dispose()
    {
        _vm.Dispose();
        _accountService.Dispose();
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }

    [Fact]
    public void SquadChannelAndLinkSharingCommands_AllWork()
    {
        _vm.ToggleCreateGuildCommand.Execute(null);
        Assert.True(_vm.IsCreateGuildOpen);

        _vm.NewGuildName = "Test Squad";
        _vm.CreateGuildCommand.Execute(null);
        Assert.False(_vm.IsCreateGuildOpen);
        Assert.Equal("Test Squad", _vm.SelectedGuildName);
        Assert.StartsWith("AXE-", _vm.SelectedGuildInviteCode);

        // Join via full share link (axepower://friends/join/...)
        string shareLink = $"axepower://friends/join/{_vm.SelectedGuildInviteCode}";
        _vm.JoinInviteCode = shareLink;
        _vm.JoinGuildByInviteCommand.Execute(null);
        Assert.Equal("Test Squad", _vm.SelectedGuildName);

        // Create text and voice channels
        _vm.ToggleCreateChannelCommand.Execute(null);
        Assert.True(_vm.IsCreateChannelOpen);
        _vm.NewChannelName = "strategy";
        _vm.NewChannelIsVoice = false;
        _vm.CreateChannelCommand.Execute(null);
        Assert.Contains(_vm.TextChannels, c => c.Name == "strategy");

        _vm.NewChannelName = "Voice 2";
        _vm.NewChannelIsVoice = true;
        _vm.CreateChannelCommand.Execute(null);
        Assert.Contains(_vm.VoiceChannels, c => c.Name == "Voice 2");

        // Collapse toggles
        _vm.ToggleTextChannelsCommand.Execute(null);
        _vm.ToggleVoiceChannelsCommand.Execute(null);
        Assert.False(_vm.IsTextChannelsExpanded);
        Assert.False(_vm.IsVoiceChannelsExpanded);

        // Leave squad restores previous squad
        _vm.LeaveCurrentGuildCommand.Execute(null);
        Assert.Equal("AxePower Squad", _vm.SelectedGuildName);
    }

    [Fact]
    public void MessagingPinSearchEmojiAndChannelButtons_AllWork()
    {
        _vm.ToggleEmojiPickerCommand.Execute(null);
        Assert.True(_vm.IsEmojiPickerOpen);
        _vm.InsertEmojiCommand.Execute("🎮");
        Assert.False(_vm.IsEmojiPickerOpen);

        _vm.MessageDraft = "Ready to play " + _vm.MessageDraft;
        _vm.SendMessageCommand.Execute(null);
        Assert.Equal(string.Empty, _vm.MessageDraft);

        var sent = _vm.VisibleMessages.Last();
        Assert.Contains("Ready to play 🎮", sent.Content);

        // Pin & filter
        _vm.TogglePinMessageCommand.Execute(sent);
        _vm.TogglePinnedFilterCommand.Execute(null);
        Assert.True(_vm.ShowPinnedOnly);
        Assert.Contains(_vm.VisibleMessages, m => m.Id == sent.Id);
        _vm.TogglePinnedFilterCommand.Execute(null);

        // Search
        _vm.SearchQuery = "Ready to play";
        Assert.Single(_vm.VisibleMessages);
        _vm.SearchQuery = string.Empty;

        // Mute / Favorite / Members / Help toggles
        _vm.ToggleChannelMuteCommand.Execute(null);
        Assert.True(_vm.IsChannelMuted);
        _vm.ToggleChannelFavoriteCommand.Execute(null);
        Assert.True(_vm.IsChannelFavorite);
        _vm.ToggleMembersPanelCommand.Execute(null);
        Assert.False(_vm.IsMembersPanelVisible);
        _vm.ToggleHelpCommand.Execute(null);
        Assert.True(_vm.IsHelpOpen);

        // Delete message
        _vm.DeleteMessageCommand.Execute(sent);
        Assert.DoesNotContain(_vm.VisibleMessages, m => m.Id == sent.Id);
    }

    [Fact]
    public void HomeFriendsDmAudioAndScreenShareOnOff_AllWork()
    {
        // Home & Add Friend
        _vm.SelectHomeCommand.Execute(null);
        Assert.True(_vm.IsHomeSelected);
        Assert.True(_vm.IsHomeFriendsDashboard);

        _vm.AddFriendUsername = "@alex";
        _vm.AddFriendCommand.Execute(null);
        Assert.Contains(_vm.DirectMessages, d => d.Name == "alex");
        Assert.False(_vm.IsHomeFriendsDashboard);

        // Mic Mute, Deafen, Status Cycle
        _vm.ToggleMicMuteCommand.Execute(null);
        Assert.True(_vm.IsMicMuted);
        _vm.ToggleDeafenCommand.Execute(null);
        Assert.True(_vm.IsDeafened);
        Assert.True(_vm.IsMicMuted);

        _vm.CycleSelfStatusCommand.Execute(null);
        Assert.Equal(FriendPresenceStatus.Idle, _vm.SelfStatus);

        // Voice & Screen Share On/Off
        _vm.SelectGuildCommand.Execute("g_axepower");
        _vm.JoinFirstVoiceChannelCommand.Execute(null);
        Assert.True(_vm.IsInVoiceChannel);

        Assert.Equal("Share Screen", _vm.ScreenShareButtonText);
        _vm.SelectedResolution = "4K";
        _vm.SelectedFps = 120;
        _vm.ToggleScreenShareCommand.Execute(null);
        Assert.True(_vm.IsScreenSharing);
        Assert.Equal("Stop Sharing", _vm.ScreenShareButtonText);

        // Off
        _vm.ToggleScreenShareCommand.Execute(null);
        Assert.False(_vm.IsScreenSharing);
        Assert.Equal("Share Screen", _vm.ScreenShareButtonText);

        // Leave voice stops screen share too
        _vm.ToggleScreenShareCommand.Execute(null);
        Assert.True(_vm.IsScreenSharing);
        _vm.LeaveVoiceCommand.Execute(null);
        Assert.False(_vm.IsInVoiceChannel);
        Assert.False(_vm.IsScreenSharing);
    }

    private sealed class StubAccountApi : IAccountApi
    {
        public Task<AuthSession?> SignUpAsync(string email, string password, IReadOnlyDictionary<string, string> metadata, CancellationToken ct) => Task.FromResult<AuthSession?>(null);
        public Task<AuthSession> SignInWithPasswordAsync(string email, string password, CancellationToken ct) => throw new NotImplementedException();
        public Task<AuthSession> RefreshAsync(string refreshToken, CancellationToken ct) => throw new NotImplementedException();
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
