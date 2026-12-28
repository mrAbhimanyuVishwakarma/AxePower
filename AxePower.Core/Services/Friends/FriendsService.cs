using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using AxePower.Core.Models.Friends;

namespace AxePower.Core.Services.Friends;

/// <summary>
/// Manages AxePower's self-contained Friends workspace (servers, text/voice channels, DMs,
/// messages, presence, and unrestricted screen-share preferences) with local JSON persistence.
/// </summary>
public sealed class FriendsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _stateFilePath;
    private readonly LogService? _log;
    private readonly object _lock = new();
    private FriendsWorkspaceState _state;

    public FriendsService(LogService? log = null, string? dataDirectory = null)
    {
        _log = log;
        var dir = dataDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AxePower");
        Directory.CreateDirectory(dir);
        _stateFilePath = Path.Combine(dir, "friends.json");
        _state = LoadOrCreateDefault();
    }

    public FriendsWorkspaceState GetSnapshot()
    {
        lock (_lock)
        {
            return CloneState(_state);
        }
    }

    public void SyncSelfIdentity(string displayName, string username, string initials)
    {
        lock (_lock)
        {
            foreach (var member in _state.Guilds.SelectMany(g => g.Members).Where(m => m.IsSelf))
            {
                member.DisplayName = displayName;
                member.Username = username;
                member.Initials = initials;
                member.Status = _state.SelfStatus;
                member.IsMuted = _state.IsMicMuted;
                member.IsDeafened = _state.IsDeafened;
            }
            SaveLocked();
        }
    }

    public void SelectSpace(string? guildId, string? channelId = null)
    {
        lock (_lock)
        {
            _state.SelectedGuildId = guildId;
            if (channelId != null)
            {
                _state.SelectedChannelId = channelId;
            }
            else if (guildId == null)
            {
                _state.SelectedChannelId = _state.DirectMessages.FirstOrDefault()?.Id;
            }
            else
            {
                var guild = _state.Guilds.FirstOrDefault(g => g.Id == guildId);
                _state.SelectedChannelId = guild?.Channels.FirstOrDefault()?.Id;
            }

            if (_state.SelectedChannelId != null)
            {
                var ch = FindChannelLocked(_state.SelectedChannelId);
                if (ch != null) ch.UnreadCount = 0;
            }

            SaveLocked();
        }
    }

    public FriendGuild CreateGuild(string name, string ownerDisplayName, string ownerUsername, string ownerInitials)
    {
        var cleanName = string.IsNullOrWhiteSpace(name) ? "New Squad" : name.Trim();
        lock (_lock)
        {
            var guildId = $"g_{Guid.NewGuid():N}"[..12];
            var textId = $"c_{Guid.NewGuid():N}"[..12];
            var voiceId = $"v_{Guid.NewGuid():N}"[..12];

            var guild = new FriendGuild
            {
                Id = guildId,
                Name = cleanName,
                Initials = BuildInitials(cleanName),
                InviteCode = $"AXE-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
                Channels = new List<FriendChannel>
                {
                    new() { Id = textId, GuildId = guildId, Name = "general", Kind = FriendChannelKind.Text, Topic = $"Text chat for {cleanName}" },
                    new() { Id = voiceId, GuildId = guildId, Name = "General", Kind = FriendChannelKind.Voice, Topic = "Unrestricted voice & screen share" }
                },
                Members = new List<FriendMember>
                {
                    new()
                    {
                        Id = "self",
                        DisplayName = ownerDisplayName,
                        Username = ownerUsername,
                        Initials = ownerInitials,
                        Status = _state.SelfStatus,
                        RoleLabel = "Owner",
                        IsSelf = true,
                        IsMuted = _state.IsMicMuted,
                        IsDeafened = _state.IsDeafened
                    }
                }
            };

            _state.Guilds.Add(guild);
            _state.SelectedGuildId = guild.Id;
            _state.SelectedChannelId = textId;
            SaveLocked();
            return guild;
        }
    }

    public FriendGuild? JoinGuildByInvite(string inviteCode, string memberName, string memberUsername, string memberInitials)
    {
        if (string.IsNullOrWhiteSpace(inviteCode)) return null;
        var normalized = inviteCode.Trim();
        const string linkPrefix = "axepower://friends/join/";
        if (normalized.StartsWith(linkPrefix, StringComparison.OrdinalIgnoreCase))
            normalized = normalized[linkPrefix.Length..].Trim('/');
        if (string.IsNullOrWhiteSpace(normalized)) return null;

        lock (_lock)
        {
            var existing = _state.Guilds.FirstOrDefault(g =>
                string.Equals(g.InviteCode, normalized, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                _state.SelectedGuildId = existing.Id;
                _state.SelectedChannelId = existing.Channels.FirstOrDefault()?.Id;
                SaveLocked();
                return existing;
            }

            // Create a local room bound to that invite code so friends sharing a code land in the same room schema
            var guild = CreateGuild($"Squad {normalized.ToUpperInvariant()}", memberName, memberUsername, memberInitials);
            guild.InviteCode = normalized.ToUpperInvariant();
            SaveLocked();
            return guild;
        }
    }

    public FriendChannel? CreateChannel(string guildId, string name, FriendChannelKind kind)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var clean = kind == FriendChannelKind.Text
            ? name.Trim().ToLowerInvariant().Replace(' ', '-')
            : name.Trim();

        lock (_lock)
        {
            var guild = _state.Guilds.FirstOrDefault(g => g.Id == guildId);
            if (guild == null) return null;

            var channel = new FriendChannel
            {
                Id = $"c_{Guid.NewGuid():N}"[..12],
                GuildId = guildId,
                Name = clean,
                Kind = kind,
                Topic = kind == FriendChannelKind.Voice ? "Voice & Screen Share" : $"#{clean}"
            };

            guild.Channels.Add(channel);
            _state.SelectedChannelId = channel.Id;
            SaveLocked();
            return channel;
        }
    }

    public FriendMember AddFriend(string usernameOrName)
    {
        var clean = usernameOrName.Trim().TrimStart('@');
        if (string.IsNullOrWhiteSpace(clean)) clean = "friend";

        lock (_lock)
        {
            var existing = _state.Friends.FirstOrDefault(f =>
                string.Equals(f.Username, clean, StringComparison.OrdinalIgnoreCase));
            if (existing != null) return existing;

            var member = new FriendMember
            {
                Id = $"u_{Guid.NewGuid():N}"[..12],
                DisplayName = clean,
                Username = clean.ToLowerInvariant(),
                Initials = BuildInitials(clean),
                Status = FriendPresenceStatus.Online,
                ActivityText = "In AxePower"
            };

            _state.Friends.Add(member);
            _state.DirectMessages.Add(new FriendChannel
            {
                Id = $"dm_{member.Id}",
                GuildId = string.Empty,
                Name = member.DisplayName,
                Kind = FriendChannelKind.DirectMessage,
                Topic = $"Direct message with @{member.Username}"
            });

            SaveLocked();
            return member;
        }
    }

    public FriendMessage SendMessage(string channelId, string authorName, string authorInitials, string content, string? attachmentName = null)
    {
        lock (_lock)
        {
            var message = new FriendMessage
            {
                Id = $"m_{Guid.NewGuid():N}"[..14],
                ChannelId = channelId,
                AuthorId = "self",
                AuthorName = authorName,
                AuthorInitials = authorInitials,
                Content = content.Trim(),
                TimestampUtc = DateTime.UtcNow,
                AttachmentName = attachmentName
            };
            _state.Messages.Add(message);
            SaveLocked();
            return message;
        }
    }

    public bool TogglePinMessage(string messageId)
    {
        lock (_lock)
        {
            var msg = _state.Messages.FirstOrDefault(m => m.Id == messageId);
            if (msg == null) return false;
            msg.IsPinned = !msg.IsPinned;
            SaveLocked();
            return msg.IsPinned;
        }
    }

    public bool DeleteMessage(string messageId)
    {
        lock (_lock)
        {
            var removed = _state.Messages.RemoveAll(m => m.Id == messageId);
            if (removed == 0) return false;
            SaveLocked();
            return true;
        }
    }

    public bool ToggleGuildFavorite(string guildId)
    {
        lock (_lock)
        {
            var guild = _state.Guilds.FirstOrDefault(g => g.Id == guildId);
            if (guild == null) return false;
            guild.IsFavorite = !guild.IsFavorite;
            SaveLocked();
            return guild.IsFavorite;
        }
    }

    public bool LeaveGuild(string guildId)
    {
        lock (_lock)
        {
            if (_state.Guilds.Count <= 1) return false;
            var removed = _state.Guilds.RemoveAll(g => g.Id == guildId);
            if (removed == 0) return false;

            if (_state.SelectedGuildId == guildId)
            {
                var next = _state.Guilds.FirstOrDefault();
                _state.SelectedGuildId = next?.Id;
                _state.SelectedChannelId = next?.Channels.FirstOrDefault()?.Id;
            }
            SaveLocked();
            return true;
        }
    }

    public bool ToggleChannelMute(string channelId)
    {
        lock (_lock)
        {
            var ch = FindChannelLocked(channelId);
            if (ch == null) return false;
            ch.IsMuted = !ch.IsMuted;
            SaveLocked();
            return ch.IsMuted;
        }
    }

    public bool ToggleChannelFavorite(string channelId)
    {
        lock (_lock)
        {
            var ch = FindChannelLocked(channelId);
            if (ch == null) return false;
            ch.IsFavorite = !ch.IsFavorite;
            SaveLocked();
            return ch.IsFavorite;
        }
    }

    public void JoinVoiceChannel(string channelId)
    {
        lock (_lock)
        {
            _state.ActiveVoiceChannelId = channelId;
            _state.SelectedChannelId = channelId;
            SaveLocked();
        }
    }

    public void LeaveVoiceChannel()
    {
        lock (_lock)
        {
            _state.ActiveVoiceChannelId = null;
            foreach (var m in _state.Guilds.SelectMany(g => g.Members).Where(m => m.IsSelf))
                m.IsScreenSharing = false;
            SaveLocked();
        }
    }

    public void SetAudioState(bool isMicMuted, bool isDeafened)
    {
        lock (_lock)
        {
            _state.IsMicMuted = isMicMuted;
            _state.IsDeafened = isDeafened;
            foreach (var m in _state.Guilds.SelectMany(g => g.Members).Where(m => m.IsSelf))
            {
                m.IsMuted = isMicMuted;
                m.IsDeafened = isDeafened;
            }
            SaveLocked();
        }
    }

    public void SetSelfStatus(FriendPresenceStatus status)
    {
        lock (_lock)
        {
            _state.SelfStatus = status;
            foreach (var m in _state.Guilds.SelectMany(g => g.Members).Where(m => m.IsSelf))
                m.Status = status;
            SaveLocked();
        }
    }

    public void SetScreenShareQuality(string resolution, int fps)
    {
        lock (_lock)
        {
            _state.ScreenShareResolution = resolution;
            _state.ScreenShareFps = fps;
            SaveLocked();
        }
    }

    private FriendChannel? FindChannelLocked(string channelId) =>
        _state.Guilds.SelectMany(g => g.Channels).FirstOrDefault(c => c.Id == channelId)
        ?? _state.DirectMessages.FirstOrDefault(c => c.Id == channelId);

    private FriendsWorkspaceState LoadOrCreateDefault()
    {
        try
        {
            if (File.Exists(_stateFilePath))
            {
                var json = File.ReadAllText(_stateFilePath);
                var loaded = JsonSerializer.Deserialize<FriendsWorkspaceState>(json, JsonOptions);
                if (loaded != null && loaded.Guilds.Count > 0)
                    return loaded;
            }
        }
        catch (Exception ex)
        {
            _log?.LogWarning($"Could not load Friends state, recreating default workspace: {ex.Message}");
        }

        var defaultGuildId = "g_axepower";
        var textId = "c_general";
        var voiceId = "v_general";
        var state = new FriendsWorkspaceState
        {
            SelectedGuildId = defaultGuildId,
            SelectedChannelId = textId,
            Guilds = new List<FriendGuild>
            {
                new()
                {
                    Id = defaultGuildId,
                    Name = "AxePower Squad",
                    Initials = "AX",
                    InviteCode = "AXE-SQUAD",
                    Channels = new List<FriendChannel>
                    {
                        new() { Id = textId, GuildId = defaultGuildId, Name = "general", Kind = FriendChannelKind.Text, Topic = "General chat & links" },
                        new() { Id = voiceId, GuildId = defaultGuildId, Name = "General", Kind = FriendChannelKind.Voice, Topic = "Voice & unrestricted screen share" }
                    },
                    Members = new List<FriendMember>
                    {
                        new() { Id = "self", DisplayName = "You", Username = "you", Initials = "YO", Status = FriendPresenceStatus.Online, RoleLabel = "Owner", IsSelf = true }
                    }
                }
            },
            Messages = new List<FriendMessage>
            {
                new()
                {
                    Id = "m_welcome",
                    ChannelId = textId,
                    AuthorId = "system",
                    AuthorName = "AxePower Friends",
                    AuthorInitials = "AF",
                    Content = "Welcome to AxePower Friends — private squads, text & voice channels, and unrestricted screen sharing (up to 4K 120fps) with zero external dependencies.",
                    TimestampUtc = DateTime.UtcNow
                }
            }
        };

        _state = state;
        SaveLocked();
        return state;
    }

    private void SaveLocked()
    {
        try
        {
            var json = JsonSerializer.Serialize(_state, JsonOptions);
            File.WriteAllText(_stateFilePath, json);
        }
        catch (Exception ex)
        {
            _log?.LogWarning($"Could not save Friends state: {ex.Message}");
        }
    }

    private static FriendsWorkspaceState CloneState(FriendsWorkspaceState source)
    {
        var json = JsonSerializer.Serialize(source, JsonOptions);
        return JsonSerializer.Deserialize<FriendsWorkspaceState>(json, JsonOptions) ?? new FriendsWorkspaceState();
    }

    internal static string BuildInitials(string name)
    {
        var parts = name.Split(new[] { ' ', '_', '-', '.' }, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => "?",
            1 => parts[0][..Math.Min(2, parts[0].Length)].ToUpperInvariant(),
            _ => (parts[0][..1] + parts[1][..1]).ToUpperInvariant()
        };
    }
}
