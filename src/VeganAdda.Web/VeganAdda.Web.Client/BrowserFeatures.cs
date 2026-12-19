using VeganAdda.Contracts;

namespace VeganAdda.Web.Client;

public sealed class BrowserFeatures(BrowserApi transport) : IMessagingApi, ISavedApi, IProfilesApi, IVerificationApi, IModerationApi, IStatsApi, IEventsApi, IProfilePhoneApi, IForumApi, ISpotlightApi
{
    public Task<Page<ForumTopic>> ListTopics(string tag, int page, string category = "", string sort = ForumSorts.Latest)
        => transport.Get<Page<ForumTopic>>(ReadRoutes.ForumTopics(tag, page, category, sort));
    public Task<string[]> SuggestForumTags(string prefix) => transport.Get<string[]>($"forum/tags?prefix={Uri.EscapeDataString(prefix)}");
    public Task<ForumDiscussion> GetDiscussion(Guid id, int page, Guid? post = null) => transport.Get<ForumDiscussion>(ReadRoutes.ForumDiscussion(id, page, post));
    public Task<ForumDiscussion> GetDiscussion(string key, int page, Guid? post = null) => transport.Get<ForumDiscussion>(ReadRoutes.ForumDiscussion(key, page, post));
    public Task<Ok> MarkForumRead(Guid id, ForumReadInput input) => transport.Send<Ok>($"forum/{id}/read", input, "PUT");
    public Task<Ok> SaveTopic(Guid id, ForumTopicInput input, bool create) => transport.Send<Ok>($"forum/{id}", input, create ? "POST" : "PUT");
    public Task<Ok> AddReply(Guid id, ForumReplyInput input) => transport.Send<Ok>($"forum/{id}/replies", input);
    public Task<Ok> MoveForumTopic(Guid id, ForumMoveInput input) => transport.Send<Ok>($"forum/{id}/category", input, "PUT");
    public Task<Ok> RemoveForumPost(Guid id, Guid? replyId)
        => transport.Send<Ok>(replyId is { } reply ? $"forum/{id}/replies/{reply}" : $"forum/{id}", method: "DELETE");
    public Task<Ok> ReportForumPost(Guid id, ForumReportInput input) => transport.Send<Ok>($"forum/{id}/reports", input);
    public Task<ForumScore> VoteOnForumPost(Guid id, ForumVoteInput input) => transport.Send<ForumScore>($"forum/{id}/vote", input, "PUT");
    public Task<ProfilePhone> GetPhone() => transport.Get<ProfilePhone>(ReadRoutes.Phone);
    public Task<ProfilePhoneAuthorization> AuthorizePhone(FirebaseLoginInput proof)
        => transport.Send<ProfilePhoneAuthorization>("profile/phone/authorize", proof);
    public Task<ProfilePhone> VerifyPhone(ProfilePhoneProof proof) => transport.Send<ProfilePhone>("profile/phone/verify", proof);
    public Task<ProfilePhone> SharePhone(ProfilePhoneVisibility visibility) => transport.Send<ProfilePhone>("profile/phone/visibility", visibility);
    public Task<ProfilePhone> RemovePhone() => transport.Send<ProfilePhone>("profile/phone", method: "DELETE");
    public Task<Page<ScheduledEvent>> GetSchedule(string country, string state, string city, int page)
        => transport.Get<Page<ScheduledEvent>>(ReadRoutes.Schedule(country, state, city, page));
    public Task<List<EventContact>> SearchEventContacts(string search)
        => transport.Get<List<EventContact>>(ReadRoutes.EventContacts(search));
    public Task<Page<ProfileEvent>> GetProfileEvents(Guid personId, int page)
        => transport.Get<Page<ProfileEvent>>(ReadRoutes.ProfileEvents(personId, page));
    public Task<EventInput> GetEventCopy(Guid id) => transport.Get<EventInput>(ReadRoutes.EventCopy(id));
    public Task<EventBatchResult> PublishBatch(EventBatchInput input)
        => transport.Send<EventBatchResult>("event-submissions/batch", input);
    public Task<Page<ReportSummary>> MyReports(int page) => transport.Get<Page<ReportSummary>>(ReadRoutes.MyReports(page));
    public Task<ReportDiscussion> GetReportDiscussion(Guid id, int page, bool asAdmin)
        => transport.Get<ReportDiscussion>(ReadRoutes.ReportDiscussion(id, page, asAdmin));
    public Task<Ok> MarkReportRead(Guid id, ReportReadInput input, bool asAdmin)
        => transport.Send<Ok>($"{ReadRoutes.ReportPath(id, asAdmin)}/read", input);
    public Task<Ok> ReplyToReport(Guid id, ReportReplyInput input, bool asAdmin)
        => transport.Send<Ok>($"{ReadRoutes.ReportPath(id, asAdmin)}/reply", input);
    public Task<Ok> RequestProfileChanges(ProfileFeedbackInput input) => transport.Send<Ok>("admin/profile-feedback", input);
    public Task<Ok> DeleteMemberProfile(Guid id, DeleteInput input) => transport.Send<Ok>($"admin/members/{id}", input, "DELETE");
    public Task<ProfileReminderReceipt> QueueProfileReminders(ProfileReminderInput input)
        => transport.Send<ProfileReminderReceipt>("admin/profile-reminders", input);
    public Task<List<ProfileReminderBatchSummary>> GetProfileReminderBatches()
        => transport.Get<List<ProfileReminderBatchSummary>>(ReadRoutes.ProfileReminderBatches);
    public Task<ProfileReminderBatchResult> GetProfileReminderBatch(Guid id)
        => transport.Get<ProfileReminderBatchResult>(ReadRoutes.ProfileReminderBatch(id));
    public Task<ProfileReminderReceipt> RetryProfileReminders(Guid id, ProfileReminderRetry input)
        => transport.Send<ProfileReminderReceipt>($"admin/profile-reminders/{id}/retry", input);
    public Task<VerificationStatus> GetVerification() => transport.Get<VerificationStatus>(ReadRoutes.Verification);
    public Task<Ok> SubmitVerification(VerificationSubmission input) => transport.Send<Ok>("verification", input);
    public Task<Ok> WithdrawVerification(Guid id) => transport.Send<Ok>("verification/withdraw", new VerificationRequestAction(id));
    public Task<List<VerificationCandidate>> SearchReferrers(string search) => transport.Get<List<VerificationCandidate>>(ReadRoutes.Referrers(search));
    public Task<List<ReferralCard>> GetReferralCards(Guid personId) => transport.Get<List<ReferralCard>>(ReadRoutes.ReferralCards(personId));
    public Task<Ok> RespondToReferral(Guid id, bool confirm) => transport.Send<Ok>($"verification/referrals/{id}/respond", new VerificationResponse(confirm));

