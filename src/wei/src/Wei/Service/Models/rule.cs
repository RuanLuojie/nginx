using System;
using System.Collections.Generic;

namespace Wei.Service.Models;

/// <summary>
/// 規則：Claude 照著做的每一句、拿來檢查的每一項、回給 Claude 的每一段字
/// </summary>
public partial class rule
{
    /// <summary>
    /// [rule、check、text] 編號；規則照它的順序排
    /// </summary>
    public int id { get; set; }

    /// <summary>
    /// rule：一條規則裡的一句；check：一項檢查；text：回給 Claude 的一段字
    /// </summary>
    public string type { get; set; } = null!;

    /// <summary>
    /// [rule、check] 規則的名稱；[text] 這段字的名稱
    /// </summary>
    public string name { get; set; } = null!;

    /// <summary>
    /// [rule] 這一句的代號；[check] 照哪一句檢查
    /// </summary>
    public string? mark { get; set; }

    /// <summary>
    /// [rule] 這一句，「；」開頭的接在上一句後面；[text] 這段字，{{名稱}} 換成當時的值
    /// </summary>
    public string? content { get; set; }

    /// <summary>
    /// [check] 看哪一種東西
    /// </summary>
    public string? kind { get; set; }

    /// <summary>
    /// [check] 看它的什麼
    /// </summary>
    public string? look { get; set; }

    /// <summary>
    /// [check] 怎樣算不對
    /// </summary>
    public string? wrong { get; set; }

    /// <summary>
    /// [check] 拿來比的值
    /// </summary>
    public string? than { get; set; }

    /// <summary>
    /// [check] 不對時擋，或交給它對
    /// </summary>
    public string? action { get; set; }

    /// <summary>
    /// [check] 什麼時候比
    /// </summary>
    public string? moment { get; set; }

    /// <summary>
    /// [rule、check、text] 建立時間
    /// </summary>
    public DateTime created_at { get; set; }

    /// <summary>
    /// [rule、check、text] 更新時間
    /// </summary>
    public DateTime updated_at { get; set; }
}
