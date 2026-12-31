using System;
using System.Collections.Generic;

namespace Wei.Service.Models;

public partial class vw_talk
{
    public string? type { get; set; }

    public string? session { get; set; }

    /// <summary>
    /// [call] 哪一次用工具
    /// </summary>
    public string? call { get; set; }

    /// <summary>
    /// [talk] 還沒認出是誰送的那一句；[call] 那一次用工具記在哪一筆
    /// </summary>
    public long? id { get; set; }

    public string? project { get; set; }

    public string? feature { get; set; }

    public string? purpose { get; set; }

    /// <summary>
    /// [feature] 每一筆使用者都同意了；功能拿掉了是空的
    /// </summary>
    public bool? settled { get; set; }

    /// <summary>
    /// [feature] 要講給使用者看的字：還沒定的每一筆，原本是什麼、改成什麼
    /// </summary>
    public string? lines { get; set; }

    /// <summary>
    /// [feature] 其中回覆還沒講到的
    /// </summary>
    public string? missing { get; set; }

    /// <summary>
    /// [feature] 哪一則回覆把它講完的
    /// </summary>
    public long? shown_id { get; set; }

    /// <summary>
    /// [feature] 講完之後使用者本人回過了，這一輪也是他開始的
    /// </summary>
    public bool? answered { get; set; }

    /// <summary>
    /// [call] 擋下來的原因；沒擋是空的
    /// </summary>
    public string? denied { get; set; }

    /// <summary>
    /// [call] 交代 Claude 的字
    /// </summary>
    public string? told { get; set; }

    /// <summary>
    /// [call] 換掉工具交回的內容
    /// </summary>
    public string? instead { get; set; }

    /// <summary>
    /// [talk] 還沒認出來的那一句是哪一輪
    /// </summary>
    public string? turn { get; set; }

    /// <summary>
    /// [talk] 還沒認出來的那一句，從對話檔的哪裡往後找
    /// </summary>
    public long? transcript_from { get; set; }

    /// <summary>
    /// [talk] 上一則回覆結束時還沒改好的
    /// </summary>
    public string? facts { get; set; }

    /// <summary>
    /// [talk] 審最後那一份草稿的材料
    /// </summary>
    public string? material { get; set; }
}
