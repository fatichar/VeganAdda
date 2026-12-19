# Architecture map

VeganAdda uses feature-oriented services inside one ASP.NET Core host, one
PostgreSQL database, and a Blazor WebAssembly UI. Registered-user count alone is
not a reason to add independently deployed services. Concurrency, chat volume,
discovery-query latency, and storage are the measurements that guide scaling.

## Projects and request flow

- **Contracts:** transport-neutral DTOs and typed interfaces, grouped by feature.
- **UI:** Razor screens/components; depends only on Contracts and browser UI APIs.
- **Web.Client:** browser transport, Firebase sign-in, uploads and realtime adapter.
- **Web:** composition root, feature services, policies, persistence and workers.
- **Tests:** real PostgreSQL, HTTP/SignalR tests, query budgets and architecture rules.

HTTP requests use explicit routes in `Features/<Feature>/Endpoints.cs` and call
typed feature operations. `FeatureRequestFilter` enforces the existing CSRF/body
limits and active-account check; authenticated routes also declare authorization.
Resource ownership and business permissions remain inside operations/policies.

Profiles, discovery, saved items and inbox screens use typed clients. Browser
adapters call HTTP; `ServerFeatures` calls the same operations directly in a fresh
scope for each prerender operation. That prevents concurrent DbContext use and
avoids a serialization round-trip. Prerender reads are recorded by API path in
`PrerenderedReads` and persisted into the page; the browser replays them for its
first interactive render (then discards the rest), so hydration does not blank
screens while refetching. Shared GET paths live in `ReadRoutes`. Remaining screens retain `ICommunityApi` and
the thin `CommunityService` path adapter for incremental migration. The HTTP host
does not use the legacy catch-all route. New behavior belongs in feature services.
The legacy connection/conversation list adapters return at most 20 items;
the current inbox uses the paged, typed `IMessagingApi` contract.

## Profile setup and vegan verification

`Shared.BasicProfile` defines the required fields for both session completion and
SQL visibility queries. Gender is required on profile creation/save (Man, Woman,
or Other); legacy profiles retain access until updated. A data migration creates
one in-app reminder for each missing gender, and saving a valid gender marks it
read. Social links always live under Optional details, for every member. The
verification panel shows them read-only as proof moderators can check and links
back to them; saving links never requests verification.
Signed-in community operations and realtime connections
require a complete basic profile. Profile setup, account/privacy controls and
separately authorized administration remain accessible. Anonymous visitors retain
public browsing; incomplete profiles never appear in discovery.

`Profile.VeganVerified` records a moderator's confirmation of declared vegan status,
independent of referrals. Profile edits preserve it; selecting non-vegan clears it.
Social links are optional contact details for signed-in members and authorized reviewers;
anonymous projections omit them. Verification is requested explicitly through the
Verification feature. A request can use a saved Instagram or LinkedIn profile, a
private note, and/or up to ten eligible verified vegan referrers. The panel says a
social profile used as proof needs to be public and show that the member is vegan.
No connection is required. A referrer can confirm the member
is vegan but only a moderator or admin grants verification. The queue contains active
submitted requests, not all unverified vegans. Request status is private to the owner
and review team; selected referrers see request/confirmation status on the applicant profile or existing chat cards, never evidence.

Admin profile feedback is independent of vegan verification. The admin member form
uses `/api/admin/profile-feedback` to save a private review note and notify the
member in-app, including members without a verification request and non-vegans.
It preserves verification, request/referrer status and moderator access. Verification
decisions remain in Community review and the explicit verification actions.

Admin member deletion requires an active administrator and explicit confirmation.
It uses the same VeganAdda account cleanup as self-service deletion, including
entire conversations. Administrator accounts are protected, and the committed
deletion records both the member and the acting administrator in lifecycle logs.
It does not delete the Firebase identity or prevent a new registration.

Bulk profile reminders queue batches of up to 100 members in PostgreSQL. HTTP
requests return after the batch commits, and the admin console polls for
per-member status. Four concurrent sends per web instance use separate database
scopes and recheck member eligibility before each attempt. A failed attempt is
retried twice, after five and twenty seconds. Retrying from the console requeues
only failed recipients in the same batch. Queue submissions and manual retries
are idempotent. The queue stores member IDs and outcomes, without email
addresses, and completed results expire after 30 days.

