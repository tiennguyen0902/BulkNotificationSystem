using Microsoft.EntityFrameworkCore;
using Notification.Domain.Entities;

namespace Notification.Infrastructure.Data.Seed;

public static class DbSeeder
{
    public static async Task SeedAsync(AppDbContext db)
    {
        var departments = new[]
        {
            (Name: "Ban giám đốc", Count: 5),
            (Name: "Nhân sự", Count: 10),
            (Name: "Kỹ thuật", Count: 35),
            (Name: "Marketing", Count: 20),
            (Name: "Kinh doanh", Count: 20),
            (Name: "Kế toán", Count: 10)
        };

        var firstNames = new[]
        {
            "An", "Bình", "Châu", "Dũng", "Hà",
            "Hải", "Hạnh", "Hùng", "Lan", "Linh",
            "Minh", "Nam", "Ngọc", "Phong", "Trang",
            "Tuấn", "Thảo", "Huy", "Anh", "Quân"
        };

        var lastNames = new[]
        {
            "Nguyễn", "Trần", "Lê", "Phạm",
            "Hoàng", "Vũ", "Đặng", "Bùi"
        };

        var random = new Random(42);

        var existingDepartments =
            await db.Departments.ToDictionaryAsync(x => x.Name);

        var existingCodes =
            (await db.Employees
                .Select(x => x.EmployeeCode)
                .ToListAsync()).ToHashSet();

        int employeeNumber = 1;

        foreach (var item in departments)
        {
            if (!existingDepartments.TryGetValue(
                item.Name, out var department))
            {
                department = new Department
                {
                    Name = item.Name,
                    Description = $"Phòng ban {item.Name}"
                };

                db.Departments.Add(department);
                existingDepartments.Add(item.Name, department);
            }

            for (int i = 0; i < item.Count; i++)
            {
                var code = $"NV{employeeNumber:D3}";

                var fullName =
                    $"{lastNames[random.Next(lastNames.Length)]} " +
                    $"{firstNames[random.Next(firstNames.Length)]}";

                if (!existingCodes.Contains(code))
                {
                    var employee = new Employee
                    {
                        DepartmentId = department.Id,
                        EmployeeCode = code,
                        FullName = fullName,
                        Email = $"{code.ToLowerInvariant()}@company.example",
                        IsActive = true
                    };

                    db.Employees.Add(employee);
                    existingCodes.Add(code);
                }

                employeeNumber++;
            }
        }

        await db.SaveChangesAsync();
    }
}
