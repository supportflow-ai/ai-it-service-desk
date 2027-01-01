using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ServiceDesk.Modules.Notifications.Application.Contracts;
using ServiceDesk.Modules.Notifications.Application.Reading;
using ServiceDesk.SharedKernel.Web;

namespace ServiceDesk.Modules.Notifications.Presentation;

/// <summary>Endpoints thông báo in-app của người dùng hiện tại.</summary>
public static class NotificationEndpoints
{
    public static IEndpointRouteBuilder MapNotificationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/notifications")
            .WithTags("Notifications")
            .AddEndpointFilter<ApiErrorFilter>()
            .RequireAuthorization();

        group.MapGet("/", async (
            IGetNotifications getNotifications,
            CancellationToken ct,
            bool unreadOnly = false,
            int page = 1,
            int pageSize = 20) =>
            Results.Ok(await getNotifications.ExecuteAsync(unreadOnly, page, pageSize, ct)))
            .WithName("GetNotifications")
            .Produces<PagedNotificationsResult>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status401Unauthorized);

        group.MapGet("/unread-count", async (
            IGetUnreadNotificationCount getUnreadCount,
            CancellationToken ct) =>
            Results.Ok(await getUnreadCount.ExecuteAsync(ct)))
            .WithName("GetUnreadNotificationCount")
            .Produces<UnreadCountResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized);

        group.MapPost("/{id:guid}/read", async (
            Guid id,
            IMarkNotificationRead markRead,
            CancellationToken ct) =>
            Results.Ok(await markRead.ExecuteAsync(id, ct)))
            .WithName("MarkNotificationRead")
            .Produces<MarkNotificationReadResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status404NotFound);

        group.MapPost("/read-all", async (
            IMarkAllNotificationsRead markAllRead,
            CancellationToken ct) =>
            Results.Ok(await markAllRead.ExecuteAsync(ct)))
            .WithName("MarkAllNotificationsRead")
            .Produces<MarkAllReadResponse>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized);

        return app;
    }
}
