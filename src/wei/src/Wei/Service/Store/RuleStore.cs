using Microsoft.EntityFrameworkCore;
using Wei.Service.Models;

namespace Wei.Service.Store;

/// <summary>規則的讀取：唯一碰 rule 這張表的地方</summary>
public sealed class RuleStore(DbContextOptions<WeiContext> options)
{
    /// <summary>查好幾筆：照名稱拿整條規則，沒給的是全部</summary>
    public List<vw_rule> QueryItems(List<string> names)
    {
        using var context = new WeiContext(options);
        var rows = context.vw_rule.AsNoTracking().Where(row => row.body != null);
        if (names.Count > 0)
        {
            rows = rows.Where(row => names.Contains(row.name!));
        }

        return [.. rows.OrderBy(row => row.id)];
    }
}
