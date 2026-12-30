using Microsoft.EntityFrameworkCore;
using Npgsql;
using Wei.Service.Models;

namespace Wei.Service.Store;

/// <summary>PLAN 的讀寫：唯一碰 plan 這張表的地方</summary>
public sealed class PlanStore(DbContextOptions<WeiContext> options)
{
    /// <summary>查一筆：照編號拿一筆</summary>
    public vw_plan? QueryItem(int id)
    {
        using var context = new WeiContext(options);
        return context.vw_plan.AsNoTracking().FirstOrDefault(row => row.id == id);
    }

    /// <summary>查好幾筆：照專案、功能拿，沒給的不限</summary>
    public List<vw_plan> QueryItems(string? project = null, string[]? features = null)
    {
        using var context = new WeiContext(options);
        var rows = context.vw_plan.AsNoTracking();
        if (project is not null)
        {
            rows = rows.Where(row => row.project!.ToLower() == project.ToLower());
        }

        if (features is { Length: > 0 })
        {
            var wanted = features.Select(feature => feature.Trim().ToLower()).ToArray();
            rows = rows.Where(row => wanted.Contains(row.feature!.ToLower()));
        }

        return [.. rows.OrderBy(row => row.id)];
    }

    /// <summary>查最像的：拿一句話和它的向量跟每一筆比，專案沒給就全部一起比</summary>
    public List<Scored> QueryRanked(string? project, string sentence, float[] vector, int limit)
    {
        using var context = new WeiContext(options);
        return [.. from ranked in context.plan_rank(project, sentence, new Pgvector.Vector(vector), limit)
                   join row in context.vw_plan on ranked.id equals row.id
                   orderby ranked.score descending, ranked.id
                   select new Scored(row, ranked.score)];
    }

    /// <summary>寫入：編號是 0 的新增，有編號的整列換掉；交回被資料庫擋下的原因，沒擋是空的</summary>
    public string InsertPlanList(IEnumerable<plan> rows)
    {
        using var context = new WeiContext(options);
        foreach (var row in rows)
        {
            context.Entry(row).State = row.id == 0 ? EntityState.Added : EntityState.Modified;
        }

        try
        {
            context.SaveChanges();
            return "";
        }
        catch (Exception e) when (e.GetBaseException() is PostgresException { SqlState: "P0001" } blocked)
        {
            return blocked.MessageText;
        }
    }

    /// <summary>刪除：把這幾個編號的拿掉</summary>
    public void DeletePlanList(IEnumerable<int> ids)
    {
        using var context = new WeiContext(options);
        context.plan.Where(row => ids.Contains(row.id)).ExecuteDelete();
    }
}

/// <summary>最像的一筆：和它的分數</summary>
public sealed record Scored(vw_plan row, float score);
