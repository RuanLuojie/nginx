using System.IO.Pipes;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Wei.Service.Logic;
using Wei.Service.Service;

namespace Wei.Service.Entry;

/// <summary>對話連進來的地方：一行一個要求、一行一個回答，只有這個使用者連得到</summary>
public sealed class Pipe(string name, string version, Task<PlanService> plans, ManualResetEventSlim closed)
{
    private static readonly JsonSerializerOptions Format = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>開一個等連線的位置：開好對話就連得到</summary>
    public NamedPipeServerStream Open() => new(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    /// <summary>收對話的要求並回答：各段對話互不等待；服務正在關時不回答，讓對方知道要重問</summary>
    public async Task Serve(NamedPipeServerStream waiting)
    {
        while (true)
        {
            var connected = waiting;
            try
            {
                await connected.WaitForConnectionAsync();
            }
            catch (IOException)
            {
                waiting = Open();
                await connected.DisposeAsync();
                continue;
            }

            waiting = Open();
            _ = Task.Run(async () =>
            {
                await using var _ = connected;
                using var reader = new StreamReader(connected, new UTF8Encoding(false));
                try
                {
                    while (await reader.ReadLineAsync() is { } line)
                    {
                        object reply;
                        try
                        {
                            var request = JsonSerializer.Deserialize<Request>(line)!;
                            object done;
                            switch (request.ask)
                            {
                                case "version":
                                    done = plans.IsFaulted ? "" : version;
                                    break;
                                case "close":
                                    closed.Set();
                                    done = "";
                                    break;
                                default:
                                    var service = await plans;
                                    done = request.ask switch
                                    {
                                        "rows" => service.LoadRows(),
                                        "find" => service.Find(request),
                                        "save" => service.Save(request),
                                        "edit" => service.Edit(request),
                                        "remove" => service.Remove(request),
                                        "agree" => service.Agree(request),
                                        "wait" => await service.Wait(request),
                                        _ => throw new ArgumentException("沒有這個要求：" + request.ask),
                                    };
                                    break;
                            }

                            reply = new { done };
                        }
                        catch (Exception e) when (e is not IOException)
                        {
                            reply = new { failed = e.GetBaseException() is Full full ? full.Message : plans.IsFaulted ? "" : e.GetBaseException().Message };
                        }

                        if (closed.IsSet)
                        {
                            await Task.Delay(Timeout.Infinite);
                        }

                        await connected.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(reply, Format) + "\n"));
                    }
                }
                catch (IOException)
                {
                    return;
                }
            });
        }
    }
}
