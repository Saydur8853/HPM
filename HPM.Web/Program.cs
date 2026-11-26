using HPM.Web.Components;
using HPM.Web.Data;
using HPM.Web.Localization;
using HPM.Web.Security;
using HPM.Web.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using Serilog;

var builder = WebApplication.CreateBuilder(args);
var detailedErrors = builder.Environment.IsDevelopment();
var dataProtectionKeyPath = builder.Configuration["DataProtection:KeyPath"];

if (!string.IsNullOrWhiteSpace(dataProtectionKeyPath))
{
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeyPath))
        .SetApplicationName("AsoftProHPM");
}

builder.Host.UseSerilog((context, services, logger) => logger
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.File("logs/asoftpro-hpm-.log", rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30));

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents(options =>
    {
        options.DisconnectedCircuitRetentionPeriod = TimeSpan.FromMinutes(15);
        options.DisconnectedCircuitMaxRetained = 200;
        options.JSInteropDefaultCallTimeout = TimeSpan.FromMinutes(2);
        options.DetailedErrors = detailedErrors;
    });
builder.Services.AddSignalR(options =>
{
    options.MaximumReceiveMessageSize = 32 * 1024 * 1024; // 32 MB for image uploads and camera frames
    options.EnableDetailedErrors = detailedErrors;
    options.KeepAliveInterval = TimeSpan.FromSeconds(15);
    options.ClientTimeoutInterval = TimeSpan.FromMinutes(2);
    options.HandshakeTimeout = TimeSpan.FromSeconds(30);
});
builder.Services.Configure<Microsoft.AspNetCore.SignalR.HubOptions>(options =>
{
    options.MaximumReceiveMessageSize = 32 * 1024 * 1024; // 32 MB for Blazor ComponentHub
    options.EnableDetailedErrors = detailedErrors;
});
builder.Services.Configure<Microsoft.AspNetCore.Components.Server.CircuitOptions>(options =>
{
    options.DetailedErrors = detailedErrors;
});
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddHttpContextAccessor();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<HospitalMasterCacheService>();
builder.Services.AddSingleton<UserAdministrationService>();
builder.Services.AddSingleton<HospitalSetupService>();
builder.Services.AddScoped<HospitalLicenseService>();
builder.Services.AddScoped<I18nService>();
builder.Services.AddScoped<PatientSelectionState>();
builder.Services.AddSingleton<UserWorkspacePreferences>();
builder.Services.AddSingleton<StoreInventoryService>();
builder.Services.AddSingleton<IBarcodeQrService, BarcodeQrService>();
builder.Services.AddRateLimiter(options =>
{
    options.AddPolicy("staff-login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 12, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.AddPolicy("patient-login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(5), QueueLimit = 0 }));
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        var path = context.HttpContext.Request.Path;
        var isStaffLogin = path.Equals("/account/login", StringComparison.OrdinalIgnoreCase);
        var isPatientLogin = path.Equals("/patient/login-submit", StringComparison.OrdinalIgnoreCase);
        var fallback = isPatientLogin ? TimeSpan.FromMinutes(5) : TimeSpan.FromMinutes(1);
        var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var metadataRetryAfter)
            ? metadataRetryAfter
            : fallback;
        var retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));

        context.HttpContext.Response.Headers.RetryAfter = retryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);

        if (HttpMethods.IsPost(context.HttpContext.Request.Method) && (isStaffLogin || isPatientLogin))
        {
            var loginPath = isPatientLogin ? "/patient/login" : "/login";
            context.HttpContext.Response.StatusCode = StatusCodes.Status303SeeOther;
            context.HttpContext.Response.Headers.Location = $"{loginPath}?error=rate-limit&retryAfter={retryAfterSeconds}";
            return;
        }

        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await context.HttpContext.Response.WriteAsJsonAsync(
            new { error = "too_many_requests", retryAfterSeconds },
            cancellationToken);
    };
});

var connectionString = builder.Configuration.GetConnectionString("HpmDatabase")
    ?? throw new InvalidOperationException("Connection string 'HpmDatabase' was not found.");

builder.Services.AddDbContextFactory<HpmDbContext>(options =>
    options.UseSqlServer(connectionString, sql => sql.CommandTimeout(30).EnableRetryOnFailure(3, TimeSpan.FromSeconds(2), null)));

builder.Services.AddIdentity<AppUser, IdentityRole<int>>(options =>
    {
        options.Password.RequiredLength = 8;
        options.Password.RequireUppercase = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireDigit = true;
        options.Password.RequireNonAlphanumeric = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Lockout.AllowedForNewUsers = true;
        options.User.RequireUniqueEmail = false;
    })
    .AddEntityFrameworkStores<HpmDbContext>()
    .AddClaimsPrincipalFactory<AppUserClaimsPrincipalFactory>()
    .AddDefaultTokenProviders();

builder.Services.Configure<SecurityStampValidatorOptions>(options =>
{
    options.ValidationInterval = TimeSpan.FromMinutes(15);
});

builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/login";
    options.AccessDeniedPath = "/access-denied";
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = true;
    options.Events.OnValidatePrincipal = SecurityStampValidator.ValidatePrincipalAsync;
});
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("PasswordChangeAllowed", policy => policy.RequireAuthenticatedUser());
    options.AddPolicy("PortalReportAccess", policy => policy.RequireAuthenticatedUser());
    options.DefaultPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .RequireAssertion(context => !context.User.HasClaim(
            AppUserClaimsPrincipalFactory.MustChangePasswordClaim,
            bool.TrueString) && !context.User.IsInRole(RoleNames.Patient))
        .Build();
});

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
    if (!builder.Configuration.GetValue<bool>("Deployment:AllowHttp"))
        app.UseHttpsRedirection();
}

app.UseStaticFiles();
app.UseSerilogRequestLogging();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.UseAntiforgery();

