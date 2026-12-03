using Microsoft.AspNetCore.SignalR;
using OnlineChess.Server.Hubs;
using System.Collections.Generic;
using System.Linq;
using System;
using System.Threading.Tasks;

namespace OnlineChess.Data
{
    public class PlayerData
    {
        public HashSet<string> SignalRConnections = new HashSet<string>();
        public string GameSessionId = "";
        public bool Online;
    }

    public class LobbyService
    {
        private readonly IHubContext<LobbyHub> _hubContext;
        private SQLiteDataService _sqliteDb;
        private readonly object _playerLock = new();
        private readonly SemaphoreSlim _leaveGameLock = new(1, 1);
        private Dictionary<string, PlayerData> _playerMap = new Dictionary<string, PlayerData>();
        // _playerMap <accountId, PlayerData>
        private List<string> _playersInLobby = new List<string>(); // updated each time player has joined or left
        private Dictionary<string, string> _accountsLUT = new Dictionary<string, string>();
        // _accountsLUT <connectionId, accountId>
        private Dictionary<string, GameSession> _gameSessions = new Dictionary<string, GameSession>();
        // _gameSessions <sessionId, GameSession> 

        public LobbyService(IHubContext<LobbyHub> hubContext, SQLiteDataService sqliteDb)
        {
            _hubContext = hubContext;
            _sqliteDb = sqliteDb;
        }

        public async Task AddPlayer(string accountId, string connectionId)
        {
            List<string> players;
            lock (_playerLock)
            {
                if (_playerMap.ContainsKey(accountId))
                {
                    // same player has joined from a second device, or refreshed the page
                    _playerMap[accountId].SignalRConnections.Add(connectionId);
                    _playerMap[accountId].Online = true;
                    if (!_playersInLobby.Contains(accountId))
                    {
                        _playersInLobby.Add(accountId);
                    }
                }
                else
                {
                    // player joind the first time
                    PlayerData pData = new PlayerData();
                    pData.Online = true;
                    pData.SignalRConnections.Add(connectionId);
                    _playerMap.Add(accountId, pData);
                    _playersInLobby.Add(accountId);
                }

                _accountsLUT.Add(connectionId, accountId);
                players = _playersInLobby.ToList();
            }

            await _hubContext.Clients.All.SendAsync("RefreshPlayerList", players);
        }

        public async Task RemovePlayer(string connectionId)
        {
            List<string> players = null;
            lock (_playerLock)
            {
                if (!_accountsLUT.TryGetValue(connectionId, out var accountId))
                {
                    return;
                }

                _accountsLUT.Remove(connectionId);
                _playerMap[accountId].SignalRConnections.Remove(connectionId);
                if (_playerMap[accountId].SignalRConnections.Count == 0)
                {
                    _playerMap[accountId].Online = false;
                    _playersInLobby.Remove(accountId);
                    players = _playersInLobby.ToList();
                }
            }

            if (players is not null)
            {
                await _hubContext.Clients.All.SendAsync("RefreshPlayerList", players);
            }
        }

        public bool PlayerInGameSession(string accountId)
        {
            // player has reference to a game session,
            // and that session still alive
            return !string.IsNullOrEmpty(_playerMap[accountId].GameSessionId) &&
                _gameSessions.ContainsKey(_playerMap[accountId].GameSessionId);
        }

        public string GetSessionId(string accountId)
        {
            return _playerMap[accountId].GameSessionId;
        }

        public GameSession GetGameSession(string accountId)
        {
            return _gameSessions[_playerMap[accountId].GameSessionId];
        }

        public SessionState GetSessionState(string accountId)
        {
            return _gameSessions[_playerMap[accountId].GameSessionId].SessionState;
        }

        public async Task CreateGameSession(string accountId)
        {
            GameSession gameSession = new GameSession();
            gameSession.OwnerId = accountId;
            gameSession.Players.Add(accountId);

            _gameSessions[gameSession.SessionId] = gameSession;
            _playerMap[accountId].GameSessionId = gameSession.SessionId;

            // player might have opened Chess game from several devices, need to add all of the connections
            // associated with this user to a group
            foreach (string connectionId in _playerMap[accountId].SignalRConnections)
            {
                await _hubContext.Groups.AddToGroupAsync(connectionId, gameSession.SessionId);
            }
        }

        public async Task JoinGameSession(string accountId, string hostId)
        {
            GameSession gameSession = GetGameSession(hostId);
            if (gameSession.Players.Contains(accountId))
            {
                // if click on Join button twice and fast, two cliks are registered, which lead to 
                // exception in the dropdown list later
                return;
            }
            
            gameSession.Players.Add(accountId);
            _playerMap[accountId].GameSessionId = gameSession.SessionId;
            await _hubContext.Clients.Group(gameSession.SessionId).SendAsync("ReRenderGameView", "StatsField");

            // player might have opened Chess game from several devices, need to add all of the connections
            // associated with this user to a group
            foreach (string connectionId in _playerMap[accountId].SignalRConnections)
            {
                await _hubContext.Groups.AddToGroupAsync(connectionId, gameSession.SessionId);
            }
        }

