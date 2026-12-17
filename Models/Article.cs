using System;
using System.Collections.Generic;

namespace scienthub.Models;

public partial class Article
{
    public int IdArticle { get; set; }

    public string? NameArticle { get; set; }

    public string? FolderNameArticle { get; set; }
}
