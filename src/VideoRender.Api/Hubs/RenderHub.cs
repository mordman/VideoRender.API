using Microsoft.AspNetCore.SignalR;

namespace VideoRender.Api.Hubs;

/// <summary>
/// SignalR-хаб реального времени для наблюдения за задачами рендеринга.
/// Маршрут: /hubs/render.
/// Клиент вызывает SubscribeToJob(jobId), попадает в группу job-{jobId}
/// и получает события RenderProgressUpdated / RenderCompleted / RenderFailed.
/// </summary>
public class RenderHub : Hub
{
    /// <summary>Имя группы SignalR для конкретной задачи.</summary>
    public static string JobGroup(string jobId) => $"job-{jobId}";

    /// <summary>Подписаться на события конкретной задачи.</summary>
    public async Task SubscribeToJob(string jobId)
    {
        if (string.IsNullOrWhiteSpace(jobId)) return;
        await Groups.AddToGroupAsync(Context.ConnectionId, JobGroup(jobId));
        await Clients.Caller.SendAsync("Subscribed", jobId);
    }

    /// <summary>Отписаться от событий задачи.</summary>
    public async Task UnsubscribeFromJob(string jobId)
    {
        if (string.IsNullOrWhiteSpace(jobId)) return;
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, JobGroup(jobId));
        await Clients.Caller.SendAsync("Unsubscribed", jobId);
    }
}