await using (var scope = app.Services.CreateAsyncScope())
{
    try
    {
        var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<HpmDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Database.MigrateAsync();
        if (app.Environment.IsDevelopment())
            await HrmDemoDataSeeder.SeedAsync(db);

        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<int>>>();
        foreach (var requiredRole in new[] { RoleNames.Administrator, RoleNames.Authorizer, RoleNames.AppOwner, RoleNames.HospitalOwner, RoleNames.StoreKeeper })
        {
            if (!await roleManager.RoleExistsAsync(requiredRole))
            {
                var roleResult = await roleManager.CreateAsync(new IdentityRole<int>(requiredRole));
                if (!roleResult.Succeeded)
                    throw new InvalidOperationException(string.Join("; ", roleResult.Errors.Select(x => x.Description)));
            }
        }

        const string patientColSql = """
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Hospital_License]') AND name = 'OwnerPassword')
            BEGIN
                ALTER TABLE [Hospital_License] ADD [OwnerPassword] nvarchar(100) NULL;
            END
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Hospital_Profile]') AND name = 'Developer_Company_Name')
            BEGIN
                ALTER TABLE [Hospital_Profile] ADD [Developer_Company_Name] nvarchar(200) NULL;
            END
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Hospital_Profile]') AND name = 'Developer_Copyright')
            BEGIN
                ALTER TABLE [Hospital_Profile] ADD [Developer_Copyright] nvarchar(300) NULL;
            END
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Hospital_Profile]') AND name = 'Developer_Logo_Data')
            BEGIN
                ALTER TABLE [Hospital_Profile] ADD [Developer_Logo_Data] nvarchar(max) NULL;
            END
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Hospital_Profile]') AND name = 'Developer_Email')
            BEGIN
                ALTER TABLE [Hospital_Profile] ADD [Developer_Email] nvarchar(150) NULL;
            END
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Hospital_Profile]') AND name = 'Developer_Phone')
            BEGIN
                ALTER TABLE [Hospital_Profile] ADD [Developer_Phone] nvarchar(100) NULL;
            END
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Cash_Memo]') AND name = 'Payment_Method')
            BEGIN
                ALTER TABLE [Cash_Memo] ADD [Payment_Method] nvarchar(40) NULL;
            END
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Cash_Memo]') AND name = 'Payment_Ref')
            BEGIN
                ALTER TABLE [Cash_Memo] ADD [Payment_Ref] nvarchar(100) NULL;
            END
            IF OBJECT_ID(N'[Pharmacy_Payment_Method]', N'U') IS NULL
            BEGIN
                CREATE TABLE [Pharmacy_Payment_Method] (
                    [ID] int IDENTITY(1,1) NOT NULL CONSTRAINT [PK_Pharmacy_Payment_Method] PRIMARY KEY,
                    [Name] nvarchar(40) NOT NULL,
                    [Is_Active] bit NOT NULL CONSTRAINT [DF_Pharmacy_Payment_Method_Is_Active] DEFAULT (1),
                    [Sort_Order] int NOT NULL CONSTRAINT [DF_Pharmacy_Payment_Method_Sort_Order] DEFAULT (0),
                    [Is_System] bit NOT NULL CONSTRAINT [DF_Pharmacy_Payment_Method_Is_System] DEFAULT (0)
                );
                CREATE UNIQUE NONCLUSTERED INDEX [IX_Pharmacy_Payment_Method_Name] ON [Pharmacy_Payment_Method]([Name]);
            END
            IF NOT EXISTS (SELECT 1 FROM [Pharmacy_Payment_Method] WHERE [Name] = N'Cash')
                INSERT INTO [Pharmacy_Payment_Method] ([Name], [Is_Active], [Sort_Order], [Is_System]) VALUES (N'Cash', 1, 0, 1);
            IF NOT EXISTS (SELECT 1 FROM [Pharmacy_Payment_Method] WHERE [Name] = N'Bank')
                INSERT INTO [Pharmacy_Payment_Method] ([Name], [Is_Active], [Sort_Order], [Is_System]) VALUES (N'Bank', 1, 1, 1);
            IF NOT EXISTS (SELECT 1 FROM [Pharmacy_Payment_Method] WHERE [Name] = N'MFS')
                INSERT INTO [Pharmacy_Payment_Method] ([Name], [Is_Active], [Sort_Order], [Is_System]) VALUES (N'MFS', 1, 2, 1);
            -- ===== Hospital Store: sub-stores, batch stock, ledger, requisition, movements =====
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Store_Product]') AND name = 'Is_Active')
                ALTER TABLE [Store_Product] ADD [Is_Active] bit NOT NULL CONSTRAINT [DF_Store_Product_Is_Active] DEFAULT (1);
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Store_Product]') AND name = 'Track_Expiry')
                ALTER TABLE [Store_Product] ADD [Track_Expiry] bit NOT NULL CONSTRAINT [DF_Store_Product_Track_Expiry] DEFAULT (0);
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Store_Challan]') AND name = 'Location_ID')
                ALTER TABLE [Store_Challan] ADD [Location_ID] int NULL;
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Store_Challan]') AND name = 'Note')
                ALTER TABLE [Store_Challan] ADD [Note] nvarchar(300) NULL;
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Store_Challan_Sub]') AND name = 'Batch_No')
                ALTER TABLE [Store_Challan_Sub] ADD [Batch_No] nvarchar(50) NULL;
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Store_Challan_Sub]') AND name = 'Expire_Date')
                ALTER TABLE [Store_Challan_Sub] ADD [Expire_Date] date NULL;
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Store_Challan_Sub]') AND name = 'Stock_ID')
                ALTER TABLE [Store_Challan_Sub] ADD [Stock_ID] int NULL;
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Store_Issue]') AND name = 'Location_ID')
                ALTER TABLE [Store_Issue] ADD [Location_ID] int NULL;
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Store_Issue]') AND name = 'Requisition_ID')
                ALTER TABLE [Store_Issue] ADD [Requisition_ID] bigint NULL;
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Store_Issue]') AND name = 'Received_By')
                ALTER TABLE [Store_Issue] ADD [Received_By] nvarchar(100) NULL;
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Store_Issue]') AND name = 'Note')
                ALTER TABLE [Store_Issue] ADD [Note] nvarchar(300) NULL;
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Store_Issue_Sub]') AND name = 'Stock_ID')
                ALTER TABLE [Store_Issue_Sub] ADD [Stock_ID] int NULL;
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Store_Issue_Sub]') AND name = 'Batch_No')
                ALTER TABLE [Store_Issue_Sub] ADD [Batch_No] nvarchar(50) NULL;
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Store_Issue_Sub]') AND name = 'Expire_Date')
                ALTER TABLE [Store_Issue_Sub] ADD [Expire_Date] date NULL;

            IF OBJECT_ID(N'[Store_Location]', N'U') IS NULL
                CREATE TABLE [Store_Location] (
                    [ID] int IDENTITY(1,1) NOT NULL CONSTRAINT [PK_Store_Location] PRIMARY KEY,
                    [Name] nvarchar(60) NOT NULL,
                    [Is_Central] bit NOT NULL CONSTRAINT [DF_Store_Location_Is_Central] DEFAULT (0),
                    [Is_Active] bit NOT NULL CONSTRAINT [DF_Store_Location_Is_Active] DEFAULT (1),
                    [Sort_Order] int NOT NULL CONSTRAINT [DF_Store_Location_Sort_Order] DEFAULT (0));
            IF OBJECT_ID(N'[Store_Department]', N'U') IS NULL
                CREATE TABLE [Store_Department] (
                    [ID] int IDENTITY(1,1) NOT NULL CONSTRAINT [PK_Store_Department] PRIMARY KEY,
                    [Name] nvarchar(80) NOT NULL,
                    [Is_Active] bit NOT NULL CONSTRAINT [DF_Store_Department_Is_Active] DEFAULT (1));
            IF OBJECT_ID(N'[Store_Stock]', N'U') IS NULL
            BEGIN
                CREATE TABLE [Store_Stock] (
                    [ID] int IDENTITY(1,1) NOT NULL CONSTRAINT [PK_Store_Stock] PRIMARY KEY,
                    [Location_ID] int NOT NULL,
                    [Product_ID] int NOT NULL,
                    [Batch_No] nvarchar(50) NULL,
                    [Expire_Date] date NULL,
                    [Balance] decimal(18,2) NOT NULL,
                    [Buy_Rate] decimal(18,2) NOT NULL,
                    [Received_Date] datetime NOT NULL CONSTRAINT [DF_Store_Stock_Received_Date] DEFAULT (GETDATE()));
                CREATE NONCLUSTERED INDEX [IX_Store_Stock_Location_Product] ON [Store_Stock]([Location_ID], [Product_ID]) INCLUDE ([Balance], [Expire_Date]);
            END
            IF OBJECT_ID(N'[Store_Stock_Ledger]', N'U') IS NULL
            BEGIN
                CREATE TABLE [Store_Stock_Ledger] (
                    [ID] bigint IDENTITY(1,1) NOT NULL CONSTRAINT [PK_Store_Stock_Ledger] PRIMARY KEY,
                    [Trans_Date] datetime NOT NULL,
                    [Location_ID] int NOT NULL,
                    [Product_ID] int NOT NULL,
                    [Stock_ID] int NULL,
                    [Qty_In] decimal(18,2) NOT NULL,
                    [Qty_Out] decimal(18,2) NOT NULL,
                    [Rate] decimal(18,2) NOT NULL,
                    [Ref_Type] nvarchar(20) NOT NULL,
                    [Ref_ID] bigint NOT NULL,
                    [Department_ID] int NULL,
                    [Note] nvarchar(200) NULL,
                    [Entered_By] int NOT NULL);
                CREATE NONCLUSTERED INDEX [IX_Store_Stock_Ledger_Product_Date] ON [Store_Stock_Ledger]([Product_ID], [Trans_Date]);
                CREATE NONCLUSTERED INDEX [IX_Store_Stock_Ledger_Date_Type] ON [Store_Stock_Ledger]([Trans_Date], [Ref_Type]) INCLUDE ([Department_ID], [Qty_In], [Qty_Out], [Rate], [Product_ID]);
            END
            IF OBJECT_ID(N'[Store_Requisition]', N'U') IS NULL
            BEGIN
                CREATE TABLE [Store_Requisition] (
                    [ID] bigint IDENTITY(1,1) NOT NULL CONSTRAINT [PK_Store_Requisition] PRIMARY KEY,
                    [Department_ID] int NOT NULL,
                    [Location_ID] int NOT NULL,
                    [Status] nvarchar(20) NOT NULL,
                    [Priority] nvarchar(10) NOT NULL,
                    [Note] nvarchar(300) NULL,
                    [Requested_By] int NOT NULL,
                    [Requested_At] datetime NOT NULL,
                    [Reviewed_By] int NULL,
                    [Reviewed_At] datetime NULL,
                    [Review_Note] nvarchar(300) NULL);
                CREATE NONCLUSTERED INDEX [IX_Store_Requisition_Status] ON [Store_Requisition]([Status], [Requested_At]);
            END
            IF OBJECT_ID(N'[Store_Requisition_Sub]', N'U') IS NULL
            BEGIN
                CREATE TABLE [Store_Requisition_Sub] (
                    [ID] bigint IDENTITY(1,1) NOT NULL CONSTRAINT [PK_Store_Requisition_Sub] PRIMARY KEY,
                    [Requisition_ID] bigint NOT NULL,
                    [Product_ID] int NOT NULL,
                    [Qty_Requested] decimal(18,2) NOT NULL,
                    [Qty_Approved] decimal(18,2) NULL,
                    [Qty_Issued] decimal(18,2) NOT NULL CONSTRAINT [DF_Store_Requisition_Sub_Qty_Issued] DEFAULT (0));
                CREATE NONCLUSTERED INDEX [IX_Store_Requisition_Sub_Req] ON [Store_Requisition_Sub]([Requisition_ID]);
            END
            IF OBJECT_ID(N'[Store_Movement]', N'U') IS NULL
                CREATE TABLE [Store_Movement] (
                    [ID] bigint IDENTITY(1,1) NOT NULL CONSTRAINT [PK_Store_Movement] PRIMARY KEY,
                    [Type] nvarchar(10) NOT NULL,
                    [Location_ID] int NOT NULL,
                    [To_Location_ID] int NULL,
                    [Department_ID] int NULL,
                    [Reason] nvarchar(40) NULL,
                    [Note] nvarchar(300) NULL,
                    [Entered_By] int NOT NULL,
                    [Trans_Date] datetime NOT NULL);
            IF OBJECT_ID(N'[Store_Movement_Sub]', N'U') IS NULL
            BEGIN
                CREATE TABLE [Store_Movement_Sub] (
                    [ID] bigint IDENTITY(1,1) NOT NULL CONSTRAINT [PK_Store_Movement_Sub] PRIMARY KEY,
                    [Movement_ID] bigint NOT NULL,
                    [Product_ID] int NOT NULL,
                    [Stock_ID] int NULL,
                    [Batch_No] nvarchar(50) NULL,
                    [Expire_Date] date NULL,
                    [Quantity] decimal(18,2) NOT NULL,
                    [Qty_Before] decimal(18,2) NULL,
                    [Rate] decimal(18,2) NOT NULL,
                    [Is_Restocked] bit NOT NULL CONSTRAINT [DF_Store_Movement_Sub_Is_Restocked] DEFAULT (0));
                CREATE NONCLUSTERED INDEX [IX_Store_Movement_Sub_Movement] ON [Store_Movement_Sub]([Movement_ID]);
            END

            -- Seed sub-stores
            IF NOT EXISTS (SELECT 1 FROM [Store_Location])
                INSERT INTO [Store_Location] ([Name], [Is_Central], [Is_Active], [Sort_Order]) VALUES
                    (N'Central Store', 1, 1, 0), (N'Laboratory Store', 0, 1, 1), (N'OT Store', 0, 1, 2);

            -- Seed departments / cost centres (clinical departments + common service units)
            IF NOT EXISTS (SELECT 1 FROM [Store_Department])
            BEGIN
                INSERT INTO [Store_Department] ([Name])
                SELECT DISTINCT LEFT(LTRIM(RTRIM([Name])), 80) FROM [Department]
                WHERE [Name] IS NOT NULL AND LTRIM(RTRIM([Name])) NOT IN (N'', N'Department');
                INSERT INTO [Store_Department] ([Name])
                SELECT v.[Name] FROM (VALUES (N'Laboratory'), (N'Radiology & Imaging'), (N'Operation Theatre'), (N'Emergency'),
                    (N'ICU'), (N'Ward / Nursing Station'), (N'Housekeeping'), (N'Administration'), (N'Reception & Front Desk'),
                    (N'Pharmacy'), (N'Kitchen & Canteen'), (N'Maintenance')) v([Name])
                WHERE NOT EXISTS (SELECT 1 FROM [Store_Department] d WHERE d.[Name] = v.[Name]);
            END

            -- Seed common item categories
            INSERT INTO [Store_Product_Category] ([Name])
            SELECT v.[Name] FROM (VALUES (N'Medical Consumables'), (N'Surgical & OT Items'), (N'Lab Reagents & Kits'),
                (N'Linen & Uniform'), (N'Housekeeping & Cleaning'), (N'Stationery & Printing'), (N'Equipment & Spare Parts')) v([Name])
            WHERE NOT EXISTS (SELECT 1 FROM [Store_Product_Category] c WHERE c.[Name] = v.[Name]);

            -- Opening stock: move legacy Store_Product.Balance into the Central Store once
            DECLARE @central int = (SELECT TOP 1 [ID] FROM [Store_Location] WHERE [Is_Central] = 1 ORDER BY [Sort_Order], [ID]);
            IF @central IS NOT NULL
            BEGIN
                DECLARE @opening TABLE ([StockID] int, [ProductID] int, [Qty] decimal(18,2), [Rate] decimal(18,2));
                INSERT INTO [Store_Stock] ([Location_ID], [Product_ID], [Batch_No], [Expire_Date], [Balance], [Buy_Rate], [Received_Date])
                OUTPUT INSERTED.[ID], INSERTED.[Product_ID], INSERTED.[Balance], INSERTED.[Buy_Rate] INTO @opening
                SELECT @central, p.[ID], N'OPENING', NULL, p.[Balance], p.[Buy_Rate], GETDATE()
                FROM [Store_Product] p
                WHERE p.[Balance] > 0 AND NOT EXISTS (SELECT 1 FROM [Store_Stock] s WHERE s.[Product_ID] = p.[ID])
                  AND NOT EXISTS (SELECT 1 FROM [Store_Stock_Ledger] l WHERE l.[Product_ID] = p.[ID]);
                INSERT INTO [Store_Stock_Ledger] ([Trans_Date], [Location_ID], [Product_ID], [Stock_ID], [Qty_In], [Qty_Out], [Rate], [Ref_Type], [Ref_ID], [Note], [Entered_By])
                SELECT GETDATE(), @central, o.[ProductID], o.[StockID], o.[Qty], 0, o.[Rate], N'OPENING', 0, N'Opening balance from legacy store', 1 FROM @opening o;
            END
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Service]') AND name = 'SKU')
            BEGIN
                ALTER TABLE [Service] ADD [SKU] nvarchar(50) NULL;
            END
            EXEC(N'UPDATE [Service] SET [SKU] = CONCAT(''MED-'', RIGHT(''00000'' + CAST([ID] AS varchar(10)), 5)) WHERE [Category_ID] = 3 AND ([SKU] IS NULL OR [SKU] = '''');');
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Service_Category_ID_SKU' AND object_id = OBJECT_ID(N'[Service]'))
                EXEC(N'CREATE UNIQUE NONCLUSTERED INDEX [IX_Service_Category_ID_SKU] ON [Service]([Category_ID], [SKU]) WHERE [SKU] IS NOT NULL AND [SKU] <> '''';');
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Service_Category_ID_Generic_ID' AND object_id = OBJECT_ID(N'[Service]'))
                CREATE NONCLUSTERED INDEX [IX_Service_Category_ID_Generic_ID] ON [Service]([Category_ID], [Generic_ID]);
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Service_Category_ID_Type_ID' AND object_id = OBJECT_ID(N'[Service]'))
                CREATE NONCLUSTERED INDEX [IX_Service_Category_ID_Type_ID] ON [Service]([Category_ID], [Type_ID]);
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Service_Category_ID_Supplier_ID' AND object_id = OBJECT_ID(N'[Service]'))
                CREATE NONCLUSTERED INDEX [IX_Service_Category_ID_Supplier_ID] ON [Service]([Category_ID], [Supplier_ID]);
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Medicine_Store_Balance_Service_Expire' AND object_id = OBJECT_ID(N'[Medicine_Store_Balance]'))
                CREATE NONCLUSTERED INDEX [IX_Medicine_Store_Balance_Service_Expire] ON [Medicine_Store_Balance]([Service_ID], [Expire_Date]) INCLUDE ([Balance], [Medicine_Store_ID]);
            IF OBJECT_ID(N'[AspNetUsers]', N'U') IS NOT NULL
            BEGIN
                UPDATE [AspNetUsers]
                SET [DisplayName] = [UserName]
                WHERE [DisplayName] IN (N'Hospital Owner', N'App Owner', N'System Administrator', N'Administrator', N'Staff', N'Staff Member', N'')
                  AND [UserName] IS NOT NULL AND [UserName] <> N'';
            END

            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Registration]') AND name = 'Weight')
            BEGIN
                ALTER TABLE [Registration] ADD [Weight] nvarchar(20) NULL;
            END
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Registration]') AND name = 'Photo_Data')
            BEGIN
                ALTER TABLE [Registration] ADD [Photo_Data] nvarchar(max) NULL;
            END
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Doctor_Appointment]') AND name = 'Weight')
            BEGIN
                ALTER TABLE [Doctor_Appointment] ADD [Weight] nvarchar(20) NULL;
            END
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Doctor_Appointment]') AND name = 'Sex')
            BEGIN
                ALTER TABLE [Doctor_Appointment] ADD [Sex] nvarchar(50) NULL;
            END
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Doctors_Profile]') AND name = 'Consultation_Time')
            BEGIN
                ALTER TABLE [Doctors_Profile] ADD [Consultation_Time] nvarchar(100) NULL;
            END
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Doctors_Profile]') AND name = 'Off_Day')
            BEGIN
                ALTER TABLE [Doctors_Profile] ADD [Off_Day] nvarchar(100) NULL;
            END
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Doctors_Profile]') AND name = 'Consultation_Fee')
            BEGIN
                ALTER TABLE [Doctors_Profile] ADD [Consultation_Fee] numeric(18,2) NULL;
            END
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Doctors_Profile]') AND name = 'OPD_Consultation_Fee')
            BEGIN
                ALTER TABLE [Doctors_Profile] ADD [OPD_Consultation_Fee] numeric(18,2) NULL;
            END
            IF NOT EXISTS (SELECT * FROM sys.columns WHERE object_id = OBJECT_ID(N'[Service]') AND name = 'Delivery_Hours')
            BEGIN
                ALTER TABLE [Service] ADD [Delivery_Hours] int NULL;
            END

            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Registration_Contact' AND object_id = OBJECT_ID(N'[Registration]'))
                CREATE INDEX [IX_Registration_Contact] ON [Registration] ([Contact]);
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Registration_Name' AND object_id = OBJECT_ID(N'[Registration]'))
                CREATE INDEX [IX_Registration_Name] ON [Registration] ([Name]);
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Registration_Trans_Date' AND object_id = OBJECT_ID(N'[Registration]'))
                CREATE INDEX [IX_Registration_Trans_Date] ON [Registration] ([Trans_Date]);

            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Doctor_Appointment_Appt_Date_Status' AND object_id = OBJECT_ID(N'[Doctor_Appointment]'))
                CREATE INDEX [IX_Doctor_Appointment_Appt_Date_Status] ON [Doctor_Appointment] ([Appt_Date], [Status]);
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Doctor_Appointment_Patient_ID' AND object_id = OBJECT_ID(N'[Doctor_Appointment]'))
                CREATE INDEX [IX_Doctor_Appointment_Patient_ID] ON [Doctor_Appointment] ([Patient_ID]);
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Doctor_Appointment_Contact_No' AND object_id = OBJECT_ID(N'[Doctor_Appointment]'))
                CREATE INDEX [IX_Doctor_Appointment_Contact_No] ON [Doctor_Appointment] ([Contact_No]);

            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_OPD_Ticket_Trans_Date' AND object_id = OBJECT_ID(N'[OPD_Ticket]'))
                CREATE INDEX [IX_OPD_Ticket_Trans_Date] ON [OPD_Ticket] ([Trans_Date]);
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_OPD_Ticket_Reg_No' AND object_id = OBJECT_ID(N'[OPD_Ticket]'))
                CREATE INDEX [IX_OPD_Ticket_Reg_No] ON [OPD_Ticket] ([Reg_No]);
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_OPD_Ticket_Reg_No_Doctor_ID_Trans_Date' AND object_id = OBJECT_ID(N'[OPD_Ticket]'))
                CREATE INDEX [IX_OPD_Ticket_Reg_No_Doctor_ID_Trans_Date] ON [OPD_Ticket] ([Reg_No], [Doctor_ID], [Trans_Date]);

            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Cash_Memo_DInvestigation_Module_ID_Patient_Type_ID' AND object_id = OBJECT_ID(N'[Cash_Memo_DInvestigation]'))
                CREATE INDEX [IX_Cash_Memo_DInvestigation_Module_ID_Patient_Type_ID] ON [Cash_Memo_DInvestigation] ([Module_ID], [Patient_Type], [ID]);
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Cash_Memo_DInvestigation_Module_ID_Trans_Date' AND object_id = OBJECT_ID(N'[Cash_Memo_DInvestigation]'))
                CREATE INDEX [IX_Cash_Memo_DInvestigation_Module_ID_Trans_Date] ON [Cash_Memo_DInvestigation] ([Module_ID], [Trans_Date]);
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Cash_Memo_DInvestigation_Patient_ID' AND object_id = OBJECT_ID(N'[Cash_Memo_DInvestigation]'))
                CREATE INDEX [IX_Cash_Memo_DInvestigation_Patient_ID] ON [Cash_Memo_DInvestigation] ([Patient_ID]);
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Cash_Memo_DInvestigation_Reg_No' AND object_id = OBJECT_ID(N'[Cash_Memo_DInvestigation]'))
                CREATE INDEX [IX_Cash_Memo_DInvestigation_Reg_No] ON [Cash_Memo_DInvestigation] ([Reg_No]);

            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Cash_Memo_OT_Trans_Date' AND object_id = OBJECT_ID(N'[Cash_Memo_OT]'))
                CREATE INDEX [IX_Cash_Memo_OT_Trans_Date] ON [Cash_Memo_OT] ([Trans_Date]);
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Cash_Memo_OT_Patient_ID' AND object_id = OBJECT_ID(N'[Cash_Memo_OT]'))
                CREATE INDEX [IX_Cash_Memo_OT_Patient_ID] ON [Cash_Memo_OT] ([Patient_ID]);
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Cash_Memo_OT_Reg_No' AND object_id = OBJECT_ID(N'[Cash_Memo_OT]'))
                CREATE INDEX [IX_Cash_Memo_OT_Reg_No] ON [Cash_Memo_OT] ([Reg_No]);

            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Service_Category_ID_Name' AND object_id = OBJECT_ID(N'[Service]'))
                CREATE INDEX [IX_Service_Category_ID_Name] ON [Service] ([Category_ID], [Name]);

            IF OBJECT_ID(N'[Patient_Operation]', N'U') IS NOT NULL
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Patient_Operation_Operation_Date' AND object_id = OBJECT_ID(N'[Patient_Operation]'))
                    CREATE INDEX [IX_Patient_Operation_Operation_Date] ON [Patient_Operation] ([Operation_Date]);
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Patient_Operation_Patient_ID' AND object_id = OBJECT_ID(N'[Patient_Operation]'))
                    CREATE INDEX [IX_Patient_Operation_Patient_ID] ON [Patient_Operation] ([Patient_ID]);
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Patient_Operation_Reg_No' AND object_id = OBJECT_ID(N'[Patient_Operation]'))
                    CREATE INDEX [IX_Patient_Operation_Reg_No] ON [Patient_Operation] ([Reg_No]);
            END

            IF OBJECT_ID(N'[Operation_Note]', N'U') IS NOT NULL
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Operation_Note_Operation_Date' AND object_id = OBJECT_ID(N'[Operation_Note]'))
                    CREATE INDEX [IX_Operation_Note_Operation_Date] ON [Operation_Note] ([Operation_Date]);
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Operation_Note_Patient_ID' AND object_id = OBJECT_ID(N'[Operation_Note]'))
                    CREATE INDEX [IX_Operation_Note_Patient_ID] ON [Operation_Note] ([Patient_ID]);
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Operation_Note_Reg_No' AND object_id = OBJECT_ID(N'[Operation_Note]'))
                    CREATE INDEX [IX_Operation_Note_Reg_No] ON [Operation_Note] ([Reg_No]);
            END

            IF OBJECT_ID(N'[Medical_Certificate]', N'U') IS NOT NULL
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Medical_Certificate_Certificate_Type_Issue_Date' AND object_id = OBJECT_ID(N'[Medical_Certificate]'))
                    CREATE INDEX [IX_Medical_Certificate_Certificate_Type_Issue_Date] ON [Medical_Certificate] ([Certificate_Type], [Issue_Date]);
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Medical_Certificate_Patient_ID' AND object_id = OBJECT_ID(N'[Medical_Certificate]'))
                    CREATE INDEX [IX_Medical_Certificate_Patient_ID] ON [Medical_Certificate] ([Patient_ID]);
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Medical_Certificate_Reg_No' AND object_id = OBJECT_ID(N'[Medical_Certificate]'))
                    CREATE INDEX [IX_Medical_Certificate_Reg_No] ON [Medical_Certificate] ([Reg_No]);
            END
        """;
        await db.Database.ExecuteSqlRawAsync(patientColSql);
        await AccountingSetup.EnsureAsync(db);

        var branding = app.Services.GetRequiredService<HospitalSetupService>();
        await branding.LoadAsync();
        var bootstrapName = app.Configuration["InitialAppOwner:UserName"]?.Trim();
        var bootstrapPassword = app.Configuration["InitialAppOwner:Password"];
        if (branding.IsSetupComplete && !string.IsNullOrWhiteSpace(bootstrapName) && !string.IsNullOrWhiteSpace(bootstrapPassword))
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var appOwnerRole = await roleManager.FindByNameAsync(RoleNames.AppOwner);
            var hasAppOwner = appOwnerRole is not null && await db.UserRoles.AnyAsync(x => x.RoleId == appOwnerRole.Id);
            if (!hasAppOwner)
            {
                var existing = await users.FindByNameAsync(bootstrapName);
                if (existing is not null) throw new InvalidOperationException("InitialAppOwner user ID already belongs to another account.");
                var owner = new AppUser { UserName = bootstrapName, DisplayName = bootstrapName, IsActive = true, MustChangePassword = true };
                var created = await users.CreateAsync(owner, bootstrapPassword);
                if (!created.Succeeded) throw new InvalidOperationException(string.Join("; ", created.Errors.Select(x => x.Description)));
                var assigned = await users.AddToRolesAsync(owner, [RoleNames.AppOwner, RoleNames.Administrator]);
                if (!assigned.Succeeded) { await users.DeleteAsync(owner); throw new InvalidOperationException(string.Join("; ", assigned.Errors.Select(x => x.Description))); }
            }
        }
        var appUsers = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        foreach (var appOwner in await appUsers.GetUsersInRoleAsync(RoleNames.AppOwner))
        {
            if (await appUsers.IsInRoleAsync(appOwner, RoleNames.Administrator)) continue;
            var result = await appUsers.AddToRoleAsync(appOwner, RoleNames.Administrator);
            if (!result.Succeeded)
                throw new InvalidOperationException($"Could not grant App Owner administrative access: {string.Join("; ", result.Errors.Select(x => x.Description))}");
        }
    }
    catch (Exception ex)
    {
        Log.Fatal(ex, "Database migration or branding startup failed");
        throw;
    }
}

