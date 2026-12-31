using Wei.Service.Logic;
using Wei.Service.Store;

namespace Wei.Service.Service;

/// <summary>對話的要求：換成下一層要的，把結果原樣交回</summary>
public sealed class TalkService(TalkStore store, TalkLogic logic)
{
    /// <summary>記一件事：交回擋不擋、要交代 Claude 什麼</summary>
    public object Keep(Request request) => logic.Keep(request);

    /// <summary>看還沒改好的：上一則回覆結束時不合規則的那幾樣，寫成一段 JSON</summary>
    public object Left(Request request) => store.QueryItem("talk", request.talk!.session!)?.facts ?? "[]";
}
