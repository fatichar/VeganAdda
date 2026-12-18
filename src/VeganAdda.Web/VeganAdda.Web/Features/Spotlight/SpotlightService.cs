using Microsoft.EntityFrameworkCore;
using VeganAdda.Contracts;
using VeganAdda.Web.Data;
using VeganAdda.Web.Features.Profiles;
using VeganAdda.Web.Features.Shared;

namespace VeganAdda.Web.Features.Spotlight;

/// <summary>
/// The spotlight carousel: members whose birthday it is (automatic, from an exact birth date) and
/// profiles administrators chose to feature. Visibility, blocks and test-profile isolation follow
/// <see cref="ProfileVisibility"/>; projection follows <see cref="PeopleProjection"/>.
/// </summary>
public sealed class SpotlightService(FeatureContext context, ProfileVisibility visibility, PeopleProjection people) : FeatureService(context)
{
    /// <summary>The most profiles the carousel shows at once.</summary>
    public const int Limit = 12;
    public const string WishNoticeKind = "birthday-wish";

    // Birthdays use the same calendar day as BirthDetails.BirthdayToday.
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private IQueryable<Profile> Birthdays(DateOnly today) => visibility.Query()
        .Where(p => p.HasExactBirthDate && p.BirthDate != null && p.BirthDate.Value.Month == today.Month && p.BirthDate.Value.Day == today.Day);

    public async Task<Contracts.Spotlight> GetSpotlight()
    {
        await ActiveViewer();
        var today = Today;
        var birthdays = await Birthdays(today).OrderBy(p => p.Name).ThenBy(p => p.Id).Take(Limit).ToListAsync();
        var featured = birthdays.Count >= Limit ? [] : await visibility.Query()
            .Where(p => p.Featured && p.Public && p.FeatureConsent)
            .OrderBy(p => p.Name).ThenBy(p => p.Id).Take(Limit).ToListAsync();
        // A featured member on their birthday is shown once, as a birthday.
        var rows = birthdays.Concat(featured.Where(f => birthdays.All(b => b.Id != f.Id))).Take(Limit).ToList();
        if (rows.Count == 0) return new([]);
        var cards = await people.Many(rows);
        var birthdayIds = birthdays.Select(p => p.Id).ToHashSet();
        var ids = birthdayIds.ToArray();
        var wished = Viewer is { } viewer && ids.Length > 0
            ? await db.BirthdayWishes.Where(w => w.SenderId == viewer && w.Year == today.Year && ids.Contains(w.RecipientId))
                .Select(w => w.RecipientId).ToHashSetAsync()
            : [];
        return new(cards.Select(card => birthdayIds.Contains(card.Id)
            ? new SpotlightProfile(card, SpotlightReasons.Birthday, wished.Contains(card.Id))
            : new SpotlightProfile(card, SpotlightReasons.Featured)).ToList());
    }

    /// <summary>
    /// A one-tap wish that needs no connection: it notifies the member, who can open the sender's
    /// profile to connect back. No free text, so it can't be used to message strangers.
    /// </summary>
    public async Task<Ok> WishBirthday(Guid personId)
    {
        var me = await User();
        if (personId == me.Id) throw new ApiException(400, "You can't send yourself a birthday wish.");
        var today = Today;
        await using var tx = await db.Database.BeginTransactionAsync();
        await PairLock(Pair(me.Id, personId));
        if (!await Birthdays(today).AnyAsync(p => p.Id == personId))
        {
            if (!await visibility.Query().AnyAsync(p => p.Id == personId)) throw Missing();
            throw new ApiException(409, "It isn't their birthday today.");
        }
        if (await db.BirthdayWishes.AnyAsync(w => w.SenderId == me.Id && w.RecipientId == personId && w.Year == today.Year))
            return new Ok();
        db.BirthdayWishes.Add(new BirthdayWish { SenderId = me.Id, RecipientId = personId, Year = today.Year });
        Notice(personId, WishNoticeKind, $"{me.Name} wished you a happy birthday!", PublicLinks.Person(me.Id));
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        await changes.Changed(ChangeArea.Notifications, personId);
        return new Ok();
    }
}
