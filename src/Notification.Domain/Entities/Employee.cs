namespace Notification.Domain.Entities;

public class Employee
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid DepartmentId { get; set; }

    public string EmployeeCode { get; set; }
        = string.Empty;

    public string FullName { get; set; }
        = string.Empty;

    public string Email { get; set; }
        = string.Empty;

    public bool IsActive { get; set; } = true;

    public DateTime CreatedAt { get; set; }
        = DateTime.UtcNow;

    public Department Department { get; set; } = null!;

    public ICollection<Delivery> Deliveries { get; set; }
        = new List<Delivery>();
}
