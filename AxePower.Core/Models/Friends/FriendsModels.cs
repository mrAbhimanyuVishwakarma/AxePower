using System;
using System.Collections.Generic;

namespace AxePower.Core.Models.Friends;

public enum FriendPresenceStatus
{
    Online,
    Idle,
    DoNotDisturb,
    Offline
}

public enum FriendChannelKind
{
    Text,
    Voice,
    DirectMessage
}

public sealed class FriendGuild
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Initials { get; set; } = string.Empty;
    public string InviteCode { get; set; } = string.Empty;
    public int UnreadCount { get; set; }
    public bool IsFavorite { get; set; }
    public List<FriendChannel> Channels { get; set; } = new();
    public List<FriendMember> Members { get; set; } = new();
}

public sealed class FriendChannel
{
    public string Id { get; set; } = string.Empty;
    public string GuildId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public FriendChannelKind Kind { get; set; } = FriendChannelKind.Text;
    public string Topic { get; set; } = string.Empty;
    public int UnreadCount { get; set; }
    public bool IsMuted { get; set; }
    public bool IsFavorite { get; set; }
}

public sealed class FriendMember
{
    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Initials { get; set; } = string.Empty;
    public FriendPresenceStatus Status { get; set; } = FriendPresenceStatus.Online;
    public string? ActivityText { get; set; }
    public string RoleLabel { get; set; } = "Member";
    public bool IsSelf { get; set; }
    public bool IsMuted { get; set; }
    public bool IsDeafened { get; set; }
    public bool IsScreenSharing { get; set; }
}

public sealed class FriendMessage
{
    public string Id { get; set; } = string.Empty;
    public string ChannelId { get; set; } = string.Empty;
    public string AuthorId { get; set; } = string.Empty;
    public string AuthorName { get; set; } = string.Empty;
    public string AuthorInitials { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    public bool IsPinned { get; set; }
    public string? AttachmentName { get; set; }
}

public sealed class FriendsWorkspaceState
{
    public List<FriendGuild> Guilds { get; set; } = new();
    public List<FriendChannel> DirectMessages { get; set; } = new();
    public List<FriendMember> Friends { get; set; } = new();
    public List<FriendMessage> Messages { get; set; } = new();
    public string? SelectedGuildId { get; set; }
    public string? SelectedChannelId { get; set; }
    public string? ActiveVoiceChannelId { get; set; }
    public FriendPresenceStatus SelfStatus { get; set; } = FriendPresenceStatus.Online;
    public bool IsMicMuted { get; set; }
    public bool IsDeafened { get; set; }
    public string ScreenShareResolution { get; set; } = "1440p";
    public int ScreenShareFps { get; set; } = 60;
}
