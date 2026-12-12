using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using VeganAdda.Contracts;
using VeganAdda.Web.Data;
using VeganAdda.Web.Features.Shared;
using VeganAdda.Web.Observability;

namespace VeganAdda.Web.Features.Moderation;

/// <summary>
/// Suspensions (7, 30 or 90 days) and permanent bans. Both set <see cref="Account.Suspended"/>, which every
/// visibility rule already honours, and keep the member's data; the details live in <see cref="MemberSanction"/>.
/// The member sees the reason at sign-in, gets an email through the <see cref="SanctionNotice"/> outbox,
/// and may file one appeal per sanction.
/// </summary>
public sealed class SanctionService(FeatureContext context, LifecycleEvents lifecycle, IDataProtectionProvider protection) : FeatureService(context)
{
    public const string NoticeKind = "sanction-appeal";
    private const int AppealListSize = 50;

    public async Task<Ok> Sanction(Guid memberId, SanctionInput input)
    {
        var admin = await User(admin: true);
        var ban = input.Kind switch
        {
            SanctionKind.Ban => true,
            SanctionKind.Suspend => false,
            _ => throw new ApiException(400, "Choose to suspend or ban this member.")
        };
        if (!ban && !SanctionInput.SuspensionDays.Contains(input.Days))
            throw new ApiException(400, "Choose a suspension of 7, 30 or 90 days.");
        var reason = Text(input.Reason, SanctionInput.MaxReasonLength, true);
        if (memberId == admin.Id) throw new ApiException(400, "You can't suspend or ban your own account.");

        await using var tx = await db.Database.BeginTransactionAsync();
        await UserLock(memberId);
        var member = await db.Accounts.SingleOrDefaultAsync(a => a.Id == memberId) ?? throw Missing();
        if (member.Admin) throw new ApiException(400, "Administrator suspension requires an owner database review.");
        var sanction = await db.MemberSanctions.SingleOrDefaultAsync(s => s.AccountId == memberId);
        if (member.Suspended && sanction is { Banned: true })
            throw new ApiException(409, "This member is already banned. Lift the ban before changing the sanction.");
        var now = DateTimeOffset.UtcNow;
        now = now.AddTicks(-(now.Ticks % 10)); // PostgreSQL keeps microseconds; appeal tokens compare exactly.
        if (sanction == null) db.MemberSanctions.Add(sanction = new() { AccountId = memberId });
        sanction.Banned = ban;
        sanction.Since = now;
        sanction.Until = ban ? null : now.AddDays(input.Days);
        sanction.Reason = reason;
        member.Suspended = true;
        if (ban) member.Moderator = false;
        // A new sanction supersedes any appeal against the previous one.
        await db.SanctionAppeals.Where(a => a.AccountId == memberId && !a.Resolved)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.Resolved, true));
        db.SanctionNotices.Add(new() { AccountId = memberId, SanctionedAt = now, AvailableAt = now });
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        lifecycle.Record(ban ? LifecycleEvent.MemberBanned : LifecycleEvent.MemberSuspended, memberId, admin.Id);
        await changes.Changed([.. (await ActiveAdmins()).Append(memberId)]);
        return new Ok();
    }

    /// <summary>Clears a member's sanction; the caller clears Account.Suspended and saves. Open appeals are settled.</summary>
    internal async Task Restore(Guid memberId)
    {
        await db.MemberSanctions.Where(s => s.AccountId == memberId).ExecuteDeleteAsync();
        await db.SanctionAppeals.Where(a => a.AccountId == memberId && !a.Resolved)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.Resolved, true));
    }

    public async Task<Ok> Appeal(SanctionAppealInput input)
    {
        var message = Text(input.Message, SanctionAppealInput.MaxLength, true);
        if (!TryReadToken(protection, input.Token, out var memberId, out var sanctionedAt))
            throw new ApiException(400, "This appeal link has expired. Sign in again to appeal.");

        await using var tx = await db.Database.BeginTransactionAsync();
        await UserLock(memberId);
        var member = await db.Accounts.SingleOrDefaultAsync(a => a.Id == memberId);
        var sanction = await db.MemberSanctions.SingleOrDefaultAsync(s => s.AccountId == memberId);
        if (member is not { Suspended: true } || Since(member, sanction) != sanctionedAt)
            throw new ApiException(409, "This sanction is no longer active. Try signing in again.");
        if (await db.SanctionAppeals.AnyAsync(a => a.AccountId == memberId && a.SanctionedAt == sanctionedAt))
            throw new ApiException(409, "You have already appealed. The community team will review it.");
        db.SanctionAppeals.Add(new() { AccountId = memberId, SanctionedAt = sanctionedAt, Message = message });
        var admins = await ActiveAdmins();
        var name = string.IsNullOrWhiteSpace(member.Name) ? "A member" : member.Name;
        foreach (var admin in admins)
            Notice(admin, NoticeKind, $"{name} appealed their {(sanction?.Banned == true ? "ban" : "suspension")}.", "/admin");
        await db.SaveChangesAsync();
        await tx.CommitAsync();

        lifecycle.Record(LifecycleEvent.SanctionAppealed, memberId);
        if (admins.Length > 0) await changes.Changed(ChangeArea.Notifications, admins);
        return new Ok();
    }

    public async Task<Ok> Uphold(Guid appealId)
    {
        var admin = await User(admin: true);
        var updated = await db.SanctionAppeals.Where(a => a.Id == appealId && !a.Resolved)
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.Resolved, true));
        if (updated == 0 && !await db.SanctionAppeals.AnyAsync(a => a.Id == appealId)) throw Missing();
        if (updated > 0) lifecycle.RecordSubject(LifecycleEvent.SanctionAppealUpheld, "appeal", appealId, admin.Id);
        await changes.Changed(await ActiveAdmins());
        return new Ok();
    }

    /// <summary>Open appeals, oldest first, for the admin Reports tab.</summary>
    internal Task<List<SanctionAppealView>> OpenAppeals() =>
        (from appeal in db.SanctionAppeals.Where(a => !a.Resolved).OrderBy(a => a.Created).ThenBy(a => a.Id).Take(AppealListSize)
         join member in db.Accounts on appeal.AccountId equals member.Id
         from sanction in db.MemberSanctions.Where(s => s.AccountId == member.Id).DefaultIfEmpty()
         orderby appeal.Created, appeal.Id
         select new SanctionAppealView(appeal.Id, member.Id, member.Name.Trim() == "" ? "Member without a name" : member.Name,
             sanction != null && sanction.Banned, sanction != null ? sanction.Reason : "", sanction != null ? sanction.Until : null,
             appeal.Message, appeal.Created,
             member.Suspended && (sanction != null ? sanction.Since : member.Created) == appeal.SanctionedAt))
        .ToListAsync();

    /// <summary>Ban and suspension details for a page of members in the admin list.</summary>
    internal Task<Dictionary<Guid, MemberSanction>> For(IReadOnlyCollection<Guid> memberIds) =>
        db.MemberSanctions.AsNoTracking().Where(s => memberIds.Contains(s.AccountId)).ToDictionaryAsync(s => s.AccountId);

    private Task<Guid[]> ActiveAdmins() => db.Accounts.Where(a => a.Admin && !a.Suspended).Select(a => a.Id).ToArrayAsync();

    // ---- Shared by sign-in, the request gate and the worker ----

    private const string TokenPurpose = "VeganAdda.SanctionAppeal.v1";
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(2);

    // Suspensions from before sanctions were recorded have no row: they are open-ended and dated by the account.
    private static DateTimeOffset Since(Account member, MemberSanction? sanction) => sanction?.Since ?? member.Created;

    /// <summary>
    /// Returns null when the member may continue, ending a suspension whose period is over;
    /// otherwise the message to show them.
    /// </summary>
    internal static async Task<string?> BlockedMessage(CommunityDb db, Account member)
    {
        if (!member.Suspended) return null;
        var sanction = await db.MemberSanctions.AsNoTracking().SingleOrDefaultAsync(s => s.AccountId == member.Id);
        if (sanction is { Banned: false, Until: { } until } && until <= DateTimeOffset.UtcNow)
        {
            await LiftExpired(db, DateTimeOffset.UtcNow, member.Id);
            member.Suspended = false;
            return null;
        }
        return Message(sanction);
    }

    internal static async Task<int> LiftExpired(CommunityDb db, DateTimeOffset now, Guid? memberId = null)
    {
        var expired = db.MemberSanctions.Where(s => !s.Banned && s.Until != null && s.Until <= now && (memberId == null || s.AccountId == memberId));
        await using var tx = db.Database.CurrentTransaction == null ? await db.Database.BeginTransactionAsync() : null;
        var lifted = await db.Accounts.Where(a => a.Suspended && expired.Any(s => s.AccountId == a.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(a => a.Suspended, false));
        await expired.ExecuteDeleteAsync();
        if (tx != null) await tx.CommitAsync();
        return lifted;
    }

    private static string Message(MemberSanction? sanction) =>
        sanction is { Banned: true } ? "Your VeganAdda account has been banned."
        : sanction?.Until is { } until ? $"Your VeganAdda account is suspended until {until:d MMM yyyy} (UTC)."
        : "Your VeganAdda account is suspended.";

    /// <summary>The refusal shown at sign-in, carrying a short-lived token for one appeal.</summary>
    internal static async Task<AccountSanctionedException> Refusal(CommunityDb db, IDataProtectionProvider protection, Account member)
    {
        var sanction = await db.MemberSanctions.AsNoTracking().SingleOrDefaultAsync(s => s.AccountId == member.Id);
        var since = Since(member, sanction);
        var token = protection.CreateProtector(TokenPurpose).ToTimeLimitedDataProtector()
            .Protect($"{member.Id:N}|{since.UtcTicks}", TokenLifetime);
        var appealed = await db.SanctionAppeals.AnyAsync(a => a.AccountId == member.Id && a.SanctionedAt == since);
        return new(new AccountSanction(sanction?.Banned == true, sanction?.Reason ?? "", since, sanction?.Until, token, appealed), Message(sanction));
    }

    private static bool TryReadToken(IDataProtectionProvider protection, string? token, out Guid memberId, out DateTimeOffset sanctionedAt)
    {
        memberId = Guid.Empty; sanctionedAt = default;
        if (string.IsNullOrEmpty(token) || token.Length > 1000) return false;
        try
        {
            var parts = protection.CreateProtector(TokenPurpose).ToTimeLimitedDataProtector().Unprotect(token).Split('|');
            if (parts.Length != 2 || !Guid.TryParseExact(parts[0], "N", out memberId) || !long.TryParse(parts[1], out var ticks)) return false;
            sanctionedAt = new DateTimeOffset(ticks, TimeSpan.Zero);
            return true;
        }
        catch (System.Security.Cryptography.CryptographicException) { return false; }
    }
}