A sent status means the SMTP server accepted the message. If an in-flight
delivery is interrupted and acceptance cannot be established, its result is
unconfirmed. The worker does not automatically resend an unconfirmed delivery.

Requests may be withdrawn or resubmitted after feedback. Account locks, a filtered
unique index and client request IDs prevent duplicate active requests and repeated
notifications. In-app notices link reviewers to `/moderation`, referrers to the
applicant profile, and applicants to profile settings. Push remains chat-only.
Referral-code creation/redemption is retired with HTTP 410; historical referrals
remain labelled context for reviewers. Existing verified statuses are preserved;
unverified members without a request start at Not requested. Evidence and resolved
requests remain restricted until applicant account deletion (which cascades them);
deleting a referrer removes that identity without deleting the applicant's request.
Verification removal does not hide a complete profile or cascade to referred
members. Active, verified, non-test vegans may provide referrals, publish events and
become moderators. Discovery includes unverified vegans unless filtered out.

Feature consent is always enabled and is no longer editable. Administrators choose
which active public profiles to feature; public visibility remains member-controlled.
`VeganVerificationAndBasicProfiles` backfills verification only for previously
approved declared vegans, enables feature consent and removes legacy inherited trust.
Deploy the application and migration together. Its rollback cannot reconstruct
legacy trust or earlier consent choices.

## Spotlight

Discover shows a carousel only when someone is in the spotlight: members whose exact
birth day is today and public profiles an
administrator featured. Birthdays come first; at most 12 profiles. A birthday follows the
member's local calendar: `TimeZoneCatalog.ForMember` uses their city's zone from the pinned
location catalog, else their country's when it has one zone, else UTC. The query narrows to
the three UTC days around now and each member's zone decides; the profile badge uses the
same local date. Age stays on the UTC basis of discovery's age filters. It uses
`ProfileVisibility` and `PeopleProjection`, so blocks, test-profile isolation and the
visitor teaser apply. It is hidden in My connections and event views, and a viewer can
hide it for the rest of the day (cookie for prerender, localStorage in the browser).
Members without a birth day are never spotlighted for a birthday.

A signed-in member can send a birthday wish without a connection by choosing one of the
fixed `BirthdayGreetings`. There is no free text. A wish is stored once per sender,
recipient and local birthday year in `BirthdayWishes` (with the greeting id), and creates
an in-app notice quoting the greeting and linking to the sender's profile, so the recipient
can connect back. Wishes cascade with either account and expire after the following year.
`SpotlightReasons` is the extension point for other reasons, such as a paid promotion
with an end date.

## Feature ownership

| Feature | Responsibility and permitted collaboration |
| --- | --- |
| Accounts | Session projection; Firebase exchange remains host infrastructure |
| Profiles | Profile edits/deletion, visibility and public/member projection; uses referral eligibility |
| Discovery | Filtered, paged profile search; uses profile visibility/projection |
| Connections | Requests, acceptance, blocking/reporting; uses profile visibility/projection |
| Messaging | Participant-only history, writes/read markers, paged inbox; composes connection requests |
| Events | Published events, attendance/check-in, submissions and event review |
| Moderation | Administrative/member review workflows; uses Events and Referrals |
| Referrals | Historical referral context and eligibility; retired invitation endpoint |
| Verification | Explicit requests, private evidence, eligible referrer search and confirmations |
| Notifications | Notices and unread projections |
| Stats | Admin-only aggregate metrics (DAU/WAU/MAU, trends, funnel, retention); reads existing tables plus `AccountActivity`/`ActivityCounters`; no member identity in results |
| Saved | Paged saved profiles/events; uses their visibility/projection policies |
| Spotlight | Birthday and admin-featured profile carousel, one-tap birthday wishes; uses profile visibility/projection |
| Shared | Request context, common guards/validation, transaction locks, endpoint support |

Shared infrastructure must not depend on concrete features. Foundational features
must not depend on their consumers. Contracts/UI cannot depend on server or EF Core.
`ArchitectureTests` uses NetArchTest.Rules to enforce these boundaries and forbid
feature operations returning `Task<object>`. Keep these tests current when making
an intentional dependency change. A separate project per feature is unnecessary now.

## Privacy and consistency

