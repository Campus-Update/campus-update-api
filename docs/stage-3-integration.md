# Stage 3 frontend integration

For the current production contract, including CollegeAdmin, retired CourseRep, content JSON/PATCH routes, suspension, and school updates, see [production-api-contract.md](production-api-contract.md). Some historical examples below describe earlier releases.

All paths below include `/api/v1`. Use the team's staging or production API base URL. Every operation requires a bearer access token unless described as a scheduler operation.

`UserRole` keeps stable numeric assignments (`Student=0`, `Staff=1`, `SuperAdmin=3`, `LeadSchoolAdmin=4`, `FacultyAdmin=7`, `DepartmentAdmin=8`, `CollegeAdmin=10`; 2, 5, 6, and 9 are reserved). To preserve current mobile-client behavior, JSON responses serialize role names; request payloads accept either the role name or its numeric value. OpenAPI documents the names and numeric mapping.

`GET /api/v1/auth/profile` returns a `permissions` object with `canCreate`, `canEdit`, `canPublish`, `canManage`, `canPublishInstitutionWide`, `canPublishUrgent`, and `canBroadcastEmergency`, plus `mustChangePassword`. Login and refresh responses also include `mustChangePassword`. Student and Staff permission values are false; scoped admin permissions come from the stored grants, while LeadSchoolAdmin and SuperAdmin receive their effective broad permissions.

Creating a FacultyAdmin, DepartmentAdmin, or CourseRep through `POST /api/v1/admin/administrators` sends the new administrator a single-use password setup link (24-hour expiry) at their account email. The email includes the account email and sign-in destination; it does not contain a reusable plaintext password. The API sets `mustChangePassword` until the setup flow or authenticated `POST /api/v1/auth/change-password` completes.

## Audience selection

Each object in `audiences` on content creation/update accepts `targetAudience`: `All`, `Students`, or `Staff`. Omission defaults to `All` for compatibility. Combine it with institution, faculty, department, programme and academic-level IDs. All-campus feed mode broadens academic selections within the same institution; it does not bypass the student/staff audience.

Example audience:

```json
{"institutionId":"<institution UUID>","facultyId":null,"departmentId":null,"programmeId":null,"academicLevelId":null,"targetAudience":"Students"}
```

Institution administrators (LeadSchoolAdmin, FacultyAdmin, DepartmentAdmin, and CourseRep) can publish their own Draft content directly with `PATCH /api/v1/content/{id}/status` and `{"status":"Published"}`. Content no longer uses PendingApproval or Rejected transitions; existing legacy PendingApproval items can be published directly by a Lead or by the item's author. Urgent-content and audience-scope permissions still apply. Feed search uses `search`. Content create/update accepts an optional `category` string (up to 100 characters); feed `category` filters by that exact value. The independent `type` filter accepts `News`, `Announcement`, `Event`, or `Advertisement`.

`GET /api/v1/content` returns published feed items to students and staff; institution administrators can also filter managed content by status. LeadSchoolAdmins and SuperAdmins can monitor content with `GET /api/v1/admin/content`. Optional query parameters are `institutionId`, `type` (`News`, `Announcement`, `Event`, `Advertisement`), `status`, `search`, `page` (default 1), and `pageSize` (default 20, maximum 100). The response is `{page, pageSize, totalCount, items}` and includes author, audience, event, and reach details. LeadSchoolAdmins are restricted to their own institution; SuperAdmins can query all institutions or filter by institution. The legacy `GET /api/v1/admin/content/pending` route remains available for historical PendingApproval records.

Example moderation-list response:

```json
{
  "page": 1,
  "pageSize": 20,
  "totalCount": 1,
  "items": [
    {
      "id": "<content UUID>",
      "title": "Orientation update",
      "body": "Details for reviewers",
      "summary": null,
      "category": "Campus",
      "imageUrl": null,
      "type": "Event",
      "status": "PendingApproval",
      "urgency": "Normal",
      "sourceType": "Official",
      "sourceName": "Osun State University",
      "createdAt": "2026-10-13T10:00:00Z",
      "eventStartsAt": "2026-10-20T09:00:00Z",
      "eventEndsAt": null,
      "eventLocation": "Main auditorium",
      "registrationUrl": null,
      "sponsorName": null,
      "targetUrl": null,
      "authorId": "<user UUID>",
      "authorEmail": "admin@example.test",
      "authorName": "Campus Admin",
      "audiences": [
        {
          "institutionId": "<institution UUID>",
          "facultyId": null,
          "departmentId": null,
          "programmeId": null,
          "academicLevelId": null,
          "targetAudience": "All"
        }
      ]
    }
  ]
}
```

