using Wei.Service.Logic;
using Wei.Service.Models;
using Wei.Service.Store;

namespace Wei.Service.Service;

/// <summary>PLAN 的每一個要求：換成下一層要的，把結果原樣交回</summary>
public sealed class PlanService(PlanStore store, PlanLogic logic)
{
    /// <summary>看 PLAN：全部的筆，和每個專案的資料夾</summary>
    public object LoadRows() => store.QueryItems().Select(Shown);

    /// <summary>找最像的：思考查詢、面板的查詢都用它</summary>
    public object Find(Request request) => logic.Rank(request.project.Length > 0 ? request.project : null, request.sentence, request.limit).Select(one => new { row = Shown(one.row), one.score });

    /// <summary>存功能：讓入口不直接呼叫邏輯層</summary>
    public object Save(Request request) => logic.Save(request);

    /// <summary>改功能：讓入口不直接呼叫邏輯層</summary>
    public object Edit(Request request) => logic.Edit(request);

    /// <summary>移除功能：讓入口不直接呼叫邏輯層</summary>
    public object Remove(Request request) => logic.Remove(request);

    /// <summary>照名稱拿幾個功能：一筆一行，這個專案沒有的從每個專案都要照做的拿</summary>
    public object Pick(Request request) => store.QueryPicked(request.project, request.features).Select(row => row.line);

    /// <summary>等 PLAN 變：面板手上的那一份不是最新的就馬上答，是最新的等到有人改</summary>
    public async Task<object> Wait(Request request)
    {
        var changed = logic.Changed;
        if (request.version == logic.Stamp)
        {
            await changed;
        }

        return logic.Stamp;
    }

    /// <summary>送出去的欄位：不含向量和比對用的字</summary>
    private static object Shown(vw_plan row) => new { row.id, row.type, row.project, row.feature, row.item, row.content, row.folder, row.purpose, row.settled, row.line, confirmed_at = Written(row.confirmed_at), updated_at = Written(row.updated_at) };

    /// <summary>時間的寫法：位數固定，字的大小就是先後</summary>
    private static string? Written(DateTime? time) => time?.ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ");
}
