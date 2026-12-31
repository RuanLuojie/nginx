using System;
using System.Collections.Generic;

namespace Wei.Service.Models;

public partial class vw_plan
{
    public int? id { get; set; }

    public string? type { get; set; }

    public string? project { get; set; }

    public string? feature { get; set; }

    public string? item { get; set; }

    public string? content { get; set; }

    public string? folder { get; set; }

    public Guid? request { get; set; }

    /// <summary>
    /// 拿去比的字：功能、項目名稱、內容
    /// </summary>
    public string? body { get; set; }

    /// <summary>
    /// 給 Claude 看的一行：#編號｜專案｜功能｜項目名稱｜內容｜使用者什麼時候定的｜更新時間
    /// </summary>
    public string? line { get; set; }

    /// <summary>
    /// 這一筆的功能的目的
    /// </summary>
    public string? purpose { get; set; }

    /// <summary>
    /// 這個功能的每一筆使用者都同意了
    /// </summary>
    public bool? settled { get; set; }

    /// <summary>
    /// 還沒有向量，等程式算
    /// </summary>
    public bool? waiting { get; set; }

    public DateTime? confirmed_at { get; set; }

    public DateTime? created_at { get; set; }

    public DateTime? updated_at { get; set; }
}
