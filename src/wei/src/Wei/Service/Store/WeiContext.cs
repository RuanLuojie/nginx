using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Wei.Service.Models;

/// <summary>資料庫的函式：從資料庫產生的模型不包括函式，這裡接上</summary>
public partial class WeiContext
{
    /// <summary>找最像的：分數由資料庫算</summary>
    public IQueryable<Ranked> plan_rank(string? project, string sentence, Pgvector.Vector vector, int most) => FromExpression(() => plan_rank(project, sentence, vector, most));

    /// <summary>照名稱拿幾個功能：哪幾筆由資料庫挑</summary>
    public IQueryable<Picked> plan_pick(string project, List<string> features) => FromExpression(() => plan_pick(project, features));

    /// <summary>搬進 0.10.0 的 PLAN：交回搬了幾筆</summary>
    public IQueryable<Moved> plan_move(JsonDocument old) => FromExpression(() => plan_move(old));

    /// <summary>接上函式：查詢寫得到它；資料庫判斷好的三欄，寫完就讀回來</summary>
    partial void OnModelCreatingPartial(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Ranked>().HasNoKey().ToTable((string?)null);
        modelBuilder.HasDbFunction(typeof(WeiContext).GetMethod(nameof(plan_rank))!).HasSchema("dbo");
        modelBuilder.Entity<Picked>().HasNoKey().ToTable((string?)null);
        modelBuilder.HasDbFunction(typeof(WeiContext).GetMethod(nameof(plan_pick))!).HasSchema("dbo");
        modelBuilder.Entity<talk>().Property(row => row.denied).ValueGeneratedOnAddOrUpdate();
        modelBuilder.Entity<talk>().Property(row => row.told).ValueGeneratedOnAddOrUpdate();
        modelBuilder.Entity<talk>().Property(row => row.instead).ValueGeneratedOnAddOrUpdate();
        modelBuilder.Entity<Moved>().HasNoKey().ToTable((string?)null);
        modelBuilder.HasDbFunction(typeof(WeiContext).GetMethod(nameof(plan_move))!).HasSchema("dbo");
    }
}

/// <summary>挑到的一筆：編號，和它是第幾個名稱的</summary>
public sealed class Picked
{
    public int id { get; set; }

    public long at { get; set; }
}

/// <summary>搬完的結果：搬了幾筆</summary>
public sealed class Moved
{
    public int moved { get; set; }
}

/// <summary>最像的一筆：資料庫算好的編號和分數</summary>
public sealed class Ranked
{
    public int id { get; set; }

    public float score { get; set; }
}
