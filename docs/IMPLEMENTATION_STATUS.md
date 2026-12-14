# Implementation status

## Provider rehearsal preflight

At 2026-12-14 05:34:12 UTC, both providers were blocked before any network traffic. The local process environment, Development settings, launch profiles and available project secret stores had no matching provider settings. No callback gateway or test device sessions were available to this run. No routes were exposed. This is a configuration check, not evidence about resources in an external dashboard.

| Provider | Result | Inbound event | Outbound acceptance | Delivery report | Test device receipt | Masked correlation IDs and provider UTC timestamps |
| --- | --- | --- | --- | --- | --- | --- |
| Africa's Talking | Blocked | None observed | None observed | None observed | Unverified | Unavailable |
| Meta WhatsApp | Blocked | None observed | None observed | None observed | Unverified | Unavailable |

- SMS needs Sms__Provider, Sms__ApiKey, Sms__ShortCode, Sms__TestNumbers and Sms__CallbackSecret. Provision a dedicated two-way sandbox code and two synthetic simulator handsets. Route only the incoming and delivery POST paths through the restricted gateway. Actual callback fields and authenticated inbox timing remain unverified.
- WhatsApp needs WhatsApp__Provider, WhatsApp__TestBusinessId, WhatsApp__TestPhoneId, WhatsApp__AccessToken, WhatsApp__AppSecret, WhatsApp__VerifyToken, WhatsApp__Version and WhatsApp__TestNumbers. Use the test business and approved test devices. Register the GET and POST webhook over HTTPS and subscribe to messages. Registration, provider signatures and delivery events remain unverified.
- Neither provider generated a booking or simulated hold in this preflight. The booking, single hold, retry, replay and restart results below are local fixture evidence only. Follow the linked README instructions separately for each provider.

