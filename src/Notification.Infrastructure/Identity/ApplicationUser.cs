using Microsoft.AspNetCore.Identity;
using Notification.Domain.Entities;

namespace Notification.Infrastructure.Identity;

public class ApplicationUser : IdentityUser<Guid>
{
    public Guid? EmployeeId { get; set; }

    public Employee? Employee { get; set; }

    public string FullName { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAt { get; set; }
        = DateTime.UtcNow;
}
