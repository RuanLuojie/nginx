using Wei.Service.Logic;
using Wei.Service.Store;

namespace Wei.Service.Service;

/// <summary>規則的要求：Claude 要重讀哪一條，就拿得到那一條的原文</summary>
public sealed class RuleService(RuleStore store)
{
    /// <summary>看規則：每一條的名稱和整條的字</summary>
    public object LoadRules(Request request) => store.QueryItems(request.features).Select(row => new { row.name, row.body });
}
