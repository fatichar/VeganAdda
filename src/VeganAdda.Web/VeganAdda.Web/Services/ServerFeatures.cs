using VeganAdda.Web.Features.Verification;
using VeganAdda.Contracts;
using VeganAdda.Web.Features.Discovery;
using VeganAdda.Web.Features.Events;
using VeganAdda.Web.Features.Messaging;
using VeganAdda.Web.Features.Profiles;
using VeganAdda.Web.Features.Saved;
using VeganAdda.Web.Features.Spotlight;
using VeganAdda.Web.Features.Moderation;
using VeganAdda.Web.Features.Stats;
using VeganAdda.Web.Client;

namespace VeganAdda.Web.Services;

// Each overlapping prerender operation has an independent DbContext. Typed results
// need no serialization round-trip through the path-based compatibility adapter.
public sealed class ServerFeatures(IServiceScopeFactory scopes, PrerenderedReads prerendered) : IMessagingApi, ISavedApi, IProfilesApi, IVerificationApi, IModerationApi, IStatsApi, IEventsApi, IProfilePhoneApi, IForumApi, ISpotlightApi
{
    public Task<Page<ForumTopic>> ListTopics(string tag, int page, string category = "", string sort = ForumSorts.Latest)
        => Read(ReadRoutes.ForumTopics(tag, page, category, sort), () => Call<Features.Forum.ForumService, Page<ForumTopic>>(s => s.ListTopics(tag, page, category, sort)));
    public Task<string[]> SuggestForumTags(string prefix) => Call<Features.Forum.ForumService, string[]>(s => s.SuggestTags(prefix));
    public Task<ForumDiscussion> GetDiscussion(Guid id, int page, Guid? post = null)
        => Read(ReadRoutes.ForumDiscussion(id, page, post), () => Call<Features.Forum.ForumService, ForumDiscussion>(s => s.GetDiscussion(id, page, post)));
    public Task<ForumDiscussion> GetDiscussion(string key, int page, Guid? post = null)
        => Read(ReadRoutes.ForumDiscussion(key, page, post), () => Call<Features.Forum.ForumService, ForumDiscussion>(s => s.GetDiscussion(key, page, post)));
    public Task<Ok> MarkForumRead(Guid id, ForumReadInput input) => Call<Features.Forum.ForumService, Ok>(s => s.MarkRead(id, input));
    public Task<Ok> SaveTopic(Guid id, ForumTopicInput input, bool create)
        => Call<Features.Forum.ForumService, Ok>(s => s.SaveTopic(id, input, create));
    public Task<Ok> AddReply(Guid id, ForumReplyInput input) => Call<Features.Forum.ForumService, Ok>(s => s.AddReply(id, input));
    public Task<Ok> MoveForumTopic(Guid id, ForumMoveInput input) => Call<Features.Forum.ForumService, Ok>(s => s.MoveTopic(id, input));
    public Task<Ok> RemoveForumPost(Guid id, Guid? replyId) => Call<Features.Forum.ForumService, Ok>(s => s.RemovePost(id, replyId));
    public Task<Ok> ReportForumPost(Guid id, ForumReportInput input) => Call<Features.Forum.ForumService, Ok>(s => s.ReportPost(id, input));
    public Task<ForumScore> VoteOnForumPost(Guid id, ForumVoteInput input) => Call<Features.Forum.ForumService, ForumScore>(s => s.Vote(id, input));
    public Task<ProfilePhone> GetPhone() => Read(ReadRoutes.Phone, () => Call<ProfilePhoneService, ProfilePhone>(service => service.GetPhone()));
    public Task<ProfilePhoneAuthorization> AuthorizePhone(FirebaseLoginInput proof)
        => Call<ProfilePhoneService, ProfilePhoneAuthorization>(service => service.Authorize(proof));
    public Task<ProfilePhone> VerifyPhone(ProfilePhoneProof proof) => Call<ProfilePhoneService, ProfilePhone>(service => service.Verify(proof));
    public Task<ProfilePhone> SharePhone(ProfilePhoneVisibility visibility)
        => Call<ProfilePhoneService, ProfilePhone>(service => service.Share(visibility));
    public Task<ProfilePhone> RemovePhone() => Call<ProfilePhoneService, ProfilePhone>(service => service.Remove());
    public Task<Page<ScheduledEvent>> GetSchedule(string country, string state, string city, int page)
        => Read(ReadRoutes.Schedule(country, state, city, page), () => Call<EventsService, Page<ScheduledEvent>>(service => service.GetSchedule(country, state, city, page)));
    public Task<List<EventContact>> SearchEventContacts(string search)
        => Read(ReadRoutes.EventContacts(search), () => Call<EventsService, List<EventContact>>(service => service.SearchEventContacts(search)));
    public Task<Page<ProfileEvent>> GetProfileEvents(Guid personId, int page)
        => Read(ReadRoutes.ProfileEvents(personId, page), () => Call<EventsService, Page<ProfileEvent>>(service => service.GetProfileEvents(personId, page)));
    public Task<EventInput> GetEventCopy(Guid id)
        => Read(ReadRoutes.EventCopy(id), () => Call<EventsService, EventInput>(service => service.GetEventCopy(id)));
    public Task<EventBatchResult> PublishBatch(EventBatchInput input)
        => Call<EventsService, EventBatchResult>(service => service.PublishBatch(input));
    public Task<StatsReport> GetStats(int days) => Read(ReadRoutes.Stats(days), () => Call<StatsService, StatsReport>(service => service.GetStats(days)));
    public Task<Page<ReportSummary>> MyReports(int page)
        => Read(ReadRoutes.MyReports(page), () => Call<ReportDiscussionService, Page<ReportSummary>>(service => service.MyReports(page)));
    public Task<ReportDiscussion> GetReportDiscussion(Guid id, int page, bool asAdmin)
        => Read(ReadRoutes.ReportDiscussion(id, page, asAdmin), () => Call<ReportDiscussionService, ReportDiscussion>(service => service.Get(id, page, asAdmin)));
    public Task<Ok> MarkReportRead(Guid id, ReportReadInput input, bool asAdmin)
        => Call<ReportDiscussionService, Ok>(service => service.MarkRead(id, input, asAdmin));
    public Task<Ok> ReplyToReport(Guid id, ReportReplyInput input, bool asAdmin)
        => Call<ReportDiscussionService, Ok>(service => service.Reply(id, input, asAdmin));
    public Task<Ok> RequestProfileChanges(ProfileFeedbackInput input) => Call<ModerationService, Ok>(service => service.RequestProfileChanges(input));
    public Task<Ok> DeleteMemberProfile(Guid id, DeleteInput input) => Call<ProfilesService, Ok>(service => service.DeleteMemberProfile(id, input));
    public Task<ProfileReminderReceipt> QueueProfileReminders(ProfileReminderInput input)
        => Call<ProfileReminderService, ProfileReminderReceipt>(service => service.Queue(input));
    public Task<List<ProfileReminderBatchSummary>> GetProfileReminderBatches()
        => Read(ReadRoutes.ProfileReminderBatches, () => Call<ProfileReminderService, List<ProfileReminderBatchSummary>>(service => service.Recent()));
    public Task<ProfileReminderBatchResult> GetProfileReminderBatch(Guid id)
        => Read(ReadRoutes.ProfileReminderBatch(id), () => Call<ProfileReminderService, ProfileReminderBatchResult>(service => service.Get(id)));
    public Task<ProfileReminderReceipt> RetryProfileReminders(Guid id, ProfileReminderRetry input)
        => Call<ProfileReminderService, ProfileReminderReceipt>(service => service.Retry(id, input));
    private async Task<T> Call<TService, T>(Func<TService, Task<T>> operation) where TService : notnull
    {
        await using var scope = scopes.CreateAsyncScope();
        return await operation(scope.ServiceProvider.GetRequiredService<TService>());
    }
    // Reads are handed to the WebAssembly render so it starts from the prerendered data.
    private Task<T> Read<T>(string? path, Func<Task<T>> read) => prerendered.Record(path, read);
    public Task<VerificationStatus> GetVerification() => Read(ReadRoutes.Verification, () => Call<VerificationService, VerificationStatus>(s => s.GetVerification()));
    public Task<Ok> SubmitVerification(VerificationSubmission input) => Call<VerificationService, Ok>(s => s.SubmitVerification(input));
    public Task<Ok> WithdrawVerification(Guid id) => Call<VerificationService, Ok>(s => s.WithdrawVerification(id));
    public Task<List<VerificationCandidate>> SearchReferrers(string search) => Read(ReadRoutes.Referrers(search), () => Call<VerificationService, List<VerificationCandidate>>(s => s.SearchReferrers(search)));
    public Task<List<ReferralCard>> GetReferralCards(Guid personId) => Read(ReadRoutes.ReferralCards(personId), () => Call<VerificationService, List<ReferralCard>>(s => s.GetReferralCards(personId)));
    public Task<Ok> RespondToReferral(Guid id, bool confirm) => Call<VerificationService, Ok>(s => s.RespondToReferral(id, new VerificationResponse(confirm)));