app.MapGet("/favicon.ico", (HospitalSetupService branding) =>
{
    var (bytes, contentType) = branding.GetFaviconBytes();
    return Results.File(bytes, contentType);
}).AllowAnonymous();

app.MapGet("/health", async (IDbContextFactory<HpmDbContext> dbFactory) =>
{
    try
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var databaseReady = await db.Database.CanConnectAsync();
        return Results.Json(new { status = databaseReady ? "Healthy" : "Unhealthy", database = databaseReady, utc = DateTime.UtcNow }, statusCode: databaseReady ? 200 : 503);
    }
    catch (Exception ex)
    {
        return Results.Json(new { status = "Unhealthy", database = false, error = ex.GetType().Name, utc = DateTime.UtcNow }, statusCode: 503);
    }
}).AllowAnonymous();

if (app.Environment.IsDevelopment())
{
    app.MapGet("/dev-login", async (SignInManager<AppUser> signInManager, UserManager<AppUser> userManager) =>
    {
        var user = await userManager.FindByNameAsync("Saydur") ?? await userManager.FindByNameAsync("admin");
        if (user is not null)
        {
            await signInManager.SignInAsync(user, isPersistent: true);
            return Results.Redirect("/masters/doctors");
        }
        return Results.Redirect("/login");
    }).AllowAnonymous();
}

