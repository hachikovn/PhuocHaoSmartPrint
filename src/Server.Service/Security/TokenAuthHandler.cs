using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Server.Service.Data;
using Shared.Core;

namespace Server.Service.Security;

public static class AuthRoles
{
    public const string Admin = "Admin";
    public const string Client = "Client";
    public const string SchemeName = "PhuocHaoBearer";
}

public sealed class PhuocHaoBearerAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private readonly IDbContextFactory<ServerDbContext> _dbFactory;

    public PhuocHaoBearerAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IDbContextFactory<ServerDbContext> dbFactory)
        : base(options, logger, encoder)
    {
        _dbFactory = dbFactory;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? rawToken = null;
        if (Request.Headers.TryGetValue("Authorization", out var authHeader))
        {
            var headerVal = authHeader.ToString();
            if (headerVal.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                rawToken = headerVal["Bearer ".Length..].Trim();
        }

        if (string.IsNullOrWhiteSpace(rawToken) && Request.Path.StartsWithSegments("/hubs/print"))
        {
            rawToken = Request.Query["access_token"].ToString();
        }

        if (string.IsNullOrWhiteSpace(rawToken))
            return AuthenticateResult.NoResult();

        var tokenHash = Sha256Helper.ComputeBytesSha256(Encoding.UTF8.GetBytes(rawToken));

        await using var db = await _dbFactory.CreateDbContextAsync(Context.RequestAborted);
        var settings = await db.ServerSettings.AsNoTracking().FirstOrDefaultAsync(Context.RequestAborted);

        if (settings is not null &&
            !string.IsNullOrWhiteSpace(settings.AdminTokenSha256) &&
            FixedEqualsHex(tokenHash, settings.AdminTokenSha256))
        {
            var adminClaims = new[]
            {
                new Claim(ClaimTypes.NameIdentifier, "server-admin"),
                new Claim(ClaimTypes.Name, "Administrator"),
                new Claim(ClaimTypes.Role, AuthRoles.Admin),
                new Claim(ClaimTypes.Role, AuthRoles.Client)
            };
            var adminPrincipal = new ClaimsPrincipal(new ClaimsIdentity(adminClaims, Scheme.Name));
            return AuthenticateResult.Success(new AuthenticationTicket(adminPrincipal, Scheme.Name));
        }

        var client = await db.PairedClients
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.TokenSha256 == tokenHash, Context.RequestAborted);

        if (client is null)
            return AuthenticateResult.Fail("Token xác thực không hợp lệ hoặc không tồn tại.");

        if (!client.IsAuthorized)
            return AuthenticateResult.Fail("Quyền truy cập của máy trạm này đã bị Quản trị viên thu hồi.");

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, client.ClientId),
            new Claim("device_id", client.DeviceId),
            new Claim("department", client.Department),
            new Claim(ClaimTypes.Name, client.DisplayName),
            new Claim(ClaimTypes.Role, AuthRoles.Client)
        };
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
        return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
    }

    private static bool FixedEqualsHex(string a, string b)
    {
        if (a.Length != b.Length) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));
    }
}

public sealed class PrintRealtimeHub : Hub
{
    public override async Task OnConnectedAsync()
    {
        if (Context.User?.IsInRole(AuthRoles.Admin) == true)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, "Admins");
        }

        var clientId = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!string.IsNullOrWhiteSpace(clientId))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, $"Client:{clientId}");
        }

        await base.OnConnectedAsync();
    }
}
