using System;
using System.Collections.Generic;

namespace scienthub.Models;

public partial class Written
{
    public int? UserId { get; set; }

    public int? ArticleId { get; set; }

    public virtual Article? Article { get; set; }

    public virtual User? User { get; set; }
}