app.MapPost("/account/login", async (HttpContext http, IAntiforgery antiforgery, SignInManager<AppUser> signInManager, UserManager<AppUser> userManager) =>
{
    await antiforgery.ValidateRequestAsync(http);
    var form = await http.Request.ReadFormAsync();
    var userName = form["UserName"].ToString().Trim();
    var password = form["Password"].ToString();
    var rememberMe = string.Equals(form["RememberMe"], "true", StringComparison.OrdinalIgnoreCase);
    var returnUrl = SafeReturnUrl(form["ReturnUrl"].ToString());
    if (!string.IsNullOrWhiteSpace(form["CompanyWebsite"].ToString()))
        return Results.LocalRedirect($"/login?error=1&returnUrl={Uri.EscapeDataString(returnUrl)}");

    var user = await userManager.FindByNameAsync(userName);

    if (user is not null && user.IsActive)
    {
        if (!user.LockoutEnabled)
            await userManager.SetLockoutEnabledAsync(user, true);

        var result = await signInManager.PasswordSignInAsync(user, password, rememberMe, lockoutOnFailure: true);
        if (result.Succeeded)
            return Results.LocalRedirect(user.MustChangePassword ? "/account/change-password" :
                await userManager.IsInRoleAsync(user, RoleNames.AppOwner) ? "/app-owner" : returnUrl);
    }

    return Results.LocalRedirect($"/login?error=1&returnUrl={Uri.EscapeDataString(returnUrl)}");
}).AllowAnonymous().RequireRateLimiting("staff-login");

