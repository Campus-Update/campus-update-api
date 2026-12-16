# Production API contract: content, schools, and scoped administration

## School-wide levels and emergency alerts

`POST /admin/schools/{institutionId}/structure/programmes` accepts `{ "name": "Interdisciplinary Studies", "code": "IDS" }` without `parentId` to create a school-wide programme. Set `parentId` to a department ID for a department programme. School-wide programmes appear in the top-level `programmes` array of the school response; department programmes stay nested under `departments[].programmes`. `PUT` uses the existing parent value; moving a programme between scopes is not supported. Students and staff can register for a school-wide `programmeId` without a `departmentId`, including when the school disables departments.

`POST /admin/schools/{institutionId}/structure/levels` accepts `{ "name": "100 level", "sortOrder": 100 }` without `parentId`. Such a level belongs to the institution and appears in the top-level `levels` array of school and institution responses. The optional `parentId` remains supported for existing programme-linked levels. `PUT /admin/schools/{institutionId}/structure/levels/{id}` uses the same `parentId` value (or omits it for a school-wide level). A programme is not required to use academic levels.

`POST /emergency-alerts` accepts `targetAudience` (`All`, `Students`, or `Staff`) and optional `collegeId`, `facultyId`, `departmentId`, `programmeId`, and `academicLevelId`. The API derives missing parent scope IDs, validates that each belongs to the sender's active institution, and computes recipients itself. `All` targets students and staff; omitted targeting preserves that behavior. Only LeadSchoolAdmin and SuperAdmin may call this endpoint.

The content approval flow is retired. `GET /content/pending-approval` is removed, and Draft content publishes directly with `PATCH /content/{id}/status` and `{ "status": "Published" }`. `PendingApproval` remains a reserved historic content status value and cannot be requested as a new transition.

CollegeAdmin is scoped to one active college, not to the whole institution. `POST /admin/administrators` requires `role: "CollegeAdmin"`, the institution ID, and `collegeId` from that institution's school structure. `facultyId` alone is not a valid CollegeAdmin assignment.

All routes below are prefixed with `/api/v1` and require a bearer token unless stated otherwise. The OpenAPI documents at `/openapi/v1.json` and `/swagger/v1/swagger.json` use the response schemas returned by the API.

## Roles and scope

`GET /admin/lead-administrators` lists LeadSchoolAdmin accounts for SuperAdmin. It returns the same paginated response as `GET /admin/users`, with optional `institutionId`, `isActive`, `search`, `page`, and `pageSize` query parameters.

SuperAdmin can invite a scoped administrator for any active institution through `POST /admin/administrators` or `POST /admin/administrators/invite`. The request must include a valid scope ID for its role: `collegeId` for CollegeAdmin, `facultyId` for FacultyAdmin, or `departmentId` for DepartmentAdmin. SuperAdmin cannot change a sub-administrator's role or scope through `PATCH /admin/administrators/{id}`; that remains a LeadSchoolAdmin action.

`GET /admin/lead-administrators` lists LeadSchoolAdmin accounts for SuperAdmin. It returns the same paginated response as `GET /admin/users`, with optional `institutionId`, `isActive`, `search`, `page`, and `pageSize` query parameters.

Stable numeric role values are `Student=0`, `Staff=1`, `SuperAdmin=3`, `LeadSchoolAdmin=4`, `FacultyAdmin=7`, `DepartmentAdmin=8`, and `CollegeAdmin=10`. Values 2, 5, 6, and 9 are reserved. JSON accepts role names or numbers and returns names. CourseRep is retired; existing CourseRep accounts are deactivated by the migration until a LeadSchoolAdmin reassigns them through a supported account flow.

SuperAdmin creates the initial LeadSchoolAdmin for an institution via `POST /admin/lead-administrators` (or the compatibility alias `POST /admin/users`) and retains platform administration routes. LeadSchoolAdmin may list, create, or change CollegeAdmin, FacultyAdmin, or DepartmentAdmin accounts in their institution; SuperAdmin may list and create them across institutions. `POST /admin/administrators` takes a `collegeId`, `facultyId`, or `departmentId` matching the selected role. The API checks that the scope is active and belongs to the institution, derives its parent IDs, and refuses institution-wide, urgent, and emergency permissions for scoped administrators. Sub-admins cannot assign themselves a new role or scope. `PATCH /admin/administrators/{id}` updates role, scope, permissions, and active state; deactivation and role changes invalidate existing access and refresh tokens. The response and `GET /auth/profile` include `collegeId`, `facultyId`, and `departmentId` as applicable.

