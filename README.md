# mDaktari

mDaktari is a Kenyan marketplace for scheduled home visits. The local application supports web booking, visit completion, staff review, and optional simulated payments.

## Local setup

Use .NET SDK 10.0.401, Node.js 22.23.5, and npm 10 or newer. Run these commands from the repository root.

```powershell
dotnet build mDaktari.slnx
npm.cmd --prefix frontend ci
npm.cmd --prefix frontend run build
```

Use a local SQL Server instance with Windows authentication. Set this development connection in the terminal used for migrations and in the API terminal.

```powershell
$env:ConnectionStrings__MDaktari = 'Server=localhost;Database=MDaktariLocal;Integrated Security=True;TrustServerCertificate=True'
dotnet tool restore
dotnet ef database update --project src/MDaktari.Api
```

The initial migration seeds the 47 counties. Use a dedicated local database. Set production connection values through the environment's secret store.

Run each process in its own terminal.

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet run --project src/MDaktari.Api --no-launch-profile --urls http://localhost:5080
dotnet run --project src/MDaktari.Worker
npm.cmd --prefix frontend run dev
```

The API health endpoint is at http://localhost:5080/health. The frontend terminal prints its local URL. See the [implementation status](docs/IMPLEMENTATION_STATUS.md) for verification and outstanding work.


## SQL Server integration test

From the repository root, point the application's connection setting at your local SQL Server instance. The login needs permission to create and drop its own databases.

```powershell
$env:ConnectionStrings__MDaktari = 'Server=localhost;Database=MDaktariLocal;Integrated Security=True;TrustServerCertificate=True'
dotnet test mDaktari.slnx --logger 'console;verbosity=detailed'
```

The test uses the server and authentication from the connection string. It creates its own GUID-named database, applies the checked-in migrations, starts the real API on a loopback port, and compares the county codes returned over HTTP against an independent fixture. It drops the database it created even if an assertion fails. The database named in the connection setting is left intact. Run the command a second time to exercise a new database.

## Local accounts and clinician review

Run the migrations in Local setup before registering or provisioning accounts. Local accounts use email and password because this checkout has no separate product scope defining an account identifier. Public registration creates patient or clinician accounts. Email delivery and ownership confirmation are outside this local iteration.

- Register at http://localhost:5173/register or sign in at http://localhost:5173/sign-in.
- Clinicians submit and edit their own application at http://localhost:5173/clinician/application.
- Staff enroll at http://localhost:5173/staff/mfa and use http://localhost:5173/staff/reviews after an MFA sign-in.

To create a local staff account, run the following in a trusted PowerShell terminal with the local database connection configured. Use a unique address and a password of at least 12 characters, including uppercase and lowercase letters, a number, and a symbol.

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:MDaktariStaff__Email = Read-Host 'New local staff email'
$secret = Read-Host 'New local staff password' -AsSecureString
try {
    $env:MDaktariStaff__Password = [System.Net.NetworkCredential]::new('', $secret).Password
    dotnet run --project src/MDaktari.Api --no-launch-profile -- --provision-staff=true
} finally {
    Remove-Item Env:MDaktariStaff__Password,Env:MDaktariStaff__Email -ErrorAction SilentlyContinue
    $secret.Dispose()
}
```

The command creates a new staff account and exits. It does not elevate an existing account. Run it before starting the API if the API process locks build outputs. For the local HTTP API, run with ASPNETCORE_ENVIRONMENT set to Development. Sign in as staff, enter the setup key in a time-based authenticator app, confirm the current code, and save the one-time recovery codes. Sign in again and complete the authenticator challenge to open the review queue.

Clinicians provide their legal name, profession, licensing regulator and number, county, and optional supporting text. Reviewers verify manually and record a reason for each decision. Corrections can be resubmitted. Changes to approved identity or license details return the application to review. This iteration stores supporting text and does not accept document uploads.

The solution test command above also exercises patient and clinician role boundaries, staff MFA, one-time recovery, private records, corrections, approval, and re-review against a disposable SQL Server database.

## Local home-visit requests

