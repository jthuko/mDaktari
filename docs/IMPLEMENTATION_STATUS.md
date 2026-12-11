# Implementation status

## Phase 1

The Development branch started with one commit and a README. The initial solution has an ASP.NET Core API, a worker project and a React TypeScript frontend. The API exposes a process health endpoint. At that checkpoint the worker was a scaffold. The React landing page introduces home visits and links to the SQL-backed county directory. County names and codes follow the First Schedule of the [Constitution of Kenya](https://kenyalaw.org/akn/ke/act/2010/constitution). Local visual tokens are provisional.

At the Phase 1 checkpoint, additional domain models, migrations, worker jobs and booking operations were still open. Accounts and reviewer authorization are covered in the Phase 2 checkpoint.

## Later marketplace phases

Road-distance matching, advanced visit operations, messaging and assisted booking, offline support and operational readiness are outstanding. No partner sandbox or national launch readiness has been verified.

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
