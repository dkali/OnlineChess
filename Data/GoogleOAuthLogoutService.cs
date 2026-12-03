using System.Collections.Generic;
using System.Net.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace OnlineChess.Data
{
    public readonly record struct GoogleLogoutResult(
        bool GoogleGrantRevoked,
        bool StoredTokensCleared);

    public sealed class GoogleOAuthLogoutService
    {
        private const string RevocationEndpoint = "https://oauth2.googleapis.com/revoke";

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly SQLiteDataService _sqliteDataService;
        private readonly ILogger<GoogleOAuthLogoutService> _logger;

        public GoogleOAuthLogoutService(
            IHttpClientFactory httpClientFactory,
            SQLiteDataService sqliteDataService,
            ILogger<GoogleOAuthLogoutService> logger)
        {
            _httpClientFactory = httpClientFactory;
            _sqliteDataService = sqliteDataService;
            _logger = logger;
        }

        public async Task<GoogleLogoutResult> RevokeAndClearAsync(string accountId)
        {
            var googleGrantRevoked = false;
            var storedTokensCleared = false;

            try
            {
                var tokens = _sqliteDataService.GetOAuthTokens(accountId);
                var token = !string.IsNullOrWhiteSpace(tokens.RefreshToken)
                    ? tokens.RefreshToken
                    : tokens.AccessToken;

                if (string.IsNullOrWhiteSpace(token))
                {
                    _logger.LogWarning("No stored Google OAuth token was available for revocation.");
                }
                else
                {
                    using var content = new FormUrlEncodedContent(new[]
                    {
                        new KeyValuePair<string, string>("token", token)
                    });
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                    using var client = _httpClientFactory.CreateClient();
                    using var response = await client.PostAsync(RevocationEndpoint, content, timeout.Token);

                    googleGrantRevoked = response.IsSuccessStatusCode;
                    if (!googleGrantRevoked)
                    {
                        _logger.LogWarning(
                            "Google OAuth token revocation failed with HTTP status {StatusCode}.",
                            (int)response.StatusCode);
                    }
                }
            }
            catch (HttpRequestException exception)
            {
                _logger.LogWarning(exception, "Google OAuth token revocation request failed.");
            }
            catch (TaskCanceledException exception)
            {
                _logger.LogWarning(exception, "Google OAuth token revocation request timed out.");
            }
            catch (SqliteException exception)
            {
                _logger.LogError(exception, "Could not read stored Google OAuth tokens.");
            }
            finally
            {
                try
                {
                    _sqliteDataService.ClearOAuthTokens(accountId);
                    storedTokensCleared = true;
                }
                catch (DbUpdateException exception)
                {
                    _logger.LogError(exception, "Could not clear stored Google OAuth tokens.");
                }
                catch (SqliteException exception)
                {
                    _logger.LogError(exception, "Could not clear stored Google OAuth tokens.");
                }
            }

            return new GoogleLogoutResult(googleGrantRevoked, storedTokensCleared);
        }
    }
}
