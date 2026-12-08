using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SecureGate1.Data;
using SecureGate1.Models;
using SecureGate1.Security;
using SecureGate1.Services;

namespace SecureGate.Tests;

public class SqlServerTests : IAsyncLifetime
{
    private readonly string _databaseName = "DB_SecureGate_Tests_" + Guid.NewGuid().ToString("N");
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private string ConnectionString =>
        $"Server=.\\SQLEXPRESS;Database={_databaseName};Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=True";

    public async Task InitializeAsync()
    {
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = CreateContext();
        await db.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task RecoveryCode_IsStoredAsAHash_AndCanBeRedeemedOnlyOnce()
    {
        var userId = await CreateUserAsync("once");
        await using var db = CreateContext();
        var service = CreateRecoveryService(db);
        var codes = await service.GenerateAsync(userId, userId);
        var stored = await db.UserRecoveryCodes.AsNoTracking().Where(c => c.UserId == userId).ToListAsync();
        Assert.Equal(10, stored.Count);
        foreach (var row in stored)
        {
            var hashText = Convert.ToHexString(row.CodeHash);
            foreach (var code in codes)
            {
                Assert.DoesNotContain(code.Replace("-", "", StringComparison.Ordinal), hashText, StringComparison.OrdinalIgnoreCase);
            }
        }

        Assert.True(await service.RedeemAsync(userId, codes[0].ToLowerInvariant()));
        Assert.False(await service.RedeemAsync(userId, codes[0]));
    }

    [Fact]
    public async Task RecoveryCode_ConcurrentRedemption_AllowsOnlyOneWinner()
    {
        var userId = await CreateUserAsync("race");
        string code;
        await using (var setup = CreateContext())
        {
            var codes = await CreateRecoveryService(setup).GenerateAsync(userId, userId);
            code = codes[0];
        }

        var results = await Task.WhenAll(
            RedeemOnNewContextAsync(userId, code),
            RedeemOnNewContextAsync(userId, code));

        Assert.Equal(1, results.Count(success => success));
        await using var db = CreateContext();
        var row = await db.UserRecoveryCodes.SingleAsync(c => c.UserId == userId && c.UsedAtUtc != null);
        Assert.NotNull(row.UsedAtUtc);
    }

    [Fact]
    public async Task AuditLog_RejectsUpdateAndDelete()
    {
        await using var db = CreateContext();
        db.AuthenticationAuditLogs.Add(new AuthenticationAuditLog
        {
            OccurredAtUtc = DateTime.UtcNow,
            EventType = EventTypes.PasswordFailed,
            Outcome = Outcomes.Failure,
            Severity = Severities.Info,
            Details = "trigger test"
        });
        await db.SaveChangesAsync();

        var deleteError = await Record.ExceptionAsync(() => db.Database.ExecuteSqlRawAsync("DELETE FROM AuthenticationAuditLogs"));
        var updateError = await Record.ExceptionAsync(() => db.Database.ExecuteSqlRawAsync("UPDATE AuthenticationAuditLogs SET Outcome = 'Success'"));

        Assert.NotNull(deleteError);
        Assert.NotNull(updateError);
        Assert.Contains("append-only", deleteError!.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("append-only", updateError!.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, await db.AuthenticationAuditLogs.CountAsync());
    }

    [Fact]
    public async Task IncidentSessionNotification_PersistWithSqlConstraints()
    {
        var empId = await CreateUserAsync("emp_sql");
        var officerId = await CreateUserAsync("so_sql");
        await using var db = CreateContext();
        var now = DateTime.UtcNow;

        db.UserSessions.Add(new UserSession
        {
            SessionId = Guid.NewGuid().ToString("N"),
            UserId = empId,
            IpAddress = "203.0.113.5",
            DeviceName = "Windows PC",
            BrowserName = "Microsoft Edge",
            DeviceFingerprint = "Windows PC|Microsoft Edge",
            CreatedAtUtc = now,
            LastActivityAtUtc = now,
            ExpiresAtUtc = now.AddHours(8),
            IsRevoked = false
        });

        var alert = new SecurityAlert
        {
            RuleKey = "incident-INC-SQL-0001",
            Title = "Employee report INC-SQL-0001",
            Severity = Severities.Medium,
            Status = AlertStatuses.Open,
            TargetUserId = empId,
            CreatedAtUtc = now
        };
        db.SecurityAlerts.Add(alert);
        await db.SaveChangesAsync();

        var incident = new SecurityIncident
        {
            IncidentCode = "INC-SQL-0001",
            EmployeeId = empId,
            LinkedAlertId = alert.AlertId,
            Category = IncidentCategories.UnrecognizedLogin,
            Description = "Suspicious sign-in reported in SQL Server test.",
            Status = IncidentStatuses.PendingInvestigation,
            AssignedOfficerId = officerId,
            ResponsibleRole = "Security Officer",
            AssessmentOutcome = IncidentAssessments.None,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        db.SecurityIncidents.Add(incident);
        await db.SaveChangesAsync();

        db.SecurityIncidentHistories.Add(new SecurityIncidentHistory
        {
            IncidentId = incident.IncidentId,
            NewStatus = IncidentStatuses.PendingInvestigation,
            ActionName = "Incident Reported",
            ChangedByUserId = empId,
            ChangedByRole = "Employee",
            OccurredAtUtc = now
        });

        db.SecurityNotifications.Add(new SecurityNotification
        {
            UserId = officerId,
            Title = "New incident",
            Message = "Review required",
            Category = NotificationCategories.IncidentSubmitted,
            Severity = Severities.Medium,
            RelatedIncidentId = incident.IncidentId,
            CreatedAtUtc = now
        });

        db.MfaResetRequests.Add(new MfaResetRequest
        {
            TargetUserId = empId,
            RequesterUserId = empId,
            RequestType = AssistanceRequestTypes.LostAuthenticator,
            VerificationMethod = VerificationMethods.SelfServiceRequest,
            Notes = "Lost phone",
            Status = ResetRequestStatuses.Pending,
            CreatedAtUtc = now
        });

        await db.SaveChangesAsync();

        Assert.Equal(1, await db.UserSessions.CountAsync(s => s.UserId == empId));
        Assert.Equal(1, await db.SecurityIncidents.CountAsync(i => i.IncidentCode == "INC-SQL-0001"));
        Assert.Equal(1, await db.SecurityIncidentHistories.CountAsync(h => h.IncidentId == incident.IncidentId));
        Assert.Equal(1, await db.SecurityNotifications.CountAsync(n => n.UserId == officerId));
        Assert.Equal(1, await db.MfaResetRequests.CountAsync(r => r.TargetUserId == empId && r.VerificationMethod == VerificationMethods.SelfServiceRequest));
    }

    [Fact]
    public async Task EmployeeDashboardAndIncidentQueries_TranslateOnSqlServer()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddDbContext<ApplicationDbContext>(o => o.UseSqlServer(ConnectionString));
        services.AddDbContextFactory<ApplicationDbContext>(o => o.UseSqlServer(ConnectionString));
        services.AddIdentity<ApplicationUser, IdentityRole>(o =>
            {
                o.Password.RequiredLength = 12;
                o.Password.RequireDigit = false;
                o.Password.RequireLowercase = false;
                o.Password.RequireUppercase = false;
                o.Password.RequireNonAlphanumeric = false;
            })
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddDefaultTokenProviders();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(Options.Create(new SecurityPolicyOptions()));
        services.AddSingleton(new RecoveryCodeKey(_key));
        services.AddHttpContextAccessor();
        services.AddScoped<AlertService>();
        services.AddScoped<AuditService>();
        services.AddScoped<NotificationService>();
        services.AddScoped<SessionService>();
        services.AddScoped<LoginActivityService>();
        services.AddScoped<SettingsService>();
        services.AddScoped<FailureWindow>();
        services.AddScoped<TotpService>();
        services.AddScoped<RecoveryCodeService>();
        services.AddScoped<MfaService>();
        services.AddScoped<UserAdministrationService>();
        services.AddScoped<MfaResetService>();
        services.AddScoped<IncidentService>();
        services.AddScoped<DashboardService>();

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var r in new[] { Roles.Employee, Roles.SecurityOfficer, Roles.Administrator })
        {
            if (!await roles.RoleExistsAsync(r))
                await roles.CreateAsync(new IdentityRole(r));
        }

        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var emp = new ApplicationUser
        {
            UserName = "sql_emp@example.com",
            Email = "sql_emp@example.com",
            DisplayName = "SQL Employee",
            EmailConfirmed = true,
            IsActive = true,
            CreatedAtUtc = DateTime.UtcNow
        };
        await users.CreateAsync(emp, "SecureGate-Test-Pass1!");
        await users.AddToRoleAsync(emp, Roles.Employee);

        var audit = scope.ServiceProvider.GetRequiredService<AuditService>();
        var loginEventId = await audit.WriteAsync(new AuditWrite
        {
            EventType = EventTypes.LoginSucceeded,
            Outcome = Outcomes.Success,
            ActorUserId = emp.Id,
            TargetUserId = emp.Id,
            SubjectIdentifier = emp.Email,
            IpAddress = "203.0.113.42",
            Details = "SQL test sign-in"
        });

        var sessions = scope.ServiceProvider.GetRequiredService<SessionService>();
        var (sid, _, _) = await sessions.CreateSessionAsync(emp.Id, "203.0.113.42", "Mozilla/5.0 Chrome/125.0");
        Assert.True(await sessions.ValidateAndTouchAsync(emp.Id, sid));
        Assert.Single(await sessions.ListActiveAsync(emp.Id, sid));

        var incidents = scope.ServiceProvider.GetRequiredService<IncidentService>();
        var (incRes, incId, _) = await incidents.CreateReportAsync(emp.Id, IncidentCategories.UnrecognizedLogin, "Unrecognized login test on SQL Server.", loginEventId, null);
        Assert.True(incRes.Succeeded);
        Assert.NotNull(await incidents.GetDetailForEmployeeAsync(emp.Id, incId!.Value));
        Assert.NotNull(await incidents.GetDetailForMonitoringAsync(incId.Value));
        Assert.Single((await incidents.SearchForMonitoringAsync(new IncidentQuery { Page = 1, PageSize = 10 })).Items);

        var loginActivity = scope.ServiceProvider.GetRequiredService<LoginActivityService>();
        var activityPage = await loginActivity.SearchForEmployeeAsync(emp.Id, null, null, null, 1, 10);
        Assert.Single(activityPage.Items);
        Assert.True(activityPage.Items[0].HasIncidentReport);

        var dashboard = scope.ServiceProvider.GetRequiredService<DashboardService>();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, emp.Id),
            new Claim(ClaimTypes.Role, Roles.Employee),
            new Claim(AppClaims.Amr, AppClaims.Mfa)
        ], "Test"));
        var payload = await dashboard.GetAsync(principal, DashboardPresets.Last7Days, null, null);
        Assert.Null(payload.Error);
        Assert.NotNull(payload.Employee);
        Assert.Equal(1, payload.Employee!.ActiveSessionsCount);
        Assert.Equal(1, payload.Employee.OpenIncidentsCount);
        Assert.Equal(1, payload.Employee.RecentLoginAttemptsCount);
    }

    [Fact]
    public async Task Inventory_SqlConstraints_AppendOnlyTrigger_AndQueries_WorkOnSqlServer()
    {
        await using var provider = BuildInventorySqlProvider();
        string empId;
        await using (var setupScope = provider.CreateAsyncScope())
        {
            var roles = setupScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            if (!await roles.RoleExistsAsync(Roles.Employee))
                await roles.CreateAsync(new IdentityRole(Roles.Employee));

            var users = setupScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var emp = new ApplicationUser
            {
                UserName = "inv_sql_emp@example.com",
                Email = "inv_sql_emp@example.com",
                DisplayName = "SQL Inventory Employee",
                EmailConfirmed = true,
                IsActive = true,
                CreatedAtUtc = DateTime.UtcNow
            };
            await users.CreateAsync(emp, "SecureGate-Test-Pass1!");
            await users.AddToRoleAsync(emp, Roles.Employee);
            empId = emp.Id;

            var inv = setupScope.ServiceProvider.GetRequiredService<InventoryService>();
            var categories = await inv.ListCategoriesAsync();
            Assert.Equal(9, categories.Count);

            var created = await inv.CreateProductAsync(empId, new CreateProductInput
            {
                ProductName = "Window AC 1.0HP",
                CategoryId = categories[0].CategoryId,
                Brand = "Kolin",
                Model = "KAG-100WC",
                SerialNumber = "KOL-SQL-01",
                InitialQuantity = 5,
                Unit = InventoryUnits.Unit,
                MinimumStockLevel = 2,
                Location = "Storage Room 1"
            });
            Assert.True(created.Succeeded, created.Message);

            var dash = await inv.GetDashboardAsync();
            Assert.Equal(1, dash.TotalProducts);
            Assert.Equal(5, dash.TotalStock);

            var page = await inv.SearchProductsAsync(new InventoryProductQuery { Search = "kolin", Page = 1, PageSize = 10 });
            Assert.Single(page.Items);
            Assert.False(string.IsNullOrEmpty(page.Items[0].RowVersionBase64));

            var detail = await inv.GetProductDetailAsync(created.ProductId!.Value);
            Assert.NotNull(detail);
            Assert.Single(detail!.RecentTransactions);

            var txPage = await inv.SearchTransactionsAsync(new InventoryTransactionQuery { Search = "window", Page = 1, PageSize = 10 });
            Assert.Single(txPage.Items);
        }

        // Verify append-only trigger, Restrict FK delete, and non-negative CHECK constraint on real SQL Server
        await using var db = CreateContext();
        var updateErr = await Record.ExceptionAsync(() =>
            db.Database.ExecuteSqlRawAsync("UPDATE InventoryTransactions SET Quantity = 999"));
        var deleteTxErr = await Record.ExceptionAsync(() =>
            db.Database.ExecuteSqlRawAsync("DELETE FROM InventoryTransactions"));
        var deleteProdErr = await Record.ExceptionAsync(() =>
            db.Database.ExecuteSqlRawAsync("DELETE FROM InventoryProducts"));
        var negQtyErr = await Record.ExceptionAsync(() =>
            db.Database.ExecuteSqlRawAsync("UPDATE InventoryProducts SET Quantity = -1"));

        Assert.NotNull(updateErr);
        Assert.Contains("append-only", updateErr!.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(deleteTxErr);
        Assert.Contains("append-only", deleteTxErr!.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(deleteProdErr);
        Assert.NotNull(negQtyErr);
        Assert.Equal(1, await db.InventoryTransactions.CountAsync());
        Assert.Equal(5, (await db.InventoryProducts.SingleAsync()).Quantity);
    }

    [Fact]
    public async Task Inventory_ConcurrentTransactions_PreventOversellingLostUpdatesAndDuplicates()
    {
        await using var provider = BuildInventorySqlProvider();
        string emp1Id;
        string emp2Id;
        long productId;
        long initialStockOutId;
        var today = DateOnly.FromDateTime(DateTime.Now);

        await using (var scope = provider.CreateAsyncScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            if (!await roles.RoleExistsAsync(Roles.Employee))
                await roles.CreateAsync(new IdentityRole(Roles.Employee));

            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var e1 = new ApplicationUser { UserName = "race1@example.com", Email = "race1@example.com", DisplayName = "Race Emp 1", EmailConfirmed = true, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
            var e2 = new ApplicationUser { UserName = "race2@example.com", Email = "race2@example.com", DisplayName = "Race Emp 2", EmailConfirmed = true, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
            await users.CreateAsync(e1, "SecureGate-Test-Pass1!");
            await users.AddToRoleAsync(e1, Roles.Employee);
            await users.CreateAsync(e2, "SecureGate-Test-Pass1!");
            await users.AddToRoleAsync(e2, Roles.Employee);
            emp1Id = e1.Id;
            emp2Id = e2.Id;

            var inv = scope.ServiceProvider.GetRequiredService<InventoryService>();
            var created = await inv.CreateProductAsync(emp1Id, new CreateProductInput
            {
                ProductName = "Concurrent Electric Fan",
                CategoryId = 4,
                Brand = "Standard",
                Model = "STF-16",
                InitialQuantity = 10,
                Unit = InventoryUnits.Unit,
                MinimumStockLevel = 3
            });
            Assert.True(created.Succeeded);
            productId = created.ProductId!.Value;
        }

        // 5 simultaneous Stock Out requests of 4 units against 10 available -> exactly 2 succeed (10 -> 6 -> 2)
        var outTasks = Enumerable.Range(0, 5).Select(async idx =>
        {
            await using var s = provider.CreateAsyncScope();
            var inv = s.ServiceProvider.GetRequiredService<InventoryService>();
            return await inv.RecordStockOutAsync(idx % 2 == 0 ? emp1Id : emp2Id, new StockOutInput
            {
                ProductId = productId,
                Quantity = 4,
                TransactionDate = today,
                Reason = StockOutReasons.EmployeeIssuance,
                RecipientOrDepartment = $"Dept {idx}",
                IdempotencyKey = Guid.NewGuid().ToString("N")
            });
        });
        var outResults = await Task.WhenAll(outTasks);
        Assert.Equal(2, outResults.Count(r => r.Succeeded));
        Assert.Equal(3, outResults.Count(r => !r.Succeeded));
        initialStockOutId = outResults.First(r => r.Succeeded).TransactionId!.Value;

        await using (var verify = CreateContext())
            Assert.Equal(2, (await verify.InventoryProducts.SingleAsync(p => p.ProductId == productId)).Quantity);

        // 4 simultaneous Stock In requests of +3 units -> exact +12 (2 -> 14), no lost updates
        var inTasks = Enumerable.Range(0, 4).Select(async idx =>
        {
            await using var s = provider.CreateAsyncScope();
            var inv = s.ServiceProvider.GetRequiredService<InventoryService>();
            return await inv.RecordStockInAsync(idx % 2 == 0 ? emp1Id : emp2Id, new StockInInput
            {
                ProductId = productId,
                Quantity = 3,
                TransactionDate = today,
                IdempotencyKey = Guid.NewGuid().ToString("N")
            });
        });
        var inResults = await Task.WhenAll(inTasks);
        Assert.All(inResults, r => Assert.True(r.Succeeded, r.Message));

        // 2 simultaneous Stock In submissions sharing the SAME IdempotencyKey -> exactly 1 wins (+5 -> 19)
        var sharedKey = Guid.NewGuid().ToString("N");
        var dupTasks = Enumerable.Range(0, 2).Select(async _ =>
        {
            await using var s = provider.CreateAsyncScope();
            var inv = s.ServiceProvider.GetRequiredService<InventoryService>();
            return await inv.RecordStockInAsync(emp1Id, new StockInInput
            {
                ProductId = productId,
                Quantity = 5,
                TransactionDate = today,
                IdempotencyKey = sharedKey
            });
        });
        var dupResults = await Task.WhenAll(dupTasks);
        Assert.Equal(1, dupResults.Count(r => r.Succeeded));
        Assert.Equal(1, dupResults.Count(r => !r.Succeeded && r.IsDuplicateSubmission));

        // 2 simultaneous reversals of the same Stock Out -> exactly 1 wins (+4 -> 23)
        var revTasks = Enumerable.Range(0, 2).Select(async _ =>
        {
            await using var s = provider.CreateAsyncScope();
            var inv = s.ServiceProvider.GetRequiredService<InventoryService>();
            return await inv.ReverseTransactionAsync(emp2Id, new ReverseTransactionInput
            {
                OriginalTransactionId = initialStockOutId,
                Remarks = "Concurrent reversal guard check",
                IdempotencyKey = Guid.NewGuid().ToString("N")
            });
        });
        var revResults = await Task.WhenAll(revTasks);
        Assert.Equal(1, revResults.Count(r => r.Succeeded));
        Assert.Equal(1, revResults.Count(r => !r.Succeeded));

        await using var finalDb = CreateContext();
        var finalProduct = await finalDb.InventoryProducts.SingleAsync(p => p.ProductId == productId);
        Assert.Equal(23, finalProduct.Quantity);
    }

    private ServiceProvider BuildInventorySqlProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddDbContext<ApplicationDbContext>(o => o.UseSqlServer(ConnectionString));
        services.AddDbContextFactory<ApplicationDbContext>(o => o.UseSqlServer(ConnectionString));
        services.AddIdentity<ApplicationUser, IdentityRole>(o =>
            {
                o.Password.RequiredLength = 12;
                o.Password.RequireDigit = false;
                o.Password.RequireLowercase = false;
                o.Password.RequireUppercase = false;
                o.Password.RequireNonAlphanumeric = false;
            })
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddDefaultTokenProviders();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(Options.Create(new SecurityPolicyOptions()));
        services.AddHttpContextAccessor();
        services.AddScoped<AlertService>();
        services.AddScoped<AuditService>();
        services.AddScoped<InventoryService>();
        return services.BuildServiceProvider();
    }

    private async Task<bool> RedeemOnNewContextAsync(string userId, string code)
    {
        await using var db = CreateContext();
        return await CreateRecoveryService(db).RedeemAsync(userId, code);
    }

    private RecoveryCodeService CreateRecoveryService(ApplicationDbContext db)
    {
        var factory = new TestContextFactory(ConnectionString);
        var alerts = new AlertService(factory, TimeProvider.System);
        var audit = new AuditService(factory, alerts, new HttpContextAccessor(), TimeProvider.System, NullLogger<AuditService>.Instance);
        return new RecoveryCodeService(db, new RecoveryCodeKey(_key), Options.Create(new SecurityPolicyOptions()), audit, TimeProvider.System);
    }

    private async Task<string> CreateUserAsync(string name)
    {
        await using var db = CreateContext();
        var user = new ApplicationUser
        {
            Id = Guid.NewGuid().ToString(),
            UserName = name,
            NormalizedUserName = name.ToUpperInvariant(),
            Email = name + "@example.com",
            NormalizedEmail = (name + "@example.com").ToUpperInvariant(),
            DisplayName = "Test " + name,
            SecurityStamp = Guid.NewGuid().ToString(),
            ConcurrencyStamp = Guid.NewGuid().ToString(),
            CreatedAtUtc = DateTime.UtcNow,
            IsActive = true
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private ApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(ConnectionString).Options;
        return new ApplicationDbContext(options);
    }

    private sealed class TestContextFactory : IDbContextFactory<ApplicationDbContext>
    {
        private readonly string _connectionString;

        public TestContextFactory(string connectionString)
        {
            _connectionString = connectionString;
        }

        public ApplicationDbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(_connectionString).Options;
            return new ApplicationDbContext(options);
        }
    }
}
