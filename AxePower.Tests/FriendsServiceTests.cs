using System;
using System.IO;
using System.Linq;
using AxePower.Core.Models.Friends;
using AxePower.Core.Services;
using AxePower.Core.Services.Friends;

namespace AxePower.Tests;

public class FriendsServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"axepower_friends_{Guid.NewGuid():N}");
    private readonly LogService _log = new();

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }

    [Fact]
    public void InitializesWithDefaultSquadAndChannels()
    {
        var service = new FriendsService(_log, _tempDir);
        var snap = service.GetSnapshot();

        Assert.Single(snap.Guilds);
        Assert.Equal("AxePower Squad", snap.Guilds[0].Name);
        Assert.Contains(snap.Guilds[0].Channels, c => c.Kind == FriendChannelKind.Text && c.Name == "general");
        Assert.Contains(snap.Guilds[0].Channels, c => c.Kind == FriendChannelKind.Voice && c.Name == "General");
        Assert.NotEmpty(snap.Messages);
    }

    [Fact]
    public void CreateGuildAndChannels_PersistsAcrossReloads()
    {
        var service = new FriendsService(_log, _tempDir);
        var guild = service.CreateGuild("Valorant Night", "Abhi", "abhi", "AB");
        var voice = service.CreateChannel(guild.Id, "Comms 2", FriendChannelKind.Voice);

        Assert.NotNull(voice);

        var reloaded = new FriendsService(_log, _tempDir).GetSnapshot();
        var savedGuild = reloaded.Guilds.FirstOrDefault(g => g.Id == guild.Id);
        Assert.NotNull(savedGuild);
        Assert.Contains(savedGuild!.Channels, c => c.Name == "Comms 2" && c.Kind == FriendChannelKind.Voice);
    }

    [Fact]
    public void SendAndPinMessages_WorksAndPersists()
    {
        var service = new FriendsService(_log, _tempDir);
        var channelId = service.GetSnapshot().SelectedChannelId!;

        var msg = service.SendMessage(channelId, "Abhi", "AB", "Testing 4K screen share");
        Assert.True(service.TogglePinMessage(msg.Id));

        var reloaded = new FriendsService(_log, _tempDir).GetSnapshot();
        var saved = reloaded.Messages.FirstOrDefault(m => m.Id == msg.Id);
        Assert.NotNull(saved);
        Assert.True(saved!.IsPinned);
        Assert.Equal("Testing 4K screen share", saved.Content);
    }

    [Fact]
    public void VoiceAndUnrestrictedScreenShareSettings_Persist()
    {
        var service = new FriendsService(_log, _tempDir);
        var voice = service.GetSnapshot().Guilds[0].Channels.First(c => c.Kind == FriendChannelKind.Voice);

        service.JoinVoiceChannel(voice.Id);
        service.SetScreenShareQuality("4K", 120);
        service.SetAudioState(isMicMuted: true, isDeafened: false);

        var snap = new FriendsService(_log, _tempDir).GetSnapshot();
        Assert.Equal(voice.Id, snap.ActiveVoiceChannelId);
        Assert.Equal("4K", snap.ScreenShareResolution);
        Assert.Equal(120, snap.ScreenShareFps);
        Assert.True(snap.IsMicMuted);
        Assert.False(snap.IsDeafened);
    }
}
