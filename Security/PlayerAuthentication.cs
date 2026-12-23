using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using TennisIntelligence.Filters;
using TennisIntelligence.Models;
using TennisIntelligence.Services;

namespace TennisIntelligence.Security;

/// <summary>Shares the site's cookie, authorization and request scope with the functional host.</summary>
public static class PlayerAuthentication
{
    internal const string OwnerOnly = "OriginalOwner";
    internal const string SignInLimit = "PlayerSignIn";
    private const string Scheme = CookieAuthenticationDefaults.AuthenticationScheme;

    /// <summary>Protects all journal pages, including on developer machines.</summary>
    public static void AddPlayerAccounts(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddScoped<PlayerScope>();
        services.AddScoped<PlayerAccountService>();
        services.AddScoped<InteractionLoggingFilter>();
        services.Configure<AppAuthOptions>(configuration.GetSection(AppAuthOptions.SectionName));
        services.Configure<PasswordHasherOptions>(options => options.IterationCount = 210_000);
        services.AddRazorPages(options =>
        {
            // A prior deployment must reject this path before reaching its untracked save handler.
            options.Conventions.AddPageRouteModelConvention("/Index", page => page.Selectors.Add(new SelectorModel
            {
                AttributeRouteModel = new AttributeRouteModel { Template = "practice/{handler:regex(^SaveQuickLog$)}", Order = -1 },
                EndpointMetadata = { new HttpMethodMetadata([HttpMethods.Post]) }
            }));
            options.Conventions.ConfigureFilter(new ServiceFilterAttribute(typeof(InteractionLoggingFilter)));
            options.Conventions.AuthorizeFolder("/");
            options.Conventions.AllowAnonymousToPage("/Error");
        });
        services.AddAuthorization(options => options.AddPolicy(OwnerOnly, policy =>
            policy.RequireAuthenticatedUser().RequireClaim(ClaimTypes.NameIdentifier, PlayerAccount.OwnerId.ToString())));
        services.AddAuthentication(Scheme).AddCookie(options =>
        {
            options.LoginPath = "/Login";
            options.Cookie.Name = "Tennis.Player";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = environment.IsDevelopment()
                ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
            options.ExpireTimeSpan = TimeSpan.FromDays(30);
            options.SlidingExpiration = true;
            options.Events.OnValidatePrincipal = context =>
            {
                var scope = context.HttpContext.RequestServices.GetRequiredService<PlayerScope>();
                if (!Guid.TryParseExact(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), "D", out var id)
                    || !scope.TryBind(id))
                    context.RejectPrincipal();
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
        });
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(SignInLimit, context =>
                HttpMethods.IsPost(context.Request.Method)
                    ? RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                        _ => new FixedWindowRateLimiterOptions { PermitLimit = 12, Window = TimeSpan.FromMinutes(1) })
                    : RateLimitPartition.GetNoLimiter("read"));
        });
    }

    /// <summary>Keeps Razor pages, their JSON handlers and one-time codes out of shared caches.</summary>
    public static void UsePlayerAccounts(this WebApplication app)
    {
        app.UseRateLimiter();
        app.UseAuthentication();
        app.Use(async (context, next) =>
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<PageActionDescriptor>() is not null)
            {
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers.CacheControl = "no-store, no-cache";
                    context.Response.Headers.Pragma = "no-cache";
                    return Task.CompletedTask;
                });
            }
            await next();
        });
        app.UseAuthorization();
    }

    /// <summary>Only the immutable player ID scopes reads and writes; the name is for display.</summary>
    internal static Task SignInPlayerAsync(this HttpContext context, PlayerAccount account)
    {
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, account.Id.ToString()), new Claim(ClaimTypes.Name, account.Username)], Scheme);
        return context.SignInAsync(Scheme, new ClaimsPrincipal(identity), new AuthenticationProperties { IsPersistent = true });
    }
}
