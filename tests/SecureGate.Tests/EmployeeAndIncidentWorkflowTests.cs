using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SecureGate1.Data;
using SecureGate1.Models;
using SecureGate1.Security;
using SecureGate1.Services;
using AppRoles = SecureGate1.Security.Roles;

namespace SecureGate.Tests;

public class EmployeeAndIncidentWorkflowTests : IDisposable
{
    private readonly ServiceProvider _provider;
    private readonly string _emp1Id;
    private readonly string _emp2Id;
    private readonly string _officerId;
    private readonly string _adminId;

    public EmployeeAndIncidentWorkflowTests()
    {
        var services = new ServiceCollection();
        var databaseName = Guid.NewGuid().ToString();
        services.AddLogging();
        services.AddDataProtection();
        services.AddDbContext<ApplicationDbContext>(options => options.UseInMemoryDatabase(databaseName));
        services.AddDbContextFactory<ApplicationDbContext>(options => options.UseInMemoryDatabase(databaseName));
        services.AddIdentity<ApplicationUser, IdentityRole>(options =>
            {
                options.Password.RequiredLength = 12;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
            })
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddDefaultTokenProviders();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(Options.Create(new SecurityPolicyOptions()));
        services.AddSingleton(new RecoveryCodeKey(new byte[32]));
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

        _provider = services.BuildServiceProvider();
        (_emp1Id, _emp2Id, _officerId, _adminId) = SeedAsync().GetAwaiter().GetResult();
    }

    public void Dispose() => _provider.Dispose();

    private async Task<(string Emp1, string Emp2, string Officer, string Admin)> SeedAsync()
    {
        await using var scope = _provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.EnsureCreatedAsync();

        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in AppRoles.All)
        {
            if (!await roleManager.RoleExistsAsync(role))
                await roleManager.CreateAsync(new IdentityRole(role));
        }

        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var emp1 = await CreateUserAsync(users, "emp1@securegate.test", "Employee One", AppRoles.Employee);
        var emp2 = await CreateUserAsync(users, "emp2@securegate.test", "Employee Two", AppRoles.Employee);
        var officer = await CreateUserAsync(users, "officer@securegate.test", "Officer One", AppRoles.SecurityOfficer);
        var admin = await CreateUserAsync(users, "admin@securegate.test", "Admin One", AppRoles.Administrator);

        db.AuthenticationAuditLogs.AddRange(
            new AuthenticationAuditLog
            {
                OccurredAtUtc = DateTime.UtcNow.AddMinutes(-30),
                EventType = EventTypes.LoginSucceeded,
                Outcome = Outcomes.Success,
                Severity = Severities.Info,
                ActorUserId = emp1.Id,
                TargetUserId = emp1.Id,
                IpAddress = "203.0.113.10",
                UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/125.0",
                Details = "Authenticated session started."
            },
            new AuthenticationAuditLog
            {
                OccurredAtUtc = DateTime.UtcNow.AddMinutes(-20),
                EventType = EventTypes.PasswordFailed,
                Outcome = Outcomes.Failure,
                Severity = Severities.Medium,
                TargetUserId = emp2.Id,
                IpAddress = "198.51.100.77",
                UserAgent = "Mozilla/5.0 (Macintosh; Intel Mac OS X) Safari/605.1",
                Details = "Password sign-in failed."
            });
        await db.SaveChangesAsync();