Profile coordinates retain a separate precise-location opt-in flag. Without opt-in,
the server stores a matching city-center coordinate from the pinned location catalog;
unknown or ambiguous cities have no fallback. A precise opt-in replaces the fallback,
and removing it restores the city center. Nearby discovery and distance sorting use
these coordinates without returning them in member-facing projections.
The server-only city catalog uses the same pinned ODbL source and attribution as
`src/VeganAdda.UI/wwwroot/data/locations/README.md`; regenerate it with
`scripts/update-city-centers.py`. Keep the catalog used by the migration available
for historical migrations.

`ProfileVisibility.Query` governs listing/profile eligibility. Its photo policy
retains the additional owner/reviewer rules; a related pending profile does not
automatically make its photo public. `PeopleProjection` is the member-facing
projection, excluding private coordinates, exact birth details and identity data.
Messaging checks participation, connection state, suspension, blocks and test
profile isolation. UI visibility is never authorization. Preserve the existing
HTTP/privacy lifecycle tests when refactoring these rules.

Pair/user advisory locks and unique constraints protect connection/message writes.
Client message IDs provide write idempotency. Referral eligibility walks only the
relevant lineage; unanchored cycles and revoked/suspended/test ancestors stop trust.
Explicitly verified/admin anchors retain their existing semantics.

## Queries and realtime

Discovery, saved cards, connections and conversation pages perform a bounded number
of queries per page. Filter visibility before counting/paging; order with a stable
tie-breaker. The inbox fetches selected-conversation metadata separately, so a deep
link works when that chat/request is not on the current list page. Message history
retains cursor-based paging. `FeatureQueryTests` verifies representative query
budgets and privacy-aware pagination rather than assuming that a build proves scale.

SignalR sends only invalidation categories, never member IDs/names or message bodies.
The browser coalesces bursts for 150 ms; screens refresh only relevant categories.
Two-minute recovery polling pauses in hidden tabs, and a disconnected hub can be
restarted after automatic reconnect is exhausted. Authorized API queries supply data.
Realtime startup waits for the loaded session even when it completes after the
first render. Connecting, returning to a visible tab, and coming back online trigger
catch-up queries. The chat fetch cursor advances only through queried history;
a concurrent send acknowledgement cannot skip intervening incoming messages.

## Push worker and releases

`PushDeliveryLeases` adds nullable message leases, per-device receipts and a partial
pending-message index. A worker claims one message in a short transaction using
`FOR UPDATE SKIP LOCKED`, commits, and sends outside that transaction. A 45-second
delivery budget is shorter than the two-minute lease; expired claims can be recovered.
Completion is fenced by lease ID. Retries wait at least five seconds, stop after
four attempts, and skip devices with successful receipts. Read/blocked/suspended/
expired-message suppression still applies.

Delivery remains at least once: a crash after Firebase acknowledges but before the
receipt is stored can redeliver. Stable message IDs/tags allow client deduplication.
Rolling the migration back preserves chat history but discards lease/receipt state;
stop workers first, and expect that pending work can redeliver after reapplying.
Production migration/deployment remains an explicit release operation.

## Growth decisions

Measure realistic concurrent use and query plans before introducing caches or more
infrastructure. Consider PostGIS/Npgsql NetTopologySuite if radius searches become
expensive, Testcontainers if local database provisioning becomes a recurring obstacle,
and a SignalR backplane/shared media/key storage strategy before adding replicas.
Do not cache member-specific projections without preserving viewer/permission scope.
No claim of 100,000-user throughput follows from the regression tests alone.

Member reports use preset reasons, optional private details and one normalized image.
Screenshot uploads live in a separate report-media namespace, cannot be used as profile
photos, and require reporter ownership on submission. Only the uploader and, after
submission, active administrators may read them; responses are private and not cached.
Resolved report screenshots follow the same twelve-month retention as report contents.

`VerificationReferrals` stores an independent response per selected referrer. The
multiple-referrer migration preserves legacy responses and timestamps; rollback can
retain only one response per request. Profile editing uses a bounded scrolling form
with a persistent title, tabs, save control and save feedback.

Referral submission updates inbox activity and creates a referral-only thread when
needed. These threads never grant messaging consent. Admin navigation counts active
verification requests, pending events and unresolved reports; the count is restricted
to administrators, including separately authorized incomplete admin accounts.
