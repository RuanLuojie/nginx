using System;
using System.Collections.Generic;
using Pgvector;

namespace Wei.Service.Models;

/// <summary>
/// PLAN：每一筆是一件定下的事，和每個專案的資料夾在哪裡
/// </summary>
public partial class plan
{
    /// <summary>
    /// [plan、project] 編號
    /// </summary>
    public int id { get; set; }

    /// <summary>
    /// plan：一件定下的事；project：一個專案的資料夾
    /// </summary>
    public string type { get; set; } = null!;

    /// <summary>
    /// [plan、project] 專案名稱；每個專案都要照做的寫「共用」
    /// </summary>
    public string project { get; set; } = null!;

    /// <summary>
    /// [plan] 功能名稱
    /// </summary>
    public string? feature { get; set; }

    /// <summary>
    /// [plan] 項目名稱；「目的」是這個功能的目的
    /// </summary>
    public string? item { get; set; }

    /// <summary>
    /// [plan] 內容
    /// </summary>
    public string? content { get; set; }

    /// <summary>
    /// [project] 專案資料夾的完整路徑
    /// </summary>
    public string? folder { get; set; }

    /// <summary>
    /// [plan] 功能、項目名稱、內容合起來的向量；字改了由觸發器清空，程式重算；整列寫回來時沒帶它的，觸發器留著原本的
    /// </summary>
    public Vector? vector { get; set; }

    /// <summary>
    /// [plan、project] 最後一次寫進這一筆的那個要求的編號；同一個要求重送時認得出來
    /// </summary>
    public Guid? request { get; set; }

    /// <summary>
    /// [plan] 使用者什麼時候同意的；還沒同意、同意之後字又改了，是空的
    /// </summary>
    public DateTime? confirmed_at { get; set; }

    /// <summary>
    /// [plan、project] 建立時間
    /// </summary>
    public DateTime created_at { get; set; }

    /// <summary>
    /// [plan、project] 更新時間
    /// </summary>
    public DateTime updated_at { get; set; }
}
