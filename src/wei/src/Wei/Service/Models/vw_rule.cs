using System;
using System.Collections.Generic;

namespace Wei.Service.Models;

public partial class vw_rule
{
    public int? id { get; set; }

    public string? type { get; set; }

    public string? name { get; set; }

    public string? mark { get; set; }

    public string? content { get; set; }

    public string? kind { get; set; }

    public string? look { get; set; }

    public string? wrong { get; set; }

    public string? than { get; set; }

    public string? action { get; set; }

    public string? moment { get; set; }

    /// <summary>
    /// [check] 照著檢查的那一句
    /// </summary>
    public string? says { get; set; }

    /// <summary>
    /// [check] 那一句裡的寫法，換成拿來比的樣子
    /// </summary>
    public List<string>? shapes { get; set; }

    /// <summary>
    /// [rule] 第一句帶著整條規則的字，其他句是空的
    /// </summary>
    public string? body { get; set; }

    public DateTime? created_at { get; set; }

    public DateTime? updated_at { get; set; }
}