Checkpoint validation passed the Release build with zero warnings and errors, frontend production build and lint. Two automatic EF attempts timed out. The [explicit empty database procedure](../README.md#reproduce-the-local-verification) succeeded on a fresh SQL Server database. All 16 migrations applied and the history ended at 20261214043510_WhatsAppTestDelivery. The initial integration run passed 15/16. Simulated payment recovery failed once, then passed alone and in a clean full run of 16/16 with zero skips. The retries used DOTNET_GCConserveMemory=7 and DOTNET_gcServer=0 without application changes. The initial failure was not reproduced and its cause remains unconfirmed.

## SMS and WhatsApp test transports

The messaging checkpoint builds on 78f5c4d75956e2a02245fad5ddc52d6181503b4f. Both adapters are Development-only and opt-in. See [SMS setup and verification commands](../README.md#africas-talking-two-way-sms-sandbox) and [WhatsApp test configuration](../README.md#whatsapp-cloud-api-test-setup).

| Scenario | Africa's Talking SMS | Meta WhatsApp |
| --- | --- | --- |
| Guest reference and status before and after acceptance | Locally verified | Locally verified |
| Linked number and authenticated visit list API | Locally verified | Locally verified |
| Empty slot with no payment and other sender denied | Locally verified | Locally verified |
| Duplicate events, repeated confirmation, concurrent workers, one simulated hold and receipt | Locally verified | Locally verified |
| HTTP 429 followed by worker restart and a single accepted reply | Locally verified | Locally verified |
| Callback controls | Locally verified with gateway credential and inbox mismatch | Locally verified with challenge, HMAC rejection and recipient correlation |
| Delivery fixtures | Locally verified 101, Sent, Submitted, Buffered, Success, Delivered, Expired, Failed and Rejected | Locally verified acceptance, sent, delivered, read, failed and late regression |
| Provider callbacks, actual retries, handset display and real delivery reports | Blocked | Blocked |

No provider-observed events or sanitized provider trace. The tests use Kestrel, isolated SQL Server databases, simulated payment processing and HTTP fixtures. Cross-channel lookup isolation uses the loopback simulator. Account history was checked via API. No browser or handset interaction is counted. The first full run passed 15/16 because the wrong-recipient WhatsApp fixture supplied an SMS status that was ignored. Corrected the fixture to use a supported Meta status and expanded SMS delivery coverage.

No provider settings were found in the environment or worker secret store. No reachable callback URLs or authorized device sessions were supplied. For SMS, configure the sandbox key, dedicated two-way code, two simulator numbers and restricted HTTPS ingress with an independent callback secret. Check the first inbound form against authenticated inbox read-back and verify delivery form names before relying on this code. For WhatsApp, provision the test WABA, sender ID, approved test recipients, token, app secret, verification token and version. Register the HTTPS webhook and subscribe to messages. Run each setup guide from a synthetic test device and record only counts and state transitions.

Final local validation passed all 16 SQL Server cases, the Release build with zero warnings and errors, fresh migration through WhatsAppTestDelivery, frontend production build and lint. ASP.NET shared runtime and EF CLI upgrades remain outstanding. Payment collection, dual-confirmation release, platform fee settlement and full refund still require separate partner validation. Prescribing and pharmacy remain simulated.

## Development checkpoint and earlier SMS sandbox rehearsal

Local baseline commit `78f5c4d75956e2a02245fad5ddc52d6181503b4f` includes the prior mDaktari features and the Identity dependency update. No push or deployment. The SMS adapter, migration, tests and notes were developed separately after that baseline.

The two worker NU1902 warnings for [GHSA-47j5-f64q-w7xc](https://github.com/advisories/GHSA-47j5-f64q-w7xc) were Microsoft.AspNetCore.Identity.EntityFrameworkCore and Microsoft.Extensions.Identity.Core 10.0.12. The API Identity package and EF Core SQL Server and Design references moved to 10.0.16. Both affected packages resolve to 10.0.16 in the worker dependency graph and assets file. The baseline Release build had zero warnings and errors, the SQL suite passed 14/14, and frontend build, lint and the full migration to a fresh SQL Server database passed. The final Release build had zero warnings and errors, the SQL suite passed 15/15 with no skips, and frontend build, lint and migration through SandboxSmsDelivery passed on a different fresh database. The local ASP.NET shared runtime and dotnet-ef tool remain at 10.0.12. Patch the host runtime independently before production and align the CLI tool. The EF version notice did not prevent migration.

See the [SMS sandbox setup and commands](../README.md#africas-talking-two-way-sms-sandbox). The test used Kestrel, SQL Server, two competing in-process booking workers, a separate simulated payment worker and an in-memory HTTP handler for Africa's Talking. Only the provider HTTP calls were substituted in the SMS transport. Phone verification used the loopback simulator.

| Scenario | Evidence | Outcome |
| --- | --- | --- |
| Guest SMS | Local only | PASS. Received a reference, awaiting payment, request received and clinician confirmed responses. |
| Linked patient | Local only | PASS. Verified the number, submitted a second request and matched its ID to the owner's authenticated visit history API. |
| No opening | Local only | PASS. No-match reply and no payment record. |
| Duplicate callbacks and repeated YES and PAY | Local only | PASS. One guest booking, one hold operation, one provider simulator receipt and one ledger hold. |
| Concurrent callbacks and workers | Local only | PASS. One reply per unique inbound event in the fixture. |
| Restart | Local only | PASS. HTTP 429 persisted a retry. Stopped the worker and started new instances. One accepted reply after recovery. |
| Invalid callbacks | Local only | PASS. Disabled adapter, invalid ingress credential, unlisted number, mismatched inbox content and wrong delivery recipient refused. |
| Conversation isolation | Local only | PASS. Guest and linked numbers could not retrieve one another's references. |
| Actual provider round trip | Blocked | No sandbox key, configured two-way code, simulator sessions or accessible callback gateway were available to this run. No request reached the provider. |

The fixture exercised acceptance code 101, Submitted, Buffered, Success, Failed and Rejected, including duplicate success and a late failure after success. HTTP 429 was injected. Zero statuses were observed from Africa's Talking. The adapter also recognizes acceptance codes 100 and 102. Ambiguous sends require manual reconciliation. Actual provider form fields, inbox read-back availability, status timing and gateway authentication still require a sandbox rehearsal. The ingress secret is a local control and does not represent a provider signature.

Next, configure the sandbox-only key and dedicated short code, open two synthetic handset sessions, expose the two HTTPS callbacks through the restricted gateway, and confirm an incoming BOOK and the worker's reply in the provider inbox. Record redacted references and delivery reports for the complete journey. WhatsApp test transport results are recorded above. Payment partner verification remains separate for collection, release after both parties confirm, platform fee settlement and full refund. Prescriptions and pharmacy pickup remain local simulators.

## Virtual visit prescription simulator, 2026-12-13

See [local setup, exchange mapping and production gates](PRESCRIPTION_SIMULATOR.md). The application now separates medication assessment referrals from clinician-reviewed orders. Development-only issuance requires an active doctor grant and an assigned virtual doctor encounter that has started. The local fingerprint has no signature authority. Simulated pharmacy staff can record handovers for one assigned location. No medication payment or delivery is implemented.

The Release solution build passed with the existing Identity NU1902 warnings. All 14 Release SQL integration tests passed with no skips. The React production build and lint passed. The migration chain applied to fresh isolated SQL databases and MDaktariOrderQA1213.

Chrome 158 used separate clinician, patient and pharmacy sessions with a synthetic encounter and credential fixture. It verified draft review, explicit approval, patient portal access, a partial handover, cancellation and removal of the dispensing form. The local database retained the three events and zero visit payments. The local API log contained none of the three synthetic product, dose and instruction markers checked.

PrescriptionTests covered a counselling referral followed by a separately booked virtual doctor assessment, denied counsellor access, grant expiry, retry after an unavailable destination, duplicate issue requests, owner isolation, guest SMS and WhatsApp invitations, forwarded and expired invitation rejection, neutral notices, pharmacy isolation, competing fills, partial fills, replacement and cancellation. Guest verification and message delivery were tested through the API and local outbox. No regulator, live messaging, payment, signing or pharmacy connection was exercised.

## Virtual Counselling

Local verification on 2026-12-13 passed the Release build, all 13 SQL integration tests, the frontend production build and lint. The worker still reported the two Identity NU1902 warnings. The migration applied to the isolated MDaktariCounsellingQA1212 database after a timeout retry. Headless Chrome 158 verified virtual slot creation, urgent-help interruption, a low-mood request without location fields, the KES 2,000 preview, confirmation, referral recording and patient entry into the simulator. Provider credentials were synthetic SQL fixtures. The browser walkthrough ran with payments disabled.

CounsellingTests exercises the API and local message delivery directly, including guest SMS, linked WhatsApp and SMS, replay, missing eligibility, cancellation before delivery, unauthorized access, urgent help and the simulated hold requirement. No live delivery, payment or video service was tested.

Apply the VirtualCounselling migration. Staff using MFA review the Counsellor category, record verification evidence, confirm languages and explicitly verify depression-care eligibility. Approved counsellors publish one-hour virtual slots in East Africa Time. A counselling appointment has no county, address or travel charge. The optional web concern is patient-reported. Automatic matching prefers a language match among eligible available providers.

Use /visits/request?profession=Counselling or send COUNSELLING to the local SMS or WhatsApp simulator. Reply SKIP to omit the concern or 1 for specialist support, then ENGLISH, KISWAHILI or ANY, then a future YYYY-MM-DD HH:mm in East Africa Time. Review the total and reply YES. When simulated payments are enabled, PAY requests a hold. A clinician can confirm only after the hold is verified. Staff phone intake does not support this service.

URGENT interrupts a message draft and blocks PAY until a fresh request. The web urgent-help control replaces the form. These are explicit help routes and do not assess risk or monitor conversations. The configured Kenya emergency contacts follow the [National Police Service handbook](https://nationalpolice.go.ke/sites/default/files/2026-04/NPS%20Handbook_2025.pdf#page=22). Review Counselling__EmergencyGuidance with local clinical leadership before release.

In Development, leaving the provider link blank creates a local invitation. The simulator checks that the appointment is confirmed and provides no audio or video. Web users find the link in My visits. The messaging worker checks conversation ownership and confirmation before delivering a generic invitation. The assigned clinician can record a further evaluation or a medication evaluation referral. Referral recording does not contact a prescriber.

Set Counselling__FeeMinor in KES minor units and Counselling__SessionHost to the exact approved HTTPS host for provider-supplied links. The development price of KES 2,000 is synthetic. Production still requires approved clinical workflows, credential verification, private expiring meeting links from the approved service, secure messaging delivery and authorized payment infrastructure. No live services were used.

## Virtual doctor consultation pricing, 2026-12-12

Apply the DoctorConsultationPrices migration. An approved doctor can set fees on /clinician/offers. The current catalogue has one fixed one-hour doctor consultation and no admin pricing editor. The API stores KES minor units for each doctor and validates both enabled modes before saving. Virtual fees must be strictly below the home consultation fee before travel. A virtual-only doctor can leave the home fee blank. An invalid stored pair remains visible for correction and blocks new virtual requests.

The PWA uses POST /api/visits/quote for automatic matching, selected doctors, favorites and Book again. The booking transaction checks the current quote and fee revision before saving the agreed components. Automatic doctor requests bind to the quoted doctor. The local WhatsApp simulator accepts DOCTOR for home or VIRTUAL at the profession prompt. A changed price requires another YES.

Chrome and WhatsApp displayed KES 3,000 plus KES 500 travel for a KES 3,500 home total. Chrome required reconfirmation from KES 2,000 to KES 2,100. WhatsApp required reconfirmation from KES 2,100 to KES 2,200. SQL showed zero travel on both virtual requests and preserved the earlier web total. Chrome showed the new KES 2,200 quote from favorites and Book again. The simulator stopped at awaiting payment. No real transfers or messaging occurred.

The .NET build, frontend production build and lint passed. The full SQL rerun passed 12 of 12 with zero skips, including concurrent fee updates, invalid stored rates and the payment snapshot. Existing Identity dependency warnings remain open.

## Verified phone links (local development)

The VerifiedPhoneLinks migration adds optional contact fields, verification records and conversation ownership for text bookings. Apply the migrations using the README setup before running the updated API against an existing development database.

After configuring local SQL Server as described in the README, run `dotnet test mDaktari.slnx --filter FullyQualifiedName~VerifiedPhoneLinkTests`. The test uses synthetic messages and a simulated verification inbox. It checks that earlier guest visits stay separate, new SMS and WhatsApp bookings appear under the verified patient, and a different conversation cannot retrieve the booking. Unlinking invalidates a pending linked draft and preserves existing visits in the account.

### Browser and simulator verification, 2026-12-12

Used headless Chrome 158 with two isolated Playwright contexts, React through Vite, the Development API and the messaging worker. Applied migrations to local SQL Server database `MDaktariLinkQA1212`. Enabled simulated messaging and disabled payments. Registered synthetic patients through the API and seeded synthetic nurse availability in SQL for December 18 in Nairobi City. My visits previously omitted booking references. Added the reference to patient cards and verified the updated view.

| Scenario | Result | Evidence |
| --- | --- | --- |
| Sign in, request code, verify and reload | Pass | Chrome displayed the verified number after reload. Only code retrieval used the development inbox API. |
| SMS and WhatsApp requests | Pass | Sent YES through each simulator API. Chrome showed SMS `25bd4760-2041-467e-b2ca-55a02cdb1541` at 10:00 EAT and WhatsApp `aae1f03e-9bfa-4016-ae8e-5cd8b3cb6bd4` at 13:00 EAT. Both awaited clinician acceptance. SQL showed the same patient owner. |
| Replay | Pass | Repeated SMS YES with the same inbound ID through the simulator. The reference stayed unchanged and Chrome showed exactly two cards. |
| Second patient | Pass | Separate Chrome session showed empty history. Direct navigation used the visit API URLs because there is no individual React detail route. Authenticated HTTP checks returned 404 for both references versus 200 for the owner. |
| Separate conversation | Pass | Simulator API only. Another SMS thread with the same number received no booking for the SMS reference. |
| Unlink and reload | Pass | Chrome showed the linking form again and both original visits remained visible. |
| Revoked lookup | Pass | Simulator API only. The original SMS thread retrieved its linked booking before unlinking and received no booking afterward. |
| Guest booking | Pass | The same SMS thread submitted `f893237b-e855-4a3e-93c1-d49ed4fffd49` at 16:00 EAT. SQL confirmed a separate message owner. Chrome still showed only the original two cards. |

The .NET build, frontend production build and lint passed. The first SQL run passed 10 of 11 with a CREATE DATABASE timeout. The full rerun with `Command Timeout=120` in the local connection string passed 11 of 11 with zero skips. Identity 10.0.12 NU1902 warnings, live messaging, live payments and nationwide readiness remain separate follow-ups. Phone linking does not authorize staff to disclose details to a caller.

## Phase 1

The Development branch started with one commit and a README. The initial solution has an ASP.NET Core API, a worker project and a React TypeScript frontend. The API exposes a process health endpoint. At that checkpoint the worker was a scaffold. The React landing page introduces home visits and links to the SQL-backed county directory. County names and codes follow the First Schedule of the [Constitution of Kenya](https://kenyalaw.org/akn/ke/act/2010/constitution). Local visual tokens are provisional.

At the Phase 1 checkpoint, additional domain models, migrations, worker jobs and booking operations were still open. Accounts and reviewer authorization are covered in the Phase 2 checkpoint.

## Later marketplace phases

Road-distance matching, advanced visit operations, real messaging delivery, caller verification, offline support and operational readiness are outstanding. No partner sandbox or national launch readiness has been verified.

## External evidence required for live use

- WhatsApp and SMS require provisioned Kenyan-capable inbound numbers, approved providers, webhook credentials and successful inbound and delivery rehearsals.
- M-PESA, Airtel Money and cards each require a written partner agreement and verified booking-level custody, release, refund and reconciliation, plus sandbox credentials and callback verification.
- Nationwide readiness requires recorded evidence for all 47 counties, clinical and safety sign-off, insurance and credential verification, applicable Digital Health Agency and Kenyan privacy review, and written payment partner and counsel sign-offs.


## Local verification

- `dotnet build mDaktari.slnx --no-restore` passed with zero warnings and errors.
- `npm.cmd --prefix frontend run build` passed.
- `dotnet ef database update --project src/MDaktari.Api` with the local SQL Server connection created MDaktariLocal and applied InitialCoverage.
- HTTP smoke checks returned Healthy and 47 SQL-backed counties. The worker process started during the county endpoint check.
## Local Phase 1 checkpoint

- `dotnet build mDaktari.slnx` passed with zero warnings and errors.
- `dotnet test mDaktari.slnx --no-build --logger 'console;verbosity=detailed'` passed twice with the Windows-authenticated local SQL Server connection configured in the README. Each run migrated a different fresh database, verified the running application's connection, returned HTTP 200 with the exact 47 expected county codes, and logged database removal. A follow-up SQL query confirmed the absence of the disposable databases and the presence of MDaktariLocal.
- `npm.cmd --prefix frontend run build` and `npm.cmd --prefix frontend run lint` passed after the page title and favicon update.
- The worker started from the rebuilt solution and stayed running during a five-second smoke check.
- Playwright 1.65.2 drove headless Google Chrome 158.0.8127.108 against the Vite production preview and the API backed by migrated MDaktariLocal. Both 1440 x 900 desktop and 390 x 844 mobile viewport emulation returned HTTP 200 and rendered all 47 county names. Each row was readable and reachable by scrolling. Both viewports had no horizontal overflow, failed API requests or console errors. The directory has no search or filters.
- The local county-directory checkpoint is ready to close. The outstanding Phase 1 product features listed above remain open.

## Landing page review

- The landing page at / describes home visits, explains the planned visit workflow, and links to the county directory at /coverage. Booking, WhatsApp and SMS requests, and payments are labeled as planned. The design extends the existing provisional green palette.
- Frontend build and lint passed. Headless Google Chrome 158 passed at 1440 x 900 desktop and 390 x 844 mobile emulation. The main navigation and primary coverage link worked, and the directory rendered all 47 counties from the local SQL-backed API with no horizontal overflow or console errors.

## Phase 2 checkpoint

- Added ASP.NET Core Identity patient and clinician registration, sign-in, sign-out, role enforcement and a trusted local staff provisioning command. Staff review requires authenticator MFA or a one-time recovery code following the password challenge. All account and review mutations require an antiforgery token.
- Clinicians submit private applications and supporting text. Staff can request corrections, approve or reject after manual review. Decision history retains the reviewer account ID, timestamp and reason. Updates to approved identity or license details require re-review. Registry integrations, document uploads, verified email delivery, booking and matching are outside this local checkpoint.
- The Phase 1 county test passed before the changes and after applying the complete migration chain. The suite passed 2 of 2 SQL Server integration tests, including role separation, applicant isolation, password-only staff denial, authenticator MFA, recovery-code replay rejection, correction and approval, and loss of verified status after a license change. SQL Server confirmed that the disposable test databases were removed and MDaktariLocal remains intact.
- The backend solution build passed with zero warnings and errors. The React production build and lint passed. The AccountsAndClinicianReview migration also applied successfully to MDaktariLocal for review.
- Headless Google Chrome 158 at 1440 x 900 passed the synthetic workflow from clinician registration and submission through staff enrollment, MFA challenge, manual approval, applicant status refresh, and sign-out. The landing page and SQL-backed 47-county directory also passed. The frontend and API remained running on ports 5173 and 5080 for local review.

## Country-first coverage review

- The homepage links to country selection at /coverage. Kenya is the only listed market and /coverage/kenya shows the searchable directory of 47 API-backed counties. A separate service status explains that home visit requests are currently closed. The clinician application link opens registration with Clinician selected.
- The project has no suitable Kenyan home-visit image. The hero uses the existing care-types panel.
- Frontend build and lint passed. The existing 47-county integration test passed against a disposable SQL Server database. Chrome 158 passed at 1440 x 900 desktop and 390 x 844 mobile emulation, including search matches, empty results, clearing search, direct navigation, refresh, back navigation and clinician registration entry. The homepage was opened in the default browser and both local servers were left running.

## Profile and web visit requests

- Patient and clinician registration requires Kenya and a county. Existing accounts keep their credentials and receive a default-location prompt. Clinician verification uses the profile county as a starting value, and booking service counties and one-hour openings are maintained separately.
- Patient web requests support self or caregiver intake, a visit location override and East Africa Time. Automatic and named matching share the same approved profession, county service and availability rules. County names do not imply a distance estimate. Map pins and routing are outside this local iteration.
- Visit states include awaiting a clinician, confirmed, cancelled and no match. Exact address and recipient details are excluded from offers and shared with the assigned clinician after confirmation. SQL Server serializes booking writes and rejects double assignment and overlapping clinician visits. Request and acceptance retries are covered.
- The solution build passed with zero warnings and errors. Frontend build and lint passed. All four SQL Server integration tests passed, covering the county catalogue, Phase 2 MFA and review, bookings, and upgrade from the prior schema with an existing patient. ProfilesAndVisits applied to MDaktariLocal, and SQL Server showed zero disposable integration databases remaining.
- Headless Chrome 158 at 1440 x 900 desktop and 390 x 844 mobile emulation passed homepage and cross-route fragment clicks and the direct fragment URL. Both viewports passed synthetic patient and clinician registration, staff approval, clinician availability, automatic and named nurse requests, privacy before acceptance, patient confirmation, caregiver intake, county override, no-match handling, and profile updates.

## Visit time zones

- Booking and availability send local wall-clock times to the API. The API resolves Africa/Nairobi from the validated Kenya service area, converts the time to UTC and persists the IANA zone alongside the timestamp. Offers and confirmations format the stored instant using its zone.
- The VisitTimeZones migration preserved existing UTC times and tagged prior Kenya visits and availability with Africa/Nairobi. Backend build, frontend build and lint, and all four SQL Server integration tests passed.
- Chrome set to America/Chicago verified that a 10:00 a.m. Kenya request corresponds to 07:00 UTC and displays as 10:00 a.m. East Africa Time in clinician offers and both confirmations. The workflow passed at 1440 x 900 desktop and 390 x 844 mobile emulation.

## Visit completion and staff review

- The patient or caregiver who booked and the assigned clinician confirm independently at or after the scheduled start. This booking model stores only an appointment start. Both confirmations are required to complete the visit.
- Either party can report a no-show or problem after the scheduled time. Staff with MFA can cancel the visit or close the case and resume participant confirmation. Staff reasons are private. Reports, confirmation timestamps and acting accounts are retained, with timeline events recorded in UTC.
- Completion and dispute writes use the existing SQL Server booking transaction lock. An open case pauses completion, including when a report follows both confirmations. Staff decisions never substitute for a participant confirmation. This iteration performs no payment or payout.
- Backend and frontend builds, frontend lint, and all five SQL Server integration tests passed. Tests covered both confirmation orders, duplicate confirmation and report submissions, concurrent confirmations, a completion/dispute race, early and cancelled actions, unrelated clinicians, MFA, and private staff notes. The migration passed on disposable fresh databases and on MDaktariLocal, where the existing row count, start times and IANA zones were preserved.
- Chrome 158 verified two synthetic bookings through registration, staff approval, publishing availability, booking and acceptance. For the completion and reporting steps, only those two confirmed demo appointments were moved to elapsed times in local SQL. The first reached Completed after both accounts confirmed. The second paused completion and was cancelled through the MFA-protected staff queue after a no-show report. Both accounts displayed the outcome and staff notes stayed private. The frontend and API remained running.

## Payments iteration prerequisites

- Snapshot the agreed total visit price, mDaktari commission, clinician payout, ISO currency, and processing-fee responsibility for each booking. Use exact minor-unit amounts. Keep the agreed snapshot when rates change, and use separate ledger entries for any adjustments. A full refund must leave zero net mDaktari commission.
- Select an authorized partner and confirm booking-level custody, explicit release to both recipients, signed callbacks, transaction queries, and refunds to the original payer for each enabled method. Verify the partner's sandbox supports those operations before implementing its escrow adapter. KEPAS Pay documents M-PESA escrow and a fee wallet, but its public API playground points to live rails and does not establish a sandbox for mDaktari.
- Release eligibility requires a verified hold for the booking and exact amount and currency, separate patient-side and clinician confirmations, and no open dispute. Verify these rules with sandbox funds, including a dispute raised around release, successful settlement, a full refund with zero net commission, and duplicate callbacks that produce one ledger effect.
- This checkout has no selected partner or documented sandbox configuration. A live escrow adapter and partner sandbox verification remain pending.

## Simulated booking payments

- Saved the verified booking baseline as local commit `697b114` on Development. The payment iteration remains in the local working tree for review.
- Development can opt into a server-calculated KES quote and simulated holds, split settlement and full refunds. Booking and payment states are separate. The server snapshots total, commission, clinician payout, currency and fee allocation. Provisional prices and the half-up commission rounding rule are documented in the README.
- The patient sees the total before agreeing and can place the hold from My visits. The clinician sees the stored payout before accepting. Staff with MFA review payment state and explicitly release or refund funds. Release eligibility is rechecked under the SQL booking lock shared with visit confirmations and disputes.
- The simulator returns an in-process receipt for the booking reference, amount and currency. The receipt, payment state and ledger entries commit together. Duplicate and concurrent requests reconcile the stored receipt and record each effect once. A settled full refund adds reversal entries for the original payout and commission. The simulator uses zero processing fees.
- `dotnet build mDaktari.slnx --no-restore` passed with zero warnings and errors. Frontend production build and ESLint passed. All six SQL Server integration tests passed on freshly migrated disposable databases. Payment coverage includes the split, a one-confirmation block, an open-dispute block after both confirmations, full refunds with zero net commission, concurrent and repeated operations with one effect, staff MFA, and an existing quote surviving a commission setting change. `BookingPayments` also applied to MDaktariLocal. A follow-up SQL query found zero disposable integration databases remaining.

- Chrome verified the live local UI through account and MFA setup, clinician approval, a KES 2,500 nurse quote, the simulated hold, a KES 2,125 payout preview before acceptance, no release after one confirmation, and settlement after both confirmations. Booking `f865d410-32c8-4ade-8c51-2dc8b6f9ab3d` remains available in the local staff payment review. The frontend and API were left running on ports 5173 and 5080.
- Partner sandbox gates remain open for M-PESA, Airtel Money and cards. For each enabled rail, obtain the partner agreement for booking-level custody and split release, sandbox credentials and webhook verification keys, and evidence for verified holds, signed callback delivery and replay, ambiguous-result transaction queries, settlement, and full refunds to the original payer. A real adapter will need separate reconciliation across application and provider transactions.

## Durable simulated payment worker

- The previous simulator was checkpointed locally as `b89ea27`. Hold, release and refund now return HTTP 202 on enqueue. The worker uses a SQL lease and a stable operation ID as the provider idempotency key. Provider receipt commit and application finalization are separate transactions. The existing visit lock serializes release eligibility checks with disputes, and the ledger and active-operation constraints protect against concurrent effects.
- `dotnet test mDaktari.slnx --logger 'console;verbosity=minimal'` passed all seven tests against local SQL Server. The restart test waited for the worker's receipt-committed marker and observed a persisted release receipt with the payment still held and only the hold in the ledger. It killed the worker, opened a dispute after dispatch, and started two competing workers. The original operation succeeded on attempt two. The final ledger recorded one KES 2,125 clinician payout and one KES 375 commission entry for the KES 2,500 quote, with one release receipt. Duplicate receipt reconciliation added no entries, including when two callbacks finalized a refund while its worker was still processing. A full refund reversed both split entries and left zero net commission.
- The same test verified a release waiting in SQL before dispatch, an expired lease reclaimed while the old worker was still paused, and a dispute opened before dispatch keeping the payment held without a provider release receipt. The migration test applied `BookingPayments`, seeded an already-settled visit, and applied `DurablePaymentOperations` without altering the historic quote, receipts or ledger. Fresh disposable databases also applied the full migration chain.
- `dotnet build mDaktari.slnx`, `npm.cmd --prefix frontend run build`, and `npm.cmd --prefix frontend run lint` passed. .NET restore reported NU1902 warnings for the worker's transitive Identity 10.0.12 packages. The simulator still uses the local SQL provider store, and the MFA reconciliation action reads that store. This exercise used no real webhook, partner sandbox, or live payment calls.
- Reproduce the process-kill proof with `dotnet test mDaktari.slnx --filter FullyQualifiedName~Durable_payment_recovers_after_worker_termination_and_records_each_effect_once` after setting the local SQL Server connection from the README.
- The durable migration also applied to MDaktariLocal and preserved the earlier settled browser demo. The API health check returned Healthy, the React staff route returned HTTP 200, and the Development worker startup log confirmed payment polling. A follow-up SQL query found zero disposable integration databases remaining.

## Local WhatsApp and SMS booking

- The durable simulator checkpoint is `2c1ebd3`. A restart rerun exposed that an exact attempt-count assertion was sensitive to lease timing. The test now checks that the lease was reclaimed and still requires one provider release receipt, one clinician payout, one commission entry, and zero net commission after refund.
- SMS and WhatsApp use the web booking path for county validation, time zone, matching, availability, quote, hold and clinician acceptance. Conversation progress, booking source, inbound IDs and reply delivery persist in SQL. The simulator uses a channel-specific synthetic conversation ID, so senders have no web credentials and cannot claim another conversation's bookings. Outbound templates omit names, exact addresses and health details. Status is available on demand with `STATUS`.
- `dotnet build mDaktari.slnx`, `dotnet test mDaktari.slnx --no-build --logger 'console;verbosity=minimal'`, `npm.cmd --prefix frontend run build`, and `npm.cmd --prefix frontend run lint` passed. The test suite passed 8 of 8. The channel test used a real API and worker processes on disposable SQL Server. It verified an SMS nurse request through simulated hold and clinician acceptance, a WhatsApp caregiver request through no match, conversation isolation, an outbound reply queued while the worker was stopped, and duplicate final replies producing one booking. The durable payment tests also ran. The .NET build retains the Identity 10.0.12 NU1902 warnings.
- On the running local stack, the SMS nurse demo `32a98df1-952d-48ec-a375-095b1c08e15e` returned Awaiting payment, Request received and Clinician confirmed. The WhatsApp doctor demo `0adda741-7251-4ff0-bbf1-01c4e35de660` returned No match. The React app, API and worker were left running.
- `dotnet ef database update --project src/MDaktari.Api --no-build` applied `20261211065007_BookingMessages` to MDaktariLocal and assigned `Web` as the source for earlier bookings. The simulator remains opt-in, Development-only and loopback-only. Messaging sandbox access still needs a provisioned WhatsApp test sender and SMS test number, credentials, provider-specific webhook authentication, and successful outbound delivery evidence.

### Payment partner sandbox gates

- **Kenya Escrow Business.** The API documents test-only keys, simulated payment, authenticated lookup, create idempotency, and signed dashboard webhooks. Its documented release action is a buyer-link action, its create API names one seller, and its example charges the escrow fee on top of the seller amount. Obtain an authorized test key and dashboard signing secret, then obtain partner confirmation of merchant-controlled release, disabling any automatic release, a verified separate commission destination, fee allocation that preserves the fixed KES fixture, and full refunds before and after settlement to the original payer. Confirm how to locate a transaction after a response is lost and prove the two settlement amounts in test mode, which skips B2C. [Official API documentation](https://kenyaescrow.com/developers/docs)
- **KEPAS Pay.** The public playground uses production. Escrow docs show STK funding, merchant release to a payee wallet plus a fee wallet, payer-wallet refund, escrow lookup and an optional auto-release timer. Obtain a distinct sandbox URL and keys approved for test-only STK and wallets, a signed webhook secret, and test wallet IDs for payer, clinician and commission. Confirm that the fee wallet can represent the saved KES 375 commission with processing fees allocated separately, how to find a transaction after a lost response, and whether a post-settlement refund can reverse both destinations and return the whole amount to the original M-Pesa payer. [Escrow API](https://pay.kepas.co.ke/docs/api/escrows) · [Webhook overview](https://pay.kepas.co.ke/docs/webhooks/overview) · [API playground](https://pay.kepas.co.ke/docs/api/playground)
- No approved partner or sandbox credentials were identified in the local configuration. The simulator remains the only payment adapter. Partner settlement, real callback delivery, and provider-backed refunds remain unverified. Live messaging and payments remain disabled.

## Staff-assisted phone booking

- The messaging checkpoint is `3e30df1`. The focused SMS and WhatsApp SQL Server test passed again before the checkpoint. The separate county sorting change remains outside that commit.
- Staff role and authenticator MFA protect the intake form, quote, submit, refresh and hold routes. The shared booking service resolves the visit time zone, validates county and matching, and calculates the saved quote. The phone intake records the callback number, agreement, creating staff user and UTC time. The booking source is `Phone`, and the caller has no Identity account or phone-based linkage.
- The durable worker verifies the hold and unlocks clinician acceptance. Staff submission and hold requests do not count as patient confirmation. The project has no approved caller-verification policy. Follow-up disclosure and phone-based patient completion remain out of scope until that policy exists.
- `dotnet build mDaktari.slnx`, `dotnet test mDaktari.slnx --no-build --logger 'console;verbosity=minimal'`, `npm.cmd --prefix frontend run build`, and `npm.cmd --prefix frontend run lint` passed. The suite passed 9 of 9, with the new test covering MFA, invalid county, missing agreement, stale price, concurrent submit, caller isolation from existing accounts, source, audit and worker-verified hold. The migration also applied to MDaktariLocal with `dotnet ef database update --project src/MDaktari.Api --no-build`. The worker build still reports the Identity 10.0.12 NU1902 warnings.
- No approved messaging test sender, SMS test number, webhook credentials, or approved M-Pesa sandbox configuration was found in the local settings, user-secret key inventory or environment variable inventory. The provider capability gaps above are still open. Live messaging and payments remain disabled.
- Chrome verified the full synthetic nurse flow through MFA, KES 2,500 readback and agreement, a verified hold, KES 2,125 clinician payout preview, and clinician acceptance. SQL Server returned Confirmed, Held, recorded agreement, and a null PatientId for booking 2145746d-a626-497d-b67a-57fceb4593bb. The React app, API and worker were left running.
