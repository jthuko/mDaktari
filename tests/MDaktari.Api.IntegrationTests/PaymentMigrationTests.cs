using MDaktari.Api.Visits;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MDaktari.Api.IntegrationTests;

public sealed partial class CountyDirectoryTests
{
    [Fact]
    public Task Durable_migration_preserves_a_preexisting_settlement()
    {
        var booking = Guid.NewGuid();
        var request = Guid.NewGuid();
        const string patient = "legacy-payment-patient";
        var start = DateTimeOffset.UtcNow.AddDays(-1);
        return WithFreshDatabaseAsync(async factory =>
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MDaktari.Api.Coverage.CoverageContext>();
            var payment = await db.Set<VisitPayment>().AsNoTracking().SingleAsync(row => row.VisitId == booking);
            Assert.Equal("Settled", payment.State);
            Assert.Equal(37_500, payment.Quote.CommissionMinor);
            Assert.Null(payment.PendingOperationId);
            Assert.Equal(3, await db.Set<PaymentLedgerEntry>().CountAsync(row => row.VisitId == booking));
            Assert.Equal(2, await db.Set<SimulatedReceipt>().CountAsync(row => row.VisitId == booking));
            Assert.Empty(await db.Set<PaymentOperation>().ToListAsync());
            Assert.Empty(await db.Set<ProviderPaymentReceipt>().ToListAsync());
        }, async db =>
        {
            await db.GetService<IMigrator>().MigrateAsync("20261211013511_BookingPayments");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO AspNetUsers (Id, EmailConfirmed, PhoneNumberConfirmed, TwoFactorEnabled, LockoutEnabled, AccessFailedCount)
                VALUES ({patient}, 0, 0, 0, 0, 0);
                INSERT INTO Visits (Id, RequestKey, PatientId, CountryCode, CountyCode, Profession, Town, Address,
                    ForSomeoneElse, StartsAt, TimeZoneId, Status, PatientConfirmedAt, ClinicianConfirmedAt)
                VALUES ({booking}, {request}, {patient}, 'KE', 47, 'Nurse', 'Synthetic', 'Synthetic', 0,
                    {start}, 'Africa/Nairobi', 'Completed', {start}, {start});
                INSERT INTO VisitPayment (VisitId, Quote_TotalMinor, Quote_CommissionMinor, Quote_ClinicianMinor,
                    Quote_Currency, Quote_ProcessingFeePayer, Quote_ProcessingFeeMinor, State)
                VALUES ({booking}, 250000, 37500, 212500, 'KES', 'MDaktari', 0, 'Settled');
                INSERT INTO SimulatedReceipt (VisitId, Operation, AmountMinor, Currency, ActorId, ReceivedAt)
                VALUES ({booking}, 'Hold', 250000, 'KES', {patient}, {start}),
                    ({booking}, 'Release', 250000, 'KES', {patient}, {start});
                INSERT INTO PaymentLedgerEntry (VisitId, Kind, AmountMinor, Currency, RecordedAt)
                VALUES ({booking}, 'Hold', 250000, 'KES', {start}),
                    ({booking}, 'ClinicianPayout', 212500, 'KES', {start}),
                    ({booking}, 'Commission', 37500, 'KES', {start});
                """);
        });
    }
}
