using Aiursoft.ChessServer.Services;
using Microsoft.AspNetCore.Mvc.Filters;
using Aiursoft.ChessServer.Models;
using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.ChessServer.Controllers;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public abstract class ChessController : Controller
{
    private Player _player = null!;
    protected Guid PlayerId => _player.Id;
    protected Player CurrentPlayer() => _player;

    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var guests = HttpContext.RequestServices.GetRequiredService<GuestIdentity>();
        var guest = guests.Read(HttpContext);
        var registered = GuestIdentity.Registered(HttpContext);
        if (registered != null && guest != null)
        {
            try { await HttpContext.RequestServices.GetRequiredService<GameSessionService>().ClaimGuestAsync(guest.Id, registered); }
            catch (InvalidOperationException exception) { context.Result = Conflict(exception.Message); return; }
            Response.Cookies.Delete(GuestIdentity.CookieName, new CookieOptions { Path = "/" });
        }
        var player = registered ?? guest;
        if (player == null)
        {
            context.Result = Request.Path.Value?.EndsWith(".ws", StringComparison.OrdinalIgnoreCase) == true
                ? new UnauthorizedResult()
                : RedirectToAction("Index", "Guest", new { returnUrl = Request.Path + Request.QueryString });
            return;
        }
        _player = player;
        await next();
    }

    protected bool IsSameOriginWebSocket() => IsAllowedWebSocketOrigin(Request);

    // NEVER use HostString.FromUriComponent(Uri) here: on .NET 10 it appends explicit :443/:80
    // for default ports and breaks reverse-proxied same-origin comparisons with 403.
    // Always compare exact host, normalized default port (443/80), and non-downgradeable scheme / X-Forwarded-Proto.
    public static bool IsAllowedWebSocketOrigin(HttpRequest request)
    {
        var rawOrigin = request.Headers.Origin.ToString().Trim();
        if (string.IsNullOrEmpty(rawOrigin) ||
            !Uri.TryCreate(rawOrigin, UriKind.Absolute, out var originUri))
        {
            return false;
        }

        var originIsHttps = string.Equals(originUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        var originIsHttp = string.Equals(originUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
        if (!originIsHttps && !originIsHttp)
        {
            return false;
        }

        if (!request.Host.HasValue ||
            !string.Equals(originUri.Host, request.Host.Host, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var requestIsSecure = IsRequestSecure(request);
        if (originIsHttps != requestIsSecure)
        {
            return false;
        }

        var defaultPort = requestIsSecure ? 443 : 80;
        var originPort = originUri.IsDefaultPort ? (int?)null : originUri.Port;
        var requestPort = request.Host.Port is { } port && port != defaultPort ? port : (int?)null;
        return originPort == requestPort;
    }

    private static bool IsRequestSecure(HttpRequest request)
    {
        if (string.Equals(request.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(request.Scheme, "wss", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (request.Headers.TryGetValue("X-Forwarded-Proto", out var forwardedProto))
        {
            foreach (var rawValue in forwardedProto)
            {
                if (string.IsNullOrWhiteSpace(rawValue))
                {
                    continue;
                }

                foreach (var segment in rawValue.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (string.Equals(segment, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(segment, "wss", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }
}
