using Wei.Service.Encoder;
using Wei.Service.Models;
using Wei.Service.Store;

namespace Wei.Service.Logic;

/// <summary>對話裡發生的事：寫進資料庫，擋不擋、回什麼都由它判斷</summary>
public sealed class TalkLogic(TalkStore store, VectorEncoder encoder, PlanLogic plans)
{
    /// <summary>記一件事：上一句話還沒認出是誰送的先認；用工具之前新增一筆，用完把同一筆標成做完；同一個要求重送時交回原本的結果</summary>
    public Judged Keep(Request request)
    {
        var happened = request.talk!;
        var session = happened.session!;
        happened.call ??= request.id.ToString();
        if (store.QueryItem("talk", session) is { id: { } unsure } waiting)
        {
            store.InsertTalkList([new talk { id = unsure, type = "said", origin = Transcript.Automatic(request.transcript, waiting.transcript_from ?? 0, waiting.turn!) ? "system" : "user" }]);
        }

        Judged Answered(string? denied, string? told, string? instead) => new(denied ?? "", told ?? "", instead ?? "", happened.type == "draft" ? store.QueryItem("talk", session)!.material! : "");

        var kept = happened.done == true || request.again ? store.QueryItem("call", session, happened.call) : null;
        if (kept is null ? happened.done == true : happened.done != true)
        {
            return Answered(kept?.denied, kept?.told, kept?.instead);
        }

        happened.id = kept?.id ?? 0;
        if (happened.id == 0)
        {
            happened.content = happened.content?.Replace("\0", "");
            happened.vector = happened is { type: "said", content.Length: > 0 } ? new Pgvector.Vector(encoder.Encode("query", happened.content)) : null;
        }

        if (happened.done == true && happened.type is "save" or "edit" or "remove" or "agree")
        {
            plans.Alone(() => store.InsertTalkList([happened]));
        }
        else
        {
            store.InsertTalkList([happened]);
        }

        return Answered(happened.denied, happened.told, happened.instead);
    }
}

/// <summary>資料庫判斷的結果：擋下的原因、交代 Claude 的字、換掉工具交回的內容、審草稿的材料；沒有的是空的</summary>
public sealed record Judged(string denied, string told, string instead, string material);