## Calendar images

The default calendar create request is `POST /api/v1/calendar` with `multipart/form-data` fields `institutionId`, `title`, `academicSession`, `file`, optional `status` (`Draft`, the only accepted creation status), optional `publishedAt`, and optional `calendarId` to replace an existing Draft or Rejected calendar. The file is the calendar image. Images must be valid PNG, JPEG or WebP, at most 5 MB and 40 megapixels, with dimensions at most 20,000 pixels. The server compresses the image to WebP and removes image metadata. All calendar uploads create or retain a Draft; submit it for approval before publication. Use `POST /api/v1/calendar/json` for JSON creation without uploading an image in that request; imageUrl may be omitted for a draft.

Upload or replace the image on an existing Draft or Rejected calendar with `POST /api/v1/calendar/{id}/media`, using multipart/form-data field `file`. The endpoint returns the updated calendar with a signed image URL and does not change its status or publication state. Institution administrators can upload only to calendars belonging to their institution; SuperAdmins can upload to any institution.

Lead School Admins and Calendar Admins can list calendars for their institution with `GET /api/v1/calendar/manage?status=Draft` (omit `status` to include drafts and published history). SuperAdmins must pass `institutionId`; they may also filter by `status`. Create and update calendar records through `POST /api/v1/calendar` and `PUT /api/v1/calendar/{id}`; both operations save a Draft. LeadSchoolAdmins, CalendarAdmins, and SuperAdmins submit drafts with `POST /api/v1/calendar/{id}/submit`. LeadSchoolAdmins or SuperAdmins publish only pending calendars with `POST /api/v1/calendar/{id}/publish`, or reject them with `POST /api/v1/calendar/{id}/reject`. A published calendar can be unpublished with `POST /api/v1/calendar/{id}/unpublish`; this returns it to Draft, removes it from the mobile-facing current-calendar response, and requires it to be resubmitted and approved before republishing. Drafts can be deleted with `DELETE /api/v1/calendar/{id}`; published calendars cannot be deleted directly. Publishing makes it the institution's current official calendar and removes the official flag from the previous one.

`GET /api/v1/calendar/current` returns `id`, `institutionId`, `title`, `academicSession`, `imageUrl`, `publishedAt`, `status`, and `isOfficial`. The existing `/calendar` and `/calendar/latest` aliases remain available and return only the current official Published calendar. Bucket images use a signed URL valid for 15 minutes; fetch the endpoint again to refresh it. A missing calendar returns HTTP 404 with a ProblemDetails title and description suitable for an empty state. An institution administrator accessing or uploading for a different institution receives 403.

The default content create request is `POST /api/v1/content` with `multipart/form-data`. Send the normal content fields (`title`, `body`, `type`, `urgency`, `sourceType`, `sourceName`, event/advertisement fields, and `category`), `audiencesJson` as a JSON array string with camelCase fields such as `institutionId` and `targetAudience`, and `image` as a PNG, JPEG, or WebP file (maximum 5 MB and 40 megapixels). The response includes the stored `audiences` array and a signed `imageUrl`. Use `POST /api/v1/content/json` for JSON creation without uploading an image in that request; it also returns the stored `audiences` array. Upload afterward with `POST /api/v1/media/content/{contentId}` and form field `file`. Content update requests still do not accept an image; use the existing media upload route to replace it.

## Devices and notification receipts

Register after login using `POST /api/v1/devices` with `{"token":"<FCM registration token>","platform":"Android"}` (`Ios` and `Web` are also supported). Re-register when the token changes. Deactivate the returned device ID on logout with `DELETE /api/v1/devices/{id}`.

Read the inbox through `GET /api/v1/notifications?page=1&pageSize=30`. FCM data includes `notificationId`, `contentId`, and `type`. Send `POST /api/v1/notifications/{notificationId}/ack` with `{"state":"delivered"}` when the app receives the message, and `{"state":"opened"}` when the user opens it. These operations are idempotent and restricted to the notification owner. Opening also marks the notification read and confirms receipt. FCM send acceptance is recorded as `Sent`; `deliveredAt` is set only by a client acknowledgement. Push retries are tracked per device.