        return (emp1.Id, emp2.Id, officer.Id, admin.Id);
    }

    private static async Task<ApplicationUser> CreateUserAsync(UserManager<ApplicationUser> users, string email, string name, string role)
    {
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            DisplayName = name,
            EmailConfirmed = true,
            IsActive = true,
            CreatedAtUtc = DateTime.UtcNow
        };
        var res = await users.CreateAsync(user, "SecureGate-Test-Pass1!");
        Assert.True(res.Succeeded, string.Join("; ", res.Errors.Select(e => e.Description)));
        await users.AddToRoleAsync(user, role);
        return user;
    }

    [Fact]
    public async Task LoginActivity_IsStrictlyIsolatedPerEmployee()
    {
        await using var scope = _provider.CreateAsyncScope();
        var activity = scope.ServiceProvider.GetRequiredService<LoginActivityService>();

        var emp1Page = await activity.SearchForEmployeeAsync(_emp1Id, null, null, null, 1, 10);
        Assert.Single(emp1Page.Items);
        Assert.Equal("203.0.113.10", emp1Page.Items[0].IpAddress);

        var emp2EventId = (await activity.SearchForEmployeeAsync(_emp2Id, null, null, null, 1, 10)).Items[0].EventId;
        Assert.Null(await activity.FindOwnEventAsync(_emp1Id, emp2EventId));
    }

    [Fact]
    public async Task SessionManagement_TracksNewDevices_AndEnforcesServerSideRevocation()
    {
        await using var scope = _provider.CreateAsyncScope();
        var sessions = scope.ServiceProvider.GetRequiredService<SessionService>();

        var (sid1, isNew1, _) = await sessions.CreateSessionAsync(
            _emp1Id, "10.0.0.1", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Edg/125.0");
        Assert.False(isNew1); // First session ever

        var (sid2, isNew2, _) = await sessions.CreateSessionAsync(
            _emp1Id, "10.0.0.2", "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0) Safari/604.1");
        Assert.True(isNew2); // New device detected

        Assert.True(await sessions.ValidateAndTouchAsync(_emp1Id, sid1));
        Assert.True(await sessions.ValidateAndTouchAsync(_emp1Id, sid2));

        // Employee 2 cannot terminate Employee 1's session
        var (crossAttempt, _) = await sessions.TerminateSessionAsync(_emp2Id, sid1, null);
        Assert.False(crossAttempt.Succeeded);
        Assert.True(await sessions.ValidateAndTouchAsync(_emp1Id, sid1));

        // Employee 1 logs out from all other devices while keeping sid1
        var othersResult = await sessions.TerminateOtherSessionsAsync(_emp1Id, sid1);
        Assert.True(othersResult.Succeeded);
        Assert.True(await sessions.ValidateAndTouchAsync(_emp1Id, sid1));
        Assert.False(await sessions.ValidateAndTouchAsync(_emp1Id, sid2));
    }

    [Fact]
    public async Task IncidentWorkflow_EndToEnd_EmployeeOfficerAdmin_EnforcesPermissionsAndStatusHistory()
    {
        await using var scope = _provider.CreateAsyncScope();
        var incidents = scope.ServiceProvider.GetRequiredService<IncidentService>();
        var sessions = scope.ServiceProvider.GetRequiredService<SessionService>();
        var notifications = scope.ServiceProvider.GetRequiredService<NotificationService>();
        var activity = scope.ServiceProvider.GetRequiredService<LoginActivityService>();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var (empSid, _, _) = await sessions.CreateSessionAsync(_emp1Id, "203.0.113.10", "Mozilla/5.0 Chrome/125.0");
        var emp1EventId = (await activity.SearchForEmployeeAsync(_emp1Id, null, null, null, 1, 10)).Items[0].EventId;

        // Non-employees cannot submit incident reports
        var (officerSubmit, _, _) = await incidents.CreateReportAsync(_officerId, IncidentCategories.UnrecognizedLogin, "Officer trying to submit", null, null);
        Assert.False(officerSubmit.Succeeded);

        // Employee submits report linked to login event
        var (createRes, incidentId, incidentCode) = await incidents.CreateReportAsync(
            _emp1Id,
            IncidentCategories.UnrecognizedLogin,
            "I did not sign in from this IP address earlier today.",
            emp1EventId,
            null);
        Assert.True(createRes.Succeeded);
        Assert.NotNull(incidentId);
        Assert.StartsWith("INC-", incidentCode);

        // Duplicate report for same open event is prevented
        var (dupRes, _, _) = await incidents.CreateReportAsync(
            _emp1Id,
            IncidentCategories.UnrecognizedLogin,
            "Duplicate report attempt.",
            emp1EventId,
            null);
        Assert.False(dupRes.Succeeded);

        // Employee 2 cannot view Employee 1's incident
        Assert.Null(await incidents.GetDetailForEmployeeAsync(_emp2Id, incidentId!.Value));

        // Linked SecurityAlert created and Security Officer notified
        var officerUnread = await notifications.GetUnreadCountAsync(_officerId);
        Assert.True(officerUnread >= 1);
        var createdIncident = await incidents.GetDetailForMonitoringAsync(incidentId.Value);
        Assert.NotNull(createdIncident);
        Assert.Equal(IncidentStatuses.PendingInvestigation, createdIncident!.Incident.Status);
        Assert.NotNull(createdIncident.Incident.LinkedAlertId);

        // Security Officer starts investigation
        var startRes = await incidents.StartInvestigationAsync(incidentId.Value, _officerId, "Checking source IP and session logs.");
        Assert.True(startRes.Succeeded);

        // Security Officer cannot perform Administrator-only disable action
        var officerDisable = await incidents.AdminDisableAccountAsync(incidentId.Value, _officerId, "DISABLE", "Unauthorized attempt");
        Assert.False(officerDisable.Succeeded);

        // Security Officer confirms unauthorized access & escalates immediately -> revokes active session & notifies Admin
        var confirmRes = await incidents.ConfirmUnauthorizedAccessAsync(
            incidentId.Value,
            _officerId,
            "Confirmed unauthorized sign-in from external IP.",
            "Reset password after administrator review.",
            escalateImmediately: true);
        Assert.True(confirmRes.Succeeded);
        Assert.False(await sessions.ValidateAndTouchAsync(_emp1Id, empSid));

        var escalated = await incidents.GetDetailForMonitoringAsync(incidentId.Value);
        Assert.Equal(IncidentStatuses.Escalated, escalated!.Incident.Status);
        Assert.True(await notifications.GetUnreadCountAsync(_adminId) >= 1);

        // Administrator cannot escalate (Escalate is SecurityOfficer-only)
        var adminEscalate = await incidents.EscalateToAdminAsync(incidentId.Value, _adminId, "Invalid");
        Assert.False(adminEscalate.Succeeded);

        // Security Officer cannot resolve an Escalated incident
        var officerResolve = await incidents.ResolveIncidentAsync(incidentId.Value, _officerId, "Officer resolve attempt", null);
        Assert.False(officerResolve.Succeeded);

        // Administrator disables, restores, issues temp password, and resolves incident
        var disableRes = await incidents.AdminDisableAccountAsync(incidentId.Value, _adminId, "DISABLE", "Temporarily locking compromised account.");
        Assert.True(disableRes.Succeeded);

        var restoreRes = await incidents.AdminRestoreAccountAsync(incidentId.Value, _adminId, "REACTIVATE", "Identity verified in person.");
        Assert.True(restoreRes.Succeeded);

        var pwRes = await incidents.AdminInitiatePasswordResetAsync(incidentId.Value, _adminId, "Issued temporary password.");
        Assert.True(pwRes.Succeeded);
        Assert.False(string.IsNullOrEmpty(pwRes.TemporaryPassword));

        var resolveRes = await incidents.ResolveIncidentAsync(incidentId.Value, _adminId, "Account secured and restored.", null);
        Assert.True(resolveRes.Succeeded);

        var finalDetail = await incidents.GetDetailForEmployeeAsync(_emp1Id, incidentId.Value);
        Assert.NotNull(finalDetail);
        Assert.Equal(IncidentStatuses.Resolved, finalDetail!.Status);
        Assert.True(finalDetail.History.Count >= 6);

        var linkedAlert = await db.SecurityAlerts.SingleAsync(a => a.AlertId == finalDetail.LinkedAlertId);
        Assert.Equal(AlertStatuses.Resolved, linkedAlert.Status);
    }

    [Fact]
    public async Task AccountAssistance_And_Notifications_EnforceRoleRules()
    {
        await using var scope = _provider.CreateAsyncScope();
        var resets = scope.ServiceProvider.GetRequiredService<MfaResetService>();
        var notifications = scope.ServiceProvider.GetRequiredService<NotificationService>();

        var submit = await resets.SubmitEmployeeAssistanceAsync(
            _emp1Id,
            AssistanceRequestTypes.PasswordReset,
            "I forgot my password after returning from leave.");
        Assert.True(submit.Succeeded);

        var empList = await resets.ListForEmployeeAsync(_emp1Id);
        Assert.Single(empList);
        var reqId = empList[0].MfaResetRequestId;

        // Employee cannot approve their own request
        var selfApprove = await resets.ApproveAsync(_emp1Id, reqId, "APPROVE RESET", "Self approval attempt");
        Assert.False(selfApprove.Succeeded);

        // Admin approves
        var adminApprove = await resets.ApproveAsync(_adminId, reqId, "APPROVE RESET", "Verified employee identity.");
        Assert.True(adminApprove.Succeeded);

        // Employee received notification and can mark read (while Emp2 cannot)
        var empNotifs = await notifications.SearchAsync(_emp1Id, true, null, 1, 10);
        Assert.True(empNotifs.UnreadCount >= 1);
        var firstId = empNotifs.Items[0].NotificationId;

        Assert.False(await notifications.MarkAsReadAsync(_emp2Id, firstId));
        Assert.True(await notifications.MarkAsReadAsync(_emp1Id, firstId));
    }
}

