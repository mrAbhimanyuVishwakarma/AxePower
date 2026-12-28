using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AxePower.App.Helpers;
using AxePower.Core.Models.Friends;
using AxePower.Core.Services;
using AxePower.Core.Services.Accounts;
using AxePower.Core.Services.Friends;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AxePower.App.ViewModels;

public sealed record FriendGuildItem(
    string Id,
    string Name,
    string Initials,
    bool IsFavorite,
    bool IsSelected,
    bool HasActiveVoice);

public sealed record FriendChannelItem(
    string Id,
    string GuildId,
    string Name,
    FriendChannelKind Kind,
    string Topic,
    bool IsSelected,
    bool IsVoiceActive,
    bool IsFavorite);

public sealed partial class FriendsViewModel : ObservableObject, IDisposable
{
    private readonly FriendsService _friendsService;
    private readonly AccountService _accountService;
    private readonly NotificationService _notificationService;
    private readonly DispatcherTimer _screenCaptureTimer;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSquadMode))]
    private bool _isHomeSelected;

    [ObservableProperty]
    private bool _showFavoritesOnly;

    [ObservableProperty]
    private bool _isTextChannelsExpanded = true;

    [ObservableProperty]
    private bool _isVoiceChannelsExpanded = true;

    [ObservableProperty]
    private bool _isMembersPanelVisible = true;

    [ObservableProperty]
    private bool _isCreateGuildOpen;

    [ObservableProperty]
    private bool _isCreateChannelOpen;

    [ObservableProperty]
    private bool _isVoiceSettingsOpen;

    [ObservableProperty]
    private bool _isHelpOpen;

    [ObservableProperty]
    private bool _isEmojiPickerOpen;

    [ObservableProperty]
    private bool _showPinnedOnly;

    [ObservableProperty]
    private string _homeTab = "All";

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private string _messageDraft = string.Empty;

    [ObservableProperty]
    private string _newGuildName = string.Empty;

    [ObservableProperty]
    private string _joinInviteCode = string.Empty;

    [ObservableProperty]
    private string _newChannelName = string.Empty;

    [ObservableProperty]
    private bool _newChannelIsVoice;

    [ObservableProperty]
    private string _addFriendUsername = string.Empty;

    [ObservableProperty]
    private string _selectedGuildId = string.Empty;

    [ObservableProperty]
    private string _selectedGuildName = "AxePower Squad";

    [ObservableProperty]
    private string _selectedGuildInviteCode = "AXE-SQUAD";

    [ObservableProperty]
    private bool _isSelectedGuildFavorite;

    [ObservableProperty]
    private string _selectedChannelId = string.Empty;

    [ObservableProperty]
    private string _selectedChannelName = "general";

    [ObservableProperty]
    private string _selectedChannelTopic = "General chat & links";

    [ObservableProperty]
    private FriendChannelKind _selectedChannelKind = FriendChannelKind.Text;

    [ObservableProperty]
    private bool _isChannelMuted;

    [ObservableProperty]
    private bool _isChannelFavorite;

    [ObservableProperty]
    private string _activeVoiceChannelId = string.Empty;

    [ObservableProperty]
    private string _activeVoiceChannelName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVoiceStageVisible))]
    private bool _isInVoiceChannel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScreenShareButtonText))]
    private bool _isScreenSharing;

    [ObservableProperty]
    private BitmapSource? _screenPreviewImage;

    [ObservableProperty]
    private DisplayMonitorInfo? _selectedMonitor;

    [ObservableProperty]
    private string _selectedResolution = "1440p";

    [ObservableProperty]
    private int _selectedFps = 60;

    [ObservableProperty]
    private string _selfDisplayName = "You";

    [ObservableProperty]
    private string _selfUsername = "you";

    [ObservableProperty]
    private string _selfInitials = "YO";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelfStatusLabel))]
    private FriendPresenceStatus _selfStatus = FriendPresenceStatus.Online;

    [ObservableProperty]
    private bool _isMicMuted;

    [ObservableProperty]
    private bool _isDeafened;

    public ObservableCollection<FriendGuildItem> Guilds { get; } = new();
    public ObservableCollection<FriendChannelItem> TextChannels { get; } = new();
    public ObservableCollection<FriendChannelItem> VoiceChannels { get; } = new();
    public ObservableCollection<FriendChannelItem> DirectMessages { get; } = new();
    public ObservableCollection<FriendMember> OnlineMembers { get; } = new();
    public ObservableCollection<FriendMember> OfflineMembers { get; } = new();
    public ObservableCollection<FriendMember> FriendsList { get; } = new();
    public ObservableCollection<FriendMessage> VisibleMessages { get; } = new();
    public ObservableCollection<DisplayMonitorInfo> AvailableMonitors { get; } = new();

    public string[] AvailableResolutions { get; } = { "720p", "1080p", "1440p", "4K" };
    public int[] AvailableFps { get; } = { 30, 60, 120 };
    public string[] QuickEmojis { get; } = { "👍", "🎮", "🔥", "⚡", "😂", "🚀" };

    public string ScreenShareButtonText => IsScreenSharing ? "Stop Sharing" : "Share Screen";
    public bool IsSquadMode => !IsHomeSelected;
    public bool IsVoiceStageVisible => IsInVoiceChannel || SelectedChannelKind == FriendChannelKind.Voice;
    public bool IsHomeFriendsDashboard => IsHomeSelected && string.IsNullOrEmpty(SelectedChannelId);
    public bool IsTextChannelOrDmView => !IsHomeFriendsDashboard;
    public bool HasNoFriends => FriendsList.Count == 0;
    public bool HasNoMessages => VisibleMessages.Count == 0;

    public string SelfStatusLabel => SelfStatus switch
    {
        FriendPresenceStatus.Online => "Online",
        FriendPresenceStatus.Idle => "Idle",
        FriendPresenceStatus.DoNotDisturb => "Do Not Disturb",
        _ => "Offline"
    };

    public string ChannelPrefixGlyph => SelectedChannelKind switch
    {
        FriendChannelKind.Voice => "\uE767",
        FriendChannelKind.DirectMessage => "\uE77B",
        _ => "#"
    };

    public string MessageComposerPlaceholder => SelectedChannelKind == FriendChannelKind.DirectMessage
        ? $"Message @{SelectedChannelName}"
        : $"Message #{SelectedChannelName}";

    public string MemberCountLabel => $"{OnlineMembers.Count + OfflineMembers.Count} {(OnlineMembers.Count + OfflineMembers.Count == 1 ? "Member" : "Members")}";
    public string OnlineHeaderLabel => $"ONLINE — {OnlineMembers.Count}";
    public string OfflineHeaderLabel => $"OFFLINE — {OfflineMembers.Count}";

    public FriendsViewModel(
        FriendsService friendsService,
        AccountService accountService,
        NotificationService notificationService)
    {
        _friendsService = friendsService;
        _accountService = accountService;
        _notificationService = notificationService;

        _screenCaptureTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _screenCaptureTimer.Tick += OnScreenCaptureTick;

        RefreshMonitors();
        _accountService.StateChanged += OnAccountStateChanged;
        ApplyAccountIdentity(_accountService.State);
        ReloadFromService();
    }

    private void RefreshMonitors()
    {
        AvailableMonitors.Clear();
        foreach (var mon in ScreenCaptureHelper.GetMonitors())
            AvailableMonitors.Add(mon);
        SelectedMonitor ??= AvailableMonitors.FirstOrDefault();
    }

    private void OnScreenCaptureTick(object? sender, EventArgs e)
    {
        if (!IsScreenSharing || SelectedMonitor == null) return;
        var frame = ScreenCaptureHelper.CaptureMonitorFrame(SelectedMonitor);
        if (frame != null)
            ScreenPreviewImage = frame;
    }

    private void OnAccountStateChanged(object? sender, AccountState state)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
            ApplyAccountIdentity(state);
        else
            dispatcher.BeginInvoke(() => ApplyAccountIdentity(state));
    }

    private void ApplyAccountIdentity(AccountState state)
    {
        SelfDisplayName = state.Profile?.DisplayName ?? state.Email ?? "AxePower User";
        SelfUsername = state.Profile?.Username ?? "local";
        var initials = state.Initials;
        SelfInitials = string.IsNullOrEmpty(initials) ? "AX" : initials;

        _friendsService.SyncSelfIdentity(SelfDisplayName, SelfUsername, SelfInitials);
        ReloadFromService();
    }

    partial void OnSearchQueryChanged(string value) => RefreshMessages();
    partial void OnShowPinnedOnlyChanged(bool value) => RefreshMessages();
    partial void OnHomeTabChanged(string value) => ReloadFromService();
    partial void OnSelectedChannelIdChanged(string value)
    {
        OnPropertyChanged(nameof(IsHomeFriendsDashboard));
        OnPropertyChanged(nameof(IsTextChannelOrDmView));
    }
    partial void OnIsHomeSelectedChanged(bool value)
    {
        OnPropertyChanged(nameof(IsHomeFriendsDashboard));
        OnPropertyChanged(nameof(IsTextChannelOrDmView));
    }
    partial void OnSelectedChannelKindChanged(FriendChannelKind value)
    {
        OnPropertyChanged(nameof(IsVoiceStageVisible));
        OnPropertyChanged(nameof(ChannelPrefixGlyph));
        OnPropertyChanged(nameof(MessageComposerPlaceholder));
    }
    partial void OnSelectedChannelNameChanged(string value) =>
        OnPropertyChanged(nameof(MessageComposerPlaceholder));

    partial void OnSelectedResolutionChanged(string value) =>
        _friendsService.SetScreenShareQuality(value, SelectedFps);

    partial void OnSelectedFpsChanged(int value) =>
        _friendsService.SetScreenShareQuality(SelectedResolution, value);

    private void ReloadFromService()
    {
        var snap = _friendsService.GetSnapshot();

        IsHomeSelected = string.IsNullOrEmpty(snap.SelectedGuildId);
        SelectedGuildId = snap.SelectedGuildId ?? string.Empty;
        SelectedChannelId = snap.SelectedChannelId ?? string.Empty;
        ActiveVoiceChannelId = snap.ActiveVoiceChannelId ?? string.Empty;
        IsInVoiceChannel = !string.IsNullOrEmpty(snap.ActiveVoiceChannelId);
        SelfStatus = snap.SelfStatus;
        IsMicMuted = snap.IsMicMuted;
        IsDeafened = snap.IsDeafened;
        SelectedResolution = snap.ScreenShareResolution;
        SelectedFps = snap.ScreenShareFps;

        Guilds.Clear();
        foreach (var g in snap.Guilds.Where(g => !ShowFavoritesOnly || g.IsFavorite))
        {
            bool hasVoice = !string.IsNullOrEmpty(ActiveVoiceChannelId) && g.Channels.Any(c => c.Id == ActiveVoiceChannelId);
            Guilds.Add(new FriendGuildItem(
                g.Id,
                g.Name,
                g.Initials,
                g.IsFavorite,
                !IsHomeSelected && g.Id == SelectedGuildId,
                hasVoice));
        }

        DirectMessages.Clear();
        foreach (var dm in snap.DirectMessages)
        {
            DirectMessages.Add(new FriendChannelItem(
                dm.Id,
                dm.GuildId,
                dm.Name,
                dm.Kind,
                dm.Topic,
                IsHomeSelected && dm.Id == SelectedChannelId,
                false,
                dm.IsFavorite));
        }

        FriendsList.Clear();
        var filteredFriends = HomeTab == "Online"
            ? snap.Friends.Where(f => f.Status != FriendPresenceStatus.Offline)
            : snap.Friends;
        foreach (var f in filteredFriends)
            FriendsList.Add(f);
        OnPropertyChanged(nameof(HasNoFriends));

        TextChannels.Clear();
        VoiceChannels.Clear();
        OnlineMembers.Clear();
        OfflineMembers.Clear();

        if (!IsHomeSelected)
        {
            var guild = snap.Guilds.FirstOrDefault(g => g.Id == SelectedGuildId) ?? snap.Guilds.FirstOrDefault();
            if (guild != null)
            {
                SelectedGuildId = guild.Id;
                SelectedGuildName = guild.Name;
                SelectedGuildInviteCode = guild.InviteCode;
                IsSelectedGuildFavorite = guild.IsFavorite;

                foreach (var ch in guild.Channels.Where(c => c.Kind == FriendChannelKind.Text))
                {
                    TextChannels.Add(new FriendChannelItem(
                        ch.Id, ch.GuildId, ch.Name, ch.Kind, ch.Topic,
                        ch.Id == SelectedChannelId, false, ch.IsFavorite));
                }

                foreach (var ch in guild.Channels.Where(c => c.Kind == FriendChannelKind.Voice))
                {
                    VoiceChannels.Add(new FriendChannelItem(
                        ch.Id, ch.GuildId, ch.Name, ch.Kind, ch.Topic,
                        ch.Id == SelectedChannelId, ch.Id == ActiveVoiceChannelId, ch.IsFavorite));
                }

                foreach (var m in guild.Members)
                {
                    if (m.Status == FriendPresenceStatus.Offline) OfflineMembers.Add(m);
                    else OnlineMembers.Add(m);
                }

                var activeChannel = guild.Channels.FirstOrDefault(c => c.Id == SelectedChannelId)
                                    ?? guild.Channels.FirstOrDefault();
                if (activeChannel != null)
                {
                    SelectedChannelId = activeChannel.Id;
                    SelectedChannelName = activeChannel.Name;
                    SelectedChannelTopic = activeChannel.Topic;
                    SelectedChannelKind = activeChannel.Kind;
                    IsChannelMuted = activeChannel.IsMuted;
                    IsChannelFavorite = activeChannel.IsFavorite;
                }

                var activeVoice = guild.Channels.FirstOrDefault(c => c.Id == ActiveVoiceChannelId);
                ActiveVoiceChannelName = activeVoice?.Name ?? string.Empty;
            }
        }
        else
        {
            SelectedGuildName = "Friends & DMs";
            SelectedGuildInviteCode = string.Empty;
            IsSelectedGuildFavorite = false;

            foreach (var f in snap.Friends)
            {
                if (f.Status == FriendPresenceStatus.Offline) OfflineMembers.Add(f);
                else OnlineMembers.Add(f);
            }

            var dm = snap.DirectMessages.FirstOrDefault(d => d.Id == SelectedChannelId);
            if (dm != null)
            {
                SelectedChannelId = dm.Id;
                SelectedChannelName = dm.Name;
                SelectedChannelTopic = dm.Topic;
                SelectedChannelKind = FriendChannelKind.DirectMessage;
                IsChannelMuted = dm.IsMuted;
                IsChannelFavorite = dm.IsFavorite;
            }
            else
            {
                SelectedChannelId = string.Empty;
                SelectedChannelName = "Friends";
                SelectedChannelTopic = "Manage your friends and direct messages";
                SelectedChannelKind = FriendChannelKind.DirectMessage;
            }
        }

        OnPropertyChanged(nameof(MemberCountLabel));
        OnPropertyChanged(nameof(OnlineHeaderLabel));
        OnPropertyChanged(nameof(OfflineHeaderLabel));
        OnPropertyChanged(nameof(IsHomeFriendsDashboard));
        OnPropertyChanged(nameof(IsTextChannelOrDmView));
        RefreshMessages();
    }

    private void RefreshMessages()
    {
        var snap = _friendsService.GetSnapshot();
        VisibleMessages.Clear();

        if (string.IsNullOrEmpty(SelectedChannelId))
        {
            OnPropertyChanged(nameof(HasNoMessages));
            return;
        }

        var query = (SearchQuery ?? string.Empty).Trim();
        var filtered = snap.Messages.Where(m => m.ChannelId == SelectedChannelId);

        if (ShowPinnedOnly)
            filtered = filtered.Where(m => m.IsPinned);

        if (!string.IsNullOrEmpty(query))
            filtered = filtered.Where(m =>
                m.Content.Contains(query, StringComparison.OrdinalIgnoreCase)
                || m.AuthorName.Contains(query, StringComparison.OrdinalIgnoreCase));

        foreach (var msg in filtered)
            VisibleMessages.Add(msg);

        OnPropertyChanged(nameof(HasNoMessages));
    }

    [RelayCommand]
    private void SelectHome()
    {
        _friendsService.SelectSpace(null, string.Empty);
        ReloadFromService();
    }

    [RelayCommand]
    private void SetHomeTab(string tab)
    {
        HomeTab = tab;
        if (!IsHomeSelected)
            _friendsService.SelectSpace(null, string.Empty);
        ReloadFromService();
    }

    [RelayCommand]
    private void ToggleFavoritesFilter()
    {
        ShowFavoritesOnly = !ShowFavoritesOnly;
        ReloadFromService();
    }

    [RelayCommand]
    private void SelectGuild(string guildId)
    {
        if (string.IsNullOrWhiteSpace(guildId)) return;
        _friendsService.SelectSpace(guildId);
        ReloadFromService();
    }

    [RelayCommand]
    private void SelectChannel(FriendChannelItem channel)
    {
        if (channel == null) return;
        if (channel.Kind == FriendChannelKind.Voice)
        {
            _friendsService.JoinVoiceChannel(channel.Id);
            _notificationService.Show($"Joined voice channel {channel.Name}.");
        }
        else
        {
            _friendsService.SelectSpace(IsHomeSelected ? null : SelectedGuildId, channel.Id);
        }
        ReloadFromService();
    }

    [RelayCommand]
    private void OpenFriendDm(FriendMember friend)
    {
        if (friend == null) return;
        _friendsService.SelectSpace(null, $"dm_{friend.Id}");
        ReloadFromService();
    }

    [RelayCommand]
    private void JoinFirstVoiceChannel()
    {
        var voice = VoiceChannels.FirstOrDefault();
        if (voice == null) return;
        _friendsService.JoinVoiceChannel(voice.Id);
        ReloadFromService();
    }

    [RelayCommand]
    private void ToggleTextChannels() => IsTextChannelsExpanded = !IsTextChannelsExpanded;

    [RelayCommand]
    private void ToggleVoiceChannels() => IsVoiceChannelsExpanded = !IsVoiceChannelsExpanded;

    [RelayCommand]
    private void ToggleMembersPanel() => IsMembersPanelVisible = !IsMembersPanelVisible;

    [RelayCommand]
    private void ToggleCreateGuild() => IsCreateGuildOpen = !IsCreateGuildOpen;

    [RelayCommand]
    private void ToggleCreateChannel() => IsCreateChannelOpen = !IsCreateChannelOpen;

    [RelayCommand]
    private void ToggleVoiceSettings() => IsVoiceSettingsOpen = !IsVoiceSettingsOpen;

    [RelayCommand]
    private void ToggleHelp() => IsHelpOpen = !IsHelpOpen;

    [RelayCommand]
    private void ToggleEmojiPicker() => IsEmojiPickerOpen = !IsEmojiPickerOpen;

    [RelayCommand]
    private void InsertEmoji(string emoji)
    {
        MessageDraft = (MessageDraft ?? string.Empty) + emoji;
        IsEmojiPickerOpen = false;
    }

    [RelayCommand]
    private void CreateGuild()
    {
        if (string.IsNullOrWhiteSpace(NewGuildName)) return;
        _friendsService.CreateGuild(NewGuildName, SelfDisplayName, SelfUsername, SelfInitials);
        NewGuildName = string.Empty;
        IsCreateGuildOpen = false;
        ReloadFromService();
    }

    [RelayCommand]
    private void JoinGuildByInvite()
    {
        if (string.IsNullOrWhiteSpace(JoinInviteCode)) return;
        _friendsService.JoinGuildByInvite(JoinInviteCode, SelfDisplayName, SelfUsername, SelfInitials);
        JoinInviteCode = string.Empty;
        IsCreateGuildOpen = false;
        ReloadFromService();
    }

    [RelayCommand]
    private void LeaveCurrentGuild()
    {
        if (string.IsNullOrEmpty(SelectedGuildId)) return;
        if (!_friendsService.LeaveGuild(SelectedGuildId))
        {
            _notificationService.Show("At least one Squad is kept in your sidebar.");
            return;
        }
        ReloadFromService();
    }

    [RelayCommand]
    private void CreateChannel()
    {
        if (string.IsNullOrWhiteSpace(NewChannelName) || string.IsNullOrEmpty(SelectedGuildId)) return;
        var kind = NewChannelIsVoice ? FriendChannelKind.Voice : FriendChannelKind.Text;
        _friendsService.CreateChannel(SelectedGuildId, NewChannelName, kind);
        NewChannelName = string.Empty;
        IsCreateChannelOpen = false;
        ReloadFromService();
    }

    [RelayCommand]
    private void AddFriend()
    {
        if (string.IsNullOrWhiteSpace(AddFriendUsername)) return;
        var friend = _friendsService.AddFriend(AddFriendUsername);
        AddFriendUsername = string.Empty;
        _friendsService.SelectSpace(null, $"dm_{friend.Id}");
        ReloadFromService();
    }

    [RelayCommand]
    private void CopyInviteCode()
    {
        if (string.IsNullOrWhiteSpace(SelectedGuildInviteCode)) return;
        string shareLink = $"axepower://friends/join/{SelectedGuildInviteCode}";
        try
        {
            Clipboard.SetText(shareLink);
            _notificationService.Show($"Copied invite link: {shareLink}");
        }
        catch (Exception)
        {
            _notificationService.Show($"Invite link: {shareLink}");
        }
    }

    [RelayCommand]
    private void SendMessage()
    {
        if (string.IsNullOrWhiteSpace(MessageDraft) || string.IsNullOrEmpty(SelectedChannelId)) return;
        _friendsService.SendMessage(SelectedChannelId, SelfDisplayName, SelfInitials, MessageDraft);
        MessageDraft = string.Empty;
        RefreshMessages();
    }

    [RelayCommand]
    private void TogglePinMessage(FriendMessage message)
    {
        if (message == null) return;
        _friendsService.TogglePinMessage(message.Id);
        RefreshMessages();
    }

    [RelayCommand]
    private void DeleteMessage(FriendMessage message)
    {
        if (message == null) return;
        _friendsService.DeleteMessage(message.Id);
        RefreshMessages();
    }

    [RelayCommand]
    private void ToggleChannelMute()
    {
        if (string.IsNullOrEmpty(SelectedChannelId)) return;
        IsChannelMuted = _friendsService.ToggleChannelMute(SelectedChannelId);
    }

    [RelayCommand]
    private void ToggleChannelFavorite()
    {
        if (string.IsNullOrEmpty(SelectedChannelId)) return;
        IsChannelFavorite = _friendsService.ToggleChannelFavorite(SelectedChannelId);
        ReloadFromService();
    }

    [RelayCommand]
    private void TogglePinnedFilter() => ShowPinnedOnly = !ShowPinnedOnly;

    [RelayCommand]
    private void ToggleMicMute()
    {
        IsMicMuted = !IsMicMuted;
        _friendsService.SetAudioState(IsMicMuted, IsDeafened);
        ReloadFromService();
    }

    [RelayCommand]
    private void ToggleDeafen()
    {
        IsDeafened = !IsDeafened;
        if (IsDeafened) IsMicMuted = true;
        _friendsService.SetAudioState(IsMicMuted, IsDeafened);
        ReloadFromService();
    }

    [RelayCommand]
    private void CycleSelfStatus()
    {
        var next = SelfStatus switch
        {
            FriendPresenceStatus.Online => FriendPresenceStatus.Idle,
            FriendPresenceStatus.Idle => FriendPresenceStatus.DoNotDisturb,
            FriendPresenceStatus.DoNotDisturb => FriendPresenceStatus.Offline,
            _ => FriendPresenceStatus.Online
        };
        SelfStatus = next;
        _friendsService.SetSelfStatus(next);
        ReloadFromService();
    }

    [RelayCommand]
    private void ToggleScreenShare()
    {
        if (!IsInVoiceChannel && VoiceChannels.FirstOrDefault() is { } firstVoice)
            _friendsService.JoinVoiceChannel(firstVoice.Id);

        IsScreenSharing = !IsScreenSharing;
        if (IsScreenSharing)
        {
            RefreshMonitors();
            if (SelectedMonitor != null)
                ScreenPreviewImage = ScreenCaptureHelper.CaptureMonitorFrame(SelectedMonitor);
            _screenCaptureTimer.Start();
            _notificationService.Show($"Screen share started at {SelectedResolution} {SelectedFps}fps (no paid limits).");
        }
        else
        {
            _screenCaptureTimer.Stop();
            ScreenPreviewImage = null;
            _notificationService.Show("Screen share stopped.");
        }
        ReloadFromService();
    }

    [RelayCommand]
    private void LeaveVoice()
    {
        IsScreenSharing = false;
        _screenCaptureTimer.Stop();
        ScreenPreviewImage = null;
        _friendsService.LeaveVoiceChannel();
        ReloadFromService();
    }

    public void Dispose()
    {
        _screenCaptureTimer.Stop();
        _screenCaptureTimer.Tick -= OnScreenCaptureTick;
        _accountService.StateChanged -= OnAccountStateChanged;
    }
}