app.MapPost("/patient/login-submit", async (HttpContext http, SignInManager<AppUser> signInManager, UserManager<AppUser> userManager, IDbContextFactory<HpmDbContext> dbFactory) =>
{
    var form = await http.Request.ReadFormAsync();
    var patientId = form["PatientID"].ToString().Trim();
    var phone = form["Phone"].ToString().Trim();
    var returnUrl = SafeReturnUrl(form["ReturnUrl"].ToString());
    if (!returnUrl.StartsWith("/patient", StringComparison.OrdinalIgnoreCase) && !returnUrl.StartsWith("/portal/report", StringComparison.OrdinalIgnoreCase))
        returnUrl = "/patient";

    if (!string.IsNullOrWhiteSpace(form["CompanyWebsite"].ToString()))
        return Results.LocalRedirect("/patient/login?error=1");

    if (patientId.Length is < 2 or > 11 || phone.Length is < 6 or > 50)
        return Results.LocalRedirect("/patient/login?error=1");

    await using var db = await dbFactory.CreateDbContextAsync();
    var registration = await db.Registrations.AsNoTracking()
        .Where(x => x.PatientID == patientId)
        .Select(x => new { x.PatientID, x.Contact })
        .SingleOrDefaultAsync();
    var user = await userManager.FindByNameAsync(patientId);
    if (user is not null && (await userManager.IsLockedOutAsync(user) || !await userManager.IsInRoleAsync(user, RoleNames.Patient)))
        return Results.LocalRedirect("/patient/login?error=1");

    static string NormalizeBdPhone(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var cleaned = raw.Trim().Replace(" ", "").Replace("-", "");
        if (cleaned.StartsWith("+88", StringComparison.Ordinal)) cleaned = cleaned[3..];
        else if (cleaned.StartsWith("8801", StringComparison.Ordinal) && cleaned.Length >= 13) cleaned = cleaned[2..];
        return cleaned;
    }

    if (registration is null || string.IsNullOrWhiteSpace(registration.Contact) ||
        !string.Equals(NormalizeBdPhone(registration.Contact), NormalizeBdPhone(phone), StringComparison.Ordinal))
    {
        if (user is not null) await userManager.AccessFailedAsync(user);
        return Results.LocalRedirect("/patient/login?error=1");
    }

    if (user is null)
    {
        user = new AppUser { UserName = registration.PatientID, DisplayName = registration.PatientID, PhoneNumber = registration.Contact.Trim(), IsActive = true, EmailConfirmed = true };
        var created = await userManager.CreateAsync(user);
        if (!created.Succeeded) return Results.LocalRedirect("/patient/login?error=1");
        var roleResult = await userManager.AddToRoleAsync(user, RoleNames.Patient);
        if (!roleResult.Succeeded) return Results.LocalRedirect("/patient/login?error=1");
    }
    if (!user.IsActive) return Results.LocalRedirect("/patient/login?error=1");
    if (user.PhoneNumber != registration.Contact.Trim())
    {
        user.PhoneNumber = registration.Contact.Trim();
        await userManager.UpdateAsync(user);
    }
    await userManager.ResetAccessFailedCountAsync(user);
    await signInManager.SignInAsync(user, isPersistent: false);
    db.AuditLogs.Add(new HPM.Web.Data.Entities.AuditLog { UserID = user.Id, UserName = patientId, Action = "Login", EntityName = "PatientPortal", EntityID = patientId, EventTime = DateTime.UtcNow });
    await db.SaveChangesAsync();
    return Results.LocalRedirect(returnUrl);
}).AllowAnonymous().DisableAntiforgery().RequireRateLimiting("patient-login");

