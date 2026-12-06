namespace BackupPlatform.Api.Security;

public static class SecurityApplicationBuilderExtensions
{
    public static WebApplication UsePlatformSecurity(this WebApplication app)
    {
        app.UseProxyClientCertificate();
        var forwarded = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>>().Value;
        var proto = new Microsoft.AspNetCore.Builder.ForwardedHeadersOptions
        {
            ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedHost
        };
        proto.KnownIPNetworks.Clear();
        proto.KnownProxies.Clear();
        foreach (var proxy in forwarded.KnownProxies) proto.KnownProxies.Add(proxy);
        foreach (var network in forwarded.KnownIPNetworks) proto.KnownIPNetworks.Add(network);
        app.Logger.LogInformation("Trusted forwarding proxies: {Proxies}; networks: {Networks}; forward limit: {ForwardLimit}",
            string.Join(", ", forwarded.KnownProxies), string.Join(", ", forwarded.KnownIPNetworks), forwarded.ForwardLimit);
        app.UseForwardedHeaders(proto);
        app.UseForwardedHeaders(forwarded);
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers.CacheControl = "no-store";
                    return Task.CompletedTask;
                });
            }
            await next(context);
        });
        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
        }
        // Development only: Google's registered loopback redirect URI is plain http://localhost; redirecting that single callback to the untrusted dev-cert HTTPS port would break the popup.
        var development = app.Environment.IsDevelopment();
        app.UseWhen(
            context => !(development && context.Request.Path.Equals("/api/platform/google-drive/oauth/callback", StringComparison.OrdinalIgnoreCase)),
            branch => branch.UseHttpsRedirection());
        app.UseRouting();
        app.UseAuthentication();
        app.Use(async (context, next) =>
        {
            if (context.Features.Get<BrowserSessionState>() is { Value: not BackupPlatform.Identity.SessionAuthenticationState.FullyAuthenticated }
                && context.GetEndpoint()?.Metadata.GetMetadata<RestrictedSessionAllowed>() is null)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            await next(context);
        });
        app.UseMiddleware<TenantResolutionMiddleware>();
        app.UseAuthorization();
        // After authorization so per-agent limits key on the authenticated agent; before the protocol gate so a mismatched agent is still throttled.
        app.UseRateLimiter();
        app.UseMiddleware<AgentProtocolMiddleware>();
        app.UseMiddleware<ApiAntiforgeryMiddleware>();
        app.UseMiddleware<RequestBoundaryMiddleware>();
        return app;
    }
}
