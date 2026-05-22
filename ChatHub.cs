using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using SecureChat.API.Models;
using SecureChat.API.Services;
using System.Security.Claims;

namespace SecureChat.API.Hubs;

[Authorize]
public class ChatHub : Hub
{
    private readonly IMessageService _messages;
    private readonly IAuditService _audit;

    public ChatHub(IMessageService messages, IAuditService audit)
    {
        _messages = messages;
        _audit = audit;
    }

    // ── Connection lifecycle ──────────────────────────────────────────────────

    public override async Task OnConnectedAsync()
    {
        var userId = GetUserId();
        // Join a personal group so we can target this user across devices
        await Groups.AddToGroupAsync(Context.ConnectionId, $"user:{userId}");
        await _audit.LogAsync("hub.connected", userId, Context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString());
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? ex)
    {
        var userId = GetUserId();
        await _audit.LogAsync("hub.disconnected", userId, null);
        await base.OnDisconnectedAsync(ex);
    }

    // ── Send a message to a conversation ─────────────────────────────────────

    public async Task SendMessage(SendMessageRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Content) || request.Content.Length > 4000)
            throw new HubException("Invalid message content.");

        var senderId = GetUserId();

        // Verify sender is participant before storing
        var saved = await _messages.SaveAsync(senderId, request);

        // Deliver to all participants in the conversation
        foreach (var participantId in saved.ParticipantIds)
        {
            await Clients.Group($"user:{participantId}")
                .SendAsync("ReceiveMessage", saved);
        }
    }

    // ── Typing indicator (ephemeral, not persisted) ───────────────────────────

    public async Task SendTyping(string conversationId, bool isTyping)
    {
        var userId = GetUserId();
        var participants = await _messages.GetParticipantsAsync(conversationId, userId);

        foreach (var participantId in participants.Where(p => p != userId))
        {
            await Clients.Group($"user:{participantId}")
                .SendAsync("TypingIndicator", new { conversationId, userId, isTyping });
        }
    }

    // ── Join a conversation room ──────────────────────────────────────────────

    public async Task JoinConversation(string conversationId)
    {
        var userId = GetUserId();
        if (!await _messages.IsParticipantAsync(conversationId, userId))
            throw new HubException("Access denied.");

        await Groups.AddToGroupAsync(Context.ConnectionId, $"conv:{conversationId}");
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private string GetUserId() =>
        Context.User?.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? throw new HubException("Unauthenticated.");
}
