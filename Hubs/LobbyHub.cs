using System;
using Microsoft.AspNetCore.SignalR;
using OnlineChess.Data;
using Microsoft.Extensions.Logging;

namespace OnlineChess.Server.Hubs
{
    public class LobbyHub : Hub
    {
        private readonly ILogger<LobbyHub> _logger;
        private readonly LobbyService _lobbyService;

        public LobbyHub(ILogger<LobbyHub> logger, LobbyService lobbyService)
        {
            _logger = logger;
            _lobbyService = lobbyService;
        }

        public override async Task OnConnectedAsync()
        {
            _logger.LogInformation($"[SignalR] User connected {Context.ConnectionId}");
            await Groups.AddToGroupAsync(Context.ConnectionId, "SignalR Users");
            await base.OnConnectedAsync();
        }

        public override async Task OnDisconnectedAsync(Exception exception)
        {
            _logger.LogInformation($"[SignalR] User disconnected {Context.ConnectionId}");
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, "SignalR Users");
            await base.OnDisconnectedAsync(exception);
            await _lobbyService.RemovePlayer(Context.ConnectionId);
        }
    }
}