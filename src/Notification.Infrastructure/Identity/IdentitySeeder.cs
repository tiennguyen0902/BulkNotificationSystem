using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Notification.Infrastructure.Data;

namespace Notification.Infrastructure.Identity;

public static class IdentitySeeder
{
    public static async Task SeedAsync(
        UserManager<ApplicationUser> userManager,
        RoleManager<IdentityRole<Guid>> roleManager,
        AppDbContext db,
        string adminPassword,
        string employeePassword)
    {
        string[] roles = ["Admin", "Employee"];

        foreach (var role in roles)
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                EnsureSuccess(await roleManager.CreateAsync(
                    new IdentityRole<Guid>(role)));
            }
        }

        const string adminEmail = "admin@company.example";

        var admin = await userManager.FindByEmailAsync(adminEmail);

        if (admin is null)
        {
            admin = new ApplicationUser
            {
                UserName = adminEmail,
                Email = adminEmail,
                FullName = "System Administrator",
                EmailConfirmed = true,
                IsActive = true
            };

            EnsureSuccess(await userManager.CreateAsync(
                admin, adminPassword));
        }

        if (!await userManager.IsInRoleAsync(admin, "Admin"))
        {
            EnsureSuccess(await userManager.AddToRoleAsync(
                admin, "Admin"));
        }

        var employees = await db.Employees
            .AsNoTracking()
            .Where(x => x.IsActive)
            .ToListAsync();

        foreach (var employee in employees)
        {
            var user = await userManager.FindByEmailAsync(
                employee.Email);

            if (user is null)
            {
                user = new ApplicationUser
                {
                    UserName = employee.Email,
                    Email = employee.Email,
                    FullName = employee.FullName,
                    EmployeeId = employee.Id,
                    EmailConfirmed = true,
                    IsActive = true
                };

                EnsureSuccess(await userManager.CreateAsync(
                    user, employeePassword));
            }

            if (!await userManager.IsInRoleAsync(user, "Employee"))
            {
                EnsureSuccess(await userManager.AddToRoleAsync(
                    user, "Employee"));
            }
        }
    }

    private static void EnsureSuccess(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                string.Join("; ",
                    result.Errors.Select(x => x.Description)));
        }
    }
}
