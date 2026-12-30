using Microsoft.EntityFrameworkCore;

namespace Wei.Service.Models;

/// <summary>資料庫的函式：從資料庫產生的模型不包括函式，這裡接上</summary>
public partial class WeiContext
{
    /// <summary>找最像的：分數由資料庫算</summary>
    public IQueryable<Ranked> plan_rank(string? project, string sentence, Pgvector.Vector vector, int most) => FromExpression(() => plan_rank(project, sentence, vector, most));

    /// <summary>接上函式：查詢寫得到它</summary>
    partial void OnModelCreatingPartial(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Ranked>().HasNoKey().ToTable((string?)null);
        modelBuilder.HasDbFunction(typeof(WeiContext).GetMethod(nameof(plan_rank))!).HasSchema("plan");
    }
}

/// <summary>最像的一筆：資料庫算好的編號和分數</summary>
public sealed class Ranked
{
    public int id { get; set; }

    public float score { get; set; }
}
