using System.Diagnostics;
using System.IO.Compression;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace Wei;

/// <summary>連到微服務：PLAN 都問它，這台電腦的每段對話共用一個</summary>
internal sealed class Link(Place place)
{
    private readonly string name = place.Installed.Address;

    /// <summary>這一版的 Postgres 解開在哪裡：在資料資料夾裡，移除外掛時跟著刪掉</summary>
    private string Folder => Path.Combine(place.Data, "service", place.Version);

    /// <summary>問服務一件事：斷線重問也不會做兩次，服務再忙也不當成沒開</summary>
    public Answered Ask(JsonObject request)
    {
        request["id"] = Guid.NewGuid().ToString();
        for (var asked = 0; asked < 3; asked++)
        {
            request["again"] = asked > 0;
            JsonNode? reply;
            try
            {
                using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
                while (!pipe.IsConnected)
                {
                    try
                    {
                        pipe.Connect(0);
                    }
                    catch (TimeoutException) when (OperatingSystem.IsWindows())
                    {
                        Mutex.OpenExisting(@"Global\" + name).Dispose();
                        new Turn(name + "-opening").Dispose();
                    }
                }

                pipe.Write(Encoding.UTF8.GetBytes(Json.Line(request) + "\n"));
                using var reader = new StreamReader(pipe, new UTF8Encoding(false));
                reply = Json.Parse(reader.ReadLine() ?? "");
            }
            catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
            {
                reply = null;
            }

            if (reply is not null)
            {
                return new(reply["done"], reply["done"] is null && Json.Text(reply, "failed").Length == 0 ? place.Say("unopened") : Json.Text(reply, "failed"));
            }

            if (Closed)
            {
                return new(null, place.Say("closed"));
            }

            if (!Open())
            {
                break;
            }
        }

        return new(null, place.Say("unopened"));
    }

    /// <summary>使用者自己關掉了服務：下次開對話、開機才再開</summary>
    public bool Closed => File.Exists(Path.Combine(place.Data, "closed"));

    /// <summary>開服務：讓對話查得到 PLAN；服務就是這一支程式自己，Postgres 全部解開才啟用，解到一半停掉也不會用到缺東西的；它還沒開好就當掉時，Windows 可能讓它停在那裡不結束，所以錯誤輸出一有字就關掉它；開的時候使用者移除了 wei 就把留下的刪掉</summary>
    public bool Open()
    {
        try
        {
            if (place.Installed.Removed)
            {
                return false;
            }

            if (place.Installed.Newer(place.Plugin) is { Length: > 0 } newer)
            {
                return place.Installed.Passed(newer, ["open", place.Data], "") is not null;
            }

            try
            {
                using var unpacking = new Turn(name + "-unpack");
                if (!Directory.Exists(Folder) && !place.Installed.Removed)
                {
                    var (from, half) = (Path.Combine(place.Plugin, "service"), Folder + ".half");
                    Disk.DeleteFolder(half);
                    ZipFile.ExtractToDirectory(Path.Combine(from, $"postgres-{RuntimeInformation.RuntimeIdentifier}.zip"), Path.Combine(half, "postgres"));
                    if (!OperatingSystem.IsWindows())
                    {
                        foreach (var binary in Directory.GetFiles(Path.Combine(half, "postgres", "bin")))
                        {
                            File.SetUnixFileMode(binary, (UnixFileMode)0b111_101_101);
                        }
                    }

                    Directory.Move(half, Folder);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                place.Write("Postgres 沒解開：" + e);
                return false;
            }

            using var signal = new NamedPipeServerStream(name + "-" + Environment.ProcessId, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            var opened = signal.WaitForConnectionAsync();
            using var errors = new AnonymousPipeServerStream(PipeDirection.In, OperatingSystem.IsWindows() ? HandleInheritability.Inheritable : HandleInheritability.None);
            var process = Spawn.Detached(Environment.ProcessPath!, ["serve", Path.GetFullPath(place.Data), name + "-" + Environment.ProcessId], Folder, errors.ClientSafePipeHandle);
            errors.DisposeLocalCopyOfClientHandle();
            if (process == 0)
            {
                return false;
            }

            try
            {
                using var service = Process.GetProcessById(process);
                _ = Task.Run(() =>
                {
                    if (errors.ReadByte() >= 0)
                    {
                        service.Kill();
                    }
                });
                Task.WaitAny(opened, service.WaitForExitAsync());
            }
            catch (ArgumentException)
            {
                return opened.IsCompletedSuccessfully;
            }

            return opened.IsCompletedSuccessfully;
        }
        finally
        {
            if (place.Installed.Removed)
            {
                Removal.Clean(place.Installed, place.Data, Earlier.Of(place.Data), Environment.ProcessPath!);
            }
        }
    }
}

/// <summary>服務的回覆：做好的結果，或沒做成的原因</summary>
internal sealed record Answered(JsonNode? Done, string Failed);
