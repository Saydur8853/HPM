using System.Net;
using System.Net.Http.Json;
using System.Threading.RateLimiting;
using Hpm.LabIntegration;
using HPM.Web.Data;
using HPM.Web.Data.Entities;
using HPM.Web.Security;
using HPM.Web.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HPM.Web.Tests;

public sealed class GatewaySqlFactAttribute : FactAttribute
{
    public GatewaySqlFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("HPM_GATEWAY_TEST_SERVER")))
            Skip = "Set HPM_GATEWAY_TEST_SERVER to a SQL Server connection string. A unique disposable database is created; installed HPM data is never used.";
    }
}

public sealed class LabGatewaySqlTests
{
    [GatewaySqlFact]
    public async Task Rest_delivery_migrations_matching_and_audit_rollback_work_on_real_sql_server()
    {
        var connection = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("HPM_GATEWAY_TEST_SERVER"))
        {
            InitialCatalog = "HpmGateway_" + Guid.NewGuid().ToString("N") + "_AutomatedTests"
        };
        var options = new DbContextOptionsBuilder<HpmDbContext>().UseSqlServer(connection.ConnectionString,
            sql => sql.EnableRetryOnFailure(3, TimeSpan.FromSeconds(1), null)).Options;
        var factory = new Factory(options);
        await using var setup = factory.CreateDbContext();
        try
        {
            await setup.Database.MigrateAsync();
            await LegacySchema.EnsureAsync(setup);
            var gateway = Guid.NewGuid(); var token = new string('A', 64);
            // Seed the existing catalogue through its legacy columns. Fresh-database bootstrap has
            // unrelated pre-existing Service discount-column drift; this test isolates gateway schema/workflows.
            await setup.Database.ExecuteSqlRawAsync("INSERT INTO [Service] ([Name], [Diagnostic_Type]) VALUES (N'CBC gateway fixture', N'Pathology')");
            var test = new Service { ID = await setup.Services.Where(x => x.Name == "CBC gateway fixture").Select(x => x.ID).SingleAsync() };
            var parameter = new LabTestParameter { ServiceID = test.ID, ParameterName = "Haemoglobin", Unit = "g/dL" };
            var bill = new CashMemoDInvestigation { PatientName = "Integration Test", PatientID = "TEST0000001", Items = [new() { TestID = test.ID, Quantity = 1 }] };
            setup.LabGatewayClients.Add(new() { ID = gateway, Name = "Test PC", TokenHash = LabGatewayService.HashToken(token) });
            setup.EmergencyMemos.Add(bill); setup.LabTestParameters.Add(parameter); await setup.SaveChangesAsync();
            setup.LabGatewayMappings.Add(new() { GatewayID = gateway, DeviceID = "BC760", TestCode = "HGB", ServiceID = test.ID, ParameterID = parameter.ID, ExpectedUnit = "g/dL" });
            setup.LabSampleCollections.Add(new() { MemoID = bill.ID, ServiceID = test.ID, CollectedAt = DateTime.Now, Status = "Collected" });
            await setup.SaveChangesAsync();

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development", ApplicationName = typeof(LabGatewayService).Assembly.GetName().Name });
            builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddSingleton<IDbContextFactory<HpmDbContext>>(factory);
            builder.Services.AddSingleton<LabGatewayService>(); builder.Services.AddScoped<HospitalLicenseService>();
            builder.Services.AddRateLimiter(limits => limits.AddFixedWindowLimiter("lab-gateway", options => { options.PermitLimit = 100; options.Window = TimeSpan.FromMinutes(1); }));
            await using var app = builder.Build(); app.UseRateLimiter(); app.MapLabGateway(); await app.StartAsync();
            using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            var payload = LabGatewayTests.Payload(); payload.SampleId = $"SMP-{bill.ID}-{test.ID}";
            const string endpoint = "/api/lab-gateway/results";
            using (var denied = await http.PostAsJsonAsync(endpoint, payload)) Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
            http.DefaultRequestHeaders.Add("X-Gateway-Id", gateway.ToString());
            http.DefaultRequestHeaders.Authorization = new("Bearer", new string('B', 64));
            using (var denied = await http.PostAsJsonAsync(endpoint, payload)) Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
            http.DefaultRequestHeaders.Authorization = new("Bearer", token);
            var unmatched = LabGatewayTests.Payload(); unmatched.SampleId = "2";
            using (var rejected = await http.PostAsJsonAsync(endpoint, unmatched))
            {
                Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
                Assert.Contains("sample_not_registered", await rejected.Content.ReadAsStringAsync());
            }
            using (var accepted = await http.PostAsJsonAsync(endpoint, payload))
            {
                Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
                Assert.Equal(payload.EventId, (await accepted.Content.ReadFromJsonAsync<GatewayReceipt>())!.EventId);
            }
            using (var repeated = await http.PostAsJsonAsync(endpoint, payload)) Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
            payload.Value = "999";
            using (var conflict = await http.PostAsJsonAsync(endpoint, payload)) Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            using (var tooLarge = await http.PostAsync(endpoint, new StringContent(new string('x', 33000)))) Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
            payload.Value = "12.1";
            var service = new LabGatewayService(factory); long incomingId;
            await using (var db = factory.CreateDbContext())
            {
                incomingId = (await db.LabGatewayIncomingResults.SingleAsync()).ID;
                // Exercise the patient-ID inbox query against SQL, including translation of the sample prefix.
                var term = "TEST0000001";
                Assert.Single(await db.LabGatewayIncomingResults.Where(x => db.EmergencyMemos.Any(m => m.PatientID == term && x.SampleID.StartsWith("SMP-" + m.ID + "-"))).ToListAsync());
            }
            await setup.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER [dbo].[TR_Gateway_AuditRollback] ON [dbo].[Audit_Log]
                INSTEAD OF INSERT AS THROW 51000, 'Intentional gateway audit failure', 1;
                """);
            await Assert.ThrowsAnyAsync<Exception>(() => service.ImportAsync(incomingId, 7));
            await using (var db = factory.CreateDbContext())
            {
                Assert.Empty(await db.LabTestResults.ToListAsync());
                Assert.Equal("Received", (await db.LabGatewayIncomingResults.SingleAsync()).Status);
            }
            await setup.Database.ExecuteSqlRawAsync("DROP TRIGGER [dbo].[TR_Gateway_AuditRollback]");
            Assert.Contains("Imported as unverified", await service.ImportAsync(incomingId, 7));
            await using (var db = factory.CreateDbContext())
            {
                var result = await db.LabTestResults.SingleAsync(); Assert.False(result.IsVerified);
                Assert.Equal(bill.ID, result.MemoID); Assert.Equal("12.1", result.ResultValue);
                Assert.True(await db.AuditLogs.AnyAsync(x => x.EntityName == nameof(LabGatewayIncomingResult)));
            }
            // Exercise the new additive specimen schema and SQL-translated inbox lookup against
            // another isolated test bill, preserving the legacy result above.
            long tubeBill, itemId;
            await using (var db = factory.CreateDbContext())
            {
                db.Registrations.Add(new() { PatientID = "TEST0000002", Name = "Specimen Fixture", Sex = "Male" });
                var secondBill = new CashMemoDInvestigation { ModuleID = 2, PatientID = "TEST0000002", PatientName = "Specimen Fixture", Items = [new() { TestID = test.ID, Quantity = 1 }] };
                db.EmergencyMemos.Add(secondBill); await db.SaveChangesAsync();
                tubeBill = secondBill.ID; itemId = secondBill.Items.Single().ID;
            }
            var specimens = new LabSpecimenService(factory);
            var tubeId = await specimens.CreateAsync(tubeBill, "Whole blood fixture", [new(itemId, 1)], 7);
            await specimens.TransitionAsync(tubeId, "Collect", 7); await specimens.TransitionAsync(tubeId, "Receive", 8);
            payload.EventId = Guid.NewGuid(); await using (var db = factory.CreateDbContext()) payload.SampleId = await db.LabSpecimens.Where(x => x.ID == tubeId).Select(x => x.Barcode).SingleAsync();
            using (var numericAccepted = await http.PostAsJsonAsync(endpoint, payload)) Assert.Equal(HttpStatusCode.OK, numericAccepted.StatusCode);
            await using (var db = factory.CreateDbContext())
            {
                incomingId = await db.LabGatewayIncomingResults.Where(x => x.EventID == payload.EventId).Select(x => x.ID).SingleAsync();
                var term = "TEST0000002";
                Assert.Single(await db.LabGatewayIncomingResults.Where(x => db.LabSpecimens.Any(t => x.SampleID == t.Barcode && t.PatientID == term)).ToListAsync());
                var tubeCodes = new[] { payload.SampleId };
                var tubeBills = await db.LabSpecimens.Where(x => EF.Constant(tubeCodes).Contains(x.Barcode)).ToDictionaryAsync(x => x.Barcode, x => x.MemoID);
                var billIds = tubeBills.Values.ToArray();
                Assert.Equal(tubeBill, await db.EmergencyMemos.Where(x => EF.Constant(billIds).Contains(x.ID)).Select(x => x.ID).SingleAsync());
            }
            Assert.Empty((await service.FillReportDraftAsync(tubeBill, test.ID, 7, confirmMissingStatus: true)).Runs);
            await using (var db = factory.CreateDbContext())
            {
                var numeric = await db.LabTestResults.Include(x => x.MachineSourceResult).SingleAsync(x => x.MemoID == tubeBill);
                Assert.Equal(tubeId, numeric.SpecimenID); Assert.Equal(itemId, numeric.MemoItemID); Assert.Equal(parameter.ID, numeric.ParameterID);
                Assert.Equal(incomingId, numeric.MachineSourceResultId); Assert.Equal("12.1", numeric.MachineSourceResult!.Value);
                Assert.False(numeric.IsVerified);
                Assert.Equal(3, await db.LabSpecimenEvents.CountAsync(x => x.SpecimenID == tubeId));
            }
            await app.StopAsync();
        }
        finally { await setup.Database.EnsureDeletedAsync(); }
    }
    private sealed class Factory(DbContextOptions<HpmDbContext> options) : IDbContextFactory<HpmDbContext>
    {
        public HpmDbContext CreateDbContext() => new(options);
    }
}
