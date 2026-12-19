using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace scienthub.Models;

/// <summary>
/// One signed-in browser. Maps to the MySQL table `session` (see Database/session.sql).
/// </summary>
[Table("session")]
public class UserSession
{
    /// <summary>SHA-256 (hex) of the token held in the browser cookie.</summary>
    [Key]
    [Column("id_session", TypeName = "char(64)")]
    public string IdSession { get; set; } = null!;

    [Column("user_id")]
    public int UserId { get; set; }

    [Column("created_at_session", TypeName = "datetime(6)")]
    public DateTime CreatedAtSession { get; set; }

    [Column("expires_at_session", TypeName = "datetime(6)")]
    public DateTime ExpiresAtSession { get; set; }

    [ForeignKey(nameof(UserId))]
    public virtual User? User { get; set; }
}

// Adds the table to the existing context from here, so Models/ApplicationDbContext.cs stays untouched.
public partial class ApplicationDbContext
{
    public virtual DbSet<UserSession> Sessions { get; set; }
}