app.MapPost("/patient/logout", async (SignInManager<AppUser> signInManager) =>
{
    await signInManager.SignOutAsync();
    return Results.LocalRedirect("/patient/login");
}).DisableAntiforgery().RequireAuthorization(new Microsoft.AspNetCore.Authorization.AuthorizeAttribute { Roles = RoleNames.Patient });

app.MapPost("/account/logout", async (HttpContext http, IAntiforgery antiforgery, SignInManager<AppUser> signInManager, UserWorkspacePreferences workspacePreferences) =>
{
    await antiforgery.ValidateRequestAsync(http);
    if (int.TryParse(http.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var logoutUserId))
        workspacePreferences.ClearUser(logoutUserId);
    await signInManager.SignOutAsync();
    return Results.LocalRedirect("/login");
}).RequireAuthorization("PasswordChangeAllowed");

app.MapPost("/account/change-password-submit", async (HttpContext http, IAntiforgery antiforgery, UserManager<AppUser> userManager, SignInManager<AppUser> signInManager, IDbContextFactory<HpmDbContext> dbFactory) =>
{
    await antiforgery.ValidateRequestAsync(http);
    var form = await http.Request.ReadFormAsync();
    var currentPassword = form["CurrentPassword"].ToString();
    var newPassword = form["NewPassword"].ToString();
    var confirmPassword = form["ConfirmPassword"].ToString();
    if (!string.Equals(newPassword, confirmPassword, StringComparison.Ordinal))
        return Results.LocalRedirect("/account/change-password?error=mismatch");

    var user = await userManager.GetUserAsync(http.User);
    if (user is null) return Results.LocalRedirect("/login");
    var result = await userManager.ChangePasswordAsync(user, currentPassword, newPassword);
    if (!result.Succeeded) return Results.LocalRedirect("/account/change-password?error=invalid");

    user.MustChangePassword = false;
    var updateResult = await userManager.UpdateAsync(user);
    if (!updateResult.Succeeded) return Results.LocalRedirect("/account/change-password?error=invalid");

    await signInManager.RefreshSignInAsync(user);
    await using var db = await dbFactory.CreateDbContextAsync();
    db.AuditLogs.Add(new HPM.Web.Data.Entities.AuditLog
    {
        UserID = user.Id,
        UserName = user.UserName ?? "unknown",
        Action = "Update",
        EntityName = "AppUser",
        EntityID = user.Id.ToString(),
        ChangedFields = "Password changed by account owner",
        EventTime = DateTime.UtcNow
    });
    await db.SaveChangesAsync();
    return Results.LocalRedirect(await userManager.IsInRoleAsync(user, RoleNames.AppOwner) ? "/app-owner" : "/account/change-password?success=1");
}).RequireAuthorization("PasswordChangeAllowed");

