using System.Text.Json.Serialization;

namespace VeganAdda.Contracts;

/// <summary>Page sizes the admin console offers; the server rejects anything else.</summary>
public static class AdminPaging
{
    public const int DefaultPageSize = 20;
    public static readonly int[] PageSizes = [10, 20, 50, 100];
}

public static class AdminMemberSort
{
    public const string Newest = "newest";
    public const string Oldest = "oldest";
    public const string NameAscending = "name-asc";
    public const string NameDescending = "name-desc";
}

public record ModerationData(List<ProfileReview> Profiles, List<EventReview> Events, int ProfilesTotal = 0, int EventsTotal = 0, int PageNumber = 1, int PageSize = 20);
public record ForumReportTarget(Guid DiscussionId, bool IsReply, string? Body, string[]? Images = null);
public record ReportView(Guid Id, string Reporter, Guid SubjectId, string Subject, string Reason, bool Resolved, DateTimeOffset Created,
    string Details = "", string? Screenshot = null, ForumReportTarget? ForumTarget = null,
    Guid? ReporterId = null, bool ReporterHasProfile = false, bool SubjectHasProfile = false, bool Dismissed = false);
/// <summary>Dismissed is reported to administrators only; reporters see a dismissed report as reviewed.</summary>
public record ReportSummary(Guid Id, string Reason, bool Resolved, DateTimeOffset Created, bool Dismissed = false);
public record ReportMessageView(Guid Id, bool FromTeam, string Message, DateTimeOffset Created);
public record ReportDiscussion(ReportSummary Report, Page<ReportMessageView> Messages, bool CanReply, string? Reporter = null);
public record ReportReadInput(DateTimeOffset SeenThrough);
public static class ReportNotification
{
    public const string Kind = "report-reply";
    public const string AdminPathPrefix = "/admin/reports/";
}
public record ReportReplyInput(Guid RequestId, string Message)
{
    public const int MaxLength = 1000;
}
public record AdminData(List<EventInput> Events, List<ReportView> Reports, List<AdminPerson> People, List<ProfileReview> Profiles, int EventsTotal = 0, int ReportsTotal = 0, int MembersTotal = 0, int ProfilesTotal = 0, int PageNumber = 1, int PageSize = 20, bool CanSendProfileReminders = false, List<SanctionAppealView>? Appeals = null);
public record AdminPerson(Guid Id, string Name, bool Suspended, bool Public, bool Featured, bool VeganVerified = false, bool TestProfile = false, bool Moderator = false, bool? IsVegan = null, bool HasProfile = false, bool Admin = false, bool BasicProfileComplete = false, string Photo = "", bool Banned = false, DateTimeOffset? SuspendedUntil = null);
public record ProfileReview(Guid Id, string Name, string City, string Bio, string[] Interests, string[] LookingFor, string Photo, string? Instagram, string? LinkedIn, string? Website, bool Public, bool TestProfile, string? ReferredBy, bool ReferrerCanRefer, string? ReviewNote, string Country = "India", string State = "", bool? IsVegan = null, bool VeganVerified = false, string Profession = "", VerificationDetails? Verification = null)
{
    public bool VeganVerificationPending => Verification?.Status == VerificationState.UnderReview;
}
public record VeganVerificationInput(Guid Id, bool Confirm, string? Note = null, Guid? RequestId = null);
public record ProfileFeedbackInput(Guid Id, string Note);
public interface IModerationApi
{
    Task<Page<ReportSummary>> MyReports(int page);
    Task<ReportDiscussion> GetReportDiscussion(Guid id, int page, bool asAdmin);
    Task<Ok> MarkReportRead(Guid id, ReportReadInput input, bool asAdmin);
    Task<Ok> ReplyToReport(Guid id, ReportReplyInput input, bool asAdmin);
    Task<Ok> RequestProfileChanges(ProfileFeedbackInput input);
    Task<Ok> DeleteMemberProfile(Guid id, DeleteInput input);
    Task<ProfileReminderReceipt> QueueProfileReminders(ProfileReminderInput input);
    Task<List<ProfileReminderBatchSummary>> GetProfileReminderBatches();
    Task<ProfileReminderBatchResult> GetProfileReminderBatch(Guid id);
    Task<ProfileReminderReceipt> RetryProfileReminders(Guid id, ProfileReminderRetry input);
}
public record ModerateInput(Guid Id, string Action);
public record BulkMemberActionInput(List<Guid> MemberIds, string Action, Guid? RequestId = null);
public record BulkMemberActionResult(string Action, int Affected, int Skipped, int Failed, Guid? BatchId = null);

public record ProfileReminderInput(Guid RequestId, List<Guid> MemberIds);
public record ProfileReminderRetry(int RetryVersion);
public record ProfileReminderReceipt(Guid BatchId);
public record ProfileReminderBatchSummary(Guid Id, DateTimeOffset Created, bool Complete);
public record ProfileReminderBatchResult(Guid Id, int RetryVersion, bool Complete, List<ProfileReminderMemberResult> Members);
public record ProfileReminderMemberResult(Guid MemberId, string Name, ProfileReminderStatus Status);

[JsonConverter(typeof(JsonStringEnumConverter<ProfileReminderStatus>))]
public enum ProfileReminderStatus { Queued = 0, Sent = 1, Skipped = 2, Failed = 3, Unconfirmed = 4 }

public static class SanctionKind
{
    public const string Suspend = "suspend";
    public const string Ban = "ban";
}
/// <summary>Suspends a member for a fixed number of days, or bans them permanently. The reason is shown to the member.</summary>
public record SanctionInput(string Kind, int Days, string Reason)
{
    public const int MaxReasonLength = 500;
    public static readonly int[] SuspensionDays = [7, 30, 90];
}
/// <summary>What a blocked member sees at sign-in. The token lets them file one appeal without a session.</summary>
public record AccountSanction(bool Banned, string Reason, DateTimeOffset Since, DateTimeOffset? Until, string AppealToken, bool Appealed);
public record SanctionAppealInput(string Token, string Message)
{
    public const int MaxLength = 1000;
}
public record SanctionAppealView(Guid Id, Guid MemberId, string Member, bool Banned, string Reason, DateTimeOffset? Until, string Message, DateTimeOffset Created, bool StillSanctioned);
/// <summary>Sign-in was refused because the account is suspended or banned.</summary>
public class AccountSanctionedException(AccountSanction sanction, string message) : ApiException(403, message)
{
    public AccountSanction Sanction { get; } = sanction;
}