    public Task<Inbox> GetInbox(int chatPage = 1, int requestPage = 1, string? key = null)
        => transport.Get<Inbox>(ReadRoutes.Inbox(chatPage, requestPage, key));
    public Task<SavedItems> GetSaved(int peoplePage = 1, int eventsPage = 1)
        => transport.Get<SavedItems>(ReadRoutes.Saved(peoplePage, eventsPage));
    public Task<StatsReport> GetStats(int days) => transport.Get<StatsReport>(ReadRoutes.Stats(days));
    public Task<ProfileInput> GetProfile() => transport.Get<ProfileInput>(ReadRoutes.Profile);
    public Task<Person> GetPerson(Guid id) => transport.Get<Person>(ReadRoutes.Person(id));
    public Task<Person> GetPerson(string key) => transport.Get<Person>(ReadRoutes.Person(key));
    public Task<Ok> SaveProfile(ProfileInput input) => transport.Send<Ok>("profile", input);
    public Task<Spotlight> GetSpotlight() => transport.Get<Spotlight>(ReadRoutes.Spotlight);
    public Task<Ok> WishBirthday(Guid personId, BirthdayWishInput input) => transport.Send<Ok>($"spotlight/{personId}/wish", input);
    public Task<Page<Person>> SearchPeople(DiscoveryInput input) => ReadRoutes.People(input) is { } path
        ? transport.Get<Page<Person>>(path)
        : transport.Send<Page<Person>>("people/search", input);
}
