using System.ComponentModel.DataAnnotations.Schema;

namespace scienthub.Models;

// Profile fields added to the scaffolded User (see Database/profile.sql).
// Kept in its own file so re-scaffolding Models/User.cs never wipes them.
public partial class User
{
    [Column("full_name_user")]
    public string? FullNameUser { get; set; }

    [Column("institution_user")]
    public string? InstitutionUser { get; set; }

    [Column("research_field_user")]
    public string? ResearchFieldUser { get; set; }

    [Column("website_user")]
    public string? WebsiteUser { get; set; }

    [Column("bio_user")]
    public string? BioUser { get; set; }

    /// <summary>File name of the profile picture inside the user's "profile" folder (avatar.png ...), or null.</summary>
    [Column("picture_user")]
    public string? PictureUser { get; set; }

    /// <summary>Set whenever the picture changes. It is the "v" of the picture address, so browsers refetch a new picture.</summary>
    [Column("picture_updated_at_user", TypeName = "datetime(6)")]
    public DateTime? PictureUpdatedAtUser { get; set; }
}