Scoped admins may create, edit, publish, and manage content only when the corresponding permission flag is true. Their audiences must stay inside their assigned scope: CollegeAdmin may target only its college, FacultyAdmin only its faculty, and DepartmentAdmin only its department. The backend validates each audience against the school hierarchy. The content feed, detail, attachments, and notification recipient selection enforce the same audience restrictions; `allCampusFeed` does not grant access outside a targeted audience. Institution-wide emergency alerts remain limited to LeadSchoolAdmin and SuperAdmin. Published-content notification records retain sender, audience, time, and delivery status through the content audit and notification records.

## Content and advertisements

`POST /content` accepts JSON and creates a Draft. `POST /content/json` remains a compatibility alias. To create and upload an image in one request, `POST /content` also accepts `multipart/form-data` with an `image` file and `audiencesJson`; clients may instead upload after JSON creation with `POST /media/content/{contentId}`. Multipart requests are supported at runtime but the OpenAPI operation for `/content` documents the preferred JSON shape. `PUT /content/{id}` and `PATCH /content/{id}` accept the same complete update body; PATCH is a compatibility alias, not a partial-field update. `PATCH /content/{id}/status` with `{"status":"Published"}` publishes an authorized Draft directly.

For events, send either `eventStartsAt` or `startsAt`, and either `eventLocation` or `venue`; both names may be sent only when their values agree. Responses include both names. Advertisements use the existing content type `Advertisement`. Optional advertisement fields are `advertiserEmail`, `advertiserPhone`, `campaignStartsAt`, and `campaignEndsAt`; `targetUrl` remains required for advertisements. The server rejects an end date before the start date. Institution IDs are supplied through the validated `audiences` array rather than a separate advertisement field.

`POST /admin/administrators/invite` is an alias for sub-admin creation and emails a password setup link. Administrator list responses include `createdAt` and nullable `lastActiveAt`.

## Schools, users, and calendar

SuperAdmin uses `PUT /admin/schools/{id}` to update school name, slug, state, acronym, and logo URL, or `PATCH /admin/schools/{id}/status` with `{"isActive":false}` to deactivate it. Deactivation immediately invalidates tokens issued to its users. `GET /admin/schools` includes `studentCount`, `staffCount`, `adminCount`, `liveContentCount`, `weeklyActiveCount`, and `viewCount`; the detail route includes counts and the school structure.

`PATCH /admin/schools/{id}` updates only supplied school fields; `DELETE /admin/schools/{id}` soft-deactivates the school. School create and update accept acronym, school type, location, contact email and phone, rollout scope, and notes. These fields appear in school responses.

`PATCH /admin/users/{id}/suspension` takes `{"isSuspended":true,"reason":"..."}`; a reason is required on suspension. The response and user list include `isSuspended`, `suspensionReason`, and `suspendedAt`. Suspension invalidates current access and refresh tokens and creates an audit entry. `PATCH /admin/users/{id}` changes only Student/Staff role and active state; `PUT /admin/users/{id}` replaces their editable fields. Admin roles are managed through the initial Lead and scoped-administrator routes. User list items include `institutionName`, `createdAt`, and nullable `lastActiveAt`.

`DELETE /admin/users/{id}` soft-deletes a non-SuperAdmin account. It disables sign-in, revokes refresh tokens and active device registrations, hides the account from user and administrator lists, and preserves authored content, notifications, and audit history. SuperAdmins cannot delete their own account or another SuperAdmin.

Calendar responses include `createdAt`, nullable `submittedAt`, and `publishedAt`. `submittedAt` is set when `POST /calendar/{id}/submit` moves a Draft into PendingApproval; it is null for an unsubmitted Draft. These fields are available to the approval UI without a separate lookup.

SuperAdmin can submit a calendar for an institution through the same submit route.

Administrators with calendar publishing permission can publish a Draft directly with `POST /calendar/{id}/publish`; the endpoint also accepts legacy PendingApproval calendars. Direct publishing does not require an image. Calendar creation and edits still save Drafts first. The submit/reject routes remain available for legacy approval flows, but new school-admin clients should publish Drafts directly.