`PATCH /api/v1/notifications/{id}/read` marks an inbox notification read. Delivery and open totals depend on mobile/web clients implementing acknowledgements.

## Analytics

SuperAdmins use `GET /api/v1/admin/analytics?days=30` (1?365). `totals` includes `totalRegisteredUsers`, `dau`, `activePosts`, `activeUsers`, `newUsers`, `loginEvents`, `publishedContent`, `uniqueContentViews`, `notifications`, `notificationsDelivered`, `notificationsOpened`, and `pushFailures`. `institutions` groups user counts, DAU, active posts, login events and unique content views by school.

Institution admins can retrieve department registration counts with `GET /api/v1/institution/stats/registrations-by-department`; SuperAdmins must include `?institutionId=<UUID>`. Each department includes student, staff, and total registered-user counts. `GET /api/v1/institution/stats/weekly-active-students` returns the distinct active student count for the previous seven days based on login, session refresh, and feed-fetch activity. Institution admins are always scoped to their own institution, and requests naming another institution return 403.

DAU counts distinct users with registration/login/refresh/feed activity since midnight UTC. `activeUsers` counts enabled accounts and is distinct from DAU. `activePosts` counts all currently Published content; `publishedContent` counts publications in the requested period. Views count each authenticated student/staff user once per content item, including concurrent requests.

## SuperAdmin portal data

All routes below require a SuperAdmin bearer token. Lists use `{page, pageSize, totalCount, items}` with a default page size of 20 and a maximum of 100.

`GET /api/v1/admin/schools?search=osun&isActive=true&page=1&pageSize=20` lists active or inactive institutions. Each item includes school identity/status and `studentCount`, `staffCount`, `adminCount` (LeadSchoolAdmin, NewsAdmin, and CalendarAdmin accounts), and `liveContentCount` (distinct published items targeted to the institution). Counts include inactive user accounts; use the user list's `isActive` filter for an active-only breakdown. `GET /api/v1/admin/schools/{id}` returns the same summary plus the school's faculty, department, programme and academic-level hierarchy. Missing school IDs return 404.

`GET /api/v1/admin/users?institutionId=<UUID>&role=Student&isActive=true&search=ada&page=1&pageSize=20` lists users with their role, institution name/ID, activation state, creation time and `lastActiveAt`. Filters are optional. `lastActiveAt` is the latest recorded authentication/feed activity or first content-detail view; it is null if the account has no recorded activity. `PATCH /api/v1/admin/users/{id}` remains the access-update operation.

`GET /api/v1/admin/audit?institutionId=<UUID>&actorId=<UUID>&targetId=<UUID>&action=Content&from=<ISO-8601>&to=<ISO-8601>&page=1&pageSize=20` returns newest-first entries with actor ID/name/email, action, target ID/type, institution, details and timestamp. `from` is inclusive and `to` is exclusive. The audit log currently records school creation, school-admin provisioning, account role/activation changes, and content creation, editing, status changes and archiving.

Content responses include `uniqueReachCount` and `notificationOpenCount`. `uniqueReachCount` counts distinct student/staff accounts with a recorded content-detail view; each account is counted once per content item. `notificationOpenCount` counts opened notification records for that content. These are separate signals: feed-card appearances are not tracked as impressions, and opening a push notification does not by itself mean the user opened the content detail page.

Auth and feed operations save durable activity events asynchronously. The scheduled job aggregates those events into `usageCounters` (registrations, session activity events, and feed fetches by day/institution). Counters can lag by one scheduler interval. A session activity event is a login, refresh or feed fetch, not a distinct person; DAU is the distinct-person measure.

## SuperAdmin frontend follow-up

The portal data routes provide the fields needed by the newer admin screens:

- `GET /api/v1/admin/schools` returns school status and the existing `studentCount`, `staffCount`, `adminCount`, and `liveContentCount`, plus `weeklyActiveCount` (distinct users active during the previous seven days) and `viewCount` (recorded unique content-detail views for the institution).
- `GET /api/v1/admin/users` returns name, email, role, institution, `isActive`, and `lastActiveAt`, with paging and filters for institution, role, status, and text search.
- `GET /api/v1/admin/audit` supports `search`, `administratorId` (also `actorId`), `action`, `actionTag`, `institutionId`, `from`, `to`, and paging. Rows include actor name/email/role, action text and tag, target, institution ID/name, details, and timestamp. Date `from` is inclusive and `to` is exclusive.
- Content responses expose `views`, `uniqueReachCount`, and `notificationOpenCount`. `views` currently counts unique content-detail views, the same measure as `uniqueReachCount`; feed impressions are not collected.