        public async Task LeaveGame(string sessionId, string accountId)
        {
            await _leaveGameLock.WaitAsync();
            try
            {
                if (!_gameSessions.TryGetValue(sessionId, out var gameSession))
                {
                    lock (_playerLock)
                    {
                        if (_playerMap.TryGetValue(accountId, out var player) &&
                            player.GameSessionId == sessionId)
                        {
                            player.GameSessionId = string.Empty;
                        }
                    }

                    await RefreshPLayerList();
                    return;
                }

                if (gameSession.Winner != string.Empty)
                {
                    // game is over, safe to leave
                    await PlayerLeftGame(gameSession, accountId);
                }
                else if (gameSession.OwnerId == accountId)
                {
                    // owner left, terminate game session
                    await NotifyPlayerLeft(accountId, gameSession.SessionId);
                    await TerminateGameSession(gameSession);
                }
                else if (gameSession.OponentId == accountId)
                {
                    // second player left the game
                    switch (gameSession.SessionState)
                    {
                        case SessionState.Preparation:
                            // notify only Host
                            gameSession.OponentId = string.Empty;
                            await PlayerLeftGame(gameSession, accountId);
                            await NotifyHostPlayerLeft(accountId, gameSession.OwnerId);
                            break;

                        case SessionState.InGame:
                            // terminate game session ant notify others
                            await NotifyPlayerLeft(accountId, gameSession.SessionId);
                            await TerminateGameSession(gameSession);
                            break;
                    }
                }
                else
                {
                    // observer left, never mind
                    await PlayerLeftGame(gameSession, accountId);
                }

                await RefreshPLayerList();
            }
            finally
            {
                _leaveGameLock.Release();
            }
        }

        public async Task PlayerLeftGame(GameSession gameSession, string accountId)
        {
            gameSession.Players.Remove(accountId);
            _playerMap[accountId].GameSessionId = string.Empty;
            await _hubContext.Clients.Group(gameSession.SessionId).SendAsync("ReRenderGameView", "StatsField");

            foreach (string connectionId in _playerMap[accountId].SignalRConnections)
            {
                await _hubContext.Groups.RemoveFromGroupAsync(connectionId, gameSession.SessionId);
            }

            if (gameSession.Players.Count() == 0)
            {
                await TerminateGameSession(gameSession);
            }
        }

        public async Task TerminateGameSession(GameSession gameSession)
        {
            foreach (string playerId in gameSession.Players)
                {
                    _playerMap[playerId].GameSessionId = string.Empty;
                    await KickPlayer(playerId);

                    foreach (string connectionId in _playerMap[playerId].SignalRConnections)
                    {
                        await _hubContext.Groups.RemoveFromGroupAsync(connectionId, gameSession.SessionId);
                    }
                }
                _gameSessions.Remove(gameSession.SessionId);
        }

        public async Task RefreshPLayerList()
        {
            await _hubContext.Clients.All.SendAsync("RefreshPlayerList", _playersInLobby.ToList());
        }

        public FieldData GetSessionField(string sessionId)
        {
            return _gameSessions[sessionId].Field;
        }

        public async Task StartGame(string sessionId)
        {
            _gameSessions[sessionId].StartGame();
            await _hubContext.Clients.Group(sessionId).SendAsync("ReRenderGameView", "StatsField");

            await _hubContext.Clients.Group(sessionId).SendAsync("ReRenderGameView", "GameField");

            await RefreshPLayerList();
        }

        public async Task ReRender(string groupName, string target)
        {
            await _hubContext.Clients.Group(groupName).SendAsync("ReRenderGameView", target);
        }

        public List<string> GetPlayerConnections(string accountId)
        {
            List<string> connections = new List<string>();
            foreach (string connection in _playerMap[accountId].SignalRConnections)
            {
                connections.Add(connection);
            }
            return connections;
        }

        private async Task KickPlayer(string playerId)
        {
            foreach (string connectionId in GetPlayerConnections(playerId))
            {
                await _hubContext.Clients.Client(connectionId).SendAsync("KickPlayer", playerId);
            }
        }

        private async Task NotifyPlayerLeft(string playerId, string groupName)
        {
            var excludedConnections = GetPlayerConnections(playerId);
            await _hubContext.Clients.GroupExcept(groupName, excludedConnections).SendAsync("PlayerLeft", playerId);
        }

        private async Task NotifyHostPlayerLeft(string playerId, string ownerId)
        {
            foreach (string connectionId in GetPlayerConnections(ownerId))
            {
                await _hubContext.Clients.Client(connectionId).SendAsync("PlayerLeft", playerId);
            }
        }
    }
}