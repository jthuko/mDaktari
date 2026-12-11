# mDaktari

mDaktari is a Kenyan marketplace for scheduled home visits. The repository currently contains the initial application projects.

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
- This local iteration matches on approved profession, service county, and active openings. It does not collect map pins or calculate distance. Payments, messaging and phone bookings remain planned. Use synthetic addresses and recipients for local review.

Run `dotnet test mDaktari.slnx` with the SQL Server connection configured above. The suite migrates fresh disposable databases, checks upgrade behavior from the previous schema, and exercises role boundaries, record privacy, assignment retries and overlapping acceptance.
