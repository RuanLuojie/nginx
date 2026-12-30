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

    public virtual DbSet<vw_plan> vw_plan { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresExtension("vector");

        modelBuilder.Entity<plan>(entity =>
        {
            entity.HasKey(e => e.id).HasName("plan_pkey");

            entity.ToTable("plan", "plan", tb => tb.HasComment("PLAN：每一筆是一件定下的事，和每個專案的資料夾在哪裡"));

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

        modelBuilder.Entity<vw_plan>(entity =>
        {
            entity
                .HasNoKey()
                .ToView("vw_plan", "plan")
                .HasAnnotation("Npgsql:StorageParameter:security_invoker", "true");

            entity.Property(e => e.body).HasComment("拿去比的字：功能、項目名稱、內容");
            entity.Property(e => e.purpose).HasComment("這一筆的功能的目的");
            entity.Property(e => e.settled).HasComment("這個功能的每一筆使用者都同意了");
            entity.Property(e => e.waiting).HasComment("還沒有向量，等程式算");
        });

        OnModelCreatingPartial(modelBuilder);
    }

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder);
}
