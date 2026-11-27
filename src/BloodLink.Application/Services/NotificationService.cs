using BloodLink.Application.Abstractions;
using BloodLink.Application.Dtos;
using BloodLink.Application.Interfaces;
using BloodLink.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BloodLink.Application.Services;

/// <summary>Stores in-app notifications and sends a copy by email (MailKit, or a log line when SMTP is not configured).</summary>
public class NotificationService(IAppDbContext db, IEmailSender emailSender, TimeProvider time, ILogger<NotificationService> log) : INotificationService
{
    public Task NotifyAsync(string userId, string title, string message, string? link = null, bool email = true, CancellationToken ct = default) =>
        NotifyManyAsync([userId], title, message, link, email, ct);

    public async Task NotifyManyAsync(IEnumerable<string> userIds, string title, string message, string? link = null, bool email = true, CancellationToken ct = default)
    {
        var ids = userIds.Distinct().ToList();
        if (ids.Count == 0) return;
        var now = time.GetLocalNow().DateTime;
        foreach (var id in ids)
            db.Notifications.Add(new Notification { UserId = id, Title = title, Message = message, Link = link, CreatedAt = now });
        await db.SaveChangesAsync(ct);

        if (!email) return;
        var recipients = await db.Users.Where(u => ids.Contains(u.Id) && u.Email != null && !u.IsBlocked)
            .Select(u => new { u.Email, u.FullName }).ToListAsync(ct);
        foreach (var r in recipients)
        {
            try
            {
                await emailSender.SendAsync(r.Email!, $"BloodLink: {title}",
                    $"<p>Hi {System.Net.WebUtility.HtmlEncode(r.FullName)},</p><p>{System.Net.WebUtility.HtmlEncode(message)}</p><p>- BloodLink</p>", ct);
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Email to {Email} failed", r.Email);
            }
        }
    }

    public Task<List<NotificationDto>> GetForUserAsync(string userId, int take = 50, CancellationToken ct = default) =>
        db.Notifications.AsNoTracking().Where(n => n.UserId == userId).OrderByDescending(n => n.CreatedAt).Take(take)
            .Select(n => new NotificationDto(n.Id, n.Title, n.Message, n.Link, n.IsRead, n.CreatedAt)).ToListAsync(ct);

    public Task<int> UnreadCountAsync(string userId, CancellationToken ct = default) =>
        db.Notifications.CountAsync(n => n.UserId == userId && !n.IsRead, ct);

    public async Task MarkReadAsync(string userId, int notificationId, CancellationToken ct = default)
    {
        var n = await db.Notifications.FirstOrDefaultAsync(x => x.Id == notificationId && x.UserId == userId, ct);
        if (n is null) return;
        n.MarkAsRead();
        await db.SaveChangesAsync(ct);
    }

    public async Task MarkAllReadAsync(string userId, CancellationToken ct = default)
    {
        var list = await db.Notifications.Where(x => x.UserId == userId && !x.IsRead).ToListAsync(ct);
        list.ForEach(n => n.MarkAsRead());
        await db.SaveChangesAsync(ct);
    }
}
