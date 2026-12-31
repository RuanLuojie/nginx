using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Wei.Service.Logic;
using Wei.Service.Models;
using Wei.Service.Service;
using Wei.Service.Store;
using Wei.Service.Encoder;

namespace Wei.Service.Entry;

/// <summary>wei 的微服務：這台電腦的每段對話共用一個</summary>
internal static partial class Server
{
    /// <summary>用低的身分開 Postgres：它不讓 root 開；只留讀寫檔案要的能力，換成 nobody 再換成那支程式</summary>
    public static int Lower(string[] command)
    {
        const int rules = 28, still = 4, ambient = 47, raise = 2, files = 1;
        var given = new uint[] { 1 << files, 1 << files, 1 << files, 0, 0, 0 };
        ControlProcess(rules, still, 0, 0, 0);
        SetGroup(ClusterLogic.Nobody);
        SetUser(ClusterLogic.Nobody);
        SetPrivileges([0x20080522, 0], given);
        ControlProcess(ambient, raise, files, 0, 0);
        return Execute(command[0], [.. command, null]);
    }

    /// <summary>開服務：這台電腦只開一個最新版的；signal 是開它的那一支在等的管道</summary>
    public static int Open(Place place, string signal)
    {
        var data = Path.TrimEndingDirectorySeparator(Path.GetFullPath(place.Data));
        var (version, name) = (place.Version, place.Installed.Address);
        var root = Path.Combine(data, "service", version);

        if (OperatingSystem.IsWindows())
        {
            Crash.Ends();
        }
        else
        {
            StartSession();
        }

        void Log(Exception problem)
        {
            try
            {
                File.AppendAllText(Path.Combine(data, "service.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {problem}\n");
            }
            catch (DirectoryNotFoundException)
            {
            }
        }

        var install = new InstallLogic(root, data);
        var opening = new Turn(name + "-opening");
        Turn only;
        while (!(only = new Turn(name, false)).Held)
        {
            only.Dispose();
            if (Ask(name, "version") is not { } other)
            {
                continue;
            }

            if (!install.Replaces(other))
            {
                opening.Dispose();
                Tell(signal);
                return 0;
            }

            Ask(name, "close");
        }

        ThreadPool.SetMinThreads(256, 256);
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;

        var closed = new ManualResetEventSlim();
        var serving = new TaskCompletionSource<Serving>(TaskCreationOptions.RunContinuationsAsynchronously);
        FileSystemWatcher? removed = null;
        Full? full = null;
        try
        {
            removed = install.Watch(() =>
            {
                if (!serving.Task.IsCompleted)
                {
                    install.Clean();
                    Environment.Exit(0);
                }

                closed.Set();
            }, closed.Set);
        }
        catch (Full problem)
        {
            full = problem;
        }

        var cluster = new ClusterLogic(Path.Combine(root, "postgres"), data, Earlier.Of(data));
        using var icon = OperatingSystem.IsWindows() ? new Tray(closed.Set) : null;
        var pipe = new Pipe(name, version, serving.Task, closed);
        var waiting = pipe.Open();
        opening.Dispose();
        Tell(signal);
        _ = pipe.Serve(waiting);

        _ = Task.Run(() =>
        {
            try
            {
                install.Settle();
            }
            catch (Exception e)
            {
                Log(e);
            }
        });

        using var stopped = PosixSignalRegistration.Create(PosixSignal.SIGTERM, asked =>
        {
            asked.Cancel = true;
            closed.Set();
        });
        try
        {
            if (full is not null)
            {
                throw full;
            }

            File.Delete(Path.Combine(data, "closed"));
            Removal.Keep(place.Installed, data);

            var options = new DbContextOptionsBuilder<WeiContext>().UseNpgsql(cluster.Start(), npgsql => npgsql.UseVector()).Options;
            var (plans, talks) = (new PlanStore(options), new TalkStore(options));
            using var encoder = new VectorEncoder(place.Model);
            var logic = new PlanLogic(plans, encoder);
            serving.SetResult(new Serving(new PlanService(plans, logic), new TalkService(talks, new TalkLogic(talks, encoder, logic)), new RuleService(new RuleStore(options))));
            _ = Task.Run(logic.Fill);
            closed.Wait();
        }
        catch (Exception e)
        {
            Log(e);
            serving.TrySetException(new InvalidOperationException(e.Message, e));
            closed.Wait();
        }

        if (OperatingSystem.IsWindows() && icon!.Chosen)
        {
            File.WriteAllText(Path.Combine(data, "closed"), "");
        }

        if (install.Removed)
        {
            install.Clean();
        }

        try
        {
            cluster.Stop();
        }
        catch (Exception e)
        {
            Log(e);
        }

        removed?.Dispose();
        only.Dispose();
        return 0;
    }

    /// <summary>告訴開它的那一支：連得到了</summary>
    private static void Tell(string signal)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", signal, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(0);
        }
        catch (Exception e) when (e is IOException or TimeoutException)
        {
            return;
        }
    }

    /// <summary>詢問開著的服務：讓另一支指令拿到它的回覆；它正好關掉了是沒有回覆</summary>
    private static string? Ask(string name, string what)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect(0);
            pipe.Write(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { ask = what }) + "\n"));
            using var reader = new StreamReader(pipe);
            return reader.ReadLine() is { } line ? JsonDocument.Parse(line).RootElement.GetProperty("done").GetString() : null;
        }
        catch (Exception e) when (e is IOException or TimeoutException)
        {
            return null;
        }
    }

    /// <summary>調整行程屬性：放掉管理員身分後限制行程能做的事</summary>
    [LibraryImport("libc", EntryPoint = "prctl")]
    private static partial int ControlProcess(int what, nuint one, nuint two, nuint three, nuint four);

    /// <summary>換掉群組身分：讓服務不以管理員身分跑</summary>
    [LibraryImport("libc", EntryPoint = "setgid")]
    private static partial int SetGroup(int group);

    /// <summary>換掉使用者身分：讓服務不以管理員身分跑</summary>
    [LibraryImport("libc", EntryPoint = "setuid")]
    private static partial int SetUser(int user);

    /// <summary>收掉行程特權：讓降權後的服務沒有多餘能力</summary>
    [LibraryImport("libc", EntryPoint = "capset")]
    private static partial int SetPrivileges(uint[] header, uint[] given);

    /// <summary>換成另一支程式：讓降權後的行程接著跑服務</summary>
    [LibraryImport("libc", EntryPoint = "execv", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Execute(string program, string?[] arguments);

    /// <summary>自己開一個工作階段：不跟著開它的那段對話結束</summary>
    [LibraryImport("libc", EntryPoint = "setsid")]
    private static partial int StartSession();
}
