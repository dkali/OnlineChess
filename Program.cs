using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using OnlineChess;
using OnlineChess.Data;
using OnlineChess.Server.Hubs;
using Radzen;
using EFChessData;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHttpClient();
builder.Services.AddRazorPages();
builder.Services.AddServerSideBlazor();
builder.Services.AddSingleton<LobbyService>();
builder.Services.AddSingleton<SQLiteDataService>();
builder.Services.AddScoped<GoogleOAuthLogoutService>();
builder.Services.AddScoped<PlayerDataService>();
builder.Services.AddEntityFrameworkSqlite().AddDbContext<ChessDataContext>();
builder.Services.AddScoped<NotifierService>();
builder.Services.AddScoped<DialogService>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddResponseCompression(opts =>
{
    opts.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(
        new[] { "application/octet-stream" });
});

// Create your database on startup
using (var client = new ChessDataContext())
{
    client.Database.EnsureCreated();
}

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}
else
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseResponseCompression();

app.UseStaticFiles();

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapBlazorHub();
app.MapHub<LobbyHub>("/lobbyhub");
app.MapFallbackToPage("/_Host");

app.Run();
