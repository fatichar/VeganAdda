using Microsoft.EntityFrameworkCore;
using VeganAdda.Contracts;
using VeganAdda.Web.Data;
using VeganAdda.Web.Features.Profiles;
using VeganAdda.Web.Features.Shared;

namespace VeganAdda.Web.Features.Spotlight;

/// <summary>
/// The spotlight carousel: members whose birthday it is (automatic, from an exact birth date, in their
/// own local calendar) and profiles administrators chose to feature. Visibility, blocks and test-profile
/// isolation follow <see cref="ProfileVisibility"/>; projection follows <see cref="PeopleProjection"/>.
/// </summary>
public sealed class SpotlightService(FeatureContext context, ProfileVisibility visibility, PeopleProjection people) : FeatureService(context)
{
    /// <summary>The most profiles the carousel shows at once.</summary>
    public const int Limit = 12;
    public const string WishNoticeKind = "birthday-wish";

    private sealed record Candidate(Guid Id, string Name, DateOnly BirthDate, string Country, string State, string City)
    {
        public DateOnly LocalToday(DateTimeOffset now) => TimeZoneCatalog.MemberToday(Country, State, City, now);
        public bool BirthdayToday(DateTimeOffset now) => BirthDetails.BirthdayToday(BirthDate, true, LocalToday(now));
    }

    /// <summary>
    /// Visible members whose birthday it is where they live. Somewhere on Earth it is yesterday, today
    /// or tomorrow in UTC terms, so the database narrows to those days and each member's zone decides.
    /// </summary>
    private async Task<List<Candidate>> Birthdays(DateTimeOffset now, Guid? only = null)
    {
        var utc = DateOnly.FromDateTime(now.UtcDateTime);
        var (a, b, c) = (utc.AddDays(-1), utc, utc.AddDays(1));
        var query = visibility.Query().Where(p => p.HasExactBirthDate && p.BirthDate != null);
        if (only is { } id) query = query.Where(p => p.Id == id);
        var candidates = await query
            .Where(p => (p.BirthDate!.Value.Month == a.Month && p.BirthDate.Value.Day == a.Day)
                || (p.BirthDate!.Value.Month == b.Month && p.BirthDate.Value.Day == b.Day)
                || (p.BirthDate!.Value.Month == c.Month && p.BirthDate.Value.Day == c.Day))
            .Select(p => new Candidate(p.Id, p.Name, p.BirthDate!.Value, p.Country, p.State, p.City))
            .ToListAsync();
        return candidates.Where(x => x.BirthdayToday(now)).ToList();
    }

    public async Task<Contracts.Spotlight> GetSpotlight()
    {
        await ActiveViewer();
        var now = DateTimeOffset.UtcNow;
        var birthdays = (await Birthdays(now)).OrderBy(x => x.Name, StringComparer.CurrentCulture).ThenBy(x => x.Id).Take(Limit).ToList();
        var birthdayIds = birthdays.Select(x => x.Id).ToArray();
        var birthdayRows = birthdayIds.Length == 0 ? [] : await db.Profiles.Where(p => birthdayIds.Contains(p.Id)).ToListAsync();
        var featured = birthdays.Count >= Limit ? [] : await visibility.Query()
            .Where(p => p.Featured && p.Public && p.FeatureConsent && !birthdayIds.Contains(p.Id))
            .OrderBy(p => p.Name).ThenBy(p => p.Id).Take(Limit - birthdays.Count).ToListAsync();
        // A featured member on their birthday is shown once, as a birthday.
        var rows = birthdayIds.Select(id => birthdayRows.Single(p => p.Id == id)).Concat(featured).ToList();
        if (rows.Count == 0) return new([]);
        var cards = await people.Many(rows);
        // Each wish belongs to the birthday year where the recipient lives.
        var years = birthdays.ToDictionary(x => x.Id, x => x.LocalToday(now).Year);
        var wishes = Viewer is { } viewer && birthdayIds.Length > 0
            ? (await db.BirthdayWishes.Where(w => w.SenderId == viewer && birthdayIds.Contains(w.RecipientId))
                .Select(w => new { w.RecipientId, w.Year, w.Greeting }).ToListAsync())
                .Where(w => years[w.RecipientId] == w.Year).ToDictionary(w => w.RecipientId, w => w.Greeting)
            : [];
        return new(cards.Select(card => years.ContainsKey(card.Id)
            ? new SpotlightProfile(card, SpotlightReasons.Birthday, wishes.GetValueOrDefault(card.Id))
            : new SpotlightProfile(card, SpotlightReasons.Featured)).ToList());
    }

    /// <summary>
    /// A chosen greeting that needs no connection: it notifies the member, who can open the sender's
    /// profile to connect back. Greetings come from a fixed list, so this can't message strangers.
    /// </summary>
    public async Task<Ok> WishBirthday(Guid personId, BirthdayWishInput input)
    {
        var me = await User();
        var greeting = BirthdayGreetings.Find(input?.Greeting) ?? throw new ApiException(400, "Choose one of the birthday greetings.");
        if (personId == me.Id) throw new ApiException(400, "You can't send yourself a birthday wish.");
        var now = DateTimeOffset.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync();
        await PairLock(Pair(me.Id, personId));
        if ((await Birthdays(now, personId)).SingleOrDefault() is not { } recipient)
        {
            if (!await visibility.Query().AnyAsync(p => p.Id == personId)) throw Missing();
            throw new ApiException(409, "It isn't their birthday today.");
        }
        var year = recipient.LocalToday(now).Year;
        if (await db.BirthdayWishes.AnyAsync(w => w.SenderId == me.Id && w.RecipientId == personId && w.Year == year))
            return new Ok();
        db.BirthdayWishes.Add(new BirthdayWish { SenderId = me.Id, RecipientId = personId, Year = year, Greeting = greeting.Id });
        Notice(personId, WishNoticeKind, $"{me.Name} wished you: “{greeting.Text}”", PublicLinks.Person(me.Id));
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        await changes.Changed(ChangeArea.Notifications, personId);
        return new Ok();
    }
}
