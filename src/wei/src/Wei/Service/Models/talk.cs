using System;
using System.Collections.Generic;
using Pgvector;

namespace Wei.Service.Models;

/// <summary>
/// 對話裡發生的事：一件事一筆，寫進來時資料庫判斷好要回 Claude 什麼
/// </summary>
public partial class talk
{
    /// <summary>
    /// [全部] 編號，大的是後發生的
    /// </summary>
    public long id { get; set; }

    /// <summary>
    /// open：交規則；said：送進對話的一句話；search、save、edit、remove、agree：用 wei 的工具；write：改專案的檔；ask：跳選項問使用者；failed：指令沒做成；draft：存好草稿；reply：回覆使用者；change：PLAN 定過的一筆被改掉、拿掉
    /// </summary>
    public string type { get; set; } = null!;

    /// <summary>
    /// [change 以外] 哪一段對話
    /// </summary>
    public string? session { get; set; }

    /// <summary>
    /// [change 以外] 哪一輪；舊版的 Claude Code 沒有，是空字串
    /// </summary>
    public string? turn { get; set; }

    /// <summary>
    /// [change 以外] 哪一次用工具；用之前寫進來，用完把同一筆標成做完；不是用工具的，是那一次要求的編號
    /// </summary>
    public string? call { get; set; }

    /// <summary>
    /// [search、save、edit、remove、agree、write] 做完了
    /// </summary>
    public bool? done { get; set; }

    /// <summary>
    /// [search、save、edit、remove、agree、write、ask] 子 AI 做的
    /// </summary>
    public bool? inside { get; set; }

    /// <summary>
    /// [said] 新的一輪從這一句開始
    /// </summary>
    public bool? begins { get; set; }

    /// <summary>
    /// [said] 誰送的：user 使用者本人、peer 別的對話、system 程式自己；還沒認出來是空的
    /// </summary>
    public string? origin { get; set; }

    /// <summary>
    /// [said、search、save、edit、remove、agree、write、change] 哪幾個專案，PLAN 裡的名稱
    /// </summary>
    public List<string>? projects { get; set; }

    /// <summary>
    /// [open] 草稿、角色紀錄的位置；[said] 草稿的位置；[draft] 材料、角色紀錄的位置；[write] 專案的資料夾，跟 projects 一個對一個；[search、save、edit、remove、agree] Claude 寫的 project
    /// </summary>
    public List<string>? places { get; set; }

    /// <summary>
    /// [search、save、edit、remove、agree、change] 哪幾個功能；search 空的是看目錄
    /// </summary>
    public List<string>? features { get; set; }

    /// <summary>
    /// [change] 項目名稱；[write] 用寫檔的工具改哪一個檔；[said] 要 Claude 告訴使用者的一句話
    /// </summary>
    public string? item { get; set; }

    /// <summary>
    /// [open] 什麼時候交的：startup、resume、compact、clear 是開對話，said 是使用者送出一句話；[said] 使用者打的字；[draft] 草稿；[reply] 回覆的字，空白和排版的符號拿掉；[change] 原本的內容
    /// </summary>
    public string? content { get; set; }

    /// <summary>
    /// [said、write、ask、failed、draft、reply] 拿規則比過、不合的那幾樣
    /// </summary>
    public string? facts { get; set; }

    /// <summary>
    /// [said] 使用者打的字的向量
    /// </summary>
    public Vector? vector { get; set; }

    /// <summary>
    /// [open] 第幾份
    /// </summary>
    public int? part { get; set; }

    /// <summary>
    /// [open] wei 的哪一版
    /// </summary>
    public string? version { get; set; }

    /// <summary>
    /// [said] 送出時對話檔有多長，從那裡往後找是誰送的
    /// </summary>
    public long? transcript_from { get; set; }

    /// <summary>
    /// [change] PLAN 的哪一筆
    /// </summary>
    public int? plan_id { get; set; }

    /// <summary>
    /// [change] 原本什麼時候定的
    /// </summary>
    public DateTime? confirmed_at { get; set; }

    /// <summary>
    /// [search、save、edit、remove、agree、write、ask、reply] 擋下來的原因；沒擋是空的
    /// </summary>
    public string? denied { get; set; }

    /// <summary>
    /// [change 以外] 交代 Claude 的字
    /// </summary>
    public string? told { get; set; }

    /// <summary>
    /// [search] 換掉工具交回的內容
    /// </summary>
    public string? instead { get; set; }

    /// <summary>
    /// [change 以外] 這次交代了使用者回過的功能，寫成 專案 &gt; 功能；[search] 還有這次只講沒變的功能，寫名稱
    /// </summary>
    public List<string>? given { get; set; }

    /// <summary>
    /// [全部] 建立時間
    /// </summary>
    public DateTime created_at { get; set; }

    /// <summary>
    /// [全部] 更新時間
    /// </summary>
    public DateTime updated_at { get; set; }
}
