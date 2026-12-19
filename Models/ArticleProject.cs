using System.ComponentModel.DataAnnotations.Schema;

namespace scienthub.Models;

// Project fields added to the scaffolded Article (see Database/project.sql).
// Kept in its own file so re-scaffolding Models/Article.cs never wipes them.
public partial class Article
{
    [Column("description_article")]
    public string? DescriptionArticle { get; set; }

    [Column("topic_article")]
    public string? TopicArticle { get; set; }

    /// <summary>File name of the cover picture inside the project folder (cover.png ...), or null.</summary>
    [Column("picture_article")]
    public string? PictureArticle { get; set; }

    /// <summary>Only published projects appear in browse.</summary>
    [Column("is_published_article")]
    public bool IsPublishedArticle { get; set; }

    [Column("created_at_article", TypeName = "datetime(6)")]
    public DateTime CreatedAtArticle { get; set; }

    [Column("updated_at_article", TypeName = "datetime(6)")]
    public DateTime UpdatedAtArticle { get; set; }
}