Authenticated users can change passwords with `POST /api/v1/auth/change-password` and `{ "currentPassword": "...", "newPassword": "..." }`. Success returns 204 and invalidates the refresh token. `GET /api/v1/auth/sessions`, `DELETE /api/v1/auth/sessions/{id}`, and `DELETE /api/v1/auth/sessions/others` support the Security screen. The current token model permits one refreshable session per user, so there are no concurrent refresh sessions to revoke; existing access tokens expire normally. Device, IP, and browser metadata are not recorded.

Student and Staff users can permanently delete their own account with authenticated `DELETE /api/v1/auth/account` (no request body). Success returns 204; the app should clear its saved credentials and return to sign-in. The account, feed preferences, registered devices, notifications, content views, activity records, and stored profile photo are removed. Existing access and refresh tokens stop working immediately. Admin roles receive 403. An account that has authored content receives 409 and requires support intervention before deletion.

The Super Admin school-structure screen reads `GET /api/v1/admin/schools/{institutionId}` for the editable college, faculty, department, programme, and academic-level data. `GET /api/v1/admin/schools/{institutionId}/structure/settings` returns `{ "usesColleges": true, "usesFaculties": true, "usesDepartments": true, "usesAcademicLevels": true }`. Save all four switches with `PUT` to the same URL. All four properties are required. Colleges require faculties; academic levels can be school-wide or belong to a programme. A switch changes which levels new registrations and audiences can use; it does not delete existing records. The public school list and admin school detail include `structureSettings`. Use `POST /api/v1/admin/schools/{institutionId}/structure/{kind}` and `PUT /api/v1/admin/schools/{institutionId}/structure/{kind}/{id}` to add or edit individual items (`colleges`, `faculties`, `departments`, `programmes`, `levels`), and `DELETE /api/v1/admin/schools/{institutionId}/structure/{kind}/{id}` to delete them. For programmes, omit `parentId` to create a school-wide programme or set it to a department ID for a department programme. School-wide programmes appear in the top-level `programmes` array of the school response; department programmes remain nested under their department. A student or staff member can register with a school-wide `programmeId` and no `departmentId`. Deleting a parent removes its nested structure. Soft-deleted or inactive users are detached from the removed items while retaining their institution membership; active users or content audiences assigned to the item or descendants cause a 409 and must be reassigned or resolved first. `DELETE /api/v1/admin/schools/{id}` archives an institution rather than physically deleting it. A level's `parentId` is its programme ID, or null for a school-wide level, while a department's `parentId` is its faculty ID or null when the school does not use faculties.

The optional browser-only platform settings and notification preference APIs are not part of this implementation. To add them later, the platform settings need persistent storage, and notification email/cadence preferences need corresponding user preference fields.

## Deployment and verification

Apply the EF migrations before deployment. Set `Fcm__ServiceAccountJson` and `CRON_SECRET` in each deployment. The existing authenticated scheduler `/api/v1/internal/notifications/retry` also aggregates usage events daily at approximately 03:00 UTC (Hobby-compatible). Background aggregation uses database transactions and resumes from saved events after interruption.

Development mock data is created using the Development-only `--seed-development` command with a `Seed__Password` of at least 12 characters. It includes a synthetic Computing faculty, Computer Science department/programme, 100?400 levels, role-specific accounts, sample news, an urgent announcement, an event, a sponsored advertisement and a calendar record. The development calendar uses a generated PNG served by the Development-only `/api/v1/mock/calendar.png` endpoint; production and staging do not expose this mock route. Upload a real calendar image to test bucket storage. Re-running the seed does not duplicate the fixture. The sample source labels are Official School, CAMPUS UPDATE and Sponsored.

Build and HTTP regression checks validate the local implementation. Live Firebase delivery, Backblaze uploads and the scheduler must still be verified in the deployed environments.

Staging uses a daily Vercel Cron schedule on the Hobby plan. Published content still sends immediately; scheduled retries and usage-counter aggregation may lag by up to a day. Analytics DAU and event totals query durable records directly.
