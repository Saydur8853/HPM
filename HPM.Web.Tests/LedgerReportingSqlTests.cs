using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Security;
using HPM.Web.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace HPM.Web.Tests;

public sealed class LedgerReportingSqlTests
{
    [GatewaySqlFact]
    public async Task Dashboard_collections_and_dues_load_posted_figures_on_legacy_sql_server()
    {
        var connection = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("HPM_GATEWAY_TEST_SERVER"))
        {
            InitialCatalog = "HpmLedger_" + Guid.NewGuid().ToString("N") + "_AutomatedTests"
        };
        var options = new DbContextOptionsBuilder<HpmDbContext>().UseSqlServer(connection.ConnectionString).Options;
        var factory = new Factory(options);
        await using var db = factory.CreateDbContext();
        try
        {
            await db.Database.MigrateAsync();
            await db.Database.ExecuteSqlRawAsync("ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = 110;");
            var cash = await AccountAsync(AccountCodes.Cash);
            await AccountAsync(AccountCodes.Bank);
            await AccountAsync(AccountCodes.Mfs);
            var receivable = await AccountAsync(AccountCodes.PatientReceivable);
            var income = await AccountAsync(AccountCodes.DiagnosticIncome);
            var cashier = new AppUser { UserName = "fixture.cashier", DisplayName = "Fixture Cashier" };
            db.Users.Add(cashier);
            await db.SaveChangesAsync();

            var day = new DateTime(2026, 12, 12);
            db.AccountVouchers.Add(new()
            {
                VoucherNo = "FIXTURE-001",
                VoucherType = "Receipt",
                VoucherDate = day,
                TransDate = day,
                Status = "Approved",
                IsPosted = true,
                EnteredBy = cashier.Id,
                Reference = "DIAGNOSTIC:1",
                Lines =
                [
                    new() { AccountID = cash.ID, Debit = 500m },
                    new() { AccountID = receivable.ID, Debit = 100m },
                    new() { AccountID = income.ID, Credit = 600m }
                ]
            });
            await db.SaveChangesAsync();

            var ledger = new LedgerReportingService(factory);
            var collections = await ledger.CollectionsAsync(day, day.AddDays(1));
            var dues = await ledger.NewDuesAsync(day, day.AddDays(1));

            Assert.Equal(500m, collections.Total.Net);
            Assert.Equal("Fixture Cashier", collections.CashierNames[cashier.Id]);
            Assert.Equal(100m, dues.NewDues);
        }
        finally { await db.Database.EnsureDeletedAsync(); }

        async Task<AccountHead> AccountAsync(string code)
        {
            var account = await db.AccountHeads.SingleOrDefaultAsync(x => x.Code == code);
            if (account is not null) return account;
            account = new AccountHead { Code = code, Name = code };
            db.AccountHeads.Add(account);
            await db.SaveChangesAsync();
            return account;
        }
    }

    private sealed class Factory(DbContextOptions<HpmDbContext> options) : IDbContextFactory<HpmDbContext>
    {
        public HpmDbContext CreateDbContext() => new(options);
    }
}