    public Task<Inbox> GetInbox(int chatPage = 1, int requestPage = 1, string? key = null)
        => Read(ReadRoutes.Inbox(chatPage, requestPage, key), () => Call<InboxService, Inbox>(service => service.GetInbox(chatPage, requestPage, key)));
    public Task<SavedItems> GetSaved(int peoplePage = 1, int eventsPage = 1)
        => Read(ReadRoutes.Saved(peoplePage, eventsPage), () => Call<SavedService, SavedItems>(service => service.GetSaved(peoplePage, eventsPage)));
    public Task<ProfileInput> GetProfile() => Read(ReadRoutes.Profile, () => Call<ProfilesService, ProfileInput>(service => service.GetProfile()));
    public Task<Person> GetPerson(Guid id) => Read(ReadRoutes.Person(id), () => Call<ProfilesService, Person>(service => service.GetPerson(id)));
    public Task<Person> GetPerson(string key) => Read(ReadRoutes.Person(key), () => Call<ProfilesService, Person>(service => service.GetPerson(key)));
    public Task<Page<Person>> SearchPeople(DiscoveryInput input) => Read(ReadRoutes.People(input), () => Call<DiscoveryService, Page<Person>>(service => service.SearchPeople(input)));
    public Task<Ok> SaveProfile(ProfileInput input) => Call<ProfilesService, Ok>(service => service.SaveProfile(input));
    public Task<VeganAdda.Contracts.Spotlight> GetSpotlight() => Read(ReadRoutes.Spotlight, () => Call<SpotlightService, VeganAdda.Contracts.Spotlight>(service => service.GetSpotlight()));
    public Task<Ok> WishBirthday(Guid personId, BirthdayWishInput input) => Call<SpotlightService, Ok>(service => service.WishBirthday(personId, input));
}