app.MapPost("/account/update-profile-submit", async (HttpContext http, IAntiforgery antiforgery, UserManager<AppUser> userManager, SignInManager<AppUser> signInManager, IDbContextFactory<HpmDbContext> dbFactory) =>
{
    await antiforgery.ValidateRequestAsync(http);
    var form = await http.Request.ReadFormAsync();
    var displayName = form["DisplayName"].ToString().Trim();
    if (displayName.Length is < 2 or > 100 || AppUser.IsGenericRoleTitle(displayName))
        return Results.LocalRedirect("/account/change-password?profileError=invalid");

    var user = await userManager.GetUserAsync(http.User);
    if (user is null) return Results.LocalRedirect("/login");

    var previousName = user.DisplayName;
    user.DisplayName = displayName;
    var updateResult = await userManager.UpdateAsync(user);
    if (!updateResult.Succeeded) return Results.LocalRedirect("/account/change-password?profileError=invalid");

    await signInManager.RefreshSignInAsync(user);
    await using var db = await dbFactory.CreateDbContextAsync();
    db.AuditLogs.Add(new HPM.Web.Data.Entities.AuditLog
    {
        UserID = user.Id,
        UserName = user.UserName ?? "unknown",
        Action = "Update",
        EntityName = "AppUser",
        EntityID = user.Id.ToString(),
        ChangedFields = $"DisplayName: {previousName} -> {displayName}",
        EventTime = DateTime.UtcNow
    });
    await db.SaveChangesAsync();
    return Results.LocalRedirect("/account/change-password?profileSaved=1");
}).RequireAuthorization("PasswordChangeAllowed");

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

static string SafeReturnUrl(string? returnUrl)
{
    if (string.IsNullOrWhiteSpace(returnUrl) || !returnUrl.StartsWith('/') || returnUrl.StartsWith("//")) return "/";
    return returnUrl;
}