- [Sign up](http://localhost:5173/register), choose Kenya and a county, and then sign in. Use [Account](http://localhost:5173/account) to update your display name and default location. Existing accounts keep their credentials and can add their location.
- Clinicians submit an application. After staff approval, use [Clinician offers](http://localhost:5173/clinician/offers) to publish a one-hour opening for a service county. Service counties are independent of the clinician account location.
- Patients use [Request a home visit](http://localhost:5173/visits/request). Enter the same Kenya-local appointment start as the clinician opening, choose a profession, and request a match or select one of the eligible clinicians. [My visits](http://localhost:5173/visits) shows the result. Use Refresh visits after the clinician accepts or declines.
- This local iteration matches on approved profession, service county, and active openings. It does not collect map pins or calculate distance. SMS and WhatsApp booking can be exercised with the local simulators below. Staff can record a phone booking through the MFA-protected workflow below. Use synthetic addresses and recipients for local review.

Run `dotnet test mDaktari.slnx` with the SQL Server connection configured above. The suite migrates fresh disposable databases, checks upgrade behavior from the previous schema, and exercises role boundaries, record privacy, assignment retries and overlapping acceptance.

## Local simulated payments

Apply the migrations and start the frontend as described above. Enable the simulator in the **API** terminal before starting or restarting it.

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:SimulatedPayments__Enabled = 'true'
dotnet run --project src/MDaktari.Api --no-launch-profile --urls http://localhost:5080
```

In a separate terminal, set the same SQL Server connection string and run the worker.

```powershell
$env:DOTNET_ENVIRONMENT = 'Development'
$env:SimulatedPayments__Enabled = 'true'
dotnet run --project src/MDaktari.Worker --no-launch-profile
```

The API and worker both require the Development environment and the simulator opt-in. Production has no payment pricing or provider. The provisional development prices are KES 5,000 for a doctor, KES 2,500 for a nurse, and KES 3,500 for a physiotherapist. The server calculates the 15% commission in integer KES minor units, rounding to the nearest minor unit with ties rounded up. The clinician receives the rest. The quote records mDaktari as the processing-fee payer and the simulator charges zero processing fees. Configuration changes apply to new quotes. Booked amounts remain fixed.

1. Sign in with separate synthetic patient, approved clinician, and MFA staff accounts. In [Clinician offers](http://localhost:5173/clinician/offers), publish a future opening in East Africa Time.
2. In [Request a home visit](http://localhost:5173/visits/request), select the same profession, county and appointment time. Continue to see the total and choose **Agree to total and request visit**. In [My visits](http://localhost:5173/visits) choose **Place simulated hold**. The request is queued. Refresh after the worker verifies it to see **Funds held**.
3. Refresh Clinician offers. The clinician sees their **Expected payout** before choosing **Accept offer**.
4. At or after the scheduled time, refresh both views and confirm the visit from each account. Use a nearby future minute for a quick demo.
5. In [Simulated payment review](http://localhost:5173/staff/payments), staff can see the hold status and split amounts. Choose **Release simulated funds** after both confirmations and when any dispute has been resolved. Refresh the staff view to see the operation transition from **Queued** or **Processing** to **Succeeded**. Refresh My visits to see **Settled**.
6. To exercise blocked release, check the staff page after just one confirmation or report a problem before releasing. The hold stays in place. Staff can choose **Issue full simulated refund** on a held or settled payment, and the ledger retains any original split with separate reversals when applicable.

The API queues each authorized operation with its booking quote and returns HTTP 202. The worker claims it for 30 seconds by default. The simulator stores its receipt in a separate SQL transaction keyed by operation ID. The worker checks that receipt before attempting dispatch, then atomically saves the verified payment state and ledger effects. Automatic retries are bounded and back off. Staff can check a stored receipt from payment review when an operation is awaiting reconciliation or needs review. An unresolved operation keeps conflicting actions disabled.

### Reproduce the worker restart test

From the repository root with the local SQL Server connection configured, run:

```powershell
dotnet test mDaktari.slnx --filter FullyQualifiedName~Durable_payment_recovers_after_worker_termination_and_records_each_effect_once
```

The test creates a disposable database, queues a release, and starts a worker with a five-second lease and a pause immediately after the provider receipt commits. It waits for `SIMULATOR_RELEASE_RECEIPT_COMMITTED`, checks that only the hold is in the ledger, kills the worker process, and starts two workers against the same database. It checks that the reclaimed operation succeeds with one release receipt, one clinician payout and one commission entry. The same test exercises duplicate reconciliation, pre-dispatch dispute blocking and a full refund.

For a manual rehearsal on a disposable simulator database, keep only one test worker running. Set `SimulatedPayments__PauseAfterReleaseReceipt=true` and `SimulatedPayments__LeaseSeconds=5` before starting it. Queue a fully confirmed visit's release in staff payment review, terminate that worker after it prints the receipt marker, remove the pause setting, and restart against the same database. Refresh payment review after the lease expires. The same release should show **Succeeded** and the payment **Settled**.
A real partner still requires sandbox credentials, a verified custody and release contract, signed callbacks, transaction queries, and evidence of settlement and full refunds on each enabled payment rail. See the [implementation status](docs/IMPLEMENTATION_STATUS.md).

## Staff-assisted phone booking

1. Sign in as staff and complete the authenticator challenge. Open [Assist a caller](http://localhost:5173/staff/phone-bookings) from the clinician review queue.
2. Enter a synthetic callback number and the visit details. For a nurse demo, have an approved nurse publish a matching opening at [Clinician offers](http://localhost:5173/clinician/offers). Use the same county and East Africa Time.
3. Choose **Review with caller**, read back the details and quoted total, record the caller's agreement, and submit. Read back the booking reference and immediate status.
4. With the payment simulator enabled in both the API and worker, choose **Request simulated hold**. Use **Refresh status** until the worker verifies the hold and the status becomes **Awaiting a clinician**. Have the clinician accept and refresh again to see **Clinician confirmed**.

The phone request has no caller web account. The callback number is stored with the staff intake audit, with the staff user, time and agreement. A booking reference identifies a record. The project has no approved caller-verification policy, so follow-up disclosure and phone-based patient confirmation are outside this workflow. Staff booking and hold actions do not confirm the visit for the patient.

```powershell
dotnet test mDaktari.slnx --filter FullyQualifiedName~Staff_phone_booking_requires_mfa_and_a_verified_hold_without_creating_an_account
```

## Local SMS and WhatsApp booking

Set `SimulatedMessaging__Enabled=true` in both the Development API and Development worker terminals before starting them. Use the same SQL Server connection in both. Apply the migrations first. Enable `SimulatedPayments__Enabled=true` in both terminals to try the hold gate and `PAY`.

The simulator accepts loopback CLI requests and uses a randomly generated conversation ID instead of a real phone number. Treat the ID as a secret for the synthetic conversation. Each worker-delivered reply becomes visible in that conversation's inbox. Real WhatsApp and SMS delivery require a provisioned provider and verified inbound authentication.

```powershell
function Send-BookingMessage {
    param(
        [string] $Inbox,
        [string] $Text,
        [guid] $MessageId = [guid]::NewGuid()
    )
    $body = @{ messageId = $MessageId; text = $Text } | ConvertTo-Json
    Invoke-RestMethod -Method Post -Uri $Inbox -ContentType 'application/json' -Body $body | Out-Null
    for ($attempt = 0; $attempt -lt 40; $attempt++) {
        $reply = (Invoke-RestMethod -Uri $Inbox) | Where-Object inboundId -eq ([string] $MessageId)
        if ($reply) { return $reply.text }
        Start-Sleep -Milliseconds 500
    }
    throw 'Reply is still queued. Check the worker and read the inbox again.'
}

$sms = "http://localhost:5080/api/dev/messages/sms/$([guid]::NewGuid())"
$whatsapp = "http://localhost:5080/api/dev/messages/whatsapp/$([guid]::NewGuid())"
Send-BookingMessage $sms BOOK
Send-BookingMessage $whatsapp BOOK
```

- For SMS, have a verified nurse publish a future opening in Nairobi City at [Clinician offers](http://localhost:5173/clinician/offers). Send `KENYA`, `Nairobi City`, `NURSE`, `SELF`, a synthetic town, a synthetic address and the opening time as `YYYY-MM-DD HH:mm` in East Africa Time. Review the summary and send `YES`. If required, send `PAY` and check `STATUS` after the worker verifies the simulated hold. Have the clinician accept the offer, then send `STATUS` again.
- For WhatsApp, follow the same prompts with `DOCTOR` and a time without a matching doctor. Confirm to get a booking reference and the no-match status. The `OTHER` flow asks for caregiver authority and the recipient's name.
- To retry delivery, keep the original `MessageId`. Use `Invoke-RestMethod -Uri $sms` or its WhatsApp equivalent to read delivered replies after a worker restart. `STATUS <booking-reference>` only looks up bookings in that conversation.

Run the two-channel and restart test against a disposable SQL database.

```powershell
dotnet test mDaktari.slnx --filter FullyQualifiedName~Sms_and_WhatsApp_book_through_the_shared_service_and_recover_queued_replies
```
