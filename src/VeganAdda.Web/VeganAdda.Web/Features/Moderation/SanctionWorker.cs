using System.Net.Mail;
using FirebaseAdmin.Auth;
using Microsoft.EntityFrameworkCore;
using VeganAdda.Web.Data;
using VeganAdda.Web.Services;

namespace VeganAdda.Web.Features.Moderation;

/// <summary>
/// Ends timed suspensions when they expire and emails members about new suspensions and bans.
/// Email is at least once: a lease that expires after SMTP may have accepted the message is
/// recorded as unconfirmed rather than retried.
/// </summary>
public sealed class SanctionWorker(
    IServiceScopeFactory scopes,
    IConfiguration config,
    IFirebaseUserEmailLookup emailLookup,
    ISanctionEmailSender sender,
    ILogger<SanctionWorker> logger) : BackgroundService
{
    private const int MaxAttempts = 3;
    private readonly string subjectPrefix = $"firebase:{config["Authentication:Firebase:ProjectId"]}:";
    private DateTimeOffset nextSweep;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var busy = false;
            try
            {
                if (DateTimeOffset.UtcNow >= nextSweep)
                {
                    await SweepExpired(stoppingToken);
                    nextSweep = DateTimeOffset.UtcNow.AddMinutes(1);
                }
                busy = await DeliverNext(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("Sanction processing failed: {ErrorType}", ex.GetType().Name);
            }
            if (!busy) await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    public async Task<int> SweepExpired(CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CommunityDb>();
        var lifted = await SanctionService.LiftExpired(db, DateTimeOffset.UtcNow);
        if (lifted > 0) logger.LogInformation("Ended {Count} expired suspensions.", lifted);
        return lifted;
    }

    public async Task<bool> DeliverNext(CancellationToken stoppingToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CommunityDb>();
        var claim = await ClaimNext(db, stoppingToken);
        if (claim == null) return false;
        var status = claim.Value.Expired ? SanctionNoticeStatus.Unconfirmed : await Deliver(db, claim.Value.Notice, stoppingToken);
        using var writeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await db.SanctionNotices.Where(n => n.Id == claim.Value.Notice.Id && n.LeaseId == claim.Value.LeaseId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(n => n.Status, status)
                .SetProperty(n => n.LeaseId, (Guid?)null)
                .SetProperty(n => n.AvailableAt, DateTimeOffset.UtcNow.AddSeconds(claim.Value.Notice.Attempts * 30)), writeTimeout.Token);
        return true;
    }

    private async Task<(SanctionNotice Notice, Guid LeaseId, bool Expired)?> ClaimNext(CommunityDb db, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var notice = (await db.SanctionNotices.FromSqlInterpolated($"""
            SELECT * FROM "SanctionNotices"
            WHERE "Status" = {(int)SanctionNoticeStatus.Queued} AND "AvailableAt" <= {now}
            ORDER BY "AvailableAt", "Id" LIMIT 1 FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct)).SingleOrDefault();
        if (notice == null) return null;
        // A lease that is still set means an earlier process may have handed the message to SMTP.
        var expired = notice.LeaseId != null;
        if (!expired) notice.Attempts++;
        var lease = Guid.NewGuid();
        notice.LeaseId = lease;
        notice.AvailableAt = now.AddMinutes(2);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (notice, lease, expired);
    }

    private async Task<SanctionNoticeStatus> Deliver(CommunityDb db, SanctionNotice notice, CancellationToken stoppingToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        var sending = false;
        try
        {
            if (!sender.IsConfigured) return SanctionNoticeStatus.Skipped;
            // Skip when the sanction was lifted or replaced before the email went out.
            var account = await (from a in db.Accounts.AsNoTracking()
                                 join s in db.MemberSanctions on a.Id equals s.AccountId
                                 where a.Id == notice.AccountId && a.Suspended && s.Since == notice.SanctionedAt
                                 select new { a.Subject, a.Name, s.Banned, s.Until, s.Reason }).SingleOrDefaultAsync(ct);
            if (account == null || !account.Subject.StartsWith(subjectPrefix, StringComparison.Ordinal)
                || account.Subject.Length == subjectPrefix.Length)
                return SanctionNoticeStatus.Skipped;
            var email = await emailLookup.GetVerifiedEmail(account.Subject[subjectPrefix.Length..], ct);
            if (string.IsNullOrWhiteSpace(email)) return SanctionNoticeStatus.Skipped;
            ct.ThrowIfCancellationRequested();
            sending = true;
            await sender.Send(email, new(string.IsNullOrWhiteSpace(account.Name) ? "there" : account.Name,
                account.Banned, account.Until, account.Reason), ct);
            return SanctionNoticeStatus.Sent;
        }
        catch (FirebaseAuthException ex) when (!sending && ex.AuthErrorCode == AuthErrorCode.UserNotFound)
        {
            return SanctionNoticeStatus.Skipped;
        }
        catch (OperationCanceledException) when (sending && ct.IsCancellationRequested)
        {
            return SanctionNoticeStatus.Unconfirmed;
        }
        catch (SmtpException ex) when (sending && (int)ex.StatusCode is < 400 or >= 600)
        {
            logger.LogWarning("SMTP did not confirm sanction notice {NoticeId}.", notice.Id);
            return SanctionNoticeStatus.Unconfirmed;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Sanction notice {NoticeId} attempt {Attempt} failed, error type {ErrorType}.", notice.Id, notice.Attempts, ex.GetType().Name);
            return notice.Attempts < MaxAttempts ? SanctionNoticeStatus.Queued : SanctionNoticeStatus.Failed;
        }
    }
}
