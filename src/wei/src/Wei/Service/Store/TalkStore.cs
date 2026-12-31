using Microsoft.EntityFrameworkCore;
using Wei.Service.Models;

namespace Wei.Service.Store;

/// <summary>對話裡發生的事的讀寫：唯一碰 talk 這張表的地方</summary>
public sealed class TalkStore(DbContextOptions<WeiContext> options)
{
    /// <summary>查一列：一段對話現在怎樣，或它的哪一次用工具</summary>
    public vw_talk? QueryItem(string type, string session, string? call = null)
    {
        using var context = new WeiContext(options);
        return context.vw_talk.AsNoTracking().FirstOrDefault(row => row.type == type && row.session == session && (call == null || row.call == call));
    }

    /// <summary>寫入：編號是 0 的新增；有編號的是認出誰送的、標成做完，其他欄不動；資料庫判斷好的結果填回這幾列</summary>
    public void InsertTalkList(IReadOnlyCollection<talk> rows)
    {
        using var context = new WeiContext(options);
        foreach (var row in rows)
        {
            var entry = context.Entry(row);
            entry.State = row.id == 0 ? EntityState.Added : EntityState.Unchanged;
            if (row.id != 0)
            {
                entry.Property(kept => kept.origin).IsModified = row.origin is not null;
                entry.Property(kept => kept.done).IsModified = row.done is not null;
            }
        }

        context.SaveChanges();
    }
}
