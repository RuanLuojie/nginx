using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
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
public static partial class Program
{
    /// <summary>開服務：這台電腦只開一個最新版的；Postgres 不讓 root 開，所以另有降權執行的入口</summary>
    public static int Main(string[] args)
    {
        if (args[0] == "--postgres")
        {
            var command = args[1..];
            const int nobody = 65534, rules = 28, still = 4, ambient = 47, raise = 2, files = 1;
            var given = new uint[] { 1 << files, 1 << files, 1 << files, 0, 0, 0 };
            ControlProcess(rules, still, 0, 0, 0);
            SetGroup(nobody);
            SetUser(nobody);
            SetPrivileges([0x20080522, 0], given);
            ControlProcess(ambient, raise, files, 0, 0);
            return Execute(command[0], [.. command, null]);
        }

        var data = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[0]));
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
        var version = Path.GetFileName(root);
        var name = new Installed(data).Address;

        if (OperatingSystem.IsWindows())
        {
            Crash.Ends();
        }
        else
        {
            StartSession();
        }

        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory).Where(file => Path.GetExtension(file) is ".dll" or ".so" && file != typeof(object).Assembly.Location))
        {
            try
            {
                AssemblyLoadContext.Default.LoadFromAssemblyPath(file);
            }
            catch (BadImageFormatException)
            {
                NativeLibrary.TryLoad(file, out _);
            }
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

        var install = new InstallLogic(root, data, args.ElementAtOrDefault(2) ?? "");
        using var opening = new Mutex(false, @"Global\" + Path.GetFileName(name) + "-opening");
        using var only = new Mutex(false, @"Global\" + Path.GetFileName(name));
        Take(opening, Timeout.Infinite);
        while (!Take(only, 0))
        {
            if (Ask(name, "version") is not { } other)
            {
                continue;
            }

            if (!install.Replaces(other))
            {
                opening.ReleaseMutex();
                Tell(args);
                return 0;
            }

            Ask(name, "close");
        }

        ThreadPool.SetMinThreads(256, 256);
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;

        var closed = new ManualResetEventSlim();
        var plans = new TaskCompletionSource<PlanService>(TaskCreationOptions.RunContinuationsAsynchronously);
        FileSystemWatcher? removed = null;
        Full? full = null;
        try
        {
            removed = install.Watch(() =>
            {
                if (!plans.Task.IsCompleted)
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

        var cluster = new ClusterLogic(Path.Combine(root, "postgres"), Path.Combine(AppContext.BaseDirectory, "database"), data);
        using var icon = OperatingSystem.IsWindows() ? new Tray(closed.Set) : null;
        var pipe = new Pipe(name, version, plans.Task, closed);
        var waiting = pipe.Open();
        opening.ReleaseMutex();
        Tell(args);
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

        using var stopped = PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal =>
        {
            signal.Cancel = true;
            closed.Set();
        });
        try
        {
            if (full is not null)
            {
                throw full;
            }

            File.Delete(Path.Combine(data, "closed"));
            Removal.Keep(new Installed(data), data, "waiting");

            var store = new PlanStore(new DbContextOptionsBuilder<WeiContext>().UseNpgsql(cluster.Start(), npgsql => npgsql.UseVector()).Options);
            using var encoder = new VectorEncoder(Path.Combine(root, "model"));
            var logic = new PlanLogic(store, encoder);
            var import = new ImportLogic(logic, data, Log);
            using var watcher = import.Watch();
            import.Take();
            plans.SetResult(new PlanService(store, logic));
            _ = Task.Run(logic.Fill);
            closed.Wait();
        }
        catch (Exception e)
        {
            Log(e);
            plans.TrySetException(new InvalidOperationException(e.Message, e));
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
        only.ReleaseMutex();
        return 0;
    }

    /// <summary>告訴開它的那一支：連得到了</summary>
    private static void Tell(string[] args)
    {
        if (args.Length < 2)
        {
            return;
        }

        try
        {
            using var signal = new NamedPipeClientStream(".", args[1], PipeDirection.Out, PipeOptions.CurrentUserOnly);
            signal.Connect(0);
        }
        catch (Exception e) when (e is IOException or TimeoutException)
        {
            return;
        }
    }

    /// <summary>拿鎖：上一個拿著的程式沒放就結束了，也算拿到</summary>
    private static bool Take(Mutex mutex, int wait)
    {
        try
        {
            return mutex.WaitOne(wait);
        }
        catch (AbandonedMutexException)
        {
            return true;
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
