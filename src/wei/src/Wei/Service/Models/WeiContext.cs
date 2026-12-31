using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore;

namespace Wei.Service.Models;

public partial class WeiContext : DbContext
{
    public WeiContext(DbContextOptions<WeiContext> options)
        : base(options)
    {
    }

    public virtual DbSet<plan> plan { get; set; }

    public virtual DbSet<rule> rule { get; set; }

    public virtual DbSet<talk> talk { get; set; }

    public virtual DbSet<vw_plan> vw_plan { get; set; }

    public virtual DbSet<vw_rule> vw_rule { get; set; }

    public virtual DbSet<vw_talk> vw_talk { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresExtension("dbo", "vector");

        modelBuilder.Entity<plan>(entity =>
        {
            entity.HasKey(e => e.id).HasName("plan_pkey");

            entity.ToTable("plan", "dbo", tb => tb.HasComment("PLAN：每一筆是一件定下的事，和每個專案的資料夾在哪裡"));

            entity.Property(e => e.id).HasComment("[plan、project] 編號");
            entity.Property(e => e.confirmed_at).HasComment("[plan] 使用者什麼時候同意的；還沒同意、同意之後字又改了，是空的");
            entity.Property(e => e.content).HasComment("[plan] 內容");
            entity.Property(e => e.created_at)
                .HasDefaultValueSql("now()")
                .HasComment("[plan、project] 建立時間");
            entity.Property(e => e.feature).HasComment("[plan] 功能名稱");
            entity.Property(e => e.folder).HasComment("[project] 專案資料夾的完整路徑");
            entity.Property(e => e.item).HasComment("[plan] 項目名稱；「目的」是這個功能的目的");
            entity.Property(e => e.project).HasComment("[plan、project] 專案名稱；每個專案都要照做的寫「共用」");
            entity.Property(e => e.request).HasComment("[plan、project] 最後一次寫進這一筆的那個要求的編號；同一個要求重送時認得出來");
            entity.Property(e => e.type).HasComment("plan：一件定下的事；project：一個專案的資料夾");
            entity.Property(e => e.updated_at)
                .HasDefaultValueSql("now()")
                .HasComment("[plan、project] 更新時間");
            entity.Property(e => e.vector)
                .HasMaxLength(768)
                .HasComment("[plan] 功能、項目名稱、內容合起來的向量；字改了由觸發器清空，程式重算；整列寫回來時沒帶它的，觸發器留著原本的");
        });

        modelBuilder.Entity<rule>(entity =>
        {
            entity.HasKey(e => e.id).HasName("rule_pkey");

            entity.ToTable("rule", "dbo", tb => tb.HasComment("規則：Claude 照著做的每一句、拿來檢查的每一項、回給 Claude 的每一段字"));

            entity.HasIndex(e => new { e.name, e.mark }, "rule_mark")
                .IsUnique()
                .HasFilter("(type = 'rule'::text)");

            entity.HasIndex(e => e.name, "rule_text")
                .IsUnique()
                .HasFilter("(type = 'text'::text)");

            entity.Property(e => e.id).HasComment("[rule、check、text] 編號；規則照它的順序排");
            entity.Property(e => e.action).HasComment("[check] 不對時擋，或交給它對");
            entity.Property(e => e.content).HasComment("[rule] 這一句，「；」開頭的接在上一句後面；[text] 這段字，{{名稱}} 換成當時的值");
            entity.Property(e => e.created_at)
                .HasDefaultValueSql("now()")
                .HasComment("[rule、check、text] 建立時間");
            entity.Property(e => e.kind).HasComment("[check] 看哪一種東西");
            entity.Property(e => e.look).HasComment("[check] 看它的什麼");
            entity.Property(e => e.mark).HasComment("[rule] 這一句的代號；[check] 照哪一句檢查");
            entity.Property(e => e.moment).HasComment("[check] 什麼時候比");
            entity.Property(e => e.name).HasComment("[rule、check] 規則的名稱；[text] 這段字的名稱");
            entity.Property(e => e.than).HasComment("[check] 拿來比的值");
            entity.Property(e => e.type).HasComment("rule：一條規則裡的一句；check：一項檢查；text：回給 Claude 的一段字");
            entity.Property(e => e.updated_at)
                .HasDefaultValueSql("now()")
                .HasComment("[rule、check、text] 更新時間");
            entity.Property(e => e.wrong).HasComment("[check] 怎樣算不對");
        });

        modelBuilder.Entity<talk>(entity =>
        {
            entity.HasKey(e => e.id).HasName("talk_pkey");

            entity.ToTable("talk", "dbo", tb => tb.HasComment("對話裡發生的事：一件事一筆，寫進來時資料庫判斷好要回 Claude 什麼"));

            entity.HasIndex(e => new { e.session, e.call }, "talk_call")
                .IsUnique()
                .HasFilter("(call IS NOT NULL)");

            entity.HasIndex(e => new { e.type, e.id }, "talk_change").HasFilter("(type = ANY (ARRAY['change'::text, 'agree'::text]))");

            entity.HasIndex(e => new { e.session, e.type, e.id }, "talk_session");

            entity.Property(e => e.id).HasComment("[全部] 編號，大的是後發生的");
            entity.Property(e => e.begins).HasComment("[said] 新的一輪從這一句開始");
            entity.Property(e => e.call).HasComment("[change 以外] 哪一次用工具；用之前寫進來，用完把同一筆標成做完；不是用工具的，是那一次要求的編號");
            entity.Property(e => e.confirmed_at).HasComment("[change] 原本什麼時候定的");
            entity.Property(e => e.content).HasComment("[open] 什麼時候交的：startup、resume、compact、clear 是開對話，said 是使用者送出一句話；[said] 使用者打的字；[draft] 草稿；[reply] 回覆的字，空白和排版的符號拿掉；[change] 原本的內容");
            entity.Property(e => e.created_at)
                .HasDefaultValueSql("now()")
                .HasComment("[全部] 建立時間");
            entity.Property(e => e.denied).HasComment("[search、save、edit、remove、agree、write、ask、reply] 擋下來的原因；沒擋是空的");
            entity.Property(e => e.done).HasComment("[search、save、edit、remove、agree、write] 做完了");
            entity.Property(e => e.facts)
                .HasComment("[said、write、ask、failed、draft、reply] 拿規則比過、不合的那幾樣")
                .HasColumnType("jsonb");
            entity.Property(e => e.features).HasComment("[search、save、edit、remove、agree、change] 哪幾個功能；search 空的是看目錄");
            entity.Property(e => e.given).HasComment("[change 以外] 這次交代了使用者回過的功能，寫成 專案 > 功能；[search] 還有這次只講沒變的功能，寫名稱");
            entity.Property(e => e.inside).HasComment("[search、save、edit、remove、agree、write、ask] 子 AI 做的");
            entity.Property(e => e.instead).HasComment("[search] 換掉工具交回的內容");
            entity.Property(e => e.item).HasComment("[change] 項目名稱；[write] 用寫檔的工具改哪一個檔；[said] 要 Claude 告訴使用者的一句話");
            entity.Property(e => e.origin).HasComment("[said] 誰送的：user 使用者本人、peer 別的對話、system 程式自己；還沒認出來是空的");
            entity.Property(e => e.part).HasComment("[open] 第幾份");
            entity.Property(e => e.places).HasComment("[open] 草稿、角色紀錄的位置；[said] 草稿的位置；[draft] 材料、角色紀錄的位置；[write] 專案的資料夾，跟 projects 一個對一個；[search、save、edit、remove、agree] Claude 寫的 project");
            entity.Property(e => e.plan_id).HasComment("[change] PLAN 的哪一筆");
            entity.Property(e => e.projects).HasComment("[said、search、save、edit、remove、agree、write、change] 哪幾個專案，PLAN 裡的名稱");
            entity.Property(e => e.session).HasComment("[change 以外] 哪一段對話");
            entity.Property(e => e.told).HasComment("[change 以外] 交代 Claude 的字");
            entity.Property(e => e.transcript_from).HasComment("[said] 送出時對話檔有多長，從那裡往後找是誰送的");
            entity.Property(e => e.turn).HasComment("[change 以外] 哪一輪；舊版的 Claude Code 沒有，是空字串");
            entity.Property(e => e.type).HasComment("open：交規則；said：送進對話的一句話；search、save、edit、remove、agree：用 wei 的工具；write：改專案的檔；ask：跳選項問使用者；failed：指令沒做成；draft：存好草稿；reply：回覆使用者；change：PLAN 定過的一筆被改掉、拿掉");
            entity.Property(e => e.updated_at)
                .HasDefaultValueSql("now()")
                .HasComment("[全部] 更新時間");
            entity.Property(e => e.vector)
                .HasMaxLength(768)
                .HasComment("[said] 使用者打的字的向量");
            entity.Property(e => e.version).HasComment("[open] wei 的哪一版");
        });

        modelBuilder.Entity<vw_plan>(entity =>
        {
            entity
                .HasNoKey()
                .ToView("vw_plan", "dbo")
                .HasAnnotation("Npgsql:StorageParameter:security_invoker", "true");

            entity.Property(e => e.body).HasComment("拿去比的字：功能、項目名稱、內容");
            entity.Property(e => e.line).HasComment("給 Claude 看的一行：#編號｜專案｜功能｜項目名稱｜內容｜使用者什麼時候定的｜更新時間");
            entity.Property(e => e.purpose).HasComment("這一筆的功能的目的");
            entity.Property(e => e.settled).HasComment("這個功能的每一筆使用者都同意了");
            entity.Property(e => e.waiting).HasComment("還沒有向量，等程式算");
        });

        modelBuilder.Entity<vw_rule>(entity =>
        {
            entity
                .HasNoKey()
                .ToView("vw_rule", "dbo")
                .HasAnnotation("Npgsql:StorageParameter:security_invoker", "true");

            entity.Property(e => e.body).HasComment("[rule] 第一句帶著整條規則的字，其他句是空的");
            entity.Property(e => e.says).HasComment("[check] 照著檢查的那一句");
            entity.Property(e => e.shapes).HasComment("[check] 那一句裡的寫法，換成拿來比的樣子");
        });

        modelBuilder.Entity<vw_talk>(entity =>
        {
            entity
                .HasNoKey()
                .ToView("vw_talk", "dbo")
                .HasAnnotation("Npgsql:StorageParameter:security_invoker", "true");

            entity.Property(e => e.answered).HasComment("[feature] 講完之後使用者本人回過了，這一輪也是他開始的");
            entity.Property(e => e.call).HasComment("[call] 哪一次用工具");
            entity.Property(e => e.denied).HasComment("[call] 擋下來的原因；沒擋是空的");
            entity.Property(e => e.facts)
                .HasComment("[talk] 上一則回覆結束時還沒改好的")
                .HasColumnType("jsonb");
            entity.Property(e => e.id).HasComment("[talk] 還沒認出是誰送的那一句；[call] 那一次用工具記在哪一筆");
            entity.Property(e => e.instead).HasComment("[call] 換掉工具交回的內容");
            entity.Property(e => e.lines).HasComment("[feature] 要講給使用者看的字：還沒定的每一筆，原本是什麼、改成什麼");
            entity.Property(e => e.material).HasComment("[talk] 審最後那一份草稿的材料");
            entity.Property(e => e.missing).HasComment("[feature] 其中回覆還沒講到的");
            entity.Property(e => e.settled).HasComment("[feature] 每一筆使用者都同意了；功能拿掉了是空的");
            entity.Property(e => e.shown_id).HasComment("[feature] 哪一則回覆把它講完的");
            entity.Property(e => e.told).HasComment("[call] 交代 Claude 的字");
            entity.Property(e => e.transcript_from).HasComment("[talk] 還沒認出來的那一句，從對話檔的哪裡往後找");
            entity.Property(e => e.turn).HasComment("[talk] 還沒認出來的那一句是哪一輪");
        });

        OnModelCreatingPartial(modelBuilder);
    }

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder);
}
